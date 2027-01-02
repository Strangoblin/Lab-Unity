"""Art-directed highlight transfer. Keep the P1.9 base, captures and controls intact."""
import base64
import json
import subprocess
from io import BytesIO
from functools import lru_cache
from concurrent.futures import ThreadPoolExecutor
import p19 as p
import p19_train as tr
import numpy as np
from PIL import Image
from p19 import S,encode
from p10_views import checksum

OUT=p.HERE/"results/P110"
OUT.mkdir(parents=True,exist_ok=True)
SEEDS=tr.SEEDS
STOPS=(0,.15,.35,.5,.65,.85,1)
FILE=OUT/"strokes.json"
# Do not reuse P1.9 inspection views as a fresh, independent test.
HOLD=p.final_poses(-13)
for i,item in enumerate(HOLD,53):
    item["id"]=i
    item["tag"]="新构图留出" if item["scene"]==3 else "新角度留出"
ROWS=p.poses()+HOLD


def script():
    old="apply(4,value+spec+.09*t.shine[i]*t.shine[i]*cream[j]);"
    new="""const classic=.09*t.shine[i]*t.shine[i]*cream[j];
   const stroke=t.addition110?t.addition110[p]:0;
   if(t.glow110)t.glow110[p]=spec+classic+stroke;
   apply(4,value+spec+classic+stroke);"""
    src=p.script()
    assert src.count(old)==1
    return src.replace(old,new)+p.text("p19_infer.js")+"\n"+p.text("p110_glints.js")


def signature():
    return p.digest(script()+p.text("p110_capture.js")+p.text("p110_train.py")+json.dumps([p.training_rows("all"),STOPS]))


@lru_cache(None)
def weights():
    assert checksum(tr.WEIGHTS)==json.loads((p.OUT/"frozen.json").read_text(encoding="utf8"))["weights"]
    return tr.load()


@lru_cache(None)
def deploy():
    return "const wt="+json.dumps(weights(),separators=(",",":"))+";\n"


def run(args,js="",driver="p110_capture.js"):
    # Use p19.node's binary protocol. Interpose the extra pass at the single
    # P1.9 insertion point, without changing the historical source or weights.
    raw=subprocess.run(["node","-"],input=(script()+js+"\nconst args="+json.dumps(args)+";\n"+
        p.text(driver)).encode(),capture_output=True)
    if raw.returncode:
        raise RuntimeError(raw.stderr.decode(errors="replace")[-1400:])
    head,_,buf=raw.stdout.partition(b"\n")
    meta,fields=json.loads(head)
    out={}
    off=0
    for name,dtype,shape in fields:
        v=np.frombuffer(buf,dtype,int(np.prod(shape)),off).reshape(shape)
        assert np.isfinite(v).all(),name
        off+=v.nbytes
        out[name]=v
    assert off==len(buf)
    return p.SimpleNamespace(meta=meta,**out)


def capture(row,keys,t=1,net=None,size=S,seed=0):
    bundle=deploy()+"const trained="+json.dumps(net,separators=(",",":"))+";\n"
    f=run(dict(**row,keys=keys,t=t,size=size,seed=seed),bundle)
    f.mask=np.zeros(size*size,bool)
    f.mask[f.index]=True
    f.mask=f.mask.reshape(size,size)
    return f


def board(frames,keys,file,side=None,glow=False):
    n=len(frames)
    side=side or min(S,1536//max(n,len(keys)))
    sheet=Image.new("RGB",(side*len(keys),side*n))
    for j,f in enumerate(frames):
        for i,key in enumerate(keys):
            if key=="art":
                img=Image.fromarray(f.art)
            else:
                arr=np.full((*f.mask.shape,3),0 if glow else 255,"u1")
                arr[f.mask]=encode(getattr(f,("g_" if glow else "")+key))
                img=Image.fromarray(arr)
            if side!=img.width:img=img.resize((side,side),Image.Resampling.LANCZOS)
            sheet.paste(img,(i*side,j*side))
    sheet.save(OUT/(file+".jpg"),quality=95,subsampling=0)


def review():
    refs=list(p.p18.frames())
    with ThreadPoolExecutor(3) as pool:
        frames=list(pool.map(lambda n:capture(ROWS[n],["old","teacher"]),[12,0,9]))
    for f,n in zip(frames,[12,0,9]):f.art=refs[n][3]
    board(frames,["old","teacher","art"],"teacher")
    board(frames,["old","teacher"],"glow",glow=True)


if __name__=="__main__":
    review()
