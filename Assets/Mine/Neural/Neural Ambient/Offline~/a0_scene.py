"""A0: Vectorized 3D multi-bounce spatial light-field & realistic SSGI partial-observation benchmark.

Scene: 3D courtyard-alcove room in [-2, 2] x [0, 2.5] x [-2, 2] (meters):
  - Floor (y=0): neutral warm stone albedo (0.55, 0.52, 0.48)
  - Back wall (z=+2): warm terracotta bounce wall (0.85, 0.24, 0.16)
  - Left wall (x=-2): cool teal/cyan bounce wall (0.14, 0.68, 0.78)
  - Right wall (x=+2): open courtyard window / sky portal (sees sky + sun directly!)
  - Ceiling overhang (y=2.5, x in [-2.0, 0.5]): creates deep occluded alcove on left vs sunlit courtyard on right
  - Central occluding pillar (x in [-0.35, 0.15], z in [-0.35, 0.35], y in [0, 2.5]): casts hard local AO & disocclusion
  - Sky: L1 blue-to-warm sky dipole + bright sun directional portal

Produces exact hemisphere-integrated directional radiance truth L_amb(p, w) via 2-bounce raytracing,
exact compact ground-truth lobe targets (skyL0, domDir, domColor, domSharpness, visibility),
realistic noisy/occluded SSGI observations (with screen-edge / disocclusion dropouts),
AND an unseen dynamic glowing bounce panel test set to measure online SSGI responsiveness!
"""
import json
import math
from pathlib import Path

import numpy as np
import torch

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "Offline~/results/A1"
SEED = 2040

# Far-field sky definition (compact L1 dipole + 1 dominant sun portal — 0 texture lookups!)
SKY_L0 = torch.tensor([0.38, 0.46, 0.62], dtype=torch.float32)
SKY_L1_DIR = torch.tensor([0.25, 0.92, -0.29], dtype=torch.float32)
SKY_L1_DIR = SKY_L1_DIR / SKY_L1_DIR.norm()
SKY_L1_COL = torch.tensor([0.14, 0.18, 0.28], dtype=torch.float32)
SUN_DIR = torch.tensor([0.72, 0.58, -0.38], dtype=torch.float32)
SUN_DIR = SUN_DIR / SUN_DIR.norm()
SUN_RAD = torch.tensor([4.8, 4.1, 3.1], dtype=torch.float32)  # bright sky portal cluster
SUN_K = 28.0  # angular concentration of sun portal

# Room bounds: x in [-2, 2], y in [0, 2.5], z in [-2, 2]
BOUNDS_MIN = torch.tensor([-2.0, 0.0, -2.0])
BOUNDS_MAX = torch.tensor([2.0, 2.5, 2.0])
PILLAR_MIN = torch.tensor([-0.35, 0.0, -0.35])
PILLAR_MAX = torch.tensor([0.15, 2.5, 0.35])


def far_sky_radiance(dirs):
    """Evaluate far-field sky radiance along unit world directions (..., 3)."""
    dot_l1 = (dirs * SKY_L1_DIR).sum(-1, keepdim=True)
    base = (SKY_L0 + SKY_L1_COL * dot_l1).clamp_min(0.02)
    dot_sun = (dirs * SUN_DIR).sum(-1, keepdim=True)
    sun = SUN_RAD * torch.exp(SUN_K * (dot_sun - 1.0))
    return base + sun


def intersect_aabb(ro, rd, bmin, bmax):
    """Vectorized ray-AABB intersection. ro: (..., 3), rd: (..., 3)."""
    inv = 1.0 / torch.where(rd.abs() < 1e-7, torch.full_like(rd, 1e-7), rd)
    t0 = (bmin - ro) * inv
    t1 = (bmax - ro) * inv
    tmin = torch.minimum(t0, t1).amax(-1)
    tmax = torch.maximum(t0, t1).amin(-1)
    hit = (tmax > tmin.clamp_min(1e-4)) & (tmax > 1e-4)
    t = torch.where(tmin > 1e-4, tmin, tmax)
    return torch.where(hit, t, torch.full_like(t, 1e9))


def trace_scene(ro, rd, dynamic_panel=False):
    """Trace rays (..., 3) against room walls, overhang, pillar, and optional dynamic green emissive panel.

    Returns: t_hit (...,), hit_mask (..., bool), hit_pos (..., 3), hit_n (..., 3), albedo (..., 3), emissive (..., 3).
    """
    shape = ro.shape[:-1]
    t_best = torch.full(shape, 1e9, dtype=torch.float32)
    n_best = torch.zeros_like(ro)
    alb_best = torch.zeros_like(ro)
    emi_best = torch.zeros_like(ro)

    def test_plane(axis, coord, normal_sign, albedo_rgb, u_bounds=None, v_bounds=None, emissive_rgb=None):
        nonlocal t_best, n_best, alb_best, emi_best
        denom = rd[..., axis]
        t = (coord - ro[..., axis]) / torch.where(denom.abs() < 1e-7, torch.full_like(denom, 1e-7), denom)
        valid = (t > 1e-3) & (t < t_best)
        pos = ro + rd * t.unsqueeze(-1)
        axes = [i for i in range(3) if i != axis]
        if u_bounds is not None:
            valid = valid & (pos[..., axes[0]] >= u_bounds[0]) & (pos[..., axes[0]] <= u_bounds[1])
        if v_bounds is not None:
            valid = valid & (pos[..., axes[1]] >= v_bounds[0]) & (pos[..., axes[1]] <= v_bounds[1])
        t_best = torch.where(valid, t, t_best)
        n_vec = torch.zeros(3)
        n_vec[axis] = normal_sign
        n_best = torch.where(valid.unsqueeze(-1), n_vec, n_best)
        alb_best = torch.where(valid.unsqueeze(-1), torch.tensor(albedo_rgb), alb_best)
        em = torch.tensor(emissive_rgb if emissive_rgb is not None else (0.0, 0.0, 0.0))
        emi_best = torch.where(valid.unsqueeze(-1), em, emi_best)

    # Floor (y=0, full courtyard + alcove)
    test_plane(1, 0.0, 1.0, (0.55, 0.52, 0.48), (-2.0, 2.0), (-2.0, 2.0))
    # Ceiling overhang (y=2.5, x in [-2.0, 0.5] -> leaves right side x in [0.5, 2.0] open to sky!)
    test_plane(1, 2.5, -1.0, (0.48, 0.49, 0.52), (-2.0, 0.5), (-2.0, 2.0))
    # Left wall (x=-2, cool cyan bounce wall)
    test_plane(0, -2.0, 1.0, (0.14, 0.68, 0.78), (0.0, 2.5), (-2.0, 2.0))
    # Back wall (z=+2, warm terracotta bounce wall)
    test_plane(2, 2.0, -1.0, (0.85, 0.24, 0.16), (-2.0, 2.0), (0.0, 2.5))
    # Front low parapet wall (z=-2, y in [0, 0.9], warm sandstone; above 0.9 open to sky)
    test_plane(2, -2.0, 1.0, (0.72, 0.64, 0.50), (-2.0, 2.0), (0.0, 0.9))

    # Central occluding pillar AABB
    t_pil = intersect_aabb(ro, rd, PILLAR_MIN, PILLAR_MAX)
    hit_pil = t_pil < t_best
    if hit_pil.any():
        p_pil = ro + rd * t_pil.unsqueeze(-1)
        center = 0.5 * (PILLAR_MIN + PILLAR_MAX)
        half_ext = 0.5 * (PILLAR_MAX - PILLAR_MIN)
        rel = (p_pil - center) / half_ext
        abs_rel = rel.abs()
        max_ax = abs_rel.argmax(-1)
        n_pil = torch.zeros_like(ro)
        for ax in range(3):
            n_pil[..., ax] = torch.where(max_ax == ax, rel[..., ax].sign(), torch.zeros_like(t_pil))
        t_best = torch.where(hit_pil, t_pil, t_best)
        n_best = torch.where(hit_pil.unsqueeze(-1), n_pil, n_best)
        alb_best = torch.where(hit_pil.unsqueeze(-1), torch.tensor((0.52, 0.50, 0.56)), alb_best)
        emi_best = torch.where(hit_pil.unsqueeze(-1), torch.zeros(3), emi_best)

    # Optional dynamic emissive panel (moves/turns on at runtime, unseen during static bake!)
    if dynamic_panel:
        test_plane(2, -1.6, 1.0, (0.2, 0.9, 0.3), (-1.4, -0.4), (0.4, 1.6), emissive_rgb=(0.3, 3.2, 0.7))

    hit_mask = t_best < 1e8
    hit_pos = ro + rd * t_best.unsqueeze(-1)
    return t_best, hit_mask, hit_pos, n_best, alb_best, emi_best


@torch.no_grad()
def shade_hit_points(hit_pos, hit_n, albedo, emissive, dynamic_panel=False):
    """Shade 1st-bounce surface hits with direct sun + hemisphere sky visibility (analytic 16-ray sky + direct sun shadow)."""
    # Sun visibility shadow ray
    ro_s = hit_pos + hit_n * 0.015
    sun_dir = SUN_DIR.expand_as(hit_pos)
    _, blocked, _, _, _, _ = trace_scene(ro_s, sun_dir, dynamic_panel=dynamic_panel)
    sun_ndl = (hit_n * sun_dir).sum(-1, keepdim=True).clamp_min(0.0)
    direct = torch.where(blocked.unsqueeze(-1), torch.zeros_like(albedo), SUN_RAD * 0.85 * sun_ndl)

    # 12-direction Fibonacci hemisphere sky gather for ambient fill on bounce surfaces
    n_sky = 12
    idx = torch.arange(n_sky, dtype=torch.float32) + 0.5
    phi = 2.0 * math.pi * idx / ((1.0 + math.sqrt(5.0)) / 2.0)
    cos_t = 1.0 - idx / n_sky
    sin_t = (1.0 - cos_t * cos_t).clamp_min(0.0).sqrt()
    local_dirs = torch.stack((sin_t * phi.cos(), sin_t * phi.sin(), cos_t), -1)  # (12, 3)

    # Build orthonormal tangent frame per hit_n
    up = torch.where(hit_n[..., 1:2].abs() < 0.9,
                     torch.tensor([0.0, 1.0, 0.0]).expand_as(hit_n),
                     torch.tensor([1.0, 0.0, 0.0]).expand_as(hit_n))
    tx = torch.nn.functional.normalize(torch.linalg.cross(up, hit_n), dim=-1)
    ty = torch.linalg.cross(hit_n, tx)

    sky_acc = torch.zeros_like(albedo)
    for k in range(n_sky):
        d_k = local_dirs[k, 0] * tx + local_dirs[k, 1] * ty + local_dirs[k, 2] * hit_n
        _, blk_k, _, _, alb_k, emi_k = trace_scene(ro_s, d_k, dynamic_panel=dynamic_panel)
        rad_k = torch.where(blk_k.unsqueeze(-1), emi_k + alb_k * SKY_L0 * 0.25, far_sky_radiance(d_k))
        # Cosine-weighted hemisphere average (cos_t * 2 / n_sky)
        sky_acc += rad_k * (2.0 * local_dirs[k, 2] / n_sky)

    return emissive + albedo * (direct + sky_acc)


def fibonacci_sphere(n):
    idx = torch.arange(n, dtype=torch.float32) + 0.5
    z = 1.0 - 2.0 * idx / n
    r = (1.0 - z * z).clamp_min(0.0).sqrt()
    phi = 2.0 * math.pi * idx / ((1.0 + math.sqrt(5.0)) / 2.0)
    return torch.stack((r * phi.cos(), z, r * phi.sin()), -1)


@torch.no_grad()
def evaluate_probe_points(points, n_dirs=256, dynamic_panel=False):
    """Compute full 4-pi directional ground-truth radiance L(p, w) and compact AmbientFieldSample targets.

    Returns dict of:
      dirs: (D, 3) unit sphere directions
      radiance: (N, D, 3) full 2-bounce ground-truth radiance along each direction
      hit_mask: (N, D) bool (True = near-field surface hit, False = far-field sky visible)
      visibility: (N,) sky visibility fraction [0, 1]
      near_l0: (N, 3) mean near-field indirect radiance (over occluded directions)
      dom_dir: (N, 3) dominant near-field bounce direction (unit WS)
      dom_color: (N, 3) dominant directional bounce lobe amplitude (RGB)
      dom_sharpness: (N,) directional concentration [0, 1]
      total_irrad_n: evaluated later per surface normal
    """
    dirs = fibonacci_sphere(n_dirs)  # (D, 3)
    n_pts = len(points)
    rad_out = torch.zeros(n_pts, n_dirs, 3, dtype=torch.float32)
    hit_out = torch.zeros(n_pts, n_dirs, dtype=torch.bool)

    for start in range(0, n_pts, 64):
        p_b = points[start:start + 64]
        B = len(p_b)
        ro = p_b[:, None, :].expand(B, n_dirs, 3).reshape(-1, 3)
        rd = dirs[None, :, :].expand(B, n_dirs, 3).reshape(-1, 3)
        _, hit, hpos, hn, halb, hemi = trace_scene(ro, rd, dynamic_panel=dynamic_panel)
        rad = far_sky_radiance(rd)
        if hit.any():
            shaded = shade_hit_points(hpos[hit], hn[hit], halb[hit], hemi[hit], dynamic_panel=dynamic_panel)
            rad[hit] = shaded
        rad_out[start:start + B] = rad.view(B, n_dirs, 3)
        hit_out[start:start + B] = hit.view(B, n_dirs)

    # Extract compact physical field targets per point:
    # 1) Sky visibility = fraction of sphere seeing far sky
    vis = (~hit_out).float().mean(dim=1)  # (N,)

    # 2) Separate near-field bounce radiance (occluded directions only)
    near_mask = hit_out.float().unsqueeze(-1)  # (N, D, 1)
    near_rad = rad_out * near_mask
    near_luma = (near_rad * torch.tensor([0.2126, 0.7152, 0.0722])).sum(-1)  # (N, D)
    near_sum_w = near_luma.sum(dim=1, keepdim=True).clamp_min(1e-6)
    # First directional moment (mean vector of near-field radiance)
    mean_vec = (near_luma.unsqueeze(-1) * dirs[None, :, :]).sum(dim=1) / near_sum_w  # (N, 3)
    mean_len = mean_vec.norm(dim=-1)  # [0, 1] -> sharpness proxy!
    dom_dir = torch.where(mean_len.unsqueeze(-1) > 1e-4,
                          mean_vec / mean_len.unsqueeze(-1).clamp_min(1e-4),
                          torch.tensor([0.0, 1.0, 0.0]).expand_as(mean_vec))

    # Mean isotropic near-field energy & directional excess along dom_dir
    near_mean_all = near_rad.mean(dim=1)  # (N, 3) = integral of near_rad over 4pi / 4pi
    # Project directional weight w_dir = max(0, dot(dirs, dom_dir))^2
    align = (dirs[None, :, :] * dom_dir[:, None, :]).sum(-1).clamp_min(0.0).square()  # (N, D)
    # Decompose near_rad ~= base_iso + dom_color * exp(k * (dot - 1)) over hit directions
    k_val = (1.5 + 14.0 * mean_len.clamp(0.0, 1.0).square())[:, None]  # (N, 1)
    sg = torch.exp(k_val * ((dirs[None, :, :] * dom_dir[:, None, :]).sum(-1) - 1.0)) * hit_out.float()
    # Least-squares 2-parameter decomposition (near_iso, dom_color) per point
    m00 = hit_out.float().sum(dim=1).clamp_min(1.0)
    m01 = sg.sum(dim=1)
    m11 = (sg * sg).sum(dim=1) + 1e-3
    rhs0 = near_rad.sum(dim=1)  # (N, 3)
    rhs1 = (near_rad * sg.unsqueeze(-1)).sum(dim=1)  # (N, 3)
    det = (m00 * m11 - m01 * m01).clamp_min(1e-4)
    near_iso = ((m11[:, None] * rhs0 - m01[:, None] * rhs1) / det[:, None]).clamp_min(0.0)
    dom_col = ((-m01[:, None] * rhs0 + m00[:, None] * rhs1) / det[:, None]).clamp_min(0.0)

    return dict(
        dirs=dirs,
        radiance=rad_out,
        hit_mask=hit_out,
        visibility=vis,
        near_iso=near_iso,
        near_mean=near_mean_all,
        dom_dir=dom_dir,
        dom_color=dom_col,
        dom_sharpness=mean_len.clamp(0.0, 1.0),
    )


def sample_valid_points(n, seed):
    """Sample interior 3D points strictly outside the central pillar and away from wall contact (<0.12m)."""
    rng = torch.quasirandom.SobolEngine(3, scramble=True, seed=seed)
    pts = []
    while sum(len(x) for x in pts) < n:
        r = rng.draw(n * 2)
        p = torch.stack((
            -1.88 + 3.76 * r[:, 0],
            0.12 + 2.26 * r[:, 1],
            -1.88 + 3.76 * r[:, 2],
        ), -1)
        in_pillar = ((p[:, 0] > PILLAR_MIN[0] - 0.12) & (p[:, 0] < PILLAR_MAX[0] + 0.12) &
                     (p[:, 2] > PILLAR_MIN[2] - 0.12) & (p[:, 2] < PILLAR_MAX[2] + 0.12))
        pts.append(p[~in_pillar])
    return torch.cat(pts, 0)[:n]


@torch.no_grad()
def simulate_ssgi_observations(points, normals, field_data, seed, dropout_rate=0.35):
    """Simulate realistic low-res SSGI observations at surface points (p, n):

    - ssgiAO: local hemisphere visibility around normal n (with small SSGI noise)
    - ssgiDiffuse: cosine-weighted hemisphere diffuse GI (noisy + missing off-screen rays!)
    - ssgiDiffConf: confidence in [0, 1] — drops to 0 in disoccluded / off-screen blind spots!
    """
    g = torch.Generator().manual_seed(seed)
    dirs = field_data["dirs"]  # (D, 3)
    rad = field_data["radiance"]  # (N, D, 3)
    hit = field_data["hit_mask"]  # (N, D)
    N, D = hit.shape

    ndl = (normals[:, None, :] * dirs[None, :, :]).sum(-1).clamp_min(0.0)  # (N, D)
    hemi_w = ndl / ndl.sum(dim=1, keepdim=True).clamp_min(1e-6)  # cosine-weighted hemisphere average

    # True hemisphere AO & diffuse irradiance (pi-normalized: unit white hemisphere -> 1.0)
    true_ao = ((~hit).float() * hemi_w).sum(dim=1)  # sky visibility on hemisphere
    true_diff = (rad * hemi_w.unsqueeze(-1)).sum(dim=1)  # (N, 3)

    # Simulate screen-space limitation:
    # A random camera view axis sees only the front-facing rays; back-facing rays miss screen space!
    cam_dir = torch.nn.functional.normalize(torch.randn(N, 3, generator=g), dim=-1)
    cam_dir[:, 1] = cam_dir[:, 1] * 0.35
    cam_dir = torch.nn.functional.normalize(cam_dir, dim=-1)
    # Rays heading away from camera or behind surfaces fail SSGI trace
    on_screen = ((dirs[None, :, :] * (-cam_dir[:, None, :])).sum(-1) > -0.15)
    # Also simulate disocclusion / edge-of-screen full dropout on dropout_rate of samples
    disoccluded = (torch.rand(N, generator=g) < dropout_rate)

    ssgi_hit = hit & on_screen
    # SSGI only recovers radiance from on-screen hit rays; missed rays return 0 (or partial)
    hit_w = (ssgi_hit.float() * hemi_w).sum(dim=1)
    all_hit_w = (hit.float() * hemi_w).sum(dim=1).clamp_min(1e-5)
    obs_diff = (rad * ssgi_hit.float().unsqueeze(-1) * hemi_w.unsqueeze(-1)).sum(dim=1)
    # Add realistic 1/4-res temporal-filtered SSGI noise (~5%)
    noise = 1.0 + 0.05 * torch.randn(N, 3, generator=g)
    obs_diff = (obs_diff * noise).clamp_min(0.0)
    obs_ao = (true_ao + 0.04 * torch.randn(N, generator=g)).clamp(0.0, 1.0)
    conf = (hit_w / all_hit_w).clamp(0.0, 1.0)

    # Zero out disoccluded / blind-spot samples completely
    obs_diff = torch.where(disoccluded.unsqueeze(-1), torch.zeros_like(obs_diff), obs_diff)
    obs_ao = torch.where(disoccluded, torch.ones_like(obs_ao), obs_ao)
    conf = torch.where(disoccluded, torch.zeros_like(conf), conf)

    return dict(
        true_ao=true_ao,
        true_diff=true_diff,
        ssgi_ao=obs_ao,
        ssgi_diff=obs_diff,
        ssgi_conf=conf,
        disoccluded=disoccluded,
    )


def main():
    torch.set_num_threads(4)
    OUT.mkdir(parents=True, exist_ok=True)
    print("Generating A0 3D multi-bounce spatial ambient dataset...", flush=True)
    pts_train = sample_valid_points(2048, SEED + 1)
    pts_val = sample_valid_points(512, SEED + 2)
    pts_dyn = sample_valid_points(256, SEED + 3)

    tr_data = evaluate_probe_points(pts_train, n_dirs=192, dynamic_panel=False)
    val_data = evaluate_probe_points(pts_val, n_dirs=256, dynamic_panel=False)
    dyn_data = evaluate_probe_points(pts_dyn, n_dirs=256, dynamic_panel=True)

    summary = dict(
        train_points=len(pts_train),
        val_points=len(pts_val),
        dyn_points=len(pts_dyn),
        val_visibility_range=[float(val_data["visibility"].min()), float(val_data["visibility"].max())],
        val_near_iso_mean=val_data["near_iso"].mean(0).tolist(),
        val_dom_sharpness_mean=float(val_data["dom_sharpness"].mean()),
        dyn_mean_delta=float((dyn_data["radiance"].mean((0, 1)) - val_data["radiance"].mean((0, 1))).abs().mean()),
    )
    torch.save(dict(pts_train=pts_train, tr_data=tr_data, pts_val=pts_val, val_data=val_data,
                    pts_dyn=pts_dyn, dyn_data=dyn_data), OUT / "dataset.pt")
    (OUT / "scene_summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print("A0 dataset saved:", json.dumps(summary, indent=2), flush=True)


if __name__ == "__main__":
    main()
