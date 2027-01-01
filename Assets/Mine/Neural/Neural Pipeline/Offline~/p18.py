"""P1.8. Author and export one deterministic 3D teacher, no optimization."""
import base64
import json
import subprocess
from types import SimpleNamespace

import p0
import numpy as np
from scipy.ndimage import maximum_filter, minimum_filter
import p12
import p13
import p16
import p17
from p14_views import frames as test_frames

HERE = p13.HERE
OUT = HERE/"results/P18"
S = p13.S
LAYERS = ["tone","air","surface","paint","gleam","edge","grade"]
STYLE = dict(styles={"gold":p17.STYLES["gold"]},extent=p17.RANGE,size=p17.SIZE)
LUT = base64.b64encode(p17.TABLES["gold"].tobytes()).decode()
JS = p13.JS+"\n"+ "\n".join((HERE/file).read_text(encoding="utf8")
    for file in ["p16_light.js","p17_infer.js","p18_teacher.js"])
JS += """
const R=%s,tables={gold:Uint8Array.from(atob("%s"),c=>c.charCodeAt(0))};
"""%(json.dumps(STYLE),LUT)


def frames():
    art = np.vstack([p12.sheet("teacher")[:3],p13.sheet("train_teacher")])
    original = np.vstack([p12.sheet("forward")[:3],p13.sheet("train_forward")])
    for pose,a,o in zip(p16.POSES,art,original,strict=True):
        yield "source",0,pose,a,o
    yield from test_frames()


DRIVER = """
const scene=buildGeometry(args.scene);
if(args.rotate)scene.colors=scene.colors.map(([r,g,b])=>[g,b,r]);
const f=enriched(scene,args.pose,args.size,args.size),t=prepare18(f,scene);
const keys=Object.keys(layers18),{y,delta}=compose18(f,t,{},true);
const zero=compose18(f,t,{mix:0}).y;
const off=compose18(f,t,Object.fromEntries(keys.map(k=>[k,0]))).y;
if(!zero.every((v,i)=>v===f.forward[i]&&v===off[i]))throw Error("Bypass failed");
const out={index:f.index,depth:f.depth,ids:f.ids,role:f.role,slot:f.slot,x:f.x,
 normal:f.normal,art_normal:f.art,base:f.base,rgb:f.forward,teacher:y,...t};
for(const [i,k] of keys.entries()){
 out["delta_"+k]=delta[i];
 if(args.ablate){
  const without=compose18(f,t,{[k]:0}).y;
  out["effect_"+k]=Float32Array.from(y,(v,j)=>v-without[j])
 }
}
const fields=Object.entries(out).map(([k,v])=>[k,v.constructor.name,v.length]);
process.stdout.write(JSON.stringify([f.cam,scene.sun.n,fields])+'\\n');
for(const v of Object.values(out))process.stdout.write(Buffer.from(v.buffer));
"""


def capture(scene,pose,rotate=False,ablate=False,size=S):
    args = dict(scene=scene,pose=pose,rotate=rotate,ablate=ablate,size=size)
    src = JS+"const args="+json.dumps(args)+";\n"+DRIVER
    header,_,buf = subprocess.check_output(["node","-"],input=src.encode()).partition(b"\n")
    cam,sun,fields = json.loads(header)
    data,offset = {},0
    n = fields[0][-1]
    for k,kind,length in fields:
        dtype = {"Float32Array":"<f4","Uint32Array":"<u4","Uint8Array":"u1"}[kind]
        a = np.frombuffer(buf,dtype,length,offset)
        offset += a.nbytes
        assert np.isfinite(a).all(), k
        data[k] = a.reshape(size,size) if k=="depth" else a if length==n else a.reshape(n,-1)
    assert len(buf)==offset
    mask = data["depth"]>-90
    assert np.array_equal(np.flatnonzero(mask),data["index"])
    crease = maximum_filter(data["depth"],3)-minimum_filter(data["depth"],3)>.105
    f = SimpleNamespace(cam=cam,sun=sun,mask=mask,crease=crease,**data)
    assert f.teacher.min()>=0 and f.teacher.max()<=1
    assert np.array_equal(f.material,f.x[:,8:].argmax(1))
    return f


def export(path,f,meta):
    arrays = {k:v for k,v in vars(f).items() if isinstance(v,np.ndarray)}
    np.savez_compressed(path,**arrays,metadata=json.dumps(dict(**meta,cam=f.cam,sun=f.sun,layers=LAYERS)))
