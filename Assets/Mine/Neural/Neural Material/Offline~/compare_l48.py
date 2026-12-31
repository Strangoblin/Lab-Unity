"""Summarize the L4.8 Metal checkpoint after JointCheck.Run and l48.py."""
import json

import numpy as np
import torch

from compare_l47 import matrix
from l48 import OUT, CASES, NAMES, MODES

GPU = OUT/"gpu"
MULTI = [0, 5, 6, 8]


def read(name, *shape):
    x = np.fromfile(GPU/(name+".bin"), "<f4").reshape(*shape, 4)
    assert np.isfinite(x).all() and x.min() >= 0 and (x[..., 3] == 1).all()
    return x[..., :3]


def validate():
    ref = np.load(GPU/"reference.npy").astype(float)
    assert ref.shape == (9, 11, 2, 256, 3) and np.isfinite(ref).all()
    scans = read("scans", 9, 11, 4, 2, 256)
    low = read("low", 9, 11, 4, 256)
    winners = read("choices", 9, 11, 2, 256)
    assert np.isin(winners[MULTI], [1, 2, 3, 4]).all()
    other = sorted(set(range(9))-set(MULTI))
    assert not winners[other].any()
    for x in (scans, low):
        assert (x[other, :, 1:3] == x[other, :, 3:4]).all()
    x = torch.from_numpy(read("isolation", 4, 2, 11, 5, 128, 128)).flatten(0, 1)
    drift = (x[:, :, 0]-x[:, :, 1:4].sum(2)).abs().max().item()
    assert drift < 1e-5
    result = dict(device=(GPU/"device.txt").read_text(), cases=CASES, modes=MODES,
                  multi_indices=MULTI, sum_drift=drift, response=matrix(x[:, :, 1:4]),
                  selection=matrix(x[:, :, 4].movedim(-1, 2)), nrmse={})
    for key, indices in [("all", slice(None)), ("multi", MULTI), *enumerate(NAMES)]:
        if isinstance(key, int):
            key, indices = indices, [key]
        def errors(values, channel):
            target = ref[indices, :, channel]
            norm = np.linalg.norm(target)
            if not norm:
                assert not values[indices].any()
                return None
            return [float(np.linalg.norm(values[indices, :, i]-target)/norm) for i in range(4)]
        result["nrmse"][key] = dict(sources=errors(scans[:, :, :, 1], 1),
                                     full_l2=errors(low, 0), full_detail=errors(scans[:, :, :, 0], 0))
    (OUT/"report.json").write_text(json.dumps(result, indent=2, allow_nan=False)+"\n")
    print(result["nrmse"]["multi"], drift)


if __name__ == "__main__":
    validate()
