// P1.3: stable primitive ranges are emitted before rasterization.
// 0 sheet, 1 block, 2 rounded volume, 3 faceted mass, 4 shaft, 5 fine trim.
const routes=["薄面","硬面","圆体","块面","柱体","细构件"];
const routeMix=[.06,.18,.52,.68,.34,.12];
const channels=30;
function buildGeometry(id){
 const scene=makeScene(id),f=scene.faces,faces=f.length/19;
 const owner=new Uint32Array(faces);
 const objects=[null];
 function register(begin,end,kind){
  const lo=[Infinity,Infinity,Infinity],hi=[-Infinity,-Infinity,-Infinity];
  for(let t=begin;t<end;t++)for(let j=0;j<9;j++){
   const x=f[t*19+j],k=j%3;
   lo[k]=Math.min(lo[k],x);hi[k]=Math.max(hi[k],x)
  }
  const span=sub(hi,lo),size=Math.max(...span);
  owner.fill(objects.length,begin,end);
  objects.push({center:mul(add(lo,hi),.5),span:span.map(v=>Math.max(.025,v)),size,role:kind})
 }
 for(const entry of scene.ranges)register(...entry);
 for(let t=0;t<faces;t++)if(!owner[t])register(t,t+1,0);
 // Winding is inconsistent in the test meshes. Orient toward the visible side below.
 const geo=new Float32Array(3*faces);
 for(let t=0;t<faces;t++){
  const j=t*19;
  const a=Array.from(f.subarray(j,j+3)),b=Array.from(f.subarray(j+3,j+6)),c=Array.from(f.subarray(j+6,j+9));
  geo.set(unit(cross(sub(b,a),sub(c,a))),t*3)
 }
 return Object.assign(scene,{owner,objects,geo})
}
function normalDesign(nx,ny,nz,rx,ry,rz,fx,fy,fz,amount){
 // Capped ellipsoid normal from the local envelope, combined with snapped face direction.
 const facing=nx*rx+ny*ry+nz*rz;
 const mix=facing>0?.65:0;
 const ax=nx+.5*fx+mix*rx,ay=ny+.5*fy+mix*ry,az=nz+.5*fz+mix*rz;
 const x=nx+amount*(Math.round(ax*1.55)/3-nx);
 const y=ny+amount*(Math.round(ay*1.55)/3-ny);
 const z=nz+amount*(Math.round(az*1.55)/3-nz);
 const inv=1/(Math.sqrt(x*x+y*y+z*z)||1);
 return [x*inv,y*inv,z*inv]
}
function normalTerms(dst,p,normal,l,eye,h){
 dst[p]=dot(normal,l);
 dst[p+1]=Math.max(0,dot(normal,eye));
 dst[p+2]=Math.max(0,dot(normal,h))**6;
 dst[p+3]=normal[1]
}
function enriched(scene,pose,w,h){
 const f=surface(scene,pose,w,h),{cam,depth}=f,light=scene.sun.n,half=unit(add(cam.n,light));
 const full=new Float32Array(f.n*channels),routed=new Float32Array(f.n*4);
 const normal=new Float32Array(f.n*3),art=new Float32Array(f.n*3);
 const ids=new Uint32Array(f.n),role=new Uint8Array(f.n);
 const step=Math.max(1,Math.round(.065*cam.scale));
 for(let i=0;i<f.n;i++){
  const p=i*channels,k=f.index[i],t=f.tris[k],z=depth[k],x=k%w,y=Math.floor(k/w);
  const u=(x-cam.ox)/cam.scale,v=(y-cam.oy)/cam.scale;
  const a=cam.u[0]*u+cam.v[0]*v+cam.n[0]*z,b=cam.v[1]*v+cam.n[1]*z,c=cam.u[2]*u+cam.v[2]*v+cam.n[2]*z;
  const object=scene.objects[ids[i]=scene.owner[t]];
  role[i]=object.role;
  full.set(f.x.subarray(i*stride,i*stride+stride),p);
  // Depth discontinuities in scene units. No absolute UV or camera depth channel.
  let near=0,far=0;
  for(let j=0;j<4;j++){
   const xx=x+(j===0?step:j===1?-step:0),yy=y+(j===2?step:j===3?-step:0);
   if(xx<0||xx>=w||yy<0||yy>=h)continue;
   const dz=depth[yy*w+xx]-z;
   near+=Math.min(1,Math.max(0,(dz-.08)*6));
   far+=Math.min(1,Math.max(0,(-dz-.08)*6))
  }
  full[p+14]=near*.25;full[p+15]=far*.25;
  const [sx,sy,sz]=object.span,ox=(a-object.center[0])/sx,oy=(b-object.center[1])/sy,oz=(c-object.center[2])/sz;
  const inv=1/(Math.sqrt(ox*ox+oy*oy+oz*oz)||1);
  const rx=ox*inv,ry=oy*inv,rz=oz*inv;
  let nx=f.normals[3*k],ny=f.normals[3*k+1],nz=f.normals[3*k+2];
  const norm=(nx*cam.n[0]+ny*cam.n[1]+nz*cam.n[2]<0?-1:1)/(Math.sqrt(nx*nx+ny*ny+nz*nz)||1);
  nx*=norm;ny*=norm;nz*=norm;
  let fx=scene.geo[3*t],fy=scene.geo[3*t+1],fz=scene.geo[3*t+2];
  if(fx*nx+fy*ny+fz*nz<0){fx=-fx;fy=-fy;fz=-fz}
  full[p+16]=Math.log1p(object.size)/2.5;
  full[p+17]=oy*2;
  full[p+18]=fx*light[0]+fy*light[1]+fz*light[2];
  full[p+19]=rx*nx+ry*ny+rz*nz;
  full[p+20+object.role]=1;
  const uniform=normalDesign(nx,ny,nz,rx,ry,rz,fx,fy,fz,.4);
  const local=normalDesign(nx,ny,nz,rx,ry,rz,fx,fy,fz,routeMix[object.role]);
  normalTerms(full,p+26,uniform,light,cam.n,half);
  normalTerms(routed,i*4,local,light,cam.n,half);
  normal.set([nx,ny,nz],i*3);art.set(local,i*3)
 }
 return {...f,full,routed,ids,role,normal,art}
}
