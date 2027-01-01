// P1.8 · sunlit gouache. The order describes this teacher only.
const layers18 = {tone:"明暗分区",air:"冷暖环境色",surface:"材质表现",paint:"表面笔触",
                  gleam:"金色断笔",edge:"轮廓墨线",grade:"画面调色"};
const clamp18=x=>Math.max(0,Math.min(1,x));
function prepare18(f,scene){
 const {n,cam,index,depth,normal,slot}=f,w=cam.w;
 const id=new Int32Array(depth.length).fill(-1);
 for(let i=0;i<n;i++)id[index[i]]=i;
 const material=new Uint8Array(n),edge=new Float32Array(n),bevel=edge.slice(),pattern=edge.slice();
 const brush=edge.slice(),position=new Float32Array(n*3);
 for(let i=0;i<n;i++){
  const k=index[i],p=3*i,x=k%w,y=Math.floor(k/w),z=depth[k],m=slots[scene.id][slot[i]];
  material[i]=m;
  const u=(x-cam.ox)/cam.scale,v=(y-cam.oy)/cam.scale;
  const a=position[p]=cam.u[0]*u+cam.v[0]*v+cam.n[0]*z;
  const b=position[p+1]=cam.v[1]*v+cam.n[1]*z;
  const c=position[p+2]=cam.u[2]*u+cam.v[2]*v+cam.n[2]*z;
  const nx=normal[p],ny=normal[p+1],nz=normal[p+2];
  // Interior contours only. Cropping the viewport never draws a frame.
  let line=0,lit=0;
  for(const d of [-w,-1,w,1]){
   if(k+d<0||k+d>=depth.length||(d===1&&x===w-1)||(d===-1&&!x))continue;
   const j=id[k+d],dz=z-depth[k+d];
   if(m===0&&j>=0&&slots[scene.id][slot[j]]===0)continue;
   if(j<0||dz>.14)line=Math.max(line,.96);
   else if(dz>-.14){
    const bend=1-(nx*normal[3*j]+ny*normal[3*j+1]+nz*normal[3*j+2]);
    if(slot[i]!==slot[j])line=Math.max(line,.63);
    else line=Math.max(line,.33*step16(bend,.12,.72))
   }
   if(d===-w||d===-1)lit=Math.max(lit,line)
  }
  edge[i]=line;bevel[i]=lit;
  const h=f.routed[4*i+2],r=f.x[stride*i+3];
  const wave=m===0?noise2(a*1.8,c*9+a*1.9+.9*noise2(a,c*2)):0;
  const grain=m===5?noise2((a+c)*1.2,b*26+c*6+.45*noise2(a*3,c*2)):0;
  const fleck=f.marks[i];
  // Water ripples, fractured mineral, leaf clusters, lacquer, reflected horizon, timber.
  switch(m){
   case 0:pattern[i]=step16(wave,.44,.62)+.8*step16(wave,.61,.78);break;
   case 1:pattern[i]=.5*f.full[i*channels+17]+.5*(f.routed[4*i+3]-ny)+.22*fleck;break;
   case 2:pattern[i]=step16(fleck+1.2*ny,.45,1.34);break;
   case 3:pattern[i]=step16(h,.58,.82)+.35*(1-step16(r,.12,.35));break;
   case 4:pattern[i]=step16(Math.abs(2*r*ny-cam.n[1]+.14*fleck),.08,.16);break;
   case 5:pattern[i]=Math.tanh(grain*4);break
  }
  brush[i]=m===0?Math.tanh(wave*4):fleck
 }
 const light=lightTeacher(f,[0,0,0]),band=new Float32Array(n),heat=new Float32Array(n);
 for(let i=0;i<n;i++){
  const visible=step16(f.x[i*stride+1],.018,.19);
  band[i]=.68*light[4*i+1]+.32*step16(f.routed[4*i]*visible,.29,.45);
  heat[i]=clamp18(.35*visible+.68*band[i])
 }
 const ink=ink17(f,chart17(f,scene.sun.n),"gold","target",0,[0,0]);
 return {material,edge,bevel,pattern,brush,position,ink,light,band,heat}
}
function compose18(f,t,gain={},record=false){
 const keys=Object.keys(layers18),amount=keys.map(k=>gain[k]??1),mix=gain.mix??1;
 const y=new Float32Array(f.n*3),delta=record?keys.map(()=>new Float32Array(y.length)):null;
 const warm=[1.20,1.01,.68],cool=[.58,.48,1.16],sky=[.015,.021,.060],sun=[.051,.019,.003];
 const yellow=[1,.72,.24],blue=[.18,.53,.94],dark=[.009,.012,.052];
 const gold=R.styles.gold.layers;
 for(let i=0;i<f.n;i++){
  const k=i*stride,m=t.material[i],d=f.x[k+1],ao=f.x[k+5],ny=f.x[k+2];
  const visible=step16(d,.018,.19),rim=t.light[4*i+3];
  const band=t.band[i],heat=t.heat[i];
  const shade=(.51+.22*ao+.08*visible+.37*band-.19*t.light[4*i]);
  const bounce=(1-visible)*ao*(1-step16(f.x[k+3],.08,.52))*step16(f.x[k],-.72,.04);
  const mark=t.brush[i],q=t.pattern[i],edge=t.edge[i];
  for(let j=0;j<3;j++){
   const p=i*3+j,src=f.forward[p];
   let value=src;
   function apply(layer,target){
    const a=amount[layer],next=a===0?value:clamp18(value+a*(target-value));
    if(record)delta[layer][p]=next-value;
    value=next
   }
   apply(0,(src-.012)*shade+.012);
   const fill=(.19+.81*ao)*(.68+.32*ny)*(1-.87*heat);
   apply(1,value*(cool[j]+(warm[j]-cool[j])*heat)+sky[j]*fill+.14*blue[j]*bounce+
         sun[j]*band*(.32+.68*ao)+rim*yellow[j]*.10);
   let pigment=value;
   switch(m){
    case 0:pigment=value*(.19+.16*ao)+blue[j]*.026+q*(.07*blue[j]+.35*yellow[j]*heat);break;
    case 1:pigment=value*(.64+.39*q)+.023*q*blue[j]+.13*yellow[j]*band*step16(q,.18,.43);break;
    case 2:pigment=value*(.55+.34*q)+q*(.062*heat*yellow[j]+.009*blue[j]);break;
    case 3:pigment=value*.91+.068*q*(.35+.65*visible)*yellow[j];break;
    case 4:pigment=value*(1.02-.54*q)+(1-q)*(.062*yellow[j]+.06*blue[j])+
                   .034*blue[j]*step16(ny,0,.44)+.012*yellow[j]*visible;break;
    case 5:pigment=value*(.81+.15*q)+.016*q*yellow[j]*heat;break
   }
   apply(2,pigment);
   const bristle=step16(mark,.74,1.46);
   apply(3,value*(1+.135*mark)+(.008*mark+.055*bristle)*(heat*yellow[j]+(1-heat)*blue[j]));
   apply(4,value+.57*gold[0].color[j]*t.ink[2*i]+.82*gold[1].color[j]*t.ink[2*i+1]);
   const line=edge*(1-.20*heat);
   apply(5,value*(1-line)+dark[j]*line+.15*t.bevel[i]*heat*yellow[j]);
   y[p]=value
  }
  const p=i*3,grey=.2126*y[p]+.7152*y[p+1]+.0722*y[p+2];
  for(let j=0;j<3;j++){
   const v=y[p+j],s=v+.12*(v-grey);
   const graded=clamp18(s+.12*s*(1-s)*(2*s-1)+.20*dark[j]*(1-grey));
   const g=clamp18(v+amount[6]*(graded-v));
   if(record)delta[6][p+j]=g-v;
   y[p+j]=mix===1?g:f.forward[p+j]+mix*(g-f.forward[p+j])
  }
 }
 return {y,delta}
}
