"""Render, verify and package the P1.8 paired data. Use --export for full precision."""
import base64
import hashlib
from io import BytesIO
import json
import sys

import p0
import numpy as np
from PIL import Image, ImageDraw, ImageFont

import p12
import p13
import p18 as p
from p10_views import NAMES, checksum
from p11_cards import encode
from p18 import HERE, OUT, S, LAYERS

TITLES = ["明暗分区","冷暖环境色","材质表现","表面笔触","金色断笔","轮廓墨线","画面调色"]
DEFAULT = (0,9,12)


def source_hash(name):
    # Do not invalidate a checked-out report on Windows CRLF conversion.
    text = (HERE/name).read_text(encoding="utf8")
    return hashlib.sha256(text.encode("utf8")).hexdigest()


def mae(a,b):
    return float(np.abs(encode(a).astype("f")-encode(b)).mean())


def check_view(scene,pose,f):
    old = p13.capture(scene,pose)
    for k in ["mask","normal","depth","ids","slot","rgb","base","x"]:
        assert np.array_equal(getattr(f,k),getattr(old,k)),k
    rotated = p.capture(scene,pose,rotate=True)
    for k in ["mask","normal","depth","ids","slot","x","pattern","brush","ink","edge"]:
        assert np.array_equal(getattr(f,k),getattr(rotated,k)),k
    assert np.array_equal(rotated.base,f.base[:,[1,2,0]])
    change = mae(f.teacher,rotated.teacher)
    assert change>1
    other = p.capture(scene,[pose[0]+10,*pose[1:]])
    a,b = p12.match(f,other)
    keep = (f.ids[a]==other.ids[b]) & ((f.normal[a]*other.normal[b]).sum(1)>.99)
    a,b = a[keep],b[keep]
    corr = float(np.corrcoef(f.brush[a],other.brush[b])[0,1])
    assert corr>.8
    return dict(scene=scene,matched=len(a),brush_correlation=corr,
                orbit_mae=mae(f.teacher[a],other.teacher[b]),palette_mae=change,
                forward_palette_mae=mae(f.rgb,rotated.rgb))


def check_light(a,b):
    for k in ["depth","ids","base","normal","position","brush","slot","edge"]:
        assert np.array_equal(getattr(a,k),getattr(b,k)),k
    diff = mae(a.teacher,b.teacher)
    assert diff>1
    return diff


def layer_check(f):
    recon = f.rgb.copy()
    effects = {}
    for name in LAYERS:
        d,e = getattr(f,"delta_"+name),getattr(f,"effect_"+name)
        recon += d
        effects[name] = dict(delta=float(np.abs(d).mean()),effect=float(np.abs(e).mean()),
                             coverage=float((np.abs(e).max(1)>.01).mean()))
    err = float(np.abs(recon-f.teacher).max())
    assert err<1e-6
    return effects,err


def make_plates():
    plates = list(p.frames())
    for stem,start,rows in [("source",0,3),("transfer",9,2)]:
        sheet = Image.new("RGB",(3*S,rows*S),"white")
        for i in range(3*rows):
            with np.load(OUT/"data"/("%02d.npz"%(start+i))) as a:
                img = np.full((S,S,3),255,"u1")
                img[a["mask"]] = encode(a["teacher"])
                sheet.paste(Image.fromarray(img),(i%3*S,i//3*S))
        sheet.save(OUT/(stem+".jpg"),quality=95,subsampling=0)
    for stem,indices,labels in [
        ("overview",[0,9,12],["前向原图","三维风格化教师","二维艺术参考"]),
        ("layers",[0,9,12],["完整画面",*TITLES])]:
        side = 448 if stem=="overview" else 185
        out = Image.new("RGB",(len(labels)*side,3*side+46),"white")
        draw = ImageDraw.Draw(out)
        font = ImageFont.truetype("msyh.ttc",17)
        for j,label in enumerate(labels):
            draw.text((j*side+side//2,24),label,fill="#19334c",anchor="mm",font=font)
        for i,n in enumerate(indices):
            with np.load(OUT/"data"/("%02d.npz"%n)) as a:
                img = np.full((S,S,3),255,"u1")
                for j,label in enumerate(labels):
                    if stem=="overview" and j==2:
                        img = plates[n][3]
                    elif stem=="layers" and j:
                        img[:] = 0
                        img[a["mask"]] = encode(np.abs(a["effect_"+LAYERS[j-1]])*3)
                    else:
                        img[a["mask"]] = encode(a["rgb" if stem=="overview" and not j else "teacher"])
                    out.paste(Image.fromarray(img).resize((side,side),Image.Resampling.LANCZOS),(j*side,i*side+46))
        out.save(OUT/(stem+".jpg"),quality=95,subsampling=0)


def render():
    (OUT/"data").mkdir(parents=True,exist_ok=True)
    rows,views,relight = [],[],[]
    for n,(group,scene,pose,art,original) in enumerate(p.frames()):
        print(n,group,flush=True)
        f = p.capture(scene,pose,ablate=True)
        assert np.max(np.abs(encode(f.rgb).astype(int)-original[f.mask]))<=1
        stats,err = layer_check(f)
        meta = dict(id=n,group=group,scene=scene,pose=pose)
        path = OUT/"data"/("%02d.npz"%n)
        p.export(path,f,meta)
        with np.load(path,allow_pickle=False) as a:
            assert json.loads(str(a["metadata"]))["id"]==n
            assert np.array_equal(a["teacher"],f.teacher)
            assert np.array_equal(a["rgb"],f.rgb)
        if n in DEFAULT:
            views.append(check_view(scene,pose,f))
            baseline = f
            start = n
        elif (scene==0 and n in [3,6]) or group=="light":
            relight.append(dict(pair=[start,n],mae=check_light(baseline,f)))
        def reference(rgb):
            return float(np.abs(encode(rgb).astype("f")-art[f.mask]).mean())
        rows.append(dict(**meta,pixels=len(f.rgb),reconstruction=err,layers=stats,
            changed=mae(f.teacher,f.rgb),art_forward=reference(f.rgb),art_3d=reference(f.teacher),
            clipped=float((f.teacher>=1).any(1).mean()),sha256=checksum(path)))
    assert all(any(row["layers"][k]["effect"]>0 for row in rows) for k in LAYERS)
    report = dict(poses=rows,views=views,relight=relight,scenes=NAMES,lights=p13.LIGHTS,
                  layers=dict(zip(LAYERS,TITLES)),hashes={k:source_hash(k) for k in
                  ["p18.py","p18_teacher.js","p17_styles.json","p17_infer.js","p16_light.js",
                   "p13_geometry.js","p12_surface.js","view_scenes.js","view_raster.js"]})
    (OUT/"report.json").write_text(json.dumps(report,ensure_ascii=False,allow_nan=False,indent=1)+"\n",encoding="utf8")
    print(views,relight,flush=True)


def publish():
    report = json.loads((OUT/"report.json").read_text(encoding="utf8"))
    assert all(source_hash(k)==v for k,v in report["hashes"].items())
    plates = []
    for _,_,_,art,_ in p.frames():
        stream = BytesIO()
        Image.fromarray(art).save(stream,format="PNG")
        plates.append(base64.b64encode(stream.getvalue()).decode())
    css = (HERE/"viewer_p12.html").read_text(encoding="utf8").split("<style>")[1].split("</style>")[0]
    html = (HERE/"viewer_p18.html").read_text(encoding="utf8").replace("/*BASE_STYLE*/",css)
    html = html.replace("/*JS*/",p.JS).replace("/*DATA*/null",json.dumps(dict(**report,plates=plates),
                                    ensure_ascii=False,allow_nan=False,separators=(",",":")))
    (OUT/"compare.html").write_text(html,encoding="utf8")


if __name__=="__main__":
    if "--export" in sys.argv:
        render()
        make_plates()
    if "--offline-only" not in sys.argv:
        publish()
