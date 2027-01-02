"""P1.9 evidence. Image differences are relative to the 3D teacher, never a style score."""
import base64
from concurrent.futures import ThreadPoolExecutor
from io import BytesIO
import json
import sys
from functools import lru_cache
from PIL import Image
import p19 as p
import p19_train as tr
import numpy as np
from scipy.ndimage import maximum_filter, minimum_filter
from p19 import OUT,DATA,CACHE,S,DEFAULT,encode,preview
from p10_views import checksum

BEST="H"
PURE="G"
OFFSET=0


@lru_cache(None)
def weights():
    return tr.load()


@lru_cache(None)
def payload():
    return p.text("p19_infer.js")+"\nconst weights19="+tr.WEIGHTS.read_text(encoding="utf8")+";\n"


def eval_frame(row,tests,size=S,gain=DEFAULT,verify=False,rotate=False):
    f=p.node(dict(**row,tests=tests,size=size,gain=gain,verify=verify,rotate=rotate),payload(),"p19_eval.js")
    f.mask=f.depth>-90
    f.cam=f.meta["cam"]
    assert np.array_equal(np.flatnonzero(f.mask),f.index)
    if verify:
        peak=0
        for line,key,seed in tests:
            pred=tr.predict_base(f,weights(),line,key,seed,gain)
            diff=abs(pred-getattr(f,"raw_%s_%s_%d"%(line,key,seed))).max()
            assert diff<3e-5,(line,key,diff)
            peak=max(peak,float(diff))
        f.peak=peak
    return f


def sheet(frames,columns,name,side=S):
    result=Image.new("RGB",(side*len(columns),side*len(frames)),"white")
    for j,f in enumerate(frames):
        for i,key in enumerate(columns):
            im=preview(f,getattr(f,key)) if side==S else small(f,getattr(f,key),side)
            result.paste(im,(side*i,side*j))
    result.save(OUT/(name+".jpg"),quality=94,subsampling=0)


def small(f,rgb,side):
    img=np.full((*f.mask.shape,3),255,"u1")
    img[f.mask]=encode(rgb)
    return Image.fromarray(img).resize((side,side),Image.Resampling.LANCZOS)


def dev_compare(ids=(0,9,12),keys=("G","H"),name="development",gain=DEFAULT,rotate=False):
    rows=p.poses()
    tests=[("all",k,0) for k in keys]
    with ThreadPoolExecutor(3) as pool:
        fs=list(pool.map(lambda n:eval_frame(rows[n],tests,gain=gain,rotate=rotate,verify=True),ids))
    print("JS vs NumPy",max(f.peak for f in fs))
    sheet(fs,["all_"+k+"_0" for k in keys]+["teacher"],name)
