"""Supervision comes exclusively from paired, finished 8-bit images."""
from pathlib import Path
from concurrent.futures import ProcessPoolExecutor
import json
import hashlib
import p0
import numpy as np
from PIL import Image

OUT=Path(__file__).resolve().parent/"results/P111"
DATA=OUT/"data"
NET=OUT/"weights.json"
SEEDS=p0.SEEDS
KEYS=("full","coords","labels","plain","geometry")
WIDTH=64
STEPS=14000


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def design(x,key):
    z=np.zeros((len(x),24),"f")
    z[:,:12]=x[:,:12]
    if key in ("full","labels"):
        z[:,12:20]=x[:,12:20]
    if key in ("full","coords"):
        z[:,20:24]=x[:,20:24]
    if key=="geometry":
        z[:,12:]=x[:,24:36]
    return z


def read_frame(row,steps,side):
    folder=DATA/("%02d"%row["id"])
    for name,expected in row["files"].items():
        assert digest(folder/name)==expected,name
    with np.load(folder/"features.npz") as a:
        assert set(a.files)=={"features","index"}
        x,ix=a["features"],a["index"]
    rng=np.random.default_rng(411+row["id"])
    def read(step):
        with Image.open(folder/("%03d.png"%step)) as im:
            assert im.size==(side,side) and im.mode=="RGB"
            return np.asarray(im).reshape(-1,3)[ix].astype("f")
    off=read(0)
    blocks=[]
    for step in steps[1:]:
        delta=read(step)-off
        # Sampling is shared across all ablations. No access to class or gate masks.
        hot=np.flatnonzero(abs(delta).max(1)>=5)
        uniform=rng.integers(0,len(ix),2400 if len(hot) else 3600)
        take=np.concatenate((uniform,rng.choice(hot,1200))) if len(hot) else uniform
        features=x[take]
        t=step/100
        features[:,11]=2*t-1
        y=delta[take]/(255*t)
        blocks.append(np.column_stack([features,np.sign(y)*np.sqrt(abs(y))]))
    return np.vstack(blocks)


def fit(job):
    key,seed=job
    samples=np.load(DATA/"samples.npy",mmap_mode="r")
    z=design(samples,key)
    y=np.ascontiguousarray(samples[:,36:])
    net=p0.fit(z,y,seed,width=WIDTH,steps=STEPS,
               gradient=lambda raw,target,ids:np.clip(raw-target,-.10,.10))
    print("trained",key,seed,flush=True)
    return [v.tolist() for v in net]


def train():
    manifest=json.loads((OUT/"pairs.json").read_text(encoding="utf8"))
    assert not set(manifest["steps"]) & {25,75}
    data=np.vstack([read_frame(r,manifest["steps"],manifest["side"]) for r in manifest["frames"]])
    assert data.shape==(len(manifest["frames"])*6*3600,39) and np.isfinite(data).all()
    np.save(DATA/"samples.npy",data)
    jobs=[(k,s) for s in SEEDS for k in KEYS]
    models={k:[] for k in KEYS}
    with ProcessPoolExecutor(4) as pool:
        for (k,_),net in zip(jobs,pool.map(fit,jobs),strict=True):
            models[k].append(net)
    wt=dict(seeds=SEEDS,width=WIDTH,steps=STEPS,models=models,samples=len(data),
            source=manifest["source"],pairs=digest(OUT/"pairs.json"),train=hashlib.sha256(Path(__file__).read_text(encoding="utf8").encode()).hexdigest())
    NET.write_text(json.dumps(wt,allow_nan=False,separators=(",",":")),encoding="utf8")
    return wt


def load():
    wt=json.loads(NET.read_text(encoding="utf8"))
    assert wt["pairs"]==digest(OUT/"pairs.json")
    return wt


if __name__=="__main__":
    train()
