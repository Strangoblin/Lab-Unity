"""Same captures and initialization for supervision comparisons. No evaluation split here."""
from concurrent.futures import ProcessPoolExecutor
import json
import sys
import p19 as p
import numpy as np
from p19 import DATA,CACHE,OUT
from p0 import fit,infer,SEEDS

STEPS=4200
HUBER=.10
BASE=list(range(17))
TAG=list(range(31))
SPACE=list(range(38))
ALL=list(range(45))
AUX=list(range(45,52))


def spec(title,cols,width,heads,loss,hybrid=False,scale=False):
    columns=cols+AUX[:3 if hybrid else 7]
    return dict(title=title,cols=columns,width=width,heads=heads,loss=loss,hybrid=hybrid,scale=scale,
                mac=width*(len(columns)+width+heads*3))


SPECS={
    "A":spec("A · 成图残差",BASE,24,1,"image"),
    "B":spec("B · 七项仅监督总和",BASE,18,7,"image"),
    "C":spec("C · 七项独立监督",BASE,18,7,"parts"),
    "D":spec("D · 分项与总和",BASE,18,7,"joint"),
    "E":spec("E · 渐进到联合",BASE,18,7,"staged"),
    "F":spec("F · 混合基准",BASE,25,1,"image",True),
    "G":spec("G · 纯网络扩展",ALL,48,1,"image",False,True),
    "H":spec("H · 混合扩展",SPACE,48,1,"image",True,True),
    "I":spec("I · 混合仅加语义",TAG,48,1,"image",True,True),
    "J":spec("J · 混合同宽粗类",BASE,48,1,"image",True,True),
    "K":spec("K · 换色增强混合",SPACE,48,1,"image",True,True),
    "L":spec("L · 换色增强纯网络",ALL,48,1,"image",False,True),
    "M":dict(title="M · 分层调色混合",cols=SPACE[3:],width=64,heads=6,loss="affine",
             hybrid=True,scale=False,mac=64*(len(SPACE)-3+64+18))
}
WEIGHTS=OUT/"weights.json"


def column_scale(k):
    if k<3:
        return 2.5
    if k in (41,42):
        return .19
    if k>=45:
        return .44
    return .85 if k>=17 else .7


def design(inputs,columns):
    x=np.ascontiguousarray(inputs[:,columns])
    x*=np.asarray([column_scale(k) for k in columns],"f")
    return x


def loss_gradient(key):
    counter=0
    def grad(raw,t,ids):
        nonlocal counter
        error=raw-t
        if error.shape[1]==3 or key=="affine":
            return np.clip(error,-HUBER,HUBER)
        joint=key
        counter+=1
        e=error.reshape(-1,7,3)
        g=np.clip(e,-HUBER,HUBER)
        if key=="staged":
            # Advance through the three blocks, then train them jointly.
            if counter<=STEPS//2:
                active=[1,3,7][min(2,(counter-1)*6//STEPS)]
                g[:,active:]=0
                return g.reshape(raw.shape)
            joint="joint"
        if joint!="parts":
            img=np.clip(e.sum(1,keepdims=True),-HUBER,HUBER)
            if joint=="image":
                g[:]=img
            else:
                g=(g+img)*.5
        return g.reshape(raw.shape)
    return grad


def training(line,contract):
    arr=np.vstack([np.load(DATA/("train%02d.npy"%r["id"])) for r in contract["rows"]
                   if line=="all" or r["group"]=="source"])
    assert arr.shape==((36 if line=="all" else 9)*p.SAMPLES,100)
    return arr


def net_fit(job):
    line,k,contract=job
    cfg=SPECS[k]
    data=training(line,contract)
    y=data[:,52:73].reshape(-1,7,3)
    if k=="M":
        target=data[:,82:100]
    elif cfg["heads"]==1:
        target=y[:,:3 if cfg["hybrid"] else 7].sum(1)
    else:
        target=y.reshape(len(data),-1)
    if k in ["K","L"]:
        # Same locations and budget, one half of forward samples get a random recoloring.
        data[1::2,:3]=data[1::2,73:76]
        target[1::2]=data[1::2,79:82] if cfg["hybrid"] else data[1::2,76:79]
    x=design(data,cfg["cols"])
    if cfg["scale"]:
        target=target/(.08+data[:,:3])
    target=np.ascontiguousarray(target)
    del y,data
    nets=[]
    for seed in SEEDS:
        net=fit(x,target,seed,width=cfg["width"],steps=STEPS,gradient=loss_gradient(cfg["loss"]))
        assert all(np.isfinite(a).all() for a in net)
        nets.append([a.tolist() for a in net])
    print("trained",line,k,flush=True)
    return line,k,nets


def train(workers=5):
    contract=json.loads((DATA/"samples.json").read_text(encoding="utf8"))
    assert contract["signature"]==p.signature(),"Regenerate training samples"
    lines={"all":{},"cape":{}}
    jobs=[(line,k,contract) for k in SPECS for line in lines]
    with ProcessPoolExecutor(workers) as pool:
        for line,k,nets in pool.map(net_fit,jobs):
            lines[line][k]=nets
    payload=dict(contract=contract,specs=SPECS,seeds=SEEDS,steps=STEPS,huber=HUBER,
                 scale=[column_scale(k) for k in range(52)],
                 labels={k:v["title"] for k,v in SPECS.items()},lines=lines)
    WEIGHTS.write_text(json.dumps(payload,allow_nan=False,ensure_ascii=False,separators=(",",":")),encoding="utf8")


def load():
    weights=json.loads(WEIGHTS.read_text(encoding="utf8"))
    assert weights["contract"]["signature"]==p.signature()
    assert weights["specs"]==SPECS
    return weights


def predict_base(f,weights,line,k,seed,gain):
    # Independent NumPy implementation, returning the network-only candidate.
    seen=np.asarray(weights["contract"]["coverage"][line])>0
    ix=np.arange(len(f.rgb))
    inputs=np.zeros((len(ix),52),"f")
    inputs[:,:3]=f.rgb
    inputs[:,3:17]=f.x
    inputs[ix,17+f.kind]=seen[f.kind]
    inputs[:,31:45]=f.extra
    inputs[:,45:]=gain
    cfg=SPECS[k]
    if not any(gain[:3 if cfg["hybrid"] else 7]):
        return f.rgb.copy()
    x=design(inputs,cfg["cols"])
    net=[np.asarray(a,"f") for a in weights["lines"][line][k][seed]]
    y=infer(x,net)
    if cfg["loss"]=="affine":
        result=f.rgb.copy()
        for j,a in enumerate(gain[:3]):
            delta=result*y[:,j*6:j*6+3]+y[:,j*6+3:j*6+6]/8
            result=np.clip(result+a*delta,0,1)
        return result
    value=y.reshape(-1,cfg["heads"],3).sum(1)
    if cfg["scale"]:
        value*=.08+f.rgb
    return np.clip(f.rgb+value,0,1)


if __name__=="__main__":
    train()
