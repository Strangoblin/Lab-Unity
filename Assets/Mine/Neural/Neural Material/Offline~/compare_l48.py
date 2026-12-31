"""Validate JointCheck, ForwardComparison and l48.py. Keep the original Metal checkpoint."""
import json
from pathlib import Path

import numpy as np
import torch

from compare import png
from compare_l47 import matrix
from l46 import ATLAS, LUMA, OUT as HDR, panorama, ROOT
from compare_l46 import panorama_preview
from l48 import OUT, CASES, NAMES, MODES

GPU = OUT/"gpu"
MULTI = [0, 5, 6, 8]
TIMED = ("PBRToon", "SlabL3", "Direct", "Probe", "AdaptiveL2", "JointL2",
         "CentersL4", "LightL4", "JointL4", "AdaptiveL4", "PBRToonSSS")


def fresh():
    common = [ATLAS, ROOT/"Runtime/JointL48.mat", ROOT/"Runtime/SharedLobes.shader",
              ROOT/"Editor/NeuralMaterialCheck.cs", ROOT/"Editor/JointCheck.cs"]
    common += list((ROOT/"Runtime").glob("*Lobe*.hlsl"))
    common += [ROOT/"Runtime"/name for name in ("LightRouting.hlsl", "JointRouting.hlsl",
               "L4Codes.hlsl", "L4Weights.hlsl", "L45Weights.hlsl", "SlabTransport.hlsl")]
    toon = ROOT.parents[1]/"Shaders/Render/PBRToon"
    captures = [
        (["device.txt", "motion.bin", "scans.bin", "views.bin", "choices.bin", "low.bin", "isolation.bin"],
         common + [ROOT/"Editor/StyleCheck.cs", ROOT/"Editor/LightRoutingImporter.cs"]),
        (["forward.txt", "forward.bin", "timing.csv"], common + [ROOT/"Editor/ForwardComparison.cs",
         ROOT/"Runtime/SingleSlab.mat", ROOT/"Runtime/SingleSlab.shader", *toon.glob("PBRToon*.hlsl"),
         toon/"PBRToon.shader", ROOT.parents[2]/"Textures/SSS_LUT.asset"]),
        (["reference.npy"], [ATLAS, ROOT/"Runtime/L4Weights.hlsl", ROOT/"Offline~/results/L4/fit.json",
         *(ROOT/"Offline~"/s for s in ("l48.py", "l46.py", "compare_l46.py", "compare_l47.py"))])]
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


def forward():
    frames = read("forward", 2, 5, 3, 384, 384)
    lit = frames[:, 1:]
    direct = lit-frames[:, :1]
    assert direct.min() >= -1e-5 and direct.mean((3, 4, 5)).min() > .001
    assert (np.abs(lit[1]-lit[0]).max((2, 3, 4)) > .001).all()
    luminance = (direct @ LUMA).mean((3, 4))
    assert np.abs(direct[:, :, 0]-direct[:, :, 1]).max() > .01
    gain = luminance[0, 0, 0]/luminance[0, 0]
    metrics = dict(yaw=[15, 60, 110, 155], pitch=15, modes=["PBRToon", "PBRToonSSS", "Probe"],
                   compression=[[0, 0], [.8, .35]], direct_frame_mean_y=luminance.tolist(),
                   fixed_display_gain=gain.tolist())
    shots = []
    for mode, data in enumerate((lit, direct.clip(0), direct.clip(0))):
        shots.append([[[picture(a*(gain[i] if mode == 2 else 1))
                        for i, a in enumerate(pair)] for pair in style] for style in data])
    return metrics, shots


def publish():
    fresh()
    result, data = validate()
    result["timing"] = benchmark(result["device"])
    result["forward"], data["shots"] = forward()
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
    (OUT/"timing.csv").write_text((GPU/"timing.csv").read_text())


if __name__ == "__main__":
    publish()
