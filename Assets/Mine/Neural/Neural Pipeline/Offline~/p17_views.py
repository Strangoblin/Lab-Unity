"""Cross-scene, control and isolated brush tests for the optional P1.7 teachers."""
import base64
from io import BytesIO
import json
from pathlib import Path
import os
import sys

import p0
import numpy as np
from PIL import Image, ImageDraw, ImageFont

import p12
import p13
import p14_views as prior
import p17 as p
from p10_views import NAMES, checksum, rms
from p11_cards import encode, decode
from p12_views import preview
from p16_views import mae, iou
from p17 import OUT, HERE, STYLES, HELD

LABELS = dict(round="圆形高光",legacy="旧光照特征",plane="有向坐标",aligned="对齐坐标",
              atlas="完整画域训练",merged="完整画域 · 合并监督")
DEFAULT = (0,0)
THRESHOLD = .1


def score(base,style,pred,truth):
    y,t = p.compose(base,style,pred),p.compose(base,style,truth)
    err = np.abs(encode(y).astype("f")-encode(t)).mean(1)
    ink = truth.max(1)>THRESHOLD
    proposed = pred.max(1)>THRESHOLD
    assert np.isfinite(y).all()
    row = dict(mae=float(err.mean()),ink=float(err[ink].mean()) if ink.any() else None,
        iou=iou(ink,proposed),false_positive=int((proposed&~ink).sum()),
        nrmse=rms(y-t)/rms(t-base) if rms(t-base)>0 else None)
    if truth.shape[1]==pred.shape[1]:
        row["parts"] = [iou(a>THRESHOLD,b>THRESHOLD) for a,b in zip(truth.T,pred.T)]
    return row,y,t


def matching(f,scene,pose):
    g = p13.capture(scene,[pose[0]+10,*pose[1:]])
    i,j = p12.match(f,g)
    same = f.ids[i]==g.ids[j]
    i,j = i[same],j[same]
    assert len(i)>8192
    return g,p.frame(g,pose),i,j


def evaluate(models):
    styles = {}
    for style,nets in models.items():
        styles[style] = dict(summary={},frames=[],mac={k:sum(w.size for w in v[0][::2]) for k,v in nets.items()})
    report = dict(styles=styles,seeds=p0.SEEDS,held=HELD,threshold=THRESHOLD,
        hashes={q.relative_to(HERE).as_posix():checksum(q) for q in
        [p.WEIGHTS,HERE/"p17_styles.json",p.p16.OUT/"report.json",p13.OUT/"test_teacher.png",
         p12.OUT/"transfer_teacher.png",p12.OUT/"teacher.png"]})
    starts = {}
    for group,scene,pose,art,original in prior.frames():
        f = p13.capture(scene,pose)
        assert np.array_equal(encode(f.rgb),original[f.mask])
        uv,base = p.frame(f,pose),p.base(f)
        old = decode(art[f.mask])
        light = group=="light"
        first = light and pose[2]==0
        if first:
            g,uv2,i,j = matching(f,scene,pose)
            base2 = p.base(g)
            swapped = p12.capture(scene,pose,recolor=True)
            assert np.array_equal(f.x,swapped.x) and np.array_equal(f.base[:,[1,2,0]],swapped.base)
            swapped_base = p.base(swapped)
            anchor = f
        elif light:
            assert all(np.array_equal(getattr(f,k),getattr(anchor,k)) for k in ("mask","ids","base","slot","depth"))
        for style,nets in models.items():
            def get(key,net,control=DEFAULT):
                return p.predict(f,uv,control,style,key,net)
            truth = get("target",None)
            target = p.compose(base,style,truth)
            allow = p.eligibility(f,style)>0
            assert np.array_equal(p.compose(base,style,truth,0),base)
            assert np.array_equal(target[~allow],base[~allow])
            if first:
                truth2 = p.predict(g,uv2,DEFAULT,style,"target",None)
                assert np.array_equal(p.eligibility(f,style),p.eligibility(swapped,style))
            if light:
                held = get("target",None,HELD)
                shift = [get("target",None,(s,0)) for s in (-.55,.55)]
                shifted = p.compose(base,style,shift[1])-p.compose(base,style,shift[0])
            row = dict(group=group,scene=scene,pose=pose,pixels=len(uv),
                active=int((truth.max(1)>THRESHOLD).sum()),parts=(truth>THRESHOLD).sum(0).tolist(),
                base_art=mae(base,old),target_art=mae(target,old),values={})
            for key,networks in {"round":[None],**nets}.items():
                items = []
                for seed,net in enumerate(networks):
                    pred = get(key,net)
                    info,y,t = score(base,style,pred,truth)
                    assert np.array_equal(y[~allow],base[~allow])
                    if light:
                        info["held_iou"] = score(base,style,get(key,net,HELD),held)[0]["iou"]
                        delta = (p.compose(base,style,get(key,net,(.55,0)))-
                                 p.compose(base,style,get(key,net,(-.55,0))))
                        info["shift"] = rms(delta-shifted)/rms(shifted)
                        if first:
                            starts[style,key,seed] = y-t
                            z = p.predict(g,uv2,DEFAULT,style,key,net)
                            info["orbit"] = rms(
                                p.compose(base2[j],style,z[j])-p.compose(base2[j],style,truth2[j])-(y[i]-t[i]))
                            info["recolor"] = mae(p.compose(swapped_base,style,pred),p.compose(swapped_base,style,truth))
                        else:
                            info["change"] = rms(y-t-starts[style,key,seed])
                    items.append(info)
                row["values"][key] = items
            styles[style]["frames"].append(row)
        print(group,scene,pose[:3],flush=True)
    for style,record in styles.items():
        for key in record["frames"][0]["values"]:
            def median(name,group="light"):
                values = [v[name] for f in record["frames"] if f["group"]==group
                          for v in f["values"][key] if v.get(name) is not None]
                return np.nanmedian(np.asarray(values,float),axis=0).tolist()
            row = {k:median(k) for k in ("iou","mae","ink","nrmse","held_iou","shift","orbit","recolor","change")}
            row.update(angle=median("iou","angle"),cape=median("iou","cape"),mac=record["mac"].get(key,0))
            if key not in ("round","merged"):
                row["parts"] = median("parts")
            record["summary"][key] = row
    (OUT/"report.json").write_text(json.dumps(report,ensure_ascii=False,indent=1,allow_nan=False)+"\n",encoding="utf8")
    return report


def sheet(style,images):
    page = Image.new("RGB",(1480,1180),"#f2f1eb")
    paint = ImageDraw.Draw(page)
    font = Path(os.environ.get("WINDIR",""))/"Fonts/msyh.ttc"
    def label(x,y,text,size=16):
        face = ImageFont.truetype(str(font),size) if font.exists() else ImageFont.load_default(size)
        paint.text((x,y),text,font=face,fill="#1c3448",anchor="ma")
    label(740,10,"P1.7    /    "+STYLES[style]["title"]+"    ·    种子 17",25)
    for col,title in enumerate(["无高光底图","独立蒙版","高光教师","旧特征","完整画域训练"]):
        label(226+col*276,56,title,17)
    for n,(scene,light,series) in enumerate(images):
        y = 88+n*272
        label(44,y+101,NAMES[scene],14)
        label(44,y+128,"顶光" if light==3 else "左前光",14)
        for col,img in enumerate(series):
            page.paste(img.resize((268,268),Image.Resampling.LANCZOS),(92+col*276,y))
    page.save(OUT/(style+".jpg"),quality=96,subsampling=0)


def publish(models):
    report = json.loads((OUT/"report.json").read_text(encoding="utf8"))
    assert all(checksum(HERE/k)==v for k,v in report["hashes"].items())
    plates,poses = [],[]
    rows = {s:[] for s in STYLES}
    names = ["base",*STYLES,*(s+"_mask" for s in STYLES)]
    atlases = {k:Image.new("RGB",(1536,1024)) for k in names}
    for n,(group,scene,pose,art,_) in enumerate(prior.frames()):
        stream = BytesIO()
        Image.fromarray(art).save(stream,format="PNG")
        plates.append(base64.b64encode(stream.getvalue()).decode())
        poses.append(dict(scene=scene,group=group,pose=pose))
        if group!="light":
            continue
        f = p13.capture(scene,pose)
        uv,under = p.frame(f,pose),p.base(f)
        pos = (512*(n%3),512*(n//3))
        original = preview(f,under)
        atlases["base"].paste(original,pos)
        for style in STYLES:
            def layer(k):
                net = None if k=="target" else models[style][k][0]
                return p.predict(f,uv,DEFAULT,style,k,net)
            raw = layer("target")
            image = preview(f,p.compose(under,style,raw))
            mask = np.zeros((512,512,3),"u1")
            mask[f.mask,:raw.shape[1]] = np.rint(255*raw).astype("u1")
            ink = Image.fromarray(mask)
            atlases[style].paste(image,pos)
            atlases[style+"_mask"].paste(ink,pos)
            if pose[2] in (0,3):
                previews = [preview(f,p.compose(under,style,layer(k))) for k in ("legacy","atlas")]
                rows[style].append((scene,pose[2],[original,ink,image,*previews]))
    for k,img in atlases.items():
        img.save(OUT/(k+".png"))
    for s in STYLES:
        sheet(s,rows[s])
    data = dict(report=p.contract(),poses=poses,scenes=NAMES,labels=LABELS,plates=plates,
        tables={k:base64.b64encode(table.tobytes()).decode() for k,table in p.TABLES.items()},
        scores={k:r["summary"] for k,r in report["styles"].items()},
        models=json.loads(p.WEIGHTS.read_text())["models"])
    js = p13.JS+"\n"+"\n".join((HERE/file).read_text(encoding="utf8") for file in
                            ("p12_infer.js","p14_infer.js","p16_light.js","p17_infer.js"))
    css = (HERE/"viewer_p12.html").read_text(encoding="utf8").split("<style>")[1].split("</style>")[0]
    html = (HERE/"viewer_p17.html").read_text(encoding="utf8").replace("/*BASE_STYLE*/",css)
    html = html.replace("/*JS*/",js).replace("/*DATA*/null",json.dumps(data,ensure_ascii=False,
                                  allow_nan=False,separators=(",",":")))
    (OUT/"compare.html").write_text(html,encoding="utf8")


if __name__=="__main__":
    if "--reuse" not in sys.argv:
        p.train()
    networks = p.load()
    evaluate(networks)
    publish(networks)
