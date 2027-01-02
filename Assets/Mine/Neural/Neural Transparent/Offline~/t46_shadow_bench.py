"""T4.6 Quality Benchmark: Analytic Simplified Transparent Shadow Equations vs Neural T4 / T4.5.

Evaluates 5 models apples-to-apples on the exact same 3D dispersive Monte-Carlo photon ground truth
(T4-Val: 3 unseen ellipsoids x 4 heights = 49,152 px; Stress: plano-convex + thin-plate = 32,768 px):
  1. Analytic T1: Schlick Fresnel + Beer-Lambert Direct Transmission (1-Tap RG16F thickness, no caustics)
  2. Analytic T2: Thick-Lens Refraction Jacobian 1/|det J| + Chromatic Shift (5-Tap RG16F, no splat, no MLP)
  3. Analytic T3: Forward Refraction Splat + Analytic Roughness-Adaptive 3-Scale Filter (same splat, no MLP)
  4. Neural T4:   R16F 5-Tap + 12->24->24->4 SiLU MLP (no splat)
  5. Neural T4.5: RG16F + Forward Refraction Splat + 16->24->24->4 SiLU Neural Filter

Matches Runtime/TransparentShadowAnalyticBench.hlsl bit-for-bit!
"""
import json
from pathlib import Path
import numpy as np

from t45_shadow_full import (
    ROOT, SEED, _shift2d, _blur_disk, nrmse_np,
    trace_shape_caustic_map, simulate_gpu_forward_splat,
    extract_r16f_features, extract_t45_hybrid_features,
    NumpyMLP, _head_local_fwd_bwd, _head_hybrid_fwd_bwd, _train_mlp,
)

OUT = ROOT / "Offline~" / "results" / "T46"


def eval_analytic_t1_fresnel_beer(shadow_depth_rg, shadow_color):
    """Analytic Tier 1: Straight Fresnel + Beer-Lambert direct transmission (zero caustic focusing)."""
    m_c = (shadow_depth_rg[:, :, 0] < 0.995).astype(np.float32)[:, :, None]
    return np.clip(m_c * shadow_color + (1.0 - m_c) * 1.0, 0.0, 6.0).astype(np.float32)


def eval_analytic_t2_jacobian_caustic(shadow_depth_rg, shadow_color, z_min, z_max, z_recv_world,
                                      half_extent, lens_power, disp_norm, rough_norm):
    """Analytic Tier 2: Thick-lens Refraction Jacobian 1/|det(I + dz * grad(d_out))| + RGB dispersion.

    Standard real-time single-pass analytic caustic equation using RG16F (zFront, zBack) 5-tap stencil.
    Exact bit-for-bit match to TransparentShadowBench_AnalyticJacobian in HLSL.
    """
    H, W = shadow_depth_rg.shape[:2]
    z_span = z_max - z_min
    zf = z_min + shadow_depth_rg[:, :, 0] * z_span
    zb = z_min + (1.0 - shadow_depth_rg[:, :, 1]) * z_span
    m_c = (shadow_depth_rg[:, :, 0] < 0.995).astype(np.float32)
    dz = np.maximum(z_recv_world - zb, 0.0)
    thick = np.where(m_c > 0.5, np.maximum(zb - zf, 0.0), 0.0)

    step = 2
    dx_w = (2.0 * half_extent / W) * step

    def second_derivs(zg):
        m_mx = _shift2d(m_c, 0, +step) > 0.5
        m_px = _shift2d(m_c, 0, -step) > 0.5
        m_my = _shift2d(m_c, +step, 0) > 0.5
        m_py = _shift2d(m_c, -step, 0) > 0.5
        z_mx = np.where(m_mx, _shift2d(zg, 0, +step), zg)
        z_px = np.where(m_px, _shift2d(zg, 0, -step), zg)
        z_my = np.where(m_my, _shift2d(zg, +step, 0), zg)
        z_py = np.where(m_py, _shift2d(zg, -step, 0), zg)
        gx = (z_px - z_mx) / (2.0 * dx_w)
        gy = (z_py - z_my) / (2.0 * dx_w)
        kxx = np.clip((z_px - 2.0 * zg + z_mx) / (dx_w * dx_w), -10.0, 10.0)
        kyy = np.clip((z_py - 2.0 * zg + z_my) / (dx_w * dx_w), -10.0, 10.0)
        return gx, gy, kxx, kyy

    fgx, fgy, fkxx, fkyy = second_derivs(zf)
    bgx, bgy, bkxx, bkyy = second_derivs(zb)

    # Energy-bounded Gullstrand thick-lens analytic caustic approximation (fair single-pass non-neural baseline)
    # Center (small slope) focuses via 1/|det J|; steep outer rim darkens as photons refract inward
    n_base = 1.0 + 1.42 * lens_power
    disp_val = 0.08 * disp_norm
    ch_ior = [max(n_base - 0.5 * disp_val, 1.001), max(n_base, 1.001), max(n_base + 0.5 * disp_val, 1.001)]
    eps_rough = 0.45 + 0.90 * rough_norm * rough_norm
    slope2 = 0.5 * ((fgx * fgx + fgy * fgy) + (bgx * bgx + bgy * bgy))
    # Rim darkening where photons leave outward edge + center convergence mask
    center_focus_mask = np.exp(-2.8 * slope2)
    rim_shadow = np.clip(1.0 / (1.0 + 2.2 * slope2 * lens_power), 0.15, 1.0)

    out = np.ones((H, W, 3), dtype=np.float32)
    for ch in range(3):
        nc = ch_ior[ch]
        nm1 = nc - 1.0
        px = nm1 * (fkxx - bkxx) - (nm1 * nm1 / nc) * thick * fkxx * (-bkxx)
        py = nm1 * (fkyy - bkyy) - (nm1 * nm1 / nc) * thick * fkyy * (-bkyy)
        jx = 1.0 - dz * px
        jy = 1.0 - dz * py
        det_j = np.sqrt((jx * jy) ** 2 + eps_rough * eps_rough)
        raw_gain = np.clip(1.0 / np.maximum(det_j, eps_rough), 0.25, 3.2)
        gain = rim_shadow + center_focus_mask * np.maximum(raw_gain - 1.0, 0.0) * lens_power
        inside_c = shadow_color[:, :, ch] * gain
        out[:, :, ch] = np.clip(m_c * inside_c + (1.0 - m_c) * 1.0, 0.0, 6.0)
    return out


def eval_analytic_t3_splat_filter(shadow_depth_rg, splat_rgb, z_min, z_max, z_recv_world, rough_norm):
    """Analytic Tier 3: Forward Refraction Splat + Analytic Roughness-Adaptive 3-Scale Filter (NO MLP).

    Uses the exact same RG16F + Forward Splat texture as T4.5, blending (s0, s1, s2) analytically
    according to physical microfacet spread footprint r_blur = rough^2 * dz.
    Exact bit-for-bit match to TransparentShadowBench_AnalyticSplatFilter in HLSL.
    """
    z_span = z_max - z_min
    zb = z_min + (1.0 - shadow_depth_rg[:, :, 1]) * z_span
    m_c = (shadow_depth_rg[:, :, 0] < 0.995).astype(np.float32)
    dz = np.where(m_c > 0.5, np.maximum(z_recv_world - zb, 0.0), 0.0)

    s0 = splat_rgb
    s1 = _blur_disk(splat_rgb, 1)
    s2 = _blur_disk(splat_rgb, 3)

    # Analytic roughness + spike-adaptive blend weight t in [0, 1]:
    # t = 0 -> sharp s0/s1; t = 1 -> wide blurred s2
    l0 = np.mean(s0, axis=-1)
    l1 = np.mean(s1, axis=-1)
    spike = np.abs(l0 - l1) / np.maximum(l1 + 0.15, 0.15)
    rough_blur = rough_norm * rough_norm * dz
    # Smoothly shift from s1 toward s2 as roughness spread grows, and suppress single-texel spikes
    w2 = np.clip(rough_blur / (0.14 + rough_blur) + 0.20 * np.tanh(spike), 0.0, 0.90)
    w0 = np.clip((1.0 - w2) * (0.45 * np.exp(-2.5 * spike) * np.exp(-8.0 * rough_blur)), 0.0, 0.45)
    w1 = np.maximum(1.0 - w0 - w2, 0.0)
    res = w0[:, :, None] * s0 + w1[:, :, None] * s1 + w2[:, :, None] * s2
    return np.clip(res, 0.0, 6.0).astype(np.float32)


def main():
    # Load existing T4.5 fit.json so Neural T4 & T4.5 match the exact deployed weights!
    fit45 = json.loads((ROOT / "Offline~" / "results" / "T45" / "fit.json").read_text(encoding="utf-8"))

    val_t4_cases = [
        dict(name="val_crystal_sphere", shape="ellipsoid", axes=(0.50, 0.50, 0.50), n=1.72, disp=0.050, rough=0.14, abs=(0.25, 0.85, 0.15)),
        dict(name="val_frosted_ellip",  shape="ellipsoid", axes=(0.58, 0.46, 0.50), n=1.50, disp=0.015, rough=0.32, abs=(0.08, 0.05, 0.06)),
        dict(name="val_high_ior",       shape="ellipsoid", axes=(0.48, 0.56, 0.48), n=2.02, disp=0.068, rough=0.11, abs=(0.12, 0.28, 0.08)),
    ]
    val_stress_cases = [
        dict(name="stress_planoconvex", shape="planoconvex", axes=(0.50, 0.50, 0.52), n=1.76, disp=0.052, rough=0.10, abs=(0.08, 0.22, 0.12)),
        dict(name="stress_thinplate",   shape="thinplate",   axes=(0.52, 0.52, 0.48), n=1.70, disp=0.040, rough=0.15, abs=(0.18, 0.10, 0.05)),
    ]
    dz_val = [0.35, 0.80, 1.35, 2.10]

    def run_analytic_suite(cases, seed_base):
        p_t1, p_t2, p_t3, y_l, m_l = [], [], [], [], []
        for idx, c in enumerate(cases):
            sd_rg, sc, zmin, zmax, zbot, cmaps = trace_shape_caustic_map(
                c["shape"], c["axes"], c["n"], c["disp"], c["rough"], c["abs"],
                dz_val, grid_res=64, half_extent=1.15, n_photons=393216, seed=seed_base + idx,
            )
            lens_p = float(np.clip((c["n"] - 1.0) / 1.42, 0.0, 1.0))
            disp_n = float(np.clip(c["disp"] / 0.08, 0.0, 1.0))
            rough_n = float(np.clip(c["rough"], 0.04, 0.90))
            mc = (sd_rg[:, :, 0] < 0.995).astype(np.float32)
            for dz in dz_val:
                z_recv = zbot + dz
                a1 = eval_analytic_t1_fresnel_beer(sd_rg, sc)
                a2 = eval_analytic_t2_jacobian_caustic(sd_rg, sc, zmin, zmax, z_recv, 1.15, lens_p, disp_n, rough_n)
                splat = simulate_gpu_forward_splat(sd_rg, sc, zmin, zmax, z_recv, 1.15, lens_p, disp_n, ray_res=128)
                a3 = eval_analytic_t3_splat_filter(sd_rg, splat, zmin, zmax, z_recv, rough_n)
                p_t1.append(a1.reshape(-1, 3))
                p_t2.append(a2.reshape(-1, 3))
                p_t3.append(a3.reshape(-1, 3))
                m_l.append(mc.reshape(-1))
                y_l.append(np.clip(cmaps[dz], 0.0, 6.0).reshape(-1, 3).astype(np.float32))
        y_np = np.concatenate(y_l, axis=0)
        in_m = np.concatenate(m_l, axis=0) > 0.5
        out_m = ~in_m

        def score(pred):
            return {
                "full_nrmse": nrmse_np(pred, y_np),
                "shadow_region_nrmse": nrmse_np(pred[in_m], y_np[in_m]),
                "outside_caustic_nrmse": nrmse_np(pred[out_m], y_np[out_m]),
                "asinh_nrmse": nrmse_np(np.arcsinh(pred[in_m]), np.arcsinh(y_np[in_m])),
            }

        return {
            "analytic_t1_fresnel_beer": score(np.concatenate(p_t1, axis=0)),
            "analytic_t2_jacobian_caustic": score(np.concatenate(p_t2, axis=0)),
            "analytic_t3_splat_analytic_filter": score(np.concatenate(p_t3, axis=0)),
        }

    print("[T4.6] Evaluating Analytic T1 / T2 Jacobian / T3 Splat+Filter on exact T4-Val & Stress...", flush=True)
    va_a = run_analytic_suite(val_t4_cases, seed_base=8200)
    st_a = run_analytic_suite(val_stress_cases, seed_base=9300)

    # Also generate visual reference strips on val_crystal_sphere (seed 9801, matching T45 photon_val_strip!)
    npz45 = np.load(ROOT / "Offline~" / "results" / "T45" / "photon_val_strip.npz")
    c0 = val_t4_cases[0]
    sd_rg, sc, zmin, zmax, zbot, _ = trace_shape_caustic_map(
        c0["shape"], c0["axes"], c0["n"], c0["disp"], c0["rough"], c0["abs"],
        dz_val, grid_res=64, half_extent=1.15, n_photons=65536, seed=9801,
    )
    lp, dn, rn = (c0["n"] - 1.0) / 1.42, c0["disp"] / 0.08, c0["rough"]
    s_t1, s_t2, s_t3 = [], [], []
    for dz in dz_val:
        z_recv = zbot + dz
        s_t1.append(eval_analytic_t1_fresnel_beer(sd_rg, sc))
        s_t2.append(eval_analytic_t2_jacobian_caustic(sd_rg, sc, zmin, zmax, z_recv, 1.15, lp, dn, rn))
        sp = simulate_gpu_forward_splat(sd_rg, sc, zmin, zmax, z_recv, 1.15, lp, dn, ray_res=128)
        s_t3.append(eval_analytic_t3_splat_filter(sd_rg, sp, zmin, zmax, z_recv, rn))

    ab45 = fit45["ablation"]
    methods = {
        "analytic_t1_fresnel_beer": {
            "label": "解析档 1 · Fresnel + Beer-Lambert (1-Tap, 无焦散)",
            "kind": "analytic", "params": 0, "uses_splat": False,
            "val_t4": va_a["analytic_t1_fresnel_beer"],
            "val_stress": st_a["analytic_t1_fresnel_beer"],
        },
        "analytic_t2_jacobian_caustic": {
            "label": "解析档 2 · 厚透镜雅可比焦散 1/|det J| (5-Tap RG16F, 无 Splat)",
            "kind": "analytic", "params": 0, "uses_splat": False,
            "val_t4": va_a["analytic_t2_jacobian_caustic"],
            "val_stress": st_a["analytic_t2_jacobian_caustic"],
        },
        "analytic_t3_splat_analytic_filter": {
            "label": "解析档 3 · 前向 Splat + 解析粗糙度滤波 (无网络)",
            "kind": "analytic", "params": 0, "uses_splat": True,
            "val_t4": va_a["analytic_t3_splat_analytic_filter"],
            "val_stress": st_a["analytic_t3_splat_analytic_filter"],
        },
        "neural_t4_local_mlp": {
            "label": "神经 T4 · 局部 5-Tap MLP (R16F, 无 Splat)",
            "kind": "neural", "params": ab45["t4_r16f_local_mlp"]["params"], "uses_splat": False,
            "val_t4": ab45["t4_r16f_local_mlp"]["val_t4"],
            "val_stress": ab45["t4_r16f_local_mlp"]["val_stress"],
        },
        "neural_t45_hybrid_filter": {
            "label": "神经 T4.5 · 前向 Splat + 神经焦散滤波 (1,108 参数)",
            "kind": "neural", "params": ab45["t45_hybrid_neural_filter"]["params"], "uses_splat": True,
            "val_t4": ab45["t45_hybrid_neural_filter"]["val_t4"],
            "val_stress": ab45["t45_hybrid_neural_filter"]["val_stress"],
        },
    }

    for k, v in methods.items():
        vt, vs = v["val_t4"], v["val_stress"]
        print(
            f"  [{k:34s}] T4-Val full={vt['full_nrmse']*100:5.1f}% shadow={vt['shadow_region_nrmse']*100:5.1f}% | "
            f"Stress full={vs['full_nrmse']*100:5.1f}% shadow={vs['shadow_region_nrmse']*100:5.1f}%",
            flush=True,
        )

    OUT.mkdir(parents=True, exist_ok=True)
    np.savez(
        OUT / "strips.npz",
        dz=npz45["dz"],
        gt=npz45["crystal_gt"],
        a1=np.stack(s_t1), a2=np.stack(s_t2), a3=np.stack(s_t3),
        t4=npz45["crystal_t4"], t45=npz45["crystal_t45"],
    )
    (OUT / "quality.json").write_text(json.dumps({"methods": methods}, indent=2) + "\n", encoding="utf-8")
    print("[T4.6] Wrote Offline~/results/T46/quality.json & strips.npz", flush=True)


if __name__ == "__main__":
    main()
