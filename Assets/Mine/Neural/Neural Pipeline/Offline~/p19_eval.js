// Standalone test harness. Produce the student before constructing any teacher labels.
const obj=buildGeometry(args.scene);
if(args.rotate)obj.colors=obj.colors.map(([r,g,b])=>[g,b,r]);
const f=enriched(obj,args.pose,args.size,args.size);
const controls=Object.fromEntries(Object.keys(layers181).map((k,i)=>[k,args.gain[i]]));
const out={};
function emit(name,a,n=f.n){
 const type={Float32Array:"<f4",Uint32Array:"<u4",Uint8Array:"u1"}[a.constructor.name];
 out[name]=[a,type,a.length===n?[n]:[n,a.length/n]]
}
for(const [line,key,seed] of args.tests){
 const name=line+"_"+key+"_"+seed;
 const pred=predict19(f,obj,weights19,line,key,seed,controls);
 if(args.verify)emit("raw_"+name,pred);
 emit(name,weights19.specs[key].hybrid?finish19(f,obj,controls,pred):pred)
}
if(args.verify)emit("finish",finish19(f,obj,controls,f.forward));
const t=prepare19(f,obj);
emit("teacher",compose19(f,t,controls).y);emit("rgb",f.forward);emit("index",f.index);
emit("depth",f.depth,args.size);emit("normal",f.normal);emit("ids",f.ids);
emit("slot",f.slot);emit("x",f.x);emit("kind",t.kind);emit("brush",t.brush);
if(args.verify)emit("extra",features19(f,obj));
process.stdout.write(JSON.stringify([{cam:f.cam},Object.entries(out).map(([k,[v,t,s]])=>[k,t,s])])+"\n");
for(const [v] of Object.values(out))process.stdout.write(Buffer.from(v.buffer,v.byteOffset,v.byteLength))
