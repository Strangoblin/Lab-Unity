"""P1.6: test light-only labels, color fidelity, controls and transfer independently."""
import base64
from io import BytesIO
import json
import os
from pathlib import Path
import sys

import p0
import numpy as np
from PIL import Image, ImageDraw, ImageFont
import p12
import p13
import p14_views as prior
import p16
from p10_views import rms, checksum, NAMES
from p11_cards import encode, decode
from p12_views import preview
from p13_views import LUMA
from p16 import OUT, DEFAULT, HELD, teacher, compose, inputs, predict

HERE = p13.HERE
LABELS = dict(forward="原始前向",rgb="RGB → 响应",direct="直射 → 响应",region="表面 → 区域",
              surface="表面 → 响应",guard="表面 → 响应 · 暗部保护",joint="联合 → 响应",
              image="联合 → 响应 · 仅成图监督",free="仅成图监督 · 不限响应",delta="联合 → 颜色残差",color="联合 → 最终颜色")
CONTROLS = ["cut","shift","width"]


def mae(x,y):
    return float(np.abs(encode(x).astype("f")-encode(y)).mean())


def iou(a,b):
    union = (a|b).sum()
    return float((a&b).sum()/union) if union else None


def run(data,key,net):
    if key=="free":
        raw = p0.infer(data[:,p16.SPECS["image"][0]],net)
        return compose(data[:,:3],raw),raw
    if key=="guard":
        rgb,fields = predict(data,"surface",net)
        dark = data[:,4]==0
        rgb[dark],fields[dark] = data[dark,:3],0
        return rgb,fields
    return predict(data,key,net)


def target(f,controls):
    masks,fields = teacher(f.x,controls)
    truth = compose(f.rgb,fields)
    dark = f.x[:,1]==0
    assert np.array_equal(truth[dark],f.rgb[dark])
    assert np.array_equal(compose(f.rgb,fields*0),f.rgb)
    return masks,fields,truth


def compare(y,raw,key,goal,regions):
    masks,fields,truth = goal
    dark,metal,bright,glint,mat = regions
    errors = np.abs(encode(y).astype("f")-encode(truth)).mean(1)
    assert np.isfinite(y).all() and y.min()>=0 and y.max()<=1
    def mean(m):
        return float(errors[m].mean()) if m.any() else None
    row = dict(mae=float(errors.mean()),rms=rms(y-truth),dark=mean(dark),metal=mean(metal),
               bright=mean(bright),glint=mean(glint),iou=iou(y@LUMA>.5,bright),
               by_material=[mean(mat==i) for i in range(6)])
    if raw is not None:
        ref = masks if key=="region" else fields
        row["map_iou"] = [iou(a>.5,b>.5) for a,b in zip(raw.T,ref.T)]
        row["map_rms"] = [rms(a-b) for a,b in zip(raw.T,ref.T)]
    return row


def reprojection(scene,f,pose):
    g = p13.capture(scene,[pose[0]+10,*pose[1:]])
    i,j = p12.match(f,g)
    same = f.ids[i]==g.ids[j]
    i,j = i[same],j[same]
    keep = np.random.default_rng(231).choice(len(i),8192,replace=False)
    i,j = i[keep],j[keep]
    return i,inputs(g.rgb[j],g.x[j],DEFAULT),target(g,DEFAULT)[2][j]


def interventions(f):
    # Each knob moves alone, with no change of camera, light, geometry or albedo.
    take = np.random.default_rng(637).choice(len(f.rgb),16384,replace=False)
    x,rgb = f.x[take],f.rgb[take]
    for axis,name in enumerate(CONTROLS):
        u = np.eye(3,dtype="f")[axis]*.5
        a,b = inputs(rgb,x,-u),inputs(rgb,x,u)
        target_delta = compose(rgb,teacher(x,u)[1])-compose(rgb,teacher(x,-u)[1])
        assert rms(target_delta)>0
        yield name,a,b,target_delta


def evaluate(models):
    nets = dict(forward=[None],**models,guard=models["surface"],free=models["image"])
    calibration = p16.calibrate()
    tint = np.array(calibration["tint"],"f")
    report = dict(labels=LABELS,lights=p13.LIGHTS,scenes=NAMES,seeds=p0.SEEDS,
        materials=p12.FEATURES[8:],contract=p16.contract(),held=HELD,frames=[],summary={},calibration=calibration,
        hashes={"results/P16/weights.json":checksum(p16.WEIGHTS),
                "results/P13/test_teacher.png":checksum(p13.OUT/"test_teacher.png"),
                "results/P12/transfer_teacher.png":checksum(p12.OUT/"transfer_teacher.png"),
                "results/P12/teacher.png":checksum(p12.OUT/"teacher.png")})
    for group,scene,pose,art,original in prior.frames():
        f = p13.capture(scene,pose)
        assert np.array_equal(encode(f.rgb),original[f.mask])
        base = f.base.copy()
        data = inputs(f.rgb,f.x,DEFAULT)
        goal = target(f,DEFAULT)
        masks,fields,truth = goal
        old = decode(art[f.mask])
        calibrated = compose(f.rgb,fields,tint)
        mat = f.x[:,8:].argmax(1)
        regions = (f.x[:,1]==0,mat==4,truth@LUMA>.5,masks[:,2]>.5,mat)
        row = dict(group=group,scene=scene,pose=pose,pixels=len(data),values={},
            counts=np.bincount(mat,minlength=6).tolist(),mask_counts=(masks>.5).sum(0).tolist(),
            forward_to_art=mae(f.rgb,old),teacher_to_art=mae(truth,old),
            calibrated_to_art=mae(calibrated,old),
            dark_to_art=mae(truth[regions[0]],old[regions[0]]),
            old_bright=int((old@LUMA>.5).sum()),new_bright=int(regions[2].sum()),
            overlap=int((regions[2]&(old@LUMA>.5)).sum()),dark=int(regions[0].sum()))
        light = group=="light"
        first = light and pose[2]==0
        if light:
            held_x = inputs(f.rgb,f.x,HELD)
            held_y = target(f,HELD)[2]
            knobs = list(interventions(f))
            if first:
                before,old_truth,old_rgb = f,truth,{}
                ia,rot,rot_goal = reprojection(scene,f,pose)
                recolor = p12.capture(scene,pose,recolor=True)
                assert np.array_equal(recolor.x,f.x) and np.array_equal(recolor.rgb,f.rgb[:,[1,2,0]])
                assert np.array_equal(recolor.base,f.base[:,[1,2,0]])
                palette = inputs(recolor.rgb,recolor.x,DEFAULT)
                palette_goal = compose(recolor.rgb,fields)
            else:
                assert all(np.array_equal(getattr(f,k),getattr(before,k))
                           for k in ("mask","depth","ids","slot","base"))
        for key,models_k in nets.items():
            scores = []
            for seed,net in enumerate(models_k):
                y,raw = run(data,key,net)
                item = compare(y,raw,key,goal,regions)
                if key=="guard":
                    cy = compose(f.rgb,raw,tint)
                    item.update(calibrated_mae=mae(cy,calibrated),calibrated_to_art=mae(cy,old))
                if light:
                    item["held"] = mae(run(held_x,key,net)[0],held_y)
                    if first:
                        old_rgb[key,seed] = y
                        item["orbit_error"] = rms((run(rot,key,net)[0]-y[ia])-(rot_goal-truth[ia]))
                        shifted = run(palette,key,net)[0]
                        item["recolor"] = mae(shifted,palette_goal)
                        item["palette_change"] = rms((shifted-y)-(palette_goal-truth))
                    else:
                        item["change"] = rms((y-old_rgb[key,seed])-(truth-old_truth))
                    for name,a,b,ref in knobs:
                        delta = run(b,key,net)[0]-run(a,key,net)[0]
                        item[name] = rms(delta-ref)/rms(ref)
                scores.append(item)
            row["values"][key] = scores
        assert np.array_equal(base,f.base)
        report["frames"].append(row)
        print(group,scene,pose[:3],flush=True)
    for k,nets_k in nets.items():
        def med(name,group="light",top=False):
            values = [v[name] for f in report["frames"] if f["group"]==group and
                      (not top or f["pose"][2]==3) for v in f["values"][k] if v.get(name) is not None]
            return np.nanmedian(np.array(values,float),axis=0).tolist()
        summary = {n:med(n) for n in ("mae","rms","iou","dark","metal","glint","bright","recolor",
                                      "palette_change","orbit_error","change","held",*CONTROLS)}
        summary.update(top=med("mae",top=True),angle=med("mae","angle"),cape=med("mae","cape"),
                       mac=sum(m.size for m in nets_k[0][::2]) if nets_k[0] else 0)
        if k not in ("forward","delta","color"):
            summary.update(map_iou=med("map_iou"),map_rms=med("map_rms"))
        report["summary"][k] = summary
    (OUT/"report.json").write_text(json.dumps(report,ensure_ascii=False,indent=1,allow_nan=False)+"\n",
                                   encoding="utf8")
    return report


def save_training():
    # Preserve a lossless input/target atlas. The floating point labels are regenerated
    # from the raster rather than decoded from display images.
    originals,targets = [Image.new("RGB",(1536,1536),"white") for _ in range(2)]
    excluded = []
    for i,pose in enumerate(p16.POSES):
        f = p13.capture(0,pose)
        xy = ((i%3)*512,(i//3)*512)
        originals.paste(preview(f,f.rgb),xy)
        targets.paste(preview(f,target(f,DEFAULT)[2]),xy)
        excluded.append(int((f.x[:,12]>0).sum()))
    assert excluded==json.loads(p16.WEIGHTS.read_text())["excluded"]
    originals.save(OUT/"train_forward.png")
    targets.save(OUT/"train_teacher.png")


def overview(rows):
    page = Image.new("RGB",(1512,1248),"#f2f1eb")
    paint = ImageDraw.Draw(page)
    font = Path(os.environ.get("WINDIR",""))/"Fonts/msyh.ttc"

    def label(x,y,text,size=17):
        face = ImageFont.truetype(str(font),size) if font.exists() else ImageFont.load_default(size)
        paint.text((x,y),text,font=face,fill="#1c3448",anchor="ma")

    label(756,10,"P1.6    /    配对光照教师    ·    表面响应与暗部保护    ·    种子 17",24)
    for i,t in enumerate(["原始前向","受控教师","网络重建","灯塔校色后 · 网络","原艺术参考"]):
        label(235+i*282,57,t)
    for row,(scene,light,images) in enumerate(rows):
        top = 93+row*287
        label(46,top+105,NAMES[scene],15)
        label(46,top+136,"顶光" if light==3 else "左前光",15)
        for i,img in enumerate(images):
            page.paste(img.resize((278,278),Image.Resampling.LANCZOS),(96+i*282,top))
    page.save(OUT/"overview.jpg",quality=95,subsampling=0)


def publish(models):
    from p13_source import BASE
    report = json.loads((OUT/"report.json").read_text(encoding="utf8"))
    assert all(checksum(HERE/name)==digest for name,digest in report["hashes"].items())
    assert report["calibration"]["sources"]==p13.sources()
    tint = np.asarray(report["calibration"]["tint"],"f")
    rows,plates = [],[]
    atlas = Image.new("RGB",(1536,1024),"white")
    maps = Image.new("RGB",(1536,1024),"black")
    for j,(group,scene,pose,art,original) in enumerate(prior.frames()):
        buf = BytesIO()
        Image.fromarray(art).save(buf,format="PNG")
        plates.append(base64.b64encode(buf.getvalue()).decode())
        if group!="light":
            continue
        f = p13.capture(scene,pose)
        _,fields,truth = target(f,DEFAULT)
        xy = ((j%3)*512,(j//3)*512)
        atlas.paste(preview(f,truth),xy)
        # False-color response visualization, no display gamma transform.
        pixels = np.zeros((512,512,3),"u1")
        pixels[f.mask] = np.rint(255*fields[:,[2,1,3]]).astype("u1")
        maps.paste(Image.fromarray(pixels),xy)
        if pose[2] in (0,3):
            y,raw = run(inputs(f.rgb,f.x,DEFAULT),"guard",models["surface"][0])
            images = [preview(f,rgb) for rgb in (f.rgb,truth,y,compose(f.rgb,raw,tint))]
            rows.append((scene,pose[2],images+[Image.fromarray(art)]))
    atlas.save(OUT/"test_teacher.png")
    maps.save(OUT/"responses.png")
    overview(rows)
    short = {k:report[k] for k in ("contract","summary","seeds","labels","scenes","lights","held","calibration")}
    short["frames"] = [dict(scene=f["scene"],pose=f["pose"],group=f["group"]) for f in report["frames"]]
    data = dict(plates=plates,report=short,models=json.loads(p16.WEIGHTS.read_text())["models"])
    js = BASE+"\n"+"\n".join((HERE/name).read_text(encoding="utf8")
                             for name in ("p12_infer.js","p14_infer.js","p16_light.js"))
    css = (HERE/"viewer_p12.html").read_text(encoding="utf8").split("<style>")[1].split("</style>")[0]
    html = (HERE/"viewer_p16.html").read_text(encoding="utf8")
    html = html.replace("/*BASE_STYLE*/",css).replace("/*JS*/",js)
    (OUT/"compare.html").write_text(html.replace("/*DATA*/null",json.dumps(data,ensure_ascii=False,
        separators=(",",":"),allow_nan=False)),encoding="utf8")


if __name__=="__main__":
    if "--reuse" not in sys.argv:
        p16.train()
    models = p16.load()
    evaluate(models)
    save_training()
    publish(models)
