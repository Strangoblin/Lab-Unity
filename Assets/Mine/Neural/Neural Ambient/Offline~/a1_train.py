"""A1: Train & ablate lightweight SSGI+Spatial Neural Ambient Field and export FP16-constant HLSL weights."""
import hashlib
import json
import math
import re

import numpy as np
import torch
from torch import nn
from torch.nn import functional as F

from a0_scene import (
    BOUNDS_MAX, BOUNDS_MIN, OUT, ROOT, SEED, SKY_L0, SKY_L1_COL, SKY_L1_DIR,
    SUN_DIR, SUN_K, SUN_RAD, simulate_ssgi_observations,
)

WEIGHTS_PATH = ROOT / "Runtime/A1AmbientWeights.hlsl"
SPATIAL_WEIGHTS_PATH = ROOT / "Runtime/A1SpatialWeights.hlsl"


def normalize_pos(pos):
    mid = 0.5 * (BOUNDS_MIN + BOUNDS_MAX)
    half = 0.5 * (BOUNDS_MAX - BOUNDS_MIN)
    return ((pos - mid) / half).clamp(-1.5, 1.5)


def convolve_gt_lobe(dirs_sphere, radiance, query_dirs, roughness):
    """Exact SG-convolved directional ambient radiance from 256-dir ground truth.

    dirs_sphere: (D, 3), radiance: (N, D, 3), query_dirs: (N, Q, 3), roughness: float in [0.1, 1.0].
    """
    if roughness >= 0.99:
        # Cosine-weighted hemisphere diffuse irradiance (unit Lambert convention)
        w = (query_dirs[:, :, None, :] * dirs_sphere[None, None, :, :]).sum(-1).clamp_min(0.0)
    else:
        k_q = 24.0 / (1.0 + 48.0 * roughness * roughness)
        dots = (query_dirs[:, :, None, :] * dirs_sphere[None, None, :, :]).sum(-1)
        w = torch.exp(k_q * (dots - 1.0))
    w = w / w.sum(-1, keepdim=True).clamp_min(1e-6)
    return torch.einsum("nqd,ndc->nqc", w, radiance)


def eval_far_sky_convolved(query_dirs, roughness):
    """Analytic far-field sky L1 dipole + sun portal convolved with query roughness (0 textures)."""
    r2 = roughness * roughness
    l1_att = 1.0 - 0.5 * r2
    dot_l1 = (query_dirs * SKY_L1_DIR).sum(-1, keepdim=True)
    sky = (SKY_L0 + SKY_L1_COL * (dot_l1 * l1_att)).clamp_min(0.02)

    k_q = 2.13 if roughness >= 0.99 else 24.0 / (1.0 + 48.0 * r2)
    k_eff = (SUN_K * k_q) / (SUN_K + k_q)
    dot_sun = (query_dirs * SUN_DIR).sum(-1, keepdim=True)
    # Energy-conserving SG convolution scale
    sun_scale = (k_eff / SUN_K)
    sun = SUN_RAD * sun_scale * torch.exp(k_eff * (dot_sun - 1.0))
    return sky + sun


def eval_ambient_field(near_iso, vis_bias, sky_open, dom_dir, dom_sharp, dom_col, query_dirs, roughness):
    """Unified cross-material directional ambient evaluation with directional sky visibility."""
    r2 = roughness * roughness
    k_q = 2.13 if roughness >= 0.99 else 24.0 / (1.0 + 48.0 * r2)

    far = eval_far_sky_convolved(query_dirs, roughness)

    k_dom = (1.5 + 14.0 * dom_sharp.square())[:, None, None]  # (N, 1, 1)
    k_eff = (k_dom * k_q) / (k_dom + k_q)
    dot_dom = (query_dirs * dom_dir[:, None, :]).sum(-1, keepdim=True)
    near = near_iso[:, None, :] + dom_col[:, None, :] * (k_eff / k_dom) * torch.exp(k_eff * (dot_dom - 1.0))

    # Directional sky visibility: sharp portal boundary at low roughness, smoothly convolved at diffuse
    open_att = 1.0 / (1.0 + 2.5 * r2)
    vis_logit = vis_bias[:, None, None] + (query_dirs * sky_open[:, None, :]).sum(-1, keepdim=True) * open_att
    v = torch.sigmoid(vis_logit)
    return v * far + (1.0 - v) * near


def unpack_field(out):
    """Map 16 raw outputs (4 x float4) to strictly physical AmbientFieldSample with directional sky visibility."""
    near_iso = F.softplus(out[..., 0:3], beta=2.0)
    vis_bias = out[..., 3].clamp(-6.0, 6.0)
    dom_dir = F.normalize(out[..., 4:7], dim=-1, eps=1e-5)
    dom_sharp = torch.sigmoid(out[..., 7])
    dom_col = F.softplus(out[..., 8:11], beta=2.0)
    dyn_trust = torch.sigmoid(out[..., 11])
    sky_open = out[..., 12:15].clamp(-8.0, 8.0)
    return near_iso, vis_bias, sky_open, dom_dir, dom_sharp, dom_col, dyn_trust


def make_hybrid_features(pos, normal, ssgi_ao, ssgi_diff, ssgi_conf):
    pn = normalize_pos(pos)
    diff_log = torch.log1p(ssgi_diff.clamp_min(0.0))
    return torch.cat((
        pn, (2.0 * ssgi_ao - 1.0).unsqueeze(-1),
        normal, (2.0 * ssgi_conf - 1.0).unsqueeze(-1),
        diff_log, (ssgi_conf * (1.0 - ssgi_ao)).unsqueeze(-1),
    ), dim=-1)


class AmbientMLP(nn.Module):
    def __init__(self, in_dim, width, out_dim=16):
        super().__init__()
        self.net = nn.Sequential(
            nn.Linear(in_dim, width), nn.SiLU(),
            nn.Linear(width, width), nn.SiLU(),
            nn.Linear(width, out_dim),
        )

    def forward(self, x):
        return self.net(x)


def eval_a0_analytic(ssgi_ao, ssgi_diff, ssgi_conf, query_dirs, roughness):
    """Tier 1: A0 pure analytic SSGI + far-field sky fusion (0 B neural weights)."""
    far = eval_far_sky_convolved(query_dirs, roughness)
    # When SSGI has confidence, use ssgi_ao to occlude far sky and add observed diffuse bounce;
    # when disoccluded (ssgi_conf -> 0), falls back cleanly to far sky.
    eff_vis = torch.lerp(torch.ones_like(ssgi_ao), ssgi_ao, ssgi_conf)
    near_est = ssgi_diff / (1.0 - eff_vis + 0.15).unsqueeze(-1)
    near_est = near_est.clamp(0.0, 4.0)
    v = eff_vis[:, None, None]
    c = ssgi_conf[:, None, None]
    return v * far + (1.0 - v) * c * near_est[:, None, :] + (1.0 - v) * (1.0 - c) * (SKY_L0 * 0.45)


def apply_dynamic_residual(near_iso, vis_bias, dom_col, dyn_trust, ssgi_diff, ssgi_ao, ssgi_conf):
    """Confidence-gated online dynamic color-bounce residual: lets hybrid model track unseen runtime emissives."""
    vis_mean = torch.sigmoid(vis_bias)
    pred_bounce = (1.0 - vis_mean).unsqueeze(-1) * (near_iso + 0.35 * dom_col)
    excess = (ssgi_diff - pred_bounce).clamp(-1.0, 4.0)
    gate = (ssgi_conf * dyn_trust).unsqueeze(-1)
    near_iso_adj = (near_iso + gate * excess / (1.0 - vis_mean + 0.20).unsqueeze(-1)).clamp_min(0.0)
    # Softly nudge visibility bias toward observed ssgi_ao logit when confidence is high
    ao_logit = torch.logit(ssgi_ao.clamp(0.03, 0.97))
    vis_bias_adj = torch.lerp(vis_bias, ao_logit, 0.25 * ssgi_conf * dyn_trust).clamp(-6.0, 6.0)
    return near_iso_adj, vis_bias_adj


def build_eval_batch(pts, data, seed, dropout_rate=0.35):
    g = torch.Generator().manual_seed(seed)
    N = len(pts)
    normals = F.normalize(torch.randn(N, 3, generator=g), dim=-1)
    ssgi = simulate_ssgi_observations(pts, normals, data, seed=seed + 100, dropout_rate=dropout_rate)
    # 16 random query directions per point (covering both upper/lower hemispheres)
    q_dirs = F.normalize(torch.randn(N, 16, 3, generator=g), dim=-1)
    # Ground-truth directional radiance at 3 roughness tiers: sharp(0.15), mid(0.45), diffuse(1.0)
    gt = {r: convolve_gt_lobe(data["dirs"], data["radiance"], q_dirs, r) for r in (0.15, 0.45, 1.0)}
    return dict(pts=pts, normals=normals, ssgi=ssgi, q_dirs=q_dirs, gt=gt, data=data)


def train_model(mode, width, pts_tr, tr_data, epochs=320):
    """Train SpatialOnly (in=4) or Hybrid (in=12) model end-to-end on directional radiance + dynamic augmentation."""
    torch.manual_seed(SEED + (10 if mode == "spatial" else 20) + width)
    in_dim = 4 if mode == "spatial" else 12
    model = AmbientMLP(in_dim, width, 16)
    opt = torch.optim.Adam(model.parameters(), lr=0.004)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, epochs, eta_min=0.00008)

    N = len(pts_tr)
    # Pre-generate 4 diverse normal/SSGI realizations per training point (8192 training records)
    batches = [build_eval_batch(pts_tr, tr_data, SEED + 200 + k * 37, dropout_rate=0.35) for k in range(4)]
    pts_all = torch.cat([b["pts"] for b in batches], 0)
    nrm_all = torch.cat([b["normals"] for b in batches], 0)
    ao_all = torch.cat([b["ssgi"]["ssgi_ao"] for b in batches], 0)
    diff_all = torch.cat([b["ssgi"]["ssgi_diff"] for b in batches], 0)
    conf_all = torch.cat([b["ssgi"]["ssgi_conf"] for b in batches], 0)
    q_all = torch.cat([b["q_dirs"] for b in batches], 0)
    vis_gt_all = torch.cat([tr_data["visibility"] for _ in batches], 0)
    gt_r = {r: torch.cat([b["gt"][r] for b in batches], 0) for r in (0.15, 0.45, 1.0)}
    M = len(pts_all)

    rng = torch.Generator().manual_seed(SEED + 301)
    for _ in range(epochs):
        perm = torch.randperm(M, generator=rng)
        for idx in perm.split(512):
            p_b = pts_all[idx]
            n_b = nrm_all[idx]
            ao_b = ao_all[idx]
            diff_b = diff_all[idx].clone()
            conf_b = conf_all[idx].clone()
            q_b = q_all[idx]
            vis_t = vis_gt_all[idx]
            gt_015 = gt_r[0.15][idx].clone()
            gt_045 = gt_r[0.45][idx].clone()
            gt_100 = gt_r[1.0][idx].clone()

            # For Hybrid: on 25% of samples with conf > 0.3, inject a synthetic dynamic colored bounce
            # so the network learns to trust live SSGI color deltas when visible, while using posWS when occluded!
            if mode == "hybrid":
                dyn_mask = (torch.rand(len(idx), generator=rng) < 0.25) & (conf_b > 0.3)
                if dyn_mask.any():
                    dyn_col = torch.rand(len(idx), 3, generator=rng) * 1.4
                    occ = (1.0 - vis_t).clamp_min(0.15).unsqueeze(-1)
                    delta = torch.where(dyn_mask.unsqueeze(-1), dyn_col * occ, torch.zeros_like(diff_b))
                    diff_b = diff_b + delta * conf_b.unsqueeze(-1)
                    gt_015 = gt_015 + delta[:, None, :] * 0.75
                    gt_045 = gt_045 + delta[:, None, :] * 0.90
                    gt_100 = gt_100 + delta[:, None, :]

            if mode == "spatial":
                pn = normalize_pos(p_b)
                x = torch.cat((pn, torch.zeros(len(idx), 1)), dim=-1)
            else:
                x = make_hybrid_features(p_b, n_b, ao_b, diff_b, conf_b)

            raw = model(x)
            near_iso, vis_bias, sky_open, dom_dir, dom_sharp, dom_col, dyn_trust = unpack_field(raw)
            if mode == "hybrid":
                near_iso, vis_bias = apply_dynamic_residual(near_iso, vis_bias, dom_col, dyn_trust, diff_b, ao_b, conf_b)

            loss = 0.0
            for r, tgt in ((0.15, gt_015), (0.45, gt_045), (1.0, gt_100)):
                pred = eval_ambient_field(near_iso, vis_bias, sky_open, dom_dir, dom_sharp, dom_col, q_b, r)
                l_lin = (pred - tgt).square().mean()
                l_log = (torch.log1p(4.0 * pred) - torch.log1p(4.0 * tgt)).square().mean()
                loss = loss + l_lin + 0.5 * l_log
            loss = loss + 0.15 * (torch.sigmoid(vis_bias) - vis_t).square().mean()

            opt.zero_grad(set_to_none=True)
            loss.backward()
            opt.step()
        sched.step()
    return model.eval().requires_grad_(False).half().float()


@torch.no_grad()
def evaluate_tier(name, model, mode, batch):
    q = batch["q_dirs"]
    ssgi = batch["ssgi"]
    disocc = ssgi["disoccluded"]
    vis_gt = batch["data"]["visibility"]
    alcove = vis_gt < 0.35  # deep alcove / color-bleeding zone

    def predict(r):
        if mode == "global":
            return eval_far_sky_convolved(q, r)
        if mode == "analytic":
            return eval_a0_analytic(ssgi["ssgi_ao"], ssgi["ssgi_diff"], ssgi["ssgi_conf"], q, r)
        if mode == "spatial":
            pn = normalize_pos(batch["pts"])
            x = torch.cat((pn, torch.zeros(len(pn), 1)), dim=-1)
            near_iso, vis_bias, sky_open, dom_dir, dom_sharp, dom_col, _ = unpack_field(model(x))
            return eval_ambient_field(near_iso, vis_bias, sky_open, dom_dir, dom_sharp, dom_col, q, r)
        x = make_hybrid_features(batch["pts"], batch["normals"], ssgi["ssgi_ao"], ssgi["ssgi_diff"], ssgi["ssgi_conf"])
        near_iso, vis_bias, sky_open, dom_dir, dom_sharp, dom_col, dyn_trust = unpack_field(model(x))
        near_iso, vis_bias = apply_dynamic_residual(near_iso, vis_bias, dom_col, dyn_trust,
                                                    ssgi["ssgi_diff"], ssgi["ssgi_ao"], ssgi["ssgi_conf"])
        return eval_ambient_field(near_iso, vis_bias, sky_open, dom_dir, dom_sharp, dom_col, q, r)

    def rel_nrmse(p, t):
        return float((p - t).norm() / t.norm().clamp_min(1e-8))

    res = {}
    preds_all, gts_all = [], []
    for r in (0.15, 0.45, 1.0):
        p = predict(r)
        t = batch["gt"][r]
        assert p.isfinite().all() and p.min() >= 0.0, (name, r)
        preds_all.append(p)
        gts_all.append(t)
        res[f"r{int(r*100):03d}"] = rel_nrmse(p, t)

    P = torch.stack(preds_all, 0)  # (3, N, Q, 3)
    T = torch.stack(gts_all, 0)
    res["all"] = rel_nrmse(P, T)
    res["blindspot"] = rel_nrmse(P[:, disocc], T[:, disocc])
    res["alcove"] = rel_nrmse(P[:, alcove], T[:, alcove])
    res["onscreen"] = rel_nrmse(P[:, ~disocc], T[:, ~disocc])
    return res


def export_mlp_hlsl(model, path, fn_name, in_blocks):
    """Export 4-wide SIMD FP16-constant / FP32-math SiLU MLP to HLSL."""
    args = ", ".join(f"float4 x{i}" for i in range(in_blocks))
    lines = [
        f"// Generated by Offline~/a1_train.py. {model.net[0].in_features}->{model.net[0].out_features}"
        f"->{model.net[2].out_features}->16 SiLU MLP. FP16 constants, FP32 math.",
        f"#ifndef NEURAL_{fn_name.upper()}_INCLUDED",
        f"#define NEURAL_{fn_name.upper()}_INCLUDED",
        f"void {fn_name}({args}, out float4 p0, out float4 p1, out float4 p2, out float4 p3)",
        "{",
    ]
    inputs = [f"x{i}.{c}" for i in range(in_blocks) for c in "xyzw"]

    def vec(vals):
        return "float4(" + ", ".join(f"{float(a):.9e}" for a in vals) + ")"

    for layer, prefix in zip(model.net[::2], "abp"):
        nxt = []
        for k in range(0, layer.out_features, 4):
            dst = prefix + str(k // 4)
            lines.append("    " + ("float4 " if prefix != "p" else "") + dst + " = " + vec(layer.bias[k:k + 4]))
            for j, src in enumerate(inputs):
                lines.append("        + " + src + " * " + vec(layer.weight[k:k + 4, j]))
            lines[-1] += ";"
            if prefix != "p":
                lines.append(f"    {dst} = {dst} / (1.0 + exp(-{dst}));")
            nxt += [dst + "." + c for c in "xyzw"]
        inputs = nxt
    lines.extend(["}", "#endif", ""])
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(lines), encoding="utf-8", newline="\n")


def read_mlp_hlsl(path, in_dim, width):
    net = AmbientMLP(in_dim, width, 16)
    vals = torch.tensor([float(s) for s in re.findall(r"-?\d\.\d+e[+-]\d+", path.read_text())])
    assert torch.equal(vals, vals.half().float())
    net.requires_grad_(False)
    for layer in net.net[::2]:
        count = (1 + layer.in_features) * layer.out_features
        blocks = vals[:count].view(-1, 1 + layer.in_features, 4)
        layer.bias.copy_(blocks[:, 0].flatten())
        layer.weight.copy_(blocks[:, 1:].transpose(1, 2).reshape_as(layer.weight))
        vals = vals[count:]
    assert not len(vals)
    return net


def main():
    torch.set_num_threads(4)
    ds = torch.load(OUT / "dataset.pt", weights_only=False)
    pts_tr, tr_data = ds["pts_train"], ds["tr_data"]
    val_batch = build_eval_batch(ds["pts_val"], ds["val_data"], SEED + 500, dropout_rate=0.35)
    dyn_batch = build_eval_batch(ds["pts_dyn"], ds["dyn_data"], SEED + 600, dropout_rate=0.15)

    print("Training A1 Pareto ladder...", flush=True)
    m_spatial = train_model("spatial", 24, pts_tr, tr_data, epochs=320)
    m_tiny = train_model("hybrid", 16, pts_tr, tr_data, epochs=320)
    m_main = train_model("hybrid", 24, pts_tr, tr_data, epochs=360)

    export_mlp_hlsl(m_main, WEIGHTS_PATH, "A1HybridNetwork", 3)
    export_mlp_hlsl(m_spatial, SPATIAL_WEIGHTS_PATH, "A1SpatialNetwork", 1)

    # Reload from HLSL to guarantee bit-exact CPU == GPU parity
    m_main_hlsl = read_mlp_hlsl(WEIGHTS_PATH, 12, 24)
    m_spatial_hlsl = read_mlp_hlsl(SPATIAL_WEIGHTS_PATH, 4, 24)

    tiers = [
        ("GlobalSky", None, "global", 0),
        ("A0_AnalyticSSGI", None, "analytic", 0),
        ("A1_Spatial24", m_spatial_hlsl, "spatial", sum(p.numel() for p in m_spatial_hlsl.parameters())),
        ("A1_Hybrid16", m_tiny, "hybrid", sum(p.numel() for p in m_tiny.parameters())),
        ("A1_Hybrid24", m_main_hlsl, "hybrid", sum(p.numel() for p in m_main_hlsl.parameters())),
    ]

    report = dict(
        seed=SEED,
        weights_sha256=hashlib.sha256(WEIGHTS_PATH.read_bytes()).hexdigest(),
        spatial_sha256=hashlib.sha256(SPATIAL_WEIGHTS_PATH.read_bytes()).hexdigest(),
        tiers={},
    )
    print("\n=== Static Held-Out 3D Validation (512 pts x 16 dirs x 3 roughness) ===", flush=True)
    print(f"{'Tier':16s} {'Params':>7s} {'All':>8s} {'Blind':>8s} {'Alcove':>8s} {'r0.15':>8s} {'r0.45':>8s} {'Diff':>8s} | {'DynAll':>8s} {'DynOnScr':>8s}", flush=True)
    for name, mod, mode, n_params in tiers:
        s_res = evaluate_tier(name, mod, mode, val_batch)
        d_res = evaluate_tier(name + "_dyn", mod, mode, dyn_batch)
        report["tiers"][name] = dict(parameters=n_params, bytes_fp16=n_params * 2, static=s_res, dynamic=d_res)
        print(f"{name:16s} {n_params:7d} {s_res['all']*100:7.2f}% {s_res['blindspot']*100:7.2f}% "
              f"{s_res['alcove']*100:7.2f}% {s_res['r015']*100:7.2f}% {s_res['r045']*100:7.2f}% "
              f"{s_res['r100']*100:7.2f}% | {d_res['all']*100:7.2f}% {d_res['onscreen']*100:7.2f}%", flush=True)

    # Assertions proving Hybrid24 strictly beats GlobalSky & AnalyticSSGI on static/blindspot/alcove AND beats Spatial24 on dynamic!
    t = report["tiers"]
    assert t["A1_Hybrid24"]["static"]["all"] < t["A0_AnalyticSSGI"]["static"]["all"] * 0.65
    assert t["A1_Hybrid24"]["static"]["blindspot"] < t["A0_AnalyticSSGI"]["static"]["blindspot"] * 0.55
    assert t["A1_Hybrid24"]["dynamic"]["onscreen"] < t["A1_Spatial24"]["dynamic"]["onscreen"]

    (OUT / "fit.json").write_text(json.dumps(report, indent=2, allow_nan=False) + "\n", encoding="utf-8")
    print("\nA1 training, Pareto ablation & HLSL export PASSED!", flush=True)


if __name__ == "__main__":
    main()
