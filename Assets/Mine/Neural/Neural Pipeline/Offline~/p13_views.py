"""P1.3: evaluate held geometry, relighting and temporal response separately."""
import base64
import json
from pathlib import Path
import os
import sys

import p0
import numpy as np
from PIL import Image, ImageDraw, ImageFont
import p12
from p12_views import score, preview
from p10_views import NAMES, checksum, rms
from p13 import (HERE, OUT, S, LIGHTS, WEIGHTS, TEST, VIEWS, TRANSFER, JS, MODES,
                 capture, sheet, load, train, features, predict, encode, decode)

LABELS=["单光训练","仅直射与材质","增加法线","多光基线","基线 + 深度","基线 + 网格",
        "基线 + 特征 ID","全部几何","并行风格法线","按 ID 调法线"]
ROLES=["薄面","硬面","圆体","块面","柱体","细构件"]
LUMA=np.array([.2126,.7152,.0722],"f")


def inputs(f,mode,idx):
    return f.x[idx] if mode=="p12" else features(f.full[idx],f.routed[idx],mode)


def infer(f,mode,model,idx):
    if mode!="selected":
        return p0.infer(inputs(f,mode,idx),model)
    rows=np.arange(len(f.role))[idx]
    raw=np.empty((len(rows),4),'f')
    for role,(key,net) in enumerate(model):
        hit=f.role[rows]==role
        if hit.any():
            raw[hit]=p0.infer(inputs(f,key,rows[hit]),net)
    return raw


def run_frame(f,mode,model,idx=slice(None),lighting=None):
    if mode=="forward":
        return f.rgb[idx]
    raw=infer(f if lighting is None else lighting,mode,model,idx)
    return p12.compose(f.rgb[idx],raw,f.marks[idx])


def choose(models):
    # The choice for every part is made on the two lighthouse detail views.
    # No transfer scene or unseen light contributes a pixel to this lookup.
    totals={k:np.zeros(6) for k in MODES if k!="single"}
    counts=np.zeros(6)
    for j in [3,4]:
        f=capture(0,VIEWS[j])
        target=p12.sheet("teacher")[j][f.mask].astype("f")
        counts+=np.bincount(f.role,minlength=6)
        for k,errors in totals.items():
            for net in models[k]:
                delta=np.abs(encode(predict(f,k,net))-target).mean(1)
                errors+=np.bincount(f.role,weights=delta,minlength=6)/len(models[k])
    assert counts.min()>0
    keys=[min(totals,key=lambda k:totals[k][i]) for i in range(6)]
    return dict(mapping=keys,pixels=counts.astype(int).tolist(),
                scores={k:(v/counts).tolist() for k,v in totals.items()})


def selected(models,mapping):
    return [[(k,models[k][seed]) for k in mapping] for seed in range(len(p0.SEEDS))]


def summary(f,goal,models):
    truth=decode(goal[f.mask])
    values={}
    for mode,nets in models.items():
        values[mode]=[]
        for net in nets:
            pred=run_frame(f,mode,net)
            error=np.abs(encode(pred).astype("f")-goal[f.mask]).mean(1)
            counts=np.bincount(f.role,minlength=6)
            means=np.bincount(f.role,weights=error,minlength=6)/np.maximum(counts,1)
            values[mode].append(dict(score=score(pred,truth),by_role=[float(m) if n else None
                                    for m,n in zip(means,counts)]))
    return dict(pixels=int(f.mask.sum()),objects=f.objects,role_pixels=counts.tolist(),values=values)


def relight(a,b,ta,tb,models):
    assert all(np.array_equal(getattr(a,k),getattr(b,k)) for k in
               ["mask","ids","role","slot","depth","marks","base"])
    dx=b.x[:,1]-a.x[:,1]
    valid=(np.abs(dx)>.25)&~a.crease[a.mask]&~b.crease[b.mask]
    assert valid.sum()>500
    ref=decode(tb[b.mask])-decode(ta[a.mask])
    def direction(delta):
        return float(np.mean((delta[valid]@LUMA)*dx[valid]>0))
    results=dict(active=int(valid.sum()),teacher_sign=direction(ref),values={})
    for mode,nets in models.items():
        items=[]
        for net in nets:
            start=run_frame(a,mode,net)
            end=run_frame(b,mode,net)
            locked=run_frame(b,mode,net,lighting=a)
            delta=end-start
            items.append(dict(sign=direction(delta),response_rms=rms(delta),
                              change_error=rms(delta-ref),frozen_error=rms(locked-start-ref),
                              gain_impact=rms(end-locked)))
        results["values"][mode]=items
    return results


def orbit(scene,f,pose,models):
    g=capture(scene,[pose[0]+10,*pose[1:]])
    i,j=p12.match(f,g)
    same=f.ids[i]==g.ids[j]
    i,j=i[same],j[same]
    assert len(i)>8192 and np.array_equal(f.role[i],g.role[j])
    ids=np.random.default_rng(231).choice(len(i),8192,replace=False)
    i,j=i[ids],j[ids]
    # Compare the learned correction, holding second-frame base and brush fixed.
    out={}
    for mode,nets in models.items():
        if mode=="forward":
            continue
        out[mode]=[]
        for net in nets:
            raw=infer(f,mode,net,i)
            old=p12.compose(g.rgb[j],raw,g.marks[j])
            out[mode].append(rms(run_frame(g,mode,net,j)-old))
    return dict(pairs=int(same.sum()),slot_only_rejected=int((~same).sum()),correction_rms=out)


def evaluate(models):
    choice=choose(models)
    nets={"forward":[None],"p12":p12.load()["material"],**models,"selected":selected(models,choice["mapping"])}
    teacher=sheet("test_teacher")
    source=sheet("test_forward")
    report=dict(scenes=NAMES,labels=dict(zip(MODES,LABELS))|{"selected":"近景选特征"},choice=choice,roles=ROLES,lights=LIGHTS,
        previous={name:checksum(p12.OUT/name) for name in ["weights.json","teacher.png","transfer_teacher.png"]},
        poses=TEST,controls=p12.DEFAULT,seeds=p0.SEEDS,frames=[],relight=[],orbit=[],
        hashes={name:checksum(OUT/name) for name in ["weights.json","train_teacher.png","test_teacher.png",
                                                  "train_forward.png","test_forward.png"]})
    for scene in [1,2]:
        for k in range(3):
            j=3*(scene-1)+k
            f=capture(scene,TEST[j])
            assert np.array_equal(encode(f.rgb),source[j][f.mask])
            report["frames"].append(dict(scene=scene,pose=TEST[j],group="light",**summary(f,teacher[j],nets)))
            if not k:
                first=f
                report["orbit"].append(orbit(scene,f,TEST[j],nets))
            else:
                r=relight(first,f,teacher[j-k],teacher[j],nets)
                report["relight"].append(dict(scene=scene,light=TEST[j][2],**r))
        print("Light + orbit",scene,flush=True)
    for j in [1,2,4,5]:
        scene=j//3+1
        f=capture(scene,TRANSFER[j])
        report["frames"].append(dict(scene=scene,pose=TRANSFER[j],group="angle",
                                **summary(f,p12.sheet("transfer_teacher")[j],nets)))
    f=capture(0,VIEWS[5])
    report["frames"].append(dict(scene=0,pose=VIEWS[5],group="cape",
                            **summary(f,p12.sheet("teacher")[5],nets)))
    for key in nets:
        vals=[]
        for group in ["light","angle","cape"]:
            data=[m["score"] for f in report["frames"] if f["group"]==group for m in f["values"][key]]
            vals.extend(np.median(data,axis=0))
        print(key,np.round(vals,4))
    (OUT/"report.json").write_text(json.dumps(report,ensure_ascii=False,allow_nan=False,indent=1)+"\n",encoding="utf8")
    return report


def overview(models,mode="direct"):
    goal=sheet("test_teacher")
    page=Image.new("RGB",(1312,1528),"#f6f4ec")
    draw=ImageDraw.Draw(page)
    font=Path(os.environ.get("WINDIR",""))/"Fonts/msyh.ttc"
    def label(x,y,text,size=18):
        f=ImageFont.truetype(str(font),size) if font.exists() else ImageFont.load_default(size)
        draw.text((x,y),text,font=f,fill="#233e4d",anchor="ma")
    label(650,13,"P1.3    /    固定相机换光    ·    "+dict(zip(MODES,LABELS))[mode]+"    ·    种子 17",23)
    for col,title in enumerate(["左前光   −46° / 42°","右前光   64° / 34°","留出顶光   −14° / 76°"]):
        label(307+col*398,58,title)
    for j,pose in enumerate(TEST):
        scene=j//3+1
        f=capture(scene,pose)
        pred=preview(f,predict(f,mode,models[mode][0]))
        for row,img in enumerate([pred,Image.fromarray(goal[j])]):
            y=100+(j//3)*710+row*349
            if j%3==0:
                label(56,y+133,NAMES[scene],17)
                label(56,y+168,["网络","参考"][row],17)
            image=img.crop((0,31,512,481)).resize((392,345),Image.Resampling.LANCZOS)
            page.paste(image,(111+j%3*398,y))
    page.save(OUT/("overview.jpg" if mode=="direct" else mode+".jpg"),quality=95,subsampling=0)


def publish():
    report=json.loads((OUT/"report.json").read_text(encoding="utf8"))
    assert all(checksum(OUT/name)==digest for name,digest in report["hashes"].items())
    assert all(checksum(p12.OUT/name)==digest for name,digest in report["previous"].items())
    weights=json.loads(WEIGHTS.read_text())
    weights["models"]["p12"]=json.loads(p12.WEIGHTS.read_text())["models"]["material"]
    data=dict(report=report,models=weights["models"],modes=MODES,
              teacher=base64.b64encode((OUT/"test_teacher.png").read_bytes()).decode())
    evaluator=(HERE/"p12_infer.js").read_text(encoding="utf8")
    # Retain the original evaluator for the frozen P1.2 arm.
    wide=evaluator[evaluator.index("function infer("):evaluator.index("function compose(")]
    wide=wide.replace("function infer(","function inferWide(").replace("stride","channels")
    html=(HERE/"viewer_p13.html").read_text(encoding="utf8")
    css=(HERE/"viewer_p12.html").read_text(encoding="utf8").split("<style>")[1].split("</style>")[0]
    html=html.replace("/*BASE_STYLE*/",css)
    (OUT/"compare.html").write_text(html.replace("/*JS*/",JS+"\n"+evaluator+"\n"+wide)
        .replace("/*DATA*/null",json.dumps(data,ensure_ascii=False,separators=(",",":"))),encoding="utf8")


if __name__=="__main__":
    if "--reuse" not in sys.argv:
        train()
    models=load()
    evaluate(models)
    overview(models)
    overview(models,"serial")
    publish()
