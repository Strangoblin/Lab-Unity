"""Independent full-panorama and extracted-source quadrature for L4.8."""
import math

import numpy as np
import torch

from compare_l46 import load_data, sweep, PRESETS
from compare_l47 import controls
from l45 import load, params, ROOT
from l46 import NAMES, geometry

OUT = ROOT/"Offline~/results/L48"
CASES = [(mat, edit) for edit in (0, 7) for mat in PRESETS] + [("brushed", 11)]
MODES = ("centers", "light", "joint", "adaptive")


def surface(model, report, mat, edit, v):
    p = params(model, report, PRESETS[mat], v[:, 2])
    front, back, axis, rot, width, power = controls(edit)
    if edit == 11:
        width, rot = .65, math.pi/4
    shape = p[:, 8:].clamp(-5, 4).exp2()*torch.tensor([3, 3, .3, 1])
    shape[:, :2] /= width
    shape[:, 3] *= power
    return p, shape, axis, front, back, math.cos(rot), math.sin(rot)


def components(state, v, local):
    p, shape, axis, front, back, c, s = state
    vx, vy, nv = v[:, :, None].unbind(1)
    ax, ay, m, power = shape[:, :, None].unbind(1)
    x, y, z = local.unbind(1)
    mu = axis @ local
    k = torch.where(mu >= 0, 1-front, 1-back)
    a = mu.abs()/(mu*mu+k*k*(1-mu*mu).relu()).sqrt()
    t = a.sqrt()
    b0, b1 = (1-t).square(), 2*t*(1-t)
    def curve(i):
        return p[:, i:i+1]*b0+p[:, i+1:i+2]*b1+p[:, i+2:i+3]*a
    body = torch.where(mu >= 0, curve(0), curve(3)).square()*a/(a.clamp_min(.06)+nv)
    u = z.relu()
    hx, hy, hz = vx+x, vy+y, nv+u
    norm = hx.square()+hy.square()+hz.square()
    f = u*(.45+.55*(1-.5*norm.sqrt()).relu().pow(5))
    d = ((ax*(c*hx+s*hy)).square()+(ay*(c*hy-s*hx)).square()+hz.square())/norm
    peak = f*p[:, 6:7].square()/(u+(1-u)*m)/d.square().clamp_min(1e-7)
    sheen = f*p[:, 7:8].square()*(1-hz.square()/norm).clamp_min(1/128).pow(power)/(u+nv-u*nv)
    return body, peak, sheen


def cases():
    frame, v = sweep()
    model, report = load()
    return frame, v, [surface(model, report, mat, edit, v) for mat, edit in CASES]


def reference():
    # L4.6 verifies source hashes and redoes the segmentation from the input texels.
    skies, _, previews, directions, full = load_data()
    _, w = geometry(previews[0][0].shape[0])
    isolated = np.concatenate([(rgb[2]*4*w[:, :, None]).reshape(-1, 3) for rgb in previews], 1)
    weights = torch.cat([full, torch.tensor(isolated, dtype=torch.float32)], 1)
    frame, v, states = cases()
    result = torch.zeros(len(states), len(v), weights.shape[1], dtype=torch.float64)
    torch.set_num_threads(4)
    for light, flux in zip(directions.split(4096), weights.split(4096)):
        local = (frame.flatten(0, 1) @ light.T).view(len(v), 3, -1)
        for i, state in enumerate(states):
            result[i] += sum(components(state, v, local)) @ flux
    torch.set_num_threads(1)
    return result.float().reshape(len(states), len(v), 2, len(skies), 3).permute(3, 0, 2, 1, 4)


if __name__ == "__main__":
    (OUT/"gpu").mkdir(parents=True, exist_ok=True)
    estimates = reference()
    assert estimates.isfinite().all() and estimates.min() >= 0
    np.save(OUT/"gpu/reference.npy", estimates.numpy())
    print("Reference", estimates.shape, flush=True)
