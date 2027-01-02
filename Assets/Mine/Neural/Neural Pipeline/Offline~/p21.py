"""P2.1 matched updates. Change label access or scheduling, never inference."""
from concurrent.futures import ThreadPoolExecutor,ProcessPoolExecutor
import p20 as a
import p111 as source
from p20 import np,Image,encode,SEEDS,STEPS

OUT=a.HERE/"results/P21"
# The auxiliary-free runs separate extra-view coverage from 3D labels.
ROUTES=["pre","joint","preImages","jointImages"]


def srgb(linear):
    x=linear.clip(0,1)
    return np.where(x<.0031308,12.92*x,1.055*x**(1/2.4)-.055)


def labels(row):
    f=source.capture(row,"layers",js=source.p.text("p21_capture.js"))
    folder=a.SOURCE/"data"/("%02d"%row["id"])
    with np.load(folder/"features.npz") as d:
        np.testing.assert_array_equal(f.index,d["index"])
        np.testing.assert_array_equal(f.before,d["features"][:,:3]*.5)
    with Image.open(folder/"100.png") as img:
        np.testing.assert_array_equal(encode(f.after),np.asarray(img).reshape(-1,3)[f.index])
    take=a.indices(row["id"],len(f.index))
    before,under,lit=[srgb(x[take]) for x in (f.before,f.under,f.lit)]
    return np.column_stack((under-before,lit-under))


def schedule(key):
    if key.startswith("pre"):
        return [True]*(STEPS//2)+[False]*(STEPS//2)
    return [True,False]*(STEPS//2)


def worker(job):
    key,seed=job
    data=np.load(OUT/"cache/samples.npy",mmap_mode="r")
    limited=a.subset(data[:,:,:35],"few")
    dense=a.subset(data,"all")
    if key.endswith("Images"):
        dense=dense[:,:35]
    assert len(limited)*12==len(dense) and sum(schedule(key))==STEPS//2
    net=a.fit(limited,seed,dense,schedule(key))
    print(key,seed,flush=True)
    return net


def train():
    (OUT/"cache").mkdir(exist_ok=True,parents=True)
    data=a.collect()
    # Fail closed if the published 2D control is not trained on this budget and input.
    direct=a.load()["few"]
    check=a.fit(a.subset(data,"few"),SEEDS[0])
    for x,y in zip(check,direct[0],strict=True):
        np.testing.assert_allclose(x,y,rtol=1e-6,atol=1e-7)
    with ThreadPoolExecutor(4) as pool:
        extra=np.stack(list(pool.map(labels,source.TRAIN)))
    assert extra.shape==(36,a.COUNT,6) and np.isfinite(extra).all()
    np.save(OUT/"cache/samples.npy",np.concatenate((data,extra),axis=-1))
    jobs=[(k,s) for s in SEEDS for k in ROUTES]
    with ProcessPoolExecutor(4) as pool:
        models=dict(zip(jobs,pool.map(worker,jobs),strict=True))
    a.save(OUT,models,methods=ROUTES,limited="few",dense="all",stepsEach=STEPS//2,
           control=a.sha(a.OUT/"weights.npz"),auxiliaryWeight=.35)
    a.load(OUT)


if __name__=="__main__":
    train()
