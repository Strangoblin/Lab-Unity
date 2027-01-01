"""Frozen P1.0 multiview benchmark and standalone viewer. No training."""
import base64
import hashlib
import json
from pathlib import Path
import subprocess
import zlib

import p10
import numpy as np
from scipy.ndimage import maximum_filter, minimum_filter
from p10_inputs import signals
from p10_style import fields, paint, STYLES

HERE = Path(__file__).resolve().parent
OUT = HERE/"results/P10Views"
W, H, SEED = 768, 480, 204
NAMES = ["岬角灯塔", "溪桥庭院", "观星台"]
POSES = [(0,22),(10,22),(-45,22),(45,22),(90,22),(135,22),(180,22),(25,58)]
WEIGHTS = p10.OUT/"weights.json"
RASTER = "\n".join((HERE/f"view_{part}.js").read_text(encoding="utf8")
                   for part in ("scenes","raster"))


def capture(scene, yaw, pitch, light, *, with_color=False):
    command = f"""
    const f=forwardView(buildScene({scene}),{yaw},{pitch},{light},{W},{H});
    process.stdout.write(JSON.stringify(f.cam)+'\\n');
    process.stdout.write(Buffer.from(f.raw.buffer));
    if ({int(with_color)}) process.stdout.write(Buffer.from(f.rgb.buffer));
    """
    header, _, data = subprocess.check_output(["node","-"],input=(RASTER+command).encode()).partition(b"\n")
    depth,mu,view,forward = np.frombuffer(data,"<f4",count=H*W*4).reshape(H,W,4).transpose(2,0,1)
    mask = depth > -90
    assert mask.any() and not mask[[0,-1]].any() and not mask[:,[0,-1]].any()
    crease = maximum_filter(depth,3)-minimum_filter(depth,3) > .105
    mask, x = signals(mask,mu,view,forward,crease,SEED)
    if with_color:
        return mask,x,np.frombuffer(data,"<f4",offset=H*W*16).reshape(H,W,3)[mask]
    return json.loads(header),depth,mask,crease,x


def match(first, second):
    """Reproject static surfaces and reject depth discontinuities and disocclusions."""
    a, da, ma, ca, _ = first
    b, db, mb, cb, _ = second
    y,x = np.nonzero(ma & ~ca)
    world = np.column_stack(((x-a["ox"])/a["scale"], (y-a["oy"])/a["scale"], da[y,x])) @ np.array(
        [a["u"],a["v"],a["n"]])
    xx = np.rint((world @ b["u"])*b["scale"]+b["ox"]).astype(int)
    yy = np.rint((world @ b["v"])*b["scale"]+b["oy"]).astype(int)
    assert (xx>=0).all() and (xx<W).all() and (yy>=0).all() and (yy<H).all()
    ok = mb[yy,xx] & ~cb[yy,xx] & (np.abs(db[yy,xx]-world @ b["n"])<.014)
    ids = np.flatnonzero(ok)
    assert len(ids)>8192
    i = np.random.default_rng(129).choice(ids,8192,replace=False)
    ia = (np.cumsum(ma)-1).reshape(H,W)[y[i],x[i]]
    ib = (np.cumsum(mb)-1).reshape(H,W)[yy[i],xx[i]]
    return ia,ib


def rms(a):
    return float(np.sqrt(np.mean(a*a,dtype='d')))


def evaluate(x, style, models):
    target = paint(style, fields(style,x), p10.DEFAULT)
    pred = np.stack([[p10.predictor(style, model, x, mode)[0](p10.DEFAULT)
                      for model,mode in zip(seed,p10.METHODS)] for seed in models])
    return target,pred


def measure(frame, models):
    _,_,mask,_,x = frame
    ids = np.random.default_rng(390).choice(len(x),8192,replace=False)
    metrics = {}
    for style in STYLES:
        gt,pred = evaluate(x[ids],style,models[style])
        nrmse = np.sqrt(np.sum((pred-gt)**2,axis=(2,3),dtype='d')/p10.power(gt))
        # Across-seed disagreement is a warning, not a calibrated probability.
        spread = np.mean(np.var(pred,axis=0),axis=2)
        error = np.mean((pred-gt)**2,axis=(0,3))
        top = np.argpartition(spread,-1638,axis=1)[:,-1638:]
        share = np.take_along_axis(error,top,axis=1).sum(1)/error.sum(1)
        metrics[style] = dict(nrmse=nrmse.tolist(), high_spread_error_share=share.tolist())
    return dict(foreground=int(mask.sum()),metrics=metrics)


def drift(first,second,models):
    a,b=match(first,second)
    x,y=first[-1][a],second[-1][b]
    result = dict(screen_strokes_rms=rms(x[:,7:]-y[:,7:]),styles={})
    for style in STYLES:
        g0,p0=evaluate(x,style,models[style])
        g1,p1=evaluate(y,style,models[style])
        # Attribute the effect of screen-space paper and hatching only in the teacher.
        locked = y.copy()
        locked[:,5:] = x[:,5:]
        g_lock=paint(style,fields(style,locked),p10.DEFAULT)
        result["styles"][style]=dict(teacher_change=rms(g1-g0),carrier_change=rms(g1-g_lock),
            delta_error=np.sqrt(np.mean(((p1-p0)-(g1-g0))**2,axis=(2,3),dtype='d')).tolist())
    return result


def checksum(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def benchmark():
    cfg=json.loads((p10.OUT/"report.json").read_text(encoding="utf8"))
    assert cfg["styles"]==STYLES and cfg["seeds"]==list(p10.p0.SEEDS)
    models=json.loads(WEIGHTS.read_text(encoding="utf8"))
    for style in models:
        for seed in models[style]:
            for model in seed:
                model[:]=[np.array(a,'f') for a in model]
    report=dict(weights_sha256=checksum(WEIGHTS),raster_sha256=hashlib.sha256(RASTER.encode()).hexdigest(),
                size=[W,H],sample_pixels=8192,scenes=NAMES,styles=STYLES,methods=p10.METHODS,
                seeds=cfg["seeds"],poses=POSES,knobs=p10.DEFAULT.tolist(),frames=[],drift=[])
    for scene in range(len(NAMES)):
        for light in range(2):
            for j,pose in enumerate(POSES):
                frame=capture(scene,*pose,light)
                report["frames"].append(dict(scene=scene,light=light,pose=j,**measure(frame,models)))
                if j==0:
                    start=frame
                if j==1:
                    report["drift"].append(dict(scene=scene,light=light,**drift(start,frame,models)))
            print(NAMES[scene],light,"ok",flush=True)
    OUT.mkdir(exist_ok=True)
    (OUT/"report.json").write_text(json.dumps(report,ensure_ascii=False,allow_nan=False,indent=1)+"\n",encoding="utf8")


def contact_sheet():
    """Static overview at the same settings as the viewer landing state."""
    from PIL import Image, ImageDraw, ImageFont
    import os
    path=Path(os.environ.get("WINDIR",""))/"Fonts/msyh.ttc"
    def font(n):
        return ImageFont.truetype(str(path),n) if path.is_file() else ImageFont.load_default(n)
    weights=json.loads(WEIGHTS.read_text(encoding="utf8"))
    page=Image.new("RGB",(1536,1280),"#f4f4ee")
    draw=ImageDraw.Draw(page)
    ink,green="#19342d","#006952"
    draw.text((30,19),"NEURAL PIPELINE    /    P1.0     +     MULTI-VIEW",font=font(21),fill=green)
    draw.text((1504,24),"D    /    RGB-only supervision      ·      Seed 17      ·      50% controls",anchor="ra",font=font(16),fill=ink)
    for j,name in enumerate(["前向底图","二分","硬朗分面","水彩","排线"] if path.is_file()
                            else ["Forward","Cel","Hard planes","Watercolor","Hatching"]):
        draw.text((270+j*276,64),name,anchor="ma",font=font(18),fill=ink)
    for i,(scene,pose) in enumerate([(0,0),(0,5),(1,2),(1,3),(2,3),(2,7)]):
        yaw,pitch=POSES[pose]
        mask,x,rgb=capture(scene,yaw,pitch,0,with_color=True)
        y=105+i*190+(i//2)*10
        draw.text((22,y+51),NAMES[scene] if path.is_file() else ["Cape","Garden","Orrery"][scene],font=font(19),fill=ink)
        draw.text((22,y+85),f"{yaw}° / {pitch}°",font=font(16),fill=green)
        images=[rgb]
        for s in STYLES:
            model=[np.asarray(a,'f') for a in weights[s][0][3]]
            predict,_=p10.predictor(s,model,x,"rgb_layers")
            images.append(predict(p10.DEFAULT))
        for j,values in enumerate(images):
            out=np.full((H,W,3),253,np.uint8)
            srgb=np.where(values<=.0031308,12.92*values,1.055*values**(1/2.4)-.055)
            out[mask]=np.rint(255*srgb).astype(np.uint8)
            page.paste(Image.fromarray(out).resize((272,170),Image.Resampling.LANCZOS),(134+276*j,y))
    page.save(OUT/"overview.jpg",quality=94,subsampling=0)


def publish():
    report=json.loads((OUT/"report.json").read_text(encoding="utf8"))
    assert checksum(WEIGHTS)==report["weights_sha256"]
    assert hashlib.sha256(RASTER.encode()).hexdigest()==report["raster_sha256"]
    # Preserve P1.0 screen-space paper and stroke phase exactly across poses.
    ones=np.ones((H,W),'f')
    _,x=signals(ones>0,ones,ones,ones,ones<0,SEED)
    texture=base64.b64encode(zlib.compress(np.rint(x[:,5:]*65535).astype('<u2').tobytes())).decode()
    data=json.dumps(dict(report=report,weights=json.loads(WEIGHTS.read_text()),texture=texture),
                    ensure_ascii=False,separators=(',',':'))
    p10js=(HERE/"viewer_p10.html").read_text(encoding="utf8")
    evaluator=p10js[p10js.index("function paint("):p10js.index("function tables(")]
    html=(HERE/"viewer_views.html").read_text(encoding="utf8")
    (OUT/"compare.html").write_text(html.replace("/*RASTER*/",RASTER).replace("/*P10*/",evaluator)
                                   .replace("/*PAYLOAD*/null",data),encoding="utf8")


if __name__=="__main__":
    import sys
    if "--reuse" not in sys.argv:
        benchmark()
    publish()
    contact_sheet()
