"""Make a reproducible multi-view 2D edit target from the P1.0 lighthouse."""
import json
import subprocess

import p0
import numpy as np
from PIL import Image
from p10_views import RASTER, HERE
from p11_cards import encode

OUT = HERE/"results/P12"
S = 512
# Local x/y/z target and vertical span. Last cell never enters the optimizer.
VIEWS = [
    [0,19,0,[0,2.44,0,11.35]],
    [106,27,0,[0,2.42,0,10.35]],
    [-123,38,0,[0,2.05,0,11.35]],
    [-22,13,0,[-.65,3.46,-.64,6.05]],
    [32,35,0,[.43,1.18,.55,6.8]],
    [50,24,0,[0,2.52,0,11.2]]]
TRANSFER = [[yaw,pitch,0,[0,1.72 if scene==1 else 2.05,0,11.1]]
            for scene in [1,2] for yaw,pitch in [(0,22),(58,35),(-114,29)]]
SETUP = """
function setup(scene,pose,w,h){
 const [yaw,pitch,light,focus]=pose;
 scene.manual=!!focus;
 if(focus){
  // The shadow camera is centred on the same target. Never reuse a depth
  // map from a previous crop with a different light-space texel grid.
  if(scene.focusKey!==focus.join()){scene.light=null;scene.focusKey=focus.join()}
  scene.center=focus.slice(0,3);
  // Force requested framing rather than the whole-object vertical auto-fit.
  scene.span=focus[3];
 }
 return forwardView(scene,yaw,pitch,light,w,h)
}
"""
# Restrict the manual framing override to sheet captures. All other views retain auto-fit.
def script():
    js = RASTER
    for before,after in [("if(span===scene.span){","if(span===scene.span&&!scene.manual){"),
                         ("return {raw,rgb,cam}","return {raw,rgb,cam,normals,mat}")]:
        assert js.count(before)==1
        js = js.replace(before,after)
    return js+SETUP


def make(transfer=False):
    OUT.mkdir(parents=True,exist_ok=True)
    sheets = [Image.new("RGB",(3*S,2*S)) for _ in range(2)]
    for i,pose in enumerate(TRANSFER if transfer else VIEWS):
        assert len(pose[3]) == 4
        js = script()+"""
        const scene=buildScene(%d);
        const {raw,rgb,mat}=setup(scene,%s,%d,%d);
        const base=new Float32Array(rgb.length);
        for(let k=0;k<mat.length;k++){
         if(raw[4*k]<-90)rgb.fill(1,k*3,k*3+3);
         base.set(raw[4*k]<-90?[1,1,1]:scene.colors[mat[k]],3*k)
        }
        for(const arr of [rgb,base])process.stdout.write(Buffer.from(arr.buffer))
        """%(1+i//3 if transfer else 0,json.dumps(pose),S,S)
        data = subprocess.check_output(["node","-"],input=js.encode())
        for sheet,image in zip(sheets,np.frombuffer(data,"<f4").reshape(2,S,S,3)):
            sheet.paste(Image.fromarray(encode(image)),(i%3*S,i//3*S))
    for stem,sheet in zip(["forward","basecolor"],sheets):
        sheet.save(OUT/(("transfer_" if transfer else "")+stem+".png"))


if __name__=="__main__":
    make()
    make(True)
