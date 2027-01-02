"""Learn a colour stroke field at two, three or seven artistic anchor points. No test views or t values."""
from concurrent.futures import ProcessPoolExecutor
import p110 as b
from p110 import p,np,json,STOPS,SEEDS,ThreadPoolExecutor
import p0

STEPS=14000
WIDTH=64


def sample(row):
    f=b.run(dict(**row,train=True,stops=STOPS,size=b.S))
    z=f.features
    original=np.random.default_rng(317+row["id"])
    extra=np.random.default_rng(1987+row["id"])
    blocks=[]
    for m in range(8):
        ix=np.flatnonzero(z[:,3]==m)
        if not len(ix):continue
        for j,t in enumerate(STOPS):
            rng=original if t in (0,.5,1) else extra
            rgb=getattr(f,"target%d"%j)
            active=ix[np.max(rgb[ix],axis=1)>.02]
            # Uniform in class, plus an equal quota of high contrast marks.
            chosen=np.concatenate([rng.choice(ix,600),rng.choice(active if len(active) else ix,600)])
            blocks.append(np.column_stack([z[chosen],np.full(len(chosen),t,"f"),rgb[chosen]]))
    return np.vstack(blocks)


def design(z,t):
    x=np.zeros((len(z),12),"f")
    x[:,:3]=z[:,:3]
    x[:,3]=2*t-1
    x[np.arange(len(z)),4+z[:,3].astype(int)]=1
    return x


def fit(job):
    data,seed,anchors=job
    if anchors==2:
        data=data[np.isin(data[:,4],[0,1])]
    elif anchors==3:
        data=data[np.isin(data[:,4],[0,.5,1])]
    # Equalize class counts across scenes. Grain, local chart coordinates and t
    # are the only continuous inputs. Supervise the brush before opacity.
    rng=np.random.default_rng(48)
    z=data[np.concatenate([rng.choice(np.flatnonzero(data[:,3]==m),48000) for m in range(8)])]
    x=design(z,z[:,4])
    target=np.sqrt(np.ascontiguousarray(z[:,5:]))
    def grad(y,truth,idx):
        # Negative output represents empty space only for a zero target.
        error=np.where((truth==0)&(y<0),0,y-truth)
        return np.clip(error,-.12,.12)
    net=p0.fit(x,target,seed,width=WIDTH,steps=STEPS,gradient=grad)
    print(seed,anchors,"anchors",flush=True)
    return [v.tolist() for v in net]


def train():
    rows=p.training_rows("all")
    sig=b.signature()
    with ThreadPoolExecutor(4) as pool:
        data=np.vstack(list(pool.map(sample,rows)))
    print("captured",len(data),flush=True)
    with ProcessPoolExecutor(3) as pool:
        models=list(pool.map(fit,[(data,seed,mid) for mid in (7,3,2) for seed in SEEDS]))
    assert sig==b.signature()
    net=dict(signature=sig,seeds=SEEDS,stops=STOPS,width=WIDTH,steps=STEPS,
             samples=np.bincount(data[:,3].astype(int)).tolist(),frames=[r["id"] for r in rows],
             encoding="sqrt",models=models[:len(SEEDS)],three=models[len(SEEDS):2*len(SEEDS)],ends=models[2*len(SEEDS):])
    b.FILE.write_text(json.dumps(net,allow_nan=False,separators=(",",":")),encoding="utf8")
    return net


def load():
    net=json.loads(b.FILE.read_text(encoding="utf8"))
    assert net["signature"]==b.signature()
    return net


if __name__=="__main__":
    train()
