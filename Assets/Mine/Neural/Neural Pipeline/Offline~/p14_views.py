"""P1.4 paired transfer tests, fixed-light palette intervention and browser publication."""
import base64
import json
import os
from pathlib import Path
import sys
import p0
import numpy as np
from PIL import Image, ImageDraw, ImageFont

import p12
import p13
import p14
from p10_views import NAMES, checksum, rms
from p11_cards import encode, decode
from p12_views import preview, score
from p13_views import LUMA
from p14 import OUT, design, predict, mix

HERE = p13.HERE
LABELS = dict(forward="原始前向", A="RGB → 调色", B="RGB → 残差", C="RGB → 成图",
              I="表面 → 调色", D="表面 → 残差", J="表面 → 成图",
              K="联合 → 调色", E="联合 → 残差", F="联合 → 成图", G="联合 + 邻域 → 残差",
              L="精简表面 → 残差", M="RGB + 精简 → 残差", H="P1.3 精简 · 冻结")


def frames():
    test = p13.sheet("test_teacher")
    sources = p13.sheet("test_forward")
    for j, pose in enumerate(p13.TEST):
        yield "light", j//3+1, pose, test[j], sources[j]
    other = p12.sheet("transfer_teacher")
    original = p12.sheet("transfer_forward")
    for j in (1,2,4,5):
        yield "angle", j//3+1, p13.TRANSFER[j], other[j], original[j]
    yield "cape", 0, p13.VIEWS[5], p12.sheet("teacher")[5], p12.sheet("forward")[5]


def adjacent(f):
    # Adjacent interior samples in the same material slot and object.
    index = np.full(f.mask.shape, -1)
    index[f.mask] = np.arange(len(f.rgb))
    index[f.crease] = -1
    pairs = []
    for grid in (index, index.T):
        i,j = grid[:, :-1].ravel(), grid[:, 1:].ravel()
        keep = (i>=0)&(j>=0)&(f.ids[i]==f.ids[j])&(f.slot[i]==f.slot[j])
        pairs.append((i[keep], j[keep]))
    return np.concatenate(pairs, axis=1)


def detail(rgb, pairs):
    gray = rgb.astype("f") @ LUMA
    return float(np.abs(gray[pairs[0]]-gray[pairs[1]]).mean())


def measure(f, teacher, models):
    goal = teacher[f.mask]
    truth = decode(goal)
    x = design(f)
    pairs = adjacent(f)
    high = truth @ LUMA > .5
    material = f.x[:, 8:].argmax(1)
    counts = np.bincount(material, minlength=6)
    values = {}
    base = f.base.copy()
    for key, nets in models.items():
        items = []
        for net in nets:
            y = predict(f, x, key, net)
            assert np.isfinite(y).all() and np.array_equal(mix(f.rgb, y, 0), f.rgb)
            pixels = encode(y)
            errors = np.abs(pixels.astype("f")-goal).mean(1)
            totals = np.bincount(material, weights=errors, minlength=6)
            items.append(dict(mae=float(errors.mean()), nrmse=rms(y-truth)/rms(truth),
                half=score(mix(f.rgb, y, .5), truth)[0], detail=detail(pixels, pairs),
                bright=float(errors[high].mean()) if high.any() else None,
                by_material=[float(v/n) if n else None for v,n in zip(totals, counts)]))
        values[key] = items
    assert np.array_equal(f.base, base)
    return dict(pixels=len(x), bright_pixels=int(high.sum()), material_pixels=counts.tolist(),
                teacher_detail=detail(goal, pairs), pairs=pairs.shape[1], values=values)


def response(scene, pose, a, models):
    # Check the exact intervention with an independent rerender of the palette.
    b = p12.capture(scene, pose, recolor=True)
    assert np.array_equal(b.base, a.base[:, [1,2,0]]) and np.array_equal(b.rgb, a.rgb[:, [1,2,0]])
    assert np.array_equal(a.mask,b.mask) and np.array_equal(a.x,b.x)
    b.full = a.full
    b.routed = a.routed
    assert np.array_equal(a.marks,b.marks)
    c = p13.capture(scene, [pose[0]+10, *pose[1:]])
    i,j = p12.match(a,c)
    same = a.ids[i]==c.ids[j]
    i,j = i[same], j[same]
    subset = np.random.default_rng(231).choice(len(i), 8192, replace=False)
    i,j = i[subset], j[subset]
    xa,xb,xc = map(design,(a,b,c))
    delta = b.rgb-a.rgb
    norm = float((delta**2).sum())
    assert norm>0
    values = {}
    for key,nets in models.items():
        values[key] = []
        for net in nets:
            first = predict(a, xa, key, net)
            shift = predict(b, xb, key, net)-first
            last = predict(c, xc, key, net)
            change = (last[j]-c.rgb[j])-(first[i]-a.rgb[i])
            values[key].append(dict(palette_gain=float((shift*delta).sum()/norm),
                palette_error=rms(shift-delta)/rms(delta), orbit=rms(change)))
    return dict(scene=scene, pose=pose, pairs=len(i), values=values)


def relight(a, b, ta, tb, models):
    assert all(np.array_equal(getattr(a,k),getattr(b,k)) for k in ("mask","ids","depth","base","slot"))
    xa,xb = design(a), design(b)
    direct = b.x[:,1]-a.x[:,1]
    active = (abs(direct)>.25)&~a.crease[a.mask]&~b.crease[b.mask]
    assert active.sum()>500
    target = decode(tb[b.mask])-decode(ta[a.mask])
    values = {}
    for key,nets in models.items():
        values[key] = []
        for net in nets:
            diff = predict(b, xb, key, net)-predict(a, xa, key, net)
            values[key].append(dict(change=rms(diff-target),
                sign=float(((diff[active]@LUMA)*direct[active]>0).mean())))
    return dict(active=int(active.sum()), values=values)


def summarize(report, key):
    def median(rows, name):
        return float(np.median([v[name] for row in rows for v in row["values"][key] if v[name] is not None]))
    light = [r for r in report["frames"] if r["group"]=="light"]
    result = {name:median(light, name) for name in ("mae","nrmse","bright","half","detail")}
    for group in ("angle","cape"):
        result[group] = median([r for r in report["frames"] if r["group"]==group], "mae")
    result["top"] = median([r for r in light if r["pose"][2]==3], "mae")
    result.update({n:median(report["response"], n) for n in ("palette_gain","palette_error","orbit")})
    result.update({n:median(report["relight"], n) for n in ("change","sign")})
    return result


def hashes():
    paths = [p14.WEIGHTS, p13.WEIGHTS, p13.OUT/"report.json",
             *(p13.OUT/(k+".png") for k in ("test_teacher","test_forward","train_teacher","train_forward")),
             *(p12.OUT/(k+".png") for k in ("teacher","forward","transfer_teacher","transfer_forward"))]
    return {str(p.relative_to(HERE).as_posix()):checksum(p) for p in paths}


def evaluate(models):
    old = json.loads((p13.OUT/"report.json").read_text(encoding="utf8"))
    report = dict(hashes=hashes(), scenes=NAMES, labels=LABELS, seeds=p0.SEEDS, lights=p13.LIGHTS,
                  materials=p12.FEATURES[8:], frames=[], response=[], relight=[], summary={})
    for n,(group,scene,pose,teacher,original) in enumerate(frames()):
        f = p13.capture(scene, pose)
        assert np.array_equal(encode(f.rgb), original[f.mask])
        row = dict(group=group, scene=scene, pose=pose, **measure(f,teacher,models))
        report["frames"].append(row)
        prev = old["frames"][n]
        assert prev["pose"]==pose and prev["scene"]==scene
        for key,baseline in (("forward","forward"),("H","direct")):
            for v,r in zip(row["values"][key],prev["values"][baseline]):
                np.testing.assert_allclose([v["mae"],v["nrmse"]], r["score"], atol=1e-5)
        if group=="light":
            if pose[2]==0:
                a,ta = f,teacher
                report["response"].append(response(scene,pose,a,models))
            else:
                report["relight"].append(dict(scene=scene,light=pose[2],**relight(a,f,ta,teacher,models)))
        print(group,scene,pose[:3],flush=True)
    report["teacher_detail"] = float(np.median([r["teacher_detail"] for r in report["frames"][:6]]))
    for key,nets in models.items():
        mac = sum(w.size for w in nets[0][::2]) if nets[0] else 0
        row = dict(mac=mac, **summarize(report,key))
        report["summary"][key] = row
        print(key, np.round(list(row.values()),4))
    (OUT/"report.json").write_text(json.dumps(report,ensure_ascii=False,allow_nan=False,indent=1)+"\n",encoding="utf8")
    return report


def overview(models):
    page = Image.new("RGB",(1496,990),"#f2f1eb")
    draw = ImageDraw.Draw(page)
    font = Path(os.environ.get("WINDIR",""))/"Fonts/msyh.ttc"

    def label(x,y,s,size=17):
        face = ImageFont.truetype(str(font),size) if font.exists() else ImageFont.load_default(size)
        draw.text((x,y),s,font=face,fill="#1c3448",anchor="ma")

    label(748,14,"P1.4   /   迁移场景     ·     完整强度     ·     种子 17",24)
    keys = ["forward","H","C","E","G"]
    for col,title in enumerate(["前向","H   曝光与笔触","C   RGB 成图","E   联合残差","G   再加邻域","生成参考"]):
        label(194+col*235,63,title)
    for row,j in enumerate([0,2,3,5]):
        scene = 1+j//3
        f = p13.capture(scene,p13.TEST[j])
        x = design(f)
        top = 96+row*222
        label(40,top+78,["庭院","观星台"][scene-1],16)
        label(40,top+108,"顶光" if j%3 else "左前光",16)
        images = [preview(f,predict(f,x,key,models[key][0])) for key in keys]
        images.append(Image.fromarray(p13.sheet("test_teacher")[j]))
        for i,image in enumerate(images):
            page.paste(image.crop((0,16,512,496)).resize((230,216),Image.Resampling.LANCZOS),(79+i*235,top))
    page.save(OUT/"overview.jpg",quality=95,subsampling=0)


def publish():
    from io import BytesIO
    from p13_source import BASE
    report = json.loads((OUT/"report.json").read_text(encoding="utf8"))
    assert hashes()==report["hashes"]
    weights = json.loads(p14.WEIGHTS.read_text(encoding="utf8"))
    specs = weights["contract"]["specs"]
    specs["H"] = [[i+3 if i in p13.MODES["direct"] else -1 for i in range(p13.CHANNELS)],"legacy"]
    weights["models"]["H"] = json.loads(p13.WEIGHTS.read_text())["models"]["direct"]
    plates = []
    for _,_,_,goal,_ in frames():
        stream = BytesIO()
        Image.fromarray(goal).save(stream,format="PNG")
        plates.append(base64.b64encode(stream.getvalue()).decode())
    data = dict(report=report, models=weights["models"], specs=specs, plates=plates,
                controls=p12.DEFAULT, radii=p14.RADII)
    js = BASE+"\n"+"\n".join((HERE/f).read_text(encoding="utf8") for f in ("p12_infer.js","p14_infer.js"))
    css = (HERE/"viewer_p12.html").read_text(encoding="utf8").split("<style>")[1].split("</style>")[0]
    html = (HERE/"viewer_p14.html").read_text(encoding="utf8")
    html = html.replace("/*BASE_STYLE*/",css).replace("/*JS*/",js)
    (OUT/"compare.html").write_text(html.replace("/*DATA*/null",json.dumps(data,ensure_ascii=False,
        separators=(",",":"),allow_nan=False)),encoding="utf8")


if __name__ == "__main__":
    if "--reuse" not in sys.argv:
        p14.train()
    models = p14.load()
    evaluate(models)
    overview(models)
    publish()
