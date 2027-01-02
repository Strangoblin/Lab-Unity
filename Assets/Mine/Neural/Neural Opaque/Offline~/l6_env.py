"""L6.2: Preintegrate the L6 Smith-GGX & reciprocal sheen kernels into environment moments and bake 320 KiB cache."""
import hashlib
import json
import math
import re
from functools import lru_cache

import numpy as np
import torch
from torch import nn

from l0 import ROOT, SEED, weight_id
from l6 import F0, OUT, PRESETS, direction, load_l6, preset_raw, unpack_params

ENV_WEIGHTS = ROOT / "Runtime/L6EnvWeights.hlsl"
GPU = OUT / "gpu"
SIZE = (64, 32)
NV_MIN = 0.02


@lru_cache(None)
def grid(n):
    # Three strips in tangent x. Solid angle = dx d(theta) about the tangent.
    a, w = (torch.tensor(x, dtype=torch.float32) for x in np.polynomial.legendre.leggauss(n))
    x = ((a[None, :] + torch.tensor([[-2.0], [0.0], [2.0]])) / 3.0).flatten().repeat_interleave(3 * n)
    theta = ((torch.arange(3 * n) + 0.5) * math.pi / (3 * n)).repeat(3 * n)
    r = (1.0 - x * x).clamp_min(0.0).sqrt()
    return torch.stack((x, r * theta.cos(), r * theta.sin()), 1), w.repeat(3).repeat_interleave(3 * n) / (9.0 * n)


def kernel_l6(v, inv_alpha, sheen_power, l):
    """Exact L6 unit-gain anisotropic height-correlated Smith GGX and reciprocal sheen kernels (including N.L)."""
    ax_inv = inv_alpha[:, 0:1]  # (B, 1)
    ay_inv = inv_alpha[:, 1:2]
    power = sheen_power[:, None]
    vx = v[:, 0:1]
    vy = v[:, 1:2]
    nv = v[:, 2:3]
    lx, ly, u = l.T  # (M,)

    hx = vx + lx
    hy = vy + ly
    hz = nv + u
    h_len2 = (hx * hx + hy * hy + hz * hz).clamp_min(1e-12)
    h_len = h_len2.sqrt()
    vh = (0.5 * h_len).clamp(0.0, 1.0)
    f = F0 + (1.0 - F0) * (1.0 - vh).pow(5)

    # Anisotropic height-correlated Smith GGX (pi * f_r * u, unit gain)
    d = (hx * hx * (ax_inv * ax_inv) + hy * hy * (ay_inv * ay_inv) + hz * hz) / h_len2
    density = (ax_inv * ay_inv) / (d * d).clamp_min(1e-8)
    proj_v = ((vx / ax_inv).square() + (vy / ay_inv).square() + nv * nv).sqrt()
    proj_l = ((lx / ax_inv).square() + (ly / ay_inv).square() + u * u).sqrt()
    smith = (2.0 * (u * proj_v + nv * proj_l)).clamp_min(1e-8)
    peak = density * f * u / smith

    # Reciprocal sheen (pi * f_r * u, unit gain)
    sin2_h = ((hx * hx + hy * hy) / h_len2).clamp_min(1.0 / 128.0)
    sheen_denom = (4.0 * (u + nv - u * nv)).clamp_min(1e-5)
    sheen = f * sin2_h.pow(power) * u / sheen_denom
    return peak, sheen


@torch.no_grad()
def targets(v, inv_alpha, sheen_power, n=32):
    l, w = grid(n)
    basis = torch.cat((torch.ones_like(w[:, None]), l), 1) * w[:, None]
    groups = []
    for view, inv_a, sp in zip(v.split(64), inv_alpha.split(64), sheen_power.split(64)):
        peak, sheen = kernel_l6(view, inv_a, sp, l)
        strips = [k @ b for k, b in zip(peak.chunk(3, 1), basis.chunk(3))]
        p = torch.stack(strips, 1)  # (B, 3, 4)
        h = (sheen @ basis)[:, None]  # (B, 1, 4)
        groups.append(torch.cat((p, h), 1))
    y = torch.cat(groups)
    # Normalize mean vectors by strip energy; floor log2 energy at -14 (~6e-5) so empty strips never hijack MSE.
    raw_e = y[:, :, :1].clamp_min(1e-12)
    y[:, :, 1:] = y[:, :, 1:] / raw_e
    y[:, :, 0] = raw_e.squeeze(-1).clamp_min(2.0 ** -14).log2()
    return y


def features(v, inv_alpha, sheen_power):
    ia = inv_alpha.log2()
    sp = sheen_power.log2()
    vx, vy, nv = v.unbind(1)
    peak_x = torch.stack(((ia[:, 0] - 1.0) * 0.5, (ia[:, 1] - 2.0) * 0.5,
                          2.0 * vx.abs() - 1.0, 2.0 * vy.abs() - 1.0, 2.0 * nv - 1.0), 1)
    sheen_x = torch.stack((sp / 3.0, 2.0 * nv - 1.0), 1)
    return peak_x, sheen_x


def make_model(is_peak):
    i, h, o = (5, 32, 12) if is_peak else (2, 12, 4)
    return nn.Sequential(nn.Linear(i, h), nn.SiLU(), nn.Linear(h, h), nn.SiLU(), nn.Linear(h, o))


def train_env(is_peak, x, y, epochs=360):
    net = make_model(is_peak)
    opt = torch.optim.Adam(net.parameters(), lr=0.004)
    rate = torch.optim.lr_scheduler.CosineAnnealingLR(opt, epochs, eta_min=0.00005)
    weights = torch.tensor([1.0, 5.0, 5.0, 5.0])
    for _ in range(epochs):
        for idx in torch.randperm(len(x)).split(512):
            pred = net(x[idx]).reshape_as(y[idx])
            truth = y[idx]
            if is_peak:
                e_t = truth[..., 0].exp2()
                e_p = pred[..., 0].clamp(-16.0, 4.0).exp2()
                total_t = e_t.sum(1).clamp_min(1e-5)
                total_p = e_p.sum(1).clamp_min(1e-5)
                share = (e_t / total_t[:, None]).clamp_min(0.05)
                loss_e = (share * (pred[..., 0] - truth[..., 0]).square()).mean()
                loss_dir = (share[..., None] * (pred[..., 1:] - truth[..., 1:]).square()).mean()
                # Log-total-energy loss is strictly smooth (no init explosion) and exact relative error near convergence
                loss_tot = (total_p.log2() - total_t.log2()).square().mean()
                loss = loss_e + 5.0 * loss_dir + 10.0 * loss_tot
            else:
                loss = ((pred - truth) * weights).square().mean()
            opt.zero_grad()
            loss.backward()
            opt.step()
        rate.step()
    return net.eval().requires_grad_(False).half().float()


def export_env(nets):
    lines = [
        "// Generated by Offline~/l6_env.py. L6 Smith-GGX & reciprocal sheen environment moments. FP16 constants, FP32 math.",
        "#ifndef NEURAL_L6_ENV_WEIGHTS_INCLUDED",
        "#define NEURAL_L6_ENV_WEIGHTS_INCLUDED",
    ]

    def vec(vals):
        return "float4(" + ", ".join(f"{float(a):.9e}" for a in vals) + ")"

    for i, net in enumerate(nets):
        if i == 0:
            sig = "void EnvPeakL6(float2 shapeCode, float3 viewAbs, out float4 p0, out float4 p1, out float4 p2)"
            inputs = ["shapeCode.x", "shapeCode.y", "viewAbs.x", "viewAbs.y", "viewAbs.z"]
        else:
            sig = "void EnvSheenL6(float2 v, out float4 p0)"
            inputs = ["v.x", "v.y"]
        lines.extend([sig, "{"])
        for layer, prefix in zip(net[::2], "abp"):
            nxt = []
            for k in range(0, layer.out_features, 4):
                name = prefix + str(k // 4)
                lines.append("    " + ("float4 " if prefix != "p" else "") + name + " = " + vec(layer.bias[k:k + 4]))
                for j, src in enumerate(inputs):
                    lines.append("        + " + src + " * " + vec(layer.weight[k:k + 4, j]))
                lines[-1] += ";"
                if prefix != "p":
                    lines.append(f"    {name} = {name}/(1.0+exp(-{name}));")
                nxt += [name + "." + c for c in "xyzw"]
            inputs = nxt
        lines.append("}")
    lines.extend(["#endif", ""])
    ENV_WEIGHTS.write_text("\n".join(lines), encoding="utf-8", newline="\n")


def read_env_weights():
    nets = [make_model(True), make_model(False)]
    values = torch.tensor([float(s) for s in re.findall(r"-?\d\.\d+e[+-]\d+", ENV_WEIGHTS.read_text())])
    assert torch.equal(values, values.half().float())
    for net in nets:
        net.requires_grad_(False)
        for layer in net[::2]:
            count = (1 + layer.in_features) * layer.out_features
            blocks = values[:count].view(-1, 1 + layer.in_features, 4)
            layer.bias.copy_(blocks[:, 0].flatten())
            layer.weight.copy_(blocks[:, 1:].transpose(1, 2).reshape_as(layer.weight))
            values = values[count:]
    assert not len(values)
    return nets


@torch.no_grad()
def bake_moments(model, report, nets):
    nx, ny = SIZE
    phi, theta = torch.meshgrid(
        torch.linspace(0.0, math.pi / 2.0, ny),
        torch.linspace(0.0, math.acos(NV_MIN), nx),
        indexing="ij",
    )
    nv = theta.flatten().cos().clamp(NV_MIN, 1.0)
    view = direction(nv, phi.flatten())
    peak_net, sheen_net = nets
    tiles = []
    for i in range(5):
        raw = preset_raw(model, report, i).expand(len(nv), -1)
        _, _, _, _, _, _, inv_alpha, sheen_power = unpack_params(raw)
        px, sx = features(view, inv_alpha, sheen_power)
        tiles.append(torch.cat((peak_net(px), sheen_net(sx)), 1).reshape(ny, nx, 4, 4).permute(2, 0, 1, 3))
    cache = torch.stack(tiles).contiguous().half()
    assert cache.isfinite().all()
    return cache.numpy().astype("<f2").tobytes()


@torch.no_grad()
def verify_white_sky_consistency(model, report, nets):
    """Compare L6 EnvPeak/EnvSheen + analytic BodyMoments in a uniform white sky against exact quadrature."""
    peak_net, sheen_net = nets
    cosines = torch.tensor([0.04, 0.1, 0.25, 0.5, 0.75, 0.95, 1.0])
    phis = torch.tensor([0.0, math.pi / 4.0, math.pi / 2.0])
    grid_vp = torch.cartesian_prod(cosines, phis)
    nv = grid_vp[:, 0]
    phi = grid_vp[:, 1]
    view = direction(nv, phi)

    # Exact 4-point Gauss-Legendre BodyMoments matching runtime HLSL
    u4 = torch.tensor([0.06943184, 0.33000948, 0.66999052, 0.93056816])
    w4 = torch.tensor([0.34785485, 0.65214515, 0.65214515, 0.34785485])

    def body_white_sky(diag, off, nv_vec):
        tv = nv_vec.sqrt()
        bv0, bv1, bv2 = (1.0 - tv).square(), 2.0 * tv * (1.0 - tv), tv * tv
        r0 = diag[:, 0] * bv0 + off[:, 0] * bv1 + off[:, 1] * bv2
        r1 = off[:, 0] * bv0 + diag[:, 1] * bv1 + off[:, 2] * bv2
        r2 = off[:, 1] * bv0 + off[:, 2] * bv1 + diag[:, 2] * bv2
        tu = u4.sqrt()[None, :]
        bu0, bu1, bu2 = (1.0 - tu).square(), 2.0 * tu * (1.0 - tu), tu * tu
        s = r0[:, None] * bu0 + r1[:, None] * bu1 + r2[:, None] * bu2
        resp = s.square() * u4[None, :] / (u4[None, :] + nv_vec[:, None]).clamp_min(1e-4)
        return (resp * w4[None, :]).sum(1)

    summary = {}
    for idx, name in enumerate(PRESETS):
        raw = preset_raw(model, report, idx).expand(len(nv), -1)
        fd, fo, bd, bo, pg, sg, inv_alpha, sp = unpack_params(raw)
        # Exact ground-truth targets (n=40 quadrature)
        truth_y = targets(view, inv_alpha, sp, n=40)
        truth_peak = pg * truth_y[:, :3, 0].exp2().sum(1)
        truth_sheen = sg * truth_y[:, 3, 0].exp2()

        px, sx = features(view, inv_alpha, sp)
        pred_p = peak_net(px).reshape(-1, 3, 4)
        pred_s = sheen_net(sx)
        ibl_peak = pg * pred_p[..., 0].clamp(-24, 8).exp2().sum(1)
        ibl_sheen = sg * pred_s[:, 0].clamp(-24, 8).exp2()
        ibl_body = body_white_sky(fd, fo, nv) + body_white_sky(bd, bo, nv)

        # High-order direct body white-sky reference (64-pt GL on [0,1]; hemisphere dOmega/pi = 2 du, sum(b64)=2)
        a64, b64 = (torch.tensor(t, dtype=torch.float32) for t in np.polynomial.legendre.leggauss(64))
        u64 = (a64 + 1.0) * 0.5
        w64 = b64
        def body_exact(diag, off):
            tv = nv.sqrt()
            bv0, bv1, bv2 = (1.0 - tv).square(), 2.0 * tv * (1.0 - tv), tv * tv
            r0 = diag[:, 0] * bv0 + off[:, 0] * bv1 + off[:, 1] * bv2
            r1 = off[:, 0] * bv0 + diag[:, 1] * bv1 + off[:, 2] * bv2
            r2 = off[:, 1] * bv0 + off[:, 2] * bv1 + diag[:, 2] * bv2
            tu = u64.sqrt()[None, :]
            bu0, bu1, bu2 = (1.0 - tu).square(), 2.0 * tu * (1.0 - tu), tu * tu
            s = r0[:, None] * bu0 + r1[:, None] * bu1 + r2[:, None] * bu2
            resp = s.square() * u64[None, :] / (u64[None, :] + nv[:, None]).clamp_min(1e-4)
            return (resp * w64[None, :]).sum(1)

        truth_body = body_exact(fd, fo) + body_exact(bd, bo)
        total_truth = truth_body + truth_peak + truth_sheen
        total_ibl = ibl_body + ibl_peak + ibl_sheen
        nrmse = float((total_ibl - total_truth).norm() / total_truth.norm())
        max_abs = float((total_ibl - total_truth).abs().max())
        summary[name] = dict(white_sky_nrmse=nrmse, max_abs_diff=max_abs,
                             max_ibl_white=float(total_ibl.max()), max_truth_white=float(total_truth.max()))
        print(f"  white-sky {name:8s}: nrmse={nrmse*100:.3f}%  max_diff={max_abs:.5f}  max_ibl={total_ibl.max():.4f}", flush=True)
        assert nrmse < 0.015 and float(total_ibl.max()) <= 1.0, (name, summary[name])
    return summary


def main():
    torch.set_num_threads(4)
    torch.manual_seed(SEED + 620)
    GPU.mkdir(parents=True, exist_ok=True)
    model, report = load_l6()

    r = torch.quasirandom.SobolEngine(6, scramble=True, seed=SEED + 621).draw(32768)
    nv = NV_MIN + (1.0 - NV_MIN) * r[:, 0]
    phi = (math.pi / 2.0) * r[:, 1]
    v = direction(nv, phi)

    # Sample active specular preset shapes (GGX, Brushed, Mix) + width [0.3, 2.5], plus mild coverage for Slab/Sheen
    preset_ids = torch.tensor([1, 2, 1, 2, 4, 1, 2, 1, 2, 0, 3])[torch.arange(len(v)) % 11]
    preset_table = torch.cat([preset_raw(model, report, i) for i in range(5)], 0)
    raw = preset_table[preset_ids]
    _, _, _, _, _, _, inv_alpha, sheen_power = unpack_params(raw)
    width_scale = 0.3 * (2.5 / 0.3) ** r[:, 2:3]
    inv_alpha = inv_alpha / width_scale
    # Keep 25% of samples strictly on unedited preset widths (width=1) for crisp preset accuracy
    inv_alpha[::4] = unpack_params(raw[::4])[6]
    inv_alpha = (inv_alpha * ((r[:, 3:5] - 0.5) * 0.12).exp2()).clamp(0.15, 24.0)
    sheen_power = (8.0 * r[:, 5] - 5.0).exp2()

    print("Integrating L6 Smith-GGX & sheen environment moments (32,768 samples)...", flush=True)
    y = targets(v, inv_alpha, sheen_power, n=36)
    px, sx = features(v, inv_alpha, sheen_power)

    print("Training EnvPeakL6 (5->32->32->12 SiLU)...", flush=True)
    peak_net = train_env(True, px, y[:, :3], epochs=360)
    print("Training EnvSheenL6 (2->12->12->4 SiLU)...", flush=True)
    h = y[:, 3:].clone()
    h[:, 0, 1] = y[:, 3, 1] * phi.cos() + y[:, 3, 2] * phi.sin()
    h[:, 0, 2] = 0.0
    sheen_net = train_env(False, sx, h, epochs=360)

    export_env([peak_net, sheen_net])
    nets = read_env_weights()

    # Check held-out moment prediction accuracy
    r_val = torch.quasirandom.SobolEngine(6, scramble=True, seed=SEED + 622).draw(2048)
    nv_v = NV_MIN + (1.0 - NV_MIN) * r_val[:, 0]
    phi_v = (math.pi / 2.0) * r_val[:, 1]
    v_v = direction(nv_v, phi_v)
    p_id_v = torch.tensor([1, 2, 3, 1, 2, 4])[torch.arange(len(v_v)) % 6]
    raw_v = preset_table[p_id_v]
    _, _, _, _, _, _, ia_v, _ = unpack_params(raw_v)
    ia_v = ia_v / (0.3 * (2.5 / 0.3) ** r_val[:, 2:3])
    sp_v = (8.0 * r_val[:, 5] - 5.0).exp2()
    y_val = targets(v_v, ia_v, sp_v, n=32)
    px_v, sx_v = features(v_v, ia_v, sp_v)
    with torch.no_grad():
        pp = nets[0](px_v).reshape(-1, 3, 4)
        ps = nets[1](sx_v)
        peak_e_nrmse = float((pp[..., 0].exp2().sum(1) - y_val[:, :3, 0].exp2().sum(1)).norm()
                             / y_val[:, :3, 0].exp2().sum(1).norm())
        sheen_e_nrmse = float((ps[:, 0].exp2() - y_val[:, 3, 0].exp2()).norm() / y_val[:, 3, 0].exp2().norm())
    print(f"Held-out env energy NRMSE: peak={peak_e_nrmse*100:.3f}%  sheen={sheen_e_nrmse*100:.3f}%", flush=True)

    white_summary = verify_white_sky_consistency(model, report, nets)

    raw_cache = bake_moments(model, report, nets)
    (GPU / "moments_l6.rgba16").write_bytes(raw_cache)
    env_report = dict(
        weights=report["weights_sha256"],
        environment=weight_id(ENV_WEIGHTS),
        cache_sha256=hashlib.sha256(raw_cache).hexdigest(),
        cache_bytes=len(raw_cache),
        nv_min=NV_MIN,
        heldout_peak_energy_nrmse=peak_e_nrmse,
        heldout_sheen_energy_nrmse=sheen_e_nrmse,
        white_sky_consistency=white_summary,
    )
    (OUT / "env.json").write_text(json.dumps(env_report, indent=2, allow_nan=False) + "\n", encoding="utf-8")
    print("L6 environment moments & 320 KiB cache PASSED!", flush=True)


if __name__ == "__main__":
    main()
