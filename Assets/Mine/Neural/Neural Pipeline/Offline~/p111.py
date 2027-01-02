"""P2.0 pilot. Build paired images independently from the G-buffer inputs."""
from concurrent.futures import ThreadPoolExecutor
import json
import p110 as b
from p110 import p, S, np, Image, encode, checksum

OUT=p.HERE/"results/P111"
DATA=OUT/"data"
TRAIN=p.training_rows("all")
STEPS=[0,15,35,50,65,85,100]
HOLD=p.final_poses(47)
for i,row in enumerate(HOLD,53):
    row["id"]=i
    row["tag"]="异景留出" if row["scene"]==3 else "留出机位"
ROWS=p.poses()+HOLD


def source():
    return p.digest(b.script()+p.text("p111_features.js")+p.text("p111_capture.js")+
                    json.dumps([TRAIN,STEPS,S]))


def capture(row,mode,steps=STEPS,size=S,js="",**extras):
    frame=b.run(dict(**row,mode=mode,steps=steps,size=size,**extras),
                p.text("p111_features.js")+"\n"+js,"p111_capture.js")
    assert (np.diff(frame.index.astype(int))>0).all() and frame.index[-1]<size*size
    return frame


def write(name,data):
    (OUT/(name+".json")).write_text(json.dumps(data,ensure_ascii=False,allow_nan=False,indent=1)+"\n",encoding="utf8")


def export(row):
    # Separate processes, not just separate output columns. Only the image capture
    # calls the teacher. The matching feature capture has no target image.
    images=capture(row,"images")
    features=capture(row,"features")
    assert np.array_equal(images.index,features.index)
    assert features.x.shape==(len(images.index),36) and not features.x[:,11].any()
    folder=DATA/("%02d"%row["id"])
    folder.mkdir(parents=True,exist_ok=True)
    meta={}
    image=np.full((S*S,3),255,"u1")
    for step in STEPS:
        image[images.index]=encode(getattr(images,"rgb%d"%step))
        path=folder/("%03d.png"%step)
        Image.fromarray(image.reshape(S,S,3)).save(path,compress_level=3)
        meta[path.name]=checksum(path)
    path=folder/"features.npz"
    np.savez_compressed(path,index=features.index,features=features.x)
    meta[path.name]=checksum(path)
    return dict(**row,files=meta,points=len(features.index))


def collect():
    sig=source()
    with ThreadPoolExecutor(4) as pool:
        rows=list(pool.map(export,TRAIN))
    assert sig==source()
    assert len(rows)==36 and not any(x["scene"]==3 for x in rows)
    write("pairs",dict(source=sig,frames=rows,steps=STEPS,side=S))
    print("paired frames",len(rows),"PNGs",len(rows)*len(STEPS),flush=True)


if __name__=="__main__":
    collect()
