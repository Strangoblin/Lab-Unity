"""Shared capture, splits, versioned contracts and exact supervision for P1.9."""
import hashlib
import json
import subprocess
from types import SimpleNamespace
from concurrent.futures import ThreadPoolExecutor
import p0
import numpy as np
import p18
from p18 import HERE,S,LAYERS
from p10_views import NAMES
from p11_cards import encode
from p12_views import preview

OUT=HERE/"results/P19"
DATA=OUT/"data"
CACHE=OUT/"cache"
SCENES=[*NAMES,"花湾测候台"]
LIGHTS=p18.p13.LIGHTS+[[26,47],[-108,31],[112,54],[-72,61],[82,17],[-153,24]]
FOCUS=[[0,2.44,0,11.35],[0,1.72,0,11.1],[0,2.05,0,11.1],[0,1.78,0,11.3]]
DEFAULT=[1]*7
VARIANTS=[DEFAULT,*[[int(j!=i) for j in range(7)] for i in range(7)],
          [1,1,1,0,0,0,0],[1,1,0,1,0,1,1],[1,0,1,1,1,0,1],
          [.5,1,.75,.35,1,.7,1],[1,.45,1,1,.3,1,.6]]
HELD=[[0,1,1,0,1,1,0],[1,.67,.48,1,.62,.23,1]]
SAMPLES=16384


def poses():
    rows=[]
    def put(group,scene,pose,tag):
        rows.append(dict(id=len(rows),scene=scene,group=group,pose=pose,tag=tag))
    for group,scene,pose,_,_ in p18.frames():
        put(group,scene,pose,"灯塔源组" if group=="source" else "历史对照")
    for scene in range(3):
        for light in [0,2,1]:
            for yaw,pitch in [(29,28),(-68,18),(148,37)]:
                put("extra",scene,[yaw,pitch,light,FOCUS[scene]],"增补训练")
    for scene in range(3):
        for yaw,pitch,light in [(78,24,4),(-41,39,5)]:
            put("dev",scene,[yaw,pitch,light,FOCUS[scene]],"开发复核")
    return rows


def final_poses(offset=0):
    # A different, unused camera set is required if a final check enters development.
    rows=[]
    for scene in range(4):
        for yaw,pitch,light in [(18,19,6),(-89,33,7),(125,27,8),(-21,24,9)]:
            rows.append(dict(scene=scene,group="hold",pose=[yaw+offset,pitch,light,FOCUS[scene]],tag="跨景留出" if scene==3 else "新视角与光"))
    return rows


def text(name):
    return (HERE/name).read_text(encoding="utf8")


def digest(value):
    return hashlib.sha256(value.encode("utf8")).hexdigest()


def script():
    code=p18.JS
    for old,new in [(" [cape,garden,observatory][id]();",text("p19_scene.js")),
                    ("[2.54,1.94,2.08]","[2.54,1.94,2.08,2.1]"),
                    ("[8.35,7.75,8.26]","[8.35,7.75,8.26,11.5]")]:
        assert code.count(old)==1,old
        code=code.replace(old,new)
    return code+"\n"+text("p181_teacher.js")+"\n"+text("p19_teacher.js")+"\nlights.splice(0,lights.length,..."+json.dumps(LIGHTS)+");\n"


def training_rows(line):
    groups=["source","extra"] if line=="all" else ["source"]
    return [r for r in poses() if r["group"] in groups]


def signature():
    return digest(script()+text("p19_capture.js")+json.dumps([training_rows("all"),VARIANTS,SAMPLES]))


def node(args,js="",driver="p19_capture.js"):
    source=script()+js+"\nconst args="+json.dumps(args,separators=(",",":"))+";\n"+text(driver)
    raw=subprocess.run(["node","-"],input=source.encode(),capture_output=True)
    if raw.returncode:
        raise RuntimeError(raw.stderr.decode(errors="replace")[-1600:])
    head,_,buf=raw.stdout.partition(b"\n")
    meta,fields=json.loads(head)
    arrays={}
    off=0
    for k,dtype,shape in fields:
        v=np.frombuffer(buf,dtype,int(np.prod(shape)),off).reshape(shape)
        assert np.isfinite(v).all(),k
        arrays[k]=v
        off+=v.nbytes
    assert off==len(buf)
    return SimpleNamespace(meta=meta,**arrays)


def frame(row,mode="view",size=S,rotate=False,gain=DEFAULT):
    f=node(dict(**row,mode=mode,size=size,rotate=rotate,gain=gain,
                samples=SAMPLES,variants=VARIANTS))
    if mode!="train":
        f.mask=f.depth>-90
        assert np.array_equal(f.index,np.flatnonzero(f.mask))
        if mode=="full":
            x=f.rgb.copy()
            for key in LAYERS:
                x+=getattr(f,"delta_"+key)
            assert abs(x-f.teacher).max()<1e-6
    return f


def sample(row):
    f=frame(row,"train")
    assert f.inputs.shape==(SAMPLES,52) and f.target.shape==(SAMPLES,21)
    assert np.array_equal(f.inputs[:,17:31].sum(1),np.ones(SAMPLES))
    np.save(DATA/("train%02d.npy"%row["id"]),np.column_stack((f.inputs,f.target,f.augmented,f.affine)))
    return f.meta


def collect(workers=4):
    DATA.mkdir(exist_ok=True,parents=True)
    sig=signature()
    rows=training_rows("all")
    with ThreadPoolExecutor(workers) as pool:
        info=list(pool.map(sample,rows))
    assert signature()==sig
    coverage={}
    for line in ["cape","all"]:
        count=len(training_rows(line))
        coverage[line]=np.sum([r["counts"] for r in info[:count]],axis=0).tolist()
    assert min(coverage["all"])>0 and all(coverage["cape"][i]==0 for i in (7,9,11,12))
    print("Samples per semantic label",coverage,flush=True)
    contract=dict(signature=sig,rows=rows,features=info[0]["features"],coverage=coverage,
                  variants=VARIANTS,seeds=p0.SEEDS,n=SAMPLES)
    (DATA/"samples.json").write_text(json.dumps(contract,ensure_ascii=False,indent=1)+"\n",encoding="utf8")
    return contract


if __name__=="__main__":
    collect()
