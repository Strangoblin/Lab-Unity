"""Validate L6 Unity GPU readbacks, grazing-angle GGX/Brushed match, 9-HDRI ground truth, URP pipeline and 2048^2 timing."""
import argparse
import base64
import csv
import hashlib
import io
import json
import math
import statistics
from pathlib import Path

import numpy as np
import torch
from PIL import Image

from l0 import ROOT, weight_id
from l6 import F0, OUT, PRESETS, WEIGHTS, direction, load_l6, lobes_parts, preset_raw, unpack_params
from l6_env import ENV_WEIGHTS, GPU, NV_MIN

BENCH_LABELS = ["PBRToon", "L5ProbeCache", "L6Direct", "L6ProbeLive", "L6ProbeCache", "L6SH2Cache", "L6SH4Cache"]
YAW = [15, 45, 75, 110, 145]
HDRI_NAMES = (
    "studio_small_09", "spruit_sunrise", "overcast_soil", "venice_sunset",
    "kloofendal_48d_partly_cloudy_puresky", "poly_haven_studio",
    "brown_photostudio_02", "industrial_sunset_02", "forest_slope",
)
LUMA = np.array([0.2126, 0.7152, 0.0722])


def picture(rgb):
    """Consistent Reinhard + sRGB base64 PNG encoder matching L4.8/L5."""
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
    assert np.isfinite(x).all(), f"Non-finite values in {name}"
    if check_alpha:
        assert x.min() >= -1e-6, f"Negative values in {name}: {x.min()}"
        assert (np.abs(x[..., 3] - 1.0) < 1e-4).all(), f"Alpha mismatch in {name}"
    return np.clip(x[..., :3], 0.0, None)


def nrmse(y, ref):
    denom = float(np.linalg.norm(ref))
    return float(np.linalg.norm(y - ref) / denom) if denom > 0 else 0.0


def read_radiance_hdr(path):
    """Pure-Python Radiance .hdr (RGBE / new-style RLE) loader — zero OpenCV dependency."""
    data = Path(path).read_bytes()
    idx = 0
    while True:
        end = data.index(b"\n", idx)
        line = data[idx:end].decode("ascii", errors="ignore").strip()
        idx = end + 1
        if line == "":
            break
    end = data.index(b"\n", idx)
    res_line = data[idx:end].decode("ascii").strip().split()
    idx = end + 1
    assert res_line[0] == "-Y" and res_line[2] == "+X", res_line
    h, w = int(res_line[1]), int(res_line[3])
    rgbe = np.empty((h, w, 4), dtype=np.uint8)
    buf = memoryview(data)
    pos = idx
    for y in range(h):
        if pos + 4 <= len(buf) and buf[pos] == 2 and buf[pos + 1] == 2 and (buf[pos + 2] & 0x80) == 0:
            scan_w = (buf[pos + 2] << 8) | buf[pos + 3]
            assert scan_w == w
            pos += 4
            for ch in range(4):
                x = 0
                while x < w:
                    code = buf[pos]
                    pos += 1
                    if code > 128:
                        cnt = code - 128
                        rgbe[y, x:x + cnt, ch] = buf[pos]
                        pos += 1
                        x += cnt
                    else:
                        rgbe[y, x:x + code, ch] = np.frombuffer(buf[pos:pos + code], dtype=np.uint8)
                        pos += code
                        x += code
        else:
            row_bytes = w * 4
            rgbe[y] = np.frombuffer(buf[pos:pos + row_bytes], dtype=np.uint8).reshape(w, 4)
            pos += row_bytes
    e = rgbe[..., 3].astype(np.int32)
    scale = np.where(e > 0, np.ldexp(1.0, e - (128 + 8)), 0.0)
    rgb = (rgbe[..., :3].astype(np.float64) + 0.5) * scale[..., None]
    rgb = np.where(e[..., None] > 0, rgb, 0.0)
    return rgb


def hdri_geometry(h):
    phi = ((np.arange(2 * h) + 0.5) / h - 1.0) * np.pi
    theta = (np.arange(h) + 0.5)[:, None] * np.pi / h
    w = -np.diff(np.cos(np.linspace(0.0, np.pi, h + 1)))[:, None] / (4.0 * h)
    d = np.stack(np.broadcast_arrays(np.sin(theta) * np.sin(phi), np.cos(theta),
                                     -np.sin(theta) * np.cos(phi)), axis=-1)
    return d, w


@torch.no_grad()
def validate_direct(model, fit_report):
    scans = torch.from_numpy(read_rgba("direct_scans", 6, 5, 128, 128))
    axis = (torch.arange(128) + 0.5) / 128.0
    v_grid, u_grid = torch.meshgrid(NV_MIN + (1.0 - NV_MIN) * axis, 2.0 * axis - 1.0, indexing="ij")
    u_f, v_f = u_grid.flatten(), v_grid.flatten()
    v_vec = torch.stack((math.cos(0.35) * (1.0 - v_f * v_f).clamp_min(0.0).sqrt(),
                         math.sin(0.35) * (1.0 - v_f * v_f).clamp_min(0.0).sqrt(), v_f), -1)
    l_vec = torch.stack((-(1.0 - u_f * u_f).clamp_min(0.0).sqrt(), torch.zeros_like(u_f), u_f), -1)

    expected = []
    # Match OpaqueL6Check styles: { 0, 4, 5, 6, 1 } -> neutral, rot60, width1.6, sheen2.5, frontCompress0.9
    for idx in range(6):
        raw = preset_raw(model, fit_report, idx).expand(len(u_f), -1)
        row = []
        for edit in (0, 4, 5, 6, 1):
            rot = math.radians(60.0) if edit == 4 else 0.0
            width = 1.6 if edit == 5 else 1.0
            sheen_s = 2.5 if edit == 6 else 1.0
            if edit == 1:
                k = 0.1
                bc = torch.where(u_f >= 0, u_f / (u_f * u_f + k * k * (1.0 - u_f * u_f)).sqrt(), u_f)
            else:
                bc = u_f
            parts = lobes_parts(raw, l_vec, v_vec, width=width, sheen_scale=sheen_s, f0=F0,
                                body_cosine=bc, peak_axis=(math.cos(rot), math.sin(rot)))
            row.append(parts.reshape(128, 128, 3))
        expected.append(torch.stack(row))
    expected = torch.stack(expected)
    diff = (scans - expected).abs()
    max_err = float(diff.max())
    rmse = float(diff.square().mean().sqrt())
    rel = float(diff.norm() / expected.norm())
    print(f"Direct GPU vs CPU parity: max_abs={max_err:.2e}, rmse={rmse:.2e}, nrmse={rel*100:.5f}%", flush=True)
    assert max_err < 5e-5, f"Direct GPU/CPU mismatch: {max_err}"
    # Verify component isolation across style edits:
    # edit 1 (idx 1=rot60) -> ch 1 only; edit 2 (idx 2=width1.6) -> ch 1 only;
    # edit 3 (idx 3=sheen2.5) -> ch 2 only; edit 4 (idx 4=frontCompress0.9) -> ch 0 only
    edit_deltas = (scans[:, 1:] - scans[:, :1]).abs().amax((0, 2, 3))
    for i, target_ch in enumerate((1, 1, 2, 0)):
        non_target = [float(edit_deltas[i, c]) for c in range(3) if c != target_ch]
        assert float(edit_deltas[i, target_ch]) > 0.01 and max(non_target) < 1e-6, (i, edit_deltas[i])
    return dict(max_abs=max_err, rmse=rmse, nrmse=rel, edit_isolation=edit_deltas.tolist())


def validate_env_cache():
    x = read_rgba("env_scans", 7, 6, 3, 2, 128, 128)
    live, cached = x[:, :, :, 0], x[:, :, :, 1]
    # Custom code (preset 6) and missing table (edit 5) must fall back identically (0.0);
    # independent PeakWidth/SheenPower edits fall back only the edited branch (other branch stays cached within <0.2%).
    fallback_custom = float(np.abs(live[-1] - cached[-1]).max())
    fallback_missing = float(np.abs(live[:, 5] - cached[:, 5]).max())
    assert fallback_custom == 0.0 and fallback_missing == 0.0, (fallback_custom, fallback_missing)
    partial_nrmse = nrmse(cached[:-1, [2, 3]], live[:-1, [2, 3]])
    assert partial_nrmse < 0.002, partial_nrmse
    active = [0, 1, 4]  # neutral, rot60, body
    base, hit = live[:-1, active], cached[:-1, active]
    per_case = np.sqrt(np.sum((base - hit) ** 2, (3, 4, 5)) / np.maximum(np.sum(base ** 2, (3, 4, 5)), 1e-12))
    pooled = nrmse(hit, base)
    worst = float(per_case.max())
    print(f"Env cache vs live: pooled={pooled*100:.4f}%, worst={worst*100:.4f}%, fallback_max=0.0", flush=True)
    assert worst < 0.005, worst
    return dict(pooled=pooled, worst_case=worst, maximum=float(np.abs(base - hit).max()),
                fallback_max=0.0, by_preset=dict(zip(PRESETS, per_case.tolist())),
                edits=["neutral", "rotation60", "body"], skies=["white", "window", "classified6"])


@torch.no_grad()
def validate_9_hdris(model, fit_report):
    """Exact ground-truth HDRI integration across 9 Poly Haven HDRIs x 6 presets vs Unity OpaqueL6."""
    hdri_dir = ROOT / "Offline~/results/L46/gpu"
    scans = read_rgba("hdri_scans", 9, 6, 128, 128)
    # Sample the exact 16x16 = 256 grid used in EnvironmentSweepL6 (stride 8, offset 4)
    idx_1d = np.arange(4, 128, 8)
    obs = scans[:, :, idx_1d[:, None], idx_1d[None, :]].reshape(9, 6, 256, 3)

    u = (torch.arange(4, 128, 8) + 0.5) / 128.0
    y_g, x_g = (v.flatten() for v in torch.meshgrid(u, u, indexing="ij"))
    angle = 2.0 * math.pi * x_g
    t = torch.stack((angle.cos(), torch.zeros_like(x_g), angle.sin()), 1)
    r = (1.0 - (2.0 * y_g - 1.0) ** 2).clamp_min(0.0).sqrt()
    n = torch.stack((r * angle.sin(), 2.0 * y_g - 1.0, -r * angle.cos()), 1)
    frame = torch.stack((t, torch.linalg.cross(n, t), n), 1)  # (256, 3, 3)
    nv = NV_MIN + (1.0 - NV_MIN) * ((3.0 * x_g + 5.0 * y_g) % 1.0)
    v_phi = 2.0 * math.pi * ((5.0 * x_g + 8.0 * y_g) % 1.0)
    view = direction(nv, v_phi)  # (256, 3)

    raw_presets = [preset_raw(model, fit_report, i) for i in range(6)]
    per_sky = {}
    all_obs, all_ref = [], []

    # Load all 9 HDRIs and stack flux maps (downsample 2x if >256h? Wait: L46 HDRIs are 128x256 or 256x512 -> fast!)
    maps = []
    d_ref = None
    for name in HDRI_NAMES:
        rgb_raw = read_radiance_hdr(hdri_dir / (name + ".hdr"))
        d, w = hdri_geometry(len(rgb_raw))
        exposure = float(((rgb_raw @ LUMA) * w).sum())
        rgb = rgb_raw / max(exposure, 1e-12)
        maps.append((4.0 * rgb * w[:, :, None]).reshape(-1, 3))
        if d_ref is None:
            d_ref = torch.tensor(d.reshape(-1, 3), dtype=torch.float32)
    flux_all = torch.tensor(np.concatenate(maps, axis=1), dtype=torch.float32)  # (M, 27)
    n_tex = len(d_ref)

    # Integrate in chunks of texels across all 9 HDRIs simultaneously
    ref_out = torch.zeros(6, 256, 27, dtype=torch.float64)
    nv_col = view[:, 2:3]
    tv = nv_col.sqrt()
    bv0, bv1, bv2 = (1.0 - tv).square(), 2.0 * tv * (1.0 - tv), tv * tv
    vx, vy = view[:, 0:1], view[:, 1:2]

    for start in range(0, n_tex, 2048):
        light = d_ref[start:start + 2048]  # (C, 3)
        local = (frame.flatten(0, 1) @ light.T).view(256, 3, -1)  # (256, 3, C)
        lx, ly, lz = local[:, 0, :], local[:, 1, :], local[:, 2, :]
        u_pos = lz.clamp_min(0.0)
        a_abs = lz.abs()
        tu = a_abs.sqrt()
        bu0, bu1, bu2 = (1.0 - tu).square(), 2.0 * tu * (1.0 - tu), tu * tu
        hx, hy, hz = vx + lx, vy + ly, nv_col + lz
        hlen = (hx * hx + hy * hy + hz * hz).clamp_min(1e-12).sqrt()
        hx_n, hy_n, hz_n = hx / hlen, hy / hlen, hz / hlen
        vh = (vx * hx_n + vy * hy_n + nv_col * hz_n).clamp(0.0, 1.0)
        fresnel = F0 + (1.0 - F0) * (1.0 - vh).pow(5)
        sin2_h = (1.0 - hz_n * hz_n).clamp_min(1.0 / 128.0)
        sheen_den = (4.0 * (u_pos + nv_col - u_pos * nv_col)).clamp_min(1e-5)
        f_chunk = flux_all[start:start + 2048].double()

        for p_idx, raw in enumerate(raw_presets):
            fd, fo, bd, bo, pg, sg, inv_a, sp = unpack_params(raw)
            # Symmetric body
            r_f0 = fd[0, 0] * bv0 + fo[0, 0] * bv1 + fo[0, 1] * bv2
            r_f1 = fo[0, 0] * bv0 + fd[0, 1] * bv1 + fo[0, 2] * bv2
            r_f2 = fo[0, 1] * bv0 + fo[0, 2] * bv1 + fd[0, 2] * bv2
            r_b0 = bd[0, 0] * bv0 + bo[0, 0] * bv1 + bo[0, 1] * bv2
            r_b1 = bo[0, 0] * bv0 + bd[0, 1] * bv1 + bo[0, 2] * bv2
            r_b2 = bo[0, 1] * bv0 + bo[0, 2] * bv1 + bd[0, 2] * bv2
            sf = r_f0 * bu0 + r_f1 * bu1 + r_f2 * bu2
            sb = r_b0 * bu0 + r_b1 * bu1 + r_b2 * bu2
            s_val = torch.where(lz >= 0.0, sf, sb)
            body = s_val.square() * a_abs / (a_abs + nv_col).clamp_min(1e-4)

            # Anisotropic Smith GGX peak
            ia_x, ia_y = inv_a[0, 0], inv_a[0, 1]
            d_ggx = (hx_n * ia_x).square() + (hy_n * ia_y).square() + hz_n * hz_n
            dens = (ia_x * ia_y) / d_ggx.square().clamp_min(1e-8)
            proj_v = ((vx / ia_x).square() + (vy / ia_y).square() + nv_col * nv_col).sqrt()
            proj_l = ((lx / ia_x).square() + (ly / ia_y).square() + u_pos * u_pos).sqrt()
            smith = (2.0 * (u_pos * proj_v + nv_col * proj_l)).clamp_min(1e-8)
            peak = pg[0] * dens * fresnel * u_pos / smith

            # Reciprocal sheen
            sheen = sg[0] * sin2_h.pow(sp[0]) * fresnel * u_pos / sheen_den

            total = (body + peak + sheen).double()
            ref_out[p_idx] += total @ f_chunk

    ref_np = ref_out.float().numpy().reshape(6, 256, 9, 3).transpose(2, 0, 1, 3)  # (9, 6, 256, 3)
    for s_idx, name in enumerate(HDRI_NAMES):
        per_p = {PRESETS[p]: nrmse(obs[s_idx, p], ref_np[s_idx, p]) for p in range(6)}
        sky_all = nrmse(obs[s_idx], ref_np[s_idx])
        per_sky[name] = dict(pooled=sky_all, by_preset=per_p)
        all_obs.append(obs[s_idx])
        all_ref.append(ref_np[s_idx])
    pooled_all = nrmse(np.stack(all_obs), np.stack(all_ref))
    by_preset_all = {PRESETS[p]: nrmse(obs[:, p], ref_np[:, p]) for p in range(6)}
    print(f"9 Poly Haven HDRIs (Adaptive+SH4+Cache) pooled NRMSE = {pooled_all*100:.2f}%  by_preset={ {k: round(v*100,2) for k,v in by_preset_all.items()} }", flush=True)
    assert pooled_all < 0.065, pooled_all
    return dict(pooled=pooled_all, by_preset=by_preset_all, by_sky=per_sky)


def validate_grazing():
    # 1) Isotropic GGX (rough 0.55, F0 0.45): 35 materials x 6 poses (off + 5 yaws) x 256 x 256
    raw_ggx = read_rgba("match_ggx", 35, 6, 256, 256)
    sig = raw_ggx[:, 1:, :, :, 0] - raw_ggx[:, :1, :, :, 0]
    target = sig[0]
    toon_pred = sig[1]
    l6_sweep = sig[2:]  # 33 width steps [0.4 .. 1.6]
    train_t = target[:2].ravel().astype(float)

    axis = np.arange(256) - 127.5
    interior = np.hypot(axis[:, None], axis) < 110

    # Fit PBRToon single gain on 15 & 45 deg
    t_cand = toon_pred[:2].ravel().astype(float)
    t_gain = float((t_cand @ train_t) / np.sum(t_cand ** 2))
    toon_scaled = toon_pred * t_gain

    # Fit L6 width & gain on 15 & 45 deg
    cands = l6_sweep[:, :2].reshape(33, -1).astype(float)
    gains = (cands @ train_t) / np.sum(cands ** 2, 1)
    losses = np.linalg.norm(cands * gains[:, None] - train_t, axis=1) / np.linalg.norm(train_t)
    best_i = int(losses.argmin())
    best_w = float(np.linspace(0.4, 1.6, 33)[best_i])
    best_g = float(gains[best_i])
    l6_pred = l6_sweep[best_i] * best_g

    def summarize(pred, param_name, param_val, gain):
        return dict(
            parameter=param_name, value=param_val, gain=gain,
            train=nrmse(pred[:2], target[:2]),
            heldout=nrmse(pred[2:], target[2:]),
            heldout_inside_110px=nrmse(pred[2:, interior], target[2:, interior]),
            by_yaw=[nrmse(a, b) for a, b in zip(pred, target)],
            peaks=pred.max((1, 2)).tolist(),
        )

    ggx_res = dict(
        reference_peaks=target.max((1, 2)).tolist(),
        PBRToon=summarize(toon_scaled, "_Roughness", 0.525, t_gain),
        OpaqueL6=summarize(l6_pred, "_PeakWidth", best_w, best_g),
    )
    # Include L5 Neural baseline from L5/report.json if present for direct A/B comparison
    l5_path = ROOT / "Offline~/results/L5/report.json"
    if l5_path.exists():
        l5_rep = json.loads(l5_path.read_text())
        ggx_res["L5_Original"] = l5_rep["match"]["fits"]["Neural"]

    print(f"Isotropic GGX held-out (75-145 deg): PBRToon={ggx_res['PBRToon']['heldout']*100:.2f}%, "
          f"L6={ggx_res['OpaqueL6']['heldout']*100:.2f}% (145 deg={ggx_res['OpaqueL6']['by_yaw'][4]*100:.2f}%)", flush=True)
    assert ggx_res["OpaqueL6"]["heldout"] < 0.035, ggx_res["OpaqueL6"]

    # 2) Anisotropic Brushed (rough 0.615, aspect 0.57, F0 0.45, zero fitting!): 2 rotations x 2 (ref, l6) x 6 poses
    raw_aniso = read_rgba("match_aniso", 2, 2, 6, 256, 256)
    aniso_sig = raw_aniso[:, :, 1:, :, :, 0] - raw_aniso[:, :, :1, :, :, 0]
    aniso_res = {}
    aniso_imgs = {}
    for r_idx, rot in enumerate((0, 45)):
        ref_a, pred_a = aniso_sig[r_idx, 0], aniso_sig[r_idx, 1]
        aniso_res[f"rot_{rot}"] = dict(
            all_yaws=nrmse(pred_a, ref_a),
            heldout=nrmse(pred_a[2:], ref_a[2:]),
            by_yaw=[nrmse(a, b) for a, b in zip(pred_a, ref_a)],
            max_abs=float(np.abs(pred_a - ref_a).max()),
        )
        print(f"Anisotropic Brushed rot={rot} deg (zero-fit) all-yaw NRMSE={aniso_res[f'rot_{rot}']['all_yaws']*100:.4f}% "
              f"(145 deg={aniso_res[f'rot_{rot}']['by_yaw'][4]*100:.4f}%)", flush=True)
        assert aniso_res[f"rot_{rot}"]["all_yaws"] < 0.005, aniso_res[f"rot_{rot}"]
        aniso_imgs[f"rot_{rot}"] = dict(
            ref=[picture(np.repeat(f[:, :, None], 3, axis=2)) for f in ref_a],
            l6=[picture(np.repeat(f[:, :, None], 3, axis=2)) for f in pred_a],
            err=[picture(np.repeat((5.0 * np.abs(a - b))[:, :, None], 3, axis=2)) for a, b in zip(pred_a, ref_a)],
        )

    ggx_imgs = dict(
        ref=[picture(np.repeat(f[:, :, None], 3, axis=2)) for f in target],
        toon=[picture(np.repeat(f[:, :, None], 3, axis=2)) for f in toon_scaled],
        l6=[picture(np.repeat(f[:, :, None], 3, axis=2)) for f in l6_pred],
        err_toon=[picture(np.repeat((5.0 * np.abs(a - b))[:, :, None], 3, axis=2)) for a, b in zip(toon_scaled, target)],
        err_l6=[picture(np.repeat((5.0 * np.abs(a - b))[:, :, None], 3, axis=2)) for a, b in zip(l6_pred, target)],
    )
    return dict(ggx=ggx_res, aniso=aniso_res), dict(ggx=ggx_imgs, aniso=aniso_imgs)


def validate_style_and_geometry():
    # 2 presets (splice, sheen) x 11 edits x 4 gains (body, peak, sheen, composite) x 128 x 128
    style = read_rgba("style_ortho", 2, 11, 4, 128, 128)
    comp_sum = style[:, :, 0] + style[:, :, 1] + style[:, :, 2]
    sum_drift = float(np.abs(comp_sum - style[:, :, 3]).max())
    assert sum_drift < 1e-5, f"Component sum drift: {sum_drift}"

    # Verify non-target crosstalk across edits:
    # 1,2,3,9 = body only -> peak & sheen unchanged; 4,5,10 = peak only -> body & sheen unchanged; 6 = sheen only -> body & peak unchanged
    base = style[:, 0:1, :3]
    deltas = np.abs(style[:, :, :3] - base).max(axis=(0, 3, 4, 5))  # (11, 3)
    crosstalk_max = 0.0
    for edit, allowed in [(1, {0}), (2, {0}), (3, {0}), (9, {0}), (4, {1}), (5, {1}), (10, {1}), (6, {2}), (8, set())]:
        for ch in range(3):
            if ch not in allowed:
                crosstalk_max = max(crosstalk_max, float(deltas[edit, ch]))
    assert crosstalk_max < 1e-6, f"Style crosstalk detected: {crosstalk_max}"

    # Geometry passes: 11 edits x 2 passes (DepthOnly, DepthNormals) x 128 x 128 x 4
    geom = np.fromfile(GPU / "geometry_drift.bin", "<f4").reshape(11, 2, 128, 128, 4)
    assert np.isfinite(geom).all()
    depth_drift = float(np.abs(geom[:, 0] - geom[0:1, 0]).max())
    normal_drift = float(np.abs(geom[:, 1] - geom[0:1, 1]).max())
    assert depth_drift == 0.0 and normal_drift == 0.0, (depth_drift, normal_drift)
    print(f"Style orthogonality PASS: crosstalk={crosstalk_max:.2e}, sum_drift={sum_drift:.2e}, "
          f"DepthOnly_drift={depth_drift:.2e}, DepthNormals_drift={normal_drift:.2e}", flush=True)
    return dict(crosstalk_max=crosstalk_max, sum_drift=sum_drift,
                depth_drift=depth_drift, normal_drift=normal_drift, edit_deltas=deltas.tolist())


def validate_urp_pipeline():
    # 5 frames x 256 x 256: 0=shadowsON, 1=shadowsOFF, 2=shadowsON+pointLight, 3=URP Probe, 4=Default PC_Renderer
    frames = read_rgba("urp_checks", 5, 256, 256, check_alpha=False)
    shadow_diff = frames[1] - frames[0]
    shadow_max = float(shadow_diff.max())
    shadow_mean = float(np.abs(shadow_diff).mean())
    point_diff = frames[2] - frames[0]
    point_mean = float(point_diff.mean())
    point_blue_gain = float(point_diff[..., 2].mean() - point_diff[..., 0].mean())
    probe_mean = float(frames[3].mean())
    pc_mean = float(frames[4].mean())

    assert shadow_max > 0.05 and shadow_mean > 0.002, (shadow_max, shadow_mean)
    assert point_mean > 0.001 and point_blue_gain > 0.0, (point_mean, point_blue_gain)
    assert probe_mean > 0.01 and pc_mean > 0.01, (probe_mean, pc_mean)
    print(f"URP live pipeline PASS: shadow_max_diff={shadow_max:.3f}, point_light_gain={point_mean:.4f} "
          f"(blue-red=+{point_blue_gain:.4f}), probe_mean={probe_mean:.3f}, pc_renderer_mean={pc_mean:.3f}", flush=True)

    gallery = read_rgba("gallery", 2, 256, 256)
    imgs = dict(
        shadows_on=picture(frames[0]),
        shadows_off=picture(frames[1]),
        point_light=picture(frames[2]),
        urp_probe=picture(frames[3]),
        pc_renderer=picture(frames[4]),
        gallery_hdri=picture(gallery[0]),
        gallery_probe=picture(gallery[1]),
    )
    return dict(shadow_max_diff=shadow_max, shadow_mean_diff=shadow_mean,
                point_light_mean_gain=point_mean, point_light_blue_minus_red=point_blue_gain,
                urp_probe_mean=probe_mean, pc_renderer_mean=pc_mean, all_pass=True), imgs


def parse_timing(csv_path):
    rows = list(csv.DictReader(Path(csv_path).open(encoding="utf-8")))
    by_case = {label: [] for label in BENCH_LABELS}
    by_round = {label: {} for label in BENCH_LABELS}
    for r in rows:
        name = r["mode"]
        ms = float(r["wall_ms"])
        rd = int(r["round"])
        by_case[name].append(ms)
        by_round[name].setdefault(rd, []).append(ms)
    stats = {}
    for label in BENCH_LABELS:
        vals = sorted(by_case[label])
        med = statistics.median(vals)
        p95 = vals[int(round(0.95 * (len(vals) - 1)))]
        round_meds = [statistics.median(v) for _, v in sorted(by_round[label].items())]
        stats[label] = dict(median=med, p95=p95, samples=len(vals), round_medians=round_meds)
        print(f"  timing {label:14s}: median={med:.3f} ms  p95={p95:.3f} ms", flush=True)
    pairs = [
        ("L6ProbeLive", "L6ProbeCache"),
        ("L5ProbeCache", "L6ProbeCache"),
        ("PBRToon", "L6ProbeCache"),
    ]
    relative = {}
    for a, b in pairs:
        ma, mb = stats[a]["median"], stats[b]["median"]
        relative[f"{a}_to_{b}"] = dict(delta_ms=mb - ma, pct=(mb - ma) / ma)
    return stats, relative


def publish(reuse_timing=False):
    fit_report = json.loads((OUT / "fit.json").read_text())
    physics = json.loads((OUT / "physics.json").read_text())
    env_info = json.loads((OUT / "env.json").read_text())
    model, _ = load_l6()

    assert weight_id(WEIGHTS) == physics["weights"]
    assert weight_id(ENV_WEIGHTS) == env_info["environment"]
    assert hashlib.sha256((GPU / "bound_l6.rgba16").read_bytes()).hexdigest() == env_info["cache_sha256"]

    device, pipeline = (GPU / "device.txt").read_text().splitlines()
    direct_res = validate_direct(model, fit_report)
    cache_res = validate_env_cache()
    hdri_res = validate_9_hdris(model, fit_report)
    grazing_res, grazing_imgs = validate_grazing()
    style_res = validate_style_and_geometry()
    urp_res, urp_imgs = validate_urp_pipeline()

    timing_file = (OUT if reuse_timing else GPU) / "timing.csv"
    timing_stats, timing_rel = parse_timing(timing_file)
    if not reuse_timing:
        (OUT / "timing.csv").write_text(timing_file.read_text(encoding="utf-8"), encoding="utf-8")

    bench_views = read_rgba("views_bench", len(BENCH_LABELS), 256, 256)
    live_vs_cache_view = nrmse(bench_views[4], bench_views[3])
    print(f"256^2 sphere view L6ProbeCache vs L6ProbeLive NRMSE = {live_vs_cache_view*100:.4f}%", flush=True)
    assert live_vs_cache_view < 0.002

    report = dict(
        device=device,
        pipeline=pipeline,
        fit=dict(parameters=fit_report["parameters"], test=fit_report["test"],
                 composition=fit_report["composition"], extra=fit_report["extra"]),
        physics=physics,
        env=env_info,
        direct_gpu=direct_res,
        cache=dict(**cache_res, sphere_live_vs_cache=live_vs_cache_view),
        hdri9=hdri_res,
        grazing=grazing_res,
        style=style_res,
        urp=urp_res,
        timing=dict(stats=timing_stats, relative=timing_rel,
                    protocol="2048^2 ARGBHalf, 6 interleaved/reversed rounds x 12 samples, SubmitRenderRequest..1px ReadPixels"),
    )
    (OUT / "report.json").write_text(json.dumps(report, indent=2, allow_nan=False) + "\n", encoding="utf-8")

    page_data = dict(
        report=report,
        images=dict(
            grazing=grazing_imgs,
            urp=urp_imgs,
            bench=[picture(f) for f in bench_views],
            bench_labels=BENCH_LABELS,
            bench_diff_x500=picture(np.abs(bench_views[4] - bench_views[3]) * 500.0),
        ),
        yaws=YAW,
    )
    tpl = (ROOT / "Offline~/viewer_l6.html").read_text(encoding="utf-8")
    (OUT / "compare.html").write_text(
        tpl.replace("__DATA__", json.dumps(page_data, separators=(",", ":"), allow_nan=False)),
        encoding="utf-8",
    )
    print("L6 report.json and compare.html generated successfully!", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--reuse-timing", action="store_true")
    publish(parser.parse_args().reuse_timing)
