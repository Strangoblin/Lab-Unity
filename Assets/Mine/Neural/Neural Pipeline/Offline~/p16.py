"""P1.6. A light-only teacher, with co-registered soft regions and responses."""
from concurrent.futures import ProcessPoolExecutor
import itertools
import json

import p0
import numpy as np
from scipy.optimize import lsq_linear
import p12
import p13
import p14

OUT = p13.HERE / "results/P16"
WEIGHTS = OUT/"weights.json"
DEFAULT = (0,0,0)
HELD = (.5,-.5,.5)
NAMES = ["shade","key","glint","rim"]
# Two multiplicative modifications of forward radiance and two additive lobes.
TINT = np.array([[-.57,-.45,-.21],[.49,.29,.08],[.58,.43,.22],[.36,.24,.11]],"f")
GEO = [3,4,6,7,10]  # N.L, visible direct, N.V, N.H^6, sideways
RGB = [0,1,2]
C = [17,18,19]
SPECS = {
    "rgb": (RGB+C,"response"),
    "direct": ([4]+C,"response"),
    "region": (GEO+C,"region"),
    "surface": (GEO+C,"response"),
    "joint": (RGB+GEO+C,"response"),
    "image": (RGB+GEO+C,"image"),
    "delta": (RGB+GEO+C,"delta"),
    "color": (RGB+GEO+C,"color"),
}
POSES = [*p13.VIEWS[:3],*p13.TRAIN]


def ramp(x,a,b):
    t = np.clip((x-a)/(b-a),0,1)
    return t*t*(3-2*t)


def teacher(x,controls=DEFAULT):
    """Controls change only the threshold, lateral displacement and spread."""
    cut,shift,width = np.asarray(controls,"f").T
    mu,d,nv,half,side = x[:,[0,1,3,4,7]].T
    visible = ramp(d,.025,.16)
    band = ramp(d-.16*cut,.38,.50)
    peak = ramp(half+.27*shift*side+.14*width,.54,.72)
    edge = 1-ramp(nv,.12,.36)
    gates = np.column_stack((visible*(1-band),band,visible*peak,visible*edge))
    amp = np.column_stack((1-.45*d,.58+.42*d,.46+.54*half,.55+.45*mu))
    assert np.min(gates)>=0 and np.max(gates)<=1
    return gates,gates*amp


def compose(rgb,response,tint=TINT):
    return np.clip(radiance(rgb,response,tint),0,1)


def radiance(rgb,response,tint=TINT):
    return rgb*(1+response[:,:2]@tint[:2])+response[:,2:]@tint[2:]


def calibrate():
    """Optional diagnostic only. Freeze the four light maps; fit 12 color coefficients."""
    arts = np.vstack([p12.sheet("teacher")[:3],p13.sheet("train_teacher")])
    samples = []
    for pose,art in zip(POSES,arts):
        f = p13.capture(0,pose)
        fields = teacher(f.x)[1]
        valid = (~f.crease[f.mask] & (f.x[:,12]==0) & (f.x[:,1]>0)
                 & (art[f.mask].min(1)<240))
        samples.append(np.column_stack((fields[valid],f.rgb[valid],p13.decode(art[f.mask][valid]))))
    data = np.vstack(samples).astype("d")
    ridge = .002*len(data)
    colors = TINT.copy()
    for i in range(3):
        x = data[:,:4].copy()
        x[:,:2] *= data[:,4+i,None]
        y = data[:,7+i]-data[:,4+i]
        w = TINT[:,i]
        for _ in range(6):
            weight = np.minimum(1,.08/np.maximum(1e-6,abs(x@w-y)))
            gram = x.T@(weight[:,None]*x)+ridge*np.eye(4)
            rhs = x.T@(weight*y)+ridge*TINT[:,i]
            lower = np.linalg.cholesky(gram)
            opt = lsq_linear(lower.T,np.linalg.solve(lower,rhs),
                             bounds=([-.85,-.75,0,0],[0,.75,1,1]))
            assert opt.success
            w = opt.x
        colors[:,i] = w
    return dict(pixels=len(data),sources=p13.sources(),tint=colors.tolist())


def image_gradient(rgb,raw,goal):
    # Supervise the final clipped target with a linear, unclipped prediction.
    err = radiance(rgb,raw)-goal
    return np.column_stack(((err*rgb)@TINT[:2].T,err@TINT[2:].T))


def inputs(rgb,x,controls):
    return np.column_stack((rgb,x,np.broadcast_to(np.asarray(controls,"f"),(len(rgb),3))))


def training_data():
    # Never consult the artistic targets or their confidence maps.
    grid = np.array(list(itertools.product((-1,0,1),repeat=3)),"f")
    blocks = []
    excluded = []
    for i,pose in enumerate(POSES):
        f = p13.capture(0,pose)
        cls = f.x[:,8:].argmax(1)
        valid = np.flatnonzero(cls!=4)
        excluded.append(int((cls==4).sum()))
        rng = np.random.default_rng(1600+i)
        # Half uniform, half visible/direct/edge enriched to expose rare lobes.
        gates,_ = teacher(f.x)
        weights = 1+3*gates[:,2]+4*gates[:,3]+1.5*gates[:,0]
        p = weights[valid].astype("d")
        ix = np.r_[rng.choice(valid,8192),rng.choice(valid,8192,p=p/p.sum())]
        assert not (cls[ix]==4).any()
        controls = grid[rng.integers(len(grid),size=len(ix))]
        x,rgb = f.x[ix],f.rgb[ix]
        gates,response = teacher(x,controls)
        goal = compose(rgb,response)
        blocks.append(np.column_stack((inputs(rgb,x,controls),gates,response,goal)))
    data = np.vstack(blocks)
    assert data.shape==(147456,31) and np.isfinite(data).all() and sum(excluded)>0
    return data,excluded


def train_one(job):
    key,data = job
    columns,head = SPECS[key]
    x = np.ascontiguousarray(data[:,columns])
    labels = {"region":data[:,20:24],"response":data[:,24:28],"image":np.zeros((len(x),4),"f"),
              "delta":data[:,28:31]-data[:,:3],"color":data[:,28:31]}
    target = np.ascontiguousarray(labels[head])
    models = []
    def gradient(raw,t,idx):
        return image_gradient(data[idx,:3],raw,data[idx,28:31])
    for seed in p0.SEEDS:
        net = p0.fit(x,target,seed,width=p12.WIDTH,steps=p12.STEPS,
                     gradient=gradient if head=="image" else None)
        models.append([a.tolist() for a in net])
    print("fit",key,flush=True)
    return key,models


def contract():
    return dict(poses=POSES,lights=p13.LIGHTS,seeds=list(p0.SEEDS),width=p12.WIDTH,steps=p12.STEPS,
                specs={k:list(v) for k,v in SPECS.items()},tint=TINT.tolist(),teacher="band-glint-rim-v1",
                channels=NAMES,controls=["cut","shift","width"],held_material="hardware",
                features=["r","g","b",*p12.FEATURES,"cut","shift","width"])


def train():
    OUT.mkdir(exist_ok=True)
    data,excluded = training_data()
    with ProcessPoolExecutor(max_workers=3) as pool:
        models = dict(pool.map(train_one,[(k,data) for k in SPECS]))
    WEIGHTS.write_text(json.dumps(dict(contract=contract(),excluded=excluded,models=models),
                                  allow_nan=False),encoding="utf8")


def load():
    payload = json.loads(WEIGHTS.read_text(encoding="utf8"))
    assert payload["contract"]==contract() and set(payload["models"])==set(SPECS)
    models = {k:[[np.asarray(a,"f") for a in net] for net in nets]
              for k,nets in payload["models"].items()}
    assert all(len(v)==3 for v in models.values())
    return models


def predict(data,key,net):
    rgb = data[:,:3]
    if key=="forward":
        return rgb,None
    columns,head = SPECS[key]
    raw = p0.infer(data[:,columns],net)
    if head in ("region","response","image"):
        fields = np.clip(raw,0,1)
        return compose(rgb,fields),fields
    return np.clip(p14.candidate(head,raw,rgb),0,1),None


if __name__ == "__main__":
    train()
