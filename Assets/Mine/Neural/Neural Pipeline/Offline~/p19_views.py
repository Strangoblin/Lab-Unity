"""P1.9 evidence. Image differences are relative to the 3D teacher, never a style score."""
import base64
from concurrent.futures import ThreadPoolExecutor
from io import BytesIO
import json
import sys
from functools import lru_cache
from PIL import Image
import p19 as p
import p19_train as tr
import numpy as np
from scipy.ndimage import maximum_filter, minimum_filter
from p19 import OUT,DATA,CACHE,S,DEFAULT,encode,preview
from p10_views import checksum

BEST="M"
PURE="L"
OFFSET=0


@lru_cache(None)
def weights():
    return tr.load()


@lru_cache(None)
def payload():
    return p.text("p19_infer.js")+"\nconst weights19="+tr.WEIGHTS.read_text(encoding="utf8")+";\n"


def eval_frame(row,tests,size=S,gain=DEFAULT,verify=False,rotate=False):
    f=p.node(dict(**row,tests=tests,size=size,gain=gain,verify=verify,rotate=rotate),payload(),"p19_eval.js")
    f.mask=f.depth>-90
    f.cam=f.meta["cam"]
    assert np.array_equal(np.flatnonzero(f.mask),f.index)
    if verify:
        peak=0
        for line,key,seed in tests:
            pred=tr.predict_base(f,weights(),line,key,seed,gain)
            diff=abs(pred-getattr(f,"raw_%s_%s_%d"%(line,key,seed))).max()
            assert diff<3e-5,(line,key,diff)
            peak=max(peak,float(diff))
        f.peak=peak
    return f


def sheet(frames,columns,name,side=S):
    side=min(side,1536//max(len(columns),len(frames)))
    result=Image.new("RGB",(side*len(columns),side*len(frames)),"white")
    for j,f in enumerate(frames):
        for i,key in enumerate(columns):
            im=preview(f,getattr(f,key)) if side==S else small(f,getattr(f,key),side)
            result.paste(im,(side*i,side*j))
    result.save(OUT/(name+".jpg"),quality=94,subsampling=0)


def small(f,rgb,side):
    img=np.full((*f.mask.shape,3),255,"u1")
    img[f.mask]=encode(rgb)
    return Image.fromarray(img).resize((side,side),Image.Resampling.LANCZOS)


def dev_compare(ids=(0,9,12),keys=("G","H"),name="development",gain=DEFAULT,rotate=False):
    rows=p.poses()
    tests=[("all",k,0) for k in keys]
    with ThreadPoolExecutor(3) as pool:
        fs=list(pool.map(lambda n:eval_frame(rows[n],tests,gain=gain,rotate=rotate,verify=True),ids))
    print("JS vs NumPy",max(f.peak for f in fs))
    sheet(fs,["all_"+k+"_0" for k in keys]+["teacher"],name)


def save_pair(item):
    row,art,original=item
    f=p.frame(row,"full")
    if original is not None:
        assert abs(encode(f.rgb).astype(int)-original[f.mask]).max()<=1
    path=DATA/("pair%02d.npz"%row["id"])
    arrays={k:v for k,v in vars(f).items() if k!="meta"}
    if art is not None:
        arrays["reference_srgb"]=art
    np.savez_compressed(path,**arrays,metadata=json.dumps(dict(**row,**f.meta,layers=p.LAYERS)))
    with np.load(path) as a:
        assert np.array_equal(a["teacher"],f.teacher)
    return dict(**row,path=path.name,sha256=checksum(path))


def export_pairs():
    DATA.mkdir(parents=True,exist_ok=True)
    ref=list(p.p18.frames())
    rows=p.poses()
    shots=[(rows[n],a,o) for n,(_,_,_,a,o) in enumerate(ref)]
    shots.extend((row,None,None) for row in rows[20:])
    with ThreadPoolExecutor(4) as pool:
        items=list(pool.map(save_pair,shots))
    write("pairs",dict(source=p.signature(),frames=items))
    board=Image.new("RGB",(3*S,3*S),"white")
    for j,n in enumerate([0,9,12]):
        with np.load(DATA/("pair%02d.npz"%n)) as a:
            f=p.SimpleNamespace(mask=a["mask"])
            for k,img in enumerate([preview(f,a["old"]),preview(f,a["teacher"]),Image.fromarray(a["reference_srgb"])]):
                board.paste(img,(S*k,S*j))
    board.save(OUT/"teacher.jpg",quality=94,subsampling=0)


def write(stem,obj):
    (OUT/(stem+".json")).write_text(json.dumps(obj,ensure_ascii=False,allow_nan=False,indent=1)+"\n",encoding="utf8")


def summary(f,tests):
    result={}
    target=encode(f.teacher).astype("f")
    for line,key,seed in tests:
        label="%s_%s_%d"%(line,key,seed)
        pred=getattr(f,label)
        assert pred.min()>=0 and pred.max()<=1
        diff=abs(target-encode(pred)).mean(1)
        result[label]=dict(mae=float(diff.mean()),p95=float(np.percentile(diff,95)))
    return result


def bench(row):
    # This measures agreement with the frozen teacher, not perceived style or quality.
    tests=[(line,k,i) for line in ["all","cape"] for k in tr.SPECS for i in range(3)]
    f=eval_frame(row,tests,size=256,verify=True)
    return dict(id=row["id"],peak=f.peak,stats=summary(f,tests))


def average(rows):
    return {name:float(np.mean([r["stats"][name]["mae"] for r in rows]))
            for name in rows[0]["stats"]}


def benchmark():
    dataset=p.poses()
    ids=[0,2,6,9,10,11,12,13,14,15,16,17,18,19,47,48,49,50,51,52]
    with ThreadPoolExecutor(4) as pool:
        rows=list(pool.map(bench,[dataset[i] for i in ids]))
    table={}
    for group,valid in [("source",ids[:3]),("other",ids[3:13]),("cape",[19]),("dev",ids[-6:])]:
        mean=average([r for r in rows if r["id"] in valid])
        table[group]={}
        for line in ["all","cape"]:
            table[group][line]={key:[round(mean["%s_%s_%d"%(line,key,i)],4) for i in range(3)] for key in tr.SPECS}
    write("benchmark",dict(weights=checksum(tr.WEIGHTS),side=256,summary=table,rows=rows))
    for group,values in table.items():
        print(group,{k:round(float(np.mean(v)),2) for k,v in values["all"].items()})


def publish():
    report=json.loads((OUT/"final.json").read_text(encoding="utf8"))
    assert report["weights"]==checksum(tr.WEIGHTS) and report["source"]==p.signature()
    rows=p.poses()+report["hold"]
    plates=[]
    for group,s,pose,art,orig in p.p18.frames():
        buf=BytesIO()
        Image.fromarray(art).save(buf,format="PNG")
        plates.append(base64.b64encode(buf.getvalue()).decode())
    data=dict(scenes=p.SCENES,poses=rows,lights=p.LIGHTS,plates=plates,weights=weights(),
              best=BEST,held=p.HELD)
    css=p.text("viewer_p12.html").split("<style>")[1].split("</style>")[0]
    page=p.text("viewer_p19.html").replace("/*BASE_STYLE*/",css)
    page=page.replace("/*JS*/",p.script()+p.text("p19_infer.js"))
    page=page.replace("/*DATA*/null",json.dumps(data,ensure_ascii=False,separators=(",",":")))
    (OUT/"compare.html").write_text(page,encoding="utf8")


def orbit(scene):
    # Dedicated small-step sweep. Reproject surface samples, compare change in the
    # student against change in the teacher. A view-dependent highlight may move.
    import p12
    frames=[]
    tests=[("all",BEST,0),("all",PURE,0)]
    errors=[]
    for j in range(9):
        row=dict(scene=scene,pose=[-34+OFFSET+2*j,22,7,p.FOCUS[scene]])
        f=eval_frame(row,tests,size=320)
        f.crease=maximum_filter(f.depth,3)-minimum_filter(f.depth,3)>.105
        if frames:
            a=frames[-1]
            ia,ib=p12.match(a,f)
            valid=(a.ids[ia]==f.ids[ib])&((a.normal[ia]*f.normal[ib]).sum(1)>.99)
            ia,ib=ia[valid],ib[valid]
            assert len(ia)>500
            motion=encode(f.teacher[ib]).astype("f")-encode(a.teacher[ia])
            values=dict(matched=len(ia),teacher_change=float(abs(motion).mean()))
            for _,key,_ in tests:
                k="all_"+key+"_0"
                d=encode(getattr(f,k)[ib]).astype("f")-encode(getattr(a,k)[ia])
                values[key]=float(abs(d-motion).mean())
            errors.append(values)
        frames.append(f)
    return errors,frames


def hold_check(row):
    tests=[("all",k,i) for k in (PURE,BEST) for i in range(3)]
    f=eval_frame(row,tests,verify=True)
    return dict(id=row["id"],peak=f.peak,stats=summary(f,tests))


def checks_for_control(row):
    tests=[("all",k,0) for k in ("G","H","K","L","M")]
    results=[]
    for label,g,rotate in [("default",DEFAULT,False),("palette",DEFAULT,True),
                            ("off",p.HELD[0],False),("continuous",p.HELD[1],False)]:
        f=eval_frame(row,tests,size=320,gain=g,rotate=rotate,verify=True)
        results.append(dict(label=label,peak=f.peak,stats=summary(f,tests)))
    return dict(scene=row["scene"],results=results)


def final():
    # Freeze model identity, weights, sampling and viewing conditions before scoring.
    hold=p.final_poses(OFFSET)
    n=len(p.poses())
    for i,r in enumerate(hold):
        r["id"]=n+i
    chosen=dict(source=p.signature(),weights=checksum(tr.WEIGHTS),best=BEST,pure=PURE,
                hold=hold,offset=OFFSET,seeds=tr.SEEDS,held=p.HELD)
    write("frozen",chosen)
    train={(r["scene"],json.dumps(r["pose"])) for r in p.training_rows("all")}
    assert not any((r["scene"],json.dumps(r["pose"])) in train for r in hold)
    with ThreadPoolExecutor(4) as pool:
        rows=list(pool.map(hold_check,hold))
        print("Independent test frames complete",flush=True)
        controls=list(pool.map(checks_for_control,hold[::4]))
        runs=list(pool.map(orbit,range(4)))
    for i in range(4):
        print(p.SCENES[i],average(rows[i*4:i*4+4]),flush=True)
    board=Image.new("RGB",(5*300,4*300),"white")
    for j,(_,fs) in enumerate(runs):
        for i,f in enumerate(fs[::2]):
            board.paste(small(f,getattr(f,"all_"+BEST+"_0"),300),(i*300,j*300))
    board.save(OUT/"orbit.jpg",quality=94,subsampling=0)
    tests=[("all",key,0) for key in [PURE,BEST]]
    with ThreadPoolExecutor(3) as pool:
        sample=list(pool.map(lambda r:eval_frame(r,tests),hold[12:15]))
    sheet(sample,["all_"+key+"_0" for key in [PURE,BEST]]+["teacher"],"bay")
    sheet(sample,["rgb","all_"+BEST+"_0","teacher"],"bay_forward")
    assert p.signature()==chosen["source"] and checksum(tr.WEIGHTS)==chosen["weights"]
    write("final",dict(**chosen,rows=rows,controls=controls,orbit=[r[0] for r in runs]))


def plates():
    dev_compare([0,15,12],[PURE,BEST])
    dev_compare([47,49,51],["H",BEST],"rotation",rotate=True)
    dev_compare([48,50,52],["K",BEST],"control",p.HELD[1])
    dev_compare([6,10,14],["A","D","F",BEST],"baseline")
    tests=[("cape",BEST,0),("all",BEST,0)]
    with ThreadPoolExecutor(3) as pool:
        frames=list(pool.map(lambda i:eval_frame(p.poses()[i],tests),[9,12,18]))
    sheet(frames,["cape_"+BEST+"_0","all_"+BEST+"_0","teacher"],"coverage")
    # Isolate the network's contribution with identical geometry, camera and finish.
    rows=p.poses()
    with ThreadPoolExecutor(3) as pool:
        frames=list(pool.map(lambda i:eval_frame(rows[i],[("all",BEST,0)],verify=True),[0,9,12]))
    sheet(frames,["rgb","finish","raw_all_"+BEST+"_0","all_"+BEST+"_0"],"ablation")


if __name__=="__main__":
    if "--train" in sys.argv:
        p.collect()
        tr.train()
    if "--replay" not in sys.argv:
        export_pairs()
        benchmark()
        plates()
        final()
    publish()
