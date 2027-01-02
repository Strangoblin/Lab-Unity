// P1.10. Shared surface chart. No artistic control, target colour or highlight LUT here.
// Columns are cross-stroke and along-stroke coordinates, paper grain, and route.
const names110=["釉面球体","蓝钢","黄铜","涂装","台面","水面","花冠","草坡"];
const frames110=new WeakMap();
function chart110(f,scene){
 if(frames110.has(f))return frames110.get(f);
 const {kind,extra,position}=surface19(f,scene),axes=frames19(scene);
 const L=scene.sun.n,V=f.cam.n,H=unit(add(L,V)),chart=chart17(f,L);
 const buf=new Float32Array(f.n*4),gate=new Float32Array(f.n);
 const list=[],n=f.normal;
 for(let i=0;i<f.n;i++){
  const k=i*stride,m=kind[i],p=i*3,j=i*14,obj=scene.objects[f.ids[i]];
  const axis=axes[f.ids[i]],d=f.x[k+1],nv=f.x[k+3],ny=n[p+1],ao=f.x[k+5];
  const dx=position[p]-obj.center[0],dy=position[p+1]-obj.center[1],dz=position[p+2]-obj.center[2];
  const ax=2*dx/obj.span[0],ay=2*dy/obj.span[1],az=2*dz/obj.span[2];
  const u=extra[j+10],v=extra[j+11];
  let a=-1,x=0,y=0,w=step16(d,.015,.29)*(.25+.75*ao),grain=noise2(3.6*u,8.4*v);
  if(m===3&&f.role[i]===2){
   a=0;x=chart[p]*2.25;y=chart[p+1]*2.1;grain=noise2(10*dx,4*dy+6*dz);
  }else if(m===9||m===8){
   a=m===9?1:2;
   // Project across the shaft in the half-vector frame. Caps use their own chart.
   const normal=[n[p],ny,n[p+2]],h=axis?.u;
   if(h&&Math.abs(dot(h,normal))<.86){
    const B=cross(h,H),l=Math.hypot(...B);
    const b=mul(B,1/Math.max(.16,l));
    x=dot(b,normal)*1.65;
    y=2*u/obj.size;
    const q=dot(H,normal)-dot(h,H)*dot(h,normal);
    w*=step16(q,-.05,.29)*step16(l,.04,.22);
    grain=noise2(u*2.1,v*18+dy*9)
   }else{x=chart[p]*1.74;y=chart[p+1]*1.55}
  }else if(m===3){
   a=3;
   x=(n[p]*H[2]-n[p+2]*H[0])*1.8+.24*ax;
   if(f.role[i]===0)x=ax+.46*ay;
   y=ay+.24*az;
   grain=noise2(7*dx-2*dy,5*dy+4*dz);
   w*=step16(nv,.05,.33)
  }else if(m===12||m===0){
   a=m===12?4:5;
   const r=Math.hypot(ax,az),g=Math.hypot(L[0],L[2])+.001;
   const along=(ax*L[0]+az*L[2])/g,across=(ax*L[2]-az*L[0])/g;
   x=(r-(m===12?.797:.82))*(m===12?4.6:5.5);
   y=across;
   w*=step16(ny,.18,.65)*step16(along,-.1,.54);
   grain=noise2(5.4*across,51*r+noise2(dx,dz))
  }else if(m===7||m===6){
   a=m===7?6:7;
   x=(ax*L[2]-az*L[0])*1.45;
   y=m===7?ay-.18:ax*L[0]+az*L[2]-.52;
   w*=step16(extra[j+3],-.14,.5);
   grain=noise2(6*dx-3*dy,3*dz+7*dy)
  }
  if(a<0||w<=0||Math.abs(x)>=1.52||Math.abs(y)>=1.52)continue;
  gate[i]=w*step16(1.52-Math.max(Math.abs(x),Math.abs(y)),0,.24);
  buf.set([x,y,grain,a],4*i);list.push(i)
 }
 const out={buf,gate,ix:Uint32Array.from(list),bases:new Map()};
 frames110.set(f,out);return out
}

// Teacher only. Distinct pigment, shoulder, core width, tilt and lateral travel.
// The stroke moves, narrows and splits as the art control increases.
const paints110=[
 [[.15,.44,.42],[1,.88,.49],.50,.72,.30,-.56,.08],
 [[.05,.096,.16],[.13,.19,.29],.32,1.24,-.32,.27,.06],
 [[.50,.22,.045],[1,.79,.36],.39,1.17,-.26,.31,.09],
 [[.41,.135,.024],[1,.61,.19],.48,1.04,-.54,.22,.28],
 [[.23,.173,.045],[.49,.31,.084],.75,.98,.14,-.55,-.19],
 [[.24,.25,.09],[.83,.76,.38],.21,.85,-.41,.36,.26],
 [[.32,.10,.04],[.67,.33,.09],.51,.68,-.29,.37,.35],
 [[.255,.21,.055],[.67,.45,.14],.78,.98,.035,.54,.94]
];
function pigment110(buf,i,t,dst,p){
 const m=buf[i+3],[base,tip,width,length,at,from,tilt]=paints110[m];
 const grain=buf[i+2],y=(buf[i+1]-(m===6?.42:m===0?.49:0))/length;
 const drift=from+(at-from)*t;
 const q=(buf[i]-drift-(tilt*t)*y-.065*t*grain)/width;
 const taper=1-step16(Math.abs(y+.12*q),.46,1.04);
 const band=1-step16(Math.abs(q),.14,1.39-.34*t);
 const chisel=1-step16(Math.abs(q+.26*t),.055,.57-.29*t);
 const split=1-step16(Math.abs(q-.67),.05,.31);
 const dry=step16(grain+.23*y,-.43,.39);
 const shoulder=band*(.95-.32*t+.37*t*dry);
 const core=chisel*(.20+.66*dry)+t*.43*split*step16(y-.4*grain,-.28,.38);
 const strength=taper*([1,3,4,5,6,7].includes(m)?.16+.84*dry:1);
 for(let c=0;c<3;c++)dst[p+c]=strength*(base[c]*shoulder+tip[c]*core)
}
function draw110(chart,net,t,amount){
 const {ix,gate,buf}=chart,out=new Float32Array(gate.length*3);
 for(const i of ix){
  const p=i*3;
  if(net)predict110(buf,4*i,net,t,out,p);
  else pigment110(buf,4*i,t,out,p);
  for(let c=0;c<3;c++)out[p+c]*=gate[i]*amount
 }
 return out
}
const packed110=new WeakMap();
function predict110(buf,i,net,t,out,p){
 if(!packed110.has(net)){
  const [w,b,v,c,u,d]=net.map(x=>Float32Array.from(x.flat()));
  packed110.set(net,{w,b,v,c,u,d,h:b.slice(),g:c.slice()})
 }
 const {w,b,v,c,u,d,h,g}=packed110.get(net),n=b.length,route=buf[i+3];
 for(let j=0;j<n;j++)
  h[j]=b[j]+w[j]*buf[i]+w[n+j]*buf[i+1]+w[2*n+j]*buf[i+2]+w[3*n+j]*(2*t-1)+w[(4+route)*n+j];
 g.set(c);
 for(let a=0;a<n;a++)if(h[a]>0)
  for(let j=0;j<n;j++)g[j]+=h[a]*v[a*n+j];
 for(let j=0;j<3;j++){
  let y=d[j];
  for(let a=0;a<n;a++)if(g[a]>0)y+=g[a]*u[a*3+j];
  out[p+j]=Math.max(0,y)**2
 }
}
function render110(f,scene,wt,net,seed,t,key){
 if(key==="forward")return {y:f.forward,glow:new Float32Array(3*f.n)};
 const chart=chart110(f,scene),target=["teacher","linear","old"].includes(key);
 const group=target?"target":seed;
 if(!chart.bases.has(group)){
  const start=target?null:predict19(f,scene,wt,"all","M",seed,{});
  const state=target?prepare19(f,scene):prepareFinish19(f,scene);
  chart.bases.set(group,{start,state})
 }
 const {start,state}=chart.bases.get(group);
 const glow=new Float32Array(3*f.n);
 const branch=key==="student"?net.models[seed]:key==="three"?net.three[seed]:key==="ends"?net.ends[seed]:null;
 const addition=t===0||key==="frozen"||key==="old"?null:
  draw110(chart,branch,key==="linear"?1:t,t);
 const y=compose19(f,{...state,glow110:glow,addition110:addition},{},false,start).y;
 return {y,glow}
}
