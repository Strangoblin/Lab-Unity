// Same surface contract as P1.3; a smooth sphere is included as a normal-domain probe.
function sphere17(n,light,palette){
 const N=[],index=[],x=[],rgb=[],slot=[];
 const eye=[0,0,1],h=unit(add(eye,light)),color=palette?[.26,.08,.14]:[.08,.14,.26];
 for(let y=0;y<n;y++)for(let i=0;i<n;i++){
  const a=(i+.5-n/2)/(n*.435),b=(n/2-y-.5)/(n*.435),z=1-a*a-b*b;
  if(z<=0)continue;
  const v=Math.sqrt(z),normal=[a,b,v],mu=dot(normal,light),d=Math.max(0,mu);
  N.push(...normal);index.push(y*n+i);slot.push(4);
  x.push(mu,d,b,v,Math.max(0,dot(normal,h))**6,1,0,a*light[2]-normal[2]*light[0],0,0,0,0,1,0);
  for(const value of color)rgb.push(value*(.145+.107*b+.93*d)+.018)
 }
 return {n:index.length,index,normal:new Float32Array(N),x:new Float32Array(x),forward:new Float32Array(rgb),
         cam:{n:eye,u:[1,0,0],w:n},slot}
}
function chart17(f,light){
 const h=unit(add(f.cam.n,light)),u=unit(sub(f.cam.u,mul(h,dot(f.cam.u,h)))),v=cross(h,u);
 const chart=new Float32Array(f.n*3);
 for(let k=0;k<f.n*3;k+=3){
  const x=f.normal[k],y=f.normal[k+1],z=f.normal[k+2];
  chart[k]=u[0]*x+u[1]*y+u[2]*z;chart[k+1]=v[0]*x+v[1]*y+v[2]*z
 }
 return chart
}
function sample17(lut,count,n,x,y,j){
 const a=Math.min(n-2,Math.floor(x)),b=Math.min(n-2,Math.floor(y)),u=x-a,v=y-b,i=(b*n+a)*count+j;
 return ((1-v)*((1-u)*lut[i]+u*lut[i+count])+v*((1-u)*lut[i+n*count]+u*lut[i+(n+1)*count]))/255
}
function ink17(f,chart,style,key,seed,knobs){
 const cfg=R.styles[style],atlas=tables[style],extent=R.extent,S=R.size;
 const [shift,size]=knobs,p=chart.slice(),width=1+.38*size;
 for(let i=0;i<f.n*3;i+=3){p[i]=(p[i]-.26*shift)/width;p[i+1]/=width}
 const channels17=["merged","round"].includes(key)?1:cfg.layers.length;
 let raw;
 if(key==="target"||key==="round")raw=new Float32Array(f.n*channels17);
 else{
  const cols=key==="legacy"?[3,4,6,7,10,17,18]:key==="plane"?[0,1,17,18]:[0,1];
  raw=evaluateColor({...f,forward:key==="plane"?chart:p},models[style][key][seed],[cols,"raw"],null,null,knobs)
 }
 for(let i=0;i<f.n;i++){
  const k=i*stride,x=p[3*i],y=p[3*i+1];
  let weight=0;
  for(let j=0;j<6;j++)weight+=f.x[k+8+j]*cfg.materials[j];
  weight*=step16(f.x[k+1],.025,.16)*(f.x[k+4]>0);
  if(!["legacy","plane","round"].includes(key)&&Math.max(Math.abs(x),Math.abs(y))>extent)weight=0;
  for(let j=0;j<channels17;j++){
   const off=i*channels17+j;
   if(key==="target"&&weight)raw[off]=sample17(atlas,channels17,S,(x/extent+1)*(S-1)/2,(y/extent+1)*(S-1)/2,j);
   if(key==="round")raw[off]=step16(f.x[k+4],.54,.72);
   raw[off]=weight*Math.max(0,Math.min(1,raw[off]))
  }
 }
 return raw
}
function under17(f){
 const a=lightTeacher(f,[0,0,0]);
 for(let k=2;k<a.length;k+=4)a[k]=0;
 return lightCompose(f,a,R.calibration.tint)
}
function mix17(f,under,style,raw,amount,display){
 const layers=R.styles[style].layers,count=raw.length/f.n;
 const result=display==="color"?under.slice():new Float32Array(under.length);
 for(let i=0;i<f.n;i++){
  let maximum=0;
  for(let j=0;j<count;j++){
   const a=raw[i*count+j]*amount[j];
   maximum=Math.max(maximum,a);
   if(display!=="mask")for(let k=0;k<3;k++)result[3*i+k]+=a*layers[j].color[k]
  }
  if(display==="mask")result.fill(maximum,i*3,i*3+3)
 }
 for(let i=0;i<result.length;i++)result[i]=Math.min(1,result[i]);
 return result
}
