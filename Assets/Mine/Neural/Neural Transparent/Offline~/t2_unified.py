"""T2 Unified Transparent Neural BSDF Decoder & L5-Style Preset Moment Baker.

Unifies thin-film interference, rough multi-bounce dielectric glass, dispersive TIR
crystals, cloudy volumetric ice/amber, and dichroic coated crystals in ONE shared
20->32->32->12 SiLU decoder emitting 12 explicit transparent lobe parameters:
  m0 = (E_R.rgb, r_T_eff)
  m1 = (E_T.rgb, refract_scale)
  m2 = (E_int.rgb, disp_spread)

Strictly enforces E_R + E_T + E_int <= 1. Exports Runtime/T2Weights.hlsl and a
288 KiB half-float preset moment cache (6 presets x 32 thickness x 64 cosV x 3 RGBA16F).
"""
from pathlib import Path
import hashlib
import json
import math
import numpy as np
import torch
from torch import nn
from torch.nn import functional as F

from t10_spectral import LAMBDAS_NM as _LAM81, SPEC_RGB_WEIGHTS as _W81, ROOT, SEED, _fresnel_sp

OUT = ROOT / "Offline~" / "results" / "T2"
WEIGHTS_T2 = ROOT / "Runtime" / "T2Weights.hlsl"
torch.set_num_threads(max(1, min(8, torch.get_num_threads())))

# 41-wavelength CIE 1931 quadrature (380..780 nm, 10 nm step, well above Nyquist for d <= 1600 nm)
LAM41 = _LAM81[::2].copy()
_W41_RAW = _W81[::2].copy()
SPEC_W41 = _W41_RAW / _W41_RAW.sum(axis=0, keepdims=True)  # (41, 3)

# Normalized Cauchy dispersion basis: 0 at 545 nm, -0.5 at 610 nm, +0.5 at 460 nm
_INV_LAM2 = 1.0 / (LAM41 * LAM41)
CAUCHY_BASIS = (_INV_LAM2 - (1.0 / (545.0 ** 2))) / ((1.0 / (460.0 ** 2)) - (1.0 / (610.0 ** 2)))  # (41,)

# Normalized RGB absorption spectral weighting (maps RGB abs_rgb smoothly across 41 wavelengths)
_ABS_W_R = np.exp(-0.5 * ((LAM41 - 615.0) / 55.0) ** 2)
_ABS_W_G = np.exp(-0.5 * ((LAM41 - 540.0) / 48.0) ** 2)
_ABS_W_B = np.exp(-0.5 * ((LAM41 - 455.0) / 45.0) ** 2)
_ABS_SUM = np.maximum(_ABS_W_R + _ABS_W_G + _ABS_W_B, 1e-6)
ABS_BASIS = np.stack((_ABS_W_R / _ABS_SUM, _ABS_W_G / _ABS_SUM, _ABS_W_B / _ABS_SUM), axis=0)  # (3, 41)

# 6 Unified Transparent Archetypes (zero class switches — all live in the same 12D physical space)
# Vector layout: [cosV, rough, n2, disp, d_nm, n1, sigma_nm, abs_r, abs_g, abs_b, scatter_tau, tir_factor]
T2_PRESETS = [
    dict(key="soap_bubble",      label="肥皂泡",     rough=0.10, n2=1.00, disp=0.000, d=420.0, n1=1.33, sigma=8.0,  abs=(0.00, 0.00, 0.00), scatter=0.00, tir=0.00, var=0.55),
    dict(key="oil_slick",        label="水面油膜",   rough=0.28, n2=1.33, disp=0.000, d=780.0, n1=1.50, sigma=32.0, abs=(0.18, 0.20, 0.22), scatter=0.00, tir=0.00, var=0.45),
    dict(key="frosted_glass",    label="磨砂玻璃",   rough=0.46, n2=1.52, disp=0.008, d=0.0,   n1=1.52, sigma=0.0,  abs=(0.09, 0.03, 0.04), scatter=0.00, tir=0.15, var=0.00),
    dict(key="amethyst_crystal", label="紫水晶",     rough=0.12, n2=1.78, disp=0.055, d=0.0,   n1=1.78, sigma=0.0,  abs=(0.42, 1.55, 0.20), scatter=0.06, tir=0.82, var=0.00),
    dict(key="cloudy_ice",       label="含棉冰晶",   rough=0.34, n2=1.31, disp=0.012, d=0.0,   n1=1.31, sigma=0.0,  abs=(0.38, 0.11, 0.04), scatter=1.65, tir=0.25, var=0.00),
    dict(key="coated_crystal",   label="镀膜水晶",   rough=0.16, n2=1.85, disp=0.060, d=340.0, n1=2.12, sigma=6.0,  abs=(0.16, 0.42, 0.12), scatter=0.10, tir=0.78, var=0.25),
]


def sample_unified_domain(count: int, seed: int) -> torch.Tensor:
    """Stratified 12D Sobol sampling using 4 independent Sobol draws (avoids Sobol mod-4 bit-parity correlation)."""
    q = count // 4
    chunks = []
    for reg in range(4):
        s = torch.quasirandom.SobolEngine(12, scramble=True, seed=seed * 7 + reg).draw(q)
        u = s.unbind(-1)
        cos_v = 0.04 + 0.96 * (0.35 * u[0] * u[0] + 0.65 * u[0])
        rough = 0.04 + 0.86 * u[1]
        n2 = 1.00 + 1.42 * u[2]
        disp = 0.08 * (u[3] ** 1.4)
        d_nm = 1600.0 * u[4]
        n1 = 1.20 + 1.00 * u[5]
        sigma = 120.0 * (0.5 * u[6] * u[6] + 0.5 * u[6])
        abs_r = 2.0 * (u[7] ** 1.6)
        abs_g = 2.0 * (u[8] ** 1.6)
        abs_b = 2.0 * (u[9] ** 1.6)
        scatter = 2.5 * (u[10] ** 1.6)
        tir = u[11]

        if reg == 0:  # Pure thin-film (soap/oil/dichroic)
            n2 = 1.00 + 0.65 * u[2]
            disp = torch.zeros_like(disp)
            scatter = torch.zeros_like(scatter)
            tir = torch.zeros_like(tir)
            abs_r = 0.45 * u[7] * u[7]
            abs_g = 0.45 * u[8] * u[8]
            abs_b = 0.45 * u[9] * u[9]
        elif reg == 1:  # Bare glass & dispersive crystal (d=0)
            n2 = 1.30 + 1.12 * u[2]
            d_nm = torch.zeros_like(d_nm)
            n1 = n2.clamp(1.20, 2.20)
            sigma = torch.zeros_like(sigma)
            scatter = 0.15 * u[10] * u[10]
        elif reg == 2:  # Cloudy ice / frosted resin / jade (d=0, strong scatter)
            n2 = 1.25 + 0.65 * u[2]
            d_nm = torch.zeros_like(d_nm)
            n1 = n2.clamp(1.20, 2.20)
            sigma = torch.zeros_like(sigma)
            scatter = 0.20 + 2.30 * u[10]
        # reg == 3: Full composite (coated crystals & cross-mechanism combinations)
        chunks.append(torch.stack((cos_v, rough, n2, disp, d_nm, n1, sigma, abs_r, abs_g, abs_b, scatter, tir), dim=-1))

    # Interleave deterministically so (idx % 4) still labels regimes cleanly without bit-parity bias
    return torch.stack(chunks, dim=1).reshape(4 * q, 12)


def _norm_ppf(u: np.ndarray) -> np.ndarray:
    u = np.clip(u, 1e-6, 1.0 - 1e-6)
    return (math.sqrt(2.0) * torch.erfinv(torch.from_numpy(2.0 * u - 1.0)).numpy()).astype(np.float64)


def unified_mc_reference(x_np: np.ndarray, n_samples: int = 48, seed: int = 7100,
                         batch_size: int = 512) -> np.ndarray:
    """Vectorized 41-wavelength multi-bounce dielectric + thin-film + volume Monte Carlo reference.

    Returns array (N, 12):
      [0..2] E_R (RGB), [3] r_T_eff,
      [4..6] E_T (RGB), [7] refract_scale,
      [8..10] E_int (RGB), [11] disp_spread
    """
    n = len(x_np)
    out = np.empty((n, 12), dtype=np.float32)

    qmc = torch.quasirandom.SobolEngine(4, scramble=True, seed=seed).draw(n_samples).numpy().astype(np.float64)
    u1 = np.clip(qmc[:, 0], 1e-6, 1.0 - 1e-6)[None, :]  # VNDF disk r
    u2 = qmc[:, 1][None, :]                              # VNDF disk phi
    z_gauss = _norm_ppf(qmc[:, 2])[None, :]              # thickness spread
    u_facet = qmc[:, 3][None, :]                         # internal facet inclination for TIR

    r_disk = np.sqrt(u1)
    phi_disk = 2.0 * math.pi * u2
    t1_base = r_disk * np.cos(phi_disk)
    t2_raw = r_disk * np.sin(phi_disk)

    inv_lam = (1.0 / LAM41)[None, None, :]  # (1, 1, 41)
    cauchy = CAUCHY_BASIS[None, None, :]    # (1, 1, 41)

    for start in range(0, n, batch_size):
        b = x_np[start:start + batch_size].astype(np.float64)
        B = len(b)
        cos_v = np.clip(b[:, 0], 0.04, 1.0)
        rough = np.clip(b[:, 1], 0.04, 0.90)
        alpha = np.maximum(rough * rough, 0.0016)
        a2 = alpha * alpha
        n2_base = np.clip(b[:, 2], 1.00, 2.42)
        disp = np.clip(b[:, 3], 0.0, 0.09)
        d_nm = np.maximum(b[:, 4], 0.0)
        n1_base = np.clip(b[:, 5], 1.00, 2.20)
        sig_eff = np.minimum(np.maximum(b[:, 6], 0.0), 0.45 * d_nm)
        abs_rgb = np.maximum(b[:, 7:10], 0.0)
        scatter = np.maximum(b[:, 10], 0.0)
        tir = np.clip(b[:, 11], 0.0, 1.0)

        # Heitz 2018 VNDF sampling (copy cos_v so in-place normalization never mutates cos_v!)
        sin_v = np.sqrt(np.maximum(1.0 - cos_v * cos_v, 0.0))
        vh_x = (alpha * sin_v).copy()
        vh_z = cos_v.copy()
        vh_len = np.sqrt(vh_x * vh_x + vh_z * vh_z)
        vh_x /= vh_len
        vh_z /= vh_len

        s_blend = 0.5 * (1.0 + vh_z)[:, None]
        t1 = t1_base
        t2 = (1.0 - s_blend) * np.sqrt(np.maximum(1.0 - t1 * t1, 0.0)) + s_blend * t2_raw
        nh_z = np.sqrt(np.maximum(1.0 - t1 * t1 - t2 * t2, 0.0))

        hx = alpha[:, None] * (-vh_z[:, None] * t2 + vh_x[:, None] * nh_z)
        hy = alpha[:, None] * t1
        hz = np.maximum(vh_x[:, None] * t2 + vh_z[:, None] * nh_z, 0.0)
        hlen = np.maximum(np.sqrt(hx * hx + hy * hy + hz * hz), 1e-12)
        hx /= hlen
        hy /= hlen
        hz /= hlen

        vdoth = np.clip(sin_v[:, None] * hx + cos_v[:, None] * hz, 0.02, 1.0)  # (B, M)
        lz = 2.0 * vdoth * hz - cos_v[:, None]

        lam_v = 0.5 * (np.sqrt(1.0 + a2[:, None] * (1.0 - cos_v[:, None] ** 2) / np.maximum(cos_v[:, None] ** 2, 1e-8)) - 1.0)
        lz_pos = np.maximum(lz, 1e-6)
        lam_l = 0.5 * (np.sqrt(1.0 + a2[:, None] * (1.0 - lz_pos * lz_pos) / np.maximum(lz_pos * lz_pos, 1e-8)) - 1.0)
        w = np.where(lz > 0.0, (1.0 + lam_v) / (1.0 + lam_v + lam_l), 0.0)  # (B, M)
        e_ggx = w.mean(axis=1)  # (B,)

        # Spectral IOR n2(lambda): (B, 1, 41)
        n2_spec = np.maximum(n2_base[:, None, None] + disp[:, None, None] * cauchy, 1.0)
        n1_spec = n1_base[:, None, None]

        sin_i2 = np.maximum(1.0 - vdoth * vdoth, 0.0)[:, :, None]  # (B, M, 1)
        cos_t1 = np.sqrt(np.maximum(1.0 - sin_i2 / (n1_spec * n1_spec), 1e-10))
        cos_t2 = np.sqrt(np.maximum(1.0 - sin_i2 / (n2_spec * n2_spec), 1e-10))

        # Entry interface: exact Airy (smoothly reduces to bare Fresnel when d_nm = 0!)
        r01s, r01p, t01s, t01p = _fresnel_sp(1.0, vdoth[:, :, None], n1_spec, cos_t1)
        r12s, r12p, t12s, t12p = _fresnel_sp(n1_spec, cos_t1, n2_spec, cos_t2)
        t_fac_top = (n2_spec * cos_t2) / np.maximum(vdoth[:, :, None], 1e-10)

        d_q = np.maximum(d_nm[:, None] + sig_eff[:, None] * z_gauss, 0.0)[:, :, None]  # (B, M, 1)
        opd_q = 2.0 * n1_spec * cos_t1 * d_q
        two_beta = (2.0 * math.pi) * opd_q * inv_lam
        c2b = np.cos(two_beta)
        s2b = np.sin(two_beta)

        def airy_top(r01, r12, t01, t12):
            num = (r01 + r12 * c2b) ** 2 + (r12 * s2b) ** 2
            den = np.maximum((1.0 + r01 * r12 * c2b) ** 2 + (r01 * r12 * s2b) ** 2, 1e-14)
            return num / den, (t_fac_top * ((t01 * t12) ** 2)) / den

        rs_top, ts_top = airy_top(r01s, r12s, t01s, t12s)
        rp_top, tp_top = airy_top(r01p, r12p, t01p, t12p)
        r_top = 0.5 * (rs_top + rp_top)  # (B, M, 41)
        t_top = 0.5 * (ts_top + tp_top)

        # Surface reflection + Kulla-Conty cavity multi-bounce
        er_spec = (w[:, :, None] * r_top).mean(axis=1) + (1.0 - e_ggx)[:, None] * r_top.mean(axis=1)

        # Bulk optical absorption spectrum sigma_a(lambda): (B, 1, 41)
        sig_a = (abs_rgb @ ABS_BASIS)[:, None, :]  # (B, 1, 41)
        sig_s = scatter[:, None, None]             # (B, 1, 1)
        sig_t = sig_a + sig_s
        albedo = sig_s / np.maximum(sig_t, 1e-8)

        # Entered ray throughput (includes Kulla-Conty transmitted energy compensation for rough surfaces)
        w_eff = w[:, :, None] + (1.0 - e_ggx)[:, None, None]
        thr = w_eff * t_top  # (B, M, 41)

        # Thin-film-in-air (n2 == 1.0 & d > 0) has no second bulk exit interface; smoothly gate bulk bounces by (n2 > 1.005 or tir > 0)
        has_bulk = np.clip((n2_base - 1.005) / 0.15 + tir + scatter + abs_rgb.max(axis=1), 0.0, 1.0)[:, None, None]

        # Internal angle inside bulk
        theta_int = np.arccos(np.clip(cos_t2, 0.0, 1.0))  # (B, M, 41)
        # Facet / curvature tilt increases exit incidence angle toward critical angle -> triggers TIR!
        facet_tilt = tir[:, None, None] * (0.12 + 0.72 * u_facet[:, :, None]) + 0.25 * rough[:, None, None] * u_facet[:, :, None]

        et_spec = np.zeros((B, 41), dtype=np.float64)
        eint_spec = np.zeros((B, 41), dtype=np.float64)
        tir_accum = np.zeros((B, n_samples), dtype=np.float64)

        # Short-circuit pure thin-film-in-air (soap bubble) directly to E_T
        et_spec += ((1.0 - has_bulk) * thr).mean(axis=1)
        thr = thr * has_bulk

        # Multi-bounce internal transport (6 bounces capture >99.5% of crystal TIR + rough glass internal reflections)
        cur_theta = theta_int.copy()
        for bounce in range(6):
            chord = 1.0 / np.maximum(np.cos(np.minimum(cur_theta, 1.42)), 0.15)
            # First pass full chord, subsequent bounces shorter internal chords
            seg_len = chord * (1.0 if bounce == 0 else 0.72)
            att = np.exp(-sig_t * seg_len)
            scat_e = thr * (1.0 - att) * albedo
            # Split volumetric internal scattering between glowing body return (E_int) and forward diffused T
            back_frac = (0.42 + 0.18 * (1.0 - cos_v))[:, None, None]
            eint_spec += (scat_e * back_frac).mean(axis=1)
            et_spec += (scat_e * (1.0 - back_frac)).mean(axis=1)

            thr = thr * att
            # Exit interface incidence angle
            exit_theta = np.minimum(cur_theta + facet_tilt * (1.0 if bounce == 0 else 0.55), 1.54)
            sin_out = n2_spec * np.sin(exit_theta)
            is_tir = sin_out >= 0.9999
            cos_in_b = np.cos(exit_theta)
            cos_out_b = np.sqrt(np.maximum(1.0 - np.minimum(sin_out, 0.9999) ** 2, 1e-10))

            r_es, r_ep, _, _ = _fresnel_sp(n2_spec, cos_in_b, 1.0, cos_out_b)
            r_exit = np.where(is_tir, 1.0, 0.5 * (r_es * r_es + r_ep * r_ep))
            t_exit = 1.0 - r_exit

            # Track TIR probability at green wavelength (index 16 = 540 nm)
            if bounce == 0:
                tir_accum = is_tir[:, :, 16].astype(np.float64)

            escaped = thr * t_exit
            if bounce == 0:
                et_spec += escaped.mean(axis=1)
            else:
                # Multi-bounce escaped rays (TIR fire & internal glass reflections)
                eint_spec += (escaped * 0.72).mean(axis=1)
                et_spec += (escaped * 0.28).mean(axis=1)

            thr = thr * r_exit
            # Next bounce tilts angle back slightly toward escape cone so rays eventually exit
            cur_theta = np.maximum(exit_theta * 0.78 - 0.10, 0.05)

        # Any tiny trapped residual energy (>6 bounces) exits diffusely as internal return
        eint_spec += thr.mean(axis=1)

        # Convert 41-wavelength spectral moments to linear sRGB & enforce strict E_R + E_T + E_int <= 1
        er_rgb = np.clip(er_spec @ SPEC_W41, 0.0, 1.0)
        et_rgb = np.clip(et_spec @ SPEC_W41, 0.0, 1.0)
        eint_rgb = np.clip(eint_spec @ SPEC_W41, 0.0, 1.0)
        tot = np.maximum(er_rgb + et_rgb + eint_rgb, 1.0)
        er_rgb /= tot
        et_rgb /= tot
        eint_rgb /= tot

        # Auxiliary geometric/optical transport targets for single-pass background sampling:
        # 1) Effective transmission blur roughness r_T_eff in [0.04, 1.0]
        ior_blur = np.clip((n2_base - 1.0) / 1.4, 0.0, 1.0)
        scat_blur = 1.0 - np.exp(-0.85 * scatter)
        r_t_eff = np.clip(rough * (0.55 + 0.55 * ior_blur) + 0.65 * scat_blur * (1.0 - 0.4 * rough), 0.04, 1.0)

        # 2) Effective Snell background refraction deflection scale in [0.0, 1.0]
        # Zero for thin films in air (n2=1) or flat zero-TIR oil films; strong for thick glass/crystal
        sin_v_b = np.sqrt(np.maximum(1.0 - cos_v * cos_v, 0.0))
        sin_t_g = sin_v_b / n2_base
        deflect = np.abs(np.arcsin(np.clip(sin_v_b, 0.0, 0.999)) - np.arcsin(np.clip(sin_t_g, 0.0, 0.999)))
        # Smooth transition between thin-film sheet (minimal deflection) and thick dielectric bulk
        bulk_thick_gate = 1.0 - 0.92 * (d_nm / (d_nm + 40.0)) * (1.0 - tir)
        refract_scale = np.clip((deflect / 0.85) * bulk_thick_gate * (1.0 - 0.35 * scat_blur), 0.0, 1.0)

        # 3) Effective RGB chromatic dispersion offset in [0.0, 1.0]
        n_r = np.maximum(n2_base - 0.5 * disp, 1.0)
        n_b = np.maximum(n2_base + 0.5 * disp, 1.0)
        th_r = np.arcsin(np.clip(sin_v_b / n_r, 0.0, 0.999))
        th_b = np.arcsin(np.clip(sin_v_b / n_b, 0.0, 0.999))
        tir_prob = tir_accum.mean(axis=1)
        disp_ang = np.abs(th_r - th_b) * (1.0 + 2.2 * tir * (0.4 + 0.6 * tir_prob))
        disp_spread = np.clip(disp_ang / 0.085, 0.0, 1.0) * (1.0 - 0.6 * scat_blur)

        out[start:start + batch_size, 0:3] = er_rgb.astype(np.float32)
        out[start:start + batch_size, 3] = r_t_eff.astype(np.float32)
        out[start:start + batch_size, 4:7] = et_rgb.astype(np.float32)
        out[start:start + batch_size, 7] = refract_scale.astype(np.float32)
        out[start:start + batch_size, 8:11] = eint_rgb.astype(np.float32)
        out[start:start + batch_size, 11] = disp_spread.astype(np.float32)

    return out


# ════════════════════════════════════════════════════════════
#  Unified 20D Physics Feature Encoder (Torch + HLSL bit-identical)
# ════════════════════════════════════════════════════════════
def unified_physics_features(x: torch.Tensor):
    """Map 12D physical inputs -> analytic base (r_base, t_base) + 20D features (5 x float4)."""
    cos_v = x[:, 0].clamp(0.04, 1.0)
    rough = x[:, 1].clamp(0.04, 0.90)
    n2 = x[:, 2].clamp(1.00, 2.42)
    disp = x[:, 3].clamp(0.0, 0.09)
    d_nm = x[:, 4].clamp_min(0.0)
    n1 = x[:, 5].clamp(1.00, 2.20)
    sigma_nm = x[:, 6].clamp_min(0.0)
    abs_r = x[:, 7].clamp_min(0.0)
    abs_g = x[:, 8].clamp_min(0.0)
    abs_b = x[:, 9].clamp_min(0.0)
    scatter = x[:, 10].clamp_min(0.0)
    tir = x[:, 11].clamp(0.0, 1.0)

    # Effective GGX VNDF shifted incident cosine
    r_pow = rough * torch.sqrt(rough)
    lift = (0.58 * r_pow) / (0.35 + cos_v + 0.58 * r_pow)
    cos_eff = (cos_v + (1.0 - cos_v) * lift).clamp(0.04, 1.0)

    sin_e2 = (1.0 - cos_eff * cos_eff).clamp_min(0.0)
    cos_t1 = (1.0 - sin_e2 / (n1 * n1)).clamp_min(1e-6).sqrt()
    cos_t2 = (1.0 - sin_e2 / (n2 * n2)).clamp_min(1e-6).sqrt()

    # Exact top interface Fresnel amplitudes (reduces smoothly when d_nm=0)
    r01s = (cos_eff - n1 * cos_t1) / (cos_eff + n1 * cos_t1)
    r01p = (n1 * cos_eff - cos_t1) / (n1 * cos_eff + cos_t1)
    r12s = (n1 * cos_t1 - n2 * cos_t2) / (n1 * cos_t1 + n2 * cos_t2)
    r12p = (n2 * cos_t1 - n1 * cos_t2) / (n2 * cos_t1 + n1 * cos_t2)

    # Bare dielectric Fresnel at n2 (exact when d_nm == 0)
    r02s = (cos_eff - n2 * cos_t2) / (cos_eff + n2 * cos_t2)
    r02p = (n2 * cos_eff - cos_t2) / (n2 * cos_eff + cos_t2)
    r_bare = 0.5 * (r02s * r02s + r02p * r02p)

    # Incoherent thin-film baseline (blends smoothly into r_bare at d_nm -> 0)
    R01s, R12s = r01s * r01s, r12s * r12s
    R01p, R12p = r01p * r01p, r12p * r12p
    dens = (1.0 - R01s * R12s).clamp_min(1e-6)
    denp = (1.0 - R01p * R12p).clamp_min(1e-6)
    r_film_incoh = 0.5 * (R01s + ((1.0 - R01s) ** 2) * R12s / dens + R01p + ((1.0 - R01p) ** 2) * R12p / denp)
    film_gate = (d_nm / (d_nm + 12.0))  # 0 at d=0, ~0.97 at d=340nm
    r_base = r_bare * (1.0 - film_gate) + r_film_incoh * film_gate

    qs = r01s * r12s
    qp = r01p * r12p
    c0s = (1.0 - R01s) * (1.0 - R12s) / dens
    c0p = (1.0 - R01p) * (1.0 - R12p) / denp
    c1 = 0.5 * (c0s * qs + c0p * qp) * film_gate
    c2 = 0.5 * (c0s * (-(qs * qs)) + c0p * (-(qp * qp))) * film_gate

    sig_eff = torch.minimum(sigma_nm, 0.45 * d_nm)
    opd_um = 2.0 * n1 * (d_nm * 1e-3) * cos_t1
    sig_film_um = 2.0 * n1 * (sig_eff * 1e-3) * cos_t1
    d_mu = 0.30 * (rough * rough) * (1.0 - 0.35 * cos_v)
    d_cost = (cos_eff * d_mu) / (n1 * n1 * cos_t1)
    sig_rough_um = 2.0 * n1 * (d_nm * 1e-3) * d_cost
    sig_tot_um = torch.sqrt(sig_film_um * sig_film_um + sig_rough_um * sig_rough_um + 1e-10)

    inv_lams = (1.0 / 0.610, 1.0 / 0.545, 1.0 / 0.460)
    env_r = torch.exp(-2.0 * (math.pi * sig_tot_um * inv_lams[0]) ** 2 - 0.14 * opd_um * opd_um)
    env_g = torch.exp(-2.0 * (math.pi * sig_tot_um * inv_lams[1]) ** 2 - 0.16 * opd_um * opd_um)
    env_b = torch.exp(-2.0 * (math.pi * sig_tot_um * inv_lams[2]) ** 2 - 0.24 * opd_um * opd_um)
    ph_r = 2.0 * math.pi * opd_um * inv_lams[0]
    ph_g = 2.0 * math.pi * opd_um * inv_lams[1]
    ph_b = 2.0 * math.pi * opd_um * inv_lams[2]

    # Bulk Beer-Lambert pure absorption transmittance (unmasked by scatter!) & single-pass base
    chord = 1.0 / cos_t2.clamp_min(0.15)
    pure_abs_r = torch.exp(-abs_r)
    pure_abs_g = torch.exp(-abs_g)
    pure_abs_b = torch.exp(-abs_b)
    att_r = torch.exp(-(abs_r + scatter) * chord)
    att_g = torch.exp(-(abs_g + scatter) * chord)
    att_b = torch.exp(-(abs_b + scatter) * chord)
    t_base_r = (1.0 - r_base) * att_r
    t_base_g = (1.0 - r_base) * att_g
    t_base_b = (1.0 - r_base) * att_b

    sin_int = (1.0 - cos_t2 * cos_t2).clamp_min(0.0).sqrt()
    tir_prox = (n2 * sin_int * (0.4 + 0.6 * tir)).clamp(0.0, 2.0) * 0.5

    feats = torch.stack((
        # x0: 1st-harmonic thin-film cosine RGB + sine G
        c1 * env_r * torch.cos(ph_r),
        c1 * env_g * torch.cos(ph_g),
        c1 * env_b * torch.cos(ph_b),
        c1 * env_g * torch.sin(ph_g),
        # x1: 1st-harmonic sine R,B + 2nd-harmonic G + coating IOR n1
        c1 * env_r * torch.sin(ph_r),
        c1 * env_b * torch.sin(ph_b),
        c2 * (env_g * env_g) * torch.cos(2.0 * ph_g),
        (n1 - 1.0) / 1.2,
        # x2: view, rough, bulk IOR, dispersion
        cos_v,
        rough,
        (n2 - 1.0) / 1.42,
        disp / 0.08,
        # x3: unmasked pure absorption transmittance RGB + scatter optical depth
        pure_abs_r,
        pure_abs_g,
        pure_abs_b,
        scatter / (1.0 + scatter),
        # x4: TIR, TIR proximity, OPD, sig_tot
        tir,
        tir_prox,
        opd_um / (1.0 + opd_um),
        sig_tot_um / (0.2 + sig_tot_um),
    ), dim=-1)

    base = torch.stack((
        r_base, r_base, r_base, torch.zeros_like(r_base),
        t_base_r, t_base_g, t_base_b, torch.zeros_like(r_base),
        torch.zeros_like(r_base), torch.zeros_like(r_base), torch.zeros_like(r_base), torch.zeros_like(r_base),
    ), dim=-1)
    return base, feats


def raw_12d_features(x: torch.Tensor) -> torch.Tensor:
    return torch.stack((
        2.0 * x[:, 0] - 1.0,
        2.0 * x[:, 1] - 1.0,
        (x[:, 2] - 1.71) / 0.71,
        x[:, 3] / 0.04 - 1.0,
        x[:, 4] / 800.0 - 1.0,
        (x[:, 5] - 1.70) / 0.50,
        x[:, 6] / 60.0 - 1.0,
        x[:, 7] - 1.0,
        x[:, 8] - 1.0,
        x[:, 9] - 1.0,
        x[:, 10] / 1.25 - 1.0,
        2.0 * x[:, 11] - 1.0,
    ), dim=-1)


class UnifiedTransparentMLP(nn.Module):
    def __init__(self, width: int = 32, physics_encoded: bool = True):
        super().__init__()
        self.physics_encoded = physics_encoded
        in_dim = 20 if physics_encoded else 12
        self.net = nn.Sequential(
            nn.Linear(in_dim, width),
            nn.SiLU(),
            nn.Linear(width, width),
            nn.SiLU(),
            nn.Linear(width, 12),
        )

    def forward(self, x: torch.Tensor):
        if self.physics_encoded:
            base, feats = unified_physics_features(x)
            return base + self.net(feats)
        return self.net(raw_12d_features(x))


def clamp_unified(y: torch.Tensor) -> torch.Tensor:
    er = y[:, 0:3].clamp(0.0, 1.0)
    et = y[:, 4:7].clamp(0.0, 1.0)
    eint = y[:, 8:11].clamp(0.0, 1.0)
    tot = (er + et + eint).clamp_min(1.0)
    er = er / tot
    et = et / tot
    eint = eint / tot
    rt_eff = y[:, 3:4].clamp(0.04, 1.0)
    refract = y[:, 7:8].clamp(0.0, 1.0)
    disp = y[:, 11:12].clamp(0.0, 1.0)
    return torch.cat((er, rt_eff, et, refract, eint, disp), dim=-1)


def eval_metrics(pred: torch.Tensor, tgt: torch.Tensor) -> dict:
    def nr(a, b):
        return float(((a - b).square().mean() / b.square().mean().clamp_min(1e-10)).sqrt().item())

    er_p, et_p, ei_p = pred[:, 0:3], pred[:, 4:7], pred[:, 8:11]
    er_t, et_t, ei_t = tgt[:, 0:3], tgt[:, 4:7], tgt[:, 8:11]
    rad_p = torch.cat((er_p, et_p, ei_p), dim=-1)
    rad_t = torch.cat((er_t, et_t, ei_t), dim=-1)
    aux_p = pred[:, [3, 7, 11]]
    aux_t = tgt[:, [3, 7, 11]]
    return dict(
        all_nrmse=nr(pred, tgt),
        energy_nrmse=nr(rad_p, rad_t),
        er_nrmse=nr(er_p, er_t),
        et_nrmse=nr(et_p, et_t),
        eint_nrmse=nr(ei_p, ei_t),
        aux_nrmse=nr(aux_p, aux_t),
        max_energy_sum=float((er_p + et_p + ei_p).max().item()),
    )


def export_t2_hlsl(model: UnifiedTransparentMLP, path: Path = WEIGHTS_T2):
    def vec(values):
        return f"float{len(values)}(" + ", ".join(f"{float(v):.9e}" for v in values) + ")"

    lines = [
        "// Generated by Offline~/t2_unified.py. FP16-quantized constants, FP32 SiLU arithmetic.",
        "#ifndef NEURAL_TRANSPARENT_T2_WEIGHTS_INCLUDED",
        "#define NEURAL_TRANSPARENT_T2_WEIGHTS_INCLUDED",
        "",
        "void T2UnifiedDeltaNetwork(float4 x0, float4 x1, float4 x2, float4 x3, float4 x4,",
        "                           out float4 out0, out float4 out1, out float4 out2)",
        "{",
    ]
    inputs = [f"x{i}.{c}" for i in range(5) for c in "xyzw"]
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
            decl = "" if name == "out" else "float4 "
            lines.append(f"    {decl}{dst} = {vec(bias)}")
            for i, src in enumerate(inputs):
                lines.append(f"        + {src} * {vec(w[:, i])}")
            lines[-1] += ";"
            if name != "out":
                lines.append(f"    {dst} = {dst} / (1.0 + exp(-{dst}));")
                next_inputs.extend(f"{dst}.{c}" for c in "xyzw")
        inputs = next_inputs

    lines.extend(["}", "#endif", ""])
    path.write_text("\n".join(lines), encoding="utf-8", newline="\n")


def export_preset_moments(model: UnifiedTransparentMLP, folder: Path):
    """Bake L5-style preset moment cache: 64 (cosV) x (6 presets * 32 thickness_mult * 3 rows) RGBA16F.

    Total texture size: 64 x 576 RGBAHalf = 294,912 bytes (288 KiB).
    Layout for preset p in [0..5], thickness slice s in [0..31], row r in [0..2]:
      y = ((p * 32 + s) * 3 + r), x = cosV index in [0..63]
    """
    W, S = 64, 32
    cos_axis = np.linspace(0.04, 1.0, W, dtype=np.float32)
    mult_axis = np.linspace(0.40, 1.40, S, dtype=np.float32)
    table = np.zeros((len(T2_PRESETS) * S * 3, W, 4), dtype=np.float16)

    for p_idx, p in enumerate(T2_PRESETS):
        cc, mm = np.meshgrid(cos_axis, mult_axis)  # (S, W)
        n_pts = S * W
        d_val = np.clip(p["d"] * mm.ravel(), 0.0, 1600.0)
        x = np.stack((
            cc.ravel(),
            np.full(n_pts, p["rough"], dtype=np.float32),
            np.full(n_pts, p["n2"], dtype=np.float32),
            np.full(n_pts, p["disp"], dtype=np.float32),
            d_val.astype(np.float32),
            np.full(n_pts, p["n1"], dtype=np.float32),
            np.full(n_pts, p["sigma"], dtype=np.float32),
            np.full(n_pts, p["abs"][0], dtype=np.float32),
            np.full(n_pts, p["abs"][1], dtype=np.float32),
            np.full(n_pts, p["abs"][2], dtype=np.float32),
            np.full(n_pts, p["scatter"], dtype=np.float32),
            np.full(n_pts, p["tir"], dtype=np.float32),
        ), axis=-1)
        with torch.no_grad():
            y = clamp_unified(model(torch.from_numpy(x))).numpy().reshape(S, W, 12)
        for s_idx in range(S):
            base_y = (p_idx * S + s_idx) * 3
            table[base_y + 0] = y[s_idx, :, 0:4].astype(np.float16)
            table[base_y + 1] = y[s_idx, :, 4:8].astype(np.float16)
            table[base_y + 2] = y[s_idx, :, 8:12].astype(np.float16)

    folder.mkdir(parents=True, exist_ok=True)
    raw = table.tobytes()
    (folder / "moments.rgba16").write_bytes(raw)
    return hashlib.sha256(raw).hexdigest(), len(raw)


def main():
    x_train = sample_unified_domain(49152, SEED + 400)
    x_val = sample_unified_domain(4096, SEED + 401)

    cache_file = OUT / "gpu" / "dataset_cache.npz"
    if cache_file.exists():
        print(f"[T2 ref] Loading cached 41-wavelength MC dataset from {cache_file.name}...", flush=True)
        d = np.load(cache_file)
        x_train = torch.from_numpy(d["x_train"])
        x_val = torch.from_numpy(d["x_val"])
        y_tr = torch.from_numpy(d["y_tr"])
        y_val = torch.from_numpy(d["y_val"])
        mc_noise = float(d["mc_noise"])
    else:
        print(f"[T2 ref] Tracing 41-wavelength multi-bounce dielectric/film/volume MC (train={len(x_train)}x64, val={len(x_val)}x256)...", flush=True)
        y_tr = torch.from_numpy(unified_mc_reference(x_train.numpy(), n_samples=64, seed=7101))
        y_va1 = unified_mc_reference(x_val.numpy(), n_samples=256, seed=7102)
        y_va2 = unified_mc_reference(x_val.numpy(), n_samples=256, seed=7103)
        y_val = torch.from_numpy(0.5 * (y_va1 + y_va2))
        mc_noise = eval_metrics(torch.from_numpy(0.5 * (y_va1 - y_va2)) + y_val, y_val)["all_nrmse"]
        cache_file.parent.mkdir(parents=True, exist_ok=True)
        np.savez(cache_file, x_train=x_train.numpy(), x_val=x_val.numpy(), y_tr=y_tr.numpy(), y_val=y_val.numpy(), mc_noise=mc_noise)
    print(f"  -> Val MC noise={mc_noise*100:.3f}%, max(E_R+E_T+E_int)={float((y_val[:,0:3]+y_val[:,4:7]+y_val[:,8:11]).max()):.6f}", flush=True)

    # Regime subsets on validation
    idx_v = torch.arange(len(x_val))
    masks = {
        "full": torch.ones(len(x_val), dtype=torch.bool),
        "thin_film": (idx_v % 4) == 0,
        "glass_crystal": (idx_v % 4) == 1,
        "cloudy_ice": (idx_v % 4) == 2,
        "composite": (idx_v % 4) == 3,
    }

    configs = [
        ("raw_unified_32", 32, False),
        ("unified_mlp_24", 24, True),
        ("unified_mlp_32", 32, True),
        ("unified_mlp_48", 48, True),
    ]
    models_res = {}
    deployed = None

    for name, width, phys in configs:
        print(f"[T2 train] {name} (width={width}, physics={phys})...", flush=True)
        torch.manual_seed(SEED + 500 + width + (0 if phys else 50))
        model = UnifiedTransparentMLP(width=width, physics_encoded=phys)
        opt = torch.optim.AdamW(model.parameters(), lr=4e-3, weight_decay=1e-5)
        sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, 140, eta_min=3e-5)
        for _ in range(140):
            for idx in torch.randperm(len(x_train)).split(512):
                pred = model(x_train[idx])
                tgt = y_tr[idx]
                mse = F.mse_loss(pred, tgt)
                asinh_l = F.mse_loss(torch.asinh(6.0 * pred), torch.asinh(6.0 * tgt))
                excess = (pred[:, 0:3] + pred[:, 4:7] + pred[:, 8:11] - 1.0).relu().square().mean()
                loss = mse + 0.15 * asinh_l + 0.25 * excess
                opt.zero_grad(set_to_none=True)
                loss.backward()
                opt.step()
            sched.step()
        model.eval().half().float()
        with torch.no_grad():
            pv = clamp_unified(model(x_val))
        sub = {k: eval_metrics(pv[m], y_val[m]) for k, m in masks.items()}
        params = sum(p.numel() for p in model.parameters())
        models_res[name] = {
            "width": width, "physics_encoded": phys,
            "parameters": int(params), "payload_bytes": int(params * 2),
            "metrics": sub,
        }
        print(
            f"  -> params={params} ({params*2} B), full={sub['full']['all_nrmse']*100:.2f}%, "
            f"film={sub['thin_film']['all_nrmse']*100:.2f}%, crystal={sub['glass_crystal']['all_nrmse']*100:.2f}%, "
            f"ice={sub['cloudy_ice']['all_nrmse']*100:.2f}%, composite={sub['composite']['all_nrmse']*100:.2f}%",
            flush=True,
        )
        if name == "unified_mlp_48":
            deployed = model

    export_t2_hlsl(deployed, WEIGHTS_T2)
    w_sha = hashlib.sha256(WEIGHTS_T2.read_text(encoding="utf-8").encode()).hexdigest()
    m_sha, m_bytes = export_preset_moments(deployed, OUT / "gpu")

    OUT.mkdir(parents=True, exist_ok=True)
    fit_json = {
        "seed": SEED,
        "wavelengths": len(LAM41),
        "train_samples": int(len(x_train)),
        "val_samples": int(len(x_val)),
        "val_mc_noise_nrmse": mc_noise,
        "models": models_res,
        "deployed": "unified_mlp_48",
        "weights_sha256": w_sha,
        "moments_sha256": m_sha,
        "moments_bytes": int(m_bytes),
    }
    (OUT / "fit.json").write_text(json.dumps(fit_json, indent=2) + "\n", encoding="utf-8")
    print(f"[T2 done] Exported {WEIGHTS_T2.relative_to(ROOT)} + moments.rgba16 ({m_bytes // 1024} KiB)", flush=True)


if __name__ == "__main__":
    main()
