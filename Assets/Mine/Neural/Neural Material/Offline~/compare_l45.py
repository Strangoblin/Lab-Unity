"""L4.5: separate integration, moment compression, learning and GPU errors."""
import json
import math

import numpy as np
import torch

from compare import png
from l0 import metrics, weight_id
from l45 import OUT, WEIGHTS, direction, features, grid, kernel, load, params, read_weights, targets

PRESETS = {"slab": 0, "ggx": 1, "brushed": 2, "sheen": 3, "splice": 5}
TESTS = ["white", "gradient", "window1", "window3", "rotated", "styled", "center", "ring", "hybrid"]
WINDOW = torch.tensor([.5, 0., .8660254])
WARM = torch.tensor([12., 7., 3.])
BASE = torch.tensor([.5, .55, .6])
GRAD = torch.tensor([.4, .15, -.35])


def read(name, count):
    path = OUT/"gpu"/(name+".bin")
    deps = [WEIGHTS, WEIGHTS.parents[1]/"Editor/EnvironmentCheck.cs"]
    deps += [WEIGHTS.parent/f for f in ("LobeEnvironment.hlsl", "LobeTransport.hlsl",
                                        "SharedLobes.shader", "L4Weights.hlsl", "L4Codes.hlsl",
                                        "EnvironmentL45.mat", "SlabTransport.hlsl")]
    if path.stat().st_mtime < max(p.stat().st_mtime for p in deps):
        raise ValueError("Refresh Check L4.5")
    data = torch.from_numpy(np.fromfile(path, "<f4").reshape(5, count, 128, 128, 4))[..., :3]
    assert data.isfinite().all() and data.min() >= 0
    return data


def body(p, nv, u, styled):
    front = u > 0
    k = torch.where(front, .2 if styled else 1., 1.)
    a = u.abs()/(u*u+k*k*(1-u*u)).sqrt()
    t = a.sqrt()
    basis = torch.stack(((1-t)**2, 2*t*(1-t), t*t))
    b = torch.where(front, p[:, :3] @ basis, p[:, 3:6] @ basis)
    return b*b*a/(a.clamp_min(.06)+nv[:, None])


def setup(p, v, test):
    shape = p[:, 8:].clamp(-5, 4).exp2()*torch.tensor([3, 3, .3, 1])
    if test == 5:
        shape[:, :2] /= 1.6
        shape[:, 3] *= 2.5
    rot = torch.eye(3) if test != 4 else torch.tensor([[0., -1., 0.], [1., 0., 0.], [0., 0., 1.]])
    return shape, v @ rot, rot


def lighting(l, test):
    if test == 0:
        return torch.ones_like(l)
    if test == 1:
        return BASE+GRAD*(l @ torch.tensor([0., .8, .6]))[:, None]
    if test == 8:
        return lighting(l, 1)+lighting(l, 3)
    return WARM*torch.exp(75*((l @ WINDOW)[:, None]-1))


def integrate(p, v, test, n):
    shape, view, rot = setup(p, v, test)
    l, w = grid(n)
    front = lighting(l @ rot.T, test)*w[:, None]
    back = lighting(-l @ rot.T, test)*w[:, None]
    result = []
    for raw, s, eye in zip(p.split(32), shape.split(32), view.split(32)):
        peak, sheen = kernel(eye, s, l)
        total = peak*raw[:, 6:7]**2+sheen*raw[:, 7:8]**2
        total += body(raw, eye[:, 2], l[:, 2], test == 5)
        rear = body(raw, eye[:, 2], -l[:, 2], test == 5)
        result.append(total @ front+rear @ back)
    return torch.cat(result)


def filtered(mu, test):
    if test < 2:
        return lighting(mu, test)
    length = mu.norm(dim=1, keepdim=True).clamp_min(1e-5)
    r = length.clamp(.01, .995)
    k = r*(3-r*r)/(1-r*r)
    h = (mu/length*k+WINDOW*75).norm(dim=1, keepdim=True).clamp_min(1e-4)
    return WARM*(k/h)*(h-k-75).clamp_max(0).exp()*(1-(-2*h).exp())/(1-(-2*k).exp())


def known_window(p, v, test):
    shape, eye, _ = setup(p, v, test)
    count = 1 if test == 6 else 4
    theta = torch.arange(count)*2*math.pi/count
    z = 1 if count == 1 else 1-1/75
    ring = theta[:, None].cos()*torch.tensor([.8660254, 0., -.5])+theta[:, None].sin()*torch.tensor([0., 1., 0.])
    l = z*WINDOW+math.sqrt(1-z*z)*ring
    peak, sheen = kernel(eye, shape, l)
    total = body(p, v[:, 2], l[:, 2], False)+peak*p[:, 6:7]**2+sheen*p[:, 7:8]**2
    return total.mean(1)[:, None]*WARM*(2/75)


def approximate(p, v, test, nets=None):
    if test >= 6:
        window = known_window(p, v, test)
        return window+approximate(p, v, 1, nets) if test == 8 else window
    shape, eye, rot = setup(p, v, test)
    # Body uses a separate four-point Gauss rule in cosine.
    u, w = (torch.tensor(a, dtype=torch.float32) for a in np.polynomial.legendre.leggauss(4))
    u = (1+u)*.5
    front = (body(p, v[:, 2], u, test == 5) @ w)[:, None]
    back = (body(p, v[:, 2], -u, test == 5) @ w)[:, None]
    if test < 2:
        albedo = torch.tensor([[0., 0., 2/3]])
        result = front*lighting(albedo, test)+back*lighting(-albedo, test)
    else:
        result = front*WARM*(2/75)*WINDOW[2]
    if nets is None:
        y = targets(eye, shape, 48)
        pk, sh = y[:, :3], y[:, 3]
    else:
        x, z = features(eye, shape)
        pk = nets[0](x).view(-1, 3, 4)
        bx, by = (eye[:, :2].abs()/.035).clamp_max(1).unbind(1)
        mirror = torch.tensor([-1., 1., 1.])
        middle = .5*(pk[:, 0, 1:]+pk[:, 2, 1:]*mirror)
        pk[:, 0, 1:] = torch.lerp(middle, pk[:, 0, 1:], bx[:, None])
        pk[:, 2, 1:] = torch.lerp(middle*mirror, pk[:, 2, 1:], bx[:, None])
        pk[:, 1, 1] *= bx
        pk[:, :, 2] *= by[:, None]
        pk[:, :, 1:3] *= torch.where(eye[:, None, :2] < 0, -1., 1.)
        sh = nets[1](z)
        sh[:, 1:3] = torch.nn.functional.normalize(eye[:, :2], dim=1, eps=.035)*sh[:, 1:2].clone()
    weights = pk[:, :, 0].clamp(-24, 8).exp2()*p[:, 6:7]**2/shape[:, :2].prod(1, keepdim=True)
    if nets is not None:
        pair = weights[:, [0, 2]]
        weights[:, [0, 2]] = torch.lerp(pair, pair.flip(1), .5*(1-bx[:, None]))
    mu = pk[:, :, 1:] @ rot.T
    if test == 2:
        total = weights.sum(1, keepdim=True)
        result += total*filtered((mu*weights[:, :, None]).sum(1)/total.clamp_min(1e-12), test)
    else:
        for e, m in zip(weights.T, mu.unbind(1)):
            result += e[:, None]*filtered(m, test)
    return result+sh[:, :1].exp2()*p[:, 7:8]**2*filtered(sh[:, 1:] @ rot.T, test)


def validate():
    model, report = load()
    nets = read_weights()
    view, scans = read("views", 13), read("scans", len(TESTS))
    assert view[:, 0].max() < .001 and view[:, 1:].mean((2, 3, 4)).min() > .001
    assert (view[2, 5]-view[2, 2]).abs().mean() > .005
    assert (view[:, 9]-view[:, 2]).abs().mean((1, 2, 3)).min() > .001
    add = metrics(view[:, 1]+view[:, 2], view[:, 3])
    hybrid = metrics(view[:, 6]+view[:, 10], view[:, 11])
    assert hybrid["nrmse"] < .01
    assert add["nrmse"] < .01
    data = dict(device=(OUT/"gpu/device.txt").read_text(), weights=weight_id(WEIGHTS),
                additive=add, hybrid_additive=hybrid, camera_rgb_means=view.mean((2, 3)).tolist(), cases={})
    data["full_scan"] = {}
    idx = torch.arange(4, 128, 8)
    axis = (idx+.5)/128
    nv, phi = torch.meshgrid(.06+.94*axis, 2*math.pi*axis, indexing="ij")
    v = direction(nv.flatten(), phi.flatten())
    samples = scans[:, :, idx][:, :, :, idx].flatten(2, 3)
    panels = {}
    for i, (name, preset) in enumerate(PRESETS.items()):
        p = params(model, report, preset, v[:, 2])
        rows = data["cases"][name] = {}
        panels[name] = []
        axis_full = (torch.arange(128)+.5)/128
        yy, xx = torch.meshgrid(.06+.94*axis_full, 2*math.pi*axis_full, indexing="ij")
        full = direction(yy.flatten(), xx.flatten())
        raw = params(model, report, preset, full[:, 2])
        expected = torch.stack([approximate(raw, full, j, nets) for j in range(len(TESTS))])
        data["full_scan"][name] = metrics(scans[i].flatten(1, 2), expected)
        print("Metal", name, data["full_scan"][name], flush=True)
        assert data["full_scan"][name]["maximum"] < .0002
        for j, case in enumerate(TESTS):
            truth = integrate(p, v, j, 48)
            ref = integrate(p, v, j, 32)
            oracle = approximate(p, v, j)
            cpu = approximate(p, v, j, nets)
            gpu = samples[i, j]
            row = rows[case] = dict(total=metrics(gpu, truth), exact_moments=metrics(oracle, truth),
                                    gpu_cpu=metrics(gpu, cpu), convergence=metrics(ref, truth))
            print(name, case, *(f"{row[k]['nrmse']:.2%}" for k in row), flush=True)
            panels[name].append([truth, oracle, gpu, (truth-gpu).abs()*5])
    stats = [case for rows in data["cases"].values() for case in rows.values()]
    assert max(row["gpu_cpu"]["maximum"] for row in stats) < 1e-4
    assert max(row["convergence"]["nrmse"] for row in stats) < .001
    assert max(group["ring"]["total"]["nrmse"] for group in data["cases"].values()) < .01
    assert max(group["white"]["total"]["nrmse"] for group in data["cases"].values()) < .05
    assert data["cases"]["brushed"]["window3"]["total"]["nrmse"] < .15
    (OUT/"report.json").write_text(json.dumps(data, indent=2)+"\n")
    return data, view, panels


def publish(data, views, panels):
    payload = {}
    for i, name in enumerate(PRESETS):
        images = [png(im.flip(0)*2, torch.ones_like(im[:, :, 0], dtype=torch.bool)) for im in views[i]]
        maps = [[png(m.reshape(16, 16, 3).flip(0), torch.ones(16, 16, dtype=torch.bool))
                 for m in group] for group in panels[name]]
        payload[name] = dict(views=images, maps=maps, rows=list(data["cases"][name].values()))
    template = (OUT.parents[1]/"viewer_l45.html").read_text()
    viewer = template.replace("__PAYLOAD__", json.dumps(payload, separators=(",", ":")))
    viewer = viewer.replace("__DEVICE__", data["device"]).replace("__SUM__", f"{data['additive']['nrmse']:.2%}")
    (OUT/"compare.html").write_text(viewer)


if __name__ == "__main__":
    publish(*validate())
