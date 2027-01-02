"""P2.0 final-image study. Training reads only 100.png and the input buffers."""
from concurrent.futures import ProcessPoolExecutor
import hashlib
import json
from pathlib import Path
import p0  # set BLAS threads before NumPy starts
import numpy as np
from PIL import Image
from p11_cards import encode

HERE=Path(__file__).resolve().parent
SOURCE=HERE/"results/P111"
OUT=HERE/"results/P20"
SEEDS=p0.SEEDS
BATCH=512
STEPS=14000
COUNT=16384
WIDTH=64
SIDE=512
# 3 scenes x 3 views x 3 light directions. Lighthouse has another 9 images.
GRID=list(range(20,47))
GROUPS={
    "all":list(range(9))+GRID,
    "grid":GRID,
    "oneLight":[i for i in GRID if (i-20)%9<3],
    "oneView":GRID[::3],
    "few":GRID[::9],
}


def sha(path):
    # Git may check out the manifest with CRLF or LF. Hash normalized text.
    data=path.read_text(encoding="utf8").encode() if path.suffix==".json" else path.read_bytes()
    return hashlib.sha256(data).hexdigest()


def source():
    data=json.loads((SOURCE/"pairs.json").read_text(encoding="utf8"))
    assert data["side"]==SIDE
    assert [r["id"] for r in data["frames"]]==GROUPS["all"]
    for r in data["frames"]:
        i=r["id"]
        assert r["scene"]<3
        if i in GRID:
            s,t=divmod(i-20,9)
            assert r["scene"]==s and r["pose"][:3]==[[29,-68,148][t%3],[28,18,37][t%3],[0,2,1][t//3]]
    return data["frames"]


def design(base,labels,geometry,index):
    """No chart, opacity, style tag, scene identifier, screen position or BaseColor."""
    rgb=encode(base[:,:3]*.5).astype("f")/255
    # One local feature at native resolution. Padding matches the white sky.
    canvas=np.ones((SIDE*SIDE,3),"f")
    canvas[index]=rgb
    pad=np.pad(canvas.reshape(SIDE,SIDE,3),((1,1),(1,1),(0,0)),constant_values=1)
    y,x=np.divmod(index.astype(int),SIDE)
    edge=np.maximum.reduce([abs(pad[y+v,x+u]-rgb).max(1) for v,u in ((0,1),(2,1),(1,0),(1,2))])
    a=np.column_stack((base,labels,geometry,edge))
    assert a.shape==(len(index),32) and np.isfinite(a).all()
    return a,rgb


def indices(i,n):
    return np.random.default_rng(1024+i).choice(n,COUNT,replace=False)


def sample(row):
    folder=SOURCE/"data"/("%02d"%row["id"])
    for name in ("features.npz","100.png"):
        assert sha(folder/name)==row["files"][name]
    with np.load(folder/"features.npz") as d:
        x,index=d["features"],d["index"]
    with Image.open(folder/"100.png") as img:
        assert img.size==(SIDE,SIDE) and img.mode=="RGB"
        y=np.asarray(img).reshape(-1,3)[index].astype("f")/255
    a,rgb=design(x[:,:11],x[:,12:20],x[:,24:36],index)
    idx=indices(row["id"],len(a))
    return np.column_stack((a[idx],(y[idx]-rgb[idx])))


def collect():
    rows=source()
    data=np.stack([sample(row) for row in rows])
    assert data.shape==(36,COUNT,35)
    return data


def subset(data,group):
    return data[[GROUPS["all"].index(i) for i in GROUPS[group]]].reshape(-1,data.shape[-1])


def fit(limited,seed,dense=None,schedule=None):
    """Adam throughout. Switching supervision changes the batch source only."""
    rng=np.random.default_rng(seed)
    params=[]
    for a,b in [(32,WIDTH),(WIDTH,WIDTH),(WIDTH,9)]:
        params.extend([(rng.standard_normal((a,b))*np.sqrt(1/a)).astype("f"),np.zeros(b,"f")])
    w,b,v,c,u,d=params
    m,s=[[np.zeros_like(p) for p in params] for _ in range(2)]
    # Pretraining and interleaved runs see the exact same two batch streams.
    streams=[np.random.default_rng(seed),np.random.default_rng(seed+2000)]
    assert limited.shape[1]==35
    if schedule is not None:
        assert len(schedule)==STEPS and dense.shape[1] in (35,41)
    for t in range(1,STEPS+1):
        extra=schedule is not None and schedule[t-1]
        pool=dense if extra else limited
        batch=pool[streams[int(extra)].integers(len(pool),size=BATCH)]
        a=batch[:,:32]
        h=np.maximum(a@w+b,0)
        k=np.maximum(h@v+c,0)
        raw=k@u+d
        # A direct RGB residual is always supervised. The other six rows
        # have no gradient unless an explicit 3D label was supplied.
        e=np.zeros_like(raw)
        cols=batch.shape[1]-32
        e[:,:cols]=np.clip(raw[:,:cols]-batch[:,32:],-.10,.10)/BATCH
        e[:,3:]*=.35
        dk=(e@u.T)*(k>0)
        dh=(dk@v.T)*(h>0)
        grads=(a.T@dh,dh.sum(0),h.T@dk,dk.sum(0),k.T@e,e.sum(0))
        lr=(.004 if t<=STEPS*3//4 else .001)*np.sqrt(1-.999**t)/(1-.9**t)
        for i,(p,g) in enumerate(zip(params,grads)):
            m[i]=.9*m[i]+.1*g
            s[i]=.999*s[i]+.001*g*g
            p-=lr*m[i]/(np.sqrt(s[i])+1e-8)
    assert all(np.isfinite(a).all() for a in params)
    return params


def save(folder,models,**info):
    arrays={f"{key}_{seed}_{i}":arr for (key,seed),params in models.items() for i,arr in enumerate(params)}
    np.savez_compressed(folder/"weights.npz",**arrays)
    record=dict(steps=STEPS,batch=BATCH,width=WIDTH,perFrame=COUNT,seeds=SEEDS,
                groups=GROUPS,images=sha(SOURCE/"pairs.json"),weights=sha(folder/"weights.npz"),**info)
    (folder/"training.json").write_text(json.dumps(record,ensure_ascii=False,indent=1)+"\n",encoding="utf8")


def load(folder=OUT):
    info=json.loads((folder/"training.json").read_text(encoding="utf8"))
    assert info["images"]==sha(SOURCE/"pairs.json") and info["weights"]==sha(folder/"weights.npz")
    with np.load(folder/"weights.npz") as params:
        return {key:[[params[f"{key}_{seed}_{i}"] for i in range(6)] for seed in SEEDS]
                for key in info["methods"]}


def worker(job):
    key,seed=job
    data=np.load(OUT/"cache/samples.npy",mmap_mode="r")
    net=fit(subset(data,key),seed)
    print(key,seed,flush=True)
    return net


def train():
    (OUT/"cache").mkdir(exist_ok=True,parents=True)
    np.save(OUT/"cache/samples.npy",collect())
    jobs=[(k,s) for s in SEEDS for k in GROUPS]
    with ProcessPoolExecutor(4) as pool:
        models=dict(zip(jobs,pool.map(worker,jobs),strict=True))
    save(OUT,models,methods=list(GROUPS))
    load()


if __name__=="__main__":
    train()
