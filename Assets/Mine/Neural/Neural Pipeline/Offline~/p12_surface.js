// Indices are the mesh material slots in buildScene, not palette lookups.
// water, mineral, foliage, painted surface, hardware, timber
const slots=[[0,0,1,1,1,1,2,3,4,3,4,4,5,2,2,2,3],
 [0,0,2,1,1,1,1,5,3,5,4,2,2,2,2,2,2,2,4,4,2],
 [5,5,3,4,4,4,4,3,3,3]];
const stride=14;
function makeScene(id){
 const scene=buildScene(id);
 scene.id=id;
 if(slots[id].length!==scene.colors.length)throw Error("Mesh slots changed");
 // Visibility from fixed local directions. Shared by all cameras and lights.
 scene.sky=Array.from({length:10},(_,i)=>{
  const c=camera(scene,i*137.508,Math.asin((i+.5)/10)*180/Math.PI,512,512,15);
  c.z=raster(scene,c,true).z;return c
 });
 return scene
}
function visibility(sky,a,b,c,nx,ny,nz){
 let total=.06,sum=.06;
 for(const d of sky){
  const k=nx*d.n[0]+ny*d.n[1]+nz*d.n[2];
  if(k<=0)continue;
  const x=Math.round(d.ox+(d.u[0]*a+d.u[2]*c)*d.scale);
  const y=Math.round(d.oy+(d.v[0]*a+d.v[1]*b+d.v[2]*c)*d.scale);
  const delta=d.z[y*d.w+x]-(d.n[0]*a+d.n[1]*b+d.n[2]*c);
  sum+=k*(delta>.04/k?Math.min(1,delta*.48):1);total+=k
 }
 return sum/total
}
// Deterministic broken, slanted paint marks in the rigid local frame.
function rand2(i,j){
 let h=Math.imul(i,1597334677)^Math.imul(j,3812015801);
 h=Math.imul(h^(h>>>16),2246822519);h=Math.imul(h^(h>>>13),3266489917);
 return ((h^(h>>>16))>>>0)/2147483648-1
}
function noise2(u,v){
 const i=Math.floor(u),j=Math.floor(v),x=u-i,y=v-j;
 return (1-y)*((1-x)*rand2(i,j)+x*rand2(i+1,j))+y*((1-x)*rand2(i,j+1)+x*rand2(i+1,j+1))
}
function daub(x,y){
 const s=1.65*x+.76*y,t=6.8*y-3.2*x+noise2(1.26*x,1.4*y)*.55;
 const bank=noise2(s,t),cut=noise2(s*1.7,t*2.1);
 const edge=Math.abs(cut+.24*bank);
 const tip=Math.max(0,Math.min(1,(bank+.14)*2.6));
 const dash=tip*Math.max(0,Math.min(1,(.16*tip-edge)*25));
 return Math.tanh(6*bank)*.68+.38*Math.tanh(8*cut)+dash*2.1-.12
}
function mark(a,b,c,nx,ny,nz){
 const u=nx**6,v=ny**6,w=nz**6;
 return (u*daub(c,b)+v*daub(a,c)+w*daub(a,b))/(u+v+w||1)
}
function surface(scene,pose,w,h){
 const {cam,raw,rgb,mat,normals}=setup(scene,pose,w,h),l=scene.sun.n;
 const half=unit(add(cam.n,l)),depth=new Float32Array(w*h);
 let n=0;
 for(let k=0;k<depth.length;k++)if((depth[k]=raw[4*k])>-90)n++;
 const index=new Uint32Array(n),x=new Float32Array(n*stride),marks=new Float32Array(n);
 const base=new Float32Array(n*3),forward=new Float32Array(n*3),slot=new Uint8Array(n);
 for(let k=0,i=0;k<w*h;k++){
  const z=depth[k];if(z< -90)continue;
  const u=(k%w-cam.ox)/cam.scale,v=(Math.floor(k/w)-cam.oy)/cam.scale;
  const a=cam.u[0]*u+cam.v[0]*v+cam.n[0]*z,b=cam.v[1]*v+cam.n[1]*z,c=cam.u[2]*u+cam.v[2]*v+cam.n[2]*z;
  let nx=normals[3*k],ny=normals[3*k+1],nz=normals[3*k+2];
  const nv=nx*cam.n[0]+ny*cam.n[1]+nz*cam.n[2],len=(nv<0?-1:1)/(Math.sqrt(nx*nx+ny*ny+nz*nz)||1);
  nx*=len;ny*=len;nz*=len;
  const p=i*stride,mu=nx*l[0]+ny*l[1]+nz*l[2],direct=Math.max(0,raw[4*k+1]);
  x[p]=mu;x[p+1]=direct;x[p+2]=ny;
  x[p+3]=Math.min(1,nv*len);x[p+4]=Math.max(0,nx*half[0]+ny*half[1]+nz*half[2])**6;
  x[p+5]=visibility(scene.sky,a,b,c,nx,ny,nz);
  x[p+6]=Math.max(0,mu-direct);
  x[p+7]=nx*l[2]-nz*l[0];
  x[p+8+slots[scene.id][mat[k]]]=1;
  marks[i]=mark(a,b,c,nx,ny,nz);
  index[i]=k;slot[i]=mat[k];
  for(let j=0;j<3;j++){
   base[i*3+j]=scene.colors[mat[k]][j];forward[i*3+j]=rgb[k*3+j]
  }
  i++
 }
 return {n,index,x,marks,base,forward,depth,slot,cam}
}
