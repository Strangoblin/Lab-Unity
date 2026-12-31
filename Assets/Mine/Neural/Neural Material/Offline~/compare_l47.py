"""Check style isolation on actual Forward components and pass outputs."""
import hashlib
import json
import math

import numpy as np
import torch

from compare import png
from compare_l4 import angles, load, lobes, metrics, params
from compare_l45 import PRESETS
from compare_l46 import sweep
from l46 import ROOT, OUT as HDR, ATLAS, NAMES, panorama

OUT = ROOT/"Offline~/results/L47"
STYLES = ("neutral", "front", "back", "tilt", "rotation", "width", "power",
          "all", "repeat", "body_group", "peak_group")
TARGET = {1: 0, 2: 0, 3: 0, 4: 1, 5: 1, 6: 2, 9: 0, 10: 1}
LIGHTS = ("directional", "studio", "urp", "perspective_fill")
TILT = torch.nn.functional.normalize(torch.tensor([.45, -.25, 1.]), dim=0)


def read(name, *sizes):
    file = OUT/"gpu"/(name+".bin")
    deps = [ROOT/"Editor/StyleCheck.cs", ROOT/"Editor/NeuralMaterialCheck.cs", ATLAS]
    deps += [ROOT/"Runtime"/f for f in ("StyleL47.mat", "SharedLobes.shader", "SlabTransport.hlsl",
             "LobeEnvironment.hlsl", "LightRouting.hlsl", "LobeTransport.hlsl", "L4Codes.hlsl",
             "L4Weights.hlsl", "L45Weights.hlsl")]
    if file.stat().st_mtime < max(p.stat().st_mtime for p in deps):
        raise ValueError("Refresh Check L4.7")
    a = torch.from_numpy(np.fromfile(file, "<f4").reshape(*sizes, 128, 128, 4))
    assert a.isfinite().all()
    if name != "geometry":
        assert a.min() >= 0 and (a[..., 3] == 1).all()
    return a[..., :3]


def matrix(x):
    # [preset, edit, part, ...] with RGB intact for the environmental paths.
    rows = (x-x[:, :1]).abs().flatten(3).amax((0, 3))
    for edit, target in TARGET.items():
        assert rows[edit, target] > .001, (edit, rows[edit])
        assert rows[edit, torch.arange(3) != target].max() < 1e-6, rows[edit]
    combined = (x[:, 7]-x[:, [9, 10, 6], [0, 1, 2]]).abs().max().item()
    assert combined < 1e-6 and rows[8].max() < 1e-6
    return dict(delta=rows.tolist(), combined_drift=combined)


def controls(edit):
    body = edit in (7, 9)
    peak = edit in (7, 10)
    return (.9 if body or edit == 1 else 0, .85 if body or edit == 2 else 0,
            TILT if body or edit == 3 else torch.tensor([0., 0., 1.]),
            math.pi/3 if peak or edit == 4 else 0, 1.6 if peak or edit == 5 else 1,
            2.5 if edit in (6, 7) else 1)


def direct_reference(net, report, preset):
    # Independent PBRToon vector projection. With a single unit light it
    # should match the scalar cosine compression in the production shader.
    axis = (torch.arange(128)+.5)/128
    nv, u = torch.meshgrid(.06+.94*axis, 2*axis-1, indexing="ij")
    nv, u = nv.flatten(), u.flatten()
    light = torch.stack((-(1-u*u).sqrt(), torch.zeros_like(u), u), 1)
    p = params(net, report, preset, nv)
    frames = []
    for edit in range(len(STYLES)):
        front, back, n, rot, width, power = controls(edit)
        mu = light @ n
        t = torch.where(mu >= 0, front, back)[:, None]
        projected = torch.nn.functional.normalize(n*(1-t)+t*mu[:, None]*light, dim=1)
        styled = (projected*light).sum(1)
        x = angles(u, nv, torch.full_like(u, .35-rot), torch.full_like(u, math.pi-.35))
        parts = []
        for a, b in ((0, 6), (6, 7), (7, 8)):
            q = p.clone()
            q[:, :8] = 0
            q[:, a:b] = p[:, a:b]
            xi = x.clone()
            if a == 0:
                xi[:, 0] = styled
            parts.append(lobes(q, xi, width, power))
        frames.append(torch.stack(parts, 1).view(128, 128, 3))
    return torch.stack(frames)


def counterexample(net, report):
    # Orthographic equatorial cut, light 55 degrees from camera. Freeze
    # decoded parameters at the true view. Only feed the wrong normal to peak.
    theta = torch.linspace(-85, 85, 3401)*math.pi/180
    a = math.radians(55)
    p = params(net, report, 1, theta.cos())
    p[:, :6] = 0
    p[:, 7] = 0
    curves, results = [], []
    for k in (0., .35, .6, .8, .9):
        u = (theta-a).cos()
        t = torch.atan2((1-k)*theta.sin()+k*u*math.sin(a), (1-k)*theta.cos()+k*u*math.cos(a))
        x = torch.stack(((t-a).cos(), theta.cos(), (.5*a-t).sin(), torch.zeros_like(t),
                         (.5*a-t).cos(), torch.full_like(t, math.cos(.5*a))), 1)
        y = lobes(p, x)
        curves.append(y)
        results.append(dict(compression=k, location_deg=round(float(theta[y.argmax()]*180/math.pi), 2),
                            height=float(y.max()), nrmse=metrics(y, curves[0])["nrmse"]))
    assert abs(results[-1]["location_deg"]-results[0]["location_deg"]) > 30
    return results, torch.stack(curves)[:, ::10].tolist()


def body_accuracy(net, report, scans, lambert):
    # Separate cross-talk from the approximation error of a cosine-filtered
    # background. Compare stylized slab response to full HDR texel quadrature.
    frame, view = sweep()
    p = params(net, report, 0, view[:, 2])
    flux = []
    skies = json.loads(ATLAS.read_text())["skies"]
    for i in (2, 0):
        path = HDR/"gpu"/(NAMES[i]+".hdr")
        assert hashlib.sha256(path.read_bytes()).hexdigest() == skies[i]["sha256"]
        rgb, d, w, _ = panorama(path)
        flux.append((4*rgb*w[:, :, None]).reshape(-1, 3))
    light = torch.tensor(d.reshape(-1, 3), dtype=torch.float32)
    weights = torch.tensor(np.concatenate(flux, 1), dtype=torch.float32)
    stats = {}
    torch.set_num_threads(4)
    for edit in (0, 1, 2, 3, 9):
        front, back, axis, *_ = controls(edit)
        normals = axis @ frame
        total = torch.zeros(len(view), 6, dtype=torch.float64)
        for l, w in zip(light.split(4096), weights.split(4096)):
            mu = normals @ l.T
            k = torch.where(mu >= 0, 1-front, 1-back)
            a = mu.abs()/(mu*mu+k*k*(1-mu*mu).relu()).sqrt()
            t = a.sqrt()
            def f(i):
                return p[:, i:i+1]*(1-t)**2+2*p[:, i+1:i+2]*t*(1-t)+p[:, i+2:i+3]*a
            b = torch.where(mu >= 0, f(0), f(3))
            total += (b.square()*a/(a.clamp_min(.06)+view[:, 2:3])) @ w
        stats[STYLES[edit]] = {}
        for j, (k, ref) in enumerate(zip((1, 4), total.float().chunk(2, 1))):
            baseline = metrics(lambert[0, edit, j, 4::8, 4::8].flatten(0, 1), ref)
            styled = metrics(scans[0, edit, k, 4::8, 4::8].flatten(0, 1), ref)
            stats[STYLES[edit]][("overcast", "studio")[j]] = dict(lambert=baseline, response=styled)
    torch.set_num_threads(1)
    return stats


def validate():
    net, report = load()
    scans = read("scans", 5, len(STYLES), 7)
    lambert = read("lambert", 5, len(STYLES), 2)
    views = read("views", 2, 4, len(STYLES), 4)
    geo = read("geometry", 2, len(STYLES), 2)
    repeat = read("repeat", 10)
    assert geo[:, 0, 0, ..., 0].amax((1, 2)).min() > .1
    assert geo[:, 0, 1].abs().amax((1, 2, 3)).min() > .9
    drift = (geo-geo[:, :1]).abs().amax((0, 1, 3, 4, 5))
    assert drift.max() < 1e-6
    direct = scans[:, :, 0]
    expected = torch.stack([direct_reference(net, report, i) for i in PRESETS.values()])
    checks = metrics(direct, expected)
    print("Vector / scalar", checks, flush=True)
    assert checks["maximum"] < 5e-5
    assert torch.equal(direct[:, 1, :, :64, 0], direct[:, 0, :, :64, 0])
    assert torch.equal(direct[:, 2, :, 64:, 0], direct[:, 0, :, 64:, 0])
    tables = dict(direct=matrix(direct.movedim(-1, 2)), overcast=matrix(scans[:, :, 1:4]),
                  studio=matrix(scans[:, :, 4:7]))
    cameras = {light: matrix(views[:, i, :, :3]) for i, light in enumerate(LIGHTS)}
    additive = (views[:, :, :, :3].sum(3)-views[:, :, :, 3]).abs().max().item()
    assert additive < 1e-5
    wrong, curves = counterexample(net, report)
    result = dict(device=(OUT/"gpu/device.txt").read_text(), renderer="ToonOutlineDemoRenderer",
                  default_renderer_repeat_range=float((repeat.amax(0)-repeat.amin(0)).max()),
                  styles=STYLES, components=["body", "peak", "sheen"], scans=tables, cameras=cameras,
                  depth_drift=float(drift[0]), normal_drift=float(drift[1]), composite_error=additive,
                  direct_reference=checks, wrong_normal=wrong, slab=body_accuracy(net, report, scans, lambert))
    for style, skies in result["slab"].items():
        for sky, errors in skies.items():
            print(style, sky, errors["lambert"]["nrmse"], errors["response"]["nrmse"])
            assert errors["response"]["nrmse"] < .03 and errors["response"]["nrmse"] < errors["lambert"]["nrmse"]
    (OUT/"report.json").write_text(json.dumps(result, indent=2)+"\n")
    return result, curves, views


def publish(result, curves, views):
    mask = torch.ones(128, 128, dtype=torch.bool)
    def picture(a):
        return png((a/(1+a)).flip(0), mask)
    result["curves"] = curves
    result["shots"] = [[[[picture(part) for part in edit] for edit in path[:8]]
                        for path in preset] for preset in views]
    template = (OUT.parents[1]/"viewer_l47.html").read_text()
    (OUT/"compare.html").write_text(template.replace("__DATA__", json.dumps(result, separators=(",", ":"))))


if __name__ == "__main__":
    publish(*validate())
