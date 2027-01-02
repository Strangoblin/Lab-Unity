// Row-major two-hidden-layer MLP. Per-pixel inputs past column 16 are explicit.
// No target image, teacher gain maps or raw scene/object identifiers are read here.
const packed19=new WeakMap(),finishCache19=new WeakMap();
function predict19(f,scene,wt,line,key,seed,gain){
 const cfg=wt.specs[key],net=wt.lines[line][key][seed],seen=wt.contract.coverage[line];
 if(!packed19.has(net))packed19.set(net,net.map(a=>new Float32Array(a.flat())));
 const [w,b,v,c,u,d]=packed19.get(net),width=b.length;
 const gains=Object.keys(layers181).map(k=>gain[k]??1);
 const output=f.forward.slice();
 if(!gains.slice(0,cfg.hybrid?3:7).some(Boolean))return output;
 const extra=cfg.cols.includes(31)?features19(f,scene):null;
 const cols=cfg.cols,h=b.slice(),g=c.slice(),raw=d.slice(),scale=wt.scale;
 for(let i=0;i<f.n;i++){
  const m=routes181[scene.id][f.slot[i]];
  h.set(b);g.set(c);raw.set(d);
  for(let t=0;t<cols.length;t++){
   const k=cols[t];
   const src=k<3?f.forward[i*3+k]:k<17?f.x[i*stride+k-3]:
      k<31?+(k-17===m&&seen[m]>0):k<45?extra[14*i+k-31]:gains[k-45];
   const a=src*scale[k];
   if(a)for(let j=0;j<width;j++)h[j]+=a*w[t*width+j]
  }
  for(let k=0;k<width;k++)if(h[k]>0)
   for(let j=0;j<width;j++)g[j]+=h[k]*v[k*width+j];
  for(let k=0;k<width;k++)if(g[k]>0)
   for(let j=0;j<d.length;j++)raw[j]+=g[k]*u[k*d.length+j];
  for(let j=0;j<3;j++){
   const p=i*3+j;
   if(cfg.loss==="affine"){
    for(let s=0;s<3;s++)
     output[p]=clamp18(output[p]+gains[s]*(output[p]*raw[s*6+j]+raw[s*6+3+j]/8));
    continue
   }
   let delta=0;
   for(let a=j;a<raw.length;a+=3)delta+=raw[a];
   output[p]=clamp18(output[p]+delta*(cfg.scale?.08+output[p]:1))
  }
 }
 return output
}
function finish19(f,scene,gain,start){
 if(!finishCache19.has(f))finishCache19.set(f,prepareFinish19(f,scene));
 return compose19(f,finishCache19.get(f),gain,false,start).y
}
function student19(f,scene,wt,line,key,seed,gain={}){
 const mix=gain.mix??1;
 if(mix===0)return f.forward.slice();
 const y=predict19(f,scene,wt,line,key,seed,gain);
 if(wt.specs[key].hybrid)return finish19(f,scene,gain,y);
 if(mix!==1)for(let i=0;i<y.length;i++)y[i]=f.forward[i]+mix*(y[i]-f.forward[i]);
 return y
}
