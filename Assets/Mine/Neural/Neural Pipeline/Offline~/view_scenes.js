// Three original static, opaque test scenes. World Y is up, yaw 0 looks along -Z.
const TAU=Math.PI*2, rad=a=>a*Math.PI/180, add=(a,b)=>a.map((v,i)=>v+b[i]),
 mul=(a,s)=>a.map(v=>v*s), sub=(a,b)=>add(a,mul(b,-1)), dot=(a,b)=>a[0]*b[0]+a[1]*b[1]+a[2]*b[2],
 cross=(a,b)=>[a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0]],
 unit=a=>mul(a,1/(Math.hypot(...a)||1)), up=[0,1,0], east=[1,0,0], front=[0,0,1];
function buildScene(id){
 const faces=[], materials=[], colors=new Map();
 let seed=127+id;
 function random(){seed=(Math.imul(1664525,seed)+1013904223)>>>0;return seed/4294967296}
 const white=0xfff0d2,red=0xc3442a,iron=0x25394a,wood=0x925233,gold=0xe4aa55,
       rock=0x797c81,stone=0xadb1a6,green=0x769c5a,pine=0x24655b,sea=0x53aeb7;
 function tri(a,b,c,col,na,nb,nc){
  if(!colors.has(col)){colors.set(col,materials.length);materials.push([16,8,0].map(k=>(((col>>k)&255)/255)**2.2))}
  if(!na)na=nb=nc=unit(cross(sub(b,a),sub(c,a)));
  faces.push(...a,...b,...c,...na,...nb,...nc,colors.get(col))
 }
 function quad(a,b,c,d,col){tri(a,b,c,col);tri(c,d,a,col)}
 function box(p,x,y,z,col,angle=0){
  const u=[Math.cos(angle),0,-Math.sin(angle)],w=cross(u,up);
  const pts=Array.from({length:8},(_,i)=>add(p,add(mul(u,(i&1?.5:-.5)*x),add(mul(up,(i&2?.5:-.5)*y),mul(w,(i&4?.5:-.5)*z)))));
  for(const [a,b,c,d] of [[0,1,3,2],[4,6,7,5],[1,5,7,3],[0,2,6,4],[0,4,5,1],[2,3,7,6]])quad(pts[a],pts[b],pts[c],pts[d],col)
 }
 function rod(a,b,r,col,r2=r,n=12){
  const axis=sub(b,a), h=Math.hypot(...axis), l=unit(axis), u=unit(cross(Math.abs(l[1])>.92?east:up,l)), v=cross(l,u);
  const rim=i=>add(mul(u,Math.cos(TAU*i/n)),mul(v,Math.sin(TAU*i/n)));
  for(let i=0;i<n;i++){
   const s=rim(i),t=rim(i+1),p=add(a,mul(s,r)),q=add(a,mul(t,r)),z=add(b,mul(t,r2)),w=add(b,mul(s,r2));
   if(n>=12){
    const ns=unit(add(mul(s,h),mul(l,r-r2))), nt=unit(add(mul(t,h),mul(l,r-r2)));
    tri(p,q,z,col,ns,nt,nt);tri(z,w,p,col,nt,ns,ns)
   }else quad(p,q,z,w,col);
   tri(a,p,q,col);if(r2)tri(b,w,z,col)
  }
 }
 const cyl=(x,y,z,r,h,c,r2=r,n=24)=>rod([x,y,z],[x,y+h,z],r,c,r2,n);
 function ring(p,normal,r,t,col,n=32){
  const ax=unit(normal), u=unit(cross(Math.abs(ax[1])>.94?east:up,ax)),v=cross(ax,u);
  const at=i=>add(p,add(mul(u,Math.cos(TAU*i/n)*r),mul(v,Math.sin(TAU*i/n)*r)));
  for(let i=0;i<n;i++)rod(at(i),at(i+1),t,col,t,6)
 }
 function ball(p,r,col,n=10,smooth=true){
  const at=(i,j)=>{const t=TAU*i/(2*n),a=Math.PI*(j/n-.5);return [Math.cos(a)*Math.cos(t),Math.sin(a),Math.cos(a)*Math.sin(t)]};
  for(let i=0;i<2*n;i++)for(let j=0;j<n;j++){
   const vec=[at(i,j),at(i+1,j),at(i+1,j+1),at(i,j+1)],pts=vec.map(a=>add(p,a.map((q,k)=>q*r[k])));
   if(!smooth){quad(...pts,col);continue}
   const ns=vec.map(a=>unit(a.map((q,k)=>q/r[k])));
   for(const [a,b,c] of [[0,1,2],[2,3,0]])tri(pts[a],pts[b],pts[c],col,ns[a],ns[b],ns[c])
  }
 }
 function boulder(x,y,z,r){
  const n=6, lo=[],hi=[],col=[stone,rock,0x565d69,0x998e81][Math.floor(random()*4)];
  for(let i=0;i<n;i++){
   const t=i*TAU/n+random()*.36,a=Math.cos(t)*r,b=Math.sin(t)*r;
   lo.push([x+a,y-.25*r,z+b]);hi.push([x+.65*a,y+r*(.45+random()*.56),z+.68*b])
  }
  for(let i=0;i<n;i++){const j=(i+1)%n;quad(lo[i],lo[j],hi[j],hi[i],col);tri(hi[i],hi[j],[x,y+.89*r,z],col)}
 }
 function fir(x,y,z,h){
  cyl(x,y,z,h*.052,h*.69,wood,h*.03,7);
  for(let j=0;j<3;j++)cyl(x,y+h*(.16+j*.205),z,h*(.259-.047*j),h*.45,[0x1d5054,pine,0x44835c][j],0,9)
 }
 function water(){
  ball([0,-.32,0],[5.28,.32,4.1],sea,28);
  for(let i=0;i<105;i++){
   const t=random()*TAU,r=Math.sqrt(random())*.93;
   const x=4.95*r*Math.cos(t),z=3.94*r*Math.sin(t);
   box([x,-.31+.32*Math.sqrt(1-(x/5.28)**2-(z/4.1)**2),z],.08+random()*.34,.011,.035,0xe1f2eb)
  }
 }
 function cape(){
  water();
  const x=-1.18,z=-.68;
  for(let i=0;i<33;i++){
   const a=i*TAU/33, u=x+2.37*Math.cos(a), w=z+1.88*Math.sin(a);
   boulder(u,-.14,w,.61+random()*.6)
  }
  ball([x,.63,z],[2.86,1.18,2.25],0x869856,19);
  for(let i=0;i<12;i++){
   const a=i*.15;
   box([x+2.47*Math.cos(a),.73+i*.053,z+1.98*Math.sin(a)],.53,.54,.31,white,-a)
  }
  cyl(x,1.67,z,.9,.26,rock);cyl(x,1.9,z,.77,.26,iron);
  for(let j=0;j<4;j++)cyl(x,2.16+j*.66,z,.74-.07*j,.66,j%2?red:white,.67-.07*j,40);
  cyl(x,4.79,z,.53,.19,iron,.85);cyl(x,4.98,z,.88,.105,iron);
  cyl(x,5.085,z,.46,.73,0xffcb58,.46,24);
  for(let i=0;i<12;i++){
   const t=i*TAU/12;
   cyl(x+.83*Math.cos(t),5.05,z+.83*Math.sin(t),.021,.35,iron,.021,6);
   if(!(i%2))cyl(x+.46*Math.cos(t),5.08,z+.46*Math.sin(t),.042,.75,iron,.042,6)
  }
  ring([x,5.4,z],up,.83,.025,iron);
  cyl(x,5.81,z,.65,.1,iron);cyl(x,5.91,z,.68,.42,red,.08);cyl(x,6.33,z,.04,.42,gold);
  for(let j=0;j<3;j++)box([x,2.42+j*.71,z+.73-j*.07],.17,.28,.09,iron);
  const c=[.42,1.84,-.87];
  box(c,1.52,.97,1.12,white);box([.22,1.87,-.29],.32,.68,.04,wood);
  for(let i=0;i<2;i++)box([.70+i*.22,2,-.29],.14,.22,.05,iron);
  for(const s of [-1,1]){
   const ridge=[.42,2.84,-.87],end=add(ridge,[0,-.55,s*.68]);
   quad(add(ridge,[-.88,0,0]),add(ridge,[.88,0,0]),add(end,[.88,0,0]),add(end,[-.88,0,0]),red);
   tri([.42+s*.76,2.84,-.87],[.42+s*.76,2.30,-1.43],[.42+s*.76,2.30,-.31],white)
  }
  box([.94,2.66,-1.05],.22,.76,.22,rock);
  fir(-2.61,1.45,-.62,1.77);fir(-2.87,1.1,.02,1.27);fir(-2.02,1.32,-1.95,2);
  for(let j=0;j<9;j++)box([1.06+j*.24,.27,.69],.218,.11,.72,wood);
  for(const k of [.43,.94])box([2,.20,k],2.16,.13,.077,wood);
  for(const i of [1.22,2.87])for(const k of [.43,.94])cyl(i,-.18,k,.061,.68,wood);
  ball([2.54,.063,1.83],[.94,.28,.34],iron,9);
  box([2.51,.29,1.83],1.38,.11,.43,red);
  cyl(2.48,.29,1.83,.032,2.09,wood,.022,8);
  tri([2.54,2.28,1.83],[2.54,.53,1.83],[3.36,.53,1.83],white);
  tri([2.4,1.92,1.83],[2.4,.53,1.83],[1.71,.53,1.83],0xfbbf61);
  tri([2.48,2.38,1.83],[2.48,2.13,1.83],[2.04,2.28,1.83],red)
 }
 function garden(){
  water();
  for(const s of [-1,1]){
   ball([s*2.93,.17,-.32],[1.98,.72,2.91],green,14);
   for(let i=0;i<16;i++){
    const t=i*TAU/16;
    boulder(s*(2.96+1.72*Math.cos(t)),-.125,-.32+2.65*Math.sin(t),.38+random()*.48)
   }
  }
  const path=(j,s)=>[j*.225,1.37-.0068*j*j,.39+s*.68];
  for(let j=-10;j<10;j++){
   quad(path(j,-1),path(j,1),path(j+1,1),path(j+1,-1),j%2?wood:0xa46438);
   for(const s of [-1,1]){
    for(const [h,r] of [[-.09,.12],[.37,.034],[.65,.061]])
     rod(add(path(j,s),[0,h,0]),add(path(j+1,s),[0,h,0]),r,red,r,7)
   }
  }
  for(let j=-10;j<=10;j+=2)for(const s of [-1,1]){
   const a=path(j,s);rod(add(a,[0,-.16,0]),add(a,[0,.73,0]),.065,red,.06,8);
   ball(add(a,[0,.77,0]),[.084,.084,.084],gold,4)
  }
  for(let i=0;i<6;i++)fir(1.88+i*.37,.51,-1.23-(i%2)*.58,2.18+random()*2.12);
  fir(-3.61,.42,-1.39,2.44);fir(-1.9,.48,-2.12,3.05);
  const root=[-2.72,.63,-.38],fork=[-2.45,2.52,-.49];
  rod(root,fork,.29,wood,.18,8);
  for(let i=0;i<9;i++){
   const angle=i*2.4,r=.65+random()*.72;
   const tip=add(fork,[r*Math.cos(angle),.53+random()*1.46,r*Math.sin(angle)]);
   rod(fork,tip,.14,wood,.058,7);
   for(let j=0;j<4;j++){
    const p=add(tip,[(random()-.5)*.87,random()*.65,(random()-.5)*.87]);
    ball(p,[.71,.54,.65],[0xe68b96,0xfbc7bc,0xf9a698,0xe48184][j],4,false)
   }
  }
  function lamp(x,y,z){
   cyl(x,y,z,.29,.225,stone,.22,6);cyl(x,y+.21,z,.146,.69,stone,.14,6);
   cyl(x,y+.88,z,.37,.14,rock,.35,6);box([x,y+1.24,z],.38,.45,.38,0xffc160);
   for(const a of [-.19,.19])for(const b of [-.19,.19])box([x+a,y+1.24,z+b],.058,.5,.058,iron);
   cyl(x,y+1.47,z,.51,.31,rock,.11,6);ball([x,y+1.86,z],[.11,.14,.11],stone,5)
  }
  lamp(2.49,.68,1.54);lamp(-3.21,.54,1.93);
  for(let j=0;j<14;j++){
   const x=(random()-.5)*2.26,z=2.1+random()*1.52;
   cyl(x,-.13,z,.12+random()*.14,.09,pine,.21,9);
   if(j%4===0)for(let i=0;i<6;i++)ball([x+.09*Math.cos(i),.01,z+.09*Math.sin(i)],[.084,.097,.067],0xffc0a8,4)
  }
 }
 function observatory(){
  cyl(0,-.28,0,4.62,.32,wood,4.62,72);cyl(0,.04,0,4.73,.12,0x56382f,4.73,72);
  cyl(0,.16,0,4.54,.045,0x447376,4.54,72);
  for(const r of [3.86,4.27])ring([0,.215,0],up,r,.019,gold,72);
  for(let i=0;i<48;i++){
   const a=i*TAU/48;
   box([4.05*Math.sin(a),.219,4.05*Math.cos(a)],.022,.018,i%4?.12:.26,gold,a)
  }
  const mount=[.63,3.28,-.59];
  for(let i=0;i<3;i++){
   const a=TAU*i/3+.4,end=add(mount,[1.82*Math.sin(a),-3.05,1.82*Math.cos(a)]);
   rod(mount,end,.135,wood,.089,8);rod(add(mul(mount,.84),mul(end,.16)),mount,.18,gold,.16,8);
   rod(end,add(mul(mount,.105),mul(end,.895)),.11,iron,.11,8)
  }
  ring([.63,2.16,-.59],up,.66,.043,gold);
  cyl(.63,3.16,-.59,.35,.29,iron);cyl(.63,3.45,-.59,.265,.45,gold);
  const axis=unit([.88,.46,-.26]), at=t=>add([.63,3.98,-.59],mul(axis,t));
  for (const [a,b,r,c] of [[-2.4,-1.92,.2,iron],[-2,-.82,.29,gold],[-.96,1.83,.47,0x254960],[1.72,2.39,.58,gold],[2.36,2.42,.51,iron]])
   rod(at(a),at(b),r,c,r,36);
  for(const t of [-.96,-.74,.22,.38,1.53])rod(at(t),at(t+.095),.51,gold,.51,36);
  rod(at(2.422),at(2.43),.41,sea,.41,36);
  const center=[-2.36,1.94,.19];
  cyl(-2.36,.2,.19,.66,.25,wood,.5);cyl(-2.36,.45,.19,.24,.46,gold,.13);
  ball(center,[1.04,1.04,1.04],0x387990,24);
  ring(center,[1,.31,.29],1.27,.073,gold,48);
  for(const y of [-.64,-.32,0,.32,.64])ring(add(center,[0,y,0]),up,Math.sqrt(1.04**2-y*y),.013,gold);
  for(let i=0;i<5;i++)ring(center,[Math.sin(i*.628),0,Math.cos(i*.628)],1.044,.014,gold);
  ring(center,[-.43,1,.18],1.33,.06,gold);
  for(let j=0;j<3;j++){
   const y=.26+j*.355,a=(j-1)*.24;
   box([1.51,y+.14,2.17],2.13,.26,1.40,white,a);
   for(const h of [-.02,.301])box([1.51,y+h,2.17],2.23,.059,1.47,[red,iron,wood][j],a);
   box([1.51-1.048*Math.cos(a),y+.145,2.17+1.048*Math.sin(a)],.106,.33,1.45,[red,iron,wood][j],a)
  }
  cyl(1.63,1.30,2.09,.46,.14,gold,.46,36);
  cyl(1.63,1.44,2.09,.40,.024,white,.40,36);
  tri([1.47,1.474,1.81],[1.73,1.474,2.06],[1.54,1.474,2.13],red);
  tri([1.79,1.474,2.37],[1.73,1.474,2.06],[1.54,1.474,2.13],iron);
  cyl(-1.39,.21,2.44,.34,.43,iron,.32);cyl(-1.39,.64,2.44,.22,.12,gold);
  rod([-1.39,.66,2.44],[-.69,2.31,2.54],.043,wood,.06);
  rod([-.69,2.31,2.54],[-.61,2.51,2.55],.073,gold,.032)
 }
 [cape,garden,observatory][id]();
 return {faces:new Float32Array(faces),colors:materials,center:[0,[2.54,1.94,2.08][id],0],span:[8.35,7.75,8.26][id]}
}
if(typeof module!=="undefined")module.exports={buildScene};
