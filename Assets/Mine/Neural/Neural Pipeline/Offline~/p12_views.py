"""P1.2 measurement and portable publication. Only p12.train opens the optimizer."""
import base64
import json
import os
from pathlib import Path
import sys
import p0
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from p10_views import checksum, NAMES, rms
from p12 import (OUT, HERE, JS, VIEWS, TRANSFER, S, WEIGHTS, DEFAULT, MODES,
                 capture, match, compose, train, load, sheet, evaluate, encode, decode)


def score(y,t):
    return [float(np.mean(np.abs(encode(y).astype('f')-encode(t)))),rms(y-t)/rms(t)]


def compare(f,goal,models):
    # Score every visible pixel, including mismatched borders excluded by training.
    t = decode(goal[f.mask])
    stats = {"forward":score(f.rgb,t)}
    for key in MODES:
        stats[key] = [score(evaluate(f,m,key),t) for m in models[key]]
    stats["no_marks"] = [score(evaluate(f,m,controls=[*DEFAULT[:2],0]),t) for m in models["material"]]
    return stats


def movement(scene,nets):
    pose = [0,22,0,[0,2.44 if not scene else 1.9,0,11.35]]
    f = capture(scene,pose)
    changed = capture(scene,pose,recolor=True)
    assert np.array_equal(changed.base,f.base[:,[1,2,0]]) and np.array_equal(changed.rgb,f.rgb[:,[1,2,0]])
    assert np.array_equal(f.x,changed.x) and np.array_equal(f.marks,changed.marks)
    assert np.array_equal(evaluate(f,nets[0],controls=[0,1,1]),f.rgb)
    result = dict(recolor_max_input_delta=float(abs(f.x-changed.x).max()),off_exact=True)
    for key,other,turn in [("orbit",[10,*pose[1:]],0),("turn",pose,10),("light",[0,22,1,pose[3]],0)]:
        g = capture(scene,other,turn=turn)
        a,b = match(f,g)
        assert len(a)>8192
        ids = np.random.default_rng(12).choice(len(a),8192,replace=False)
        a,b = a[ids],b[ids]
        d = dict(local_phase=rms(f.marks[a]-g.marks[b]),screen_phase=rms(f.screen[a]-g.screen[b]),
                 local_rgb=[],screen_rgb=[],total_rgb=[])
        for net in nets:
            raw = p0.infer(g.x[b],net)
            def style(mark):
                return compose(g.rgb[b],raw,mark)
            new = style(g.marks[b])
            old = compose(f.rgb[a],p0.infer(f.x[a],net),f.marks[a])
            d["local_rgb"].append(rms(style(f.marks[a])-new))
            d["screen_rgb"].append(rms(style(f.screen[a])-style(g.screen[b])))
            d["total_rgb"].append(rms(new-old))
            if key=="light":
                assert np.array_equal(f.marks[a],g.marks[b])
                change = g.x[b,1]-f.x[a,1]
                active = abs(change)>.25
                assert active.sum()>100
                d["active"] = int(active.sum())
                d.setdefault("agree",[]).append(float(np.mean((change*((new-old)@[.2126,.7152,.0722]))[active]>0)))
        result[key] = d
    return result


def preview(f,rgb):
    image = np.full((S,S,3),255,'u1')
    image[f.mask] = encode(rgb)
    return Image.fromarray(image)


def summarize(models):
    result = dict(scenes=NAMES,poses=[VIEWS,TRANSFER[:3],TRANSFER[3:]],controls=DEFAULT,seeds=p0.SEEDS,
        files={name:checksum(OUT/name) for name in ["weights.json","teacher.png","transfer_teacher.png",
            "forward.png","transfer_forward.png","basecolor.png","transfer_basecolor.png"]},
        training_cells=[0,1,2,3,4],score=["sRGB MAE (0-255)","linear NRMSE"],views=[],movement=[])
    page = Image.new("RGB",(1480,1530),"#f2f1ed")
    draw = ImageDraw.Draw(page)
    path = Path(os.environ.get("WINDIR",""))/"Fonts/msyh.ttc"
    def label(x,y,text,size=19):
        font = ImageFont.truetype(str(path),size) if path.is_file() else ImageFont.load_default(size)
        draw.text((x,y),text,font=font,fill="#20354c",anchor="ma")
    label(740,14,"P1.2     /     多材质光照增强     ·     三维迁移验证",26)
    for j,title in enumerate(["前向渲染","网络增强 · 种子 17","生成参考"]):
        label(254+j*486,63,title)
    for scene,poses in enumerate(result["poses"]):
        prefix = "transfer_" if scene else ""
        goals = sheet(prefix+"teacher")
        for i,pose in enumerate(poses):
            j = i+3 if scene==2 else i
            f = capture(scene,pose)
            assert np.array_equal(encode(f.base),sheet(prefix+"basecolor")[j][f.mask])
            assert np.array_equal(encode(f.rgb),sheet(prefix+"forward")[j][f.mask])
            scores = compare(f,goals[j],models)
            result["views"].append(dict(scene=scene,pose=i,split="train" if not scene and i<5 else
                                       ("angle" if not scene else "transfer"),scores=scores))
            if i==(5 if scene==0 else 0):
                values = [preview(f,f.rgb),preview(f,evaluate(f,models["material"][0])),Image.fromarray(goals[j])]
                for col,tile in enumerate(values):
                    page.paste(tile.resize((466,466),Image.Resampling.LANCZOS),(21+486*col,112+471*scene))
        result["movement"].append(movement(scene,models["material"]))
        rows = [v["scores"] for v in result["views"] if v["scene"]==scene and v["split"]!="train"]
        print(scene,{k:np.median(np.array([r[k] for r in rows]).reshape(-1,2),0).round(4).tolist()
                     for k in rows[0]},flush=True)
    page.save(OUT/"overview.jpg",quality=95,subsampling=0)
    (OUT/"report.json").write_text(json.dumps(result,ensure_ascii=False,indent=2,allow_nan=False)+"\n",encoding="utf8")


def publish():
    report = json.loads((OUT/"report.json").read_text(encoding="utf8"))
    assert all(checksum(OUT/k)==v for k,v in report["files"].items())
    data = dict(report=report,models=json.loads(WEIGHTS.read_text())["models"],
                refs=[base64.b64encode((OUT/(p+"teacher.png")).read_bytes()).decode() for p in ["","transfer_"]])
    html = (HERE/"viewer_p12.html").read_text(encoding="utf8")
    evaluator = (HERE/"p12_infer.js").read_text(encoding="utf8")
    (OUT/"compare.html").write_text(html.replace("/*JS*/",JS+"\n"+evaluator).replace("/*DATA*/null",
        json.dumps(data,ensure_ascii=False,separators=(",",":"))),encoding="utf8")


if __name__=="__main__":
    if "--reuse" not in sys.argv:
        train()
    summarize(load())
    publish()
