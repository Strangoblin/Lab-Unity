"""P1.1 transfer: view reprojection, relighting and a standalone viewer."""
import base64
import io
import json
import subprocess
import os
from pathlib import Path

import p0
import numpy as np
from PIL import Image, ImageFont, ImageDraw
from scipy.ndimage import maximum_filter, minimum_filter
from p10_views import RASTER, NAMES, match, rms, checksum, HERE
from p11_cards import OUT, encode, TRAIN, TEST, HELD, AMOUNTS, SIDE, author, pairs
from p11 import predict, WEIGHTS, train, load, validate

SCENES = ["云纹茶壶","长颈瓶"]+NAMES
JS = RASTER+"\n"+(HERE/"p11_surface.js").read_text(encoding="utf8")
W,H = 768,480
POSE = (18,19,-42,42,0)
PERIOD = 1.52


def texture():
    return base64.b64encode(np.asarray(Image.open(OUT/"waves.png")).tobytes()).decode()


def capture(scene,pose):
    cmd = """
    const scene=assembly(%d), tile=Buffer.from('%s','base64');
    const args=[scene,...%s,%d,%d,tile,%f,%f];
    const f=sampleFrame(...args), g=sampleFrame(...args,true);
    process.stdout.write(JSON.stringify(f.cam)+'\\n');
    for(const v of [f.depth,f.x,g.x])process.stdout.write(Buffer.from(v.buffer));
    """%(scene,texture(),json.dumps(pose),W,H,HELD,PERIOD)
    head,_,data = subprocess.check_output(["node","-"],input=(JS+cmd).encode()).partition(b"\n")
    array = np.frombuffer(data,"<f4")
    assert np.isfinite(array).all()
    depth = array[:H*W].reshape(H,W)
    mask = depth > -90
    assert not mask[[0,-1]].any() and not mask[:,[0,-1]].any()
    x,s = array[H*W:].reshape(2,mask.sum(),9)
    assert np.array_equal(x[:,:6],s[:,:6])
    crease = maximum_filter(depth,3)-minimum_filter(depth,3)>.105
    return json.loads(head),depth,mask,crease,x,s


def measure(models,held):
    result = dict(train=TRAIN,amounts=AMOUNTS,test=TEST,held=HELD,scenes=SCENES,
                  weights=checksum(WEIGHTS),seeds=p0.SEEDS,card_nrmse=held,meshes=[])
    y,p,l,e,_ = POSE
    # Original P1.0 matching in the local frame. During object rotation,
    # camera and world light both change relative to the object.
    poses = dict(base=POSE,orbit=(y+10,p,l,e,0),rotate=(y,p,l,e,10),relight=(y,p,64,31,0))
    result.update(poses=poses,period=PERIOD,size=[W,H],samples=8192)
    for i,scene in enumerate(SCENES):
        a = capture(i,POSE)
        tests = {}
        for key,pose in list(poses.items())[1:]:
            b = capture(i,pose)
            ia,ib = match(a[:5],b[:5])
            x,s = a[4][ia],a[5][ia]
            z,t = b[4][ib],b[5][ib]
            if key=="relight":
                assert np.array_equal(x[:,6:],z[:,6:])
            # Swap only the three pattern inputs, leaving view and light current.
            def drift(first,second,net):
                locked = second.copy()
                locked[:,6:] = first[:,6:]
                return rms(predict(locked,net)-predict(second,net))
            nets = models["surface"]
            tests[key] = dict(local_mask=rms(z[:,6:]-x[:,6:]),screen_mask=rms(t[:,6:]-s[:,6:]),
                local_rgb=[drift(x,z,m) for m in nets],screen_rgb=[drift(s,t,m) for m in nets],
                total_rgb=[rms(predict(z,m)-predict(x,m)) for m in nets])
            if key=="relight":
                delta = z[:,4]-x[:,4]
                active = np.abs(delta)>.25
                assert active.sum()>100
                tests[key]["active"] = int(active.sum())
                tests[key]["agree"] = [float(np.mean((((predict(z,m)-predict(x,m)) @
                    [.2126,.7152,.0722])*delta)[active]>0)) for m in nets]
        print(scene,tests["orbit"]["local_rgb"][0],tests["orbit"]["screen_rgb"][0],flush=True)
        result["meshes"].append(tests)
    (OUT/"report.json").write_text(json.dumps(result,ensure_ascii=False,allow_nan=False,indent=2)+"\n",encoding="utf8")


def publish():
    old = (HERE/"viewer_p10.html").read_text(encoding="utf8")
    evaluator = old[old.index("function prepare("):old.index("function tables(")]
    image = io.BytesIO()
    Image.open(OUT/"test.png").crop((0,0,512,256)).save(image,format="PNG")
    data = dict(report=json.loads((OUT/"report.json").read_text(encoding="utf8")),
                models=json.loads(WEIGHTS.read_text())["models"],tile=texture(),
                pair=base64.b64encode(image.getvalue()).decode())
    assert data["report"]["weights"]==checksum(WEIGHTS)
    html = (HERE/"viewer_p11.html").read_text(encoding="utf8")
    (OUT/"compare.html").write_text(html.replace("/*JS*/",JS+"\n"+evaluator)
        .replace("/*DATA*/null",json.dumps(data,ensure_ascii=False,separators=(',',':'))),encoding="utf8")


def overview(models):
    page = Image.new("RGB",(1500,1350),"#f4f3ec")
    draw = ImageDraw.Draw(page)
    path = Path(os.environ.get("WINDIR",""))/"Fonts/msyh.ttc"
    def label(x,y,text,size=20,color="#174743"):
        font = ImageFont.truetype(str(path),size) if path.is_file() else ImageFont.load_default(size)
        draw.text((x,y),text,font=font,fill=color,anchor="ma")
    label(750,16,"P1.1     /     青釉刻纹      ·      二维色稿 → 单材质三维迁移",27)
    for j,name in enumerate(["前向灰模","仅光照与灰度","屏幕刻纹","表面刻纹"]):
        label(285+j*344,70,name)
    for i,scene in enumerate(SCENES):
        _,_,mask,_,x,s = capture(i,POSE)
        y = 116+i*237
        label(82,y+85,scene)
        label(82,y+120,"0"+str(i+1),16,"#719691")
        net = models["surface"][0]
        for j,rgb in enumerate([np.repeat(x[:,:1],3,1),predict(x,models["lighting"][0],6),
                                predict(s,net),predict(x,net)]):
            img = np.full((H,W,3),255,'u1')
            img[mask] = encode(rgb)
            page.paste(Image.fromarray(img).resize((340,213),Image.Resampling.LANCZOS),(115+j*344,y))
    label(750,1306,"SEED 17     /     18°  ·  19°      /      刻纹强度 75%      /      全部网格均未参与训练",17)
    page.save(OUT/"overview.jpg",quality=95,subsampling=0)


def held_sheet(models):
    """All held-out targets, including the small unsupported highlight accent."""
    sheet = np.asarray(Image.open(OUT/"test.png"))
    page = Image.new("RGB",(5*SIDE,6*SIDE+48),"#f4f3ec")
    draw = ImageDraw.Draw(page)
    font = ImageFont.load_default(18)
    for j,name in enumerate(["SOURCE","2D TARGET","NO VIEW","FULL  /  17","ABS ERROR x 2"]):
        draw.text(((j+.5)*SIDE,15),name,fill="#174743",anchor="ma",font=font)
    for i,(x,y) in enumerate(pairs(False)):
        mask = sheet[(i//2)*SIDE:(i//2+1)*SIDE,:SIDE,3]>0
        blind = x.copy()
        blind[:,2:4] = 0
        predicted = predict(x,models["surface"][0])
        values = [np.repeat(x[:,:1],3,1),y,predict(blind,models["no_view"][0]),predicted,
                  2*np.abs(predicted-y)]
        for j,rgb in enumerate(values):
            tile = np.full((SIDE,SIDE,3),255,'u1')
            tile[mask] = encode(rgb)
            page.paste(Image.fromarray(tile),(j*SIDE,48+i*SIDE))
    page.resize((1200,1485),Image.Resampling.LANCZOS).save(OUT/"held.jpg",quality=95,subsampling=0)


if __name__=="__main__":
    import argparse
    parser = argparse.ArgumentParser(description=__doc__)
    group = parser.add_mutually_exclusive_group()
    group.add_argument("--author", action="store_true", help="Regenerate and overwrite the paired sheets and masks")
    group.add_argument("--reuse", action="store_true", help="Evaluate the existing frozen weights")
    args = parser.parse_args()
    if args.author:
        author()
    if not args.reuse:
        train()
    models = load()
    measure(models,validate(models))
    overview(models)
    held_sheet(models)
    publish()
