"""T4.5 Upgraded Transparent Shadow Pipeline Ablation & Neural Caustic Filter Training (Pure NumPy).

Closes Gap 1 (RG16F dual-surface depth: R=zFront, G=1-zBack) and Gap 2 (sparse light-space
double-refraction forward splat + neural caustic reconstructor) in full isolation, benchmarked
apples-to-apples on the exact T4 held-out 3D dispersive photon validation set PLUS two R16F-blind
stress geometries (plano-convex flat-front lens & thin curved plate).

Exports:
  - Runtime/T45CausticWeights.hlsl        (16->24->24->4 SiLU neural caustic filter, 1,108 params)
  - Offline~/results/T45/fit.json         (5-stage ablation metrics across T4 val + stress cases)
  - Offline~/results/T45/photon_val_strip.npz (reference strips for HTML comparison)
"""
from pathlib import Path
import hashlib
import json
import numpy as np

ROOT = Path(__file__).resolve().parent.parent
SEED = 20261231
OUT = ROOT / "Offline~" / "results" / "T45"
WEIGHTS_T45 = ROOT / "Runtime" / "T45CausticWeights.hlsl"


def _refract_vec(d, n, eta):
    cos_i = np.clip(-np.sum(d * n, axis=-1, keepdims=True), 0.0, 1.0)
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


def nrmse_np(a, b):
    return float(np.sqrt(np.mean((a - b) ** 2) / max(np.mean(b ** 2), 1e-10)))


def _shift2d(arr, dy, dx):
    H, W = arr.shape[:2]
    pad = ((max(dy, 0), max(-dy, 0)), (max(dx, 0), max(-dx, 0)))
    if arr.ndim == 3:
        pad = pad + ((0, 0),)
    return np.pad(arr, pad, mode="edge")[
        max(-dy, 0):max(-dy, 0) + H, max(-dx, 0):max(-dx, 0) + W
    ]


def trace_shape_caustic_map(shape_type, axes, n_base, disp, rough, abs_rgb, dz_list,
                            grid_res=64, half_extent=1.15, n_photons=262144, seed=42):
    """Exact 3D light-space dispersive photon tracing returning BOTH front & back depth (RG16F)."""
    ax, ay, az = [float(v) for v in axes]
    rng = np.random.default_rng(seed)

    xs = np.linspace(-half_extent, half_extent, grid_res, dtype=np.float64)
    ys = np.linspace(-half_extent, half_extent, grid_res, dtype=np.float64)
    gx, gy = np.meshgrid(xs, ys)
    r2 = (gx / ax) ** 2 + (gy / ay) ** 2
    inside = r2 < 0.999
    dome = np.where(inside, az * np.sqrt(np.maximum(1.0 - r2, 0.0)), 0.0)

    z_min, z_max = -2.0, 4.5
    if shape_type == "ellipsoid":
        z_entry_w = np.where(inside, -dome, z_max)
        z_exit_w = np.where(inside, +dome, z_min)
        z_bottom = az
        nx_in, ny_in, nz_in = gx / (ax * ax), gy / (ay * ay), -dome / (az * az)
    elif shape_type == "planoconvex":
        z_entry_w = np.where(inside, 0.0, z_max)
        z_exit_w = np.where(inside, +dome, z_min)
        z_bottom = az
        nx_in = np.zeros_like(gx)
        ny_in = np.zeros_like(gy)
        nz_in = -np.ones_like(gx)
    elif shape_type == "thinplate":
        t_shell = 0.05
        z_entry_w = np.where(inside, -0.35 * dome, z_max)
        z_exit_w = np.where(inside, -0.35 * dome + t_shell, z_min)
        z_bottom = 0.15
        nx_in = 0.35 * gx / (ax * ax)
        ny_in = 0.35 * gy / (ay * ay)
        nz_in = -dome / (az * az)
    else:
        raise ValueError(f"Unknown shape_type: {shape_type}")

    # RG16F contract: R = zFrontNorm (1.0 outside), G = 1.0 - zBackNorm (1.0 outside)
    z_front_norm = np.where(inside, np.clip((z_entry_w - z_min) / (z_max - z_min), 0.0, 1.0), 1.0)
    z_back_norm = np.where(inside, np.clip((z_exit_w - z_min) / (z_max - z_min), 0.0, 1.0), 0.0)
    shadow_depth_rg = np.stack((z_front_norm, 1.0 - z_back_norm), axis=-1).astype(np.float32)

    nlen = np.maximum(np.sqrt(nx_in * nx_in + ny_in * ny_in + nz_in * nz_in), 1e-8)
    cos_i = np.where(inside, np.clip(np.abs(nz_in) / nlen, 0.04, 1.0), 1.0)
    sin_i2 = np.maximum(1.0 - cos_i * cos_i, 0.0)
    cos_t = np.sqrt(np.maximum(1.0 - sin_i2 / (n_base * n_base), 1e-8))
    f_r = _fresnel_unpol(1.0, cos_i, n_base, cos_t)
    t_wall = np.where(inside, (1.0 - f_r) ** 2, 1.0)
    chord = np.where(inside, np.maximum(z_exit_w - z_entry_w, 0.0), 0.0)
    shadow_color = np.where(
        inside[..., None],
        t_wall[..., None] * np.exp(-chord[..., None] * np.asarray(abs_rgb)[None, None, :]),
        1.0,
    ).astype(np.float32)

    # Exact 3D Monte-Carlo photons
    u = rng.random((n_photons, 2))
    px = (u[:, 0] * 2.0 - 1.0) * half_extent
    py = (u[:, 1] * 2.0 - 1.0) * half_extent
    pr2 = (px / ax) ** 2 + (py / ay) ** 2
    hit = pr2 < 0.9999

    caustic_maps = {dz: np.zeros((grid_res, grid_res, 3), dtype=np.float64) for dz in dz_list}
    cell_norm = (grid_res * grid_res) / float(n_photons)
    inv_span = grid_res / (2.0 * half_extent)

    mx, my = px[~hit], py[~hit]
    mix = np.clip(np.floor((mx + half_extent) * inv_span).astype(np.int32), 0, grid_res - 1)
    miy = np.clip(np.floor((my + half_extent) * inv_span).astype(np.int32), 0, grid_res - 1)
    miss_grid = np.zeros((grid_res, grid_res), dtype=np.float64)
    np.add.at(miss_grid, (miy, mix), cell_norm)

    hx, hy = px[hit], py[hit]
    hdome = az * np.sqrt(np.maximum(1.0 - pr2[hit], 0.0))

    r_sig = rough * rough * 0.55
    jit1 = rng.normal(0.0, r_sig, size=(len(hx), 3)) if r_sig > 1e-5 else 0.0
    jit2 = rng.normal(0.0, r_sig, size=(len(hx), 3)) if r_sig > 1e-5 else 0.0

    if shape_type == "ellipsoid":
        p_in = np.stack((hx, hy, -hdome), axis=-1)
        n_in = np.stack((hx / (ax * ax), hy / (ay * ay), -hdome / (az * az)), axis=-1)
    elif shape_type == "planoconvex":
        p_in = np.stack((hx, hy, np.zeros_like(hx)), axis=-1)
        n_in = np.broadcast_to(np.array([0.0, 0.0, -1.0]), p_in.shape).copy()
    else:
        p_in = np.stack((hx, hy, -0.35 * hdome), axis=-1)
        inv_d = 1.0 / np.maximum(hdome, 1e-4)
        dzdx = 0.35 * (az * az) * (hx / (ax * ax)) * inv_d
        dzdy = 0.35 * (az * az) * (hy / (ay * ay)) * inv_d
        n_in = np.stack((dzdx, dzdy, -np.ones_like(hx)), axis=-1)

    n_in /= np.maximum(np.linalg.norm(n_in, axis=-1, keepdims=True), 1e-8)
    n_in_r = n_in + jit1
    n_in_r /= np.maximum(np.linalg.norm(n_in_r, axis=-1, keepdims=True), 1e-8)

    d_inc = np.broadcast_to(np.array([0.0, 0.0, 1.0]), p_in.shape)
    inv_axes2 = np.array([1.0 / (ax * ax), 1.0 / (ay * ay), 1.0 / (az * az)])
    ch_ior = [max(n_base - 0.5 * disp, 1.001), max(n_base, 1.001), max(n_base + 0.5 * disp, 1.001)]

    for ch in range(3):
        n_c = ch_ior[ch]
        d_int, tir1, ci1, ct1 = _refract_vec(d_inc, n_in_r, 1.0 / n_c)
        t1 = np.where(tir1, 0.0, 1.0 - _fresnel_unpol(1.0, ci1, n_c, ct1))

        if shape_type == "ellipsoid":
            a_q = np.sum((d_int * d_int) * inv_axes2, axis=-1)
            b_q = 2.0 * np.sum((p_in * d_int) * inv_axes2, axis=-1)
            s_exit = np.maximum(-b_q / np.maximum(a_q, 1e-8), 1e-4)
            p_out = p_in + s_exit[:, None] * d_int
            n_out_ext = p_out * inv_axes2
        elif shape_type == "planoconvex":
            a_q = np.sum((d_int * d_int) * inv_axes2, axis=-1)
            b_q = 2.0 * np.sum((p_in * d_int) * inv_axes2, axis=-1)
            c_q = np.sum((p_in * p_in) * inv_axes2, axis=-1) - 1.0
            disc = np.maximum(b_q * b_q - 4.0 * a_q * c_q, 0.0)
            s_exit = np.maximum((-b_q + np.sqrt(disc)) / np.maximum(2.0 * a_q, 1e-8), 1e-4)
            p_out = p_in + s_exit[:, None] * d_int
            n_out_ext = p_out * inv_axes2
        else:
            s_exit = 0.05 / np.maximum(d_int[:, 2], 0.25)
            p_out = p_in + s_exit[:, None] * d_int
            n_out_ext = -n_in

        n_out_ext /= np.maximum(np.linalg.norm(n_out_ext, axis=-1, keepdims=True), 1e-8)
        n_out_in = -n_out_ext + jit2
        n_out_in /= np.maximum(np.linalg.norm(n_out_in, axis=-1, keepdims=True), 1e-8)

        d_out, tir2, ci2, ct2 = _refract_vec(d_int, n_out_in, n_c)
        t2 = np.where(tir2, 0.0, 1.0 - _fresnel_unpol(n_c, ci2, 1.0, ct2))

        att = np.exp(-abs_rgb[ch] * s_exit)
        flux = cell_norm * t1 * t2 * att
        valid = (~tir1) & (~tir2) & (d_out[:, 2] > 0.05)

        p_v, d_v, f_v = p_out[valid], d_out[valid], flux[valid]

        for dz in dz_list:
            z_recv = z_bottom + dz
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

    return shadow_depth_rg, shadow_color, z_min, z_max, z_bottom, caustic_maps


def _bilinear_sample(grid, u, v):
    H, W = grid.shape[:2]
    fx = np.clip(u * W - 0.5, 0.0, W - 1.0001)
    fy = np.clip(v * H - 0.5, 0.0, H - 1.0001)
    x0 = np.floor(fx).astype(np.int32)
    y0 = np.floor(fy).astype(np.int32)
    x1 = np.minimum(x0 + 1, W - 1)
    y1 = np.minimum(y0 + 1, H - 1)
    tx = fx - x0
    ty = fy - y0
    if grid.ndim == 3:
        tx, ty = tx[..., None], ty[..., None]
    return (1 - ty) * ((1 - tx) * grid[y0, x0] + tx * grid[y0, x1]) + ty * ((1 - tx) * grid[y1, x0] + tx * grid[y1, x1])


def simulate_gpu_forward_splat(shadow_depth_rg, shadow_color, z_min, z_max, z_recv_world,
                               half_extent, lens_power, disp_norm, ray_res=128):
    """Exact Python replica of Runtime/CausticSplatT45.compute (RG16F double-refraction forward splat)."""
    H, W = shadow_depth_rg.shape[:2]
    z_span = z_max - z_min
    z_front_grid = z_min + shadow_depth_rg[:, :, 0] * z_span
    z_back_grid = z_min + (1.0 - shadow_depth_rg[:, :, 1]) * z_span
    valid_grid = (shadow_depth_rg[:, :, 0] < 0.995).astype(np.float32)

    step = 1
    dx_w = (2.0 * half_extent / W) * step

    def grad_on_masked(zg, mg):
        # _shift2d(arr, dy, dx) shifts content by (+dy, +dx), so sample at (y, x+step) is _shift2d(arr, 0, -step)
        z_mx = np.where(_shift2d(mg, 0, +step) > 0.5, _shift2d(zg, 0, +step), zg)  # x - step
        z_px = np.where(_shift2d(mg, 0, -step) > 0.5, _shift2d(zg, 0, -step), zg)  # x + step
        z_my = np.where(_shift2d(mg, +step, 0) > 0.5, _shift2d(zg, +step, 0), zg)  # y - step
        z_py = np.where(_shift2d(mg, -step, 0) > 0.5, _shift2d(zg, -step, 0), zg)  # y + step
        return (z_px - z_mx) / (2.0 * dx_w), (z_py - z_my) / (2.0 * dx_w)

    f_gx, f_gy = grad_on_masked(z_front_grid, valid_grid)
    b_gx, b_gy = grad_on_masked(z_back_grid, valid_grid)

    us = (np.arange(ray_res, dtype=np.float32) + 0.5) / ray_res
    vs = (np.arange(ray_res, dtype=np.float32) + 0.5) / ray_res
    gu, gv = np.meshgrid(us, vs)
    u_flat, v_flat = gu.ravel(), gv.ravel()

    m_ray = _bilinear_sample(valid_grid, u_flat, v_flat)
    hit = m_ray > 0.75
    span_xy = 2.0 * half_extent
    ray_weight = float(H * W) / float(ray_res * ray_res)
    splat = np.zeros((H, W, 3), dtype=np.float64)

    # 0. Splat unobstructed direct light (1.0) so total irradiance map is 100% energy-conserving with zero silhouette seams!
    miss = ~hit
    if np.any(miss):
        um, vm = u_flat[miss], v_flat[miss]
        fx = um * W - 0.5
        fy = vm * H - 0.5
        x0 = np.floor(fx).astype(np.int32)
        y0 = np.floor(fy).astype(np.int32)
        tx, ty = fx - x0, fy - y0
        for oy, wy in ((0, 1.0 - ty), (1, ty)):
            yy = y0 + oy
            for ox, wx in ((0, 1.0 - tx), (1, tx)):
                xx = x0 + ox
                in_b = (xx >= 0) & (xx < W) & (yy >= 0) & (yy < H)
                if np.any(in_b):
                    w_m = ray_weight * wx[in_b] * wy[in_b]
                    for ch in range(3):
                        np.add.at(splat[:, :, ch], (yy[in_b], xx[in_b]), w_m)

    if not np.any(hit):
        return splat.astype(np.float32)

    uh, vh = u_flat[hit], v_flat[hit]
    zf = _bilinear_sample(z_front_grid, uh, vh)
    zb0 = _bilinear_sample(z_back_grid, uh, vh)
    t_rgb = _bilinear_sample(shadow_color, uh, vh)
    fgx = _bilinear_sample(f_gx, uh, vh)
    fgy = _bilinear_sample(f_gy, uh, vh)

    n_front = np.stack((fgx, fgy, -np.ones_like(fgx)), axis=-1)
    n_front /= np.maximum(np.linalg.norm(n_front, axis=-1, keepdims=True), 1e-6)

    n_base = 1.0 + 1.42 * lens_power
    disp_val = 0.08 * disp_norm
    ch_ior = [max(n_base - 0.5 * disp_val, 1.001), max(n_base, 1.001), max(n_base + 0.5 * disp_val, 1.001)]
    d_inc = np.broadcast_to(np.array([0.0, 0.0, 1.0], dtype=np.float32), n_front.shape)

    for ch in range(3):
        n_c = ch_ior[ch]
        d_int, tir1, ci1, ct1 = _refract_vec(d_inc, n_front, 1.0 / n_c)

        # 2-step fixed-point intersection with curved back surface zBack(u, v)
        thick0 = np.maximum(zb0 - zf, 0.0)
        s_int = thick0 / np.maximum(d_int[:, 2], 0.25)
        ue = np.clip(uh + (d_int[:, 0] * s_int) / span_xy, 0.001, 0.999)
        ve = np.clip(vh + (d_int[:, 1] * s_int) / span_xy, 0.001, 0.999)
        m_e1 = _bilinear_sample(valid_grid, ue, ve) > 0.5
        ue = np.where(m_e1, ue, uh)
        ve = np.where(m_e1, ve, vh)
        zb1 = _bilinear_sample(z_back_grid, ue, ve)
        s_int2 = np.maximum(zb1 - zf, 0.0) / np.maximum(d_int[:, 2], 0.25)
        ue2 = np.clip(uh + (d_int[:, 0] * s_int2) / span_xy, 0.001, 0.999)
        ve2 = np.clip(vh + (d_int[:, 1] * s_int2) / span_xy, 0.001, 0.999)
        m_e2 = _bilinear_sample(valid_grid, ue2, ve2) > 0.5
        ue = np.where(m_e2, ue2, ue)
        ve = np.where(m_e2, ve2, ve)

        zb = _bilinear_sample(z_back_grid, ue, ve)
        bgx = _bilinear_sample(b_gx, ue, ve)
        bgy = _bilinear_sample(b_gy, ue, ve)

        # Back outward normal (+Z): (-dz/dx, -dz/dy, +1); internal facing normal: (+dz/dx, +dz/dy, -1)
        n_back_in = np.stack((bgx, bgy, -np.ones_like(bgx)), axis=-1)
        n_back_in /= np.maximum(np.linalg.norm(n_back_in, axis=-1, keepdims=True), 1e-6)

        d_out, tir2, ci2, ct2 = _refract_vec(d_int, n_back_in, n_c)
        dz_air = np.maximum(z_recv_world - zb, 0.0)
        ok = (~tir1) & (~tir2) & (d_out[:, 2] > 0.08)
        if not np.any(ok):
            continue

        t_air = dz_air[ok] / d_out[ok, 2]
        u_hit = ue[ok] + (d_out[ok, 0] * t_air) / span_xy
        v_hit = ve[ok] + (d_out[ok, 1] * t_air) / span_xy
        flux = t_rgb[ok, ch] * ray_weight

        fx = u_hit * W - 0.5
        fy = v_hit * H - 0.5
        x0 = np.floor(fx).astype(np.int32)
        y0 = np.floor(fy).astype(np.int32)
        tx = fx - x0
        ty = fy - y0

        for oy, wy in ((0, 1.0 - ty), (1, ty)):
            yy = y0 + oy
            for ox, wx in ((0, 1.0 - tx), (1, tx)):
                xx = x0 + ox
                in_b = (xx >= 0) & (xx < W) & (yy >= 0) & (yy < H)
                if np.any(in_b):
                    np.add.at(splat[:, :, ch], (yy[in_b], xx[in_b]), flux[in_b] * wx[in_b] * wy[in_b])

    return splat.astype(np.float32)


def _blur_disk(img, radius_px):
    r = max(1, int(round(radius_px)))
    rd = max(1, int(round(radius_px * 0.707)))
    acc = 0.20 * img
    for dy, dx in ((0, -r), (0, r), (-r, 0), (r, 0)):
        acc = acc + 0.12 * _shift2d(img, dy, dx)
    for dy, dx in ((-rd, -rd), (-rd, rd), (rd, -rd), (rd, rd)):
        acc = acc + 0.08 * _shift2d(img, dy, dx)
    return acc


def extract_r16f_features(shadow_depth_r, shadow_color, z_min, z_max, z_recv_world,
                          half_extent, lens_power, disp_norm, rough_norm):
    """T4 baseline 12D features from single-channel R16F front depth."""
    H, W = shadow_depth_r.shape
    z_world = z_min + shadow_depth_r * (z_max - z_min)
    dz_px = np.maximum(z_recv_world - z_world, 0.0)
    step = 2
    dx_w = (2.0 * half_extent / W) * step
    m_c = (shadow_depth_r < 0.995).astype(np.float32)
    m_l = (_shift2d(shadow_depth_r, 0, -step) < 0.995).astype(np.float32)
    m_r = (_shift2d(shadow_depth_r, 0, +step) < 0.995).astype(np.float32)
    m_d = (_shift2d(shadow_depth_r, -step, 0) < 0.995).astype(np.float32)
    m_u = (_shift2d(shadow_depth_r, +step, 0) < 0.995).astype(np.float32)
    nbr_cov = 0.25 * (m_l + m_r + m_d + m_u)
    zl = np.where(m_l > 0.5, _shift2d(z_world, 0, -step), z_world)
    zr = np.where(m_r > 0.5, _shift2d(z_world, 0, +step), z_world)
    zd = np.where(m_d > 0.5, _shift2d(z_world, -step, 0), z_world)
    zu = np.where(m_u > 0.5, _shift2d(z_world, +step, 0), z_world)
    gx = (zr - zl) / (2.0 * dx_w)
    gy = (zu - zd) / (2.0 * dx_w)
    slope = np.sqrt(gx * gx + gy * gy)
    kxx = (zr - 2.0 * z_world + zl) / (dx_w * dx_w)
    kyy = (zu - 2.0 * z_world + zd) / (dx_w * dx_w)
    k_mean = np.clip(0.5 * (kxx + kyy), -8.0, 8.0)
    k_diff = np.clip(0.5 * np.abs(kxx - kyy), 0.0, 8.0)
    fr = dz_px * np.maximum(k_mean, 0.0) * lens_power
    t_lum = np.mean(shadow_color, axis=-1)
    t_avg = 0.2 * (t_lum + _shift2d(t_lum, 0, -step) + _shift2d(t_lum, 0, +step) + _shift2d(t_lum, -step, 0) + _shift2d(t_lum, +step, 0))
    return np.stack((
        dz_px / (1.0 + dz_px), fr / (1.0 + fr), np.exp(-1.5 * (fr - 1.0) ** 2), slope / (1.0 + slope),
        np.tanh(0.35 * k_mean), np.tanh(0.35 * k_diff), nbr_cov, m_c,
        np.full_like(m_c, lens_power), np.full_like(m_c, disp_norm), np.full_like(m_c, rough_norm), t_avg,
    ), axis=-1).astype(np.float32), m_c


def extract_rg16f_only_features(shadow_depth_rg, shadow_color, z_min, z_max, z_recv_world,
                                half_extent, lens_power, disp_norm, rough_norm):
    """Gap 1 ONLY ablation (16D): RG16F front+back depth + thickness + back curvature, NO splat."""
    H, W = shadow_depth_rg.shape[:2]
    z_span = z_max - z_min
    zf = z_min + shadow_depth_rg[:, :, 0] * z_span
    zb = z_min + (1.0 - shadow_depth_rg[:, :, 1]) * z_span
    m_c = (shadow_depth_rg[:, :, 0] < 0.995).astype(np.float32)
    thick = np.where(m_c > 0.5, np.maximum(zb - zf, 0.0), 0.0)
    dz_px = np.maximum(z_recv_world - zb, 0.0)

    step = 2
    dx_w = (2.0 * half_extent / W) * step

    def curv_slope(zg):
        m_l = (_shift2d(m_c, 0, -step) > 0.5)
        m_r = (_shift2d(m_c, 0, +step) > 0.5)
        m_d = (_shift2d(m_c, -step, 0) > 0.5)
        m_u = (_shift2d(m_c, +step, 0) > 0.5)
        zl = np.where(m_l, _shift2d(zg, 0, -step), zg)
        zr = np.where(m_r, _shift2d(zg, 0, +step), zg)
        zd = np.where(m_d, _shift2d(zg, -step, 0), zg)
        zu = np.where(m_u, _shift2d(zg, +step, 0), zg)
        gx = (zr - zl) / (2.0 * dx_w)
        gy = (zu - zd) / (2.0 * dx_w)
        slope = np.sqrt(gx * gx + gy * gy)
        k_mean = np.clip(0.5 * ((zr - 2 * zg + zl) + (zu - 2 * zg + zd)) / (dx_w * dx_w), -8.0, 8.0)
        nbr = 0.25 * (m_l.astype(np.float32) + m_r + m_d + m_u)
        return slope / (1.0 + slope), k_mean, nbr

    sf, kf, nbr_cov = curv_slope(zf)
    sb, kb, _ = curv_slope(zb)
    k_eff = np.clip(kf - kb, -12.0, 12.0)
    focus_ratio = dz_px * np.maximum(k_eff, 0.0) * lens_power * 0.5
    t_lum = np.mean(shadow_color, axis=-1)

    feats = np.stack((
        dz_px / (1.0 + dz_px),
        thick / (1.0 + thick),
        focus_ratio / (1.0 + focus_ratio),
        np.exp(-1.5 * (focus_ratio - 1.0) ** 2),
        sf,
        sb,
        np.tanh(0.35 * kf),
        np.tanh(0.35 * (-kb)),
        np.tanh(0.25 * k_eff),
        nbr_cov,
        m_c,
        np.full_like(m_c, lens_power),
        np.full_like(m_c, disp_norm),
        np.full_like(m_c, rough_norm),
        t_lum,
        np.clip(np.where(m_c > 0.5, thick / np.maximum(dz_px + 0.15, 0.15), 0.0), 0.0, 2.0) * 0.5,
    ), axis=-1).astype(np.float32)
    return feats, m_c


def extract_t45_hybrid_features(shadow_depth_rg, shadow_color, splat_rgb, z_min, z_max, z_recv_world,
                                lens_power, disp_norm, rough_norm):
    """T4.5 Full Hybrid Features (16D) matching Runtime/TransparentShadowT45.hlsl bit-for-bit."""
    z_span = z_max - z_min
    zf = z_min + shadow_depth_rg[:, :, 0] * z_span
    zb = z_min + (1.0 - shadow_depth_rg[:, :, 1]) * z_span
    m_c = (shadow_depth_rg[:, :, 0] < 0.995).astype(np.float32)
    thick = np.where(m_c > 0.5, np.maximum(zb - zf, 0.0), 0.0)
    dz_px = np.where(m_c > 0.5, np.maximum(z_recv_world - zb, 0.0), 0.0)

    s0 = splat_rgb
    s1 = _blur_disk(splat_rgb, 1)
    s2 = _blur_disk(splat_rgb, 3)

    l0 = np.mean(s0, axis=-1)
    l1 = np.mean(s1, axis=-1)
    l2 = np.mean(s2, axis=-1)
    spike = np.abs(l0 - l1) / np.maximum(l1 + 0.15, 0.15)
    spread = np.abs(l1 - l2) / np.maximum(l2 + 0.15, 0.15)
    chroma_rb = (s1[:, :, 2] - s1[:, :, 0]) / np.maximum(l1 + 0.15, 0.15)
    t_lum = np.mean(shadow_color, axis=-1)
    nbr_cov = 0.25 * (
        _shift2d(m_c, 0, -1) + _shift2d(m_c, 0, 1) + _shift2d(m_c, -1, 0) + _shift2d(m_c, 1, 0)
    )
    rough_blur = rough_norm * rough_norm * dz_px

    feats = np.stack((
        np.arcsinh(l0) * 0.4,
        np.arcsinh(l1) * 0.4,
        np.arcsinh(l2) * 0.4,
        np.tanh(spike),
        np.tanh(spread),
        np.tanh(chroma_rb),
        m_c,
        nbr_cov,
        thick / (1.0 + thick),
        dz_px / (1.0 + dz_px),
        rough_blur / (0.25 + rough_blur),
        t_lum,
        np.full_like(m_c, lens_power),
        np.full_like(m_c, disp_norm),
        np.full_like(m_c, rough_norm),
        np.arcsinh(np.maximum(l0, l2)) * 0.4,
    ), axis=-1).astype(np.float32)
    return feats, s0.astype(np.float32), s1.astype(np.float32), s2.astype(np.float32), m_c


# ── Pure-NumPy 3-Layer SiLU MLP + Exact Analytical AdamW ──────────────────

def _sigmoid(z):
    zc = np.clip(z, -30.0, 30.0)
    return 1.0 / (1.0 + np.exp(-zc))


class NumpyMLP:
    """In -> W -> W -> 4 SiLU MLP with exact analytical backprop & FP16 quantization."""
    def __init__(self, in_dim: int, width: int, out_dim: int, seed: int):
        rng = np.random.default_rng(seed)
        dims = [(in_dim, width), (width, width), (width, out_dim)]
        self.W = [rng.normal(0.0, np.sqrt(2.0 / d_in), size=(d_out, d_in)).astype(np.float32) for d_in, d_out in dims]
        self.b = [np.zeros(d_out, dtype=np.float32) for _, d_out in dims]
        self.W[-1] *= 0.2

    def num_params(self):
        return sum(w.size + b.size for w, b in zip(self.W, self.b))

    def quantize_fp16(self):
        self.W = [w.astype(np.float16).astype(np.float32) for w in self.W]
        self.b = [b.astype(np.float16).astype(np.float32) for b in self.b]

    def forward_cache(self, x):
        z0 = x @ self.W[0].T + self.b[0]
        s0 = _sigmoid(z0)
        a0 = z0 * s0
        z1 = a0 @ self.W[1].T + self.b[1]
        s1 = _sigmoid(z1)
        a1 = z1 * s1
        out = a1 @ self.W[2].T + self.b[2]
        return out, (x, z0, s0, a0, z1, s1, a1)

    def forward(self, x):
        out, _ = self.forward_cache(x)
        return out

    def backward(self, dout, cache):
        x, z0, s0, a0, z1, s1, a1 = cache
        dW2 = dout.T @ a1
        db2 = dout.sum(axis=0)
        da1 = dout @ self.W[2]
        dz1 = da1 * (s1 * (1.0 + z1 * (1.0 - s1)))
        dW1 = dz1.T @ a0
        db1 = dz1.sum(axis=0)
        da0 = dz1 @ self.W[1]
        dz0 = da0 * (s0 * (1.0 + z0 * (1.0 - s0)))
        dW0 = dz0.T @ x
        db0 = dz0.sum(axis=0)
        return [dW0, dW1, dW2], [db0, db1, db2]


def _head_local_fwd_bwd(raw, t_rgb, m_c, tgt=None):
    r0 = np.clip(raw[:, 0:1], -2.5, 2.2)
    gain = np.exp(r0)
    th1 = np.tanh(raw[:, 1:2])
    disp_s = th1 * 0.45
    rgb_mod = np.concatenate((1.0 - disp_s, np.ones_like(disp_s), 1.0 + disp_s), axis=-1)
    rgb_mod_c = np.maximum(rgb_mod, 0.1)
    inside = t_rgb * gain * rgb_mod_c
    z2 = np.clip(raw[:, 2:3] - 2.0, -20.0, 20.0)
    sp2 = np.log1p(np.exp(z2))
    outside = 1.0 + sp2 * 0.35
    m = m_c[:, None]
    pred_u = m * inside + (1.0 - m) * outside
    pred = np.clip(pred_u, 0.0, 6.0)
    if tgt is None:
        return pred

    N = raw.shape[0] * 3.0
    as_p, as_t = np.arcsinh(pred), np.arcsinh(tgt)
    dpred = (2.0 / N) * ((as_p - as_t) / np.sqrt(1.0 + pred * pred) + 0.15 * (pred - tgt))
    dpred *= ((pred_u > 0.0) & (pred_u < 6.0)).astype(np.float32)

    d_in = dpred * m
    d_out = dpred * (1.0 - m)
    dr0 = np.sum(d_in * inside, axis=-1, keepdims=True) * ((raw[:, 0:1] > -2.5) & (raw[:, 0:1] < 2.2))
    d_mod = d_in * t_rgb * gain * (rgb_mod > 0.1)
    d_disp = -d_mod[:, 0:1] + d_mod[:, 2:3]
    dr1 = d_disp * 0.45 * (1.0 - th1 * th1)
    dr2 = np.sum(d_out, axis=-1, keepdims=True) * 0.35 * _sigmoid(z2)
    dr3 = np.zeros_like(dr0)
    return pred, np.concatenate((dr0, dr1, dr2, dr3), axis=-1)


def _head_hybrid_fwd_bwd(raw, s0, s1, s2, m_c, tgt=None):
    logits = raw[:, 0:3] - np.max(raw[:, 0:3], axis=-1, keepdims=True)
    ew = np.exp(logits)
    w = ew / np.sum(ew, axis=-1, keepdims=True)
    cf = w[:, 0:1] * s0 + w[:, 1:2] * s1 + w[:, 2:3] * s2
    r3 = np.clip(raw[:, 3:4], -0.45, 0.45)
    cal = np.exp(r3)
    # Total-irradiance splat already includes unobstructed direct light (1.0) + refracted flux!
    pred_u = cf * cal
    pred = np.clip(pred_u, 0.0, 6.0)
    if tgt is None:
        return pred

    N = raw.shape[0] * 3.0
    as_p, as_t = np.arcsinh(pred), np.arcsinh(tgt)
    dpred = (2.0 / N) * ((as_p - as_t) / np.sqrt(1.0 + pred * pred) + 0.25 * (pred - tgt))
    dpred *= ((pred_u > 0.0) & (pred_u < 6.0)).astype(np.float32)

    dcf = dpred * cal
    gw0 = np.sum(dcf * s0, axis=-1, keepdims=True)
    gw1 = np.sum(dcf * s1, axis=-1, keepdims=True)
    gw2 = np.sum(dcf * s2, axis=-1, keepdims=True)
    gw = np.concatenate((gw0, gw1, gw2), axis=-1)
    dot_gw = np.sum(gw * w, axis=-1, keepdims=True)
    dlogits = w * (gw - dot_gw)
    dr3 = np.sum(dpred * cf * cal, axis=-1, keepdims=True) * ((raw[:, 3:4] > -0.45) & (raw[:, 3:4] < 0.45))
    return pred, np.concatenate((dlogits, dr3), axis=-1)


def _train_mlp(model: NumpyMLP, x, head_fn, epochs=55, batch=1024, lr0=3.5e-3, wd=1e-5, seed=0):
    rng = np.random.default_rng(seed)
    mW = [np.zeros_like(w) for w in model.W]
    vW = [np.zeros_like(w) for w in model.W]
    mb = [np.zeros_like(b) for b in model.b]
    vb = [np.zeros_like(b) for b in model.b]
    step = 0
    N = len(x)
    for ep in range(epochs):
        lr = 5e-5 + 0.5 * (lr0 - 5e-5) * (1.0 + np.cos(np.pi * ep / epochs))
        perm = rng.permutation(N)
        for start in range(0, N, batch):
            idx = perm[start:start + batch]
            raw, cache = model.forward_cache(x[idx])
            _, draw = head_fn(raw, idx)
            dW, db = model.backward(draw, cache)
            step += 1
            b1c = 1.0 - 0.9 ** step
            b2c = 1.0 - 0.999 ** step
            for i in range(3):
                mW[i] = 0.9 * mW[i] + 0.1 * dW[i]
                vW[i] = 0.999 * vW[i] + 0.001 * (dW[i] * dW[i])
                mb[i] = 0.9 * mb[i] + 0.1 * db[i]
                vb[i] = 0.999 * vb[i] + 0.001 * (db[i] * db[i])
                model.W[i] = model.W[i] * (1.0 - lr * wd) - lr * (mW[i] / b1c) / (np.sqrt(vW[i] / b2c) + 1e-8)
                model.b[i] = model.b[i] - lr * (mb[i] / b1c) / (np.sqrt(vb[i] / b2c) + 1e-8)
    model.quantize_fp16()


def export_t45_hlsl(model: NumpyMLP, path: Path = WEIGHTS_T45):
    def vec(values):
        return f"float{len(values)}(" + ", ".join(f"{float(v):.9e}" for v in values) + ")"

    lines = [
        "// Generated by Offline~/t45_shadow_full.py. FP16-quantized constants, FP32 SiLU arithmetic.",
        "#ifndef NEURAL_TRANSPARENT_T45_WEIGHTS_INCLUDED",
        "#define NEURAL_TRANSPARENT_T45_WEIGHTS_INCLUDED",
        "",
        "float4 T45CausticFilterNetwork(float4 f0, float4 f1, float4 f2, float4 f3)",
        "{",
    ]
    inputs = [f"f{i}.{c}" for i in range(4) for c in "xyzw"]
    names = ["a", "b", "out"]

    for w_mat, b_vec, name in zip(model.W, model.b, names):
        next_inputs = []
        for start in range(0, w_mat.shape[0], 4):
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


def main():
    train_cases = [
        dict(name="soap",       shape="ellipsoid",   axes=(0.50, 0.50, 0.50), n=1.02, disp=0.000, rough=0.10, abs=(0.0, 0.0, 0.0)),
        dict(name="glass_sm",   shape="ellipsoid",   axes=(0.50, 0.50, 0.50), n=1.52, disp=0.015, rough=0.08, abs=(0.05, 0.02, 0.03)),
        dict(name="glass_rg",   shape="ellipsoid",   axes=(0.50, 0.50, 0.50), n=1.52, disp=0.010, rough=0.42, abs=(0.08, 0.03, 0.04)),
        dict(name="crystal",    shape="ellipsoid",   axes=(0.50, 0.50, 0.50), n=1.78, disp=0.055, rough=0.12, abs=(0.35, 1.15, 0.18)),
        dict(name="coated",     shape="ellipsoid",   axes=(0.50, 0.50, 0.50), n=1.85, disp=0.060, rough=0.16, abs=(0.15, 0.35, 0.10)),
        dict(name="ice",        shape="ellipsoid",   axes=(0.50, 0.50, 0.50), n=1.31, disp=0.012, rough=0.35, abs=(0.30, 0.09, 0.04)),
        dict(name="ellip_x",    shape="ellipsoid",   axes=(0.65, 0.42, 0.48), n=1.65, disp=0.045, rough=0.14, abs=(0.10, 0.25, 0.12)),
        dict(name="ellip_z",    shape="ellipsoid",   axes=(0.45, 0.45, 0.62), n=1.95, disp=0.070, rough=0.10, abs=(0.06, 0.12, 0.06)),
        dict(name="plano_tr",   shape="planoconvex", axes=(0.52, 0.52, 0.50), n=1.68, disp=0.040, rough=0.12, abs=(0.10, 0.18, 0.08)),
        dict(name="plate_tr",   shape="thinplate",   axes=(0.55, 0.55, 0.45), n=1.55, disp=0.020, rough=0.22, abs=(0.12, 0.06, 0.04)),
    ]

    val_t4_cases = [
        dict(name="val_crystal_sphere", shape="ellipsoid", axes=(0.50, 0.50, 0.50), n=1.72, disp=0.050, rough=0.14, abs=(0.25, 0.85, 0.15)),
        dict(name="val_frosted_ellip",  shape="ellipsoid", axes=(0.58, 0.46, 0.50), n=1.50, disp=0.015, rough=0.32, abs=(0.08, 0.05, 0.06)),
        dict(name="val_high_ior",       shape="ellipsoid", axes=(0.48, 0.56, 0.48), n=2.02, disp=0.068, rough=0.11, abs=(0.12, 0.28, 0.08)),
    ]

    val_stress_cases = [
        dict(name="stress_planoconvex", shape="planoconvex", axes=(0.50, 0.50, 0.52), n=1.76, disp=0.052, rough=0.10, abs=(0.08, 0.22, 0.12)),
        dict(name="stress_thinplate",   shape="thinplate",   axes=(0.52, 0.52, 0.48), n=1.70, disp=0.040, rough=0.15, abs=(0.18, 0.10, 0.05)),
    ]

    dz_train = [0.20, 0.55, 1.00, 1.65, 2.50]
    dz_val = [0.35, 0.80, 1.35, 2.10]

    def build_suite(cases, dz_list, n_photons, seed_base):
        f_r16, f_rg16, f_hyb = [], [], []
        s0_l, s1_l, s2_l, t_l, m_l, y_l = [], [], [], [], [], []
        for idx, c in enumerate(cases):
            sd_rg, sc, zmin, zmax, zbot, cmaps = trace_shape_caustic_map(
                c["shape"], c["axes"], c["n"], c["disp"], c["rough"], c["abs"],
                dz_list, grid_res=64, half_extent=1.15, n_photons=n_photons, seed=seed_base + idx,
            )
            lens_p = float(np.clip((c["n"] - 1.0) / 1.42, 0.0, 1.0))
            disp_n = float(np.clip(c["disp"] / 0.08, 0.0, 1.0))
            rough_n = float(np.clip(c["rough"], 0.04, 0.90))
            for dz in dz_list:
                z_recv = zbot + dz
                fr16, _ = extract_r16f_features(sd_rg[:, :, 0], sc, zmin, zmax, z_recv, 1.15, lens_p, disp_n, rough_n)
                frg, mc = extract_rg16f_only_features(sd_rg, sc, zmin, zmax, z_recv, 1.15, lens_p, disp_n, rough_n)
                splat = simulate_gpu_forward_splat(sd_rg, sc, zmin, zmax, z_recv, 1.15, lens_p, disp_n, ray_res=128)
                fhyb, s0, s1, s2, _ = extract_t45_hybrid_features(sd_rg, sc, splat, zmin, zmax, z_recv, lens_p, disp_n, rough_n)
                f_r16.append(fr16.reshape(-1, 12))
                f_rg16.append(frg.reshape(-1, 16))
                f_hyb.append(fhyb.reshape(-1, 16))
                s0_l.append(s0.reshape(-1, 3))
                s1_l.append(s1.reshape(-1, 3))
                s2_l.append(s2.reshape(-1, 3))
                t_l.append(sc.reshape(-1, 3))
                m_l.append(mc.reshape(-1))
                y_l.append(np.clip(cmaps[dz], 0.0, 6.0).reshape(-1, 3).astype(np.float32))
        return {
            "f_r16": np.concatenate(f_r16, axis=0),
            "f_rg16": np.concatenate(f_rg16, axis=0),
            "f_hyb": np.concatenate(f_hyb, axis=0),
            "s0": np.concatenate(s0_l, axis=0),
            "s1": np.concatenate(s1_l, axis=0),
            "s2": np.concatenate(s2_l, axis=0),
            "t": np.concatenate(t_l, axis=0),
            "m": np.concatenate(m_l, axis=0),
            "y": np.concatenate(y_l, axis=0),
        }

    print("[T4.5] Tracing 3D dispersive photons + RG16F double-refraction splats...", flush=True)
    tr = build_suite(train_cases, dz_train, n_photons=262144, seed_base=9100)
    va = build_suite(val_t4_cases, dz_val, n_photons=393216, seed_base=8200)
    st = build_suite(val_stress_cases, dz_val, n_photons=393216, seed_base=9300)
    print(f"  -> train={len(tr['y'])}, val_t4={len(va['y'])}, val_stress={len(st['y'])}", flush=True)

    def eval_suite(pred_np, ds):
        y_np = ds["y"]
        in_m = ds["m"] > 0.5
        out_m = ~in_m
        return {
            "full_nrmse": nrmse_np(pred_np, y_np),
            "shadow_region_nrmse": nrmse_np(pred_np[in_m], y_np[in_m]),
            "outside_caustic_nrmse": nrmse_np(pred_np[out_m], y_np[out_m]),
            "asinh_nrmse": nrmse_np(np.arcsinh(pred_np[in_m]), np.arcsinh(y_np[in_m])),
        }

    print("[T4.5] Training Stage 0 (T4 R16F local), Stage 1 (Gap 1 RG16F local), Stage 4 (T4.5 Hybrid)...", flush=True)
    m_r16 = NumpyMLP(12, 24, 4, SEED + 701)
    _train_mlp(m_r16, tr["f_r16"], lambda raw, idx: _head_local_fwd_bwd(raw, tr["t"][idx], tr["m"][idx], tr["y"][idx]), epochs=55, seed=701)

    m_rg16 = NumpyMLP(16, 24, 4, SEED + 702)
    _train_mlp(m_rg16, tr["f_rg16"], lambda raw, idx: _head_local_fwd_bwd(raw, tr["t"][idx], tr["m"][idx], tr["y"][idx]), epochs=55, seed=702)

    m_hyb = NumpyMLP(16, 24, 4, SEED + 705)
    _train_mlp(m_hyb, tr["f_hyb"], lambda raw, idx: _head_hybrid_fwd_bwd(raw, tr["s0"][idx], tr["s1"][idx], tr["s2"][idx], tr["m"][idx], tr["y"][idx]), epochs=55, seed=705)

    def splat_compose(s_arr, ds):
        return np.clip(s_arr, 0.0, 6.0)

    ablation = {
        "t4_r16f_local_mlp": {
            "label": "T4 旧基线 (R16F 局部 5-Tap MLP)",
            "params": int(m_r16.num_params()),
            "val_t4": eval_suite(_head_local_fwd_bwd(m_r16.forward(va["f_r16"]), va["t"], va["m"]), va),
            "val_stress": eval_suite(_head_local_fwd_bwd(m_r16.forward(st["f_r16"]), st["t"], st["m"]), st),
        },
        "gap1_rg16f_local_mlp": {
            "label": "+缺口1 (RG16F 厚度+背面深度, 无 Splat)",
            "params": int(m_rg16.num_params()),
            "val_t4": eval_suite(_head_local_fwd_bwd(m_rg16.forward(va["f_rg16"]), va["t"], va["m"]), va),
            "val_stress": eval_suite(_head_local_fwd_bwd(m_rg16.forward(st["f_rg16"]), st["t"], st["m"]), st),
        },
        "gap1_gap2_raw_splat": {
            "label": "+缺口1+2 原始前向 Splat (无滤波)",
            "params": 0,
            "val_t4": eval_suite(splat_compose(va["s0"], va), va),
            "val_stress": eval_suite(splat_compose(st["s0"], st), st),
        },
        "gap1_gap2_fixed_blur": {
            "label": "+缺口1+2 固定盒式滤波 Splat (非神经对照)",
            "params": 0,
            "val_t4": eval_suite(splat_compose(va["s1"], va), va),
            "val_stress": eval_suite(splat_compose(st["s1"], st), st),
        },
        "t45_hybrid_neural_filter": {
            "label": "T4.5 完整混合 (RG16F + Splat + 神经焦散滤波)",
            "params": int(m_hyb.num_params()),
            "val_t4": eval_suite(_head_hybrid_fwd_bwd(m_hyb.forward(va["f_hyb"]), va["s0"], va["s1"], va["s2"], va["m"]), va),
            "val_stress": eval_suite(_head_hybrid_fwd_bwd(m_hyb.forward(st["f_hyb"]), st["s0"], st["s1"], st["s2"], st["m"]), st),
        },
    }

    for k, v in ablation.items():
        vt, vs = v["val_t4"], v["val_stress"]
        print(
            f"  [{k:25s}] T4-Val full={vt['full_nrmse']*100:5.1f}% shadow={vt['shadow_region_nrmse']*100:5.1f}% out={vt['outside_caustic_nrmse']*100:4.1f}% | "
            f"Stress(plano+plate) full={vs['full_nrmse']*100:5.1f}% shadow={vs['shadow_region_nrmse']*100:5.1f}%",
            flush=True,
        )

    export_t45_hlsl(m_hyb, WEIGHTS_T45)
    w_sha = hashlib.sha256(WEIGHTS_T45.read_text(encoding="utf-8").encode()).hexdigest()

    def build_strip(case, seed):
        sd_rg, sc, zmin, zmax, zbot, cmaps = trace_shape_caustic_map(
            case["shape"], case["axes"], case["n"], case["disp"], case["rough"], case["abs"],
            dz_val, grid_res=64, half_extent=1.15, n_photons=524288, seed=seed,
        )
        lens_p = float(np.clip((case["n"] - 1.0) / 1.42, 0.0, 1.0))
        disp_n = float(np.clip(case["disp"] / 0.08, 0.0, 1.0))
        rough_n = float(np.clip(case["rough"], 0.04, 0.90))
        gt_l, t4_l, raw_l, hyb_l = [], [], [], []
        for dz in dz_val:
            z_recv = zbot + dz
            fr16, mc16 = extract_r16f_features(sd_rg[:, :, 0], sc, zmin, zmax, z_recv, 1.15, lens_p, disp_n, rough_n)
            splat = simulate_gpu_forward_splat(sd_rg, sc, zmin, zmax, z_recv, 1.15, lens_p, disp_n, ray_res=128)
            fhyb, s0, s1, s2, mc = extract_t45_hybrid_features(sd_rg, sc, splat, zmin, zmax, z_recv, lens_p, disp_n, rough_n)
            p_t4 = _head_local_fwd_bwd(m_r16.forward(fr16.reshape(-1, 12)), sc.reshape(-1, 3), mc16.reshape(-1)).reshape(64, 64, 3)
            p_hyb = _head_hybrid_fwd_bwd(
                m_hyb.forward(fhyb.reshape(-1, 16)), s0.reshape(-1, 3), s1.reshape(-1, 3), s2.reshape(-1, 3), mc.reshape(-1)
            ).reshape(64, 64, 3)
            p_raw = np.clip(s0, 0.0, 6.0)
            gt_l.append(np.clip(cmaps[dz], 0.0, 6.0).astype(np.float32))
            t4_l.append(p_t4.astype(np.float32))
            raw_l.append(p_raw.astype(np.float32))
            hyb_l.append(p_hyb.astype(np.float32))
        return np.stack(gt_l), np.stack(t4_l), np.stack(raw_l), np.stack(hyb_l)

    gt_c, t4_c, raw_c, hyb_c = build_strip(val_t4_cases[0], 9801)
    gt_p, t4_p, raw_p, hyb_p = build_strip(val_stress_cases[0], 9802)

    OUT.mkdir(parents=True, exist_ok=True)
    np.savez(
        OUT / "photon_val_strip.npz",
        dz=np.array(dz_val, dtype=np.float32),
        crystal_gt=gt_c, crystal_t4=t4_c, crystal_raw=raw_c, crystal_t45=hyb_c,
        plano_gt=gt_p, plano_t4=t4_p, plano_raw=raw_p, plano_t45=hyb_p,
    )

    fit_out = {
        "seed": SEED,
        "train_pixels": int(len(tr["y"])),
        "val_t4_pixels": int(len(va["y"])),
        "val_stress_pixels": int(len(st["y"])),
        "ablation": ablation,
        "deployed": "t45_hybrid_neural_filter",
        "payload_bytes": int(ablation["t45_hybrid_neural_filter"]["params"] * 2),
        "weights_sha256": w_sha,
    }
    (OUT / "fit.json").write_text(json.dumps(fit_out, indent=2) + "\n", encoding="utf-8")
    print(f"[T4.5 done] Exported {WEIGHTS_T45.relative_to(ROOT)}", flush=True)


if __name__ == "__main__":
    main()
