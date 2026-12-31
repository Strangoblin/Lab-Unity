"""Check Metal readbacks against the exported network and measure held-out responses."""
import json
import math
from pathlib import Path
import torch
import numpy as np
from l4 import OUT, WEIGHTS, TEST, FAMILIES, SEED, angles, fit, sample, teacher, metrics, lobes
from fit_lobes import load
from compare import png


def read(name, count):
    file = OUT/"gpu"/name
    sources = [WEIGHTS, WEIGHTS.parents[1]/"Editor/LobeCheck.cs"]
    sources += [WEIGHTS.parent/p for p in ("SharedLobes.shader", "LobeTransport.hlsl", "L4Codes.hlsl")]
    if file.stat().st_mtime < max(p.stat().st_mtime for p in sources):
        raise ValueError("Refresh Check L4")
    frames = torch.from_numpy(np.fromfile(file, "<f4").reshape(6, count, 128, 128, 4))[..., :3]
    if not frames.isfinite().all() or frames.min() < 0:
        raise ValueError("Nonfinite or negative GPU result")
    return frames


def params(model, report, index, v):
    def decode(i):
        code = report["methods"]["separated"]["test"][TEST[i][0]]["code"]
        inputs = torch.cat((torch.tensor(code).expand(len(v), -1), 2*v[:, None]-1), 1)
        return model.net(inputs)
    if index < 5:
        return decode(index)
    p = decode(2)
    p[:, :6] = math.sqrt(.55)*decode(0)[:, :6]
    p[:, 6:8] *= math.sqrt(.45)
    return p


def scan(model, report, index, style):
    axis = (torch.arange(128)+.5)/128
    v, u = torch.meshgrid(.06+.94*axis, 2*axis-1, indexing="ij")
    u, v = u.flatten(), v.flatten()
    phi = torch.full_like(v, .35-(math.pi/3 if style == 1 else 0))
    x = angles(u, v, phi, torch.full_like(v, math.pi-.35))
    p = params(model, report, index, v)
    channels = []
    for a, b in ((0,6), (6,7), (7,8)):
        q = p.clone()
        q[:, :8] = 0
        q[:, a:b] = p[:, a:b]
        if a == 0 and style == 4:
            xu = x.clone()
            xu[:, 0] = torch.where(u >= 0, u/(u.square()+.04*(1-u.square())).sqrt(), u)
        else:
            xu = x
        channels.append(lobes(q, xu, 1.6 if style == 2 else 1., 2.5 if style == 3 else 1.))
    return torch.stack(channels, 1).reshape(128, 128, 3)


def generalization(model, report):
    support = sample(256, SEED+58, True)
    val = sample(8192, SEED+59)
    result = {}
    for name in FAMILIES:
        group = []
        for t in (.1, .3, .5, .7, .9):
            z = fit(model, torch.tensor(report["training_codes"]), support, teacher(support, name, t))
            pred = model(val, z.expand(len(val), -1))
            truth = teacher(val, name, t)
            group.append(dict(t=t, code=z.tolist(), **metrics(pred, truth)))
        result[name] = group
    return result


def peak_checks(model, report):
    """Peak position and full width at half maximum on two principal-plane cuts."""
    theta = torch.linspace(-90, 90, 1801)
    u = (theta*math.pi/180).cos().relu()
    v = torch.full_like(u, math.cos(math.radians(35)))
    def measure(curve):
        above = theta[curve >= .5*curve.max()]
        return dict(angle=round(theta[curve.argmax()].item(), 1), height=curve.max().item(),
                    fwhm=round((above[-1]-above[0]).item(), 1))
    checks = {}
    for i in (1, 2):
        for axis, phi in (("T", 0.), ("B", math.pi/2)):
            x = angles(u, v, torch.full_like(u, phi), (theta < 0).float()*math.pi)
            base = teacher(x, *TEST[i])
            pred = lobes(params(model, report, i, v), x)
            checks[TEST[i][0]+"_"+axis] = dict(reference=measure(base), decoder=measure(pred))
    return checks


def validate(model, report, views):
    scans = read("scans.bin", 5)
    expected = torch.stack([torch.stack([scan(model, report, i, j) for j in range(5)]) for i in range(6)])
    errors = metrics(scans, expected)
    print("GPU / decoder", errors, flush=True)
    assert errors["maximum"] < 5e-5
    edits = (scans[:, 1:]-scans[:, :1]).abs().amax((0,2,3))
    for row, channel in zip(edits, (1,1,2,0)):
        assert row[channel] > .01 and row[torch.arange(3)!=channel].max() < 1e-5
    fill = (views[:, 1]-views[:, 0]).mean((1,2))
    assert fill[:, 2].min() > .01 and fill[:, :2].abs().max() < .003
    assert (views[:, 2]-views[:, 0]).abs().mean((1,2,3)).min() > .002
    # Verify the component-summed result with a uniform-angle test, independent of the UV slice.
    val = sample(16384, SEED+55)
    for i, (family, t) in enumerate(TEST):
        e = metrics(lobes(params(model, report, i, val[:,1]), val), teacher(val, family, t))
        assert abs(e["nrmse"]-report["methods"]["separated"]["test"][family]["nrmse"]) < 1e-6
    extra = generalization(model, report)
    for name, group in extra.items():
        print(name, [round(g["nrmse"], 4) for g in group])
    result = dict(device=(OUT/"gpu/device.txt").read_text(), gpu_cpu=errors, edit_max=edits.tolist(),
                  peaks=peak_checks(model, report),
                  fill_mean=fill.tolist(), extra=extra)
    (OUT/"gpu.json").write_text(json.dumps(result, indent=2)+"\n")
    return result


def publish(model, report, views, result):
    directory = Path(__file__).parent
    images = [[png(frame.flip(0), torch.ones((128,128), dtype=torch.bool)) for frame in group] for group in views]
    layers = [{"w": layer.weight.tolist(), "b": layer.bias.tolist()} for layer in model.net[::2]]
    checks = []
    for i in range(6):
        for angle in [-140, -60, -20, 30, 80]:
            v = torch.tensor([.5])
            u = torch.tensor([math.cos(math.radians(angle))])
            q = angles(u, v, torch.zeros_like(u), torch.full_like(u, math.pi if angle < 0 else 0))
            y = lobes(params(model, report, i, v), q)
            checks.append(dict(i=i, v=.5, u=u.item(), x=math.sqrt(.75)+math.sin(math.radians(angle)),
                               y=0, target=y.item()))
    data = dict(images=images, layers=layers, report=report, result=result, checks=checks)
    page = (directory/"viewer_l4.html").read_text().replace("__L4_DATA__", json.dumps(data, separators=(",",":")))
    (OUT/"compare.html").write_text(page)


if __name__ == "__main__":
    network, data = load()
    frames = read("views.bin", 7)
    results = validate(network, data, frames)
    publish(network, data, frames, results)
