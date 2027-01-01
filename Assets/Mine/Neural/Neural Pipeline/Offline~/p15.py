"""P1.5: train on one residual component at a time or all components at once."""
import json
from concurrent.futures import ProcessPoolExecutor
import p0
import numpy as np
from scipy.ndimage import find_objects, gaussian_filter

import p12
import p13
import p14
from p10_views import checksum

OUT = p13.HERE / "results/P15"
WEIGHTS = OUT / "weights.json"
PARTS = ["tone", "stable", "light", "detail"]
SIGMA = 3.0
# Dense MAC per pixel: 4*261, 1050, and 1056 for the P1.4 E control.
WIDTHS = {**dict.fromkeys(PARTS, 9), "joint":21, "staged":21, "sum":21}
# An additional control tests isolation without narrowing an individual network.
WIDTHS.update({"wide_"+k:24 for k in PARTS})


def design(f):
    return np.column_stack((f.rgb, f.x))


def fit_grade(samples):
    # One global per-channel affine residual, fitted only to the sampled lighthouse.
    x = np.vstack([f.rgb[ix] for f,ix in samples]).astype("d")
    y = np.vstack([f.truth[ix] for f,ix in samples])-x
    centered = x-x.mean(0)
    slope = (centered*y).sum(0)/(centered**2).sum(0)
    return np.stack((slope, y.mean(0)-slope*x.mean(0))).astype("f")


def smooth(f, signal, sigma):
    # Normalize each Gaussian within the visible object and material slot.
    pairs = f.ids.astype("i8") * 256 + f.slot
    labels = np.zeros(f.mask.shape, "i4")
    labels[f.mask] = np.unique(pairs, return_inverse=True)[1]+1
    plane = np.zeros((*f.mask.shape,3), "f")
    plane[f.mask] = signal
    result = np.empty_like(plane)
    for key,box in enumerate(find_objects(labels), 1):
        valid = labels[box]==key
        tile = np.zeros((*valid.shape,4), "f")
        tile[valid,:3] = plane[box][valid]
        tile[valid,3] = 1
        blur = gaussian_filter(tile, (sigma,sigma,0), mode="constant")[valid]
        result[box][valid] = blur[:,:3]/blur[:,3:]
    return result[f.mask]


def decompose(trio, grade, sigma=SIGMA):
    assert len(trio)==3 and all(np.array_equal(getattr(f,k),getattr(trio[0],k))
        for f in trio[1:] for k in ("mask","depth","slot","ids","base"))
    tone = [f.rgb*grade[0]+grade[1] for f in trio]
    residual = [f.truth-f.rgb-t for f,t in zip(trio,tone)]
    low = [smooth(f,r,sigma) for f,r in zip(trio,residual)]
    stable = np.mean(low, axis=0)
    layers = [np.stack((t,stable,l-stable,r-l),axis=1) for t,l,r in zip(tone,low,residual)]
    for f,y in zip(trio,layers):
        assert np.max(abs(f.rgb+y.sum(1)-f.truth)) < 1e-6
    return layers


def training_data():
    samples = list(p13.training_samples())
    grade = fit_grade(samples)
    labels = [None]*9
    for view in range(3):
        group = samples[view::3]
        for n,y in enumerate(decompose([f for f,_ in group], grade)):
            labels[view+3*n] = y[group[n][1]]
    x = np.vstack([design(f)[ix] for f,ix in samples])
    y = np.vstack(labels)
    assert x.shape==(147456,17) and y.shape==(len(x),4,3)
    assert np.isfinite(y).all()
    return x,y,grade


def fit_task(task):
    key,x,y = task
    part = key.removeprefix("wide_")
    target = np.ascontiguousarray(y[:,PARTS.index(part)] if part in PARTS else y.reshape(len(x),12))
    nets = []
    for seed in p0.SEEDS:
        step = 0

        def gradient(raw,t,ids):
            nonlocal step
            if key=="sum":
                # Same weights and schedule as joint. Only the sum is supervised.
                error = (raw-t).reshape(-1,4,3).sum(1)
                return np.tile(np.clip(error,-p14.HUBER,p14.HUBER),(1,4))
            grad = np.clip(raw-t,-p14.HUBER,p14.HUBER)
            if key=="staged":
                active = 1+step*4//p12.STEPS
                grad[:,3*active:] = 0
                step += 1
            return grad

        net = p0.fit(x,target,seed,width=WIDTHS[key],steps=p12.STEPS,gradient=gradient)
        nets.append([a.tolist() for a in net])
    print("Fit",key,flush=True)
    return key,nets


def contract():
    return dict(sources=p13.sources(), seeds=list(p0.SEEDS), inputs=p14.contract()["inputs"][:17],
                steps=p12.STEPS, widths=WIDTHS, parts=PARTS, sigma=SIGMA, huber=p14.HUBER)


def train():
    OUT.mkdir(exist_ok=True)
    x,y,grade = training_data()
    print("Training-only grade",grade,flush=True)
    with ProcessPoolExecutor(max_workers=3) as pool:
        jobs = [(k,x,y) for k in WIDTHS]
        # Finish the isolated controls first, then compare the joint objectives.
        models = dict(pool.map(fit_task,[job for job in jobs if job[0].removeprefix("wide_") in PARTS]))
        models.update(pool.map(fit_task,[job for job in jobs if job[0] in ("joint","staged","sum")]))
    payload = dict(contract=contract(),grade=grade.tolist(),models=models)
    WEIGHTS.write_text(json.dumps(payload,allow_nan=False),encoding="utf8")


def load():
    payload = json.loads(WEIGHTS.read_text(encoding="utf8"))
    assert payload["contract"]==contract() and set(payload["models"])==set(WIDTHS)
    models = {k:[[np.array(a,"f") for a in net] for net in nets]
              for k,nets in payload["models"].items()}
    assert all(len(nets)==len(p0.SEEDS) for nets in models.values())
    old = p14.load()
    models.update(E=old["E"], H=old["H"])
    return models, np.array(payload["grade"],"f")


def predictions(f,models,grade,seed):
    x = design(f)
    for name,prefix in (("split",""),("wide","wide_")):
        yield name,np.stack([p0.infer(x,models[prefix+k][seed]) for k in PARTS],axis=1)
    for name in ("joint","staged"):
        yield name,p0.infer(x,models[name][seed]).reshape(-1,4,3)
    # The four unconstrained outputs in sum have no individual meaning.
    yield "sum",p0.infer(x,models["sum"][seed]).reshape(-1,4,3).sum(1)
    yield "E",p0.infer(x,models["E"][seed])
    yield "H",p13.predict(f,"direct",models["H"][seed])-f.rgb
    yield "grade",f.rgb*grade[0]+grade[1]
    yield "forward",np.zeros_like(f.rgb)


if __name__=="__main__":
    train()
