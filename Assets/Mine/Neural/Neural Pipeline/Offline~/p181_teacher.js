// P1.8.1. An authored partition of the existing mesh slots, kept out of the base assets.
// 0–5 inherit the six P1.2 material classes. Additional labels are specific to this style.
const labels181=["水面","石材","针叶","涂装","深色五金","木材","草坡","花冠","黄铜","蓝钢","灯芯","桥栏","台面","水花"];
const routes181=[
 [0,13,1,1,1,1,6,3,4,3,10,8,5,2,2,2,3],
 [0,13,6,1,1,1,1,5,11,5,8,2,2,2,7,7,7,7,10,4,7],
 [5,5,12,8,4,9,4,3,3,3]
];
const layers181={tone:"大明暗",air:"冷暖与填色",surface:"材质响应",paint:"定向笔触",
                 gleam:"选择性高光",edge:"收边",grade:"调色"};
function stroke181(u,v){
 // Long, broken wedges, concentrated in clusters. No dependence on camera or light.
 const a=noise2(u*.94,v*.34),b=noise2(u*1.45,v+.64*a);
 return .34*Math.tanh(a*4)+.65*Math.tanh(8*b)+
   1.36*step16(b+.16*a,.22,.42)*step16(a,-.29,.19)
}
// Two staggered rows of tapered strokes. u runs along the brush, v across it.
function wedge181(u,v){
 let paint=0;
 for(let j=0;j<2;j++){
  const x=u+.51*j,y=v+.5*j,i=Math.floor(x),k=Math.floor(y);
  const seed=rand2(i+71*j,k),t=x-i;
  const radius=(.31+.10*seed)*(1-Math.abs(t*2-1));
  const across=y-k-.5+.26*seed+(t-.5)*.31*rand2(k,i);
  const opacity=step16(radius-Math.abs(across),-.06,.09);
  paint+=opacity*step16(rand2(i,k+22),-.04,.52)
 }
 return paint
}
function prepare181(f,scene,coarse=false,base=prepare18(f,scene)){
 const {n,cam,normal,full}=f,{material,position}=base;
 const kind=new Uint8Array(n),brush=new Float32Array(n),plane=brush.slice(),reflection=brush.slice();
 const band=brush.slice(),heat=brush.slice(),accent=brush.slice();
 const L=scene.sun.n,back=step16(-dot(L,cam.n),.08,.55);
 const rim=new Float32Array(n);
 if(routes181[scene.id].length!==scene.colors.length)throw Error("Unmapped slots");
 for(let i=0;i<n;i++){
  const k=i*stride,p=3*i,a=position[p],b=position[p+1],c=position[p+2];
  const m=kind[i]=coarse?material[i]:routes181[scene.id][f.slot[i]];
  const nx=normal[p],ny=normal[p+1],nz=normal[p+2],nv=f.x[k+3],d=f.x[k+1];
  const vis=step16(d,.012,.14),ao=f.x[k+5],localY=full[i*channels+17];
  const r=2*nv*ny-cam.n[1],h=f.x[k+4];
  let face=1,mark=0,reflect=0,spark=.08,shape=.75*d+.25*f.routed[4*i]*vis;
  const wall=Math.abs(nx)>Math.abs(nz)?c:a;
  const outer=step16(base.edge[i],.74,.95);
  const toward=step16(nx*L[0]+ny*L[1]+nz*L[2]+nv*back,-.01,.57);
  const rimWeight=m===0||m===13?0:m===4||m===8?.18:1;
  rim[i]=back*ao*rimWeight*Math.max(.53*outer*toward,step16(d,.018,.28)*(1-step16(nv,.10,.45)));
  switch(m){
   case 0:case 13:{
    // Brush follows the elliptical shoreline.
    const radius=Math.sqrt(a*a+1.66*c*c);
    const u=Math.atan2(c*1.29,a);
    const wave=noise2(2*a+.8*c,radius*10+.42*Math.sin(u*5));
    mark=.57*Math.tanh(3*wave)+2.15*step16(wave,.39,.61);
    face=.73+.27*ao;break
   }
   case 1:{
    // Steep rock faces are grouped into a single shadow mass, including sun-facing walls.
    const cap=step16(ny+.17*localY,.53,.86);
    face=.16+.24*step16(localY,-.4,.9)+.66*cap+.24*step16(d,.44,.88);
    shape*=.58+.42*cap;
    mark=stroke181(b*2.3,wall*9-4.7*b)*(.54+.12*cap)+
      1.3*wedge181(1.36*b,3.9*wall-2.8*b)*step16(localY,-.4,.6);
    reflect=step16(localY,.43,.90)*step16(ny,.09,.67)*step16(d,.04,.55);break
   }
   case 6:
    face=.40+.25*step16(shape,.40,.77);
    mark=.62*stroke181(1.28*a-.55*c,6.8*c-3.4*b+2.5*a+.45*noise2(a,c))+
      1.75*wedge181(.83*a-.32*c,2.48*c-2*b+1.18*a);
    break;
   case 7:{
    const obj=scene.objects[f.ids[i]],o=obj.center,s=obj.span;
    const x=(a-o[0])/s[0],y=(b-o[1])/s[1],z=(c-o[2])/s[2];
    const crown=(L[0]*x+L[1]*y+L[2]*z)/(Math.hypot(x,y,z)||1);
    shape=vis*(.36*d+.64*Math.max(0,crown));
    face=.73+.19*step16(crown,.06,.38);
    mark=stroke181(2.3*wall,6*b-4*wall)*.37+1.28*wedge181(2*wall+b,3*b-2.4*wall);
    face*=.84+.22*step16(crown,.51,.58);break
   }
   case 2:
    face=.39+.52*step16(localY,-.9,.56);
    mark=stroke181(b*1.1,wall*9-1.8*b);break;
   case 8:
    reflect=step16(h,.18,.54)*vis+.34*step16(r,.22,.69);
    spark=.86;mark=.67*stroke181(1.8*wall,9*(b-.523*a));break;
   case 9:
    reflect=.66*step16(r,-.24,.46)+.34*step16(h,.22,.72)*vis;
    mark=.33*stroke181(a*1.15,(b-.523*a)*14)+
      1.52*wedge181(.74*a,(b-.523*a)*7.3)*step16(r,.12,.51);spark=0;break;
   case 4:reflect=step16(r,.04,.72);spark=.06;break;
   case 10:spark=0;break;
   case 5:mark=.55*stroke181(2*b,wall*12-1.6*b);break;
   case 11:
    face=.8+.23*step16(ny,-.04,.52);spark=.41;
    reflect=step16(ny,.16,.58)*vis;break;
   case 12:
    face=.64;mark=.55*stroke181(1.3*a,8*c+1.2*a);spark=0;break;
   default:
    face=.85+.15*step16(ny,.04,.8);
    mark=.78*stroke181(wall*1.4,6*b-4.5*wall);
    reflect=.3*step16(h,.55,.85)*vis
  }
  const key=step16(shape,.30,.54);
  band[i]=key;
  heat[i]=clamp18(.29*vis+.71*key);
  plane[i]=face;brush[i]=mark;reflection[i]=reflect;accent[i]=spark
 }
 const {edge,bevel,ink,light}=base;
 return {material,position,edge,bevel,ink,light,kind,rim,brush,plane,reflection,band,heat,accent}
}
function compose181(f,t,gain={},record=false){
 const keys=Object.keys(layers181),amount=keys.map(k=>gain[k]??1),mix=gain.mix??1;
 const y=new Float32Array(f.n*3),delta=record?keys.map(()=>new Float32Array(y.length)):null;
 const warm=[1.17,.97,.71],cool=[.68,.65,1.06],sky=[.012,.016,.035];
 const gold=[1,.62,.17],cream=[1,.86,.46],steel=[.18,.34,.60],dark=[.005,.006,.021];
 const water=[.02,.46,.71],rose=[1,.27,.23];
 const surfaceInk=[.45,.076,.136,.086,.012,.038,.31,.065,.025,.022,0,.042,.046,.01];
 const seaTint=[.19,.27,.32],leafTint=[.64,.82,1.25],tubeTint=[.39,.57,.91],tableTint=[.68,.91,1.12];
 for(let i=0;i<f.n;i++){
  const k=i*stride,m=t.kind[i],ao=f.x[k+5],d=f.x[k+1],ny=f.x[k+2];
  const key=t.band[i],heat=t.heat[i],plane=t.plane[i],r=t.reflection[i],mark=t.brush[i];
  const shade=plane*(.51+.24*ao+.40*key+.09*d);
  const bristle=step16(mark,.70,1.67),shadow=1-heat;
  for(let j=0;j<3;j++){
   const p=i*3+j,src=f.forward[p];
   let value=src;
   function apply(layer,target){
    const a=amount[layer],next=a===0?value:clamp18(value+a*(target-value));
    if(record)delta[layer][p]=next-value;
    value=next
   }
   apply(0,(src-.016)*shade+.009);
   const fill=(.24+.76*ao)*(.8+.2*ny)*shadow;
   apply(1,value*(cool[j]*shadow+warm[j]*heat)+sky[j]*fill+.025*gold[j]*key*plane);
   let pigment=value;
   switch(m){
    case 0:pigment=value*seaTint[j]+water[j]*(.008+.063*ao)*(.28+.72*heat)+.012*heat;break;
    case 13:pigment=value*.23+.078*cream[j]*heat+.06*water[j];break;
    case 1:pigment=value*(.73+.2*key)+.17*gold[j]*r+.010*steel[j];break;
    case 2:pigment=value*leafTint[j]+.022*gold[j]*key+.022*steel[j];break;
    case 3:pigment=value*(.77-.24*step16(ny,.3,.9))+.045*r*cream[j];break;
    case 4:pigment=value*.52+.021*r*steel[j];break;
    case 5:pigment=value*.91+.079*key*cream[j]*step16(ny,.61,.89);break;
    case 6:pigment=value*.87+.028*cream[j]*key;break;
    case 7:pigment=value*.93+rose[j]*(.045+.08*key);break;
    case 8:pigment=value*.64+(.019+.105*r)*gold[j];break;
    case 9:pigment=value*tubeTint[j]+(.008+.075*r)*steel[j];break;
    case 10:pigment=value+(.026+.31*heat)*gold[j];break;
    case 11:pigment=value*.88+.115*r*gold[j]+.025*cream[j]*step16(ny,.05,.48);break;
    case 12:pigment=value*tableTint[j];break
   }
   apply(2,pigment);
   const strokeLight=surfaceInk[m]*(m===6?.84:1);
   apply(3,value*(1+mark*(.073+.153*heat))+strokeLight*bristle*(m===9?steel[j]:cream[j])*heat);
   const spec=t.accent[i]*(.32*gold[j]*t.ink[2*i]+.42*cream[j]*t.ink[2*i+1]);
   apply(4,value+spec+(m===8?.085*r*r*cream[j]:0));
   const line=t.edge[i]*(m===7?.14:m===8||m===11?.37:m===1?.46:.61);
   apply(5,value*(1-line)+dark[j]*line+t.bevel[i]*heat*cream[j]*(m===8||m===11?.11:.024)+.77*t.rim[i]*gold[j]);
   y[p]=value
  }
  const p=i*3,grey=.2126*y[p]+.7152*y[p+1]+.0722*y[p+2];
  for(let j=0;j<3;j++){
   const v=y[p+j],s=v+.105*(v-grey);
   const graded=clamp18(s+.16*s*(1-s)*(2*s-1)+.24*dark[j]*(1-grey));
   const g=clamp18(v+amount[6]*(graded-v));
   if(record)delta[6][p+j]=g-v;
   y[p+j]=mix===1?g:f.forward[p+j]+mix*(g-f.forward[p+j])
  }
 }
 return {y,delta}
}
