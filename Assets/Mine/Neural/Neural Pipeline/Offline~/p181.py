"""P1.8.1. Matched visual comparisons. Numbers only check data integrity."""
import base64
import hashlib
from io import BytesIO
import json
import subprocess
import sys
from types import SimpleNamespace
import p0
import numpy as np
from PIL import Image
import p18
from p18 import HERE,S,LAYERS
from p10_views import NAMES,checksum
from p11_cards import encode
from p12_views import preview

OUT=HERE/"results/P181"
JS=p18.JS+"\n"+(HERE/"p181_teacher.js").read_text(encoding="utf8")
DRIVER="""
const scene=buildGeometry(args.scene);
if(args.rotate)scene.colors=scene.colors.map(([r,g,b])=>[g,b,r]);
const f=enriched(scene,args.pose,512,512),base=prepare18(f,scene),t=prepare181(f,scene,false,base);
const {y,delta}=compose181(f,t,{},true),keys=Object.keys(layers181);
const out={index:f.index,depth:f.depth,ids:f.ids,role:f.role,slot:f.slot,x:f.x,
 normal:f.normal,art_normal:f.art,base:f.base,rgb:f.forward,teacher:y,...t};
const before=compose18(f,base).y;
if(args.full){
 const zero=compose181(f,t,{mix:0}).y;
 const off=compose181(f,t,Object.fromEntries(keys.map(k=>[k,0]))).y;
 if(!zero.every((v,i)=>v===f.forward[i]&&v===off[i]))throw Error("Bypass failed");
 for(const [i,k] of keys.entries()){
  out["delta_"+k]=delta[i];
  const without=compose181(f,t,{[k]:0}).y;
  out["effect_"+k]=Float32Array.from(y,(v,j)=>v-without[j])
 }
}
const fields=Object.entries({...out,before});
process.stdout.write(JSON.stringify([f.cam,scene.sun.n,fields.map(([k,v])=>[k,v.constructor.name,v.length])])+'\\n');
for(const [,v] of fields)process.stdout.write(Buffer.from(v.buffer));
"""


def capture(scene,pose,full=False,rotate=False):
    args=dict(scene=scene,pose=pose,full=full,rotate=rotate)
    src=JS+"\nconst args="+json.dumps(args)+";"+DRIVER
    header,_,buf=subprocess.check_output(["node","-"],input=src.encode()).partition(b"\n")
    cam,sun,fields=json.loads(header)
    n=fields[0][-1]
    arrays={}
    offset=0
    for k,kind,size in fields:
        dtype={"Uint8Array":"u1","Uint32Array":"<u4","Float32Array":"<f4"}[kind]
        v=np.frombuffer(buf,dtype,size,offset)
        offset+=v.nbytes
        assert np.isfinite(v).all(),k
        arrays[k]=v.reshape(S,S) if k=="depth" else v if size==n else v.reshape(n,-1)
    mask=arrays["depth"]>-90
    assert len(buf)==offset and np.array_equal(np.flatnonzero(mask),arrays["index"])
    return SimpleNamespace(cam=cam,sun=sun,mask=mask,**arrays)


def source_hash():
    text=(HERE/"p181_teacher.js").read_text(encoding="utf8")
    return hashlib.sha256(text.encode("utf8")).hexdigest()


def generate():
    (OUT/"data").mkdir(exist_ok=True,parents=True)
    shots=list(p18.frames())
    sheets={"overview":[0,9,12],"variation":[6,15,17]}
    images={key:Image.new("RGB",(S*3,S*3)) for key in sheets}
    rows=[]
    for n,(group,scene,pose,art,original) in enumerate(shots):
        print(n,group,flush=True)
        f=capture(scene,pose,True)
        assert np.abs(encode(f.rgb).astype(int)-original[f.mask]).max()<=1
        assert np.array_equal(f.material,f.x[:,8:].argmax(1))
        assert f.teacher.min()>=0 and f.teacher.max()<=1
        restored=f.rgb.copy()
        for layer in LAYERS:
            restored+=getattr(f,"delta_"+layer)
        assert np.max(abs(restored-f.teacher))<1e-6
        if n in (0,9,12):
            other=capture(scene,pose,rotate=True)
            for key in ("depth","normal","ids","kind","brush","heat","reflection"):
                assert np.array_equal(getattr(f,key),getattr(other,key))
            assert np.array_equal(other.base,f.base[:,[1,2,0]])
            assert not np.array_equal(other.teacher,f.teacher)
        for name,frames in sheets.items():
            if n in frames:
                for k,img in enumerate([preview(f,f.before),preview(f,f.teacher),Image.fromarray(art)]):
                    images[name].paste(img,(k*S,frames.index(n)*S))
        meta=dict(id=n,group=group,scene=scene,pose=pose,version="P1.8.1")
        path=OUT/"data"/("%02d.npz"%n)
        p18.export(path,f,meta)
        with np.load(path) as data:
            assert np.array_equal(f.teacher,data["teacher"])
        rows.append(dict(**meta,sha256=checksum(path)))
    for name,image in images.items():
        image.save(OUT/(name+".jpg"),quality=94,subsampling=0)
    manifest=dict(scenes=NAMES,poses=rows,lights=p18.p13.LIGHTS,source=source_hash())
    (OUT/"manifest.json").write_text(json.dumps(manifest,ensure_ascii=False,indent=1)+"\n",encoding="utf8")


def publish():
    data=json.loads((OUT/"manifest.json").read_text(encoding="utf8"))
    assert data["source"]==source_hash()
    data["plates"]=[]
    for _,_,_,a,_ in p18.frames():
        buf=BytesIO()
        Image.fromarray(a).save(buf,format="PNG")
        data["plates"].append(base64.b64encode(buf.getvalue()).decode())
    css=(HERE/"viewer_p12.html").read_text(encoding="utf8").split("<style>")[1].split("</style>")[0]
    page=(HERE/"viewer_p181.html").read_text(encoding="utf8").replace("/*BASE_STYLE*/",css)
    page=page.replace("/*JS*/",JS).replace("/*DATA*/null",json.dumps(data,ensure_ascii=False))
    (OUT/"compare.html").write_text(page,encoding="utf8")


if __name__=="__main__":
    if "--export" in sys.argv:
        generate()
    if "--offline-only" not in sys.argv:
        publish()
