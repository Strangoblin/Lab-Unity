// The new model learns a signed, display-referred change. No analytic gate or
// teacher output is evaluated on its path, including for the frozen M base.
const bases111=new WeakMap(),packed111=new WeakMap();
const display111=v=>v<.0031308?12.92*v:1.055*v**(1/2.4)-.055;
const linear111=v=>v<.04045?v/12.92:((v+.055)/1.055)**2.4;
function predict111(features,base,net,t){
 if(!packed111.has(net))packed111.set(net,net.map(a=>Float32Array.from(a.flat())));
 const [w,b,v,c,u,d]=packed111.get(net),h=b.slice(),g=c.slice(),width=b.length;
 const y=new Float32Array(base.length);
 for(let p=0,i=0;p<y.length;p+=3,i+=24){
  h.set(b);g.set(c);
  for(let col=0;col<24;col++){
   const x=col===11?2*t-1:features[i+col];
   if(x)for(let j=0;j<width;j++)h[j]+=x*w[col*width+j]
  }
  for(let k=0;k<width;k++)if(h[k]>0)
   for(let j=0;j<width;j++)g[j]+=h[k]*v[k*width+j];
  for(let j=0;j<3;j++){
   let r=d[j];
   for(let k=0;k<width;k++)if(g[k]>0)r+=g[k]*u[k*3+j];
   y[p+j]=linear111(clamp18(display111(base[p+j])+t*r*Math.abs(r)))
  }
 }
 return y
}
function render111(f,scene,data,seed,t,key){
 const target=key==="target"||key==="off";
 if(!bases111.has(f))bases111.set(f,new Map());
 const bank=bases111.get(f),group=target?"target":seed;
 if(!bank.has(group)){
  const y=target?render110(f,scene,null,null,0,0,"old").y:
   student19(f,scene,data.weights,"all","M",seed);
  bank.set(group,y)
 }
 const base=bank.get(group),delta=new Float32Array(base.length);
 if(t===0||key==="base"||key==="off")return {y:base,delta};
 let y;
 if(key==="target"||key==="oracle")
  y=render110(f,scene,data.weights,data.oracle,seed,t,target?"teacher":"student").y;
 else y=predict111(features111(f,scene,key),base,data.net.models[key][seed],t);
 for(let i=0;i<delta.length;i++)
  delta[i]=linear111(Math.min(1,3*Math.abs(display111(y[i])-display111(base[i]))));
 return {y,delta}
}
