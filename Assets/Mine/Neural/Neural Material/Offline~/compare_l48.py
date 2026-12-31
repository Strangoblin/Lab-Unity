"""Validate JointCheck, ForwardComparison and l48.py. Keep the original Metal checkpoint."""
import argparse
import base64
import io
import json
from pathlib import Path

import numpy as np
import torch
from PIL import Image

from compare import png
from compare_l4 import load, params
from compare_l47 import matrix
from l46 import ATLAS, LUMA, OUT as HDR, panorama, ROOT
from compare_l46 import panorama_preview
from l48 import OUT, CASES, NAMES, MODES

GPU = OUT/"gpu"
MULTI = [0, 5, 6, 8]
TIMED = ("PBRToon", "SlabL3", "Direct", "Probe", "AdaptiveL2", "JointL2",
         "CentersL4", "LightL4", "JointL4", "AdaptiveL4", "PBRToonSSS")


def fresh(reuse_timing):
    common = [ATLAS, ROOT/"Runtime/JointL48.mat", ROOT/"Runtime/SharedLobes.shader",
              ROOT/"Editor/NeuralMaterialCheck.cs", ROOT/"Editor/JointCheck.cs"]
    common += list((ROOT/"Runtime").glob("*Lobe*.hlsl"))
    common += [ROOT/"Runtime"/name for name in ("LightRouting.hlsl", "JointRouting.hlsl",
               "L4Codes.hlsl", "L4Weights.hlsl", "L45Weights.hlsl", "SlabTransport.hlsl")]
    toon = ROOT.parents[1]/"Shaders/Render/PBRToon"
    captures = [
        (["device.txt", "motion.bin", "scans.bin", "views.bin", "choices.bin", "low.bin", "isolation.bin"],
         common + [ROOT/"Editor/StyleCheck.cs", ROOT/"Editor/LightRoutingImporter.cs"]),
        (["aligned.txt", "aligned.bin", "aligned-lut.bin", "reflection.bin"], common + [ROOT/"Editor/ForwardComparison.cs",
         ROOT/"Editor/AlignedScatter.shader", ROOT/"Runtime/ScatterRGB.hlsl", *toon.glob("PBRToon*.hlsl"),
         toon/"PBRToon.shader", ROOT.parents[1]/"Special/HLSL/RenderProcessor/PBRFunction.hlsl",
         ROOT.parents[1]/"Special/HLSL/RenderProcessor/SSSFunction.hlsl", ROOT.parents[2]/"Textures/SSS_LUT.asset"]),
        (["reference.npy"], [ATLAS, ROOT/"Runtime/L4Weights.hlsl", ROOT/"Offline~/results/L4/fit.json",
         *(ROOT/"Offline~"/s for s in ("l48.py", "l46.py", "compare_l46.py", "compare_l47.py"))])]
    if not reuse_timing:
        captures.append((["forward.txt", "timing.csv"], common + [ROOT/"Editor/ForwardComparison.cs",
            ROOT/"Runtime/SingleSlab.mat", ROOT/"Runtime/SingleSlab.shader", *toon.glob("PBRToon*.hlsl"),
            toon/"PBRToon.shader", ROOT.parents[2]/"Textures/SSS_LUT.asset"]))
    for outputs, inputs in captures:
        if min((GPU/s).stat().st_mtime for s in outputs) < max(p.stat().st_mtime for p in inputs):
            raise ValueError(f"Stale L4.8 data, regenerate {outputs}")


def read(name, *shape):
    x = np.fromfile(GPU/(name+".bin"), "<f4").reshape(*shape, 4)
    assert np.isfinite(x).all() and x.min() >= 0 and (x[..., 3] == 1).all()
    return x[..., :3]


def validate():
    ref = np.load(GPU/"reference.npy").astype(float)
    assert ref.shape == (9, 11, 2, 256, 3) and np.isfinite(ref).all()
    scans = read("scans", 9, 11, 4, 2, 256)
    low = read("low", 9, 11, 4, 256)
    winners = read("choices", 9, 11, 2, 256)
    skies = json.loads(ATLAS.read_text())["skies"]
    candidates = [[i+1 for i, l in enumerate(s["lights"]) if l["samples"] == 4] for s in skies]
    assert [i for i, ids in enumerate(candidates) if len(ids) > 1] == MULTI
    for i in MULTI:
        assert np.isin(winners[i], candidates[i]).all()
        assert (winners[i, :, 0] == winners[i, 0, 0, 0, 0]).all()
    other = sorted(set(range(9))-set(MULTI))
    assert not winners[other].any()
    for x in (scans, low):
        assert (x[other, :, 1:3] == x[other, :, 3:4]).all()
    x = torch.from_numpy(read("isolation", 4, 2, 11, 5, 128, 128)).flatten(0, 1)
    drift = (x[:, :, 0]-x[:, :, 1:4].sum(2)).abs().max().item()
    assert drift < 1e-5
    result = dict(device=(GPU/"device.txt").read_text(), cases=CASES, modes=MODES,
                  multi_indices=MULTI, sum_drift=drift, response=matrix(x[:, :, 1:4]),
                  selection=matrix(x[:, :, 4].movedim(-1, 2)), nrmse={})
    for key, indices in [("all", slice(None)), ("multi", MULTI), *enumerate(NAMES)]:
        if isinstance(key, int):
            key, indices = indices, [key]
        def errors(values, channel):
            target = ref[indices, :, channel]
            norm = np.linalg.norm(target)
            if not norm:
                assert not values[indices].any()
                return None
            return [float(np.linalg.norm(values[indices, :, i]-target)/norm) for i in range(4)]
        result["nrmse"][key] = dict(sources=errors(scans[:, :, :, 1], 1),
                                     full_l2=errors(low, 0), full_detail=errors(scans[:, :, :, 0], 0))
    assert result["nrmse"]["multi"]["sources"][2] < result["nrmse"]["multi"]["sources"][1]
    assert np.all(np.array(result["nrmse"]["multi"]["full_detail"]) < result["nrmse"]["multi"]["full_l2"])
    print(result["nrmse"]["multi"], drift)
    # NRMSE for the current selection, separate from the pooled table.
    truth = ref[MULTI, :, 0]
    def relative(values):
        delta = values[MULTI]-truth[:, :, None]
        energy = (truth**2).sum((-2, -1))[:, :, None]
        return np.sqrt((delta**2).sum((-2, -1))/energy).tolist()
    result["motion"] = motion(candidates)
    return result, dict(low=relative(low), high=relative(scans[:, :, :, 0]))


def motion(candidates):
    x = read("motion", 4, 2, 129, 4, 256).astype(float)
    for sky, item in zip(MULTI, x):
        assert np.isin(item[:, :, 3], candidates[sky]).all()
    result = {}
    for part, name in enumerate(("body", "peak")):
        track = x[:, part]
        choices = track[:, :, 3]
        other = np.delete(choices, part, axis=-1)
        assert (other == other[:, :1]).all()
        rows = {}
        for step in (4, 2, 1):
            moves = np.diff(choices[:, ::step, :, part], axis=1) != 0
            assert moves.any()
            row = dict(switches=int(moves.sum()), count=moves.size)
            for mode, index in (("light", 0), ("joint", 2)):
                # Compare temporal differences against Adaptive on identical intervals.
                residual = track[:, ::step, index]-track[:, ::step, 1]
                err = np.abs(np.diff(residual, axis=1)).max(-1)
                row[mode] = dict(p99=float(np.quantile(err, .99)), maximum=float(err.max()),
                                 switch_p99=float(np.quantile(err[moves], .99)), switch_max=float(err[moves].max()))
            rows[str(step)] = row
        k, f, q = np.unravel_index(np.where(moves, err, -1).argmax(), moves.shape)
        trace = track[k, :, :3, q] @ LUMA
        result[name] = dict(strides=rows, worst_switch=dict(sky=NAMES[MULTI[k]], step=int(f+1),
            query=int(q), light=trace[:, 0].tolist(), adaptive=trace[:, 1].tolist(),
            joint=trace[:, 2].tolist(), selected=choices[k, :, q, part].astype(int).tolist()))
    return result


def timing_blocks(path, labels, pairs):
    raw = np.genfromtxt(path, delimiter=",", names=True, dtype=None, encoding="utf8")
    assert len(raw) == 6*len(labels)*12 and set(raw["mode"]) == set(labels)
    assert all(np.isfinite(raw[k]).all() and raw[k].min() > 0 for k in ("submit_ms", "wall_ms", "center_green"))
    assert (raw["wall_ms"] >= raw["submit_ms"]).all()
    blocks = raw.reshape(6, len(labels), 12)
    assert (blocks["round"] == np.arange(6)[:, None, None]).all()
    assert (blocks["block"] == np.arange(len(labels))[None, :, None]).all()
    assert (blocks["index"] == np.arange(12)).all()
    assert (blocks["mode"] == blocks["mode"][:, :, :1]).all()
    assert (blocks["mode"][::2] == blocks["mode"][1::2, ::-1]).all()
    assert (np.sort(blocks["mode"][:, :, 0], 1) == sorted(labels)).all()
    stats, changes = {}, {}
    for mode in labels:
        rows = raw[raw["mode"] == mode]
        wall = rows["wall_ms"]
        stats[mode] = dict(median=float(np.median(wall)), p95=float(np.quantile(wall, .95)),
            blocks=np.median(wall.reshape(6, 12), 1).tolist(),
            center_range=[float(rows["center_green"].min()), float(rows["center_green"].max())])
    for a, b in pairs:
        changes[b+" vs "+a] = (np.array(stats[b]["blocks"])/stats[a]["blocks"]-1).tolist()
    return stats, changes


def benchmark(device):
    hardware, pipeline = (GPU/"forward.txt").read_text().splitlines()
    assert hardware == device
    pairs = (("PBRToon","Probe"), ("PBRToonSSS","Probe"), ("Direct","Probe"), ("AdaptiveL2","AdaptiveL4"),
             ("JointL2","JointL4"), ("LightL4","JointL4"), ("AdaptiveL4","JointL4"))
    stats, changes = timing_blocks(GPU/"timing.csv", TIMED, pairs)
    return dict(pipeline=pipeline, metric="SubmitRenderRequest through 1px ReadPixels, ms",
                size=2048, prime=20, warmup=8, samples=12, rounds=6, state_restored=True,
                camera=dict(position=[0, 0, -2], vertical_fov=32, aspect=1, far=5, post=False, msaa=False),
                scene=dict(sphere_diameter=1, white_directional_euler=[15, 60, 0], shadows=False,
                           sky=NAMES[6], time_frozen=False, preset="splice", body_fraction=.55),
                stats=stats, relative_per_round=changes)


def picture(rgb):
    a = torch.from_numpy(np.ascontiguousarray(rgb[::-1])).float()
    return png(a/(1+a), torch.ones(a.shape[:2], dtype=torch.bool))


def sphere_lut(lut, cosine):
    # Diameter one, nominal curvature two. GPU uses actual mesh derivatives.
    row = .3*(len(lut)-1)
    line = lut[int(row)] + (row % 1)*(lut[int(row)+1]-lut[int(row)])
    x = (.5+.5*cosine)*(len(line)-1)
    i = np.minimum(np.int32(x), len(line)-2)
    return line[i] + np.expand_dims(x-i, -1)*(line[i+1]-line[i])


@torch.no_grad()
def check_front(model, report, lut, raw, mu, nv):
    # Reconstruct both responses from the same geometric cosine and view.
    worst = np.zeros(2)
    for light, poses in enumerate(raw.swapaxes(0, 1)):
        mask = mu[light] > 0
        l, v = mu[light][mask], nv[light][mask]
        a, b, c = params(model, report, 0, torch.from_numpy(v))[:, :3].numpy().T
        for (toon, neural), k in zip(poses, (1., .2)):
            u = l/np.sqrt(l*l+k*k*(1-l*l))
            t = np.sqrt(u)
            body = (a*(1-t)**2+2*b*t*(1-t)+c*u)**2*u/(np.maximum(.06, u)+v)
            worst = np.maximum(worst, [np.abs(toon[mask]-sphere_lut(lut, u)).max(),
                                       np.abs(neural[mask]-body[:, None]).max()])
    assert worst[0] < .02 and worst[1] < 1e-5, worst
    return dict(sss_nominal_curvature=float(worst[0]), neural=float(worst[1]))


@torch.no_grad()
def reflectance(model, report, lut, count):
    # Normal incidence, integrating the outgoing hemisphere. The SSS kernel
    # is view-independent at the nominal unit sphere curvature of two.
    v = (torch.arange(count)+.5)/count
    front = params(model, report, 0, v.clamp_min(.06))[:, 2]
    neural = float((2*v*front.square()/(1+v.clamp_min(.06))).double().mean())
    return np.stack([sphere_lut(lut, 1.), np.full(3, neural)])


def forward():
    frames = read("aligned", 5, 5, 384, 384)
    assert not frames[0, 1:].any(), "Unlit contribution in scatter comparison"
    mu, back, nv = np.moveaxis(frames[1:, 0], -1, 0)
    assert (nv == nv[0]).all() and not (mu*back).any()
    raw = frames[1:, 1:].reshape(4, 2, 2, 384, 384, 3).swapaxes(0, 1)
    back_max = 0.
    for light, pose in enumerate(raw.swapaxes(0, 1)):
        assert (back[light] > 0).any() and (mu[light] > 0).any()
        back_max = max(back_max, float(pose[:, :, back[light] > 0].max()))
        assert not pose[:, :, mu[light] == 0].any(), "Nonzero response outside front hemisphere"
        assert (pose[:, :, mu[light] > .01].min() > 0)
    assert (np.abs(raw[1]-raw[0]).max((2, 3, 4)) > .01).all()
    model, report = load()
    lut = np.fromfile(GPU/"aligned-lut.bin", "<f2").reshape(128, 128, 4)[..., :3].astype(float)
    rho = reflectance(model, report, lut, 8192)
    np.testing.assert_allclose(rho, reflectance(model, report, lut, 4096), atol=1e-6)
    # Fixed material absorption only. No exposure fit to any image, pose or style.
    attenuation = .25/rho
    assert (attenuation > 0).all() and (attenuation <= 1).all()
    matched = raw*attenuation[:, None, None, :]
    assert (matched <= raw).all()
    shots, means = [], []
    for data in (matched, raw):
        means.append((data @ LUMA).mean((3, 4)).tolist())
        shots.append([[[picture(a) for a in pair] for pair in style] for style in data])
    metrics = dict(device=(GPU/"aligned.txt").read_text(), yaw=[15, 60, 110, 155], pitch=15,
                   modes=["PBRToon SSS", "Neural Slab Front"], compression=[[0, 0], [.8, 0]],
                   sss_distance=.3, sss_weight=1, target_reflectance=.25, raw_reflectance=rho.tolist(),
                   material_attenuation=attenuation.tolist(), display_gain=[1, 1],
                   transmission=False, specular=False, ambient=False, unlit_max=float(frames[0, 1:].max()),
                 back_pixels=(back > 0).sum((1, 2)).tolist(), back_max=back_max,
                 front_max_error=check_front(model, report, lut, raw, mu, nv),
                   views=["matched", "raw"], direct_frame_mean_y=means)
    return metrics, shots


def reflection():
    frames = read("reflection", 5, 9, 384, 384)
    spread, mu, back = np.moveaxis(frames[1:, 0], -1, 0)
    mask = spread[0] > 0
    assert (spread == spread[0]).all() and not (mu*back).any()
    bounds = [float(spread[0][mask].min()), float(spread.max())]
    assert .45 <= bounds[0] <= bounds[1] <= .75, "Outside the RGB network's training domain"
    # The fourth material is the actual PBRToon shader with its probe. Check
    # its light-on minus light-off against the isolated direct light path.
    renders = frames[:, 1:].reshape(5, 2, 4, 384, 384, 3)
    assert not renders[0, :, :3].any()
    direct = renders[1:]-renders[0]
    drift = float(np.abs(direct[:, :, 0]-direct[:, :, 3]).max())
    assert drift < 1e-5 and direct.min() >= -1e-6
    assert (np.abs(direct[:, 0]-direct[:, 1]).max((2, 3, 4)) > .01).all()

    def encoded(source):
        with Image.open(io.BytesIO(base64.b64decode(source.split(",")[1]))) as im:
            return np.asarray(im, dtype=np.int16)[::-1]

    def assess(trio, active):
        # Compare to the same 1024-sample integral, in linear space before display.
        pbr, neural, ref = trio
        delta = np.abs(trio[:2]-ref)
        def relative(d, baseline):
            return float(np.linalg.norm(d[active])/np.linalg.norm(baseline[active]))
        pictures = [picture(x) for x in (pbr, neural)]
        codes = np.abs(encoded(pictures[0])-encoded(pictures[1]))[active]
        row = dict(mean_y=(trio @ LUMA).mean((1, 2)).tolist(),
                   vs_integral=[relative(d, ref) for d in delta],
                   vs_pbr=relative(neural-pbr, pbr), max_rgb=float(np.abs(pbr-neural).max()),
                   max_code=int(codes.max()), identical_pixels=float((codes == 0).all(1).mean()))
        # Keep both error panels on one scale. No gain on the original pair.
        errors = [picture(d*1000) for d in delta]
        return row, [pictures, errors]

    samples, shots = [], []
    for light, poses in enumerate(direct):
        rows, images = [], []
        for pose in poses:
            trio = pose[:3]
            front = mu[light] > 0
            assert (front & mask).any() and (back[light] > 0).any()
            assert not trio[:, ~mask].any()
            clipped = trio*front[..., None]
            assert not clipped[:, ~front].any()
            full, full_images = assess(trio, mask)
            strict, strict_images = assess(clipped, front)
            rows.append([full, strict])
            images.append([full_images, strict_images])
        samples.append(rows)
        shots.append(images)
    assert max(case[0]["vs_pbr"] for light in samples for case in light) < .001
    return dict(variants=["PBRToon LUT", "Neural RGB", "SSS_Integrate"], samples=1024,
                yaw=[15, 60, 110, 155], pitch=15, compression=[[0, 0], [.8, .35]],
                masks=["surface", "front_only"], sss_weight=.5, distance=.3, profile=[1, .35, .2],
                roughness=.5, anisotropy=.8, metallic=0, transmission=False, gain=1,
                spread=bounds, production_drift=drift, by_yaw_style_mask=samples), shots


def publish(reuse_timing=False):
    fresh(reuse_timing)
    result, data = validate()
    if reuse_timing:
        previous = json.loads((OUT/"validation.json").read_text())
        assert previous["device"] == result["device"], "Run ForwardComparison.Run on the current device"
        result["timing"] = previous["timing"]
        stats, _ = timing_blocks(OUT/"timing.csv", TIMED, ())
        assert stats == result["timing"]["stats"]
    else:
        result["timing"] = benchmark(result["device"])
    result["forward"], data["shots"] = forward()
    result["reflection"], data["reflection_shots"] = reflection()
    assert result["forward"]["device"] == result["device"]
    views = read("views", 4, 11, 4, 128, 128)
    assert views.mean((3, 4, 5)).min() > .001
    data["skies"] = [NAMES[i] for i in MULTI]
    data["hdr"] = [panorama_preview(panorama(HDR/"gpu"/(name+".hdr"))[0]) for name in data["skies"]]
    data["views"] = [[[picture(a) for a in group] for group in sky] for sky in views]
    data["errors"] = [[[picture(20*np.abs(a-group[-1])) for a in group[:3]] for group in sky] for sky in views]
    template = (Path(__file__).parent/"viewer_l48.html").read_text(encoding="utf8")
    html = template.replace("__DATA__", json.dumps(dict(**data, **result), separators=(",", ":"), allow_nan=False))
    (OUT/"compare.html").write_text(html, encoding="utf8")
    (OUT/"validation.json").write_text(json.dumps(result, indent=2, allow_nan=False)+"\n")
    if not reuse_timing:
        (OUT/"timing.csv").write_text((GPU/"timing.csv").read_text())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--reuse-timing", action="store_true", help="Keep the published full-material benchmark")
    publish(parser.parse_args().reuse_timing)
