"""P2.0/P2.1 common evaluation. Generate student inputs and teacher in separate processes."""
from concurrent.futures import ThreadPoolExecutor
import json
import os
import p20 as a
from p20 import Image,np,OUT,SIDE,SEEDS
import p111 as b

SIGNALS="""
function capture111(f,scene,args,send){
 send("cat",features111(f,scene,"labels"),24);
 send("geo",features111(f,scene,"geometry"),24)
}
"""
# These extra six rows change a single variable from each one-image training scene.
ROWS=[dict(id=69+3*j+s,scene=s,pose=[yaw,pitch,light,b.p.FOCUS[s]],group=group)
      for j,(yaw,pitch,light,group) in enumerate([(86,32,0,"换角"),(29,28,4,"换光")])
      for s in range(3)]
ROWS+= [dict(r,group="新场景" if r["scene"]==3 else "换角与换光") for r in b.HOLD]
assert not {(r["scene"],str(r["pose"])) for r in ROWS} & {(r["scene"],str(r["pose"])) for r in b.TRAIN}
COMMON=[
    ("forward","原始前向","同一机位、相同几何和光照，零增强时显示此图。"),
    ("target","三维教师","P1.10 完整三维教师的最终成图。未使用二维水粉原画。"),
]
METHODS=[
    ("few","3 张 · 单机位单光","每景一张，只有 29° 机位和左前光。"),
    ("oneLight","9 张 · 三机位单光","固定左前光，每景 3 个机位。"),
    ("oneView","9 张 · 单机位三光","固定 29° 机位，每景 3 个光向。"),
    ("grid","27 张 · 三机位三光","每景相同的 3 个机位与 3 个光向，均衡对照。"),
    ("all","36 张 · 全部成图","在 27 张上追加 9 张灯塔成图。仍只有最终 RGB 标签。"),
]


def render_inputs(row):
    f=b.capture(row,"student",js=SIGNALS)
    np.testing.assert_array_equal(f.cat[:,:11],f.geo[:,:11])
    x,rgb=a.design(f.cat[:,:11],f.cat[:,12:20],f.geo[:,12:],f.index)
    return f.index,x,rgb


def student(x,rgb,params,mix=1):
    if mix==0:
        return rgb.copy()
    residual=a.p0.infer(x,params)[:,:3]
    assert np.isfinite(residual).all()
    output=(rgb+residual).clip(0,1)
    return rgb+mix*(output-rgb)


def frame_name(row):
    return "%02d"%row["id"]


def path(folder,row,key):
    return folder/"frames"/(frame_name(row)+"_"+key+".png")


def emit(folder,row,key,index,pixels):
    arr=np.full((SIDE*SIDE,3),255,"u1")
    arr[index]=pixels
    Image.fromarray(arr.reshape(SIDE,SIDE,3)).save(path(folder,row,key))


def display(rgb):
    return np.rint(255*rgb.clip(0,1)).astype("u1")


def evaluate(job):
    folder,row,models,reuse=job
    index,x,rgb=render_inputs(row)
    # No teacher or ground truth is needed for generating any student image.
    trials={}
    forward=display(rgb)
    for key,nets in models.items():
        np.testing.assert_array_equal(rgb,student(x,rgb,nets[0],0))
        trials[key]=np.stack([display(student(x,rgb,net)) for net in nets])
    ref=b.capture(row,"images",steps=[100])
    np.testing.assert_array_equal(index,ref.index)
    target=a.encode(ref.rgb100)
    for key,pixels in [("target",target),("forward",forward)]+[(k,v[0]) for k,v in trials.items()]:
        if key in reuse:
            with Image.open(path(OUT,row,key)) as img:
                np.testing.assert_array_equal(np.asarray(img).reshape(-1,3)[index],pixels)
        else:
            emit(folder,row,key,index,pixels)
    addition=(target.astype("f")-forward)@np.asarray([.2126,.7152,.0722],"f")
    take=max(1,len(index)//20)
    brightest=np.argpartition(addition,-take)[-take:]
    def error(pixels):
        err=abs(pixels.astype("f")-target)
        return [float(err.mean()),float(err[brightest].mean())]
    return dict(row=row,points=len(index),q95=float(addition[brightest].min()),
                forward=error(forward),models={k:[error(im) for im in stack] for k,stack in trials.items()})


def review(folder,models,reuse=()):
    (folder/"frames").mkdir(exist_ok=True,parents=True)
    with ThreadPoolExecutor(3) as pool:
        rows=list(pool.map(evaluate,[(folder,row,models,reuse) for row in ROWS]))
    means={}
    for group in [*dict.fromkeys(r["group"] for r in ROWS),"全部"]:
        part=[r for r in rows if group=="全部" or r["row"]["group"]==group]
        summary={"forward":np.mean([r["forward"] for r in part],axis=0).tolist()}
        print(group,flush=True)
        for k in models:
            mean=np.mean([r["models"][k] for r in part],axis=0)
            summary[k]=dict(mean=mean.mean(0).tolist(),bySeed=mean.tolist())
            print(k,np.round(mean.mean(0),3),flush=True)
        means[group]=summary
    record=dict(seeds=SEEDS,unit="absolute RGB error in 8-bit sRGB",columns=["foreground","top 5% teacher luma gain"],
                means=means,details=rows)
    (folder/"evaluation.json").write_text(json.dumps(record,ensure_ascii=False,allow_nan=False,indent=1)+"\n",encoding="utf8")


def uri(folder,row,key,reuse):
    file=path(OUT if key in reuse else folder,row,key)
    assert file.exists(),file
    return os.path.relpath(file,folder).replace(os.sep,"/")


def board(folder,ids,keys,name,reuse=()):
    side=min(512,1536//max(len(keys),len(ids)))
    grid=Image.new("RGB",(side*len(keys),side*len(ids)))
    for i,n in enumerate(ids):
        row=next(r for r in ROWS if r["id"]==n)
        for j,key in enumerate(keys):
            with Image.open(folder/uri(folder,row,key,reuse)) as img:
                grid.paste(img.resize((side,side),Image.Resampling.LANCZOS),(side*j,side*i))
    grid.save(folder/(name+".jpg"),quality=95,subsampling=0)


def viewer(folder,title,subtitle,methods,defaults,active,reuse=()):
    frames=[]
    for row in ROWS:
        yaw,pitch,light,_=row["pose"]
        az,alt=b.p.LIGHTS[light]
        frames.append(dict(name=f'{frame_name(row)} · {b.p.SCENES[row["scene"]]}',
                      group=row["group"],note=f"机位 {yaw}° / {pitch}°　光向 {az}° / {alt}°　种子 {SEEDS[0]}",
                      images={k:uri(folder,row,k,reuse) for k,_,_ in COMMON+methods}))
    data=dict(title=title,subtitle=subtitle,methods=[dict(key=k,name=n,note=d,student=k not in ("forward","target")) for k,n,d in COMMON+methods],
              frames=frames,defaults=defaults,base="forward",student=active,orbit="")
    template=b.p.text("viewer_p2.html")
    assert template.count("/*DATA*/null")==1
    (folder/"compare.html").write_text(template.replace("/*DATA*/null",json.dumps(data,ensure_ascii=False)),encoding="utf8")


def publish():
    board(OUT,[69,73,62,65],["few","grid","target"],"coverage")
    board(OUT,[70,73,71,74],["oneLight","oneView","target"],"angle_light")
    viewer(OUT,"P2.0 · 只用最终成图","有限二维监督 · 3 至 36 张 · 22 个留出机位与光向组合",
           METHODS,["few","grid","target"],"few")


if __name__=="__main__":
    review(OUT,a.load())
    publish()
