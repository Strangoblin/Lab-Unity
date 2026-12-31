"""L1.5: asymmetric coatings, reduced scattering, refracted path and dielectric highlight."""
import json
import math
import torch
from torch.nn.functional import grid_sample
from l0 import ROOT, SEED, directions, export, fit_mlp, metrics, weight_id
from l1 import prepend, slab

OUT = ROOT / "Offline~" / "results" / "L15"
WEIGHTS = ROOT / "Runtime" / "L15Weights.hlsl"
# Name, label, lower, upper, default. Row order also defines the Unity validation fixture.
PARAMS = [
    ("_OpticalDepth", "叶肉厚度", 0.05, 1.8, 0.82),
    ("_Pigment", "色素浓度", 0, 1, 0.72),
    ("_FrontSkin", "正面表皮厚度", 0, 0.4, 0.08),
    ("_BackSkin", "背面表皮厚度", 0, 0.4, 0.26),
    ("_Absorption", "吸收系数", 0.25, 1.8, 1.0),
    ("_Scattering", "散射系数", 0.35, 2.5, 1.55),
    ("_Anisotropy", "散射各向异性 g", -0.2, 0.8, 0.25),
    ("_Roughness", "表面粗糙度", 0.24, 0.9, 0.48),
    ("_Ior", "折射率", 1.25, 1.65, 1.43),
]
DEFAULT = [p[4] for p in PARAMS]


def sample(count, seed):
    s = torch.quasirandom.SobolEngine(13, scramble=True, seed=seed).draw(count)
    vals = [lo+(hi-lo)*s[:, i+3] for i, (_, _, lo, hi, _) in enumerate(PARAMS)]
    angles = directions(2*s[:, 0]-1, s[:, 1], s[:, 2]*math.pi, *vals[:2])
    return torch.cat((angles, torch.stack(vals[2:]+[(s[:, 12] > 0.5).float()], -1)), -1)


def optical(x):
    mu, v, _, d, p, front, back, absorption, scatter, g, _, eta, reverse = x.split(1, -1)
    def path(u):
        return torch.rsqrt(1-(1-u.square())/eta.square())
    length = (path(mu)+path(v))*0.5
    near = torch.where(reverse > 0, back, front)*length
    far = torch.where(reverse > 0, front, back)*length
    # Transmission through the stack is invariant to layer reversal.
    near, far = (torch.where(mu < 0, torch.minimum(near, far), near),
                 torch.where(mu < 0, torch.maximum(near, far), far))
    a = absorption*d*length
    b = scatter*(1-g)*d*length
    return near, far, a, a*p, b


def encode(z):
    near, far, a, pigment, b = z
    return torch.cat((near*3-0.6, far*3-0.6, a.sqrt()-1, pigment.sqrt()-0.7, b.sqrt()-1.1), -1)


def bake():
    # Kd <= 1.925*1.8*1.8/0.6, Sd <= 2.5*1.2*1.8/0.6.
    v, u = torch.meshgrid(torch.linspace(0, 1, 16), torch.linspace(0, 1, 16), indexing="ij")
    k, s = torch.expm1(u*math.log(12)), torch.expm1(v*math.log(11))
    r, t = slab(k.clamp_min(1e-6), s, 1)
    r[:, 0] = s[:, 0]/(1+s[:, 0])
    t[:, 0] = 1/(1+s[:, 0])
    return torch.stack((r, t), -1).half()


def flux(z, atlas=None):
    near, far, a, pigment, b = z
    def skin(d):
        return slab(d.new_tensor([0.09, 0.07, 0.12]), 0.74, d)
    k = 0.065*a + pigment*a.new_tensor([1.32, 0.24, 1.86])
    if atlas is None:
        core = slab(k, b, 1)
    else:
        u = torch.log1p(k)/math.log(12)
        v = torch.log1p(b).expand_as(u)/math.log(11)
        uv = torch.stack((u, v), -1).reshape(1, 1, -1, 2)
        y = grid_sample(atlas.float().permute(2, 0, 1)[None], 2*uv-1, align_corners=True)
        core = y.reshape(2, *k.shape).unbind(0)
    return torch.cat(prepend(skin(near), prepend(core, skin(far))), -1)


def compose(x, rt):
    mu, v, lv, _, _, _, _, _, _, g, rough, eta, _ = x.split(1, -1)
    u = mu.abs()
    r, t = rt.chunk(2, -1)
    f0 = ((eta-1)/(eta+1)).square()
    def fresnel(c):
        return f0+(1-f0)*(1-c)**5
    gain = (1-fresnel(u))*(1-fresnel(v))*(0.86-0.15*g*lv)
    body = gain*(mu.relu()*r+(-mu).relu()*t)
    vh = ((1+lv)*0.5).clamp_min(1e-8).sqrt()
    nh = ((mu+v)/(2*vh)).clamp(0, 1)
    a2 = rough**4
    dist = a2/(1+(a2-1)*nh.square()).square()
    def smith_den(c):
        return c+(a2+(1-a2)*c.square()).sqrt()
    spec = mu.relu()*dist*fresnel(vh)/(smith_den(u)*smith_den(v))
    return body, body+spec


def evaluate(x, net, atlas):
    z = optical(x)
    rt = torch.stack((flux(z), net(encode(z)).clamp(0, 1), flux(z, atlas)))
    return compose(x, rt)


def fixtures():
    controls = [DEFAULT]
    for i, (_, _, lo, hi, _) in enumerate(PARAMS):
        for val in (lo, hi):
            controls.append(DEFAULT[:i]+[val]+DEFAULT[i+1:])
    return controls + [[row[j] for row in PARAMS] for j in (2, 3)]


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    x = sample(524288, SEED)
    # Keep the evaluation set uniform. Train additionally on hypercube faces and corners.
    edges = sample(131072, SEED+7)
    mix = torch.rand(len(edges), 9, generator=torch.Generator().manual_seed(SEED+9))
    for j, (_, _, lo, hi, _) in enumerate(PARAMS):
        prob = 0.34 if j == 1 else 0.15
        edges[mix[:, j]<prob, j+3] = lo
        edges[mix[:, j]>0.85, j+3] = hi
    x = torch.cat((x, edges))
    x = x[(x[:, 3]<0.85) | (x[:, 3]>1.05)]
    z = optical(x)
    target = flux(z)
    net = fit_mlp(16, encode(z), target, torch.ones_like(x[:, :1]), epochs=56)
    with torch.no_grad():
        val = sample(131072, SEED+4)
        zv = optical(val)
        pred = net(encode(zv)).clamp(0, 1)
        net.half().float()
        export(net, WEIGHTS, "L15")
        atlas = bake()
        atlas.numpy().tofile(OUT / "core.rg16")
        (OUT / "controls.f32").write_bytes(torch.tensor(fixtures(), dtype=torch.float32).numpy().tobytes())
        body, lit = evaluate(val, net, atlas)
        r, t = flux(zv).chunk(2, -1)
        inv = flux((zv[1], zv[0], *zv[2:]))[:, 3:]
        assert torch.allclose(inv, t, atol=1e-6) and (r+t <= 1.00001).all()
        groups = dict(full=val[:, 3]>0, gap=(val[:, 3]>=0.85)&(val[:, 3]<=1.05),
                      front=val[:, 0]>0, back=val[:, 0]<0, grazing=val[:, 0].abs()<0.1,
                      reversed=val[:, -1]>0)
        result = dict(train=len(x), test=len(val), seed=SEED, weights_sha256=weight_id(WEIGHTS),
                      quantization=metrics(net(encode(zv)).clamp(0, 1), pred))
        for key, y in (("body", body), ("lit", lit)):
            result[key] = {}
            for idx, name in enumerate(("network","lut"), 1):
                scores = {k: metrics(y[idx, m], y[0, m]) for k, m in groups.items()}
                result[key][name] = scores
                print(key, name, {k: round(v["nrmse"]*100, 3) for k,v in scores.items()})
        (OUT / "fit.json").write_text(json.dumps(result, indent=2)+"\n", encoding="utf-8")


if __name__ == "__main__":
    main()
