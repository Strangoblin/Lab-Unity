"""Fit total scattered RGB directly from geometry and direction invariants."""
import json
import numpy as np
import torch
from l0 import ROOT, fit_mlp, export, metrics, weight_id
from volume_cases import CACHE, OUT, TEST, TRAIN, CASES, image_queries

WEIGHTS = ROOT / "Runtime" / "L2Weights.hlsl"


def raw(name, n):
    return torch.from_numpy(np.fromfile(CACHE / name, "<f4").reshape(-1, n))


def dot(x, y):
    return (x*y).sum(-1, keepdim=True)


def exit_distance(q, d):
    a, b = dot(d, d), dot(q, d)
    return ((b*b+a*(1-dot(q, q))).clamp_min(0).sqrt()-b).relu()/a


def features(x):
    q, axes, v, l = x.split(3, -1)
    n = torch.nn.functional.normalize(q/axes)
    dv, dl = -v/axes, l/axes
    chord = (-2*dot(q, dv)/dot(dv, dv)).relu()
    probability = -torch.expm1(-1.55*chord)
    nv, nl, lv = dot(n, v), dot(n, l), dot(v, l)
    mean = axes.mean(-1, keepdim=True)
    local = torch.cat([2*nv-1, nl, lv, chord-1, mean-1], -1)
    reach = chord/(1+chord)
    distances = (0.10*reach, 0.65*reach, torch.minimum(1.65*reach, 0.94*chord))
    paths = [exit_distance(q+t*dv, dl) for t in distances]
    trans = [torch.exp(-2*d) for d in paths]
    full = torch.cat([local, dot(q, dl), dot(dv, dl), dot(q/axes, q/axes)-1,
                      dot(dv, dv)-1, dot(dl, dl)-1, probability, 1/(1.0625+0.5*lv),
                      *trans, paths[1]-0.5], -1)
    return local, full, probability


def predict(net, z, prob):
    return net(z).clamp(0, 1).square()*prob


def datasets():
    x = raw("test.f32", 12)
    a, b = (raw(f"test{key}.trace", 8) for key in ("A", "B"))
    assert len(a) == len(b) == len(x)
    assert a.isfinite().all() and b.isfinite().all() and (a >= 0).all() and (b >= 0).all()
    slices = [slice(0, TEST), slice(TEST, 2*TEST)]
    start = 2*TEST
    for case in CASES:
        pixels, _ = image_queries(case)
        slices.append(slice(start, start+len(pixels)))
        assert torch.equal(x[slices[-1]], pixels)
        start += len(pixels)
    assert start == len(x)
    return x, a, b, slices


def single_integral(x):
    # Direct integration of the first scatter, independent of sampling the free flight.
    q, axes, v, l = (p[:, None, :] for p in x.double().split(3, -1))
    dv = -v/axes
    chord = -2*dot(q, dv)/dot(dv, dv)
    phase = 0.25*(1-0.25**2)/(1.0625+0.5*dot(v, l))**1.5
    s = chord*(torch.arange(512, dtype=x.dtype)[None, :, None]+0.5)/512
    light = exit_distance(q+s*dv, l/axes)
    sigma = 1.55+0.065+0.72*x.double().new_tensor([1.32, 0.24, 1.86])
    return (1.55*chord*phase*torch.exp(-sigma*(s+light))).mean(1).float()


def main():
    train = raw("train.f32", 12)
    y = raw("train.trace", 8)[:, :3]
    assert len(train) == len(y) == TRAIN and y.isfinite().all()
    val, a, b, slices = datasets()
    avg = (a+b)*0.5
    truth = avg[:, :3]
    check = metrics(avg[:2048, 4:7], single_integral(val[:2048]))
    assert check["nrmse"] < 0.001, check
    print("Single scattering check", check, flush=True)
    local, z, prob = features(train)
    local_test, z_test, test_prob = features(val)
    target = (y/prob.clamp_min(1e-6)).clamp_min(0).sqrt()
    report = dict(device=(CACHE / "device.txt").read_text(), torch=str(torch.__version__),
                  single_integral=check, green_late_share=(avg[:, 3].sum()/avg[:, 1].sum()).item(),
                  models={})
    def scores(pred):
        return [metrics(pred[s], truth[s]) for s in slices]
    report["noise"] = scores(truth+0.5*(a[:, :3]-b[:, :3]))
    report["single"] = scores(avg[:, 4:7])
    for name, width, inputs, test in [("local",16,local,local_test), ("matched",20,local,local_test),
                                      ("small",16,z,z_test), ("wide",32,z,z_test)]:
        net = fit_mlp(width, inputs, target, torch.ones_like(prob), epochs=60)
        with torch.no_grad():
            fp = predict(net, test, test_prob)
            net.half().float()
            pred = predict(net, test, test_prob)
            result = dict(parameters=sum(p.numel() for p in net.parameters()), scores=scores(pred),
                          quantization=metrics(pred, fp))
            if name in ("small", "wide"):
                path = WEIGHTS if name == "wide" else WEIGHTS.with_name("L2SmallWeights.hlsl")
                export(net, path, "L2" if name == "wide" else "L2Small")
                result["weights_sha256"] = weight_id(path)
            else:
                pred.numpy().tofile(CACHE / (name+".bin"))
            report["models"][name] = result
            print(name, [round(m["nrmse"]*100, 2) for m in result["scores"]], flush=True)
    (OUT / "fit.json").write_text(json.dumps(report, indent=2)+"\n", encoding="utf-8")


if __name__ == "__main__":
    main()
