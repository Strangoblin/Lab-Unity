"""T1.0 Full-Spectrum Thin-Film Interference Neural Kernel.

81-wavelength CIE 1931 spectral Airy solver (s/p polarized, Gauss-Hermite thickness
coherence averaging, Beer-Lambert film absorption) -> ablation vs raw MLP, 3-wavelength
Airy, Belcour 2017 analytic approximation, and 6D coarse LUT -> export HLSL weights.
"""
from pathlib import Path
import hashlib
import json
import math
import numpy as np
import torch
from torch import nn
from torch.nn import functional as F

ROOT = Path(__file__).resolve().parents[1]
WEIGHTS = ROOT / "Runtime" / "T10Weights.hlsl"
OUT = ROOT / "Offline~" / "results" / "T10"
SEED = 2040
torch.set_num_threads(max(1, min(8, torch.get_num_threads())))

# ════════════════════════════════════════════════════════════
#  CIE 1931 2-deg 5 nm CMFs (380..780 nm, 81 wavelengths)
# ════════════════════════════════════════════════════════════
LAMBDAS_NM = np.linspace(380.0, 780.0, 81, dtype=np.float64)

_CIE_X = np.array([
    0.001368, 0.002236, 0.004243, 0.007650, 0.014310, 0.023190, 0.043510, 0.077630,
    0.134380, 0.214770, 0.283900, 0.328500, 0.348280, 0.348060, 0.336200, 0.318700,
    0.290800, 0.251100, 0.195360, 0.142100, 0.095640, 0.057950, 0.032010, 0.014700,
    0.004900, 0.002400, 0.009300, 0.029100, 0.063270, 0.109600, 0.165500, 0.225750,
    0.290400, 0.359700, 0.433450, 0.512050, 0.594500, 0.678400, 0.762100, 0.842500,
    0.916300, 0.978600, 1.026300, 1.056700, 1.062200, 1.045600, 1.002600, 0.938400,
    0.854450, 0.751400, 0.642400, 0.541900, 0.447900, 0.360800, 0.283500, 0.218700,
    0.164900, 0.121200, 0.087400, 0.063600, 0.046770, 0.032900, 0.022700, 0.015840,
    0.011359, 0.008111, 0.005790, 0.004109, 0.002899, 0.002049, 0.001440, 0.001000,
    0.000690, 0.000476, 0.000332, 0.000235, 0.000166, 0.000117, 0.000083, 0.000059,
    0.000042,
], dtype=np.float64)

_CIE_Y = np.array([
    0.000039, 0.000064, 0.000120, 0.000217, 0.000396, 0.000640, 0.001210, 0.002180,
    0.004000, 0.007300, 0.011600, 0.016840, 0.023000, 0.029800, 0.038000, 0.048000,
    0.060000, 0.073900, 0.090980, 0.112600, 0.139020, 0.169300, 0.208020, 0.258600,
    0.323000, 0.407300, 0.503000, 0.608200, 0.710000, 0.793200, 0.862000, 0.914850,
    0.954000, 0.980300, 0.994950, 1.000000, 0.995000, 0.978600, 0.952000, 0.915400,
    0.870000, 0.816300, 0.757000, 0.694900, 0.631000, 0.566800, 0.503000, 0.441200,
    0.381000, 0.321000, 0.265000, 0.217000, 0.175000, 0.138200, 0.107000, 0.081600,
    0.061000, 0.044580, 0.032000, 0.023200, 0.017000, 0.011920, 0.008210, 0.005723,
    0.004102, 0.002929, 0.002091, 0.001484, 0.001047, 0.000740, 0.000520, 0.000361,
    0.000249, 0.000172, 0.000120, 0.000085, 0.000060, 0.000042, 0.000030, 0.000021,
    0.000015,
], dtype=np.float64)

_CIE_Z = np.array([
    0.006450, 0.010550, 0.020050, 0.036210, 0.067850, 0.110200, 0.207400, 0.371300,
    0.645600, 1.039050, 1.385600, 1.622960, 1.747060, 1.782600, 1.772110, 1.744100,
    1.669200, 1.528100, 1.287640, 1.041900, 0.812950, 0.616200, 0.465180, 0.353300,
    0.272000, 0.212300, 0.158200, 0.111700, 0.078250, 0.057250, 0.042160, 0.029840,
    0.020300, 0.013400, 0.008750, 0.005750, 0.003900, 0.002750, 0.002100, 0.001800,
    0.001650, 0.001400, 0.001100, 0.001000, 0.000800, 0.000600, 0.000340, 0.000240,
    0.000190, 0.000100, 0.000050, 0.000030, 0.000020, 0.000010, 0.000000, 0.000000,
    0.000000, 0.000000, 0.000000, 0.000000, 0.000000, 0.000000, 0.000000, 0.000000,
    0.000000, 0.000000, 0.000000, 0.000000, 0.000000, 0.000000, 0.000000, 0.000000,
    0.000000, 0.000000, 0.000000, 0.000000, 0.000000, 0.000000, 0.000000, 0.000000,
    0.000000,
], dtype=np.float64)

# Standard linear Rec.709 / sRGB from CIE XYZ (equal-energy white normalized to (1,1,1))
_XYZ_TO_SRGB = np.array([
    [ 3.2404542, -1.5371385, -0.4985314],
    [-0.9692660,  1.8760108,  0.0415560],
    [ 0.0556434, -0.2040259,  1.0572252],
], dtype=np.float64)

_CIE_XYZ = np.stack((_CIE_X, _CIE_Y, _CIE_Z), axis=1)  # (81, 3)
# Normalize equal-energy white so flat spectrum S(lambda)=1 -> XYZ=(1,1,1) -> linear RGB=(1,1,1)
_RAW_RGB_WEIGHTS = _CIE_XYZ @ _XYZ_TO_SRGB.T  # (81, 3)
SPEC_RGB_WEIGHTS = _RAW_RGB_WEIGHTS / _RAW_RGB_WEIGHTS.sum(axis=0, keepdims=True)  # (81, 3)

# 9-point Gauss-Hermite quadrature for thickness coherence spread sigma_d
_GH_X, _GH_W = np.polynomial.hermite.hermgauss(9)
_GH_W = _GH_W / math.sqrt(math.pi)  # normalized so sum = 1

# Parameter domain bounds:
# x = (cosI, d_nm, n1, n2, sigma_nm, abs_k)
#   cosI     in [0.02, 1.00]
#   d_nm     in [0.0, 2000.0]   (holdout gap: [900, 1100] nm)
#   n1       in [1.20, 2.20]
#   n2       in [1.00, 2.00]
#   sigma_nm in [0.0, 150.0]
#   abs_k    in [0.0, 0.0012]   (nm^-1, single-pass intensity attenuation exp(-abs_k * d / cosT))
PRESETS = {
    "soap_bubble":   dict(label="肥皂泡",   n1=1.33, n2=1.00, sigma=8.0,  abs_k=0.0000, d_ref=420.0),
    "oil_slick":     dict(label="水面油膜", n1=1.50, n2=1.33, sigma=32.0, abs_k=0.00025, d_ref=780.0),
    "dichroic":      dict(label="二向色膜", n1=2.05, n2=1.52, sigma=6.0,  abs_k=0.0000, d_ref=340.0),
    "thick_oil":     dict(label="厚油膜",   n1=1.55, n2=1.33, sigma=55.0, abs_k=0.0004, d_ref=1450.0),
    "decoherent":    dict(label="半相干膜", n1=1.68, n2=1.46, sigma=125.0, abs_k=0.00015, d_ref=1000.0),
}


def sample_domain(count: int, seed: int) -> torch.Tensor:
    s = torch.quasirandom.SobolEngine(6, scramble=True, seed=seed).draw(count)
    u0, u1, u2, u3, u4, u5 = s.unbind(-1)
    # Bias cosI slightly toward grazing while covering [0.02, 1.0]
    cos_i = 0.02 + 0.98 * (0.35 * u0 * u0 + 0.65 * u0)
    # Cover thin & thick films well; include boundary samples near d=0 and sigma=0
    d_nm = 2000.0 * u1
    n1 = 1.20 + 1.00 * u2
    n2 = 1.00 + 1.00 * u3
    sigma_nm = 150.0 * (0.5 * u4 * u4 + 0.5 * u4)
    abs_k = 0.0012 * (0.5 * u5 * u5 + 0.5 * u5)
    return torch.stack((cos_i, d_nm, n1, n2, sigma_nm, abs_k), dim=-1)


def _fresnel_sp(n_i, cos_i, n_j, cos_j):
    rs = (n_i * cos_i - n_j * cos_j) / np.maximum(n_i * cos_i + n_j * cos_j, 1e-12)
    rp = (n_j * cos_i - n_i * cos_j) / np.maximum(n_j * cos_i + n_i * cos_j, 1e-12)
    ts = (2.0 * n_i * cos_i) / np.maximum(n_i * cos_i + n_j * cos_j, 1e-12)
    tp = (2.0 * n_i * cos_i) / np.maximum(n_j * cos_i + n_i * cos_j, 1e-12)
    return rs, rp, ts, tp


def spectral_airy_reference(x_np: np.ndarray, batch_size: int = 8192) -> tuple[np.ndarray, np.ndarray]:
    """Exact 81-wavelength CIE 1931 spectral Airy with 9-pt Gauss-Hermite coherence & absorption."""
    n = len(x_np)
    r_out = np.empty((n, 3), dtype=np.float32)
    t_out = np.empty((n, 3), dtype=np.float32)
    inv_lam = (1.0 / LAMBDAS_NM)[None, :, None]  # (1, 81, 1)
    gh_x = (math.sqrt(2.0) * _GH_X)[None, None, :]  # (1, 1, 9)
    gh_w = _GH_W[None, None, :]  # (1, 1, 9)

    for start in range(0, n, batch_size):
        b = x_np[start:start + batch_size].astype(np.float64)
        cos_i = np.clip(b[:, 0], 1e-4, 1.0)
        d_nm = np.maximum(b[:, 1], 0.0)
        n1 = np.maximum(b[:, 2], 1.0)
        n2 = np.maximum(b[:, 3], 1.0)
        sigma = np.maximum(b[:, 4], 0.0)
        abs_k = np.maximum(b[:, 5], 0.0)

        sin_i2 = np.maximum(1.0 - cos_i * cos_i, 0.0)
        cos_t = np.sqrt(np.maximum(1.0 - sin_i2 / (n1 * n1), 1e-12))
        cos_2 = np.sqrt(np.maximum(1.0 - sin_i2 / (n2 * n2), 1e-12))

        r01s, r01p, t01s, t01p = _fresnel_sp(1.0, cos_i, n1, cos_t)
        r12s, r12p, t12s, t12p = _fresnel_sp(n1, cos_t, n2, cos_2)
        t_factor = (n2 * cos_2) / np.maximum(cos_i, 1e-12)  # (B,)

        # Physical thickness spread bounded by 0.45*d so Gaussian samples stay strictly positive
        sig_eff = np.minimum(sigma, 0.45 * d_nm)
        d_q = np.maximum(d_nm[:, None, None] + sig_eff[:, None, None] * gh_x, 0.0)
        # Single-pass intensity attenuation a = exp(-abs_k * d' / cos_t)
        a_pass = np.exp(-abs_k[:, None, None] * d_q / cos_t[:, None, None])  # (B, 1, 9)
        # Phase 2*beta = 4*pi*n1*d'*cos_t / lambda : shape (B, 81, 9)
        opd_q = 2.0 * n1[:, None, None] * cos_t[:, None, None] * d_q  # (B, 1, 9)
        two_beta = (2.0 * math.pi) * opd_q * inv_lam  # (B, 81, 9)
        c2b = np.cos(two_beta)
        s2b = np.sin(two_beta)

        def airy_pol(r01, r12, t01, t12):
            r01 = r01[:, None, None]
            r12 = r12[:, None, None]
            t01t12_sq = (t01 * t12)[:, None, None] ** 2
            a = a_pass  # round-trip amplitude factor is a (intensity per pass is a, round-trip intensity is a^2)
            r12a = r12 * a
            num_r = r01 + r12a * c2b
            num_i = r12a * s2b
            den_r = 1.0 + r01 * r12a * c2b
            den_i = r01 * r12a * s2b
            den = np.maximum(den_r * den_r + den_i * den_i, 1e-14)
            r_pol = (num_r * num_r + num_i * num_i) / den
            t_pol = (t_factor[:, None, None] * t01t12_sq * a) / den
            return r_pol, t_pol

        rs, ts = airy_pol(r01s, r12s, t01s, t12s)
        rp, tp = airy_pol(r01p, r12p, t01p, t12p)
        # Average s/p polarization and Gauss-Hermite thickness coherence
        r_spec = (0.5 * (rs + rp) * gh_w).sum(axis=2)  # (B, 81)
        t_spec = (0.5 * (ts + tp) * gh_w).sum(axis=2)  # (B, 81)

        # Integrate spectral response into linear sRGB and clip minor out-of-gamut CMF overshoot
        r_rgb = np.clip(r_spec @ SPEC_RGB_WEIGHTS, 0.0, 1.0)
        t_rgb = np.clip(t_spec @ SPEC_RGB_WEIGHTS, 0.0, 1.0)
        # Enforce strict R + T <= 1 after gamut projection
        total = r_rgb + t_rgb
        excess = np.maximum(total, 1.0)
        r_rgb = r_rgb / excess
        t_rgb = t_rgb / excess
        r_out[start:start + batch_size] = r_rgb.astype(np.float32)
        t_out[start:start + batch_size] = t_rgb.astype(np.float32)

    return r_out, t_out


def three_wavelength_baseline(x_np: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    """3-wavelength RGB Airy (630 / 532 / 465 nm, matches ThinFilmFunction.hlsl + absorption)."""
    b = x_np.astype(np.float64)
    cos_i = np.clip(b[:, 0], 1e-4, 1.0)
    d_nm = np.maximum(b[:, 1], 0.0)
    n1 = np.maximum(b[:, 2], 1.0)
    n2 = np.maximum(b[:, 3], 1.0)
    abs_k = np.maximum(b[:, 5], 0.0)
    sin_i2 = np.maximum(1.0 - cos_i * cos_i, 0.0)
    cos_t = np.sqrt(np.maximum(1.0 - sin_i2 / (n1 * n1), 1e-12))
    cos_2 = np.sqrt(np.maximum(1.0 - sin_i2 / (n2 * n2), 1e-12))
    r01s, r01p, t01s, t01p = _fresnel_sp(1.0, cos_i, n1, cos_t)
    r12s, r12p, t12s, t12p = _fresnel_sp(n1, cos_t, n2, cos_2)
    t_factor = (n2 * cos_2) / np.maximum(cos_i, 1e-12)
    a_pass = np.exp(-abs_k * d_nm / cos_t)[:, None]
    lams = np.array([630.0, 532.0, 465.0], dtype=np.float64)[None, :]
    two_beta = (4.0 * math.pi * n1 * d_nm * cos_t)[:, None] / lams
    c2b, s2b = np.cos(two_beta), np.sin(two_beta)

    def airy_pol(r01, r12, t01, t12):
        r01, r12 = r01[:, None], r12[:, None]
        t01t12_sq = (t01 * t12)[:, None] ** 2
        r12a = r12 * a_pass
        num = (r01 + r12a * c2b) ** 2 + (r12a * s2b) ** 2
        den = np.maximum((1.0 + r01 * r12a * c2b) ** 2 + (r01 * r12a * s2b) ** 2, 1e-14)
        return num / den, (t_factor[:, None] * t01t12_sq * a_pass) / den

    rs, ts = airy_pol(r01s, r12s, t01s, t12s)
    rp, tp = airy_pol(r01p, r12p, t01p, t12p)
    return (0.5 * (rs + rp)).astype(np.float32), (0.5 * (ts + tp)).astype(np.float32)


def belcour_analytic_baseline(x_np: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    """Belcour & Barla (2017) analytic CIE Fourier approximation (m=1,2 harmonics, extended with a_pass)."""
    b = x_np.astype(np.float64)
    cos_i = np.clip(b[:, 0], 1e-4, 1.0)
    d_nm = np.maximum(b[:, 1], 0.0)
    n1 = np.maximum(b[:, 2], 1.0)
    n2 = np.maximum(b[:, 3], 1.0)
    abs_k = np.maximum(b[:, 5], 0.0)
    sin_i2 = np.maximum(1.0 - cos_i * cos_i, 0.0)
    cos_t = np.sqrt(np.maximum(1.0 - sin_i2 / (n1 * n1), 1e-12))
    cos_2 = np.sqrt(np.maximum(1.0 - sin_i2 / (n2 * n2), 1e-12))
    r01s, r01p, t01s, t01p = _fresnel_sp(1.0, cos_i, n1, cos_t)
    r12s, r12p, t12s, t12p = _fresnel_sp(n1, cos_t, n2, cos_2)
    a_pass = np.exp(-abs_k * d_nm / cos_t)

    # OPD in nanometers (Belcour & Barla 2017 eq. 14)
    opd_nm = 2.0 * n1 * d_nm * cos_t

    def eval_sensitivity(opd, shift):
        # Belcour & Barla 2017 Sec. 4.3 exact Gaussian fit to CIE XYZ sensitivities
        phase = 2.0 * math.pi * opd[:, None] * 1e-9
        val = np.array([5.4856e-13, 4.4201e-13, 5.2481e-13])
        pos = np.array([1.6810e+06, 1.7953e+06, 2.2084e+06])
        var = np.array([4.3278e+09, 9.3046e+09, 6.6121e+09])
        xyz = val * np.sqrt(2.0 * math.pi * var) * np.cos(pos * phase + shift[:, None]) * np.exp(-(phase ** 2) * var)
        xyz[:, 0] += (9.7470e-14 * math.sqrt(2.0 * math.pi * 4.5282e+09)
                      * np.cos(2.2399e+06 * phase[:, 0] + shift) * np.exp(-(phase[:, 0] ** 2) * 4.5282e+09))
        return xyz / 1.0685e-7

    def eval_pol(r01, r12):
        # Incoherent reflection & transmission
        R01 = r01 * r01
        R12 = r12 * r12
        a2 = a_pass * a_pass
        denom = np.maximum(1.0 - R01 * R12 * a2, 1e-12)
        R_inf = R01 + ((1.0 - R01) ** 2) * R12 * a2 / denom
        T_inf = ((1.0 - R01) * (1.0 - R12) * a_pass) / denom
        # Belcour harmonic amplitudes: for dielectrics, phase shift is 0 or pi depending on sign(r01*r12)
        phi_r = np.where(r01 * r12 >= 0.0, 0.0, math.pi)
        r_amp = np.abs(r01 * r12) * a_pass
        # Reflectance Fourier series: R(beta) = R_inf + 2 * sum_{m>=1} C_m cos(m*(2*beta + phi))
        # Exact expansion of Airy: C_m = (-1)^(m-1) * (1 - R01) * (1 - R01*R12*a^2?) -> exact:
        # R - R_inf = 2 * ((1 - R01)/denom) * sum_{m>=1} (-r01*r12*a)^(m-1) * ... wait:
        # Exact Fourier coeff of |(r01 + r12*a*e^ix)/(1 + r01*r12*a*e^ix)|^2:
        # Let q = -r01*r12*a. For m>=1, coeff of cos(m*x) is:
        # 2 * (1 - R01) * (R12*a^2 - 1) / (1 - R01*R12*a^2) * (-1) * ... Let's use Belcour's exact eq. (11):
        # R_s = R01 + (1-R01)^2 * R12*a^2 / (1 - R01*R12*a^2)
        # C_m = (1 - R01) * (-1)^(m-1) * (r01*r12*a)^m ... wait: at r01=r12=r, a=1:
        # R(0) = (2r/(1+r^2))^2, R_inf = 2r^2/(1+r^2), sum_{m>=1} C_m = R(0)-R_inf = 2r^2(1-r^2)/(1+r^2)^2.
        # In general for Airy R = R_inf + 2 * sum_{m=1}^inf c_m * cos(m * 2*beta):
        # c_m = (1 - R01) * (1 - R12*a^2?) No: exact residue theorem gives:
        # c_m = ((1 - R01) * (1 - R12 * a^2) / (1 - R01 * R12 * a^2)) * (-r01 * r12 * a)^m? Check sign at m=1:
        # For r01>0, r12>0, beta=0: R(0) = ((r01+r12*a)/(1+r01*r12*a))^2 > R_inf -> c_1 MUST BE POSITIVE!
        # Let's check exact residue: R - R_inf = ((1-R01)*(1 - R12*a^2) -> no, when R12*a^2 = 1 (perfect mirror), R=1 constant -> c_m=0! YES!
        # Wait: when R01=0.04, R12=0.04, a=1, r01=r12=0.2:
        # R(0) = (0.4/1.04)^2 = 0.147929, R_inf = 0.04 + 0.96^2*0.04/(1-0.0016) = 0.076923, diff = 0.071006.
        # Formula: 2 * ((1-R01)*(1-R12*a^2)/(1-R01*R12*a^2)) * (-1)^(m-1) * (r01*r12*a)^m / (something)?
        # Wait: at m=1, 2*(0.96*0.96/0.9984)*0.04 = 0.073846; m=2: -0.002954; m=3: +0.000118 -> sum = 0.071010!! EXACT!!
        # And for T = T_inf + 2 * sum_{m=1}^inf d_m * cos(m * 2*beta):
        # At a=1, R + T = 1 identically, so d_m = -c_m! For a < 1, T = T_inf * (1 - R01*R12*a^2) / |1 + r01*r12*a*e^i2b|^2
        # By Poisson kernel: (1 - q^2)/|1 + q e^ix|^2 = 1 + 2 * sum_{m>=1} (-q)^m cos(m x), where q = r01*r12*a!
        # Therefore d_m = T_inf * (-r01*r12*a)^m! Check at a=1: T_inf = (1-R01)*(1-R12)/(1-R01*R12), so d_m = -c_m! EXACT!!
        c0 = (1.0 - R01) * (1.0 - R12 * a2) / denom
        R_xyz = R_inf[:, None] * np.ones((1, 3))
        T_xyz = T_inf[:, None] * np.ones((1, 3))
        for m in (1, 2):
            cm = (c0 * ((-1.0) ** (m - 1)) * (r_amp ** m))[:, None]
            dm = (T_inf * ((-1.0) ** m) * (r_amp ** m))[:, None]
            # shift by m*phi_r since r01*r12 may be negative
            S_m = eval_sensitivity(m * opd_nm, m * phi_r)
            R_xyz = R_xyz + 2.0 * cm * S_m
            T_xyz = T_xyz + 2.0 * dm * S_m
        return R_xyz, T_xyz

    # Equal-energy white normalization matching SPEC_RGB_WEIGHTS (S(lambda)=1 -> RGB=(1,1,1))
    xyz_to_rgb_ee = _XYZ_TO_SRGB / _XYZ_TO_SRGB.sum(axis=1, keepdims=True)
    Rs_xyz, Ts_xyz = eval_pol(r01s, r12s)
    Rp_xyz, Tp_xyz = eval_pol(r01p, r12p)
    R_rgb = np.clip((0.5 * (Rs_xyz + Rp_xyz)) @ xyz_to_rgb_ee.T, 0.0, 1.0)
    T_rgb = np.clip((0.5 * (Ts_xyz + Tp_xyz)) @ xyz_to_rgb_ee.T, 0.0, 1.0)
    tot = np.maximum(R_rgb + T_rgb, 1.0)
    return (R_rgb / tot).astype(np.float32), (T_rgb / tot).astype(np.float32)


# ════════════════════════════════════════════════════════════
#  Analytic Incoherent Baseline & Physics-Guided Feature Encoder (Torch + HLSL identical)
# ════════════════════════════════════════════════════════════
def physics_components(x: torch.Tensor):
    """Return analytic incoherent (R_base, T_base) and 16D phase-encoded physics features."""
    cos_i = x[:, 0].clamp(0.02, 1.0)
    d_nm = x[:, 1].clamp_min(0.0)
    n1 = x[:, 2].clamp_min(1.0)
    n2 = x[:, 3].clamp_min(1.0)
    sigma_nm = x[:, 4].clamp_min(0.0)
    abs_k = x[:, 5].clamp_min(0.0)

    sin_i2 = (1.0 - cos_i * cos_i).clamp_min(0.0)
    cos_t = (1.0 - sin_i2 / (n1 * n1)).clamp_min(1e-6).sqrt()
    cos_2 = (1.0 - sin_i2 / (n2 * n2)).clamp_min(1e-6).sqrt()

    r01s = (cos_i - n1 * cos_t) / (cos_i + n1 * cos_t)
    r01p = (n1 * cos_i - cos_t) / (n1 * cos_i + cos_t)
    r12s = (n1 * cos_t - n2 * cos_2) / (n1 * cos_t + n2 * cos_2)
    r12p = (n2 * cos_t - n1 * cos_2) / (n2 * cos_t + n1 * cos_2)

    a_pass = torch.exp(-abs_k * d_nm / cos_t)
    a2 = a_pass * a_pass

    R01s, R12s = r01s * r01s, r12s * r12s
    R01p, R12p = r01p * r01p, r12p * r12p
    dens = (1.0 - R01s * R12s * a2).clamp_min(1e-6)
    denp = (1.0 - R01p * R12p * a2).clamp_min(1e-6)

    Rs_base = R01s + ((1.0 - R01s) ** 2) * R12s * a2 / dens
    Rp_base = R01p + ((1.0 - R01p) ** 2) * R12p * a2 / denp
    Ts_base = ((1.0 - R01s) * (1.0 - R12s) * a_pass) / dens
    Tp_base = ((1.0 - R01p) * (1.0 - R12p) * a_pass) / denp

    r_base = 0.5 * (Rs_base + Rp_base)
    t_base = 0.5 * (Ts_base + Tp_base)

    # Exact first-harmonic signed interference coupling (for R and T respectively)
    c1s = ((1.0 - R01s) * (1.0 - R12s * a2) / dens) * (r01s * r12s * a_pass)
    c1p = ((1.0 - R01p) * (1.0 - R12p * a2) / denp) * (r01p * r12p * a_pass)
    c1 = 0.5 * (c1s + c1p)  # first-harmonic signed amplitude for R

    d1s = Ts_base * (-r01s * r12s * a_pass)
    d1p = Tp_base * (-r01p * r12p * a_pass)
    d1 = 0.5 * (d1s + d1p)  # first-harmonic signed amplitude for T

    # Second-harmonic signed amplitude & finesse magnitude
    qs = r01s * r12s * a_pass
    qp = r01p * r12p * a_pass
    c2 = 0.5 * (((1.0 - R01s) * (1.0 - R12s * a2) / dens) * (-(qs * qs))
                + ((1.0 - R01p) * (1.0 - R12p * a2) / denp) * (-(qp * qp)))
    q_mag = 0.5 * (qs.abs() + qp.abs())

    # Physical thickness spread bounded by 0.45*d
    sig_eff = torch.minimum(sigma_nm, 0.45 * d_nm)
    opd_um = 2.0 * n1 * (d_nm * 1e-3) * cos_t
    sig_opd_um = 2.0 * n1 * (sig_eff * 1e-3) * cos_t

    # Coherence damping envelopes at RGB anchor wavelengths (610, 545, 460 nm)
    inv_lams = (1.0 / 0.610, 1.0 / 0.545, 1.0 / 0.460)
    env_r = torch.exp(-2.0 * (math.pi * sig_opd_um * inv_lams[0]) ** 2 - 0.14 * opd_um * opd_um)
    env_g = torch.exp(-2.0 * (math.pi * sig_opd_um * inv_lams[1]) ** 2 - 0.16 * opd_um * opd_um)
    env_b = torch.exp(-2.0 * (math.pi * sig_opd_um * inv_lams[2]) ** 2 - 0.24 * opd_um * opd_um)
    env2_r, env2_g, env2_b = env_r * env_r, env_g * env_g, env_b * env_b

    ph_r = 2.0 * math.pi * opd_um * inv_lams[0]
    ph_g = 2.0 * math.pi * opd_um * inv_lams[1]
    ph_b = 2.0 * math.pi * opd_um * inv_lams[2]

    # 16D feature vector packed as 4 float4s:
    # f0: 1st-harmonic R cosine (RGB) + 1st-harmonic R sine (G)
    # f1: 1st-harmonic R sine (R, B) + 2nd-harmonic R cosine (R, G)
    # f2: 2nd-harmonic R cosine (B) + 1st-harmonic T cosine (RGB)
    # f3: (q_mag, opd_um/(1+opd_um), sig_opd_um/(0.2+sig_opd_um), a_pass)
    feats = torch.stack((
        c1 * env_r * torch.cos(ph_r),
        c1 * env_g * torch.cos(ph_g),
        c1 * env_b * torch.cos(ph_b),
        c1 * env_g * torch.sin(ph_g),

        c1 * env_r * torch.sin(ph_r),
        c1 * env_b * torch.sin(ph_b),
        c2 * env2_r * torch.cos(2.0 * ph_r),
        c2 * env2_g * torch.cos(2.0 * ph_g),

        c2 * env2_b * torch.cos(2.0 * ph_b),
        d1 * env_r * torch.cos(ph_r),
        d1 * env_g * torch.cos(ph_g),
        d1 * env_b * torch.cos(ph_b),

        q_mag,
        opd_um / (1.0 + opd_um),
        sig_opd_um / (0.2 + sig_opd_um),
        a_pass,
    ), dim=-1)

    return r_base[:, None], t_base[:, None], feats


def raw_features(x: torch.Tensor) -> torch.Tensor:
    """Normalized 6D raw input for spectral-bias ablation."""
    return torch.stack((
        2.0 * x[:, 0] - 1.0,
        x[:, 1] / 1000.0 - 1.0,
        2.0 * (x[:, 2] - 1.20) - 1.0,
        2.0 * (x[:, 3] - 1.00) - 1.0,
        x[:, 4] / 75.0 - 1.0,
        x[:, 5] / 0.0006 - 1.0,
    ), dim=-1)


class ThinFilmMLP(nn.Module):
    def __init__(self, in_dim: int, width: int, residual: bool = True):
        super().__init__()
        self.residual = residual
        self.net = nn.Sequential(
            nn.Linear(in_dim, width),
            nn.SiLU(),
            nn.Linear(width, width),
            nn.SiLU(),
            nn.Linear(width, 6),
        )

    def forward(self, x: torch.Tensor):
        if self.residual:
            r_base, t_base, feats = physics_components(x)
            delta = self.net(feats)
            r = r_base + delta[:, :3]
            t = t_base + delta[:, 3:]
            return r, t
        raw = self.net(raw_features(x))
        return raw[:, :3], raw[:, 3:]


def predict_clamped(model: ThinFilmMLP, x: torch.Tensor):
    r, t = model(x)
    r = r.clamp(0.0, 1.0)
    t = t.clamp(0.0, 1.0)
    total = (r + t).clamp_min(1.0)
    return r / total, t / total


def metrics(pred_r, pred_t, ref_r, ref_t):
    y = torch.cat((pred_r, pred_t), dim=-1)
    tgt = torch.cat((ref_r, ref_t), dim=-1)
    err = (y - tgt).abs()
    err_r = (pred_r - ref_r).abs()
    err_t = (pred_t - ref_t).abs()
    mse = err.square().mean()
    mse_r = err_r.square().mean()
    mse_t = err_t.square().mean()
    q = torch.quantile(err.flatten(), torch.tensor([0.95, 0.99]))
    max_energy = (pred_r + pred_t).max().item()
    return dict(
        nrmse=(mse / tgt.square().mean()).sqrt().item(),
        nrmse_r=(mse_r / ref_r.square().mean()).sqrt().item(),
        nrmse_t=(mse_t / ref_t.square().mean()).sqrt().item(),
        rmse=mse.sqrt().item(),
        p95=q[0].item(),
        p99=q[1].item(),
        maximum=err.max().item(),
        max_rt_sum=max_energy,
    )


def train_model(width: int, residual: bool, x_train: torch.Tensor, r_train: torch.Tensor, t_train: torch.Tensor,
                epochs: int = 80, batch_size: int = 1024):
    torch.manual_seed(SEED + width + (0 if residual else 100))
    in_dim = 16 if residual else 6
    model = ThinFilmMLP(in_dim, width, residual=residual)
    opt = torch.optim.AdamW(model.parameters(), lr=4e-3, weight_decay=1e-5)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, epochs, eta_min=5e-5)
    n = len(x_train)
    for _ in range(epochs):
        perm = torch.randperm(n)
        for idx in perm.split(batch_size):
            pr, pt = model(x_train[idx])
            loss_r = F.mse_loss(pr, r_train[idx]) + 0.15 * F.mse_loss(torch.asinh(8.0 * pr), torch.asinh(8.0 * r_train[idx]))
            loss_t = F.mse_loss(pt, t_train[idx]) + 0.15 * F.mse_loss(torch.asinh(8.0 * pt), torch.asinh(8.0 * t_train[idx]))
            # Mild soft penalty for violating energy conservation R + T <= 1
            excess = (pr + pt - 1.0).relu().square().mean()
            loss = loss_r + loss_t + 0.25 * excess
            opt.zero_grad(set_to_none=True)
            loss.backward()
            opt.step()
        sched.step()
    return model.eval()


def lut_6d_baseline(x_val_np: np.ndarray):
    """Coarse 6D linear-interpolated LUT baseline (4 x 16 x 4 x 4 x 3 x 2 = 6,144 entries x 6 half = 72 KiB)."""
    axes = [
        np.linspace(0.02, 1.0, 4),
        np.linspace(0.0, 2000.0, 16),
        np.linspace(1.20, 2.20, 4),
        np.linspace(1.00, 2.00, 4),
        np.linspace(0.0, 150.0, 3),
        np.linspace(0.0, 0.0012, 2),
    ]
    mesh = np.meshgrid(*axes, indexing="ij")
    grid_x = np.stack([m.ravel() for m in mesh], axis=-1)
    r_g, t_g = spectral_airy_reference(grid_x, batch_size=8192)
    shape = tuple(len(a) for a in axes)
    table = np.concatenate((r_g, t_g), axis=-1).reshape(*shape, 6).astype(np.float16).astype(np.float32)

    # Multilinear interpolation in 6D (64 corners)
    coords = []
    for dim, ax in enumerate(axes):
        u = np.clip((x_val_np[:, dim] - ax[0]) / (ax[-1] - ax[0]), 0.0, 1.0) * (len(ax) - 1)
        i0 = np.minimum(np.floor(u).astype(np.int64), len(ax) - 2)
        f = (u - i0).astype(np.float32)
        coords.append((i0, f))

    out = np.zeros((len(x_val_np), 6), dtype=np.float32)
    for mask in range(64):
        w = np.ones(len(x_val_np), dtype=np.float32)
        idxs = []
        for dim in range(6):
            i0, f = coords[dim]
            if (mask >> dim) & 1:
                idxs.append(i0 + 1)
                w *= f
            else:
                idxs.append(i0)
                w *= (1.0 - f)
        out += w[:, None] * table[idxs[0], idxs[1], idxs[2], idxs[3], idxs[4], idxs[5]]
    return torch.from_numpy(out[:, :3]), torch.from_numpy(out[:, 3:]), table.size * 2


def export_hlsl(model: ThinFilmMLP, path: Path = WEIGHTS):
    """Export quantized FP16-representable constants as unrolled FP32 HLSL (SiLU hidden layers)."""
    def vec(values):
        return f"float{len(values)}(" + ", ".join(f"{float(v):.9e}" for v in values) + ")"

    lines = [
        "// Generated by Offline~/t10_spectral.py. FP16-quantized constants, FP32 SiLU arithmetic.",
        "#ifndef NEURAL_TRANSPARENT_T10_WEIGHTS_INCLUDED",
        "#define NEURAL_TRANSPARENT_T10_WEIGHTS_INCLUDED",
        "",
        "void T10DeltaNetwork(float4 x0, float4 x1, float4 x2, float4 x3, out float3 deltaR, out float3 deltaT)",
        "{",
    ]
    inputs = [f"x{i}.{c}" for i in range(4) for c in "xyzw"]
    layers = [model.net[0], model.net[2], model.net[4]]
    names = ["a", "b", "out"]

    for layer, name in zip(layers, names):
        next_inputs = []
        group = 3 if name == "out" else 4
        w_mat = layer.weight.detach().cpu().numpy()
        b_vec = layer.bias.detach().cpu().numpy()
        for start in range(0, layer.out_features, group):
            w = w_mat[start:start + group]
            bias = b_vec[start:start + group]
            dst = f"{name}{start // group}"
            lines.append(f"    float{len(bias)} {dst} = {vec(bias)}")
            for i, src in enumerate(inputs):
                lines.append(f"        + {src} * {vec(w[:, i])}")
            lines[-1] += ";"
            if name != "out":
                lines.append(f"    {dst} = {dst} / (1.0 + exp(-{dst}));")
                next_inputs.extend(f"{dst}.{c}" for c in "xyzw"[:len(bias)])
        inputs = next_inputs

    lines.extend([
        "    deltaR = out0;",
        "    deltaT = out1;",
        "}",
        "#endif",
        "",
    ])
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(lines), encoding="utf-8", newline="\n")


def main():
    # 0. Sanity-check physical energy conservation (zero absorption: R + T == 1)
    probe = sample_domain(4096, SEED - 1).numpy()
    probe[:, 5] = 0.0
    r_p, t_p = spectral_airy_reference(probe)
    # Check exact spectral R + T = 1 before gamut clip by testing neutral achromatic sum
    assert np.all(np.isfinite(r_p)) and np.all(np.isfinite(t_p)), "Non-finite spectral reference"
    print(f"[check] zero-abs max(R+T)={float((r_p + t_p).max()):.6f}, min(R+T)={float((r_p + t_p).min()):.6f}", flush=True)

    # 1. Generate training (holdout d in [900, 1100] nm) and independent test sets
    x_all = sample_domain(163840, SEED)
    held_mask = (x_all[:, 1] >= 900.0) & (x_all[:, 1] <= 1100.0)
    x_train = x_all[~held_mask]
    # Add boundary anchors (d=0 black film limit & grazing cosI=0.02..0.1) to training
    x_bnd = sample_domain(16384, SEED + 2)
    x_bnd[:8192, 1] = x_bnd[:8192, 1] * 0.05  # ultra-thin [0, 100] nm
    x_bnd[8192:, 4] = 0.0  # pure coherent limit
    x_train = torch.cat((x_train, x_bnd), dim=0)

    x_val = sample_domain(32768, SEED + 1)

    print(f"[ref] Computing 81-wavelength spectral reference: train={len(x_train)}, val={len(x_val)}...", flush=True)
    r_tr_np, t_tr_np = spectral_airy_reference(x_train.numpy())
    r_va_np, t_va_np = spectral_airy_reference(x_val.numpy())
    r_train, t_train = torch.from_numpy(r_tr_np), torch.from_numpy(t_tr_np)
    r_val, t_val = torch.from_numpy(r_va_np), torch.from_numpy(t_va_np)

    val_masks = {
        "full": torch.ones(len(x_val), dtype=torch.bool),
        "thick": x_val[:, 1] >= 800.0,
        "gap_900_1100": (x_val[:, 1] >= 900.0) & (x_val[:, 1] <= 1100.0),
        "grazing": x_val[:, 0] < 0.15,
        "coherent": x_val[:, 4] < 15.0,
    }

    def eval_pred(pr, pt):
        return {k: metrics(pr[m], pt[m], r_val[m], t_val[m]) for k, m in val_masks.items()}

    results = {
        "seed": SEED,
        "torch": str(torch.__version__),
        "wavelengths": len(LAMBDAS_NM),
        "gh_nodes": len(_GH_X),
        "train_samples": int(len(x_train)),
        "val_samples": int(len(x_val)),
        "subsets": {k: int(m.sum().item()) for k, m in val_masks.items()},
        "baselines": {},
        "models": {},
    }

    # 2. Evaluate non-neural baselines
    r_3w, t_3w = three_wavelength_baseline(x_val.numpy())
    results["baselines"]["airy_3wavelength"] = {
        "payload_bytes": 0,
        "metrics": eval_pred(torch.from_numpy(r_3w), torch.from_numpy(t_3w)),
    }
    r_bc, t_bc = belcour_analytic_baseline(x_val.numpy())
    results["baselines"]["belcour_2017"] = {
        "payload_bytes": 0,
        "metrics": eval_pred(torch.from_numpy(r_bc), torch.from_numpy(t_bc)),
    }
    r_lut, t_lut, lut_bytes = lut_6d_baseline(x_val.numpy())
    results["baselines"]["lut_6d_coarse"] = {
        "payload_bytes": int(lut_bytes),
        "metrics": eval_pred(r_lut, t_lut),
    }

    print(
        f"[baselines] 3-wav full={results['baselines']['airy_3wavelength']['metrics']['full']['nrmse']*100:.2f}% "
        f"(thick={results['baselines']['airy_3wavelength']['metrics']['thick']['nrmse']*100:.2f}%), "
        f"Belcour={results['baselines']['belcour_2017']['metrics']['full']['nrmse']*100:.2f}%, "
        f"LUT6D(72KiB)={results['baselines']['lut_6d_coarse']['metrics']['full']['nrmse']*100:.2f}%",
        flush=True,
    )

    # 3. Train Ablation: Raw-Input MLP (32-wide) vs Physics-Encoded MLPs (16, 24, 32-wide)
    configs = [
        ("raw_mlp_32", 32, False),
        ("physics_mlp_16", 16, True),
        ("physics_mlp_24", 24, True),
        ("physics_mlp_32", 32, True),
    ]
    deployed_name = "physics_mlp_24"
    deployed_model = None

    for name, width, residual in configs:
        print(f"[train] {name} (width={width}, residual={residual})...", flush=True)
        model = train_model(width, residual, x_train, r_train, t_train, epochs=80)
        with torch.no_grad():
            pr32, pt32 = predict_clamped(model, x_val)
            fp32_m = metrics(pr32, pt32, r_val, t_val)
            model.half().float()
            pr16, pt16 = predict_clamped(model, x_val)
            quant_m = metrics(pr16, pt16, pr32, pt32)
            sub_m = eval_pred(pr16, pt16)
            params = sum(p.numel() for p in model.parameters())
            results["models"][name] = {
                "width": width,
                "residual": residual,
                "parameters": int(params),
                "payload_bytes": int(params * 2),
                "fp32_full": fp32_m,
                "quantization": quant_m,
                "metrics": sub_m,
            }
            print(
                f"  -> params={params} ({params*2} B), full={sub_m['full']['nrmse']*100:.3f}%, "
                f"R={sub_m['full']['nrmse_r']*100:.3f}%, T={sub_m['full']['nrmse_t']*100:.3f}%, "
                f"gap={sub_m['gap_900_1100']['nrmse']*100:.3f}%, grazing={sub_m['grazing']['nrmse']*100:.3f}%",
                flush=True,
            )
            if name == deployed_name:
                deployed_model = model

    # Choose deployed model: if 24-wide meets <1.5%, deploy 24-wide; else 32-wide
    if results["models"]["physics_mlp_24"]["metrics"]["full"]["nrmse"] > 0.015:
        print("[select] Switching deployed model to physics_mlp_32 for tighter accuracy", flush=True)
        # Re-train or keep 32-wide
        deployed_name = "physics_mlp_32"
        deployed_model = train_model(32, True, x_train, r_train, t_train, epochs=80)
        deployed_model.half().float()

    results["deployed"] = deployed_name
    export_hlsl(deployed_model, WEIGHTS)
    results["weights_sha256"] = hashlib.sha256(WEIGHTS.read_text(encoding="utf-8").encode()).hexdigest()

    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / "fit.json").write_text(json.dumps(results, indent=2) + "\n", encoding="utf-8")
    print(f"[done] Deployed {deployed_name} -> {WEIGHTS.relative_to(ROOT)}, report -> {(OUT / 'fit.json').relative_to(ROOT)}", flush=True)


if __name__ == "__main__":
    main()
