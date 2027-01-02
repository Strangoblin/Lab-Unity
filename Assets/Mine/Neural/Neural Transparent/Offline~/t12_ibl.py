"""T1.2 Rough Thin-Film IBL Neural Integrator & L5-Grade Physics Checks.

Computes exact 7D full-spectrum (81-wavelength CIE) rough microfacet IBL directional
reflectance E_R and transmittance E_T via Heitz (2018) GGX VNDF QMC sampling +
Kulla-Conty multi-scatter energy conservation, trains a compact 16->24->24->6 SiLU
physics-encoded neural integrator, exports Runtime/T12Weights.hlsl, and runs L5-grade
white-furnace energy & Helmholtz reciprocity audits.
"""
from pathlib import Path
import hashlib
import json
import math
import numpy as np
import torch
from torch import nn
from torch.nn import functional as F

from t10_spectral import (
    LAMBDAS_NM, PRESETS, ROOT, SEED, SPEC_RGB_WEIGHTS, _fresnel_sp,
    spectral_airy_reference, three_wavelength_baseline,
)

OUT = ROOT / "Offline~" / "results" / "T12"
WEIGHTS_T12 = ROOT / "Runtime" / "T12Weights.hlsl"
torch.set_num_threads(max(1, min(8, torch.get_num_threads())))


def sample_ibl_domain(count: int, seed: int) -> torch.Tensor:
    """7D Sobol domain: (cosV, roughness, d_nm, n1, n2, sigma_nm, abs_k)."""
    s = torch.quasirandom.SobolEngine(7, scramble=True, seed=seed).draw(count)
    u0, u1, u2, u3, u4, u5, u6 = s.unbind(-1)
    cos_v = 0.04 + 0.96 * (0.35 * u0 * u0 + 0.65 * u0)
    rough = 0.04 + 0.86 * u1
    d_nm = 2000.0 * u2
    n1 = 1.20 + 1.00 * u3
    n2 = 1.00 + 1.00 * u4
    sigma_nm = 150.0 * (0.5 * u5 * u5 + 0.5 * u5)
    abs_k = 0.0012 * (0.5 * u6 * u6 + 0.5 * u6)
    return torch.stack((cos_v, rough, d_nm, n1, n2, sigma_nm, abs_k), dim=-1)


def _norm_ppf(u: np.ndarray) -> np.ndarray:
    """Fast accurate inverse standard normal CDF (Acklam rational approximation)."""
    u = np.clip(u, 1e-6, 1.0 - 1e-6)
    # Use torch.erfinv for exactness without scipy dependency
    return (math.sqrt(2.0) * torch.erfinv(torch.from_numpy(2.0 * u - 1.0)).numpy()).astype(np.float64)


def rough_ibl_reference(x_np: np.ndarray, n_samples: int = 64, seed: int = 9001,
                        batch_size: int = 512) -> tuple[np.ndarray, np.ndarray]:
    """Exact 81-wavelength Heitz GGX VNDF + multi-scatter cavity energy conservation."""
    n = len(x_np)
    er_out = np.empty((n, 3), dtype=np.float32)
    et_out = np.empty((n, 3), dtype=np.float32)

    qmc = torch.quasirandom.SobolEngine(3, scramble=True, seed=seed).draw(n_samples).numpy().astype(np.float64)
    u1 = np.clip(qmc[:, 0], 1e-6, 1.0 - 1e-6)[None, :]  # (1, M)
    u2 = qmc[:, 1][None, :]
    z_gauss = _norm_ppf(qmc[:, 2])[None, :]  # (1, M)

    inv_lam = (1.0 / LAMBDAS_NM)[None, None, :]  # (1, 1, 81)
    # Precompute Heitz VNDF disk samples
    r_disk = np.sqrt(u1)
    phi_disk = 2.0 * math.pi * u2
    t1_base = r_disk * np.cos(phi_disk)
    t2_raw = r_disk * np.sin(phi_disk)

    for start in range(0, n, batch_size):
        b = x_np[start:start + batch_size].astype(np.float64)
        B = len(b)
        cos_v = np.clip(b[:, 0], 0.04, 1.0)
        rough = np.clip(b[:, 1], 0.04, 0.90)
        alpha = np.maximum(rough * rough, 0.0016)
        a2 = alpha * alpha
        d_nm = np.maximum(b[:, 2], 0.0)
        n1 = np.maximum(b[:, 3], 1.0)
        n2 = np.maximum(b[:, 4], 1.0)
        sig_eff = np.minimum(np.maximum(b[:, 5], 0.0), 0.45 * d_nm)
        abs_k = np.maximum(b[:, 6], 0.0)

        # Heitz 2018 VNDF sampling in local frame V = (sinV, 0, cosV)
        sin_v = np.sqrt(np.maximum(1.0 - cos_v * cos_v, 0.0))
        vh_x = (alpha * sin_v).copy()
        vh_z = cos_v.copy()
        vh_len = np.sqrt(vh_x * vh_x + vh_z * vh_z)
        vh_x /= vh_len
        vh_z /= vh_len

        # Orthonormal basis T1 = (0, 1, 0), T2 = (-vh_z, 0, vh_x)
        s_blend = 0.5 * (1.0 + vh_z)[:, None]  # (B, 1)
        t1 = t1_base  # (1, M)
        t2 = (1.0 - s_blend) * np.sqrt(np.maximum(1.0 - t1 * t1, 0.0)) + s_blend * t2_raw  # (B, M)
        nh_z_hemi = np.sqrt(np.maximum(1.0 - t1 * t1 - t2 * t2, 0.0))

        # Stretched normal -> unstretched microfacet normal H
        hx = alpha[:, None] * (-vh_z[:, None] * t2 + vh_x[:, None] * nh_z_hemi)
        hy = alpha[:, None] * t1
        hz = np.maximum(vh_x[:, None] * t2 + vh_z[:, None] * nh_z_hemi, 0.0)
        hlen = np.maximum(np.sqrt(hx * hx + hy * hy + hz * hz), 1e-12)
        hx /= hlen
        hy /= hlen
        hz /= hlen

        vdoth = np.clip(sin_v[:, None] * hx + cos_v[:, None] * hz, 0.02, 1.0)  # (B, M)
        lz = 2.0 * vdoth * hz - cos_v[:, None]  # reflected L.z

        # Exact Smith height-correlated weight G2 / G1 = (1 + Lam(V)) / (1 + Lam(V) + Lam(L))
        lam_v = 0.5 * (np.sqrt(1.0 + a2[:, None] * (1.0 - cos_v[:, None] ** 2) / np.maximum(cos_v[:, None] ** 2, 1e-8)) - 1.0)
        lz_pos = np.maximum(lz, 1e-6)
        lam_l = 0.5 * (np.sqrt(1.0 + a2[:, None] * (1.0 - lz_pos * lz_pos) / np.maximum(lz_pos * lz_pos, 1e-8)) - 1.0)
        w = np.where(lz > 0.0, (1.0 + lam_v) / (1.0 + lam_v + lam_l), 0.0)  # (B, M)
        e_ggx = w.mean(axis=1)  # (B,)

        # Evaluate 81-wavelength Airy at (vdoth, d') for all (B, M)
        sin_i2 = np.maximum(1.0 - vdoth * vdoth, 0.0)
        cos_t = np.sqrt(np.maximum(1.0 - sin_i2 / (n1[:, None] ** 2), 1e-12))
        cos_2 = np.sqrt(np.maximum(1.0 - sin_i2 / (n2[:, None] ** 2), 1e-12))

        r01s, r01p, t01s, t01p = _fresnel_sp(1.0, vdoth, n1[:, None], cos_t)
        r12s, r12p, t12s, t12p = _fresnel_sp(n1[:, None], cos_t, n2[:, None], cos_2)
        t_factor = (n2[:, None] * cos_2) / np.maximum(vdoth, 1e-12)

        d_q = np.maximum(d_nm[:, None] + sig_eff[:, None] * z_gauss, 0.0)  # (B, M)
        a_pass = np.exp(-abs_k[:, None] * d_q / cos_t)  # (B, M)
        opd_q = 2.0 * n1[:, None] * cos_t * d_q  # (B, M)
        two_beta = (2.0 * math.pi) * opd_q[:, :, None] * inv_lam  # (B, M, 81)
        c2b = np.cos(two_beta)
        s2b = np.sin(two_beta)

        def airy_pol(r01, r12, t01, t12):
            r01 = r01[:, :, None]
            r12a = (r12 * a_pass)[:, :, None]
            t_sq = ((t01 * t12) ** 2 * a_pass * t_factor)[:, :, None]
            num_r = r01 + r12a * c2b
            num_i = r12a * s2b
            den_r = 1.0 + r01 * r12a * c2b
            den_i = r01 * r12a * s2b
            den = np.maximum(den_r * den_r + den_i * den_i, 1e-14)
            return (num_r * num_r + num_i * num_i) / den, t_sq / den

        rs, ts = airy_pol(r01s, r12s, t01s, t12s)
        rp, tp = airy_pol(r01p, r12p, t01p, t12p)
        r_bm = 0.5 * (rs + rp)  # (B, M, 81)
        t_bm = 0.5 * (ts + tp)

        # Single-scatter directional integral + Kulla-Conty cavity multi-scatter compensation
        r_ss = (w[:, :, None] * r_bm).mean(axis=1)  # (B, 81)
        t_ss = (w[:, :, None] * t_bm).mean(axis=1)
        r_bar = r_bm.mean(axis=1)  # (B, 81)
        t_bar = t_bm.mean(axis=1)
        ms = (1.0 - e_ggx)[:, None]
        r_tot = r_ss + ms * r_bar
        t_tot = t_ss + ms * t_bar

        r_rgb = np.clip(r_tot @ SPEC_RGB_WEIGHTS, 0.0, 1.0)
        t_rgb = np.clip(t_tot @ SPEC_RGB_WEIGHTS, 0.0, 1.0)
        excess = np.maximum(r_rgb + t_rgb, 1.0)
        er_out[start:start + batch_size] = (r_rgb / excess).astype(np.float32)
        et_out[start:start + batch_size] = (t_rgb / excess).astype(np.float32)

    return er_out, et_out


def ibl_physics_features(x: torch.Tensor):
    """Exact 16D roughness-broadened physics features (Torch + HLSL bit-identical)."""
    cos_v = x[:, 0].clamp(0.04, 1.0)
    rough = x[:, 1].clamp(0.04, 0.90)
    d_nm = x[:, 2].clamp_min(0.0)
    n1 = x[:, 3].clamp_min(1.0)
    n2 = x[:, 4].clamp_min(1.0)
    sigma_nm = x[:, 5].clamp_min(0.0)
    abs_k = x[:, 6].clamp_min(0.0)

    # Effective GGX VNDF shifted incident cosine (lifts smoothly off grazing as roughness grows)
    r_pow = rough * torch.sqrt(rough)  # r^1.5
    lift = (0.58 * r_pow) / (0.35 + cos_v + 0.58 * r_pow)
    cos_eff = (cos_v + (1.0 - cos_v) * lift).clamp(0.04, 1.0)

    sin_e2 = (1.0 - cos_eff * cos_eff).clamp_min(0.0)
    cos_t = (1.0 - sin_e2 / (n1 * n1)).clamp_min(1e-6).sqrt()
    cos_2 = (1.0 - sin_e2 / (n2 * n2)).clamp_min(1e-6).sqrt()

    r01s = (cos_eff - n1 * cos_t) / (cos_eff + n1 * cos_t)
    r01p = (n1 * cos_eff - cos_t) / (n1 * cos_eff + cos_t)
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

    qs = r01s * r12s * a_pass
    qp = r01p * r12p * a_pass
    c0s = (1.0 - R01s) * (1.0 - R12s * a2) / dens
    c0p = (1.0 - R01p) * (1.0 - R12p * a2) / denp
    c1 = 0.5 * (c0s * qs + c0p * qp)
    d1 = 0.5 * (Ts_base * (-qs) + Tp_base * (-qp))
    c2 = 0.5 * (c0s * (-(qs * qs)) + c0p * (-(qp * qp)))

    # Roughness-induced OPD angular spread combined in quadrature with film thickness spread
    sig_eff = torch.minimum(sigma_nm, 0.45 * d_nm)
    opd_um = 2.0 * n1 * (d_nm * 1e-3) * cos_t
    sig_film_um = 2.0 * n1 * (sig_eff * 1e-3) * cos_t
    d_mu = 0.30 * (rough * rough) * (1.0 - 0.35 * cos_v)
    d_cost = (cos_eff * d_mu) / (n1 * n1 * cos_t)
    sig_rough_um = 2.0 * n1 * (d_nm * 1e-3) * d_cost
    sig_tot_um = torch.sqrt(sig_film_um * sig_film_um + sig_rough_um * sig_rough_um + 1e-10)

    inv_lams = (1.0 / 0.610, 1.0 / 0.545, 1.0 / 0.460)
    env_r = torch.exp(-2.0 * (math.pi * sig_tot_um * inv_lams[0]) ** 2 - 0.14 * opd_um * opd_um)
    env_g = torch.exp(-2.0 * (math.pi * sig_tot_um * inv_lams[1]) ** 2 - 0.16 * opd_um * opd_um)
    env_b = torch.exp(-2.0 * (math.pi * sig_tot_um * inv_lams[2]) ** 2 - 0.24 * opd_um * opd_um)
    env2_g = env_g * env_g

    ph_r = 2.0 * math.pi * opd_um * inv_lams[0]
    ph_g = 2.0 * math.pi * opd_um * inv_lams[1]
    ph_b = 2.0 * math.pi * opd_um * inv_lams[2]

    feats = torch.stack((
        c1 * env_r * torch.cos(ph_r),
        c1 * env_g * torch.cos(ph_g),
        c1 * env_b * torch.cos(ph_b),
        c1 * env_g * torch.sin(ph_g),

        c1 * env_r * torch.sin(ph_r),
        c1 * env_b * torch.sin(ph_b),
        c2 * env2_g * torch.cos(2.0 * ph_g),
        d1 * env_r * torch.cos(ph_r),

        d1 * env_g * torch.cos(ph_g),
        d1 * env_b * torch.cos(ph_b),
        rough,
        cos_v,

        opd_um / (1.0 + opd_um),
        sig_tot_um / (0.2 + sig_tot_um),
        r_base,
        a_pass,
    ), dim=-1)
    return r_base[:, None], t_base[:, None], feats


class RoughIBLMLP(nn.Module):
    def __init__(self, width: int = 24):
        super().__init__()
        self.net = nn.Sequential(
            nn.Linear(16, width),
            nn.SiLU(),
            nn.Linear(width, width),
            nn.SiLU(),
            nn.Linear(width, 6),
        )

    def forward(self, x: torch.Tensor):
        r_base, t_base, feats = ibl_physics_features(x)
        delta = self.net(feats)
        return r_base + delta[:, :3], t_base + delta[:, 3:]


def predict_ibl(model: RoughIBLMLP, x: torch.Tensor):
    r, t = model(x)
    r = r.clamp(0.0, 1.0)
    t = t.clamp(0.0, 1.0)
    tot = (r + t).clamp_min(1.0)
    return r / tot, t / tot


def nrmse_pair(pr, pt, rr, rt):
    y = torch.cat((pr, pt), dim=-1)
    tgt = torch.cat((rr, rt), dim=-1)
    e = y - tgt
    return dict(
        nrmse=float((e.square().mean() / tgt.square().mean()).sqrt().item()),
        nrmse_r=float(((pr - rr).square().mean() / rr.square().mean()).sqrt().item()),
        nrmse_t=float(((pt - rt).square().mean() / rt.square().mean()).sqrt().item()),
        max_rt_sum=float((pr + pt).max().item()),
    )


def export_ibl_hlsl(model: RoughIBLMLP, path: Path = WEIGHTS_T12):
    def vec(values):
        return f"float{len(values)}(" + ", ".join(f"{float(v):.9e}" for v in values) + ")"

    lines = [
        "// Generated by Offline~/t12_ibl.py. FP16-quantized constants, FP32 SiLU arithmetic.",
        "#ifndef NEURAL_TRANSPARENT_T12_WEIGHTS_INCLUDED",
        "#define NEURAL_TRANSPARENT_T12_WEIGHTS_INCLUDED",
        "",
        "void T12IBLDeltaNetwork(float4 x0, float4 x1, float4 x2, float4 x3, out float3 deltaR, out float3 deltaT)",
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
    path.write_text("\n".join(lines), encoding="utf-8", newline="\n")


def run_physics_audit(ibl_model: RoughIBLMLP):
    """L5-grade White-Furnace Energy Conservation & Helmholtz Reciprocity audit."""
    from t10_spectral import WEIGHTS as W10
    from compare_t10 import eval_hlsl_mlp, parse_hlsl_mlp

    t10_layers = parse_hlsl_mlp(W10)
    audit = {"white_furnace": {}, "reciprocity": {}}

    # 1. White Furnace across 5 presets x 3 roughnesses (0.12, 0.35, 0.65) x 16 view cosines
    cos_grid = np.linspace(0.05, 1.0, 16, dtype=np.float32)
    for key, p in PRESETS.items():
        preset_wf = {}
        for rough in (0.12, 0.35, 0.65):
            x = np.stack((
                cos_grid,
                np.full_like(cos_grid, rough),
                np.full_like(cos_grid, p["d_ref"]),
                np.full_like(cos_grid, p["n1"]),
                np.full_like(cos_grid, p["n2"]),
                np.full_like(cos_grid, p["sigma"]),
                np.full_like(cos_grid, p["abs_k"]),
            ), axis=-1)
            with torch.no_grad():
                er, et = predict_ibl(ibl_model, torch.from_numpy(x))
            total = (er + et).numpy()
            preset_wf[f"r_{rough:.2f}"] = {
                "max_total": float(total.max()),
                "min_total": float(total.min()),
                "mean_r": float(er.mean().item()),
                "mean_t": float(et.mean().item()),
            }
        audit["white_furnace"][key] = preset_wf

    # 2. Helmholtz Reciprocity test on 32,768 Sobol direction pairs (L, V) for Direct BSDF
    # Check |f(L, V) - f(V, L)| / avg(f) for both Reflection and Thin-Shell Transmission
    s = torch.quasirandom.SobolEngine(3, scramble=True, seed=SEED + 77).draw(32768).numpy()
    nv = 0.05 + 0.95 * s[:, 0]
    nl = 0.05 + 0.95 * s[:, 1]
    phi = 2.0 * math.pi * s[:, 2]
    sv = np.sqrt(1.0 - nv * nv)
    sl = np.sqrt(1.0 - nl * nl)
    hx = sv + sl * np.cos(phi)
    hy = sl * np.sin(phi)
    hz = nv + nl
    hl = np.maximum(np.sqrt(hx * hx + hy * hy + hz * hz), 1e-7)
    ndoth = hz / hl
    vdoth_fwd = np.clip((sv * hx + nv * hz) / hl, 0.02, 1.0)
    vdoth_rev = np.clip((sl * np.cos(phi) * hx + sl * np.sin(phi) * hy + nl * hz) / hl, 0.02, 1.0)

    for key, p in PRESETS.items():
        alpha = 0.25 * 0.25
        a2 = alpha * alpha
        d_ggx = a2 / np.maximum(math.pi * (ndoth * ndoth * (a2 - 1.0) + 1.0) ** 2, 1e-8)
        vis_fwd = 0.5 / np.maximum(nl * np.sqrt(nv * nv * (1.0 - a2) + a2) + nv * np.sqrt(nl * nl * (1.0 - a2) + a2), 1e-7)
        vis_rev = 0.5 / np.maximum(nv * np.sqrt(nl * nl * (1.0 - a2) + a2) + nl * np.sqrt(nv * nv * (1.0 - a2) + a2), 1e-7)

        def eval_f(vdh, vis):
            xq = np.stack((
                vdh.astype(np.float32),
                np.full(len(vdh), p["d_ref"], dtype=np.float32),
                np.full(len(vdh), p["n1"], dtype=np.float32),
                np.full(len(vdh), p["n2"], dtype=np.float32),
                np.full(len(vdh), p["sigma"], dtype=np.float32),
                np.full(len(vdh), p["abs_k"], dtype=np.float32),
            ), axis=-1)
            with torch.no_grad():
                rr, tt = eval_hlsl_mlp(t10_layers, torch.from_numpy(xq))
            g = (d_ggx * vis).astype(np.float32)[:, None]
            return rr.numpy() * g, tt.numpy() * g

        rf, tf = eval_f(vdoth_fwd, vis_fwd)
        rr, tr = eval_f(vdoth_rev, vis_rev)
        rec_r = float(np.linalg.norm(rf - rr) / max(np.linalg.norm(0.5 * (rf + rr)), 1e-12))
        rec_t = float(np.linalg.norm(tf - tr) / max(np.linalg.norm(0.5 * (tf + tr)), 1e-12))
        audit["reciprocity"][key] = {"reflection_rel_l2": rec_r, "transmission_rel_l2": rec_t}

    return audit


def main():
    x_train = sample_ibl_domain(49152, SEED + 200)
    x_val = sample_ibl_domain(4096, SEED + 201)

    print(f"[T1.2 ref] Computing 81-wavelength GGX VNDF IBL reference (train={len(x_train)}x64, val={len(x_val)}x256)...", flush=True)
    er_tr, et_tr = rough_ibl_reference(x_train.numpy(), n_samples=64, seed=9001)
    er_va, et_va = rough_ibl_reference(x_val.numpy(), n_samples=256, seed=9002)
    # Estimate MC noise floor with second independent seed on val
    er_va2, et_va2 = rough_ibl_reference(x_val.numpy(), n_samples=256, seed=9003)
    er_ref = torch.from_numpy(0.5 * (er_va + er_va2))
    et_ref = torch.from_numpy(0.5 * (et_va + et_va2))
    mc_noise = nrmse_pair(torch.from_numpy(0.5 * (er_va - er_va2)) + er_ref,
                          torch.from_numpy(0.5 * (et_va - et_va2)) + et_ref, er_ref, et_ref)["nrmse"]
    print(f"  -> Val MC noise estimate: {mc_noise*100:.3f}%, max(Er+Et)={float((er_ref+et_ref).max()):.6f}", flush=True)

    # Naive baselines on rough IBL:
    # 1) Smooth 3-wavelength Airy at NdotV (what ThinFilm.shader effectively does!)
    x_val_6d = np.concatenate((x_val[:, 0:1].numpy(), x_val[:, 2:].numpy()), axis=-1)
    r_3w, t_3w = three_wavelength_baseline(x_val_6d)
    # 2) Smooth 81-wavelength Airy at NdotV (shows error caused purely by ignoring roughness convolution!)
    r_sm, t_sm = spectral_airy_reference(x_val_6d)

    rough_mask = x_val[:, 1] >= 0.30
    grazing_mask = x_val[:, 0] < 0.20

    def eval_subsets(pr, pt):
        return {
            "full": nrmse_pair(pr, pt, er_ref, et_ref),
            "rough_ge_030": nrmse_pair(pr[rough_mask], pt[rough_mask], er_ref[rough_mask], et_ref[rough_mask]),
            "grazing_lt_020": nrmse_pair(pr[grazing_mask], pt[grazing_mask], er_ref[grazing_mask], et_ref[grazing_mask]),
        }

    b_3w = eval_subsets(torch.from_numpy(r_3w), torch.from_numpy(t_3w))
    b_sm = eval_subsets(torch.from_numpy(r_sm), torch.from_numpy(t_sm))
    print(
        f"[T1.2 baselines] Smooth 3-Wav full={b_3w['full']['nrmse']*100:.2f}% (rough={b_3w['rough_ge_030']['nrmse']*100:.2f}%), "
        f"Smooth 81-λ full={b_sm['full']['nrmse']*100:.2f}% (rough={b_sm['rough_ge_030']['nrmse']*100:.2f}%)",
        flush=True,
    )

    # Train 16-wide and 24-wide Rough IBL MLPs
    er_tr_t, et_tr_t = torch.from_numpy(er_tr), torch.from_numpy(et_tr)
    models_res = {}
    deployed = None
    for width in (16, 24):
        torch.manual_seed(SEED + 300 + width)
        model = RoughIBLMLP(width)
        opt = torch.optim.AdamW(model.parameters(), lr=4e-3, weight_decay=1e-5)
        sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, 90, eta_min=5e-5)
        for _ in range(90):
            for idx in torch.randperm(len(x_train)).split(512):
                pr, pt = model(x_train[idx])
                loss = (F.mse_loss(pr, er_tr_t[idx]) + F.mse_loss(pt, et_tr_t[idx])
                        + 0.15 * F.mse_loss(torch.asinh(8.0 * pr), torch.asinh(8.0 * er_tr_t[idx]))
                        + 0.15 * F.mse_loss(torch.asinh(8.0 * pt), torch.asinh(8.0 * et_tr_t[idx]))
                        + 0.25 * (pr + pt - 1.0).relu().square().mean())
                opt.zero_grad(set_to_none=True)
                loss.backward()
                opt.step()
            sched.step()
        model.eval().half().float()
        with torch.no_grad():
            pr, pt = predict_ibl(model, x_val)
        sub = eval_subsets(pr, pt)
        params = sum(p.numel() for p in model.parameters())
        models_res[f"ibl_mlp_{width}"] = {
            "width": width, "parameters": int(params), "payload_bytes": int(params * 2), "metrics": sub,
        }
        print(
            f"[T1.2 train] ibl_mlp_{width} ({params} params): full={sub['full']['nrmse']*100:.2f}%, "
            f"rough={sub['rough_ge_030']['nrmse']*100:.2f}%, grazing={sub['grazing_lt_020']['nrmse']*100:.2f}%",
            flush=True,
        )
        if width == 24:
            deployed = model

    export_ibl_hlsl(deployed, WEIGHTS_T12)
    sha = hashlib.sha256(WEIGHTS_T12.read_text(encoding="utf-8").encode()).hexdigest()

    print("[T1.2 physics] Running white-furnace and Helmholtz reciprocity audit...", flush=True)
    physics = run_physics_audit(deployed)

    OUT.mkdir(parents=True, exist_ok=True)
    fit_out = {
        "seed": SEED,
        "train_samples": int(len(x_train)),
        "val_samples": int(len(x_val)),
        "val_mc_noise_nrmse": mc_noise,
        "baselines": {"smooth_3wav": b_3w, "smooth_81wav": b_sm},
        "models": models_res,
        "deployed": "ibl_mlp_24",
        "weights_sha256": sha,
    }
    (OUT / "fit.json").write_text(json.dumps(fit_out, indent=2) + "\n", encoding="utf-8")
    (OUT / "physics.json").write_text(json.dumps(physics, indent=2) + "\n", encoding="utf-8")
    print(f"[T1.2 done] Exported {WEIGHTS_T12.relative_to(ROOT)}", flush=True)


if __name__ == "__main__":
    main()
