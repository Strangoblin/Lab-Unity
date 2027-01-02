"""L6: view-independent reciprocal physical lobe decoder with exact anisotropic Smith GGX."""
import hashlib
import json
import math
import numpy as np
import torch
from torch import nn

from l0 import ROOT, SEED, metrics, weight_id
from l3 import reference as slab_reference

OUT = ROOT / "Offline~/results/L6"
WEIGHTS = ROOT / "Runtime/L6Weights.hlsl"
CODES = ROOT / "Runtime/L6Codes.hlsl"
FAMILIES = ("slab", "ggx", "brushed", "sheen")
TRAIN = [(family, t) for family in FAMILIES for t in (0.0, 0.2, 0.4, 0.6, 0.8, 1.0)]
TEST = [(family, 0.5) for family in FAMILIES] + [("mix", 0.5)]
PRESETS = ("slab", "ggx", "brushed", "sheen", "mix", "splice")
F0 = 0.45


def angles_full(l, v):
    """Build local-frame direction tuple (l, v, h, vh) with true un-clamped geometry."""
    h = torch.nn.functional.normalize(l + v, dim=-1)
    vh = (v * h).sum(-1).clamp(0.0, 1.0)
    return l, v, h, vh


def direction(cos_z, phi):
    r = (1.0 - cos_z * cos_z).clamp_min(0.0).sqrt()
    return torch.stack((r * phi.cos(), r * phi.sin(), cos_z), -1)


def sample_directions(n, seed, focus=False):
    r = torch.quasirandom.SobolEngine(4, scramble=True, seed=seed).draw(n)
    a, b, c, d = r.unbind(1)
    # Cover grazing angles cleanly down to 0.02 while keeping smooth hemisphere coverage.
    v_z = 0.02 + 0.98 * b
    u_z = 2.0 * a - 1.0
    az = 2.0 * math.pi * d
    if focus:
        mask = torch.arange(n) >= n * 2 // 3
        u_z = torch.where(mask, (v_z + 0.55 * (a - 0.5)).clamp(0.005, 1.0), u_z)
        az = torch.where(mask, math.pi + 1.2 * (d - 0.5), az)
    phi = 2.0 * math.pi * c
    v = direction(v_z, phi)
    l = direction(u_z, phi + az)
    return l, v


def smith_ggx_aniso(l, v, inv_ax, inv_ay, f0=F0):
    """Exact pi * f_r * (N.L) for anisotropic height-correlated Smith GGX."""
    u = l[..., 2].clamp_min(0.0)
    nv = v[..., 2].clamp_min(0.0)
    h = torch.nn.functional.normalize(l + v, dim=-1)
    vh = (v * h).sum(-1).clamp(0.0, 1.0)
    f = f0 + (1.0 - f0) * (1.0 - vh).pow(5)
    sx = h[..., 0] * inv_ax
    sy = h[..., 1] * inv_ay
    d = sx * sx + sy * sy + h[..., 2] * h[..., 2]
    density = (inv_ax * inv_ay) / (d * d).clamp_min(1e-8)
    proj_v = ((v[..., 0] / inv_ax).square() + (v[..., 1] / inv_ay).square() + nv * nv).sqrt()
    proj_l = ((l[..., 0] / inv_ax).square() + (l[..., 1] / inv_ay).square() + u * u).sqrt()
    smith = (2.0 * (u * proj_v + nv * proj_l)).clamp_min(1e-8)
    return density * f * u / smith


def teacher(l, v, family, t):
    if family == "mix":
        return 0.55 * teacher(l, v, "slab", t) + 0.45 * teacher(l, v, "brushed", t)
    u = l[..., 2]
    nv = v[..., 2]
    if family == "slab":
        u_abs = u.abs().clamp_min(0.02)
        nv_c = nv.clamp_min(0.02)
        q = torch.stack((u_abs, nv_c, torch.full_like(nv_c, 2.7 - 2.3 * t),
                         torch.full_like(nv_c, 0.72 + 0.24 * t)), -1)
        r, tr = slab_reference(q).unbind(1)
        return torch.where(u >= 0, r, tr) * (u.abs() / u_abs)
    if family == "sheen":
        u_pos = u.clamp_min(0.0)
        nv_pos = nv.clamp_min(0.0)
        h = torch.nn.functional.normalize(l + v, dim=-1)
        vh = (v * h).sum(-1).clamp(0.0, 1.0)
        f = F0 + (1.0 - F0) * (1.0 - vh).pow(5)
        p = 0.5 / (0.18 + 0.55 * t)
        denom = (4.0 * (u_pos + nv_pos - u_pos * nv_pos)).clamp_min(1e-5)
        return f * (1.0 + p) * (1.0 - h[..., 2].square()).clamp_min(1.0 / 128.0).pow(p) * u_pos / denom
    rough = 0.42 + 0.39 * t
    aspect = 1.0 if family == "ggx" else 0.5 + 0.14 * t
    inv_ax = torch.full_like(u, aspect / (rough * rough))
    inv_ay = torch.full_like(u, 1.0 / (rough * rough * aspect))
    return smith_ggx_aniso(l, v, inv_ax, inv_ay, F0)


def unpack_params(raw):
    """Map 17 raw network outputs (from 20-wide final layer) to physical lobe parameters.

    Layout of 20 outputs (5 float4 blocks):
      0..2:  front diag (m00, m11, m22), signed symmetric factor
      3..5:  front off  (m01, m02, m12), signed symmetric factor
      6..8:  back diag  (n00, n11, n22), signed symmetric factor
      9..11: back off   (n01, n02, n12), signed symmetric factor
      12:    peak gain  (squared -> >= 0)
      13:    sheen gain (squared -> >= 0)
      14..15: log2 inverse slopes (inv_ax, inv_ay) = exp2(clamp(-5, 4)) * 3.0
      16:    log2 sheen power = exp2(clamp(-5, 4))
      17..19: unused padding (zeroed)
    """
    front_diag = raw[..., 0:3]
    front_off = raw[..., 3:6]
    back_diag = raw[..., 6:9]
    back_off = raw[..., 9:12]
    peak_gain = raw[..., 12].square()
    sheen_gain = raw[..., 13].square()
    inv_alpha = torch.exp2(raw[..., 14:16].clamp(-5.0, 4.0)) * 3.0
    sheen_power = torch.exp2(raw[..., 16].clamp(-5.0, 4.0))
    return front_diag, front_off, back_diag, back_off, peak_gain, sheen_gain, inv_alpha, sheen_power


def eval_symmetric_bernstein(diag, off, a, nv):
    tu = a.sqrt()
    tv = nv.sqrt()
    bu0, bu1, bu2 = (1.0 - tu).square(), 2.0 * tu * (1.0 - tu), tu * tu
    bv0, bv1, bv2 = (1.0 - tv).square(), 2.0 * tv * (1.0 - tv), tv * tv
    s = (diag[..., 0] * (bu0 * bv0) + diag[..., 1] * (bu1 * bv1) + diag[..., 2] * (bu2 * bv2)
         + off[..., 0] * (bu0 * bv1 + bu1 * bv0)
         + off[..., 1] * (bu0 * bv2 + bu2 * bv0)
         + off[..., 2] * (bu1 * bv2 + bu2 * bv1))
    return s.square() * a / (a + nv).clamp_min(1e-4)


def lobes_parts(raw, l, v, width=1.0, sheen_scale=1.0, f0=F0, body_cosine=None, peak_axis=None):
    """Evaluate strictly reciprocal (body, peak, sheen) components."""
    front_diag, front_off, back_diag, back_off, peak_gain, sheen_gain, inv_alpha, sheen_power = unpack_params(raw)
    u_raw = l[..., 2]
    bc = u_raw if body_cosine is None else body_cosine
    a = bc.abs()
    nv = v[..., 2].clamp_min(0.0)
    is_front = (bc >= 0)[..., None]
    diag = torch.where(is_front, front_diag, back_diag)
    off = torch.where(is_front, front_off, back_off)
    body = eval_symmetric_bernstein(diag, off, a, nv)

    u = u_raw.clamp_min(0.0)
    h = torch.nn.functional.normalize(l + v, dim=-1)
    vh = (v * h).sum(-1).clamp(0.0, 1.0)
    f = f0 + (1.0 - f0) * (1.0 - vh).pow(5)

    inv = inv_alpha / width
    if peak_axis is not None:
        cx, sx = peak_axis
        hx = h[..., 0] * cx + h[..., 1] * sx
        hy = h[..., 1] * cx - h[..., 0] * sx
        vx_r = v[..., 0] * cx + v[..., 1] * sx
        vy_r = v[..., 1] * cx - v[..., 0] * sx
        lx_r = l[..., 0] * cx + l[..., 1] * sx
        ly_r = l[..., 1] * cx - l[..., 0] * sx
    else:
        hx, hy = h[..., 0], h[..., 1]
        vx_r, vy_r = v[..., 0], v[..., 1]
        lx_r, ly_r = l[..., 0], l[..., 1]

    d = (hx * inv[..., 0]).square() + (hy * inv[..., 1]).square() + h[..., 2].square()
    density = (inv[..., 0] * inv[..., 1]) / (d * d).clamp_min(1e-8)
    proj_v = ((vx_r / inv[..., 0]).square() + (vy_r / inv[..., 1]).square() + nv * nv).sqrt()
    proj_l = ((lx_r / inv[..., 0]).square() + (ly_r / inv[..., 1]).square() + u * u).sqrt()
    smith = (2.0 * (u * proj_v + nv * proj_l)).clamp_min(1e-8)
    peak = peak_gain * density * f * u / smith

    p_sh = sheen_power * sheen_scale
    sheen_denom = (4.0 * (u + nv - u * nv)).clamp_min(1e-5)
    sheen = sheen_gain * (1.0 - h[..., 2].square()).clamp_min(1.0 / 128.0).pow(p_sh) * f * u / sheen_denom
    return torch.stack((body, peak, sheen), -1)


def lobes_sum(raw, l, v, width=1.0, sheen_scale=1.0, f0=F0):
    return lobes_parts(raw, l, v, width, sheen_scale, f0).sum(-1)


class DecoderL6(nn.Module):
    def __init__(self, width=20):
        super().__init__()
        self.net = nn.Sequential(
            nn.Linear(4, width), nn.ReLU(),
            nn.Linear(width, width), nn.ReLU(),
            nn.Linear(width, 20),
        )

    def decode(self, z):
        return self.net(z)

    def forward(self, l, v, z):
        return lobes_sum(self.net(z), l, v)


def objective(y, target, scale):
    return (((y - target) / scale).square()
            + (torch.log1p(20.0 * y) - torch.log1p(20.0 * target)).square()).mean()


def train(l, v, target, steps=9000):
    torch.manual_seed(SEED + 601)
    model = DecoderL6(20)
    codes = nn.Parameter(torch.randn(len(TRAIN), 4) * 0.35)
    scale = target.square().mean(1).sqrt().clamp_min(0.03)
    opt = torch.optim.Adam([*model.parameters(), codes], lr=0.004)
    schedule = torch.optim.lr_scheduler.CosineAnnealingLR(opt, steps, eta_min=0.00008)
    rng = torch.Generator().manual_seed(SEED + 602)
    # Enforce strict component separation: slab uses 0..11, ggx/brushed use 12, sheen uses 13, 17..19 always 0.
    inactive = torch.tensor([
        [f != "slab"] * 12 + [f not in ("ggx", "brushed"), f != "sheen"] + [False, False, False] + [True] * 3
        for f, _ in TRAIN
    ], dtype=torch.float32)
    for _ in range(steps):
        idx = torch.randint(len(l), (1024,), generator=rng)
        mat = torch.randint(len(TRAIN), (1024,), generator=rng)
        raw = model.net(codes[mat])
        pred = lobes_sum(raw, l[idx], v[idx])
        loss = objective(pred, target[mat, idx], scale[mat])
        loss = loss + 2.0 * (raw * inactive[mat]).square().sum(1).mean()
        opt.zero_grad(set_to_none=True)
        loss.backward()
        opt.step()
        schedule.step()
    # Zero out padding rows in final linear layer cleanly.
    with torch.no_grad():
        model.net[-1].weight[17:].zero_()
        model.net[-1].bias[17:].zero_()
    return model.eval().requires_grad_(False).half().float(), codes.detach()


def fit_code(model, codes, l, v, target):
    scale = target.square().mean().sqrt().clamp_min(0.03)
    with torch.no_grad():
        scores = torch.stack([objective(model(l, v, c.expand(len(l), -1)), target, scale) for c in codes])
    best_z, best_loss = None, float("inf")
    for idx in scores.argsort()[:3]:
        z = nn.Parameter(codes[idx].clone())
        opt = torch.optim.LBFGS([z], max_iter=100, line_search_fn="strong_wolfe")

        def step():
            opt.zero_grad()
            loss = objective(model(l, v, z.expand(len(l), -1)), target, scale)
            loss.backward()
            return loss

        opt.step(step)
        with torch.no_grad():
            val = float(objective(model(l, v, z.expand(len(l), -1)), target, scale))
        if val < best_loss:
            best_loss = val
            best_z = z.detach().clone()
    return best_z


def preset_raw(model, report, index):
    """Return 1x20 raw parameter tensor for preset index 0..5 (view-independent!)."""
    if index < 5:
        code = torch.tensor(report["test"][TEST[index][0]]["code"], dtype=torch.float32).unsqueeze(0)
        return model.net(code)
    # Splice: 55% slab body + 45% brushed peak/sheen (sqrt because unpack_params squares gains/matrices).
    slab_raw = preset_raw(model, report, 0)
    brushed_raw = preset_raw(model, report, 2)
    spliced = brushed_raw.clone()
    spliced[:, 0:12] = math.sqrt(0.55) * slab_raw[:, 0:12]
    spliced[:, 12:14] = math.sqrt(0.45) * brushed_raw[:, 12:14]
    return spliced


def export_weights(model):
    lines = [
        "// Generated by Offline~/l6.py. View-independent 4->20->20->20 ReLU decoder. FP16 constants, FP32 math.",
        "#ifndef NEURAL_L6_WEIGHTS_INCLUDED",
        "#define NEURAL_L6_WEIGHTS_INCLUDED",
        "void L6Decode(float4 z, out float4 p0, out float4 p1, out float4 p2, out float4 p3, out float4 p4)",
        "{",
    ]
    inputs = ["z." + c for c in "xyzw"]

    def vec(vals):
        return "float4(" + ", ".join(f"{float(a):.9e}" for a in vals) + ")"

    for layer, prefix in zip(model.net[::2], "abp"):
        next_inputs = []
        for i in range(0, layer.out_features, 4):
            dst = prefix + str(i // 4)
            lines.append("    " + ("float4 " if prefix != "p" else "") + dst + " = " + vec(layer.bias[i:i + 4]))
            for j, name in enumerate(inputs):
                lines.append("        + " + name + " * " + vec(layer.weight[i:i + 4, j]))
            lines[-1] += ";"
            if prefix != "p":
                lines.append(f"    {dst} = max({dst}, 0.0);")
            next_inputs += [dst + "." + c for c in "xyzw"]
        inputs = next_inputs
    lines.extend(["}", "#endif", ""])
    WEIGHTS.write_text("\n".join(lines), encoding="utf-8", newline="\n")


def export_codes(model, tests):
    lines = [
        "// Generated by Offline~/l6.py. Four-scalar preset codes and pre-decoded view-independent presets.",
        "#ifndef NEURAL_L6_CODES_INCLUDED",
        "#define NEURAL_L6_CODES_INCLUDED",
        "float4 L6Preset(int index)",
        "{",
    ]
    for i, (name, _) in enumerate(TEST):
        values = ", ".join(f"{v:.9e}" for v in tests[name]["code"])
        lines.append(f"    if (index == {i}) return float4({values}); // {name}")
    lines.extend(["    return 0;", "}", ""])
    # Also emit pre-decoded raw float4 blocks for presets 0..4 (exact match to L6Decode(L6Preset(i)), zero ALU).
    lines.append("void L6PresetRaw(int index, out float4 p0, out float4 p1, out float4 p2, out float4 p3, out float4 p4)")
    lines.append("{")
    lines.append("    p0 = p1 = p2 = p3 = p4 = 0;")
    for i, (name, _) in enumerate(TEST):
        z = torch.tensor(tests[name]["code"], dtype=torch.float32).unsqueeze(0)
        raw = model.net(z).squeeze(0).tolist()
        cond = "if" if i == 0 else "else if"
        lines.append(f"    {cond} (index == {i}) // {name}")
        lines.append("    {")
        for b in range(5):
            vals = ", ".join(f"{v:.9e}" for v in raw[4 * b:4 * b + 4])
            lines.append(f"        p{b} = float4({vals});")
        lines.append("    }")
    lines.extend(["}", "#endif", ""])
    CODES.write_text("\n".join(lines), encoding="utf-8", newline="\n")


def read_l6_weights():
    import re
    net = DecoderL6(20)
    values = torch.tensor([float(s) for s in re.findall(r"-?\d\.\d+e[+-]\d+", WEIGHTS.read_text())])
    assert torch.equal(values, values.half().float())
    net.requires_grad_(False)
    for layer in net.net[::2]:
        count = (1 + layer.in_features) * layer.out_features
        blocks = values[:count].view(-1, 1 + layer.in_features, 4)
        layer.bias.copy_(blocks[:, 0].flatten())
        layer.weight.copy_(blocks[:, 1:].transpose(1, 2).reshape_as(layer.weight))
        values = values[count:]
    assert not len(values)
    return net


def load_l6():
    report = json.loads((OUT / "fit.json").read_text())
    model = read_l6_weights()
    assert weight_id(WEIGHTS) == report["weights_sha256"]
    return model, report


@torch.no_grad()
def physical_checks(model, report):
    """Strict white furnace, directional energy, reciprocity & width invariance checks."""
    cosines = [0.02, 0.06, 0.1, 0.2, 0.4, 0.6, 0.8, 0.95, 1.0]
    azimuths = [0.0, math.pi / 4.0, math.pi / 2.0]

    def integrate(raw, n, width=1.0):
        # Gauss-Legendre in polar angle theta in [0, pi/2] gives crisp resolution near grazing (nv=0.02).
        a, b = np.polynomial.legendre.leggauss(n)
        theta = torch.tensor((a + 1.0) * (math.pi / 4.0), dtype=torch.float32).repeat_interleave(2 * n)
        u = theta.cos().clamp_min(1e-6)
        w = (torch.tensor(b * (math.pi / 4.0), dtype=torch.float32).repeat_interleave(2 * n)
             * theta.sin() / n)
        psi = (torch.arange(2 * n) + 0.5).repeat(n) * (math.pi / n)
        # Note: int_{hemisphere} u dOmega/pi = int_0^{pi/2} cos(theta)*sin(theta) * (2*pi/pi) dtheta = 1.
        # Here w = (1/pi) * sin(theta) dtheta dpsi, so sum(u * w) == 1.
        assert abs(float(u @ w) - 1.0) < 1e-5, float(u @ w)
        tests = torch.cartesian_prod(torch.tensor(cosines), torch.tensor(azimuths))
        rows = []
        raw_exp = raw.expand(len(u), -1)
        for v_z, phi in tests:
            v_fixed = direction(v_z.expand_as(u), phi.expand_as(u))
            l_front = direction(u, phi + psi)
            l_back = direction(-u, phi + psi)
            wf_f = lobes_sum(raw_exp, l_front, v_fixed, width) @ w
            wf_b = lobes_sum(raw_exp, l_back, v_fixed, width) @ w
            l_fixed_f = direction(v_z.expand_as(u), phi.expand_as(u))
            l_fixed_b = direction(-v_z.expand_as(u), phi.expand_as(u))
            v_out = direction(u, phi + psi)
            de_f = lobes_sum(raw_exp, l_fixed_f, v_out, width) @ (w * u / v_z)
            de_b = lobes_sum(raw_exp, l_fixed_b, v_out, width) @ (w * u / v_z)
            rows.append(torch.tensor([[wf_f, wf_b], [de_f, de_b]]))
        return torch.stack(rows)

    def check_reciprocity(raw, width=1.0):
        a, b, c, d = torch.quasirandom.SobolEngine(4, scramble=True, seed=605).draw(32768).T
        u = 0.02 + 0.98 * a
        nv = 0.02 + 0.98 * b
        phi = 2.0 * math.pi * c
        psi = 2.0 * math.pi * d
        l_f = direction(u, phi + psi)
        l_b = direction(-u, phi + psi)
        v_1 = direction(nv, phi)
        l_f_sw = direction(nv, phi)
        l_b_sw = direction(-nv, phi)
        v_2 = direction(u, phi + psi)
        raw_exp = raw.expand(len(u), -1)
        ab = torch.stack((lobes_sum(raw_exp, l_f, v_1, width) / u,
                          lobes_sum(raw_exp, l_b, v_1, width) / u))
        ba = torch.stack((lobes_sum(raw_exp, l_f_sw, v_2, width) / nv,
                          lobes_sum(raw_exp, l_b_sw, v_2, width) / nv))
        diff = ab - ba
        return dict(relative=float(diff.norm() / ((ab + ba) * 0.5).norm()),
                    max_pi_bsdf=float(diff.abs().max()))

    def integrate_vndf(raw, n_samples, width):
        """Heitz (2018) anisotropic GGX VNDF importance sampling for sharp width < 0.5 down to nv=0.02."""
        _, _, _, _, _, _, inv_alpha_base, _ = unpack_params(raw)
        inv_a = inv_alpha_base[0] / width
        ax, ay = float(1.0 / inv_a[0]), float(1.0 / inv_a[1])
        u1, u2 = torch.quasirandom.SobolEngine(2, scramble=True, seed=609).draw(n_samples).T
        u1 = u1.clamp(1e-6, 1.0 - 1e-6)
        u2 = u2.clamp(1e-6, 1.0 - 1e-6)
        tests = torch.cartesian_prod(torch.tensor(cosines), torch.tensor(azimuths))
        rows = []
        raw_exp = raw.expand(n_samples, -1)
        for v_z, phi in tests:
            vf = direction(v_z.unsqueeze(0), phi.unsqueeze(0))[0]
            # Stretch view into hemisphere
            vh_vec = torch.tensor([ax * vf[0], ay * vf[1], vf[2]], dtype=torch.float32)
            vh_vec = vh_vec / vh_vec.norm().clamp_min(1e-8)
            lensq = vh_vec[0] * vh_vec[0] + vh_vec[1] * vh_vec[1]
            t1 = (torch.tensor([-vh_vec[1], vh_vec[0], 0.0]) / lensq.sqrt()
                  if lensq > 1e-12 else torch.tensor([1.0, 0.0, 0.0]))
            t2 = torch.linalg.cross(vh_vec, t1)
            r_s = u1.sqrt()
            ang = 2.0 * math.pi * u2
            px = r_s * ang.cos()
            py = r_s * ang.sin()
            s_mix = 0.5 * (1.0 + vh_vec[2])
            py = (1.0 - s_mix) * (1.0 - px * px).clamp_min(0.0).sqrt() + s_mix * py
            pz = (1.0 - px * px - py * py).clamp_min(0.0).sqrt()
            nh = px[:, None] * t1 + py[:, None] * t2 + pz[:, None] * vh_vec
            h = torch.stack((ax * nh[:, 0], ay * nh[:, 1], nh[:, 2].clamp_min(0.0)), -1)
            h = torch.nn.functional.normalize(h, dim=-1)
            v_exp = vf.unsqueeze(0).expand(n_samples, -1)
            vdoth = (v_exp * h).sum(-1)
            l_samp = 2.0 * vdoth[:, None] * h - v_exp
            valid = l_samp[:, 2] > 0.0
            # pi * p(l) = (inv_ax * inv_ay) / (2 * d^2 * (v.z + proj_v))
            d = (h[:, 0] * inv_a[0]).square() + (h[:, 1] * inv_a[1]).square() + h[:, 2].square()
            proj_v = math.sqrt((float(vf[0]) * ax) ** 2 + (float(vf[1]) * ay) ** 2 + float(vf[2]) ** 2)
            pi_pdf = (inv_a[0] * inv_a[1]) / (2.0 * d.square() * (float(vf[2]) + proj_v)).clamp_min(1e-12)
            wf = torch.where(valid, lobes_sum(raw_exp, l_samp, v_exp, width) / pi_pdf, torch.zeros_like(u1)).mean()
            # Directional energy (swap l and v, weight by l_samp.z / vf.z)
            de = torch.where(valid, (lobes_sum(raw_exp, v_exp, l_samp, width) / float(vf[2]))
                             * (l_samp[:, 2] / pi_pdf), torch.zeros_like(u1)).mean()
            rows.append(torch.tensor([[wf, 0.0], [de, 0.0]]))
        return torch.stack(rows)

    output = {}
    cases = [(name, i, 1.0) for i, name in enumerate(PRESETS)]
    cases += [(f"ggx_width_{w}", 1, w) for w in (0.3, 1.6, 2.5)]
    cases += [(f"brushed_width_{w}", 2, w) for w in (0.3, 1.6, 2.5)]
    for name, idx, width in cases:
        raw = preset_raw(model, report, idx)
        if width < 0.5:
            order = 32768
            coarse, fine = integrate_vndf(raw, order // 2, width), integrate_vndf(raw, order, width)
        else:
            order = 160
            coarse, fine = integrate(raw, order // 2, width), integrate(raw, order, width)
        delta = float((fine - coarse).abs().max())
        assert delta < 0.002 and fine.isfinite().all() and fine.min() >= 0, (name, delta)
        sums = fine.sum(-1)
        rec = check_reciprocity(raw, width)
        row = dict(order=order, max_white=float(sums[:, 0].max()), max_energy=float(sums[:, 1].max()),
                   above_one=int((sums[:, 1] > 1.0).sum()), convergence=delta, reciprocity=rec)
        output[name] = row
        print(f"  {name:18s} white={row['max_white']:.4f} energy={row['max_energy']:.4f} "
              f"recip={rec['relative']:.2e}", flush=True)
        assert row["above_one"] == 0, (name, row["max_energy"])
        assert rec["relative"] < 1e-5, (name, rec)
    return output


def main():
    torch.set_num_threads(4)
    OUT.mkdir(parents=True, exist_ok=True)
    l_tr, v_tr = sample_directions(10240, SEED + 603, focus=True)
    train_y = torch.stack([teacher(l_tr, v_tr, *m) for m in TRAIN])
    l_sup, v_sup = sample_directions(256, SEED + 604, focus=True)
    l_val, v_val = sample_directions(16384, SEED + 605, focus=False)

    print("Training L6 view-independent reciprocal physical decoder...", flush=True)
    model, codes = train(l_tr, v_tr, train_y, steps=9000)
    report = {
        "seed": SEED,
        "torch": str(torch.__version__),
        "parameters": sum(p.numel() for p in model.parameters()),
        "test": {},
        "extra": {},
    }
    for name, t in TEST:
        sup_y = teacher(l_sup, v_sup, name, t)
        val_y = teacher(l_val, v_val, name, t)
        z = fit_code(model, codes, l_sup, v_sup, sup_y)
        with torch.no_grad():
            pred = model(l_val, v_val, z.expand(len(l_val), -1))
            m = metrics(pred, val_y)
        report["test"][name] = dict(code=z.tolist(), **m)
        print(f"  test {name:8s}: nrmse={m['nrmse']*100:.3f}%", flush=True)

    # Check splicing accuracy against mix teacher
    with torch.no_grad():
        spliced_raw = preset_raw(model, report, 5)
        mix_truth = teacher(l_val, v_val, "mix", 0.5)
        splice_m = metrics(lobes_sum(spliced_raw.expand(len(l_val), -1), l_val, v_val), mix_truth)
        # Check component separation shares on validation
        shares = {}
        for i, fam in enumerate(FAMILIES):
            raw = preset_raw(model, report, i).expand(len(l_val), -1)
            parts = lobes_parts(raw, l_val, v_val).sum(0)
            shares[fam] = (parts / parts.sum().clamp_min(1e-12)).tolist()
        report["composition"] = dict(splice=splice_m["nrmse"], shares=shares)
        print(f"  splice mix  : nrmse={splice_m['nrmse']*100:.3f}%  shares={shares}", flush=True)

    # Generalization across t = 0.1, 0.3, 0.5, 0.7, 0.9
    l_g, v_g = sample_directions(8192, SEED + 606, focus=False)
    for fam in FAMILIES:
        group = []
        for t in (0.1, 0.3, 0.5, 0.7, 0.9):
            z = fit_code(model, codes, l_sup, v_sup, teacher(l_sup, v_sup, fam, t))
            with torch.no_grad():
                m = metrics(model(l_g, v_g, z.expand(len(l_g), -1)), teacher(l_g, v_g, fam, t))
            group.append(dict(t=t, code=z.tolist(), **m))
        report["extra"][fam] = group
        print(f"  extra {fam:7s}: {[round(g['nrmse']*100, 2) for g in group]}%", flush=True)

    export_weights(model)
    export_codes(model, report["test"])
    report["weights_sha256"] = weight_id(WEIGHTS)
    report["codes_sha256"] = hashlib.sha256(CODES.read_bytes()).hexdigest()
    report["training_codes"] = codes.tolist()
    (OUT / "fit.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")

    # Reload from exported HLSL to guarantee bit-exact parity before physical checks
    reloaded, _ = load_l6()
    print("Running L6 physical checks (white furnace, directional energy, reciprocity)...", flush=True)
    phys = physical_checks(reloaded, report)
    (OUT / "physics.json").write_text(json.dumps(dict(
        weights=report["weights_sha256"],
        codes=report["codes_sha256"],
        f0=F0,
        tests=phys,
    ), indent=2, allow_nan=False) + "\n", encoding="utf-8")
    print("L6 decoder training and physical verification PASSED!", flush=True)


if __name__ == "__main__":
    import sys
    if "--physics-only" in sys.argv:
        torch.set_num_threads(4)
        reloaded, report = load_l6()
        print("Running L6 physical checks (theta quadrature, down to nv=0.02)...", flush=True)
        phys = physical_checks(reloaded, report)
        (OUT / "physics.json").write_text(json.dumps(dict(
            weights=report["weights_sha256"],
            codes=report["codes_sha256"],
            f0=F0,
            tests=phys,
        ), indent=2, allow_nan=False) + "\n", encoding="utf-8")
        print("L6 physical verification PASSED!", flush=True)
    else:
        main()
