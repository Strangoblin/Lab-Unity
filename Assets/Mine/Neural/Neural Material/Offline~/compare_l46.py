"""Compare Metal routing modes to a flux-weighted sum over every input HDR texel."""
import base64
import hashlib
import json

import cv2
import numpy as np
import torch

from compare import png
from compare_l45 import PRESETS
from l0 import metrics
from l45 import load, params, direction
from l46 import OUT, ATLAS, MODES, NAMES, panorama, classify, geometry, LUMA


def sweep():
    u = (torch.arange(4, 128, 8)+.5)/128
    y, x = (v.flatten() for v in torch.meshgrid(u, u, indexing="ij"))
    angle = 2*torch.pi*x
    t = torch.stack((angle.cos(), torch.zeros_like(x), angle.sin()), 1)
    r = (1-(2*y-1)**2).sqrt()
    n = torch.stack((r*angle.sin(), 2*y-1, -r*angle.cos()), 1)
    v = direction(.06+.94*((3*x+5*y)%1), 2*torch.pi*((5*x+8*y)%1))
    return torch.stack((t, torch.linalg.cross(n, t), n), 1), v


def response(p, view, incoming):
    # K from LobeTransport with unstyled unit controls. Incoming [query,3,texel].
    x, y, z = incoming.unbind(1)
    vx, vy, nv = view[:, :, None].unbind(1)
    ax, ay, m, power = (p[:, 8:].clamp(-5, 4).exp2()*torch.tensor([3, 3, .3, 1]))[:, :, None].unbind(1)
    t = z.abs().sqrt()
    b0, b1, b2 = (1-t).square(), 2*t*(1-t), t.square()
    def curve(i):
        return p[:, i:i+1]*b0+p[:, i+1:i+2]*b1+p[:, i+2:i+3]*b2
    body = torch.where(z >= 0, curve(0), curve(3)).square()*z.abs()/(z.abs().clamp_min(.06)+nv)
    u = z.relu()
    xx, yy, zz = (x+vx).square(), (y+vy).square(), (u+nv).square()
    d = xx+yy+zz
    f = u*(.45+.55*(1-.5*d.sqrt()).relu().pow(5))
    peak = p[:, 6:7].square()/(u+(1-u)*m)/((xx*ax*ax+yy*ay*ay+zz)/d).square().clamp_min(1e-7)
    sheen = p[:, 7:8].square()*((xx+yy)/d).clamp_min(1/128).pow(power)/(u+nv-u*nv)
    return body+f*(peak+sheen)


def reference(raw, frame, view, directions, flux):
    result = torch.zeros(len(raw), len(view), flux.shape[1], dtype=torch.float64)
    for start in range(0, len(directions), 4096):
        light = directions[start:start+4096]
        local = (frame.flatten(0, 1) @ light.T).view(len(view), 3, -1)
        for i, p in enumerate(raw):
            result[i] += response(p, view, local) @ flux[start:start+4096]
    return result.float().reshape(len(raw), len(view), -1, 3).permute(2, 0, 1, 3)


def load_data():
    skies = json.loads(ATLAS.read_text())["skies"]
    maps, previews, tables = [], [], []
    for name, row in zip(NAMES, skies, strict=True):
        path = OUT/"gpu"/(name+".hdr")
        assert row["name"] == name and row["sha256"] == hashlib.sha256(path.read_bytes()).hexdigest()
        rgb, d, w, _ = panorama(path)
        atlas, bg, sources = classify(rgb, d, w)
        np.testing.assert_allclose(atlas.ravel(), row["pixels"], atol=1e-6)
        maps.append((4*rgb*w[:, :, None]).reshape(-1, 3))
        previews.append((rgb, bg, rgb-bg))
        tables.append(atlas)
    return skies, np.stack(tables), previews, torch.tensor(d.reshape(-1, 3), dtype=torch.float32), torch.tensor(
        np.concatenate(maps, 1), dtype=torch.float32)


def read(name):
    path = OUT/"gpu"/(name+".bin")
    sources = [ATLAS, ATLAS.parents[1]/"Editor/LightRoutingCheck.cs", ATLAS.parents[1]/"Editor/LightRoutingImporter.cs"]
    sources.append(ATLAS.parents[1]/"Editor/NeuralMaterialCheck.cs")
    sources += [ATLAS.parent/p for p in ("LightRouting.hlsl", "LobeEnvironment.hlsl", "LobeTransport.hlsl",
                "SharedLobes.shader", "LightRoutingL46.mat", "L4Weights.hlsl", "L4Codes.hlsl", "L45Weights.hlsl")]
    if path.stat().st_mtime < max(p.stat().st_mtime for p in sources):
        raise ValueError("Refresh Check L4.6")
    pixels = torch.from_numpy(np.fromfile(path, "<f4").reshape(len(NAMES), len(PRESETS), len(MODES), 128, 128, 4))
    assert (pixels[..., 3] == 1).all()
    data = pixels[..., :3]
    assert data.isfinite().all() and data.min() >= 0 and data.mean((3, 4, 5)).min() > .001
    return data


def edge_checks():
    d, w = geometry(64)
    rgb = np.ones_like(d)
    for test in (rgb, rgb*0):
        table, bg, lights = classify(test, d, w)
        assert not lights and np.array_equal(bg, test) and np.allclose(table[:, :9, :3], table[0, :9, :3])
    # Bright spots across the longitude seam must remain one emitter after rolling.
    rgb[29:34, :3] = [80, 10, 3]
    rgb[29:34, -3:] = [80, 10, 3]
    rgb /= ((rgb @ LUMA)*w).sum()
    a, _, sources = classify(rgb, d, w)
    b, _, moved = classify(np.roll(rgb, 32, axis=1), d, w)
    assert len(sources) == len(moved) == 1
    np.testing.assert_allclose(a[:, 0], b[:, 0], atol=1e-6)
    np.testing.assert_allclose(sources[0]["degrees"], moved[0]["degrees"], atol=1e-6)
    assert sources[0]["samples"] == 4
    return ["white", "black", "longitude_seam", "quarter_turn"]


def tap_delta(table, frame, v, raw, observed):
    # A common residual cancels between all three explicit integration modes.
    direct = []
    for row in table[1:]:
        taps = torch.from_numpy(row[9:9+2*int(row[0, 3]), :3])
        incoming = frame @ taps[::2].T
        direct.append(torch.stack([response(p, v, incoming) @ taps[1::2] for p in raw]))
    direct = torch.stack(direct, 1)
    err = (direct[:, 1:]-direct[:, :1])-(observed[:, 2:]-observed[:, 1:2])
    maximum = err.abs().max().item()
    assert maximum < .0001, maximum
    return maximum


def validate():
    skies, tables, previews, directions, flux = load_data()
    frame, v = sweep()
    model, report = load()
    raw = [params(model, report, i, v[:, 2]) for i in PRESETS.values()]
    scans = read("scans")[:, :, :, 4::8, 4::8].flatten(3, 4)
    views = read("views")
    torch.set_num_threads(4)
    truth = reference(raw, frame, v, directions, flux)
    torch.set_num_threads(1)
    result = dict(device=(OUT/"gpu/device.txt").read_text(), sky={}, pooled={}, initial={}, holdout={}, checks=edge_checks())
    for i, sky in enumerate(skies):
        table = tables[i]
        energy = table[:, 0, :3].copy()
        energy[1:] += table[1:, 10::2, :3].sum(1)/4
        delta = float(abs(energy-energy[0]).max())
        assert delta < 1e-6
        if not sky["lights"]:
            assert torch.equal(scans[i], scans[i, :, :1].expand_as(scans[i]))
        info = dict(tap_delta=tap_delta(table, frame, v, raw, scans[i]), lights=sky["lights"], mean=sky["mean"], sha256=sky["sha256"],
                    samples=table[:, 0, 3].astype(int).tolist(), flux_error=delta, methods={})
        for j, mode in enumerate(MODES):
            pred = scans[i, :, j]
            info["methods"][mode] = dict(total=metrics(pred, truth[i]),
                materials={k: metrics(pred[m], truth[i, m]) for m, k in enumerate(PRESETS)})
        result["sky"][sky["name"]] = info
        print(sky["name"], [round(a["total"]["nrmse"]*100, 2) for a in info["methods"].values()], flush=True)
    for j, mode in enumerate(MODES):
        for key, group in [("initial", slice(6)), ("holdout", slice(6, None)), ("pooled", slice(None))]:
            result[key][mode] = metrics(scans[group, :, j], truth[group])
            result[key][mode]["samples"] = int(tables[group, j, 0, 3].sum())
    print("Pooled", result["pooled"], flush=True)
    (OUT/"report.json").write_text(json.dumps(result, indent=2)+"\n")
    return result, previews, views


def panorama_preview(rgb):
    small = cv2.resize(rgb, (420, 210), interpolation=cv2.INTER_AREA)
    tone = (small/(1+small))**(1/2.2)
    ok, buf = cv2.imencode(".jpg", (tone[:, :, ::-1]*255).astype(np.uint8), [cv2.IMWRITE_JPEG_QUALITY, 88])
    assert ok
    return "data:image/jpeg;base64,"+base64.b64encode(buf).decode("ascii")


def publish(result, previews, views):
    for i, name in enumerate(NAMES):
        item = result["sky"][name]
        item["maps"] = [panorama_preview(im) for im in previews[i]]
        item["balls"] = [[png(a.flip(0)/(1+a.flip(0)), torch.ones(128, 128, dtype=torch.bool))
                          for a in images] for images in views[i]]
    template = (OUT.parents[1]/"viewer_l46.html").read_text()
    (OUT/"compare.html").write_text(template.replace("__DATA__", json.dumps(result, separators=(",", ":"))))


if __name__ == "__main__":
    publish(*validate())
