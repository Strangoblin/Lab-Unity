// Orthographic, double-sided vertex-normal rasterization. Higher Z is closer.
function camera(scene,yaw,pitch,w,h,span=scene.span){
 const a=rad(yaw),b=rad(pitch),n=[Math.sin(a)*Math.cos(b),Math.sin(b),Math.cos(a)*Math.cos(b)];
 const u=[Math.cos(a),0,-Math.sin(a)],v=cross(u,n);
 let center=dot(scene.center,v);
 if(span===scene.span){
  let lo=Infinity,hi=-Infinity;
  const f=scene.faces;
  for(let t=0;t<f.length;t+=19)for(let i=t;i<t+9;i+=3){
   const sy=f[i]*v[0]+f[i+1]*v[1]+f[i+2]*v[2];
   lo=Math.min(lo,sy);hi=Math.max(hi,sy)
  }
  center=(lo+hi)/2;span=Math.max(span,(hi-lo)*1.11)
 }
 const scale=h/span;
 return {n,u,v,w,h,scale,ox:(w-1)/2-dot(scene.center,u)*scale,oy:(h-1)/2-center*scale}
}
function raster(scene,cam,depthOnly=false){
 const {n,u,v,w,h,scale,ox,oy}=cam, count=w*h, z=new Float32Array(count).fill(-100);
 const normals=depthOnly?null:new Float32Array(count*3), mat=depthOnly?null:new Uint8Array(count);
 const f=scene.faces,X=new Float64Array(3),Y=X.slice(),Z=X.slice();
 for(let i=0;i<f.length;i+=19){
  for(let j=0;j<3;j++){
   const a=f[i+3*j],b=f[i+3*j+1],c=f[i+3*j+2];
   X[j]=ox+scale*(u[0]*a+u[2]*c);
   Y[j]=oy+scale*(v[0]*a+v[1]*b+v[2]*c);
   Z[j]=n[0]*a+n[1]*b+n[2]*c;
  }
  const x0=Math.max(0,Math.ceil(Math.min(X[0],X[1],X[2]))),x1=Math.min(w-1,Math.floor(Math.max(X[0],X[1],X[2]))),
        y0=Math.max(0,Math.ceil(Math.min(Y[0],Y[1],Y[2]))),y1=Math.min(h-1,Math.floor(Math.max(Y[0],Y[1],Y[2])));
  const ax=X[1]-X[0],ay=Y[1]-Y[0],bx=X[2]-X[0],by=Y[2]-Y[0],area=ax*by-ay*bx;
  if(Math.abs(area)<1e-7)continue;
  for(let y=y0;y<=y1;y++)for(let x=x0;x<=x1;x++){
   const s=((x-X[0])*by-(y-Y[0])*bx)/area,t=((y-Y[0])*ax-(x-X[0])*ay)/area,r=1-s-t;
   if(s< -1e-6||t< -1e-6||r< -1e-6)continue;
   const k=y*w+x,d=r*Z[0]+s*Z[1]+t*Z[2];
   if(d<=z[k])continue;
   z[k]=d;
   if(!depthOnly){
    for(let j=0;j<3;j++)normals[k*3+j]=r*f[i+9+j]+s*f[i+12+j]+t*f[i+15+j];
    mat[k]=f[i+18]
   }
  }
 }
 return {z,normals,mat}
}
const lights=[[-46,42],[138,28]];
function forwardView(scene,yaw,pitch,light,w,h){
 if(scene.light!==light){
  const sun=camera(scene,...lights[light],1152,1152,14);
  scene.shadow=raster(scene,sun,true).z;scene.sun=sun;scene.light=light
 }
 const cam=camera(scene,yaw,pitch,w,h),{z,normals,mat}=raster(scene,cam),sun=scene.sun;
 const raw=new Float32Array(w*h*4),rgb=new Float32Array(w*h*3);
 const l=sun.n;
 for(let k=0;k<z.length;k++){
  const d=z[k];raw[k*4]=d;if(d< -90)continue;
  const u=(k%w-cam.ox)/cam.scale,v=(Math.floor(k/w)-cam.oy)/cam.scale;
  const a=cam.u[0]*u+cam.v[0]*v+cam.n[0]*d,b=cam.v[1]*v+cam.n[1]*d,c=cam.u[2]*u+cam.v[2]*v+cam.n[2]*d;
  let nx=normals[3*k],ny=normals[3*k+1],nz=normals[3*k+2];
  const nv=nx*cam.n[0]+ny*cam.n[1]+nz*cam.n[2],len=(nv<0?-1:1)/(Math.sqrt(nx*nx+ny*ny+nz*nz)||1);
  nx*=len;ny*=len;nz*=len;
  const mu=nx*l[0]+ny*l[1]+nz*l[2];
  const i=Math.round(sun.ox+sun.scale*(a*sun.u[0]+c*sun.u[2])),j=Math.round(sun.oy+sun.scale*(a*sun.v[0]+b*sun.v[1]+c*sun.v[2]));
  const sz=a*l[0]+b*l[1]+c*l[2]+Math.min(.102,.024/Math.max(.01,mu));
  let visible=0;
  if(mu>0)for(let y=j-1;y<=j+1;y++)for(let x=i-1;x<=i+1;x++)visible+=scene.shadow[y*sun.w+x]<=sz?1:0;
  const direct=Math.max(mu,0)*visible/9,albedo=scene.colors[mat[k]],env=.145+.107*ny;
  for(let j=0;j<3;j++)rgb[3*k+j]=Math.min(1,albedo[j]*(env+.93*direct)+.018);
  raw[4*k+1]=Math.min(mu,0)+direct;
  raw[4*k+2]=Math.min(1,Math.max(.06,nv*len));
  raw[4*k+3]=.2126*rgb[3*k]+.7152*rgb[3*k+1]+.0722*rgb[3*k+2]
 }
 return {raw,rgb,cam}
}
