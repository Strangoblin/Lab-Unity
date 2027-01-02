// Student signals only. No change masks or colour contributions from the teacher.
// 0:11 forward and surface, 11 style, 12:20 class, 20:24 chart, 24:36 geometry.
const signals111=new WeakMap();
function features111(f,scene,key){
 let bank=signals111.get(f);
 if(!bank){bank=new Map();signals111.set(f,bank)}
 if(bank.has(key))return bank.get(key);
 const all=key==="all",tags=all||key==="full"||key==="labels";
 const chart=all||key==="full"||key==="coords"?chart110(f,scene):null;
 const axes=all||key==="geometry"?frames19(scene):null;
 const light=scene.sun.n,cam=f.cam,half=unit(add(light,cam.n));
 const pairs=axes?chart17(f,light):null;
 const cols=all?36:24,values=new Float32Array(cols*f.n);
 for(let i=0;i<f.n;i++){
  const a=cols*i,k=i*stride,p=i*3;
  for(let j=0;j<3;j++)values[a+j]=f.forward[p+j]*2;
  for(let j=0;j<8;j++)values[a+3+j]=f.x[k+j];
  if(tags){
   // A fixed material/primitive label, including unlit surfaces. No gate lookup.
   const m=routes181[scene.id][f.slot[i]];
   const label=m===3?(f.role[i]===2?0:3):m===9?1:m===8?2:m===12?4:m===0?5:m===7?6:m===6?7:-1;
   if(label>=0)values[a+12+label]=1
  }
  if(chart){
   for(let j=0;j<3;j++)values[a+20+j]=chart.buf[4*i+j];
   values[a+23]=chart.gate[i]
  }
  if(axes){
   // The same generic descriptors for every primitive. No palette, material,
   // object ID value, role, artist's region selection, brush grain or light gate.
   const id=f.ids[i],obj=scene.objects[id],axis=axes[id]?.u;
   const s=f.index[i],u=(s%cam.w-cam.ox)/cam.scale,v=(Math.floor(s/cam.w)-cam.oy)/cam.scale;
   const pos=add(add(mul(cam.u,u),mul(cam.v,v)),mul(cam.n,f.depth[s]));
   const d=sub(pos,obj.center),q=d.map((x,j)=>2*x/obj.span[j]);
   const normal=[f.normal[p],f.normal[p+1],f.normal[p+2]];
   const radial=Math.hypot(q[0],q[2]),bin=axis?cross(axis,half):null;
   values.set([pairs[p],pairs[p+1],...q,radial,dot(q,light),
    axis?dot(bin,normal)/Math.max(.16,Math.hypot(...bin)):0,
    axis?2*dot(d,axis)/obj.size:0,Math.log1p(obj.size)/2.5,
    q[0]*light[2]-q[2]*light[0],q[0]*light[0]+q[2]*light[2]],a+(all?24:12))
  }
 }
 bank.set(key,values);
 return values
}
