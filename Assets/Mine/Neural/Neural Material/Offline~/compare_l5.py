"""Validate GPU readbacks, fit two front views and compare the held-out lights."""
import argparse
import hashlib
import json

import numpy as np
from compare_l48 import picture, timing_blocks
from l5 import ROOT, OUT, GPU, PRESETS, WEIGHTS, weight_id, smith_checks

LABELS = ["Probe", "ProbeCache", "SH2", "SH2Cache", "SH4", "SH4Cache"]
YAW = [15, 45, 75, 110, 145]


def verify(physics, reuse_timing):
    source = [ROOT/"Runtime"/name for name in ("L4Weights.hlsl", "L4Codes.hlsl", "L45Weights.hlsl",
        "LobeEnvironment.hlsl", "LobeTransport.hlsl", "LightRouting.hlsl", "LightRouting.l46sky",
        "SharedLobes.shader", "MomentsL5.mat", "PresetMoments.asset")]
    source += [ROOT/"Editor"/name for name in ("MomentCheck.cs", "ForwardComparison.cs",
               "NeuralMaterialCheck.cs", "MatchedGGX.shader", "StyleCheck.cs", "JointCheck.cs")]
    source += list((ROOT.parents[1]/"Shaders/Render/PBRToon").glob("PBRToon*.*hlsl"))
    source.append(ROOT.parents[1]/"Shaders/Render/PBRToon/PBRToon.shader")
    start = max(p.stat().st_mtime for p in source)
    outputs = ["match.bin", "flat-toon.bin", "grazing.bin", "width.bin", "scans.bin", "views.bin",
               "bound.rgba16", "device.txt"]
    if not reuse_timing:
        outputs.append("timing.csv")
    if min((GPU/name).stat().st_mtime for name in outputs) < start:
        raise ValueError("Refresh Check L5 after shader or capture changes")
    assert weight_id(WEIGHTS) == physics["environment"]
    assert weight_id(ROOT/"Runtime/L4Weights.hlsl") == physics["weights"]
    assert hashlib.sha256((GPU/"bound.rgba16").read_bytes()).hexdigest() == physics["cache_sha256"]


def rgba(name, *shape):
    x = np.fromfile(GPU/(name+".bin"), "<f4").reshape(*shape, 4)
    assert np.isfinite(x).all() and x.min() >= 0 and (x[..., 3] == 1).all()
    return x[..., :3]


def error(y, ref):
    return float(np.linalg.norm(y-ref)/np.linalg.norm(ref))


def matched():
    raw = np.fromfile(GPU/"match.bin", "<f4").reshape(67, 6, 256, 256)
    assert np.isfinite(raw).all() and raw.min() >= 0
    signal = raw[:, 1:]-raw[:, :1]
    assert signal.min() >= -1e-5 and signal.mean((2, 3)).min() > 0
    target = signal[0]
    train = target[:2].ravel().astype(float)
    # Report an additional fixed central crop to separate silhouette effects.
    axis = np.arange(256)-127.5
    interior = np.hypot(axis[:, None], axis) < 110
    rows = {}
    frames = [target]
    flat = np.fromfile(GPU/"flat-toon.bin", "<f4").reshape(33, 6, 256, 256)
    flat = flat[:, 1:]-flat[:, :1]
    diagnostic = rgba("grazing", 3, 33, 6, 256, 256)
    assert not diagnostic[:, :, 0].any()
    paths = ("clamped", "geometry", "teacher", "schlick", "smith", "symmetric", "analytic", "fixed")
    closure = diagnostic[2, :, 1:, :, :, 2]
    assert (closure == closure[0]).all() and error(closure[0], target) < .0001
    groups = {key: diagnostic[j//3, :, 1:, :, :, j%3] for j, key in enumerate(paths)}
    sweeps = [
            ("PBRToon", "_Roughness", .1, .9, signal[1:34]),
            ("Neural", "_PeakWidth", .4, 1.6, signal[34:]),
            ("flatToon", "_Roughness", .1, .9, flat)]
    sweeps.extend((key, "_PeakWidth", .4, 1.6, group) for key, group in groups.items())
    indices = {}
    for name, parameter, lo, hi, group in sweeps:
        assert np.isfinite(group).all() and group.min() >= -1e-5
        candidates = group[:, :2].reshape(33, -1).astype(float)
        gains = (candidates @ train)/np.sum(candidates**2, 1)
        losses = np.linalg.norm(candidates*gains[:, None]-train, axis=1)/np.linalg.norm(train)
        i = int(losses.argmin())
        indices[name] = i
        assert 0 < i < 32 and gains[i] > 0
        prediction = group[i]*gains[i]
        frames.append(prediction)
        rows[name] = dict(parameter=parameter, value=float(np.linspace(lo, hi, 33)[i]),
                          gain=float(gains[i]), train=float(losses[i]), heldout=error(prediction[2:], target[2:]),
                          heldout_inside_110px=error(prediction[2:, interior], target[2:, interior]),
                          peaks=prediction.max((1, 2)).tolist(),
                          by_yaw=[error(a, b) for a, b in zip(prediction, target)],
                          training_curve=losses.tolist())
    def image(a):
        return picture(np.repeat(a[:, :, None], 3, axis=2))
    images = [[image(frame) for frame in sequence] for sequence in frames]
    errors = [[image(5*np.abs(y-ref)) for y, ref in zip(sequence, target)] for sequence in frames[1:]]
    # Reuse the Schlick fit unchanged to isolate the visibility substitution.
    frozen = groups["smith"][indices["schlick"]]*rows["schlick"]["gain"]
    controls = dict(closure_vs_reference=error(closure[0], target),
                    smith_at_schlick_fit=error(frozen[2:], target[2:]),
                    network_vs_teacher_width_one=error(groups["geometry"][16], groups["teacher"][16]),
                    geometry_at_original_fit=error(groups["geometry"][indices["Neural"], 2:]*
                                                   rows["Neural"]["gain"], target[2:]))
    checks = smith_checks(rows)
    baseline = {name: rows.pop(name) for name in ("PBRToon", "Neural")}
    match = dict(pitch=15, yaw=YAW, training_yaw=YAW[:2], fits=baseline,
                 peaks=target.max((1, 2)).tolist())
    return match, dict(fits=rows, controls=controls, physics=checks), dict(
        images=images, errors=errors, image_keys=["reference", *baseline, *rows])


def cache(timing_file):
    x = rgba("scans", 7, 6, 3, 2, 128, 128)
    a, b = x[:, :, :, 0], x[:, :, :, 1]
    # Off-grid shapes, custom codes and missing tables must bypass interpolation.
    assert np.array_equal(a[-1], b[-1])
    assert np.array_equal(a[:, [2, 3, 5]], b[:, [2, 3, 5]])
    active = [0, 1, 4]
    baseline, cached = a[:-1, active], b[:-1, active]
    per_case = np.sqrt(np.sum((baseline-cached)**2, (3,4,5))/np.sum(baseline**2, (3,4,5)))
    assert 0 < per_case.max() < .003 and (per_case.max((1,2)) > 0).all()
    v = rgba("views", 3, 2, 256, 256)
    view_errors = [error(y, ref) for ref, y in v]
    assert max(view_errors) < .001
    stats, changes = timing_blocks(timing_file, LABELS, zip(LABELS[::2], LABELS[1::2]))
    assert all(max(t["center_range"])-min(t["center_range"]) < .001 for t in stats.values())
    images = [[picture(ref), picture(y), picture(abs(y-ref)*500)] for ref, y in v]
    return dict(worst_case=float(per_case.max()), maximum=float(abs(baseline-cached).max()),
                pooled=error(cached, baseline), fallback_max=0, views=view_errors,
                by_preset=dict(zip(PRESETS, per_case.tolist())),
                edits=["neutral", "rotation60", "body"], skies=["white", "window", "classified6"],
                timing=stats, relative=changes), images


def width():
    x = rgba("width", 3, 4, 2, 2, 128, 128)
    assert np.array_equal(x[:, :, 1, 0], x[:, :, 1, 1])
    assert np.array_equal(x[:, 1, :, 0], x[:, 1, :, 1])
    values = [.3, 1., 1.6, 2.5]
    peak = x[:, :, 0]
    expected = peak[:, :, 0]/np.array(values)[None, :, None, None, None]**2
    delta = float(np.abs(expected-peak[:, :, 1]).max())
    assert delta < 1e-5 and peak[:, :, 0].max((2,3,4)).min() > .001
    return dict(widths=values, peak_max=delta, other_max=0, neutral_max=0)


def publish(reuse_timing=False):
    physics = json.loads((OUT/"physics.json").read_text())
    verify(physics, reuse_timing)
    device, pipeline = (GPU/"device.txt").read_text().splitlines()
    match, grazing, data = matched()
    table, data["views"] = cache((OUT if reuse_timing else GPU)/"timing.csv")
    if reuse_timing:
        previous = json.loads((OUT/"report.json").read_text())
        assert (device, pipeline) == (previous["device"], previous["pipeline"])
        assert table["timing"] == previous["cache"]["timing"]
    report = dict(device=device, pipeline=pipeline, match=match, grazing=grazing, cache=table, compensation=width(),
                  benchmark=dict(size=2048, projection="perspective 32", light=[15,60,0], rounds=6,
                    prime=20, warmup=8, samples=12, metric="SubmitRenderRequest through 1px ReadPixels, ms"))
    print(match["fits"]["PBRToon"]["heldout"], match["fits"]["Neural"]["heldout"])
    print(table["worst_case"], table["views"], table["relative"])
    data.update(report, physics=physics)
    template = (ROOT/"Offline~/viewer_l5.html").read_text(encoding="utf8")
    (OUT/"compare.html").write_text(template.replace("__DATA__", json.dumps(data, separators=(",", ":"),
                                    allow_nan=False)), encoding="utf8")
    (OUT/"report.json").write_text(json.dumps(report, indent=2, allow_nan=False)+"\n")
    if not reuse_timing:
        (OUT/"timing.csv").write_text((GPU/"timing.csv").read_text())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--reuse-timing", action="store_true", help="Keep the published environment benchmark")
    publish(parser.parse_args().reuse_timing)
