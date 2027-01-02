const scene=buildGeometry(args.scene);
const f=enriched(scene,args.pose,args.size,args.size),out={};
function send(k,a,n=1){
 const type={Uint32Array:"<u4",Float32Array:"<f4",Uint8Array:"u1"}[a.constructor.name];
 if(!type||a.length!==f.n*n)throw Error(k);
 out[k]=[a,type,n===1?[f.n]:[f.n,n]]
}
send("index",f.index);
if(args.mode==="images"){
 for(const step of args.steps)
  send("rgb"+step,render110(f,scene,null,null,0,step/100,"teacher").y,3)
}else if(args.mode==="features"){
 send("x",features111(f,scene,"all"),36)
}else{
 capture111(f,scene,args,send)
}
process.stdout.write(JSON.stringify([{},Object.entries(out).map(([k,[v,t,s]])=>[k,t,s])])+"\n");
for(const [v] of Object.values(out))process.stdout.write(Buffer.from(v.buffer,v.byteOffset,v.byteLength))
