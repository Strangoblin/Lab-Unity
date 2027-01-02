"""Validate Neural Ambient Unity GPU parity, dual-material showcase, 2048^2 Pareto timing and generate HTML."""
import base64
import csv
import io
import json
import math
import statistics
from pathlib import Path

import numpy as np
import torch
from PIL import Image

from a0_scene import OUT, ROOT
from a1_train import (
    SPATIAL_WEIGHTS_PATH, WEIGHTS_PATH, apply_dynamic_residual, eval_a0_analytic,
    eval_ambient_field, eval_far_sky_convolved, make_hybrid_features, normalize_pos,
    read_mlp_hlsl, unpack_field,
)

GPU = OUT / "gpu"
BENCH_LABELS = [
    "Opaque_L6Direct",
    "Opaque_A0Analytic",
    "Opaque_A1Spatial24",
    "Opaque_A1Hybrid24",
    "Opaque_L6ProbeCache",
    "Opaque_L6SH4Cache",
    "Trans_A1Hybrid24",
]


def picture(rgb):
    x = np.asarray(rgb, dtype=np.float32)
    x = np.flipud(np.clip(x, 0.0, None))
    mapped = x / (1.0 + x)
    srgb = np.where(mapped <= 0.0031308, 12.92 * mapped, 1.055 * np.power(np.clip(mapped, 0.0, 1.0), 1.0 / 2.4) - 0.055)
    img = Image.fromarray(np.clip(np.round(srgb * 255.0), 0, 255).astype(np.uint8), mode="RGB")
    buf = io.BytesIO()
    img.save(buf, format="PNG", optimize=True)
    return "data:image/png;base64," + base64.b64encode(buf.getvalue()).decode("ascii")


def read_rgba(name, *shape, check_alpha=True):
    x = np.fromfile(GPU / (name + ".bin"), "<f4").reshape(*shape, 4)
    assert np.isfinite(x).all(), f"Non-finite in {name}"
    if check_alpha:
        assert x.min() >= -1e-5, f"Negative in {name}: {x.min()}"
    return np.clip(x[..., :3], 0.0, None)


@torch.no_grad()
def validate_parity():
    scans = torch.from_numpy(read_rgba("parity_scans", 4, 2, 2, 128, 128))
    m_hybrid = read_mlp_hlsl(WEIGHTS_PATH, 12, 24)
    m_spatial = read_mlp_hlsl(SPATIAL_WEIGHTS_PATH, 4, 24)

    axis = (torch.arange(128) + 0.5) / 128.0
    v_g, u_g = torch.meshgrid(axis, axis, indexing="ij")
    u_f, v_f = u_g.flatten(), v_g.flatten()
    pos = torch.stack((-1.85 + 3.70 * u_f, 0.15 + 2.20 * v_f, 0.35 * torch.sin(2.0 * math.pi * u_f)), -1)
    phi = 2.0 * math.pi * u_f
    nz = 2.0 * v_f - 1.0
    nr = (1.0 - nz * nz).clamp_min(0.0).sqrt()
    dirs = torch.nn.functional.normalize(torch.stack((nr * phi.cos(), nz, nr * phi.sin()), -1), dim=-1)
    nrms = torch.nn.functional.normalize(torch.stack((0.4 * phi.cos(), torch.full_like(phi, 0.85), 0.4 * phi.sin()), -1), dim=-1)

    expected = torch.zeros_like(scans)
    for mode in range(4):
        for state in range(2):
            ao = torch.full((len(u_f),), 1.0 if state == 0 else 0.35)
            diff = torch.zeros(len(u_f), 3) if state == 0 else torch.tensor([0.2, 1.4, 0.35]).expand(len(u_f), -1)
            conf = torch.full((len(u_f),), 0.0 if state == 0 else 0.85)
            for r_idx, rough in enumerate((0.15, 0.85)):
                qd = dirs.unsqueeze(1)
                if mode == 0:
                    pred = eval_far_sky_convolved(qd, rough).squeeze(1)
                elif mode == 1:
                    pred = eval_a0_analytic(ao, diff, conf, qd, rough).squeeze(1)
                elif mode == 2:
                    pn = normalize_pos(pos)
                    raw = m_spatial(torch.cat((pn, torch.zeros(len(pn), 1)), -1))
                    near_iso, vis_bias, sky_open, dom_dir, dom_sharp, dom_col, _ = unpack_field(raw)
                    pred = eval_ambient_field(near_iso, vis_bias, sky_open, dom_dir, dom_sharp, dom_col, qd, rough).squeeze(1)
                else:
                    x = make_hybrid_features(pos, nrms, ao, diff, conf)
                    near_iso, vis_bias, sky_open, dom_dir, dom_sharp, dom_col, dyn_trust = unpack_field(m_hybrid(x))
                    near_iso, vis_bias = apply_dynamic_residual(near_iso, vis_bias, dom_col, dyn_trust, diff, ao, conf)
                    pred = eval_ambient_field(near_iso, vis_bias, sky_open, dom_dir, dom_sharp, dom_col, qd, rough).squeeze(1)
                expected[mode, state, r_idx] = pred.reshape(128, 128, 3)

    diff_t = (scans - expected).abs()
    max_abs = float(diff_t.max())
    rmse = float(diff_t.square().mean().sqrt())
    nrmse = float(diff_t.norm() / expected.norm())
    print(f"GPU vs CPU parity (all 4 modes x 2 SSGI states x 2 rough): max_abs={max_abs:.2e}, nrmse={nrmse*100:.5f}%", flush=True)
    assert max_abs < 5e-4, f"Parity mismatch: {max_abs}"
    return dict(max_abs=max_abs, rmse=rmse, nrmse=nrmse)


def validate_showcase():
    # 9 frames: [0..3] Alcove (Global, A0, Spatial24, Hybrid24+DynSSGI), [4..7] Courtyard, [8] PC_Renderer smoke
    frames = read_rgba("dual_showcase", 9, 256, 256, check_alpha=False)
    alcove_global = float(frames[0].mean())
    alcove_spatial = float(frames[2].mean())
    alcove_hybrid_dyn = float(frames[3].mean())
    courtyard_spatial = float(frames[6].mean())
    pc_smoke = float(frames[8].mean())

    # Green dynamic bounce gain in Alcove (Hybrid24 with green SSGI vs Spatial24 static)
    dyn_delta = frames[3] - frames[2]
    dyn_green_gain = float(dyn_delta[..., 1].mean() - 0.5 * (dyn_delta[..., 0].mean() + dyn_delta[..., 2].mean()))

    assert courtyard_spatial > alcove_spatial * 1.10, (courtyard_spatial, alcove_spatial)
    assert dyn_green_gain > 0.01, dyn_green_gain
    assert pc_smoke > 0.01, pc_smoke
    print(f"Dual-material showcase PASS: alcove_spatial={alcove_spatial:.3f} < courtyard_spatial={courtyard_spatial:.3f}, "
          f"dyn_green_gain=+{dyn_green_gain:.4f}, pc_renderer={pc_smoke:.3f}", flush=True)

    imgs = dict(
        alcove=[picture(frames[i]) for i in range(4)],
        courtyard=[picture(frames[4 + i]) for i in range(4)],
        pc_renderer=picture(frames[8]),
    )
    stats = dict(
        alcove_global_mean=alcove_global,
        alcove_spatial_mean=alcove_spatial,
        alcove_hybrid_dyn_mean=alcove_hybrid_dyn,
        courtyard_spatial_mean=courtyard_spatial,
        dyn_green_excess=dyn_green_gain,
        pc_renderer_mean=pc_smoke,
        all_pass=True,
    )
    return stats, imgs


def parse_timing(csv_path):
    rows = list(csv.DictReader(Path(csv_path).open(encoding="utf-8")))
    by_case = {label: [] for label in BENCH_LABELS}
    for r in rows:
        by_case[r["mode"]].append(float(r["wall_ms"]))
    stats = {}
    for label in BENCH_LABELS:
        vals = sorted(by_case[label])
        med = statistics.median(vals)
        p95 = vals[int(round(0.95 * (len(vals) - 1)))]
        stats[label] = dict(median=med, p95=p95, samples=len(vals))
        print(f"  timing {label:20s}: median={med:.3f} ms  p95={p95:.3f} ms", flush=True)
    return stats


def main():
    fit = json.loads((OUT / "fit.json").read_text(encoding="utf-8"))
    scene = json.loads((OUT / "scene_summary.json").read_text(encoding="utf-8"))
    device, pipeline = (GPU / "device.txt").read_text(encoding="utf-8").splitlines()
    parity = validate_parity()
    showcase_stats, showcase_imgs = validate_showcase()
    timing_stats = parse_timing(GPU / "timing.csv")
    (OUT / "timing.csv").write_text((GPU / "timing.csv").read_text(encoding="utf-8"), encoding="utf-8")

    report = dict(
        device=device,
        pipeline=pipeline,
        scene=scene,
        fit=fit,
        parity=parity,
        showcase=showcase_stats,
        timing=dict(stats=timing_stats,
                    protocol="2048^2 ARGBHalf, 6 interleaved/reversed rounds x 12 samples, SubmitRenderRequest..1px ReadPixels"),
    )
    (OUT / "report.json").write_text(json.dumps(report, indent=2, allow_nan=False) + "\n", encoding="utf-8")

    page_data = dict(report=report, images=showcase_imgs, bench_labels=BENCH_LABELS)
    tpl = (ROOT / "Offline~/viewer_a1.html").read_text(encoding="utf-8")
    (OUT / "compare.html").write_text(
        tpl.replace("__DATA__", json.dumps(page_data, separators=(",", ":"), allow_nan=False)),
        encoding="utf-8",
    )
    print("Neural Ambient A1-A2 report.json & compare.html generated!", flush=True)


if __name__ == "__main__":
    main()
