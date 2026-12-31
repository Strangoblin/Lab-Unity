"""Load the actual exported weights. Fit a new 4D code from local angular samples."""
import argparse
import json
import math
import re
import numpy as np
import torch
from l4 import Decoder, WEIGHTS, OUT, angles, fit, weight_id, metrics


def load():
    report = json.loads((OUT/"fit.json").read_text())
    if report["weights_sha256"] != weight_id(WEIGHTS):
        raise ValueError("Rerun l4.py to synchronize weights")
    net = Decoder("lobes").requires_grad_(False).eval()
    values = torch.tensor([float(s) for s in re.findall(r"-?\d\.\d+e[+-]\d+", WEIGHTS.read_text())])
    if len(values) != 792 or not torch.equal(values, values.half().float()):
        raise ValueError("Invalid L4 weight representation")
    for layer in net.net[::2]:
        count = (1+layer.in_features)*layer.out_features
        blocks = values[:count].view(-1, 1+layer.in_features, 4)
        layer.bias.copy_(blocks[:, 0].flatten())
        layer.weight.copy_(blocks[:, 1:].transpose(1, 2).reshape_as(layer.weight))
        values = values[count:]
    return net, report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("csv", help="headerless nl,nv,view_azimuth_deg,relative_light_azimuth_deg,response")
    args = parser.parse_args()
    rows = torch.tensor(np.loadtxt(args.csv, delimiter=",", ndmin=2), dtype=torch.float32)
    if rows.shape[1] != 5 or len(rows) < 4 or not rows.isfinite().all():
        parser.error("Need at least four finite five-column measurements")
    u, v, phi, psi, target = rows.unbind(1)
    if u.abs().max() > 1 or v.min() < .06 or v.max() > 1 or target.min() < 0 or target.max() == 0:
        parser.error("Expected nl in [-1,1], nv in [0.06,1] and nonzero nonnegative signal")
    x = angles(u, v, phi*math.pi/180, psi*math.pi/180)
    model, report = load()
    z = fit(model, torch.tensor(report["training_codes"]), x, target)
    result = model(x, z.expand(len(x), -1))
    print(json.dumps(dict(code=z.tolist(), fit=metrics(result, target)), indent=2))


if __name__ == "__main__":
    main()
