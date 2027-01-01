"""P1.3 input plates, calibrated to the P1.2 geometry and fixed test cameras."""
import json
import subprocess
import p0
import numpy as np
from PIL import Image
import p12
from p12_source import HERE, S, TRANSFER, VIEWS
from p11_cards import encode

OUT = HERE/"results/P13"
LIGHTS = [[-46,42],[138,28],[64,34],[-14,76]]
TRAIN = [[y,p,l,c] for l in [2,1] for y,p,_,c in VIEWS[:3]]
TEST = [[y,p,l,c] for y,p,_,c in [TRANSFER[0],TRANSFER[3]] for l in [0,2,3]]
BASE = p12.JS+"\nlights.splice(0,lights.length,..."+json.dumps(LIGHTS)+");\n"


def render(scene,pose):
    cmd = """
    const {rgb,raw}=setup(buildScene(%d),%s,%d,%d);
    for(let k=0;k<raw.length;k+=4)if(raw[k]<-90)rgb.fill(1,k/4*3,k/4*3+3);
    process.stdout.write(Buffer.from(rgb.buffer))
    """%(scene,json.dumps(pose),S,S)
    data = subprocess.check_output(["node","-"],input=(BASE+cmd).encode())
    return encode(np.frombuffer(data,"<f4").reshape(S,S,3))


if __name__=="__main__":
    OUT.mkdir(exist_ok=True)
    for name,poses in [("train",TRAIN),("test",TEST)]:
        sheet = Image.new("RGB",(3*S,2*S))
        for i,pose in enumerate(poses):
            image = render(0 if name=="train" else 1+i//3,pose)
            sheet.paste(Image.fromarray(image),(i%3*S,i//3*S))
        sheet.save(OUT/(name+"_forward.png"))
