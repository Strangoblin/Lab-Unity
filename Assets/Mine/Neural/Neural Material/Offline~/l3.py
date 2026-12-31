"""L3: learn reciprocal, spectral slab transport in four dimensions."""
import itertools
import json
import numpy as np
import torch
from l0 import ROOT, SEED, fit_mlp, metrics, export, weight_id

OUT = ROOT / "Offline~/results/L3"
WEIGHTS = ROOT / "Runtime/L3Weights.hlsl"
# Linear single-scattering albedos and normal optical depth. No material ID.
PRESETS = {"amber": (.94, .65, .22, .85), "jade": (.42, .93, .68, 1.9),
           "milk": (.965, .95, .91, 3.2), "blue": (.21, .58, .92, .28)}


def solve(batch, cells, orders):
    """Cell-averaged isotropic source equation with vacuum boundaries.

    K_ij integrates exp(-|z-z'|/mu)/(2 mu) over both cells and all mu.
    The unscattered collimated beam drives the source but is not in the output.
    """
    u, v, tau, w = batch.double().split(1, -1)
    dz = tau / cells
    mu, weights = np.polynomial.legendre.leggauss(orders)
    a = (dz / torch.from_numpy((mu+1)/2))[:, :, None]
    delta = -torch.expm1(-a)
    j = torch.arange(cells)
    off = delta.square()/a * torch.exp(-a*j[:-1])
    kernel = torch.cat((2*(1-delta/a), off), 2)
    row = (kernel * torch.from_numpy(weights/4)[None, :, None]).sum(1)
    K = row[:, (j[:, None]-j).abs()]
    def beam(c):
        t = dz/c
        return -torch.expm1(-t)/t * torch.exp(-t*j)
    source = torch.linalg.solve(torch.eye(cells) - w[:, :, None]*K, beam(u).unsqueeze(-1))
    view = beam(v)
    rt = torch.stack((view, view.flip(1)), 1).bmm(source).squeeze(-1)
    return (w * dz/(4*v) * rt).float()


def reference(x, cells=48, orders=24):
    return torch.cat([solve(batch, cells, orders) for batch in x.split(512)])


def samples(size, seed):
    x = torch.quasirandom.SobolEngine(4, scramble=True, seed=seed).draw(size)
    x[:, :2] = .06 + .94*x[:, :2]
    x[:, 2] = 2**(5*x[:, 2]-3)
    x[:, 3] = .98*(1-(1-x[:, 3])**2)
    return x


def features(x):
    u, v, tau, w = x.split(1, -1)
    inputs = torch.cat((.25*torch.log2(tau*(1/u+1/v))-.6, torch.sqrt(u+v)-1,
                        .4*torch.log2(tau)+.2, 1-2*torch.sqrt(1-w)), 1)
    return inputs, 2*w*u/(u+v)


def predict(net, x):
    z, scale = features(x)
    return scale * net(z).clamp(0, 1).square()


def score(pred, ref):
    return {name: metrics(pred[:, i], ref[:, i])["nrmse"]
            for i, name in enumerate(("reflection", "transmission"))} | {"all": metrics(pred, ref)["nrmse"]}


def lut(x, size):
    """Uniform 4D table in sqrt cosine, log depth and sqrt absorption, RG16F."""
    grid = torch.cartesian_prod(*[torch.linspace(0, 1, size)]*4)
    lo = .06**.5
    span = 1-.02**.5
    axis = torch.cat(((lo+(1-lo)*grid[:, :2]).square(), 2**(5*grid[:, 2:3]-3),
                      1-(1-span*grid[:, 3:]).square()), 1)
    table = (reference(axis) * (axis[:, :1]+axis[:, 1:2])/axis[:, :1]).half().float()
    t = torch.cat(((x[:, :2].sqrt()-lo)/(1-lo), (x[:, 2:3].log2()+3)/5,
                   (1-(1-x[:, 3:]).sqrt())/span), 1).clamp(0, 1)*(size-1)
    base = t.long().clamp(max=size-2)
    f = t-base
    out = 0
    for bits in itertools.product(range(2), repeat=4):
        corner = torch.tensor(bits)
        index = ((base+corner)*torch.tensor([size**3, size**2, size, 1])).sum(1)
        out = out + table[index] * torch.where(corner.bool(), f, 1-f).prod(1, keepdim=True)
    return out*x[:, :1]/(x[:, :1]+x[:, 1:2])


def main():
    x = samples(98304, SEED+40)
    val = samples(16384, SEED+42)
    def gap(q):
        return (q[:, 3] > .78) & (q[:, 3] < .84)
    x = x[~gap(x)]
    y = reference(x)
    target = reference(val, 80, 40)
    refined = reference(val[:512], 160, 64)
    report = dict(seed=SEED, torch=str(torch.__version__), train=len(x), test=len(val),
                  convergence=score(target[:512], refined), models={}, tables={})
    assert report["convergence"]["all"] < .004
    for n in (4, 8, 16):
        report["tables"][n] = dict(bytes=4*n**4, error=score(lut(val, n), target))
    print(report, flush=True)
    z, scale = features(x)
    for width in (8, 12, 16):
        net = fit_mlp(width, z, y.sqrt(), scale.sqrt(), epochs=72)
        with torch.no_grad():
            net.half().float()
            pred = predict(net, val)
            mask = gap(val)
            grazing = val[:, :2].min(1).values < .1
            result = dict(parameters=sum(p.numel() for p in net.parameters()),
                          test=score(pred, target), held=score(pred[mask], target[mask]),
                          grazing=score(pred[grazing], target[grazing]))
            report["models"][width] = result
            print(width, result, flush=True)
            swap = predict(net, val[:, [1, 0, 2, 3]])
            assert (swap*val[:, :1]-pred*val[:, 1:2]).abs().max() < 1e-6
            if width == 12:
                export(net, WEIGHTS, "L3")
                report["weights_sha256"] = weight_id(WEIGHTS)
    OUT.mkdir(exist_ok=True, parents=True)
    (OUT/"fit.json").write_text(json.dumps(report, indent=2)+"\n")


if __name__ == "__main__":
    main()
