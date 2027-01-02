"""Evaluate visible changes independently from M base errors. Package the P2.0 pilot."""
from functools import lru_cache
import json
import sys

import p0
import p110_train as old
import p111 as a
from p111 import b,p,OUT,Image,np,S,ThreadPoolExecutor
import p111_train as tr

LEVELS=[25,75]
KEYS=(*tr.KEYS,"oracle")
CUT=5  # sRGB code units
CHANNELS=("n","base_abs","on_abs","change_abs","target_mass","spill_mass","hit","union","spill","marks")


def script():
    return b.script()+"\n"+p.text("p111_features.js")+"\n"+p.text("p111_infer.js")


@lru_cache(None)
def bundle():
    net=tr.load()
    assert net["source"]==a.source()
    assert net["train"]==p.digest(p.text("p111_train.py"))
    oracle=old.load()
    assert oracle["seeds"]==net["seeds"]
    return dict(weights=b.weights(),net=net,oracle=oracle)


def publish():
    plates=[]
    for _,_,_,art,_ in p.p18.frames():
        buf=b.BytesIO()
        Image.fromarray(art).save(buf,format="PNG")
        plates.append(b.base64.b64encode(buf.getvalue()).decode())
    data=dict(poses=a.ROWS,lights=p.LIGHTS,scenes=p.SCENES,plates=plates,**bundle())
    css=p.text("viewer_p110.html").split("<style>")[1].split("</style>")[0]
    html=p.text("viewer_p111.html").replace("/*BASE_CSS*/",css).replace("/*JS*/",script())
    html=html.replace("/*DATA*/null",json.dumps(data,ensure_ascii=False,separators=(",",":")))
    (OUT/"compare.html").write_text(html,encoding="utf8")


@lru_cache(None)
def driver():
    return p.text("p111_infer.js")+"\nconst data="+json.dumps(bundle(),separators=(",",":"))+""";
function capture111(f,scene,args,send){
 const show=(key,seed,step)=>render111(f,scene,data,seed,step/100,key);
 send("x",features111(f,scene,"all"),36);
 send("off",show("off",0,0).y,3);
 for(const step of args.steps)send("target"+step,show("target",0,step).y,3);
 for(const seed of args.seeds){
  send("base"+seed,show("base",seed,0).y,3);
  for(const step of args.steps)send("oracle"+seed+"_"+step,show("oracle",seed,step).y,3)
 }
 for(const key of args.verify)send(key,show(key,args.checkSeed,75).y,3)
}
"""


def display(x):
    return np.where(x<.0031308,12.92*x,1.055*x**(1/2.4)-.055)


def scores(off,target,base,y):
    change=y-base
    gt=target-off
    marks=np.abs(gt).max(1)>=CUT
    got=np.abs(change).max(1)>=CUT
    return [len(y),float(abs(base-off).sum()),float(abs(y-target).sum()),
            float(abs(change-gt).sum()),float(abs(gt).sum()),float(abs(change[~marks]).sum()),
            int((marks&got).sum()),int((marks|got).sum()),int((got&~marks).sum()),int(marks.sum())]


def summarize(rows):
    out={}
    for key in KEYS:
        n,base,on,err,mass,outside,hit,union,spill,marks=np.sum([r["scores"][key] for r in rows],axis=0)
        out[key]={k:round(float(v),6) for k,v in dict(base_mae=base/(3*n),on_mae=on/(3*n),
                  relative=err/mass,iou=hit/union,spill_vs_mass=outside/mass,
                  false_marks=spill/marks,recall=hit/marks,marked_fraction=marks/n).items()}
    return out


def panel(frames,keys,name,isolated=False,crop=None):
    side=min(S,1536//max(len(frames),len(keys)))
    sheet=Image.new("RGB",(len(keys)*side,len(frames)*side))
    for row,f in enumerate(frames):
        for col,key in enumerate(keys):
            if key=="art":
                image=Image.fromarray(f[key])
            else:
                pixels=np.full((S*S,3),0 if isolated else 255,"u1")
                x=f[key]
                if isolated:
                    x=3*abs(x-f["off" if key=="target" else "base"])
                pixels[f["index"]]=np.clip(np.rint(x),0,255).astype("u1")
                image=Image.fromarray(pixels.reshape(S,S,3))
            if crop:image=image.crop(crop)
            sheet.paste(image.resize((side,side),Image.Resampling.LANCZOS),(col*side,row*side))
    sheet.save(OUT/(name+".jpg"),quality=95,subsampling=0)


def check(row):
    held=row["group"]=="hold"
    seeds=list(range(len(tr.SEEDS))) if held else [0]
    steps=LEVELS if held else [75]
    verify=tr.KEYS if row["id"] in [53,57,61,65] else []
    refseed=row["scene"]%len(seeds)
    f=a.capture(row,"test",steps,js=driver(),seeds=seeds,verify=verify,checkSeed=refseed)
    peak=0.
    detail=[]
    off=255*display(f.off)
    for step in steps:
        t=step/100
        target=255*display(getattr(f,"target"+str(step)))
        designs={key:tr.design(f.x,key) for key in tr.KEYS}
        for x in designs.values():x[:,11]=2*t-1
        for seed in seeds:
            base=255*display(getattr(f,"base"+str(seed)))
            oracle=255*display(getattr(f,"oracle%d_%d"%(seed,step)))
            frame=dict(index=f.index,off=off,target=target,base=base,oracle=oracle)
            for key,x in designs.items():
                model=[np.asarray(v,"f") for v in bundle()["net"]["models"][key][seed]]
                r=p0.infer(x,model)
                frame[key]=np.clip(base+255*t*r*abs(r),0,255)
                if key in verify and step==75 and seed==refseed:
                    peak=max(peak,float(abs(frame[key]/255-display(getattr(f,key))).max()))
            detail.append(dict(id=row["id"],scene=row["scene"],seed=tr.SEEDS[seed],step=step,
                               scores={key:scores(off,target,base,frame[key]) for key in KEYS}))
            if step==75 and seed==0:
                image=frame
    assert peak<.00003,peak
    return detail,image,peak


def report():
    manifest=json.loads((OUT/"pairs.json").read_text(encoding="utf8"))
    assert manifest["source"]==a.source() and not set(manifest["steps"])&set(LEVELS)
    assert len(manifest["frames"])==len(a.TRAIN)
    for frame,expected in zip(manifest["frames"],a.TRAIN):
        assert all(frame[key]==v for key,v in expected.items()) and frame["scene"]!=3
    prior=[*p.poses(),*b.HOLD,*p.final_poses(),*p.final_poses(23)]
    assert not any(h["scene"]==r["scene"] and h["pose"]==r["pose"] for h in a.HOLD for r in prior)
    frozen=dict(models=tr.digest(tr.NET),oracle=tr.digest(b.FILE),base=tr.digest(b.tr.WEIGHTS),
                render=p.digest(script()),hold=a.HOLD,train=manifest["source"],steps=LEVELS,
                seeds=tr.SEEDS,threshold=CUT,channels=CHANNELS)
    with ThreadPoolExecutor(3) as pool:
        refs=[12,0,9]
        art=[item[1] for item in pool.map(check,[a.ROWS[i] for i in refs])]
        parts=list(pool.map(check,a.HOLD))
    frames=list(p.p18.frames())
    for image,i in zip(art,refs):image["art"]=frames[i][3]
    panel(art,["full","target","art"],"art")
    panel([art[0]],["labels","geometry","full","target"],"globe",crop=(61,185,221,345))
    panel([art[0]],["plain","geometry","coords","full","target"],"brass",True,(224,65,406,247))
    samples=[item[1] for item in parts[::4]]
    panel(samples,["base","full","target"],"transfer")
    panel(samples,["oracle","full","coords","target"],"change",True)
    panel(samples,["labels","plain","geometry","target"],"ablation",True)
    detail=[r for rows,_,_ in parts for r in rows]
    peak=max(item[2] for item in parts)
    assert len(detail)==len(a.HOLD)*len(tr.SEEDS)*len(LEVELS)
    assert frozen["models"]==tr.digest(tr.NET) and frozen["render"]==p.digest(script())
    summary=summarize(detail)
    a.write("report",dict(**frozen,peak=peak,summary=summary,
        scenes={s:summarize([r for r in detail if r["scene"]==i]) for i,s in enumerate(p.SCENES)},
        levels={str(x):summarize([r for r in detail if r["step"]==x]) for x in LEVELS},rows=detail))
    print("JS/NumPy peak",peak,"\n",json.dumps(summary,indent=1))


if __name__=="__main__":
    if "--train" in sys.argv:
        a.collect()
        tr.train()
    publish()
    if "--replay" not in sys.argv:report()
