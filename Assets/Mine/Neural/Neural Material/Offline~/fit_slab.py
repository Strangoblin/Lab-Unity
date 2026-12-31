"""Infer four physical parameters from known angles and unit-light linear RGB."""
import argparse
import json
import torch
from compare import load_network
from l3 import PRESETS, OUT, WEIGHTS, predict, reference, samples, score, SEED, weight_id


def network():
    report = json.loads((OUT/"fit.json").read_text())
    if weight_id(WEIGHTS) != report["weights_sha256"]:
        raise ValueError("Weights and fit.json differ")
    with torch.no_grad():
        net = load_network(WEIGHTS, outputs=2, features=4, hidden=12)
    return net.requires_grad_(False).eval()


def queries(angles, code):
    u, v = angles.unbind(1)
    return torch.stack([u.repeat_interleave(3), v.repeat_interleave(3),
                        code[3].expand(len(u)*3), code[:3].repeat(len(u))], 1)


def fit(net, angles, target):
    if angles.ndim != 2 or angles.shape[1] != 2 or len(angles) < 2:
        raise ValueError("Need at least two pairs of |N.L| and N.V")
    if not torch.isfinite(angles).all() or not ((angles >= .06) & (angles <= 1)).all():
        raise ValueError("Cosines must be in [0.06, 1]")
    if target.shape != (len(angles)*3, 2) or not torch.isfinite(target).all() or target.min() < 0 or target.max() == 0:
        raise ValueError("Need nonnegative linear R/T RGB with nonzero signal")
    # Only four values are trainable. The decoder and both angular inputs are fixed.
    p = torch.nn.Parameter(torch.tensor([.7, .7, .7, 0.]))
    def decode():
        s = p.sigmoid()
        return torch.cat((.98*s[:3], 2**(5*s[3:]-3)))
    opt = torch.optim.LBFGS([p], max_iter=80, line_search_fn="strong_wolfe")
    def closure():
        opt.zero_grad()
        loss = (predict(net, queries(angles, decode()))-target).square().mean()/target.square().mean()
        loss.backward()
        return loss
    opt.step(closure)
    return decode().detach()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("csv", nargs="?", help="headerless u,v,Rr,Rg,Rb,Tr,Tg,Tb")
    args = parser.parse_args()
    net = network()
    if args.csv:
        import numpy as np
        data = torch.tensor(np.loadtxt(args.csv, delimiter=",", ndmin=2), dtype=torch.float32)
        if data.shape[1] != 8:
            parser.error("Expected 8 columns")
        angles = data[:, :2]
        target = data[:, 2:].reshape(-1, 2, 3).transpose(1, 2).reshape(-1, 2)
        code = fit(net, angles, target)
        print(json.dumps(dict(albedo=code[:3].tolist(), depth=code[3].item(),
                              residual=score(predict(net, queries(angles, code)), target)), indent=2))
        return
    train = samples(16, SEED+45)[:, :2]
    test = samples(512, SEED+46)[:, :2]
    result = {}
    for name, params in PRESETS.items():
        code = torch.tensor(params)
        inferred = fit(net, train, reference(queries(train, code), 96, 48))
        truth = reference(queries(test, code), 96, 48)
        result[name] = dict(source=params, inferred=inferred.tolist(),
                            known=score(predict(net, queries(test, code)), truth),
                            fitted=score(predict(net, queries(test, inferred)), truth))
    print(json.dumps(result, indent=2))
    (OUT/"inverse.json").write_text(json.dumps(result, indent=2)+"\n")


if __name__ == "__main__":
    main()
