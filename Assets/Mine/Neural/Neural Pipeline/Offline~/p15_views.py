"""P1.5. Score additive proxy targets, sensitivity and end-to-end transfer."""
import base64
from io import BytesIO
import json
import os
from pathlib import Path
import sys
from types import SimpleNamespace

import p0
import numpy as np
from PIL import Image, ImageDraw, ImageFont

import p12
import p13
import p14
import p14_views as prior
import p15
from p10_views import checksum, rms, NAMES
from p11_cards import encode, decode
from p12_views import preview
from p15 import PARTS, OUT, SIGMA

HERE = p13.HERE
BRANCHES = ["split","wide","joint","staged"]
LABELS = dict(forward="原始前向",grade="解析调色",split="四个独立小网络",wide="四个独立宽网络",
              joint="四项同时监督",staged="逐项加入监督",sum="只监督总和",E="P1.4 E · 联合残差",H="P1.3 H · 曝光笔触")
MAC = dict(forward=0,grade=0,split=1044,wide=4224,joint=1050,staged=1050,sum=1050,E=1056,H=1392)


def groups():
    samples = list(p13.training_samples())
    poses = [*p13.VIEWS[:3], *p13.TRAIN]
    for v in range(3):
        yield "train",0,poses[v::3],[f for f,ix in samples[v::3]]
    del samples
    rows = list(prior.frames())
    for j in (0,3,6,7,8,9,10):
        block = rows[j:j+3] if j<6 else [rows[j]]
        trio = []
        for group,scene,pose,target,source in block:
            f = p13.capture(scene,pose)
            assert np.array_equal(encode(f.rgb),source[f.mask])
            f.truth = decode(target[f.mask])
            trio.append(f)
        yield group,scene,[r[2] for r in block],trio


def layer_check(trio, ys, grade):
    # How much does the pseudo-ground truth change with a different blur scale?
    checks = {}
    for scale in (.5,2):
        other = p15.decompose(trio,grade,SIGMA*scale)
        checks[str(scale)] = [rms(np.vstack([a[:,i]-b[:,i] for a,b in zip(ys,other)]))/
                              rms(np.vstack([a[:,i] for a in ys])) for i in range(4)]
    base = ys[0][:,1]
    # Leaving one light out changes the stable average by -L_omitted/2.
    checks["omit_light"] = [rms(y[:,2])/(2*rms(base)) for y in ys]
    return checks


def consistency(f,g,mode):
    # Compare correspondence against a within-object permutation, so a large
    # object's characteristic contrast cannot masquerade as local agreement.
    if mode=="view":
        a,b = p12.match(f,g)
    else:
        a = b = np.flatnonzero(~f.crease[f.mask] & ~g.crease[g.mask])
    same = (f.ids[a]==g.ids[b]) & (f.slot[a]==g.slot[b])
    a,b = a[same],b[same]
    labels = f.ids[a].astype("i8")*256+f.slot[a]
    _,labels,counts = np.unique(labels,return_inverse=True,return_counts=True)
    valid = counts[labels]>=32
    a,b,labels = a[valid],b[valid],labels[valid]
    assert len(a)>500
    order = labels.argsort()
    shuffled = b.copy()
    rng = np.random.default_rng(115)
    for group in np.split(order,np.flatnonzero(np.diff(labels[order]))+1):
        shuffled[group] = b[rng.permutation(group)]
    out = dict(mode=mode,pixels=len(a))
    for name in ("signed","contrast","marks"):
        x,z = getattr(f,name)[a],getattr(g,name)
        out[name] = [float(np.corrcoef(x,z[ix])[0,1]) for ix in (b,shuffled)]
    return out


def flatten(predictions):
    for key,raw in predictions:
        if key in BRANCHES:
            yield key,raw.sum(1),raw
            if key=="split":
                for i,k in enumerate(PARTS):
                    yield k,raw[:,i],None
        else:
            yield key,raw,None


def closeup(f,y):
    pairs = prior.adjacent(f)
    pixels = encode(f.truth)
    bright = f.truth @ prior.LUMA > .5
    forward_bright = f.rgb @ prior.LUMA > .5
    slots = f.x[:,8:].argmax(1)
    counts = np.bincount(slots,minlength=6)
    record = dict(pixels=len(pixels),teacher_detail=prior.detail(pixels,pairs),
                  bright_pixels=int(bright.sum()),forward_bright_pixels=int(forward_bright.sum()),
                  overlap=int((bright&forward_bright).sum()),
                  counts=counts.tolist(),values={})
    if y is not None:
        record.update(layer_rms=[rms(y[:,i]) for i in range(4)],
                      reconstruction=float(np.max(abs(f.rgb+y.sum(1)-f.truth))))
    return record, (pairs,pixels,bright,forward_bright,slots,counts)


def measure(f,y,key,delta,parts,ctx):
    pairs,pixels,bright,forward_bright,slots,counts = ctx
    assert np.isfinite(delta).all()
    rendered = np.clip(f.rgb+delta,0,1)
    display = encode(rendered)
    err = np.abs(display.astype("f")-pixels).mean(1)
    totals = np.bincount(slots,weights=err,minlength=6)
    result = dict(mae=float(err.mean()),bright=float(err[bright].mean()) if bright.any() else None,
                  forward_bright=float(err[forward_bright].mean()) if forward_bright.any() else None,
                  detail=prior.detail(display,pairs),nrmse=rms(rendered-f.truth)/rms(f.truth),
                  by_material=[float(v/n) if n else None for v,n in zip(totals,counts)])
    if parts is not None and y is not None:
        result["error"] = [rms(parts[:,i]-y[:,i])/rms(y[:,i]) for i in range(4)]
        result["amplitude"] = [rms(parts[:,i])/rms(y[:,i]) for i in range(4)]
        # Negative values indicate a useful contribution to final MAE.
        result["contribution"] = [result["mae"]-float(np.abs(encode(f.rgb+delta-parts[:,i]).astype("f")
                                              -pixels).mean()) for i in range(4)]
    return result,rendered


def probes(scene,pose,f):
    recolored = p12.capture(scene,pose,recolor=True)
    assert np.array_equal(recolored.rgb,f.rgb[:,[1,2,0]]) and np.array_equal(recolored.x,f.x)
    recolored.full,recolored.routed = f.full,f.routed
    other = p13.capture(scene,[pose[0]+10,*pose[1:]])
    a,b = p12.match(f,other)
    same = f.ids[a]==other.ids[b]
    ix = np.random.default_rng(231).choice(int(same.sum()),8192,replace=False)
    a,b = a[same][ix],b[same][ix]
    subset = SimpleNamespace(**{k:getattr(other,k)[b] for k in ("rgb","x","marks","full","routed")})
    return recolored,subset,a


def evaluate(models,grade):
    report = dict(labels=LABELS,mac=MAC,parts=PARTS,scenes=NAMES,lights=p13.LIGHTS,seeds=p0.SEEDS,
                  materials=p12.FEATURES[8:],grade=grade.tolist(),frames=[],sensitivity=[],consistency=[],summary={},
                  sources=prior.hashes()|{"results/P15/weights.json":checksum(p15.WEIGHTS),
                                          "results/P14/report.json":checksum(p14.OUT/"report.json")})
    old = json.loads((p14.OUT/"report.json").read_text(encoding="utf8"))
    n,previous = 0,[]
    for group,scene,poses,trio in groups():
        ys = [None]
        if len(trio)==3:
            ys = p15.decompose(trio,grade)
            report["sensitivity"].append(dict(group=group,scene=scene,pose=poses[0],
                                               **layer_check(trio,ys,grade)))
            for f,y in zip(trio,ys):
                f.signed = y[:,3] @ prior.LUMA
                f.contrast = np.sqrt(p15.smooth(f,y[:,3]**2,SIGMA).mean(1))
            for i in range(3):
                for j in range(i):
                    report["consistency"].append(dict(scene=scene,poses=[poses[i],poses[j]],
                        **consistency(trio[i],trio[j],"light")))
                if group=="train":
                    for cameras,images in previous:
                        report["consistency"].append(dict(scene=scene,poses=[poses[i],cameras[i]],
                            **consistency(trio[i],images[i],"view")))
            if group=="train":
                previous.append((poses,trio))
            else:
                previous.clear()
        if group=="light":
            recolor,orbit,ids = probes(scene,poses[0],trio[0])
            prior_rgb = {}
        for j,(f,y,pose) in enumerate(zip(trio,ys,poses)):
            row,ctx = closeup(f,y)
            row.update(group=group,scene=scene,pose=pose)
            for seed in range(len(p0.SEEDS)):
                def run(frame):
                    return flatten(p15.predictions(frame,models,grade,seed))
                if group=="light" and j==0:
                    rotated,turned = run(recolor),run(orbit)
                for key,delta,parts in run(f):
                    info,rgb = measure(f,y,key,delta,parts,ctx)
                    if group=="light":
                        if j==0:
                            kr,dr,_ = next(rotated)
                            kt,dt,_ = next(turned)
                            assert kr==kt==key
                            prior_rgb[key,seed] = rgb
                            shift = np.clip(recolor.rgb+dr,0,1)-rgb
                            diff = recolor.rgb-f.rgb
                            info.update(palette_error=rms(shift-diff)/rms(diff),
                                palette_gain=float((shift*diff).sum()/(diff**2).sum()),
                                orbit=rms(np.clip(orbit.rgb+dt,0,1)-orbit.rgb-(rgb[ids]-f.rgb[ids])))
                        else:
                            info["change"] = rms(rgb-prior_rgb[key,seed]-(f.truth-trio[0].truth))
                    if group!="train" and key in ("forward","E","H"):
                        base = old["frames"][n]
                        assert base["pose"]==pose and base["scene"]==scene
                        ref = base["values"][key][0 if key=="forward" else seed]
                        assert abs(info["mae"]-ref["mae"])<.001
                    row["values"].setdefault(key,[]).append(info)
            report["frames"].append(row)
            n += int(group!="train")
            print(group,scene,pose[:3],flush=True)
    assert n==11
    summarize(report)
    (OUT/"report.json").write_text(json.dumps(report,ensure_ascii=False,indent=1,allow_nan=False)+"\n",
                                   encoding="utf8")
    return report


def summarize(report):
    for key in [*LABELS,*PARTS]:
        def median(metric,group="light",top=False):
            return np.median([v[metric] for r in report["frames"] if r["group"]==group
                              and (not top or r["pose"][2]==3)
                              for v in r["values"][key] if v.get(metric) is not None],axis=0).tolist()
        row = {name:median(name) for name in ("mae","bright","forward_bright","detail","nrmse","palette_gain",
                                             "palette_error","orbit","change")}
        row.update(train=median("mae","train"),angle=median("mae","angle"),top=median("mae",top=True),
                   cape=median("mae","cape"))
        if key in BRANCHES:
            row.update(train_error=median("error","train"),error=median("error"),
                       contribution=median("contribution"),amplitude=median("amplitude"))
        report["summary"][key] = row


def plate(image):
    buf = BytesIO()
    image.save(buf,format="PNG")
    return base64.b64encode(buf.getvalue()).decode()


def overview(rows):
    page = Image.new("RGB",(1504,1240),"#f2f1eb")
    paint = ImageDraw.Draw(page)
    font = Path(os.environ.get("WINDIR",""))/"Fonts/msyh.ttc"

    def label(x,y,text,size=17):
        face = ImageFont.truetype(str(font),size) if font.exists() else ImageFont.load_default(size)
        paint.text((x,y),text,font=face,fill="#1c3448",anchor="ma")

    label(752,12,"P1.5    /    四项同时监督    ·    各项单独加回前向    ·    种子 17",24)
    for i,title in enumerate(["原始前向","全局调色","稳定外观","随光变化","高频细节","完整合成"]):
        label(220+i*232,62,title)
    for n,(scene,images,targets) in enumerate(rows):
        for j,series in enumerate((images,targets)):
            top = 98+380*n+183*j
            label(52,top+49,NAMES[scene],15)
            label(52,top+80,"网络" if j==0 else "目标")
            label(52,top+109,"顶光" if scene==2 else "左前光",14)
            for i,image in enumerate(series):
                page.paste(image.crop((0,53,512,459)).resize((226,179),Image.Resampling.LANCZOS),
                           (107+i*232,top))
    page.save(OUT/"overview.jpg",quality=95,subsampling=0)


def publish(models,grade):
    from p13_source import BASE
    report = json.loads((OUT/"report.json").read_text(encoding="utf8"))
    assert all(checksum(HERE/path)==value for path,value in report["sources"].items())
    weights = json.loads(p15.WEIGHTS.read_text(encoding="utf8"))["models"]
    for k in ("E","H"):
        weights[k] = [[a.tolist() for a in net] for net in models[k]]
    rows,plates,poses = [],[],[]
    for group,scene,cameras,trio in groups():
        if group=="angle":
            break
        if group=="train" and cameras[0][0]!=0:
            continue
        for j,(f,pose,y) in enumerate(zip(trio,cameras,p15.decompose(trio,grade))):
            poses.append(dict(scene=scene,pose=pose))
            refs = [preview(f,f.truth),*(preview(f,f.rgb+y[:,i]) for i in range(4))]
            plates.append([plate(img) for img in refs])
            if j==(2 if scene==2 else 0):
                raw = p0.infer(p15.design(f),models["joint"][0]).reshape(-1,4,3)
                original = preview(f,f.rgb)
                images = [original,*(preview(f,f.rgb+raw[:,i]) for i in range(4)),
                          preview(f,f.rgb+raw.sum(1))]
                rows.append((scene,images,[original,*refs[1:],refs[0]]))
    assert len(plates)==9 and len(rows)==3
    overview(rows)
    short = {k:report[k] for k in ("scenes","labels","parts","summary","seeds","mac","grade")}
    short["frames"] = poses
    data = dict(models=weights,plates=plates,report=short,columns=p14.JOINT,branches=BRANCHES,
                legacy=[i+3 if i in p13.MODES["direct"] else -1 for i in range(p13.CHANNELS)],
                controls=p12.DEFAULT)
    js = BASE+"\n"+"\n".join((HERE/f).read_text(encoding="utf8") for f in ("p12_infer.js","p14_infer.js"))
    css = (HERE/"viewer_p12.html").read_text(encoding="utf8").split("<style>")[1].split("</style>")[0]
    html = (HERE/"viewer_p15.html").read_text(encoding="utf8")
    html = html.replace("/*BASE_STYLE*/",css).replace("/*JS*/",js)
    (OUT/"compare.html").write_text(html.replace("/*DATA*/null",json.dumps(data,ensure_ascii=False,
        separators=(",",":"),allow_nan=False)),encoding="utf8")


if __name__=="__main__":
    if "--reuse" not in sys.argv:
        p15.train()
    networks,grade = p15.load()
    evaluate(networks,grade)
    publish(networks,grade)
