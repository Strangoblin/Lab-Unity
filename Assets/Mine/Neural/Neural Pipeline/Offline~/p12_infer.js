// Linear output: three exposure corrections (in stops) and local contrast.
function prepare(net){return net.map(a=>Float32Array.from(a.flat()))}
function infer(f,net,shared){
 const [w,b,v,c,u,d]=net,size=b.length;
 const h=b.slice(),g=c.slice(),out=new Float32Array(f.n*4);
 for(let i=0;i<f.n;i++){
  h.set(b);g.set(c);
  for(let k=0;k<(shared?8:stride);k++){
   const a=f.x[i*stride+k];if(!a)continue;
   for(let j=0;j<size;j++)h[j]+=a*w[k*size+j]
  }
  for(let k=0;k<size;k++)if(h[k]>0){
   const a=h[k];for(let j=0;j<size;j++)g[j]+=a*v[k*size+j]
  }
  for(let j=0;j<4;j++){
   let a=d[j];for(let k=0;k<size;k++)a+=Math.max(g[k],0)*u[k*4+j];
   out[4*i+j]=a
  }
 }
 return out
}
function compose(f,raw,strength,tint,brush,screen=false){
 const out=new Float32Array(f.forward.length);
 for(let i=0;i<f.n;i++){
  const p=4*i,k=f.index[i],tone=(raw[p]+raw[p+1]+raw[p+2])/3;
  const markValue=screen?daub(k%f.cam.w/f.cam.scale,Math.floor(k/f.cam.w)/f.cam.scale):f.marks[i];
  const grain=Math.max(0,Math.min(.65,raw[p+3]))*brush*markValue;
  for(let j=0;j<3;j++){
   const chroma=Math.max(-.78,Math.min(.78,raw[p+j]-tone))*tint;
   const ev=Math.max(-2.35,Math.min(1.65,tone+chroma+grain));
   out[3*i+j]=Math.min(1,f.forward[3*i+j]*2**(ev*strength))
  }
 }
 return out
}
