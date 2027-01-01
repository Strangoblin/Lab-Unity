// Browser replay of the controlled teacher and independent learned responses.
function step16(x,a,b){
 const t=Math.max(0,Math.min(1,(x-a)/(b-a)));
 return t*t*(3-2*t)
}
function lightTeacher(f,knobs,maskOnly=false){
 const [cut,shift,width]=knobs,out=new Float32Array(4*f.n);
 for(let i=0;i<f.n;i++){
  const k=stride*i,mu=f.x[k],d=f.x[k+1],v=f.x[k+3],h=f.x[k+4],side=f.x[k+7];
  const visible=step16(d,.025,.16),band=step16(d-.16*cut,.38,.50);
  const peak=step16(h+.27*shift*side+.14*width,.54,.72),rim=1-step16(v,.12,.36);
  out[4*i]=visible*(1-band)*(maskOnly?1:1-.45*d);
  out[4*i+1]=band*(maskOnly?1:.58+.42*d);
  out[4*i+2]=visible*peak*(maskOnly?1:.46+.54*h);
  out[4*i+3]=visible*rim*(maskOnly?1:.55+.45*mu)
 }
 return out
}
function lightCompose(f,response,tint){
 const y=new Float32Array(f.forward.length);
 for(let i=0;i<f.n;i++)for(let j=0;j<3;j++){
  const p=i*3+j,k=i*4;
  const gain=1+response[k]*tint[0][j]+response[k+1]*tint[1][j];
  y[p]=Math.max(0,Math.min(1,f.forward[p]*gain+response[k+2]*tint[2][j]+response[k+3]*tint[3][j]))
 }
 return y
}
function lightNetwork(f,key,weights,spec,knobs){
 const raw=evaluateColor(f,weights,[spec[0],"raw"],null,null,knobs);
 for(let i=0;i<raw.length;i++){
  if(key==="guard"&&f.x[Math.floor(i/4)*stride+1]===0)raw[i]=0;
  if(key!=="free")raw[i]=Math.max(0,Math.min(1,raw[i]+(key==="delta"?f.forward[i]:0)))
 }
 return raw
}
