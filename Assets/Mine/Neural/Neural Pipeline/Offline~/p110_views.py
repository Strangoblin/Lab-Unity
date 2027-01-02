"""P1.10 comparison sheets, conditional sweeps, fixed evaluation split and replay."""
import sys
import p110 as b
from p110 import p, np, json, ROWS, OUT, ThreadPoolExecutor, Image, encode
import p110_train as tr
import p0

KEYS=["student","three","ends","frozen","shared","old","teacher","linear"]
LEVELS=[0,.25,.5,.75,1]


def publish(net):
    plates=[]
    for _,_,_,art,_ in p.p18.frames():
        buf=b.BytesIO()
        Image.fromarray(art).save(buf,format="PNG")
        plates.append(b.base64.b64encode(buf.getvalue()).decode())
    data=dict(poses=ROWS,lights=p.LIGHTS,scenes=p.SCENES,plates=plates,weights=b.weights(),net=net)
    html=p.text("viewer_p110.html").replace("/*JS*/",b.script())
    html=html.replace("/*DATA*/null",json.dumps(data,ensure_ascii=False,separators=(",",":")))
    (OUT/"compare.html").write_text(html,encoding="utf8")


def crops(frames,keys,part,file,glow=False):
    size=300
    sheet=Image.new("RGB",(size*len(frames),size*len(keys)))
    for i,f in enumerate(frames):
        for j,key in enumerate(keys):
            pixels=np.full((*f.mask.shape,3),0 if glow else 255,"u1")
            pixels[f.mask]=encode(getattr(f,("g_" if glow else "")+key))
            clip=Image.fromarray(pixels).crop(part).resize((size,size),Image.Resampling.LANCZOS)
            sheet.paste(clip,(size*i,size*j))
    sheet.save(OUT/(file+".jpg"),quality=95,subsampling=0)


def develop(net):
    b.review()
    with ThreadPoolExecutor(4) as pool:
        fs=list(pool.map(lambda t:b.capture(ROWS[12],KEYS,t=t,net=net),LEVELS))
        dev=list(pool.map(lambda n:b.capture(ROWS[n],KEYS,t=.75,net=net),[47,49,51]))
    for key,equiv in [("three","frozen"),("student","frozen"),("teacher","old"),("ends","frozen")]:
        assert np.array_equal(getattr(fs[0],key),getattr(fs[0],equiv))
    assert np.array_equal(fs[-1].linear,fs[-1].teacher)
    b.board([fs[i] for i in (1,3,4)],["linear","student","teacher"],"probe",glow=True)
    crops(fs,["linear","ends","three","student","teacher"],(85,202,197,314),"globe")
    crops(fs,["linear","ends","three","student","teacher"],(236,72,394,230),"steel",True)
    b.board(dev,["ends","student","teacher"],"transfer")
    b.board(dev,["frozen","shared","student"],"routes")


def predict(z,w,t,model):
    x=tr.design(z,t)
    return np.maximum(0,p0.infer(x,model))**2*w*t


def net_arrays(net):
    return {name:[[np.asarray(a,"f") for a in model] for model in net[k]]
            for name,k in [("student","models"),("three","three"),("ends","ends")]}


def stats(target,y):
    a=target.max(1)>.04
    b=y.max(1)>.04
    return [float(abs(y-target).sum()),float(target.sum()),int((a&b).sum()),int((a|b).sum())]


def total(values):
    error,mass,hit,area=np.sum(values,axis=0)
    return dict(relative=round(float(error/mass),5),iou=round(float(hit/area),5),support=int(area))


def test(row,net,arrays):
    levels=[25,50,75,100]
    inputs=b.run(dict(**row,scan=512*512,size=512,steps=levels))
    z=inputs.features
    w=inputs.gate[:,None]
    results=[]
    for step in levels:
        t=step/100
        target=getattr(inputs,"target"+str(step))*w*t
        linear=inputs.target100*w*t
        for seed in range(3):
            methods={"linear":linear,**{k:predict(z,w,t,v[seed]) for k,v in arrays.items()}}
            data=dict(id=row["id"],scene=row["scene"],step=step,seed=net["seeds"][seed],
                      scores={k:stats(target,y) for k,y in methods.items()})
            if step in (25,75):
                data["classes"]={}
                for m,label in enumerate(inputs.meta["names"]):
                    use=z[:,3]==m
                    if use.any():
                        data["classes"][label]={k:stats(target[use],y[use]) for k,y in methods.items()}
            results.append(data)
    # Independent production path includes the actual M base, old highlight and finish.
    f=b.capture(row,KEYS,t=.75,net=net,seed=row["id"]%3)
    assert np.array_equal(f.features[f.ix],z) and np.array_equal(f.gate[f.ix],w[:,0])
    assert np.array_equal(f.g_teacher,f.g_shared) and np.array_equal(f.g_old,f.g_frozen)
    assert all(np.isfinite(getattr(f,key)).all() for key in KEYS)
    peak=0.
    for k,v in arrays.items():
        raw=predict(z,w,.75,v[row["id"]%3])
        actual=(getattr(f,"g_"+k)-f.g_frozen)
        peak=max(peak,float(abs(raw-actual[f.ix]).max()))
        assert not actual[f.gate==0].any()
    assert peak<3e-5,peak
    return results,peak


def scan(row,arrays):
    # Assess change relative to the moving teacher, without rewarding a constant frame.
    levels=list(range(101))
    f=b.run(dict(**row,scan=4096,size=512,steps=levels))
    z,w=f.features,f.gate[:,None]
    # Track the cross-stroke centroid separately for each class. Only score
    # samples with enough visible signal, and count cases with missing marks.
    pred={k:[] for k in ["student","three","ends","linear","teacher"]}
    for step in levels:
        t=step/100
        for k,v in arrays.items():pred[k].append(predict(z,w,t,v[0]))
        pred["teacher"].append(getattr(f,"target"+str(step))*w*t)
        pred["linear"].append(f.target100*w*t)
    d={k:np.diff(a,axis=0) for k,a in pred.items()}
    change=abs(d["teacher"]).sum()
    tracks={}
    for j,name in enumerate(f.meta["names"]):
        use=z[:,3]==j
        if use.sum()<25:continue
        x=z[use,0]
        signals={k:np.asarray(v)[:,use].sum(2) for k,v in pred.items()}
        mass=signals["teacher"].sum(1)
        valid=mass>=max(1.,.10*mass.max())
        if valid.sum()<5:continue
        means={k:(v@x)/np.maximum(v.sum(1),1e-7) for k,v in signals.items()}
        tracks[name]={}
        for k,v in signals.items():
            good=valid & (v.sum(1)>.05*mass)
            tracks[name][k]=dict(valid=int(valid.sum()),lost=int((valid&~good).sum()),
                center_error=float(abs(means[k][good]-means["teacher"][good]).mean()) if good.any() else None)
    return dict(id=row["id"],n=len(z),step=1,tracks=tracks,curves={
        k:dict(variation=float(abs(v).sum()/change),
               delta_error=float(abs(v-d["teacher"]).sum()/change),
               max_step=float(abs(v).max()),step_means=abs(v).mean((1,2)).tolist())
        for k,v in d.items()})


def aggregate(rows):
    return {k:total([r[k] for r in rows]) for k in ["linear","ends","three","student"]}


def report(net):
    arrays=net_arrays(net)
    def write(name,info):
        (OUT/(name+".json")).write_text(json.dumps(info,indent=1,ensure_ascii=False,allow_nan=False)+"\n",encoding="utf8")
    frozen=dict(base=b.checksum(b.tr.WEIGHTS),stroke=b.checksum(b.FILE),seeds=net["seeds"],hold=b.HOLD,
                source=b.signature(),train=net["frames"],stops=net["stops"])
    assert all(r["scene"]!=3 for r in p.training_rows("all"))
    assert not set(frozen["stops"]) & {.25,.75}
    assert not any(r["scene"]==h["scene"] and r["pose"]==h["pose"] for r in ROWS[:53] for h in b.HOLD)
    write("frozen",frozen)
    with ThreadPoolExecutor(4) as pool:
        parts=list(pool.map(lambda r:test(r,net,arrays),b.HOLD))
        curves=list(pool.map(lambda r:scan(r,arrays),b.HOLD[::4]))
        bay=list(pool.map(lambda r:b.capture(r,KEYS,t=.75,net=net),b.HOLD[12:15]))
    rows=[r for part,_ in parts for r in part]
    mid=[r for r in rows if r["step"] in (25,75)]
    names=sorted({k for r in mid for k in r["classes"]})
    groups={str(step):aggregate([r["scores"] for r in rows if r["step"]==step]) for step in [25,50,75,100]}
    groups["unseen"]=aggregate([r["scores"] for r in mid])
    by_scene={name:aggregate([r["scores"] for r in mid if r["scene"]==j]) for j,name in enumerate(p.SCENES)}
    by_class={k:aggregate([r["classes"][k] for r in mid if k in r["classes"]]) for k in names}
    peak=max(v for _,v in parts)
    assert frozen["stroke"]==b.checksum(b.FILE) and frozen["source"]==b.signature()
    write("report",dict(**frozen,levels=groups,scenes=by_scene,materials=by_class,peak=peak,
                        channels=["absolute_error","target_sum","intersect","union"],rows=rows,scan=curves))
    b.board(bay,["old","student","teacher"],"bay")
    b.board(bay,["ends","student","teacher"],"bay_glow",glow=True)
    print("JS/NumPy peak",peak,"Unseen",groups["unseen"],flush=True)


if __name__=="__main__":
    net=tr.train() if "--train" in sys.argv else tr.load()
    if "--replay" not in sys.argv:
        develop(net)
        report(net)
    publish(net)
