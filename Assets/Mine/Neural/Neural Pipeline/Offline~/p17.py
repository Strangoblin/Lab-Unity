"""P1.7. Authored highlight strokes in a half-vector frame. The layers are optional."""
from concurrent.futures import ProcessPoolExecutor
import json
import p0
import numpy as np

import p12
import p13
import p16
from p10_views import checksum

HERE = p13.HERE
OUT = HERE/"results/P17"
STYLES = json.loads((HERE/"p17_styles.json").read_text(encoding="utf8"))
CALIBRATION = json.loads((p16.OUT/"report.json").read_text(encoding="utf8"))["calibration"]
TINT = np.asarray(CALIBRATION["tint"],"f")
WEIGHTS = OUT/"weights.json"
SIZE = 192
RANGE = .72
HELD = (.55,-.4)
STEPS = p12.STEPS
WIDTH = 32
MODES = ["legacy","plane","aligned","atlas","merged"]


def stroke(x,y,line,width):
    # A tapered brush dragged along the authored path. Coordinates are tangent
    # projections of the shading normal, independent of frame resolution.
    result = np.zeros_like(x)
    for i,((a,b),(c,d)) in enumerate(zip(line,line[1:])):
        u,v = c-a,d-b
        t = np.clip(((x-a)*u+(y-b)*v)/(u*u+v*v),0,1)
        radius = width*(.10+.9*np.maximum(0,np.sin(np.pi*(i+t)/(len(line)-1)))**.72)
        dist = np.hypot(x-a-t*u,y-b-t*v)
        result = np.maximum(result,p16.ramp(radius-dist,-.014,.014))
    return result


def raster_style(style):
    axis = np.linspace(-RANGE,RANGE,SIZE,dtype="f")
    x,y = np.meshgrid(axis,axis)
    layers = []
    for layer in STYLES[style]["layers"]:
        marks = [stroke(x,y,s,w) for s,w in zip(layer["strokes"],layer["widths"],strict=True)]
        layers.append(np.maximum.reduce(marks))
    return np.rint(np.stack(layers,axis=-1)*255).astype("u1")


TABLES = {k:raster_style(k) for k in STYLES}


def lookup(style,uv):
    table = TABLES[style]
    x,y = np.clip((uv/RANGE+1)*(.5*(SIZE-1)),0,SIZE-1).T
    a,b = np.minimum(x.astype(int),SIZE-2),np.minimum(y.astype(int),SIZE-2)
    u,v = (x-a)[:,None],(y-b)[:,None]
    return (((1-u)*(1-v)*table[b,a]+u*(1-v)*table[b,a+1]+
             (1-u)*v*table[b+1,a]+u*v*table[b+1,a+1])/255).astype("f")


def frame(f,pose):
    angle,height = np.deg2rad(p13.LIGHTS[pose[2]])
    light = np.array([np.sin(angle)*np.cos(height),np.sin(height),np.cos(angle)*np.cos(height)])
    half = np.asarray(f.cam["n"])+light
    half /= np.linalg.norm(half)
    axis = np.asarray(f.cam["u"])
    axis = axis-half*(axis@half)
    axis /= np.linalg.norm(axis)
    uv = f.normal@np.stack((axis,np.cross(half,axis))).T
    assert np.max(abs(f.x[:,4]-np.maximum(0,f.normal@half)**6))<2e-5
    return uv.astype("f")


def warp(uv,controls):
    shift,size = np.asarray(controls,"f").T
    return np.column_stack((uv[:,0]-.26*shift,uv[:,1]))/np.asarray(1+.38*size,"f").reshape(-1,1)


def eligibility(f,style):
    weights = np.asarray(STYLES[style]["materials"],"f")[f.x[:,8:].argmax(1)]
    return weights*p16.ramp(f.x[:,1],.025,.16)*(f.x[:,4]>0)


def base(f):
    # Frozen P1.6 art-calibrated diffuse + rim, explicitly remove its glint.
    fields = p16.teacher(f.x)[1]
    fields[:,2] = 0
    return p16.compose(f.rgb,fields,TINT)


def features(f,uv,controls,mode):
    if mode in ("legacy","plane"):
        values = f.x[:,[0,1,3,4,7]] if mode=="legacy" else uv
        return np.column_stack((values,np.broadcast_to(np.asarray(controls,"f"),(len(uv),2))))
    return warp(uv,controls)


def compose(under,style,values,amount=1):
    layers = STYLES[style]["layers"]
    colors = np.asarray([l["color"] for l in layers],"f")
    return np.clip(under+(values*amount)@colors[:values.shape[1]],0,1)


def sample(style,x,y,rng):
    # Same positive enrichment for each data source; no validation views.
    pos = np.flatnonzero(y.max(1)>.1)
    assert len(pos)>128
    ix = np.r_[rng.integers(len(x),size=98304),rng.choice(pos,size=49152)]
    return x[ix],y[ix]


def jobs():
    frames = []
    for i,pose in enumerate(p16.POSES):
        f = p13.capture(0,pose)
        uv = frame(f,pose)
        rng = np.random.default_rng(870+i)
        ctrl = rng.choice(np.array([-1,0,1],"f"),size=(len(uv),2))
        frames.append((f,uv,ctrl))
    for style in STYLES:
        a,b = [],[]
        for f,uv,ctrl in frames:
            ok = eligibility(f,style)>.1
            a.append(np.column_stack((f.x[:,[0,1,3,4,7]],uv,ctrl,warp(uv,ctrl)))[ok])
            b.append(lookup(style,warp(uv[ok],ctrl[ok])))
        x,y = sample(style,np.vstack(a),np.vstack(b),np.random.default_rng(171))
        yield style,"legacy",x[:,[0,1,2,3,4,7,8]],y
        yield style,"plane",x[:,5:9],y
        yield style,"aligned",x[:,9:],y
        rng = np.random.default_rng(172)
        q = rng.uniform(-RANGE,RANGE,(200000,2)).astype("f")
        x,y = sample(style,q,lookup(style,q),rng)
        yield style,"atlas",x,y
        if y.shape[1]>1:
            yield style,"merged",x,y.max(1,keepdims=True)


def train_one(job):
    style,mode,x,y = job
    nets = []
    for seed in p0.SEEDS:
        net = p0.fit(np.ascontiguousarray(x),y,seed,width=WIDTH,steps=STEPS)
        nets.append([a.tolist() for a in net])
    print(style,mode,flush=True)
    return style,mode,nets


def contract():
    return dict(styles=STYLES,size=SIZE,extent=RANGE,steps=STEPS,width=WIDTH,seeds=list(p0.SEEDS),
                calibration=CALIBRATION,poses=p16.POSES,lights=p13.LIGHTS)


def train():
    OUT.mkdir(exist_ok=True)
    data = {s:{} for s in STYLES}
    with ProcessPoolExecutor(max_workers=3) as pool:
        for s,k,nets in pool.map(train_one,jobs()):
            data[s][k] = nets
    WEIGHTS.write_text(json.dumps(dict(contract=contract(),models=data),allow_nan=False),encoding="utf8")


def load():
    data = json.loads(WEIGHTS.read_text())
    assert data["contract"]==contract()
    return {s:{k:[[np.asarray(a,"f") for a in net] for net in nets] for k,nets in groups.items()}
            for s,groups in data["models"].items()}


def predict(f,uv,controls,style,key,net):
    coords = warp(uv,controls)
    weight = eligibility(f,style)[:,None]
    if key=="target":
        return weight*lookup(style,coords)
    if key=="round":
        return weight*p16.ramp(f.x[:,4:5],.54,.72)
    x = features(f,uv,controls,key)
    if key in ("aligned","atlas","merged"):
        # No extrapolation beyond the authored square.
        weight = weight*(abs(coords).max(1,keepdims=True)<=RANGE)
    return weight*np.clip(p0.infer(x,net),0,1)


if __name__=="__main__":
    train()
