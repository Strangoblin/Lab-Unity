"""L5 neutral white furnace, directional energy, reciprocity and frozen moment cache."""
import hashlib
import json
import math

import numpy as np
import torch

from compare_l4 import angles, lobes, load, params
from l0 import ROOT, weight_id
from l45 import direction, features, read_weights, WEIGHTS

OUT = ROOT/"Offline~/results/L5"
GPU = OUT/"gpu"
PRESETS = ("slab", "ggx", "brushed", "sheen", "mix", "splice")
SIZE = (64, 32)
ROUGHNESS = .55
F0 = .45


def reference(x):
    # Pi times single-scatter GGX with height-correlated Smith visibility, times N.L.
    u, v, _, _, hz, vh = x.unbind(1)
    a2 = ROUGHNESS**4
    d = a2/(1+(a2-1)*hz.square()).square()
    def g(t):
        return (a2+(1-a2)*t.square()).sqrt()
    f = F0+(1-F0)*(1-vh).clamp(0, 1)**5
    return d*f*u*.5/(u*g(v)+v*g(u))


def response(model, report, preset, u, v, phi, psi, width=1., normalize=False):
    # K includes the projected light cosine. Clamp the viewer as in Forward.
    view = v.clamp_min(.06) if preset >= 0 else v
    front = angles(u, view, phi, psi)
    if preset < 0:
        return torch.stack((reference(front), torch.zeros_like(u)))
    p = params(model, report, preset, view)
    if normalize:
        p[:, 6] /= width  # lobes() squares this raw coefficient
    return torch.stack([lobes(p, x, width) for x in (front, angles(-u, view, phi, psi))])


def furnace(model, report, preset, n, width=1., normalize=False):
    # Integrate dOmega/pi separately for the two sides of an aligned symmetric sheet.
    a, b = np.polynomial.legendre.leggauss(n)
    u = torch.tensor((a+1)/2, dtype=torch.float32).repeat_interleave(2*n)
    w = torch.tensor(b, dtype=torch.float32).repeat_interleave(2*n)/(2*n)
    psi = (torch.arange(2*n)+.5).repeat(n)*(math.pi/n)
    assert abs(float(u @ w)-1) < 1e-5
    tests = torch.cartesian_prod(torch.tensor([.06, .1, .2, .4, .6, .8, .95, 1.]),
                                 torch.tensor([0., math.pi/4, math.pi/2]))
    rows = []
    for v, phi in tests:
        x, y = v.expand_as(u), phi.expand_as(u)
        fixed_view = response(model, report, preset, u, x, y, psi, width, normalize)
        fixed_light = response(model, report, preset, x, u, y+psi, -psi, width, normalize)
        assert fixed_view.min() >= 0 and fixed_light.min() >= 0
        # With incident cosine v fixed, remove v from K and project the outgoing u.
        rows.append(torch.stack((fixed_view @ w, fixed_light @ (w*u/x))))
    return torch.stack(rows)


def reciprocity(model, report, preset):
    a, b, c, d = torch.quasirandom.SobolEngine(4, scramble=True, seed=501).draw(32768).T
    u, v, phi, psi = .06+.94*a, .06+.94*b, 2*math.pi*c, 2*math.pi*d
    ab = response(model, report, preset, u, v, phi, psi)/u
    ba = response(model, report, preset, v, u, phi+psi, -psi)/v
    diff = ab-ba
    return dict(relative=float(diff.norm()/((ab+ba)*.5).norm()),
                max_pi_bsdf=float(diff.abs().max()))


def physical(model, report):
    output = {}
    tests = [(name, i, 1., False) for i, name in enumerate(("smith_ggx", *PRESETS), -1)]
    tests += [(f"ggx_width_{w}"+("_normalized" if norm else ""), 1, w, norm)
              for w in (.3, 1.6, 2.5) for norm in (False, True)]
    for name, preset, width, norm in tests:
        order = 384 if width < .5 else 192
        coarse, fine = [furnace(model, report, preset, n, width, norm) for n in (order//2, order)]
        delta = float((fine-coarse).abs().max())
        assert delta < .001 and fine.isfinite().all(), (name, delta)
        sums = fine.sum(-1)
        row = dict(order=order, max_white=float(sums[:, 0].max()), max_energy=float(sums[:, 1].max()),
                   above_one=int((sums[:, 1] > 1).sum()), convergence=delta,
                   white_and_energy_front_back=fine.tolist())
        if width == 1:
            row["reciprocity"] = reciprocity(model, report, preset)
        output[name] = row
        print(name, row["max_white"], row["max_energy"], row.get("reciprocity"), flush=True)
    assert output["smith_ggx"]["reciprocity"]["relative"] < 1e-5
    assert output["smith_ggx"]["max_energy"] < 1
    assert all(output[name]["above_one"] == 0 for name in PRESETS)
    assert all(v["above_one"] == 0 for k, v in output.items() if k.endswith("_normalized"))
    return output


@torch.no_grad()
def smith_checks(fits):
    """Direct GGX only. Compare decoded widths with and without directional symmetry."""
    model, report = load()
    torch.set_num_threads(2)

    def axes(nv):
        p = params(model, report, 1, nv.clamp(.06, 1))
        return 3*p[:, 8:10].clamp(-5, 4).exp2()

    fixed_shape = axes(torch.ones(1))
    names = ("smith", "symmetric", "fixed")

    def evaluate(l, v):
        h = torch.nn.functional.normalize(l+v, dim=1)
        f = F0+(1-F0)*(1-(v*h).sum(1)).clamp(0, 1)**5
        shape = axes(v[:, 2])
        pair = (shape*axes(l[:, 2])).sqrt()
        results = []
        for name, slope in zip(names, (shape, pair, fixed_shape)):
            inv = slope/fits[name]["value"]
            d = (h[:, :2]*inv).square().sum(1)+h[:, 2].square()
            def projected(w):
                return ((w[:, :2]/inv).square().sum(1)+w[:, 2].square()).sqrt()
            g = 2*(l[:, 2]*projected(v)+v[:, 2]*projected(l))
            results.append(fits[name]["gain"]*f*inv.prod(1)/(d.square()*g))
        return torch.stack(results)  # pi * BRDF, cosine not yet applied

    a, b, c, d = torch.quasirandom.SobolEngine(4, scramble=True, seed=501).draw(32768).T
    l = direction(.06+.94*a, 2*math.pi*(c+d))
    v = direction(.06+.94*b, 2*math.pi*c)
    ab, ba = evaluate(l, v), evaluate(v, l)
    relative = (ab-ba).norm(dim=1)/(.5*(ab+ba)).norm(dim=1)
    assert relative[1:].max() < 1e-5

    def integrate(n):
        nodes, weights = np.polynomial.legendre.leggauss(n)
        u = torch.tensor((nodes+1)/2, dtype=torch.float32).repeat_interleave(2*n)
        w = torch.tensor(weights, dtype=torch.float32).repeat_interleave(2*n)*u/(2*n)
        moving = direction(u, (torch.arange(2*n)+.5).repeat(n)*(math.pi/n))
        assert abs(float(w.sum())-1) < 1e-5
        tests = torch.cartesian_prod(torch.tensor([.06, .1, .2, .4, .6, .8, .95, 1.]),
                                     torch.tensor([0., math.pi/4, math.pi/2]))
        rows = []
        for fixed in direction(*tests.T):
            fixed = fixed.expand_as(moving)
            rows.append(torch.stack((evaluate(moving, fixed) @ w, evaluate(fixed, moving) @ w)))
        return torch.stack(rows)

    coarse, fine = integrate(96), integrate(192)
    delta = (coarse-fine).abs().amax((0, 1))
    assert delta.max() < .001 and fine.min() >= 0 and fine.max() < 1
    return {key: dict(reciprocity=float(relative[i]), convergence=float(delta[i]),
                      max_white=float(fine[:, 0, i].max()), max_energy=float(fine[:, 1, i].max()))
            for i, key in enumerate(names)}


def bake(model, report):
    # Store raw network predictions. Symmetry, edited gains and filtering remain live.
    nx, ny = SIZE
    phi, theta = torch.meshgrid(torch.linspace(0, math.pi/2, ny),
                                torch.linspace(0, math.acos(.06), nx), indexing="ij")
    nv = theta.flatten().cos().clamp(.06, 1)
    view = direction(nv, phi.flatten())
    peak, sheen = read_weights()
    tiles = []
    for i in range(5):
        p = params(model, report, i, nv)
        shape = p[:, 8:].clamp(-5, 4).exp2()*torch.tensor([3., 3., .3, 1.])
        x, z = features(view, shape)
        tiles.append(torch.cat((peak(x), sheen(z)), 1).reshape(ny, nx, 4, 4).permute(2, 0, 1, 3))
    cache = torch.stack(tiles).contiguous().half()
    assert cache.isfinite().all()
    return cache.numpy().astype("<f2").tobytes()


if __name__ == "__main__":
    torch.set_num_threads(2)
    GPU.mkdir(parents=True, exist_ok=True)
    model, report = load()
    raw = bake(model, report)
    (GPU/"moments.rgba16").write_bytes(raw)
    results = dict(weights=report["weights_sha256"], environment=weight_id(WEIGHTS),
                   cache_sha256=hashlib.sha256(raw).hexdigest(), cache_bytes=len(raw),
                   cosines=[.06, .1, .2, .4, .6, .8, .95, 1.], azimuth_degrees=[0, 45, 90],
                   roughness=ROUGHNESS, f0=F0, tests=physical(model, report))
    (OUT/"physics.json").write_text(json.dumps(results, indent=2, allow_nan=False)+"\n")
