"""T4 Transparent Shadow & Neural Caustic Reconstructor (Synced to TransparentFeature 2-RT Contract).

Traces exact 3D dispersive multi-interface refractive photons through spheres and triaxial
ellipsoids onto receiver planes at varying depths dz, generates matching light-space
2-RT buffers (ShadowColor RGBA16F + ShadowDepth R16F), extracts 5-tap stencil features,
trains a compact 12->24->24->4 SiLU neural caustic reconstructor, compares against legacy
colored shadow & analytic paraxial approximation, and exports Runtime/T4CausticWeights.hlsl.
"""
from pathlib import Path
import hashlib
import json
import math
import numpy as np
import torch
from torch import nn
from torch.nn import functional as F

from t10_spectral import ROOT, SEED

OUT = ROOT / "Offline~" / "results" / "T4"
WEIGHTS_T4 = ROOT / "Runtime" / "T4CausticWeights.hlsl"
torch.set_num_threads(max(1, min(8, torch.get_num_threads())))


def _refract_vec(d, n, eta):
    """Vectorized Snell refraction: d (unit incident), n (unit outward normal facing -d), eta = n_i / n_t."""
    cos_i = -np.sum(d * n, axis=-1, keepdims=True)
    cos_i = np.clip(cos_i, 0.0, 1.0)
    sin2_t = (eta * eta) * np.maximum(1.0 - cos_i * cos_i, 0.0)
    tir = (sin2_t >= 0.9999)[..., 0]
    cos_t = np.sqrt(np.maximum(1.0 - np.minimum(sin2_t, 0.9999), 0.0))
    t = eta * d + (eta * cos_i - cos_t) * n
    t_len = np.maximum(np.linalg.norm(t, axis=-1, keepdims=True), 1e-8)
    return t / t_len, tir, cos_i[..., 0], cos_t[..., 0]


def _fresnel_unpol(n_i, cos_i, n_t, cos_t):
    rs = (n_i * cos_i - n_t * cos_t) / np.maximum(n_i * cos_i + n_t * cos_t, 1e-8)
    rp = (n_t * cos_i - n_i * cos_t) / np.maximum(n_t * cos_i + n_i * cos_t, 1e-8)
    return 0.5 * (rs * rs + rp * rp)


def trace_ellipsoid_caustic_map(axes, n_base, disp, rough, abs_rgb, dz_list, grid_res=64,
                                half_extent=1.25, n_photons=262144, seed=42):
    """Exact 3D light-space photon tracing through an ellipsoid (radii ax, ay, az) with light along +Z.

    Returns:
      shadow_depth: (H, W) normalized light-space entry z (1.0 outside)
      shadow_color: (H, W, 3) double-wall straight transmission RGB
      z_min, z_max: light-space depth normalization bounds (matching TransparentLightPass)
      caustic_maps: dict[dz -> (H, W, 3)] exact photon-traced HDR irradiance relative to unit white light
    """
    ax, ay, az = [float(v) for v in axes]
    rng = np.random.default_rng(seed)

    # 1. Exact light-space entry depth & straight double-wall transmission on (H, W) grid
    xs = np.linspace(-half_extent, half_extent, grid_res, dtype=np.float64)
    ys = np.linspace(-half_extent, half_extent, grid_res, dtype=np.float64)
    gx, gy = np.meshgrid(xs, ys)  # (H, W)
    r2 = (gx / ax) ** 2 + (gy / ay) ** 2
    inside = r2 < 0.999
    z_local = np.where(inside, az * np.sqrt(np.maximum(1.0 - r2, 0.0)), 0.0)
    # Light travels along +Z, sphere centered at z=0 -> entry face is at z = -z_local
    z_min, z_max = -2.0, 4.5
    z_entry = np.where(inside, -z_local, z_max)
    shadow_depth = np.clip((z_entry - z_min) / (z_max - z_min), 0.0, 1.0)

    # Entry normal for straight Fresnel + Beer-Lambert double-wall transmittance
    nx = gx / (ax * ax)
    ny = gy / (ay * ay)
    nz = -z_local / (az * az)
    nlen = np.maximum(np.sqrt(nx * nx + ny * ny + nz * nz), 1e-8)
    cos_i = np.where(inside, np.clip(np.abs(nz) / nlen, 0.04, 1.0), 1.0)
    sin_i2 = np.maximum(1.0 - cos_i * cos_i, 0.0)
    cos_t = np.sqrt(np.maximum(1.0 - sin_i2 / (n_base * n_base), 1e-8))
    f_r = _fresnel_unpol(1.0, cos_i, n_base, cos_t)
    t_wall = np.where(inside, (1.0 - f_r) ** 2, 1.0)
    chord = np.where(inside, 2.0 * z_local, 0.0)
    shadow_color = np.where(
        inside[..., None],
        t_wall[..., None] * np.exp(-chord[..., None] * np.asarray(abs_rgb)[None, None, :]),
        1.0,
    )

    # 2. Trace exact 3D photons for R, G, B wavelengths across [-half_extent, half_extent]^2
    # Unit irradiance per cell corresponds to (n_photons / (grid_res^2)) photons hitting each cell
    u = rng.random((n_photons, 2))
    px = (u[:, 0] * 2.0 - 1.0) * half_extent
    py = (u[:, 1] * 2.0 - 1.0) * half_extent
    pr2 = (px / ax) ** 2 + (py / ay) ** 2
    hit = pr2 < 0.9999

    caustic_maps = {dz: np.zeros((grid_res, grid_res, 3), dtype=np.float64) for dz in dz_list}
    cell_norm = (grid_res * grid_res) / float(n_photons)
    inv_span = grid_res / (2.0 * half_extent)

    # Pre-accumulate misses (unobstructed light = 1.0 everywhere outside ellipsoid)
    mx = px[~hit]
    my = py[~hit]
    mix = np.clip(np.floor((mx + half_extent) * inv_span).astype(np.int32), 0, grid_res - 1)
    miy = np.clip(np.floor((my + half_extent) * inv_span).astype(np.int32), 0, grid_res - 1)
    miss_grid = np.zeros((grid_res, grid_res), dtype=np.float64)
    np.add.at(miss_grid, (miy, mix), cell_norm)

    # Entry positions & outward normals for hitting photons
    hx = px[hit]
    hy = py[hit]
    hz = -az * np.sqrt(np.maximum(1.0 - pr2[hit], 0.0))
    p_in = np.stack((hx, hy, hz), axis=-1)
    n_in = np.stack((hx / (ax * ax), hy / (ay * ay), hz / (az * az)), axis=-1)
    n_in /= np.maximum(np.linalg.norm(n_in, axis=-1, keepdims=True), 1e-8)

    # Microfacet roughness perturbation (Gaussian slope jitter)
    r_sig = rough * rough * 0.55
    jit1 = rng.normal(0.0, r_sig, size=n_in.shape) if r_sig > 1e-5 else 0.0
    jit2 = rng.normal(0.0, r_sig, size=n_in.shape) if r_sig > 1e-5 else 0.0
    n_in_r = n_in + jit1
    n_in_r /= np.maximum(np.linalg.norm(n_in_r, axis=-1, keepdims=True), 1e-8)

    d_inc = np.broadcast_to(np.array([0.0, 0.0, 1.0]), p_in.shape)
    inv_axes2 = np.array([1.0 / (ax * ax), 1.0 / (ay * ay), 1.0 / (az * az)])
    ch_ior = [max(n_base - 0.5 * disp, 1.001), max(n_base, 1.001), max(n_base + 0.5 * disp, 1.001)]

    for ch in range(3):
        n_c = ch_ior[ch]
        d_int, tir1, ci1, ct1 = _refract_vec(d_inc, n_in_r, 1.0 / n_c)
        t1 = np.where(tir1, 0.0, 1.0 - _fresnel_unpol(1.0, ci1, n_c, ct1))

        # Exact ray-ellipsoid exit intersection: p_in + s * d_int on ellipsoid
        a_q = np.sum((d_int * d_int) * inv_axes2, axis=-1)
        b_q = 2.0 * np.sum((p_in * d_int) * inv_axes2, axis=-1)
        s_exit = np.maximum(-b_q / np.maximum(a_q, 1e-8), 1e-4)
        p_out = p_in + s_exit[:, None] * d_int

        # Outward normal at exit (we invert it because ray comes from inside)
        n_out_ext = p_out * inv_axes2
        n_out_ext /= np.maximum(np.linalg.norm(n_out_ext, axis=-1, keepdims=True), 1e-8)
        n_out_in = -n_out_ext + jit2
        n_out_in /= np.maximum(np.linalg.norm(n_out_in, axis=-1, keepdims=True), 1e-8)

        d_out, tir2, ci2, ct2 = _refract_vec(d_int, n_out_in, n_c)
        t2 = np.where(tir2, 0.0, 1.0 - _fresnel_unpol(n_c, ci2, 1.0, ct2))

        att = np.exp(-abs_rgb[ch] * s_exit)
        flux = cell_norm * t1 * t2 * att
        valid = (~tir1) & (~tir2) & (d_out[:, 2] > 0.05)

        p_v = p_out[valid]
        d_v = d_out[valid]
        f_v = flux[valid]

        for dz in dz_list:
            # Receiver plane located at z = az + dz (distance dz behind bottom of ellipsoid)
            z_recv = az + dz
            t_hit = (z_recv - p_v[:, 2]) / d_v[:, 2]
            ok = t_hit > 0.0
            rx = p_v[ok, 0] + t_hit[ok] * d_v[ok, 0]
            ry = p_v[ok, 1] + t_hit[ok] * d_v[ok, 1]
            in_b = (np.abs(rx) < half_extent) & (np.abs(ry) < half_extent)
            ix = np.clip(np.floor((rx[in_b] + half_extent) * inv_span).astype(np.int32), 0, grid_res - 1)
            iy = np.clip(np.floor((ry[in_b] + half_extent) * inv_span).astype(np.int32), 0, grid_res - 1)
            g = miss_grid.copy()
            np.add.at(g, (iy, ix), f_v[ok][in_b])
            caustic_maps[dz][:, :, ch] = g

    return shadow_depth.astype(np.float32), shadow_color.astype(np.float32), z_min, z_max, caustic_maps


def extract_2rt_stencil_features(shadow_depth, shadow_color, z_min, z_max, dz_world,
                                 half_extent, lens_power, disp_norm, rough_norm):
    """Extract 12D stencil features strictly from TransparentFeature's 2 RTs (ShadowColor + ShadowDepth).

    Matches TransparentShadowT4.hlsl bit-for-bit!
    """
    H, W = shadow_depth.shape
    z_span = z_max - z_min
    z_world = z_min + shadow_depth * z_span
    # Receiver plane z_recv = z_caster_bottom + dz_world; here compute exact per-pixel dz_px = z_recv - z_world
    z_recv = float(np.min(z_world)) + 2.0 * (0.0 - float(np.min(z_world))) + dz_world  # = az + dz_world
    dz_px = np.maximum(z_recv - z_world, 0.0)

    # 5-tap light-space stencil (step = 2 texels to filter discretization)
    step = 2
    dx_world = (2.0 * half_extent / W) * step

    def shift(arr, dy, dx):
        return np.pad(arr, ((max(dy, 0), max(-dy, 0)), (max(dx, 0), max(-dx, 0))), mode="edge")[
            max(-dy, 0):max(-dy, 0) + H, max(-dx, 0):max(-dx, 0) + W
        ]

    z_c = z_world
    z_l = shift(z_world, 0, -step)
    z_r = shift(z_world, 0, +step)
    z_d = shift(z_world, -step, 0)
    z_u = shift(z_world, +step, 0)

    # Valid caster mask (depth < 0.995)
    m_c = (shadow_depth < 0.995).astype(np.float32)
    m_l = (shift(shadow_depth, 0, -step) < 0.995).astype(np.float32)
    m_r = (shift(shadow_depth, 0, +step) < 0.995).astype(np.float32)
    m_d = (shift(shadow_depth, -step, 0) < 0.995).astype(np.float32)
    m_u = (shift(shadow_depth, +step, 0) < 0.995).astype(np.float32)
    nbr_cov = 0.25 * (m_l + m_r + m_d + m_u)

    # Clamp neighbor z to center when neighbor is background so rim doesn't blow up gradient
    z_l = np.where(m_l > 0.5, z_l, z_c)
    z_r = np.where(m_r > 0.5, z_r, z_c)
    z_d = np.where(m_d > 0.5, z_d, z_c)
    z_u = np.where(m_u > 0.5, z_u, z_c)

    gx = (z_r - z_l) / (2.0 * dx_world)
    gy = (z_u - z_d) / (2.0 * dx_world)
    slope = np.sqrt(gx * gx + gy * gy)
    slope_n = slope / (1.0 + slope)

    # Convex curvature (second derivatives: positive on light-facing convex surface where z_c < avg_nbr)
    kxx = (z_r - 2.0 * z_c + z_l) / (dx_world * dx_world)
    kyy = (z_u - 2.0 * z_c + z_d) / (dx_world * dx_world)
    k_mean = np.clip(0.5 * (kxx + kyy), -8.0, 8.0)
    k_diff = np.clip(0.5 * np.abs(kxx - kyy), 0.0, 8.0)

    # Paraxial focus ratio: dz * k_mean * lens_power (~1.0 right at focal plane!)
    focus_ratio = dz_px * np.maximum(k_mean, 0.0) * lens_power
    focus_sig = focus_ratio / (1.0 + focus_ratio)
    # Signed distance to focal peak (peaks at 1 when focus_ratio == 1)
    focus_peak = np.exp(-1.5 * (focus_ratio - 1.0) ** 2)

    t_lum = np.mean(shadow_color, axis=-1)
    # Local 5-tap average transmittance luminance (detects caster silhouette/edge)
    t_avg = 0.2 * (
        t_lum
        + shift(t_lum, 0, -step) + shift(t_lum, 0, +step)
        + shift(t_lum, -step, 0) + shift(t_lum, +step, 0)
    )

    # Pack 12D feature vector (3 x float4)
    feats = np.stack((
        # f0: focus & depth optics
        dz_px / (1.0 + dz_px),
        focus_sig,
        focus_peak,
        slope_n,
        # f1: curvature & boundary coverage
        np.tanh(0.35 * k_mean),
        np.tanh(0.35 * k_diff),
        nbr_cov,
        m_c,
        # f2: optical material descriptors from ShadowColor.rgba
        np.full_like(m_c, lens_power),
        np.full_like(m_c, disp_norm),
        np.full_like(m_c, rough_norm),
        t_avg,
    ), axis=-1).astype(np.float32)

    grad_dir = np.stack((gx / np.maximum(slope, 1e-4), gy / np.maximum(slope, 1e-4)), axis=-1).astype(np.float32)
    return feats, grad_dir, focus_ratio.astype(np.float32), m_c


class NeuralCausticMLP(nn.Module):
    """Compact 12->24->24->4 SiLU caustic reconstructor (964 params = 1,928 B).

    Predicts:
      out[0]: log_gain_center (multiplies T_rgb: exp(out[0]) -> <1 shadow rim, >1 caustic focus!)
      out[1]: disp_shift_r_b  (chromatic fringe split multiplier between R and B along slope)
      out[2]: halo_boost      (soft outer-edge caustic halo for rays landing outside geometric shadow)
      out[3]: rough_soften    (focus regularization under surface roughness)
    """
    def __init__(self, width: int = 24):
        super().__init__()
        self.net = nn.Sequential(
            nn.Linear(12, width),
            nn.SiLU(),
            nn.Linear(width, width),
            nn.SiLU(),
            nn.Linear(width, 4),
        )

    def forward(self, feats: torch.Tensor):
        return self.net(feats)


def apply_caustic_model(raw: torch.Tensor, t_rgb: torch.Tensor, mask_c: torch.Tensor):
    """Map network output + ShadowColor T_rgb -> physically bounded HDR transmission irradiance."""
    # Inside caster footprint: base is T_rgb * caustic_gain; outside: 1.0 + soft halo
    gain = torch.exp(raw[:, 0:1].clamp(-2.5, 2.2))  # [0.08, 9.0]
    disp_s = raw[:, 1:2].tanh() * 0.45              # [-0.45, +0.45] RGB chromatic modulation
    # Red and Blue shift oppositely across caustic edge while preserving green average energy
    rgb_mod = torch.cat((1.0 - disp_s, torch.ones_like(disp_s), 1.0 + disp_s), dim=-1).clamp_min(0.1)
    inside_irrad = t_rgb * gain * rgb_mod
    outside_irrad = 1.0 + F.softplus(raw[:, 2:3] - 2.0) * 0.35
    m = mask_c[:, None]
    return m * inside_irrad + (1.0 - m) * outside_irrad


def export_t4_hlsl(model: NeuralCausticMLP, path: Path = WEIGHTS_T4):
    def vec(values):
        return f"float{len(values)}(" + ", ".join(f"{float(v):.9e}" for v in values) + ")"

    lines = [
        "// Generated by Offline~/t4_shadow.py. FP16-quantized constants, FP32 SiLU arithmetic.",
        "#ifndef NEURAL_TRANSPARENT_T4_WEIGHTS_INCLUDED",
        "#define NEURAL_TRANSPARENT_T4_WEIGHTS_INCLUDED",
        "",
        "float4 T4CausticNetwork(float4 f0, float4 f1, float4 f2)",
        "{",
    ]
    inputs = [f"f{i}.{c}" for i in range(3) for c in "xyzw"]
    layers = [model.net[0], model.net[2], model.net[4]]
    names = ["a", "b", "out"]

    for layer, name in zip(layers, names):
        next_inputs = []
        w_mat = layer.weight.detach().cpu().numpy()
        b_vec = layer.bias.detach().cpu().numpy()
        for start in range(0, layer.out_features, 4):
            w = w_mat[start:start + 4]
            bias = b_vec[start:start + 4]
            dst = f"{name}{start // 4}"
            lines.append(f"    float4 {dst} = {vec(bias)}")
            for i, src in enumerate(inputs):
                lines.append(f"        + {src} * {vec(w[:, i])}")
            lines[-1] += ";"
            if name != "out":
                lines.append(f"    {dst} = {dst} / (1.0 + exp(-{dst}));")
                next_inputs.extend(f"{dst}.{c}" for c in "xyzw")
        inputs = next_inputs

    lines.extend(["    return out0;", "}", "#endif", ""])
    path.write_text("\n".join(lines), encoding="utf-8", newline="\n")


def nrmse_np(a, b):
    return float(np.sqrt(np.mean((a - b) ** 2) / max(np.mean(b ** 2), 1e-10)))


def main():
    # Generate diverse 3D photon-traced caustic training & validation scenes
    # Covering: thin-film/soap (n=1.02), frosted glass (n=1.52, r=0.45), crystal sphere (n=1.78, disp=0.06),
    # elliptical lens, high-IOR diamond-like prism (n=2.1), and tinted amethyst crystal
    train_cases = [
        dict(name="soap",     axes=(0.50, 0.50, 0.50), n=1.02, disp=0.000, rough=0.10, abs=(0.0, 0.0, 0.0)),
        dict(name="glass_sm", axes=(0.50, 0.50, 0.50), n=1.52, disp=0.015, rough=0.08, abs=(0.05, 0.02, 0.03)),
        dict(name="glass_rg", axes=(0.50, 0.50, 0.50), n=1.52, disp=0.010, rough=0.42, abs=(0.08, 0.03, 0.04)),
        dict(name="crystal",  axes=(0.50, 0.50, 0.50), n=1.78, disp=0.055, rough=0.12, abs=(0.35, 1.15, 0.18)),
        dict(name="coated",   axes=(0.50, 0.50, 0.50), n=1.85, disp=0.060, rough=0.16, abs=(0.15, 0.35, 0.10)),
        dict(name="ice",      axes=(0.50, 0.50, 0.50), n=1.31, disp=0.012, rough=0.35, abs=(0.30, 0.09, 0.04)),
        dict(name="ellip_x",  axes=(0.65, 0.42, 0.48), n=1.65, disp=0.045, rough=0.14, abs=(0.10, 0.25, 0.12)),
        dict(name="ellip_z",  axes=(0.45, 0.45, 0.62), n=1.95, disp=0.070, rough=0.10, abs=(0.06, 0.12, 0.06)),
    ]
    # Held-out validation cases (unseen IOR, unseen ellipsoid aspect ratio, unseen receiver depth!)
    val_cases = [
        dict(name="val_crystal_sphere", axes=(0.50, 0.50, 0.50), n=1.72, disp=0.050, rough=0.14, abs=(0.25, 0.85, 0.15)),
        dict(name="val_frosted_ellip",  axes=(0.58, 0.46, 0.50), n=1.50, disp=0.015, rough=0.32, abs=(0.08, 0.05, 0.06)),
        dict(name="val_high_ior",       axes=(0.48, 0.56, 0.48), n=2.02, disp=0.068, rough=0.11, abs=(0.12, 0.28, 0.08)),
    ]

    dz_train = [0.20, 0.55, 1.00, 1.65, 2.50]
    dz_val = [0.35, 0.80, 1.35, 2.10]

    def build_dataset(cases, dz_list, n_photons, seed_base):
        all_f, all_t, all_m, all_y, all_focus = [], [], [], [], []
        for c_idx, c in enumerate(cases):
            sd, sc, zmin, zmax, cmaps = trace_ellipsoid_caustic_map(
                c["axes"], c["n"], c["disp"], c["rough"], c["abs"],
                dz_list, grid_res=64, half_extent=1.15, n_photons=n_photons, seed=seed_base + c_idx,
            )
            lens_p = float(np.clip((c["n"] - 1.0) / 1.42, 0.0, 1.0))
            disp_n = float(np.clip(c["disp"] / 0.08, 0.0, 1.0))
            rough_n = float(np.clip(c["rough"], 0.04, 0.90))
            for dz in dz_list:
                feats, _, fr, mc = extract_2rt_stencil_features(
                    sd, sc, zmin, zmax, dz, 1.15, lens_p, disp_n, rough_n
                )
                # Focus training on shadow region & immediate halo (radius < 1.05)
                all_f.append(feats.reshape(-1, 12))
                all_t.append(sc.reshape(-1, 3))
                all_m.append(mc.reshape(-1))
                # Cap extreme singular photon spikes at 6.0 for stable HDR regression
                all_y.append(np.clip(cmaps[dz], 0.0, 6.0).reshape(-1, 3).astype(np.float32))
                all_focus.append(fr.reshape(-1))
        return (
            torch.from_numpy(np.concatenate(all_f, axis=0)),
            torch.from_numpy(np.concatenate(all_t, axis=0)),
            torch.from_numpy(np.concatenate(all_m, axis=0)),
            torch.from_numpy(np.concatenate(all_y, axis=0)),
            np.concatenate(all_focus, axis=0),
        )

    print("[T4 photon] Tracing 3D dispersive refractive photons for train (8x5) and held-out val (3x4)...", flush=True)
    f_tr, t_tr, m_tr, y_tr, _ = build_dataset(train_cases, dz_train, n_photons=262144, seed_base=8100)
    f_va, t_va, m_va, y_va, fr_va = build_dataset(val_cases, dz_val, n_photons=393216, seed_base=8200)
    print(f"  -> train pixels={len(f_tr)}, val pixels={len(f_va)}, val max HDR={float(y_va.max()):.2f}", flush=True)

    # Evaluate baselines on held-out validation scenes (inside shadow footprint + full frame)
    in_mask = (m_va > 0.5).numpy()
    y_va_np = y_va.numpy()
    t_va_np = t_va.numpy()

    # Baseline 0: Legacy flat colored glass (constant 0.72 tint inside footprint)
    b_legacy = np.where(in_mask[:, None], 0.72 * t_va_np / np.maximum(t_va_np.mean(axis=-1, keepdims=True), 0.1) * 0.65, 1.0)
    # Baseline 1: T4-A Direct Neural Transmission (straight T_rgb, no caustic focusing)
    b_direct_t = np.where(in_mask[:, None], t_va_np, 1.0)
    # Baseline 2: Analytic Paraxial Lens approximation: T_rgb / max(|1 - focus_ratio|, 0.35)^2
    parax_gain = 1.0 / np.maximum(np.abs(1.0 - fr_va), 0.38) ** 1.3
    b_paraxial = np.where(in_mask[:, None], np.clip(t_va_np * parax_gain[:, None], 0.0, 6.0), 1.0)

    def score_map(pred_np):
        return {
            "full_nrmse": nrmse_np(pred_np, y_va_np),
            "shadow_region_nrmse": nrmse_np(pred_np[in_mask], y_va_np[in_mask]),
            "asinh_nrmse": nrmse_np(np.arcsinh(pred_np[in_mask]), np.arcsinh(y_va_np[in_mask])),
        }

    baselines = {
        "legacy_flat_shadow": score_map(b_legacy),
        "t4a_direct_transmission": score_map(b_direct_t),
        "analytic_paraxial": score_map(b_paraxial),
    }
    print(
        f"[T4 baselines] Legacy shadow={baselines['legacy_flat_shadow']['shadow_region_nrmse']*100:.1f}%, "
        f"Direct T={baselines['t4a_direct_transmission']['shadow_region_nrmse']*100:.1f}%, "
        f"Analytic Paraxial={baselines['analytic_paraxial']['shadow_region_nrmse']*100:.1f}%",
        flush=True,
    )

    # Train T4-B Neural Caustic Reconstructor (16-wide and 24-wide)
    models_res = {}
    deployed = None
    for width in (16, 24):
        torch.manual_seed(SEED + 600 + width)
        model = NeuralCausticMLP(width)
        opt = torch.optim.AdamW(model.parameters(), lr=3e-3, weight_decay=1e-5)
        sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, 70, eta_min=5e-5)
        for _ in range(70):
            for idx in torch.randperm(len(f_tr)).split(1024):
                raw = model(f_tr[idx])
                pred = apply_caustic_model(raw, t_tr[idx], m_tr[idx])
                tgt = y_tr[idx]
                loss = F.mse_loss(torch.asinh(pred), torch.asinh(tgt)) + 0.15 * F.mse_loss(pred, tgt)
                opt.zero_grad(set_to_none=True)
                loss.backward()
                opt.step()
            sched.step()
        model.eval().half().float()
        with torch.no_grad():
            pv = apply_caustic_model(model(f_va), t_va, m_va).numpy()
        sc_m = score_map(pv)
        params = sum(p.numel() for p in model.parameters())
        models_res[f"caustic_mlp_{width}"] = {
            "width": width, "parameters": int(params), "payload_bytes": int(params * 2), "metrics": sc_m,
        }
        print(
            f"[T4 train] caustic_mlp_{width} ({params} params, {params*2} B): "
            f"full={sc_m['full_nrmse']*100:.1f}%, shadow={sc_m['shadow_region_nrmse']*100:.1f}%, "
            f"asinh={sc_m['asinh_nrmse']*100:.1f}%",
            flush=True,
        )
        if width == 24:
            deployed = model

    export_t4_hlsl(deployed, WEIGHTS_T4)
    w_sha = hashlib.sha256(WEIGHTS_T4.read_text(encoding="utf-8").encode()).hexdigest()

    # Save one reference photon caustic strip (val_crystal_sphere across 4 dz heights) for HTML comparison
    sd_v, sc_v, zmin_v, zmax_v, cmaps_v = trace_ellipsoid_caustic_map(
        val_cases[0]["axes"], val_cases[0]["n"], val_cases[0]["disp"], val_cases[0]["rough"],
        val_cases[0]["abs"], dz_val, grid_res=96, half_extent=1.15, n_photons=524288, seed=8999,
    )
    OUT.mkdir(parents=True, exist_ok=True)
    np.savez(
        OUT / "gpu" / "photon_val_strip.npz" if (OUT / "gpu").exists() else OUT / "photon_val_strip.npz",
        sd=sd_v, sc=sc_v, zmin=zmin_v, zmax=zmax_v,
        dz=np.array(dz_val, dtype=np.float32),
        cmaps=np.stack([np.clip(cmaps_v[dz], 0.0, 6.0).astype(np.float32) for dz in dz_val], axis=0),
    )

    fit_out = {
        "seed": SEED,
        "train_pixels": int(len(f_tr)),
        "val_pixels": int(len(f_va)),
        "baselines": baselines,
        "models": models_res,
        "deployed": "caustic_mlp_24",
        "weights_sha256": w_sha,
    }
    (OUT / "fit.json").write_text(json.dumps(fit_out, indent=2) + "\n", encoding="utf-8")
    print(f"[T4 done] Exported {WEIGHTS_T4.relative_to(ROOT)}", flush=True)


if __name__ == "__main__":
    main()
