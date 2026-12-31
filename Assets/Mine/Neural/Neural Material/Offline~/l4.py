"""Shared directional response: direct, learned basis and explicit lobe decoders."""
import json
import math
import torch
from torch import nn
from l0 import ROOT, SEED, metrics, weight_id
from l3 import reference

OUT = ROOT / "Offline~/results/L4"
WEIGHTS = ROOT / "Runtime/L4Weights.hlsl"
FAMILIES = ("slab", "ggx", "brushed", "sheen")
# Single-channel transport. Tint is a separable multiplier for every method.
TRAIN = [(family, t) for family in FAMILIES for t in (0., .2, .4, .6, .8, 1.)]
TEST = [(family, .5) for family in FAMILIES] + [("mix", .5)]
METHODS = ("direct", "basis", "lobes")


def angles(u, v, phi, psi):
    """Local frame. phi is view azimuth, psi is light azimuth relative to view."""
    sv, sl = (1-v*v).relu().sqrt(), (1-u*u).relu().sqrt()
    hx = phi.cos()*sv + (psi+phi).cos()*sl
    hy = phi.sin()*sv + (psi+phi).sin()*sl
    hz = v+u
    length = (hx*hx+hy*hy+hz*hz).sqrt().clamp_min(1e-6)
    return torch.stack((u, v, hx/length, hy/length, hz/length, .5*length), -1)


def sample(n, seed, focus=False):
    r = torch.quasirandom.SobolEngine(4, scramble=True, seed=seed).draw(n)
    a, b, c, d = r.unbind(1)
    v, u, az = .06+.94*b, 2*a-1, 2*math.pi*d
    if focus:
        # Add directions near the mirror peak. Test separately on uniform angles.
        mask = torch.arange(n) >= n*2//3
        u = torch.where(mask, (v+.55*(a-.5)).clamp(.001, 1.), u)
        az = torch.where(mask, math.pi+1.2*(d-.5), az)
    return angles(u, v, 2*math.pi*c, az)


def teacher(x, family, t):
    u, v, hx, hy, hz, vh = x.unbind(-1)
    if family == "mix":
        return .55*teacher(x, "slab", t)+.45*teacher(x, "brushed", t)
    if family == "slab":
        q = torch.stack((u.abs().clamp_min(.06), v, torch.full_like(v, 2.7-2.3*t),
                         torch.full_like(v, .72+.24*t)), -1)
        r, tr = reference(q).unbind(1)
        return torch.where(u >= 0, r, tr)*u.abs()/q[:, 0]
    # Unit Lambert convention. Schlick F0=.45, Schlick-Smith or Neubelt masking.
    u = u.relu()
    f = .45+.55*(1-vh).clamp(0, 1)**5
    if family == "sheen":
        p = .5/(.18+.55*t)
        return f*(1+p)*(1-hz.square()).clamp_min(1/128)**p * u/(4*(u+v-u*v))
    rough = .42+.39*t
    aspect = 1. if family == "ggx" else .5+.14*t
    ax, ay = rough**2/aspect, rough**2*aspect
    k = (rough+1)**2/8
    d = (hx/ax)**2+(hy/ay)**2+hz**2
    return f*u/(4*ax*ay*d.square()*(u+(1-u)*k)*(v+(1-v)*k))


def directional(x):
    u, v, hx, hy, hz, vh = x.unbind(-1)
    return torch.stack((u, u.abs(), v, hx.abs(), hy.abs(), hz, vh,
                        (u >= 0).float()), -1)


def mlp(inputs, width, outputs):
    return nn.Sequential(nn.Linear(inputs, width), nn.ReLU(), nn.Linear(width, width),
                         nn.ReLU(), nn.Linear(width, outputs))


def lobes(raw, x, width=1., sheen_scale=1.):
    """The 12 outputs depend on code and view only. No material-class switches."""
    u, v, hx, hy, hz, vh = x.unbind(-1)
    a = u.abs()
    # Two quadratic Bernstein curves, evaluated in sqrt cosine.
    t = a.sqrt()
    coeff = torch.where((u >= 0)[..., None], raw[..., :3], raw[..., 3:6])
    b = coeff[..., 0]*(1-t)**2+coeff[..., 1]*2*t*(1-t)+coeff[..., 2]*t*t
    body = b.square()*a/(a.clamp_min(.06)+v)
    sx, sy, mask, power = torch.exp2(raw[..., 8:12].clamp(-5, 4)).unbind(-1)
    d = (hx*3*sx/width)**2 + (hy*3*sy/width)**2 + hz**2
    u = u.relu()
    peak = raw[..., 6].square()/((u+(1-u)*.3*mask)*d.square().clamp_min(1e-7))
    fuzz = raw[..., 7].square()*(1-hz.square()).clamp_min(1/128)**(power*sheen_scale)/(u+v-u*v)
    return body + u*(.45+.55*(1-vh).clamp(0, 1)**5)*(peak+fuzz)


class Decoder(nn.Module):
    def __init__(self, method):
        super().__init__()
        self.method = method
        if method == "direct":
            self.net = mlp(12, 20, 1)
        elif method == "basis":
            self.net = mlp(8, 16, 16)
            self.coeffs = nn.Sequential(nn.Linear(4, 12), nn.ReLU(), nn.Linear(12, 16))
        else:
            self.net = mlp(5, 20, 12)

    def forward(self, x, z):
        if self.method == "lobes":
            raw = self.net(torch.cat((z, 2*x[..., 1:2]-1), -1))
            return lobes(raw, x)
        d = directional(x)
        if self.method == "direct":
            out = self.net(torch.cat((z, d), -1)).squeeze(-1)
        else:
            out = (self.net(d)*self.coeffs(z)).sum(-1)
        return out.square()


def objective(y, target, scale):
    return (((y-target)/scale).square() + (torch.log1p(20*y)-torch.log1p(20*target)).square()).mean()


def train(method, x, target, steps=7500, separate=False):
    torch.manual_seed(SEED+51)
    model = Decoder(method)
    codes = nn.Parameter(torch.randn(len(TRAIN), 4)*.35)
    scale = target.square().mean(1).sqrt().clamp_min(.03)
    opt = torch.optim.Adam([*model.parameters(), codes], lr=.004)
    schedule = torch.optim.lr_scheduler.CosineAnnealingLR(opt, steps, eta_min=.0001)
    rng = torch.Generator().manual_seed(SEED+52)
    inactive = torch.tensor([[f != "slab"]*6+[f not in ("ggx","brushed"), f != "sheen"]
                             for f,_ in TRAIN])
    for _ in range(steps):
        idx = torch.randint(len(x), (1024,), generator=rng)
        mat = torch.randint(len(TRAIN), (1024,), generator=rng)
        if separate:
            raw = model.net(torch.cat((codes[mat], 2*x[idx, 1:2]-1), -1))
            pred = lobes(raw, x[idx])
        else:
            pred = model(x[idx], codes[mat])
        loss = objective(pred, target[mat, idx], scale[mat])
        if separate:
            loss = loss + (raw[:, :8]*inactive[mat]).square().sum(1).mean()
        opt.zero_grad(set_to_none=True)
        loss.backward()
        opt.step()
        schedule.step()
    return model.eval().requires_grad_(False).half().float(), codes.detach()


def fit(model, codes, x, target):
    """Select by response, then fit only four scalars. No family labels."""
    scale = target.square().mean().sqrt().clamp_min(.03)
    scores = [objective(model(x, c.expand(len(x), -1)), target, scale) for c in codes]
    z = nn.Parameter(codes[torch.stack(scores).argmin()].clone())
    opt = torch.optim.LBFGS([z], max_iter=80, line_search_fn="strong_wolfe")
    def step():
        opt.zero_grad()
        loss = objective(model(x, z.expand(len(x), -1)), target, scale)
        loss.backward()
        return loss
    opt.step(step)
    return z.detach()


def export(model):
    """Four-wide groups; the final layer emits three unactivated float4 blocks."""
    lines = ["// Generated by Offline~/l4.py. FP16 constants, FP32 math.",
             "#ifndef NEURAL_LOBE_WEIGHTS_INCLUDED", "#define NEURAL_LOBE_WEIGHTS_INCLUDED",
             "void L4Decode(float4 z, float nv, out float4 p0, out float4 p1, out float4 p2)", "{"]
    inputs = ["z."+c for c in "xyzw"]+["(2.0*nv-1.0)"]
    def vec(v):
        return "float4("+", ".join(f"{a:.9e}" for a in v)+")"
    for layer, prefix in zip(model.net[::2], "abp"):
        next_inputs = []
        for i in range(0, layer.out_features, 4):
            dst = prefix+str(i//4)
            lines.append("    "+("float4 " if prefix != "p" else "")+dst+" = "+vec(layer.bias[i:i+4]))
            for j, name in enumerate(inputs):
                lines.append("        + "+name+" * "+vec(layer.weight[i:i+4, j]))
            lines[-1] += ";"
            if prefix != "p":
                lines.append(f"    {dst} = max({dst}, 0.0);")
            next_inputs += [dst+"."+c for c in "xyzw"]
        inputs = next_inputs
    WEIGHTS.write_text("\n".join(lines+["}", "#endif", ""]))


def export_codes(tests):
    lines = ["// Generated by Offline~/l4.py from fitted four-scalar codes.",
             "float4 L4Preset(int index)", "{"]
    for i, (name, _) in enumerate(TEST):
        values = ", ".join(f"{v:.9e}" for v in tests[name]["code"])
        lines.append(f"    if (index == {i}) return float4({values}); // {name}")
    lines.extend(["    return 0;", "}"])
    WEIGHTS.with_name("L4Codes.hlsl").write_text("\n".join(lines)+"\n")


def composition(model, tests, x, mix):
    params = {}
    shares = {}
    for name in FAMILIES:
        z = torch.tensor(tests[name]["code"]).expand(len(x), -1)
        p = model.net(torch.cat((z, 2*x[:, 1:2]-1), -1))
        params[name] = p
        fractions = []
        for start, end in [(0, 6), (6, 7), (7, 8)]:
            q = p.clone()
            q[:, :8] = 0
            q[:, start:end] = p[:, start:end]
            fractions.append(float(lobes(q, x).sum()/lobes(p, x).sum()))
        shares[name] = fractions
    packed = params["brushed"].clone()
    packed[:, :6] = math.sqrt(.55)*params["slab"][:, :6]
    packed[:, 6:8] *= math.sqrt(.45)
    full = .55*lobes(params["slab"], x)+.45*lobes(params["brushed"], x)
    return dict(shares=shares, splice=metrics(lobes(packed, x), mix)["nrmse"],
                sum=metrics(full, mix)["nrmse"])


def main():
    OUT.mkdir(exist_ok=True, parents=True)
    x = sample(8192, SEED+53, True)
    train_y = torch.stack([teacher(x, *m) for m in TRAIN])
    support = sample(256, SEED+54, True)
    val = sample(16384, SEED+55)
    labels = [(teacher(support, *m), teacher(val, *m)) for m in TEST]
    report = {"seed": SEED, "torch": str(torch.__version__), "methods": {}}
    for method in ("separated", *METHODS):
        separate = method == "separated"
        model, codes = train("lobes" if separate else method, x, train_y, separate=separate)
        result = {"parameters": sum(p.numel() for p in model.parameters()), "test": {}}
        for (name, _), (target, truth) in zip(TEST, labels):
            z = fit(model, codes, support, target)
            pred = model(val, z.expand(len(val), -1))
            result["test"][name] = dict(code=z.tolist(), **metrics(pred, truth))
        if method in ("lobes", "separated"):
            stats = composition(model, result["test"], val, labels[-1][1])
            result["composition"] = stats
            print(stats, flush=True)
        if separate:
            export(model)
            export_codes(result["test"])
            report["weights_sha256"] = weight_id(WEIGHTS)
            report["training_codes"] = codes.tolist()
        report["methods"][method] = result
        print(method, result["parameters"], {k: round(v["nrmse"], 4) for k,v in result["test"].items()}, flush=True)
    (OUT/"fit.json").write_text(json.dumps(report, indent=2)+"\n")


if __name__ == "__main__":
    main()
