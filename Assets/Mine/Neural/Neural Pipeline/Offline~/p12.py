"""P1.2: multi-view supervision of illumination residuals and local paint contrast."""
import json
import subprocess
from types import SimpleNamespace

import p0
import numpy as np
from PIL import Image
from scipy.ndimage import maximum_filter, minimum_filter, gaussian_filter
from p10_views import checksum, rms
from p11_cards import decode, encode
from p12_source import HERE, OUT, S, VIEWS, TRANSFER, script

JS = script()+(HERE/"p12_surface.js").read_text(encoding="utf8")
FEATURES = ["nl","direct","up","nv","nh6","sky","blocked","side",
            "water","mineral","foliage","paint","hardware","timber"]
MODES = ["shared","material"]
STEPS,WIDTH = 4200,24
DEFAULT = [.85,.8,.58]
WEIGHTS = OUT/"weights.json"


def capture(scene,pose,size=(S,S),*,recolor=False,turn=0):
    w,h = size
    js = JS+"""
    const scene=makeScene(%d), pose=%s;
    if(%d)scene.colors=scene.colors.map(([r,g,b])=>[g,b,r]);
    pose[0]-=%f;
    lights[pose[2]][0]-=%f;
    const f=surface(scene,pose,%d,%d);
    const screen=Float32Array.from(f.index,k=>daub(k%%f.cam.w/f.cam.scale,Math.floor(k/f.cam.w)/f.cam.scale));
    process.stdout.write(JSON.stringify(f.cam)+'\\n');
    for(const v of [f.depth,f.x,f.marks,f.base,f.forward,screen,f.slot])process.stdout.write(Buffer.from(v.buffer));
    """%(scene,json.dumps(pose),int(recolor),turn,turn,w,h)
    header,_,data = subprocess.check_output(["node","-"],input=js.encode()).partition(b"\n")
    depth = np.frombuffer(data,"<f4",count=w*h).reshape(h,w)
    mask = depth>-90
    n = mask.sum()
    assert n>8192
    values = np.frombuffer(data,"<f4",offset=4*w*h,count=22*n)
    assert np.isfinite(values).all()
    x,marks,base,forward,screen = np.split(values,[14*n,15*n,18*n,21*n])
    slot = np.frombuffer(data,"u1",offset=4*(w*h+22*n))
    assert len(slot)==n
    crease = maximum_filter(depth,3)-minimum_filter(depth,3)>.105
    return SimpleNamespace(mask=mask,depth=depth,cam=json.loads(header),x=x.reshape(n,14),
        marks=marks,screen=screen,base=base.reshape(n,3),rgb=forward.reshape(n,3),slot=slot,crease=crease)


def sheet(name):
    image = np.asarray(Image.open(OUT/(name+".png")).convert("RGB"))
    assert image.shape==(2*S,3*S,3)
    return image.reshape(2,S,3,S,3).transpose(0,2,1,3,4).reshape(6,S,S,3)


def target(f,teacher):
    # Reject backgrounds, reduce dependence on displaced ink/silhouettes.
    valid = (teacher.min(2)<240)&f.mask
    slots = np.full(f.mask.shape,-1)
    slots[f.mask] = f.slot
    interior = (minimum_filter(slots,5)==maximum_filter(slots,5)) & ~f.crease
    f.quality = (valid[f.mask]*np.where(interior[f.mask],1,.15)).astype('f')
    f.truth = decode(teacher[f.mask])
    ratio = np.clip(np.log2((f.truth+.008)/(f.rgb+.008)),-2.7,2.4)
    # Local, within-material variation of the teacher residual. Only its
    # amplitude is supervised. Phase at inference is defined in 3D.
    tone = ratio.mean(1)
    amp = np.zeros_like(tone)
    for m in np.unique(f.slot):
        ids = f.slot==m
        a = np.zeros((*f.mask.shape,3),'f')
        a[f.mask] = np.column_stack((np.ones(len(tone)),tone,tone*tone))*(ids*f.quality)[:,None]
        g = gaussian_filter(a,(3,3,0))[f.mask][ids]
        mean,sq = (g[:,1:]/np.maximum(g[:,:1],1e-5)).T
        amp[ids] = np.sqrt(np.maximum(0,sq-mean*mean))
    f.labels = np.column_stack((ratio,np.clip(amp,0,.78)))


def match(a,b):
    # Nearest visible sample, same mesh slot, compatible depth and orientation.
    ca,cb = a.cam,b.cam
    y,x = np.nonzero(a.mask & ~a.crease)
    pos = np.column_stack(((x-ca["ox"])/ca["scale"],(y-ca["oy"])/ca["scale"],a.depth[y,x])) @ np.array(
        [ca["u"],ca["v"],ca["n"]])
    xx = np.rint((pos@cb["u"])*cb["scale"]+cb["ox"]).astype(int)
    yy = np.rint((pos@cb["v"])*cb["scale"]+cb["oy"]).astype(int)
    ok = (xx>=0)&(xx<cb["w"])&(yy>=0)&(yy<cb["h"])
    xx,yy = xx[ok],yy[ok]
    ia = (np.cumsum(a.mask).reshape(a.mask.shape)-1)[y[ok],x[ok]]
    ib = (np.cumsum(b.mask).reshape(b.mask.shape)-1)[yy,xx]
    keep = b.mask[yy,xx]&~b.crease[yy,xx]&(np.abs(b.depth[yy,xx]-pos[ok]@cb["n"])<.018)
    keep &= (a.slot[ia]==b.slot[ib]) & (np.abs(a.x[ia,2]-b.x[ib,2])<.08)
    return ia[keep],ib[keep]


def consensus(frames):
    stats = []
    quality = [f.quality.copy() for f in frames]
    for i,a in enumerate(frames):
        for j,b in enumerate(frames[:i]):
            ia,ib = match(a,b)
            good = (a.quality[ia]>.9)&(b.quality[ib]>.9)
            ia,ib = ia[good],ib[good]
            if not len(ia):
                continue
            diff = a.labels[ia,:3]-b.labels[ib,:3]
            err = np.mean(np.abs(diff),1)
            weight = np.maximum(.25,1/(1+(err/.85)**2))
            np.minimum.at(quality[i],ia,weight)
            np.minimum.at(quality[j],ib,weight)
            stats.append(dict(pair=[j,i],count=len(ia),median_abs_ev=float(np.median(err)),
                              over_one_ev=float(np.mean(err>1))))
    return quality,stats


def inputs(x,mode):
    if mode=="shared":
        x = x.copy()
        x[:,8:] = 0
    return x


def train():
    rng = np.random.default_rng(120)
    frames = []
    images = sheet("teacher")
    for i,pose in enumerate(VIEWS[:5]):
        f = capture(0,pose)
        assert np.array_equal(encode(f.rgb),sheet("forward")[i][f.mask])
        target(f,images[i])
        frames.append(f)
    weights,pairs = consensus(frames)
    samples = []
    for f,q in zip(frames,weights):
        # Temper the dominance of the large water surface and white tower.
        groups = f.x[:,8:].argmax(1)
        p = q.astype(float)/np.sqrt(np.bincount(groups)[groups])
        ids = rng.choice(len(p),32768,p=p/p.sum())
        samples.append(np.column_stack((f.x[ids],f.labels[ids],f.rgb[ids],f.truth[ids])))
    data = np.vstack(samples)
    def objective(y,t,ids):
        # The color buffers participate in the loss, never the input tensor.
        # Add linear error to the robust exposure loss to retain bright planes.
        gradient = np.clip(y-t,-.55,.55)
        pred = data[ids,18:21]*np.exp2(np.minimum(y[:,:3],3))
        gradient[:,:3] += 6*np.log(2.)*np.clip(pred-data[ids,21:24],-.45,.45)*np.minimum(pred,1)
        return gradient
    models = {}
    for mode in MODES:
        models[mode] = []
        for seed in p0.SEEDS:
            net = p0.fit(inputs(data[:,:14],mode),data[:,14:18],seed,width=WIDTH,steps=STEPS,gradient=objective)
            models[mode].append([p.tolist() for p in net])
            print(mode,seed,flush=True)
    result = dict(features=FEATURES,source=checksum(OUT/"teacher.png"),seeds=p0.SEEDS,width=WIDTH,
        steps=STEPS,poses=VIEWS[:5],pairs=pairs,models=models)
    WEIGHTS.write_text(json.dumps(result,allow_nan=False),encoding="utf8")


def load():
    data = json.loads(WEIGHTS.read_text())
    assert data["source"]==checksum(OUT/"teacher.png") and data["features"]==FEATURES
    return {k:[[np.array(w,'f') for w in net] for net in nets] for k,nets in data["models"].items()}


def compose(rgb,raw,marks,controls=DEFAULT):
    strength,tint,brush = controls
    tone = raw[:,:3].mean(1,keepdims=True)
    chroma = np.clip(raw[:,:3]-tone,-.78,.78)*tint
    grain = np.clip(raw[:,3:4],0,.65)*marks[:,None]*brush
    ev = np.clip(tone+chroma+grain,-2.35,1.65)
    return np.clip(rgb*np.exp2(ev*strength),0,1)


def evaluate(f,net,mode="material",controls=DEFAULT):
    raw = p0.infer(inputs(f.x,mode),net)
    return compose(f.rgb,raw,f.marks,controls)


if __name__=="__main__":
    train()
