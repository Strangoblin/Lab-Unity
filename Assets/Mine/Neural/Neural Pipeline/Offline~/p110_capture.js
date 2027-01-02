const obj=buildGeometry(args.scene);
const f=enriched(obj,args.pose,args.size,args.size),c110=chart110(f,obj);
const out={};
function emit(name,a,dim=1){
 const type={Float32Array:"<f4",Uint32Array:"<u4",Uint8Array:"u1"}[a.constructor.name];
 out[name]=[a,type,dim===1?[a.length]:[a.length/dim,dim]]
}
if(args.scan){
 // Select the same points at every style value, independently of their colour.
 const count=Math.min(c110.ix.length,args.scan),step=c110.ix.length/count;
 const ix=Uint32Array.from({length:count},(_,i)=>c110.ix[Math.floor(i*step)]);
 const z=new Float32Array(count*4),w=new Float32Array(count);
 for(let a=0;a<count;a++){
  const i=ix[a];w[a]=c110.gate[i];
  z.set(c110.buf.subarray(4*i,4*i+4),4*a)
 }
 emit("features",z,4);emit("gate",w);
 for(const step of args.steps){
  const target=new Float32Array(count*3);
  for(let i=0;i<count;i++)pigment110(z,4*i,step/100,target,3*i);
  emit("target"+step,target,3)
 }
}else if(args.train){
 const feat=new Float32Array(c110.ix.length*4);
 for(let a=0;a<c110.ix.length;a++){
  const i=c110.ix[a];
  feat.set(c110.buf.subarray(4*i,4*i+4),4*a)
 }
 emit("features",feat,4);
 args.stops.forEach((t,k)=>{
  const target=new Float32Array(c110.ix.length*3);
  for(let i=0;i<c110.ix.length;i++)pigment110(feat,4*i,t,target,3*i);
  emit("target"+k,target,3)
 })
}else{
 emit("index",f.index);
 emit("ix",c110.ix);
 emit("features",c110.buf,4);
 emit("gate",c110.gate);
 for(const key of args.keys){
  const r=render110(f,obj,wt,trained,args.seed,args.t,key);
  emit(key,r.y,3);emit("g_"+key,r.glow,3)
 }
}
process.stdout.write(JSON.stringify([{names:names110},Object.entries(out).map(([k,[v,t,s]])=>[k,t,s])])+"\n");
for(const [v] of Object.values(out))process.stdout.write(Buffer.from(v.buffer,v.byteOffset,v.byteLength))
