"""P1.3. Test geometry, feature routing and light coverage with matched training budgets."""
import json
import subprocess
from types import SimpleNamespace
import p0
import numpy as np
from PIL import Image
from scipy.ndimage import maximum_filter, minimum_filter

import p12
from p12_source import S, VIEWS, TRANSFER, HERE
from p13_source import BASE, TRAIN, OUT, TEST, LIGHTS
from p11_cards import encode, decode
from p10_views import checksum, rms

WEIGHTS=OUT/"weights.json"
CHANNELS=30
MODES = {
    "single":list(range(14)),
    "direct":[1,*range(8,14)],
    "normal":[*range(5),6,7,*range(8,14)],
    "core":list(range(14)),
    "depth":list(range(16)),
    "mesh":[*range(14),*range(16,20)],
    "id":[*range(14),*range(20,26)],
    "all":list(range(26)),
    "parallel":list(range(30)),
    "serial":list(range(30)),
}
EXTRA=["near","far","size","relative_y","face_light","envelope_alignment",
       "sheet","block","round","facet","shaft","trim","art_light","art_view","art_half6","art_up"]


def instrument():
    # Preserve the original face order, material indices and P1.2 Z-test.
    js=BASE
    def replace(a,b):
        nonlocal js
        assert js.count(a)==1,a
        js=js.replace(a,b)
    adapter = """
    const ranges=[];
    function shaftRole([a,b,r,color,r2=r]){
      const radius=Math.max(r,r2);
      if(radius<=.09)return 5;
      return Math.hypot(...sub(a,b))<.5*radius?1:4
    }
    function track(fn,kind,args){
      const first=faces.length/19, start=ranges.length;
      fn(...args);
      ranges.length=start;
      ranges.push([first,faces.length/19,kind])
    }
    """
    for name,kind in [("box","1"),("ball","args[4]===false?3:2"),("boulder","3"),
                      ("rod","shaftRole(args)"),("ring","5"),("quad","0")]:
        replace("function "+name+"(","function original_"+name+"(")
        adapter+="function "+name+"(...args){track(original_"+name+","+kind+",args)}\n"
    replace("function buildScene(id){","function buildScene(id){"+adapter)
    replace("return {faces:new Float32Array(faces)","return {ranges,faces:new Float32Array(faces)")
    replace("const normals=depthOnly?", "const tris=depthOnly?null:new Uint32Array(count);const normals=depthOnly?")
    replace("mat[k]=f[i+18]","tris[k]=i/19;mat[k]=f[i+18]")
    for old,new in [("{z,normals,mat}","{z,normals,mat,tris}"),
                    ("{raw,rgb,cam,normals,mat}","{raw,rgb,cam,normals,mat,tris}"),
                    ("{cam,raw,rgb,mat,normals}","{cam,raw,rgb,mat,normals,tris}"),
                    ("{n,index,x,marks,base,forward,depth,slot,cam}","{n,index,x,marks,base,forward,depth,slot,cam,normals,tris}")]:
        assert old in js
        js=js.replace(old,new)
    return js+(HERE/"p13_geometry.js").read_text(encoding="utf8")


JS=instrument()


def capture(scene,pose):
    cmd="""
    const obj=buildGeometry(%d), f=enriched(obj,%s,%d,%d);
    process.stdout.write(JSON.stringify([f.cam,obj.objects.length-1])+'\\n');
    for(const a of [f.depth,f.full,f.routed,f.forward,f.marks,f.base,f.ids,f.role,f.slot,f.normal])process.stdout.write(Buffer.from(a.buffer));
    """%(scene,json.dumps(pose),S,S)
    head,_,buf=subprocess.check_output(["node","-"],input=(JS+cmd).encode()).partition(b"\n")
    cam,objects=json.loads(head)
    depth=np.frombuffer(buf,"<f4",S*S).reshape(S,S)
    mask=depth>-90
    n=int(mask.sum())
    block=np.frombuffer(buf,"<f4",41*n,S*S*4)
    full,routed,rgb,marks,base=np.split(block,[30*n,34*n,37*n,38*n])
    offset=4*(S*S+41*n)
    ids=np.frombuffer(buf,"<u4",n,offset)
    role,slot=np.frombuffer(buf,"u1",2*n,offset+4*n).reshape(2,n)
    normal=np.frombuffer(buf,"<f4",3*n,offset+6*n).reshape(n,3)
    assert np.isfinite(block).all() and ids.min()>0 and ids.max()<=objects
    full=full.reshape(n,30)
    assert np.isfinite(normal).all() and np.allclose(normal[:,1],full[:,2])
    assert np.array_equal(full[:,20:26].argmax(1),role)
    return SimpleNamespace(mask=mask,depth=depth,cam=cam,ids=ids,role=role,objects=objects,
        x=full[:,:14],full=full,routed=routed.reshape(n,4),rgb=rgb.reshape(n,3),marks=marks,base=base.reshape(n,3),
        slot=slot,normal=normal,crease=maximum_filter(depth,3)-minimum_filter(depth,3)>.105)


def sheet(name):
    image=np.asarray(Image.open(OUT/(name+".png")).convert("RGB"))
    assert image.shape==(1024,1536,3)
    return image.reshape(2,S,3,S,3).transpose(0,2,1,3,4).reshape(6,S,S,3)


def training_samples():
    frames=[]
    shots=[*VIEWS[:3],*TRAIN]
    images=np.concatenate([p12.sheet("teacher")[:3],sheet("train_teacher")])
    forward=np.concatenate([p12.sheet("forward")[:3],sheet("train_forward")])
    for pose,teacher,original in zip(shots,images,forward):
        f=capture(0,pose)
        assert np.array_equal(encode(f.rgb),original[f.mask])
        p12.target(f,teacher)
        frames.append(f)
    # Compute agreement only within each lighting setup.
    quality=[]
    for group in [frames[:3],frames[3:6],frames[6:]]:
        quality.extend(p12.consensus(group)[0])
    for i,(f,q) in enumerate(zip(frames,quality)):
        groups=f.x[:,8:].argmax(1)
        p=q.astype(float)/np.sqrt(np.bincount(groups)[groups])
        ix=np.random.default_rng(530+i).choice(len(q),16384,p=p/p.sum())
        yield f,ix


def training_rows():
    samples=[]
    for f,ix in training_samples():
        samples.append(np.column_stack([a[ix] for a in (f.full,f.routed,f.labels,f.rgb,f.truth)]))
    return np.stack(samples).astype('f')


def features(x,route,mode):
    z=x.copy()
    z[:,np.setdiff1d(np.arange(CHANNELS),MODES[mode])]=0
    if mode=="serial":
        z[:,26:]=route
    return z


def sources():
    return {str(path.relative_to(HERE)):checksum(path) for path in
            [p12.OUT/"teacher.png",OUT/"train_teacher.png"]}


def train():
    rows=training_rows()
    saved={}
    for mode in MODES:
        # Same 14 active features in single and core. Both use three identical
        # camera poses and updates. Match dataset length by repeating the
        # three single-light frames, keeping all per-frame draws unchanged.
        data=rows[[0,1,2]*3 if mode=="single" else list(range(9))].reshape(-1,44)
        z=features(data[:,:30],data[:,30:34],mode)
        def gradient(y,t,ids):
            g=np.clip(y-t,-.55,.55)
            pred=data[ids,38:41]*np.exp2(np.minimum(y[:,:3],3))
            g[:,:3]+=6*np.log(2.)*np.clip(pred-data[ids,41:44],-.45,.45)*np.minimum(pred,1)
            return g
        saved[mode]=[]
        for seed in p0.SEEDS:
            net=p0.fit(z,data[:,34:38],seed,width=p12.WIDTH,steps=p12.STEPS,gradient=gradient)
            saved[mode].append([p.tolist() for p in net])
        print(mode,flush=True)
    payload=dict(modes=MODES,features=p12.FEATURES+EXTRA,seeds=p0.SEEDS,sources=sources(),
                 width=p12.WIDTH,steps=p12.STEPS,models=saved)
    WEIGHTS.write_text(json.dumps(payload,allow_nan=False),encoding="utf8")


def load():
    data=json.loads(WEIGHTS.read_text())
    assert data["sources"]==sources() and data["modes"]==MODES
    return {k:[[np.asarray(a,'f') for a in net] for net in nets] for k,nets in data["models"].items()}


def predict(f,mode,net,idx=slice(None)):
    x=features(f.full[idx],f.routed[idx],mode)
    return p12.compose(f.rgb[idx],p0.infer(x,net),f.marks[idx])


if __name__=="__main__":
    train()
