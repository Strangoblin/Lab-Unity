// Training labels are recomputed with each set of gains, never synthesized by adding ablations.
const scene19=buildGeometry(args.scene),size19=args.size;
if(args.rotate)scene19.colors=scene19.colors.map(([r,g,b])=>[g,b,r]);
const f19=enriched(scene19,args.pose,size19,size19),t19=prepare19(f19,scene19);
const layerNames=Object.keys(layers181);
const gain19=list=>Object.fromEntries(layerNames.map((k,i)=>[k,list[i]]));
const n19=f19.n,meta19={cam:f19.cam,sun:scene19.sun.n,features:extra19};
const arrays19={};
function send19(name,a,rows=n19,cols=0){
 const type={Float32Array:"<f4",Uint32Array:"<u4",Uint8Array:"u1"}[a.constructor.name];
 const dim=cols||a.length/rows;
 if(!type||!Number.isInteger(dim))throw Error(name);
 arrays19[name]=[a,type,dim===1?[rows]:[rows,dim]]
}
if(args.mode==="train"){
 const x=features19(f19,scene19),N=args.samples;
 if(x.length!==14*n19)throw Error("Feature count");
 const buckets=labels181.map(()=>[]),counts=labels181.map(()=>0);
 for(let i=0;i<n19;i++)buckets[routes181[args.scene][f19.slot[i]]].push(i);
 const nonempty=buckets.filter(a=>a.length);
 const inputs=new Float32Array(N*52),target=new Float32Array(N*21);
 let state=9401+args.id;
 function random19(){state=(Math.imul(state,1664525)+1013904223)>>>0;return state/4294967296}
 // A paired color intervention uses unseen, random palette samples, never the cyclic test palette.
 const alt=f19.forward.slice();
 for(let i=0;i<n19;i++){
  const scale=.145+.107*f19.x[i*14+2]+.93*f19.x[i*14+1];
  for(let j=0;j<3;j++){
   const h=rand2(i+127*args.id,341+j);
   alt[i*3+j]=clamp18(.018+(.5+.5*h)**2*scale)
  }
 }
 const augmented=new Float32Array(N*9),affine=new Float32Array(N*18);
 const selected=new Uint32Array(N);
 const variants=args.variants;
 for(let s=0;s<variants.length;s++){
  const gains=variants[s],{delta}=compose19(f19,t19,gain19(gains),true);
  const altDelta=compose19({...f19,forward:alt},t19,gain19(gains),true).delta;
  const first=s?Math.floor((1+(s-1)/(variants.length-1))*N/2):0;
  const end=Math.floor((1+s/(variants.length-1))*N/2);
  for(let q=first;q<end;q++){
   const bucket=nonempty[Math.floor(random19()*nonempty.length)];
   const i=random19()<.52?Math.floor(random19()*n19):bucket[Math.floor(random19()*bucket.length)];
   const k=q*52,m=routes181[args.scene][f19.slot[i]];
   counts[m]++;selected[q]=i;
   for(let j=0;j<3;j++){
    const a=q*9+j,p=i*3+j;
    augmented[a]=alt[p];
    for(let b=0;b<7;b++){
     augmented[a+3]+=altDelta[b][p];
     if(b<3)augmented[a+6]+=altDelta[b][p]
    }
   }
   inputs.set(f19.forward.subarray(3*i,3*i+3),k);
   inputs.set(f19.x.subarray(14*i,14*i+14),k+3);
   inputs[k+17+m]=1;inputs.set(x.subarray(14*i,14*i+14),k+31);inputs.set(gains,k+45);
   for(let j=0;j<7;j++)target.set(delta[j].subarray(i*3,i*3+3),q*21+j*3)
  }
 }
 // Probe the first three transforms independently below highlight saturation.
 for(let b=0;b<3;b++){
  const on=gain19(layerNames.map((_,j)=>+(j===b)));
  const probe=v=>compose19({...f19,forward:new Float32Array(n19*3).fill(v)},t19,on).y;
  const lo=probe(.025),hi=probe(.43);
  for(let q=0;q<N;q++)for(let j=0;j<3;j++){
   const k=18*q+6*b+j,p=selected[q]*3+j;
   const slope=(hi[p]-lo[p])/.405;
   affine[k]=slope-1;affine[k+3]=8*(lo[p]-.025*slope)
  }
 }
 send19("augmented",augmented,N);send19("affine",affine,N);
 meta19.counts=counts;
 send19("inputs",inputs,N);send19("target",target,N)
}else{
 const full=args.mode==="full",gain=gain19(args.gain);
 const {y,delta}=compose19(f19,t19,gain,full);
 send19("teacher",y);send19("rgb",f19.forward);send19("index",f19.index);
 send19("depth",f19.depth,size19);send19("ids",f19.ids);send19("normal",f19.normal);
 send19("slot",f19.slot);send19("x",f19.x);send19("base",f19.base);
 if(args.scene<3)send19("old",compose181(f19,prepare181(f19,scene19),gain).y);
 if(full){
  const zero=compose19(f19,t19,{mix:0}).y;
  const off=compose19(f19,t19,gain19(Array(7).fill(0))).y;
  if(!zero.every((v,i)=>v===f19.forward[i]&&off[i]===v))throw Error("Bypass failed");
  const start=f19.forward.slice();
  for(const [j,key] of layerNames.entries()){
   send19("delta_"+key,delta[j]);
   if(j<3)for(let i=0;i<start.length;i++)start[i]+=delta[j][i];
   const without=compose19(f19,t19,{...gain,[key]:0}).y;
   send19("effect_"+key,Float32Array.from(y,(v,i)=>v-without[i]))
  }
  const check=compose19(f19,prepareFinish19(f19,scene19),gain,false,start).y;
  if(!check.every((v,i)=>Math.abs(v-y[i])<1e-5))throw Error("Finish pass does not match");
  send19("extra",features19(f19,scene19));send19("role",f19.role);
  send19("kind",Uint8Array.from(f19.slot,k=>routes181[args.scene][k]));
  for(const k of ["position","brush","ink","reflection","plane","heat","band","edge"])
   if(t19[k])send19(k,t19[k])
 }
}
process.stdout.write(JSON.stringify([meta19,Object.entries(arrays19).map(([k,[v,t,s]])=>[k,t,s])])+"\n");
for(const [v] of Object.values(arrays19))process.stdout.write(Buffer.from(v.buffer,v.byteOffset,v.byteLength))
