"""Unit sphere coordinates and physical ellipsoid semiaxes in the object's local frame."""
from pathlib import Path
import math
import torch
from l0 import ROOT, SEED

OUT = ROOT / "Offline~" / "results" / "L2"
CACHE = OUT / "cache"
SIDE = 192
TRAIN = 262144
TEST = 16384
# title, semiaxes, light angle, camera yaw
CASES = [
    ("球体 · 斜前光", (1, 1, 1), 42, 0),
    ("球体 · 侧光", (1, 1, 1), 90, 0),
    ("球体 · 逆光", (1, 1, 1), 154, 0),
    ("扁椭球 · 透射", (1.15, 1.15, 0.54), 140, 26),
    ("三轴椭球 · 留出", (1.32, 0.84, 0.61), 112, 35),
    ("细长体 · 外推", (0.48, 1.45, 0.48), 72, 18),
]


def random_queries(n, seed, triaxial=False):
    u = torch.quasirandom.SobolEngine(9, scramble=True, seed=seed).draw(n)
    def unit(z, a):
        r = (1-z*z).clamp_min(0).sqrt()
        return torch.stack((r*a.cos(), r*a.sin(), z), -1)
    q = unit(2*u[:, 0]-1, 2*math.pi*u[:, 1])
    axes = 0.52 + u[:, 2:5]
    if not triaxial:
        axes[:, 1] = axes[:, 0]
    nrm = torch.nn.functional.normalize(q/axes)
    v = unit(2*u[:, 5]-1, 2*math.pi*u[:, 6])
    v = torch.where((v*nrm).sum(-1, True) < 0, -v, v)
    l = unit(2*u[:, 7]-1, 2*math.pi*u[:, 8])
    return torch.cat((q, axes, v, l), -1)


def image_queries(case):
    _, radii, theta, yaw = case
    axes = torch.tensor(radii, dtype=torch.float32)
    a, yaw = math.radians(theta), math.radians(yaw)
    view = torch.tensor([math.sin(yaw), 0, math.cos(yaw)])
    right = torch.tensor([math.cos(yaw), 0, -math.sin(yaw)])
    up = torch.tensor([0., 1., 0.])
    light = math.cos(a)*view + math.sin(a)*(-0.8*right+0.6*up)
    extent = max(radii)*1.07
    centers = ((torch.arange(SIDE)+0.5)*2/SIDE-1)*extent
    y, x = torch.meshgrid(-centers, centers, indexing="ij")
    q = (x[..., None]*right + y[..., None]*up)/axes
    d = view/axes
    b = (q*d).sum(-1)
    disc = b*b + d.square().sum()*(1-q.square().sum(-1))
    mask = disc>0
    hit = q[mask]+d*((disc[mask].sqrt()-b[mask])/d.square().sum())[:, None]
    return torch.cat((hit, *(v.expand_as(hit) for v in (axes, view, light))), -1), mask


def prepare():
    CACHE.mkdir(parents=True, exist_ok=True)
    torch.tensor([(*axes, theta, yaw) for _, axes, theta, yaw in CASES]).float().numpy().tofile(CACHE / "poses.f32")
    train = random_queries(TRAIN, SEED+31)
    test = torch.cat([random_queries(TEST, SEED+32), random_queries(TEST, SEED+33, True)]
                     + [image_queries(c)[0] for c in CASES])
    for name, q in (("train", train), ("test", test)):
        assert q.isfinite().all() and torch.allclose(q[:, :3].norm(dim=-1), torch.ones(len(q)), atol=1e-5)
        q.numpy().astype("<f4").tofile(CACHE / (name+".f32"))
        print(name, len(q))


if __name__ == "__main__":
    prepare()
