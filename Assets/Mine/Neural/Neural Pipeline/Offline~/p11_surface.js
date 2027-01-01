// Rigid assemblies. Work in their local frame, including both camera and light.
// The two vessels and the P1.0 scene meshes are inference-only.
function vessel(pot){
 const faces=[];
 function surface(at,rows,cols=96){
  const ring=i=>Array.from({length:cols},(_,j)=>{
   const t=i/rows,a=j*TAU/cols;
   const ds=sub(at(Math.min(1,t+.0001),a),at(Math.max(0,t-.0001),a));
   const da=sub(at(t,a+.0001),at(t,a-.0001));
   return [at(t,a),unit(cross(ds,da))]
  });
  let lower=ring(0);
  for(let i=1;i<=rows;i++){
   const upper=ring(i);
   for(let j=0;j<cols;j++){
    const k=(j+1)%cols;
    const p=[lower[j],lower[k],upper[k],upper[j]];
    for(const [a,b,c] of [[0,1,2],[0,2,3]])
     faces.push(...p[a][0],...p[b][0],...p[c][0],...p[a][1],...p[b][1],...p[c][1],0)
   }
   lower=upper
  }
 }
 function spline(points,t){
  const q=t*(points.length-1),i=Math.min(points.length-2,Math.floor(q)),s=q-i;
  const [a,b,c,d]=[-1,0,1,2].map(k=>points[Math.max(0,Math.min(points.length-1,i+k))]);
  return b.map((v,j)=>v+.5*s*(c[j]-a[j]+s*(2*a[j]-5*v+4*c[j]-d[j]+s*(3*(v-c[j])+d[j]-a[j]))))
 }
 function lathe(profile){
  surface((t,a)=>{
   const [r,y]=spline(profile,t);
   return [Math.max(.0001,r)*Math.cos(a),y,Math.max(.0001,r)*Math.sin(a)]
  },profile.length*5)
 }
 function tube(path){
  surface((t,a)=>{
   const [x,y,r]=spline(path,t);
   const [u,v]=unit(sub(spline(path,Math.min(1,t+.001)),spline(path,Math.max(0,t-.001))).slice(0,2));
   return [x-r*v*Math.cos(a),y+r*u*Math.cos(a),r*Math.sin(a)]
  },64,48)
 }
 if(pot){
  lathe([[.01,0],[.64,0],[.81,.04],[.81,.15],[1.18,.33],[1.49,.75],
         [1.54,1.08],[1.4,1.43],[1.1,1.68],[.88,1.76],[.9,1.83],[.77,1.83],[.7,1.67],[.01,1.65]]);
  lathe([[.01,1.79],[.68,1.79],[.825,1.86],[.795,1.92],[.59,2.01],[.19,2.08],
         [.135,2.15],[.23,2.28],[.18,2.41],[.07,2.46],[.001,2.46]]);
  tube([[-1.19,1.43,.19],[-1.65,1.69,.135],[-2.12,1.59,.125],[-2.26,1.21,.12],
        [-2.1,.82,.125],[-1.65,.59,.127],[-1.17,.56,.17]]);
  for(const dr of [0,-.056])
   tube([[1.23,.9,.48+dr],[1.71,1.12,.314+dr],[1.96,1.53,.19+dr],
         [2.18,1.84,.15+dr],[2.41,1.99,.185+dr]]);
  const end=unit([.23,.15,0]);
  surface((t,a)=>[2.41-end[1]*(.129+.056*t)*Math.cos(a),1.99+end[0]*(.129+.056*t)*Math.cos(a),
                   (.129+.056*t)*Math.sin(a)],2,48)
 }else{
  lathe([[.01,0],[.73,0],[.84,.05],[.84,.14],[.73,.23],[.96,.58],[1.29,1.21],
         [1.33,1.62],[1.16,2],[.65,2.43],[.45,2.72],[.41,3.19],[.49,3.54],
         [.65,3.68],[.64,3.75],[.56,3.75],[.38,3.56],[.33,3.2],[.4,2.69],[.001,2.51]])
 }
 return {faces:new Float32Array(faces),span:pot?3.65:4.7,center:[0,pot?1.24:1.87,0]}
}
function assembly(id){
 const scene=id<2?vessel(id===0):buildScene(id-2);
 // Discard all original material assignments for both the forward and the MLP.
 for(let i=18;i<scene.faces.length;i+=19)scene.faces[i]=0;
 scene.colors=[[.65,.65,.65]];
 return scene
}
function stamp(tile,x,y,dst,k,weight){
 const s=x*256-.5,t=y*256-.5,i=Math.floor(s),j=Math.floor(t),u=s-i,v=t-j;
 const a=(i&255)*3,b=((i+1)&255)*3,c=(j&255)*768,d=((j+1)&255)*768;
 for(let q=0;q<3;q++){
  const top=tile[c+a+q]*(1-u)+tile[c+b+q]*u, bottom=tile[d+a+q]*(1-u)+tile[d+b+q]*u;
  dst[k+q]+=weight*((1-v)*top+v*bottom)/255
 }
}
function sampleFrame(scene,yaw,pitch,sun,elevation,turn,w,h,tile,amount,period,screen=false){
 const key=[sun-turn,elevation].join();
 if(scene.key!==key){scene.key=key;scene.light=null}
 lights[2]=[sun-turn,elevation];
 const {cam,raw}=forwardView(scene,yaw-turn,pitch,2,w,h);
 const {normals}=raster(scene,cam), l=scene.sun.n, half=unit(add(cam.n,l));
 let n=0;
 for(let k=0;k<w*h;k++)if(raw[4*k]>-90)n++;
 const x=new Float32Array(n*9),index=new Uint32Array(n),depth=new Float32Array(w*h);
 for(let k=0,i=0;k<w*h;k++){
  const z=depth[k]=raw[4*k];if(z< -90)continue;
  const u=(k%w-cam.ox)/cam.scale,v=(Math.floor(k/w)-cam.oy)/cam.scale;
  const a=cam.u[0]*u+cam.v[0]*v+cam.n[0]*z,b=cam.v[1]*v+cam.n[1]*z,c=cam.u[2]*u+cam.v[2]*v+cam.n[2]*z;
  let nx=normals[3*k],ny=normals[3*k+1],nz=normals[3*k+2];
  const nv=nx*cam.n[0]+ny*cam.n[1]+nz*cam.n[2],len=(nv<0?-1:1)/(Math.sqrt(nx*nx+ny*ny+nz*nz)||1);
  nx*=len;ny*=len;nz*=len;
  const p=i*9;
  x[p]=raw[4*k+3];x[p+1]=nx*l[0]+ny*l[1]+nz*l[2];x[p+2]=Math.min(1,nv*len);
  x[p+3]=Math.max(0,nx*half[0]+ny*half[1]+nz*half[2])**8;
  x[p+4]=Math.max(0,raw[4*k+1]);x[p+5]=ny;
  if(screen){
   stamp(tile,(k%w-w/2)/(period*cam.scale),(Math.floor(k/w)-h/2)/(period*cam.scale),x,p+6,amount)
  }else{
   const wx=nx**6,wy=ny**6,wz=nz**6,r=amount/(wx+wy+wz||1);
   stamp(tile,c/period,-b/period,x,p+6,wx*r);
   stamp(tile,a/period,c/period,x,p+6,wy*r);
   stamp(tile,a/period,-b/period,x,p+6,wz*r)
  }
  index[i++]=k
 }
 return {n,x,index,depth,cam}
}
