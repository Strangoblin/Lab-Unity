"""L1 symmetric three-layer two-flux transport, LUT bake and fixed-width fit."""
import json
import torch
from torch.nn.functional import grid_sample
from l0 import ROOT, SEED, samples, train, predict, export, metrics, weight_id

OUT = ROOT / "Offline~" / "results" / "L1"
WEIGHTS = ROOT / "Runtime" / "L1Weights.hlsl"
NX, NY = 8, 6


def slab(k, s, d):
    # Exact solution to the two coupled flux equations for positive K,S.
    gamma = (k*(k+2*s)).sqrt()
    e = torch.exp(-gamma*d)
    a = 1-e.square()
    inv = 1/((k+s)*a + gamma*(1+e.square()))
    return s*a*inv, 2*gamma*e*inv


def prepend(top, lower, feedback=True):
    # The newly added slab is symmetric. Only the upper reflectance of lower is needed.
    r, t = top
    rb, tb = lower
    bounce = 1/(1-r*rb) if feedback else 1
    return r + t.square()*rb*bounce, t*tb*bounce


def stack(d, p, feedback=True):
    skin = slab(d.new_tensor([0.09, 0.07, 0.12]), 0.74, d*0.12)
    core = slab(0.065+p*d.new_tensor([1.32, 0.24, 1.86]), 1.25, d*0.76)
    return prepend(skin, prepend(core, skin, feedback), feedback)


def factors(x):
    mu, nv, lv, t, p = x.split(1, -1)
    u = mu.abs()
    # Symmetric empirical path-length and directional terms outside the two-flux solve.
    d = t*(1+0.25*(2-u-nv))
    gain = (1-0.18*(1-u).square())*(1-0.18*(1-nv).square())*(0.9-0.1*lv)
    return mu, d, p, gain


def reference(x, feedback=True):
    mu, d, p, gain = factors(x)
    r, t = stack(d, p, feedback)
    return gain * (mu.relu()*r + (-mu).relu()*t)


def bake(nx=NX, ny=NY, warp=False):
    p, d = torch.meshgrid(torch.linspace(0, 1, ny), torch.linspace(0, 3, nx), indexing="ij")
    r, t = stack((d.square()/3 if warp else d)[..., None], p[..., None])
    atlas = torch.cat((r, t))
    return torch.cat((atlas, torch.ones_like(atlas[..., :1])), -1).half()


def lookup(x, atlas, warp=False):
    mu, d, p, gain = factors(x)
    h, w, _ = atlas.shape
    row = p*(h//2-1) + (mu < 0)*(h//2)
    u = (d/3).sqrt() if warp else d/3
    uv = torch.cat((u, row/(h-1)), -1).view(1, 1, -1, 2)
    source = atlas[..., :3].float().permute(2, 0, 1)[None]
    y = grid_sample(source, uv*2-1, align_corners=True, padding_mode="border")
    return mu.abs() * gain * y[0, :, 0].T.reshape(*mu.shape[:-1], 3)


def verify_transport():
    # Independent finite-difference limit: start with first-order thin slices, double 22 times.
    d = torch.linspace(0, 3, 257, dtype=torch.float64)[:, None]
    p = torch.linspace(1, 0, 257, dtype=torch.float64)[:, None]
    r, t = stack(d, p)
    assert (r >= 0).all() and (t >= 0).all() and (r+t <= 1+1e-12).all()
    assert (r[0] == 0).all() and torch.allclose(t[0], torch.ones(3, dtype=d.dtype))
    def doubled(k, s, thickness):
        step = thickness/(2**22)
        a, b = s*step, 1-(k+s)*step
        for _ in range(22):
            a, b = a+a*b*b/(1-a*a), b*b/(1-a*a)
        return a, b
    skin = doubled(d.new_tensor([0.09, 0.07, 0.12]), 0.74, d*0.12)
    core = doubled(0.065+p*d.new_tensor([1.32, 0.24, 1.86]), 1.25, d*0.76)
    dr, dt = prepend(skin, prepend(core, skin))
    delta = max((r-dr).abs().max().item(), (t-dt).abs().max().item())
    assert delta < 2e-6
    x = samples(16, SEED+3).double().requires_grad_()
    assert torch.autograd.gradcheck(reference, (x,), fast_mode=True)
    return delta


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    delta = verify_transport()
    x = samples(262144, SEED)
    val = samples(65536, SEED+1)
    def held(a):
        return (a[:, 3] >= 0.85) & (a[:, 3] <= 1.05)
    x = x[~held(x)]
    atlas = bake(warp=True)
    atlas.numpy().tofile(OUT / "transport.rgba16")
    net = train(16, x, reference(x))
    with torch.no_grad():
        fp = predict(net, val)
        net.half().float()
        export(net, WEIGHTS, "L1")
        target = reference(val)
        pred = predict(net, val)
        tests = dict(full=val[:, 3]>=0, front=val[:, 0]>0, back=val[:, 0]<0,
                     grazing=val[:, 0].abs()<0.1, depth_gap=held(val))
        report = dict(seed=SEED, torch=str(torch.__version__), train=len(x), test=len(val),
                      weights_sha256=weight_id(WEIGHTS), doubling_error=delta, gradcheck=True,
                      fp32=metrics(fp, target), quantization=metrics(pred, fp))
        for name, y in [("network", pred), ("lut", lookup(val, atlas, True)),
                        ("no_feedback", reference(val, False))]:
            report[name] = {key: metrics(y[i], target[i]) for key, i in tests.items()}
            print(name, {key: round(m["nrmse"]*100, 4) for key, m in report[name].items()})
        report["lut_sizes"] = {str(nx*ny*16): metrics(lookup(val, bake(nx, ny)), target)
                               for nx, ny in [(8, 6), (16, 8), (32, 16)]}
        report["lut_warp"] = {str(nx*ny*16): metrics(lookup(val, bake(nx, ny, True), True), target)
                              for nx, ny in [(8, 6), (16, 8), (32, 16)]}
        (OUT / "fit.json").write_text(json.dumps(report, indent=2)+"\n", encoding="utf-8")


if __name__ == "__main__":
    main()
