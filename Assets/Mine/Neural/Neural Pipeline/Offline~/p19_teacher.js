// P1.9. Material semantics are mesh metadata, independent of the active palette.
slots[3]=[0,0,1,1,1,1,2,2,2,2,2,2,2,3,5,3,4,4,4,3,4];
routes181[3]=[0,13,1,1,1,1,6,2,2,2,7,7,7,3,5,11,4,8,9,12,10];
const extra19=["localY","size","faceLight","envelopeLight","designLight","reflectionY","viewLight",
               "depthNear","depthFar","normalBend","brushU","brushV","noiseCoarse","noiseFine"];
const geometry19=new WeakMap();
function frames19(scene){
 // A capped shaft's third and fourth triangles start on its two axis endpoints.
 // Check the shared rim indices to avoid assigning this frame to boxes or spheres.
 const mesh=scene.faces,frames=[null];
 for(const [begin,end] of scene.ranges){
  const o=begin*19;
  const matches=(i,j)=>mesh[o+i]===mesh[o+j]&&mesh[o+i+1]===mesh[o+j+1]&&mesh[o+i+2]===mesh[o+j+2];
  let frame=null;
  if(end-begin>=12&&matches(0,41)&&matches(3,44)&&matches(6,63)){
   const a=Array.from(mesh.subarray(o+38,o+41)),b=Array.from(mesh.subarray(o+57,o+60));
   const u=unit(sub(b,a)),v=unit(cross(u,Math.abs(u[1])>.92?east:up));
   frame={u,v:cross(v,u)}
  }
  frames.push(frame)
 }
 return frames
}
function surface19(f,scene){
 if(geometry19.has(f))return geometry19.get(f);
 const {n,cam,depth,index,normal,full}=f,w=cam.w,L=scene.sun.n;
 const map=new Int32Array(depth.length).fill(-1);
 for(let i=0;i<n;i++)map[index[i]]=i;
 const position=new Float32Array(3*n),extra=new Float32Array(extra19.length*n);
 const material=new Uint8Array(n),kind=new Uint8Array(n);
 const edge=new Float32Array(n),bevel=edge.slice();
 const frames=frames19(scene),viewLight=dot(cam.n,L);
 if(routes181[scene.id].length!==scene.colors.length)throw Error("P1.9 mesh slot mismatch");
 for(let i=0;i<n;i++){
  const k=index[i],x=k%w,y=Math.floor(k/w),z=depth[k],p=3*i;
  const r=(x-cam.ox)/cam.scale,s=(y-cam.oy)/cam.scale;
  const a=position[p]=cam.u[0]*r+cam.v[0]*s+cam.n[0]*z;
  const b=position[p+1]=cam.v[1]*s+cam.n[1]*z;
  const c=position[p+2]=cam.u[2]*r+cam.v[2]*s+cam.n[2]*z;
  const group=material[i]=slots[scene.id][f.slot[i]];
  kind[i]=routes181[scene.id][f.slot[i]];
  const obj=scene.objects[f.ids[i]],o=obj.center,span=obj.span;
  const dx=a-o[0],dy=b-o[1],dz=c-o[2],sx=dx/span[0],sy=dy/span[1],sz=dz/span[2];
  const nx=normal[p],ny=normal[p+1],nz=normal[p+2];
  const env=(L[0]*sx+L[1]*sy+L[2]*sz)/(Math.hypot(sx,sy,sz)||1);
  let u=Math.abs(nx)>Math.abs(nz)?dz:dx,v=dy;
  if(group===0||Math.abs(ny)>.82){u=dx;v=dz}
  if(group===4&&frames[f.ids[i]]){
   const axis=frames[f.ids[i]];
   u=axis.u[0]*dx+axis.u[1]*dy+axis.u[2]*dz;
   v=axis.v[0]*dx+axis.v[1]*dy+axis.v[2]*dz
  }
  let bend=0,line=0,gilt=0;
  for(let j=0;j<4;j++){
   if((j===0&&!y)||(j===1&&!x)||(j===2&&y===cam.h-1)||(j===3&&x===w-1))continue;
   const adj=k+(j===0?-w:j===1?-1:j===2?w:1),q=map[adj],jump=z-depth[adj];
   if(group===0&&q>=0&&slots[scene.id][f.slot[q]]===0)continue;
   let value=0;
   if(q<0||jump>.14)value=.96;
   else if(jump>-.14){
    const angle=1-nx*normal[3*q]-ny*normal[3*q+1]-nz*normal[3*q+2];
    bend=Math.max(bend,angle);
    value=f.slot[i]===f.slot[q]?.33*step16(angle,.12,.72):.63
   }
   line=Math.max(line,value);if(j<2)gilt=Math.max(gilt,value)
  }
  edge[i]=line;bevel[i]=gilt;
  const j=i*channels;
  extra.set([2*sy,full[j+16],full[j+18],env,f.routed[4*i],2*f.x[i*stride+3]*ny-cam.n[1],
    viewLight,full[j+14],full[j+15],bend*.5,u,v,noise2(u,v),noise2(u*1.63,v*7.7)],i*extra19.length)
 }
 const surface={extra,material,position,kind,edge,bevel};
 geometry19.set(f,surface);
 return surface
}
function features19(f,scene){return surface19(f,scene).extra}

// The student can build these four finishing passes from the live mesh without
// evaluating a teacher image or predicting any of its first three corrections.
function prepareFinish19(f,scene){
 const {extra,material,position,kind,edge,bevel}=surface19(f,scene);
 const brush=new Float32Array(f.n),rim=brush.slice(),accent=brush.slice();
 const shine=brush.slice(),lit=brush.slice();
 const ink=ink17(f,chart17(f,scene.sun.n),"gold","target",0,[0,0]);
 const L=scene.sun.n,back=step16(-dot(L,f.cam.n),.08,.55);
 for(let i=0;i<f.n;i++){
  const k=i*stride,j=i*extra19.length,m=kind[i];
  const u=extra[j+10],v=extra[j+11],d=f.x[k+1],nv=f.x[k+3],ao=f.x[k+5];
  const localY=extra[j],r=extra[j+5];
  const outer=step16(edge[i],.74,.95),toward=step16(f.x[k]+nv*back,-.01,.57);
  const rimWeight=m===0||m===13?0:m===4||m===8?.18:1;
  rim[i]=back*ao*rimWeight*Math.max(.45*outer*toward,step16(d,.018,.28)*(1-step16(nv,.10,.45)));
  lit[i]=.26*step16(d,.018,.16)+.74*step16(d,.32,.55);
  let mark=0,spark=.08;
  switch(m){
   case 0:{
    // Local elliptical coordinates from the actual water mesh, independent of world origin.
    const span=scene.objects[f.ids[i]].span;
    const a=2*u/span[0],c=2*v/span[2],angle=Math.atan2(c,a);
    const radius=Math.hypot(a,c)*span[0]*.5;
    const ripple=radius+.12*noise2(.74*u,.93*v)+.032*Math.sin(angle*5);
    const across=3.3*u+v,flow=.5+.5*Math.sin(angle*3.3+.8);
    const wave=noise2(across*.63,ripple*6.8);
    const glint=step16(wave,.32,.57)*(.18+.82*step16(noise2(.92*u,.75*v),-.29,.20));
    const facing=(a*L[0]+c*L[2])/(Math.hypot(a,c)||1);
    mark=.45*Math.tanh(3*wave)+2.8*glint+.38*flow*noise2(u*1.3,ripple*4);
    lit[i]*=.32+.77*step16(facing,-.64,.65);break
   }
   case 13:break;
   case 1:
    mark=stroke181(v*2.3,u*9-4.7*v)*.36+
        1.37*wedge181(1.36*v+.37,3.9*u-2.8*v+.16)*step16(localY,-.32,.53);
    break;
   case 6:{
    const obj=scene.objects[f.ids[i]],a=position[3*i]-obj.center[0],b=position[3*i+1]-obj.center[1],c=position[3*i+2]-obj.center[2];
    mark=.65*stroke181(1.28*a-.55*c,6.8*c-3.4*b+2.5*a+.45*noise2(a,c))+
       1.86*wedge181(.83*a-.32*c,2.48*c-2*b+1.18*a);break
   }
   case 7:
    mark=stroke181(2.3*u,6*v-4*u)*.34+1.32*wedge181(2*u+v,3*v-2.4*u);break;
   case 2:mark=stroke181(v*1.1,u*9-1.8*v)+.82*wedge181(v*1.4,u*5.4-v*1.3);break;
   case 8:
    spark=.77;mark=.7*stroke181(1.9*u,8.5*v)+.47*wedge181(2.5*u,7.2*v);
    shine[i]=(.65*step16(f.x[k+4],.18,.55)+.21*step16(r,.26,.78))*step16(d,.018,.15);break;
   case 9:
    mark=.45*stroke181(u*1.15,v*14)+1.6*wedge181(.74*u+.4,v*7.3);
    lit[i]*=.37+.63*step16(r,.08,.46);spark=0;break;
   case 4:spark=.06;break;
   case 10:spark=0;break;
   case 5:mark=.55*stroke181(2*v,u*12-1.6*v);break;
   case 11:spark=.41;break;
   case 12:mark=.55*stroke181(1.3*u,8*v+1.2*u);spark=0;break;
   default:mark=.78*stroke181(u*1.4,6*v-4.5*u)
  }
  brush[i]=mark;accent[i]=spark
 }
 return {material,position,kind,edge,bevel,ink,brush,accent,rim,shine,lit}
}
function prepare19(f,scene){
 const t=prepareFinish19(f,scene),extra=features19(f,scene);
 const plane=new Float32Array(f.n),reflection=plane.slice(),band=plane.slice(),heat=plane.slice();
 for(let i=0;i<f.n;i++){
  const k=i*stride,j=i*extra19.length,m=t.kind[i],d=f.x[k+1],ny=f.x[k+2],h=f.x[k+4];
  const vis=step16(d,.012,.14),localY=extra[j],r=extra[j+5];
  let face=1,reflect=0,shape=.75*d+.25*extra[j+4]*vis;
  switch(m){
   case 0:case 13:face=.73+.27*f.x[k+5];break;
   case 1:{
    const cap=step16(ny+.17*localY,.52,.82);
    face=.13+.23*step16(localY,-.55,.9)+.67*cap+.22*step16(d,.57,.84);
    shape*=.51+.49*cap;
    reflect=step16(localY,.43,.91)*step16(ny,.09,.67)*step16(d,.04,.55);break
   }
   case 6:face=.40+.26*step16(shape,.40,.77);break;
   case 7:{
    const crown=extra[j+3];
    shape=vis*(.36*d+.64*Math.max(0,crown));
    face=(.73+.19*step16(crown,.06,.38))*(.84+.22*step16(crown,.51,.58));break
   }
   case 2:face=.31+.71*step16(localY,-.92,.58);break;
   case 8:reflect=step16(h,.18,.54)*vis+.34*step16(r,.22,.69);break;
   case 9:reflect=.66*step16(r,-.24,.46)+.34*step16(h,.22,.72)*vis;break;
   case 4:reflect=step16(r,.04,.72);break;
   case 11:
    face=.8+.23*step16(ny,-.04,.52);reflect=step16(ny,.16,.58)*vis;break;
   case 12:face=.64;break;
   case 3:face=.85+.15*step16(ny,.04,.8);reflect=.3*step16(h,.55,.85)*vis;break
  }
  plane[i]=face;reflection[i]=reflect;
  band[i]=step16(shape,.30,.54);
  heat[i]=clamp18(.29*vis+.71*band[i])
 }
 return {...t,plane,reflection,band,heat}
}
function compose19(f,t,gain={},record=false,start=null){
 const amount=Object.keys(layers181).map(k=>gain[k]??1),mix=gain.mix??1;
 const y=new Float32Array(f.n*3),delta=record?amount.map(()=>new Float32Array(y.length)):null;
 if(start&&start.length!==y.length)throw Error("Mismatched student frame");
 const warm=[1.17,.97,.71],cool=[.68,.65,1.06],sky=[.012,.016,.035];
 const gold=[1,.62,.17],cream=[1,.86,.46],steel=[.18,.34,.60],dark=[.005,.006,.021];
 const water=[.02,.46,.71],rose=[1,.27,.23];
 const surfaceInk=[.61,.082,.15,.086,.012,.038,.26,.065,.033,.024,0,.042,.046,.01];
 const seaTint=[.19,.27,.32],leafTint=[.64,.82,1.25],tubeTint=[.39,.57,.91],tableTint=[.68,.91,1.12];
 const stoneTint=[.95,.9,1.1],rockBlue=[.01,.007,.025];
 for(let i=0;i<f.n;i++){
  const k=i*stride,m=t.kind[i],ao=f.x[k+5],d=f.x[k+1],ny=f.x[k+2],mark=t.brush[i];
  const bristle=step16(mark,.70,1.67),lit=t.lit[i];
  for(let j=0;j<3;j++){
   const p=i*3+j,src=f.forward[p];
   let value=start?clamp18(start[p]):src;
   function apply(layer,target){
    const a=amount[layer],next=a===0?value:clamp18(value+a*(target-value));
    if(record)delta[layer][p]=next-value;
    value=next
   }
   if(!start){
    const key=t.band[i],heat=t.heat[i],plane=t.plane[i],r=t.reflection[i];
    const shade=plane*(.51+.24*ao+.40*key+.09*d);
    apply(0,(src-.016)*shade+.009);
    const fill=(.24+.76*ao)*(.8+.2*ny)*(1-heat);
    apply(1,value*(cool[j]*(1-heat)+warm[j]*heat)+sky[j]*fill+.025*gold[j]*key*plane);
    let pigment=value;
    switch(m){
     case 0:pigment=value*seaTint[j]+water[j]*(.008+.063*ao)*(.28+.72*heat)+.012*heat;break;
     case 13:pigment=value*.21+.068*cream[j]*heat+.061*water[j];break;
     case 1:pigment=value*(.73+.2*key)*stoneTint[j]+.17*gold[j]*r+rockBlue[j]*(1-key);break;
     case 2:pigment=value*leafTint[j]+.022*gold[j]*key+.018*steel[j]+.038*steel[j]*plane*ao+.064*key*gold[j]*plane;break;
     case 3:pigment=value*(.77-.24*step16(ny,.3,.9))+.045*r*cream[j];break;
     case 4:pigment=value*.52+.021*r*steel[j];break;
     case 5:pigment=value*.91+.079*key*cream[j]*step16(ny,.61,.89);break;
     case 6:pigment=value*.87+.028*cream[j]*key;break;
     case 7:pigment=value*.93+rose[j]*(.045+.08*key);break;
     case 8:pigment=value*.63+(.019+.095*r)*gold[j];break;
     case 9:pigment=value*tubeTint[j]+(.008+.076*r)*steel[j];break;
     case 10:pigment=value+(.026+.31*heat)*gold[j];break;
     case 11:pigment=value*.79+.108*r*gold[j]+.018*cream[j]*step16(ny,.05,.48);break;
     case 12:pigment=value*tableTint[j];break
    }
    apply(2,pigment)
   }
   apply(3,value*(1+mark*(.073+.153*lit))+surfaceInk[m]*bristle*(m===9?steel[j]:m===0?gold[j]:cream[j])*lit);
   const spec=t.accent[i]*(.32*gold[j]*t.ink[2*i]+.42*cream[j]*t.ink[2*i+1]);
   apply(4,value+spec+.09*t.shine[i]*t.shine[i]*cream[j]);
   const line=t.edge[i]*(m===7?.14:m===8||m===11?.37:m===1?.46:.61);
   apply(5,value*(1-line)+dark[j]*line+t.bevel[i]*lit*cream[j]*(m===8||m===11?.11:.024)+.77*t.rim[i]*gold[j]);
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
