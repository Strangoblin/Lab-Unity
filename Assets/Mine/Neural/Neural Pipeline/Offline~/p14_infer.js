// P1.4, packed matrices. The same code evaluates 3, 4 and 12 output networks.
function neighborhood(f,radii){
 const {w,h}=f.cam, result=new Float32Array(6*f.n);
 const image=new Float64Array(w*h*3).fill(1);
 for(let i=0;i<f.n;i++)for(let j=0;j<3;j++)image[3*f.index[i]+j]=f.forward[3*i+j];
 const line=new Float64Array(image.length);
 for(const [slot,r] of radii.entries()){
  const d=2*r+1;
  for(let y=0;y<h;y++)for(let x=0;x<w;x++)for(let c=0;c<3;c++){
   let s=0;
   for(let dx=-r;dx<=r;dx++)s+=image[3*(y*w+Math.max(0,Math.min(w-1,x+dx)))+c];
   line[3*(y*w+x)+c]=s/d
  }
  for(let i=0;i<f.n;i++){
   const k=f.index[i],x=k%w,y=Math.floor(k/w);
   for(let c=0;c<3;c++){
    let s=0;
    for(let dy=-r;dy<=r;dy++)s+=line[3*(Math.max(0,Math.min(h-1,y+dy))*w+x)+c];
    result[6*i+3*slot+c]=s/d
   }
  }
 }
 return result
}

function evaluateColor(f,net,spec,controls,radii,globalInputs=null){
 const [columns,head]=spec,[w,b,v,c,u,d]=net,width=b.length;
 const h=b.slice(),g=c.slice(),raw=new Float32Array(f.n*d.length);
 const around=!globalInputs&&columns.includes(17)?neighborhood(f,radii):null;
 for(let i=0;i<f.n;i++){
  h.set(b);g.set(c);
  for(let t=0;t<columns.length;t++){
   const k=columns[t];
   if(k<0)continue; // unused historical input
   const a=k<3?f.forward[i*3+k]:k<17?f.x[i*stride+k-3]:globalInputs?globalInputs[k-17]:around[i*6+k-17];
   if(a)for(let j=0;j<width;j++)h[j]+=a*w[t*width+j]
  }
  for(let k=0;k<width;k++)if(h[k]>0){
   for(let j=0;j<width;j++)g[j]+=h[k]*v[k*width+j]
  }
  for(let j=0;j<d.length;j++){
   let a=d[j];for(let k=0;k<width;k++)if(g[k]>0)a+=g[k]*u[k*d.length+j];
   raw[i*d.length+j]=a
  }
 }
 if(head==="raw")return raw;
 if(head==="legacy")return compose(f,raw,...controls);
 const result=new Float32Array(f.forward.length);
 for(let p=0;p<result.length;p++){
  let a=raw[p];
  if(head==="affine"){
   const k=p-p%3;
   a=raw[4*p+3];
   for(let j=0;j<3;j++)a+=raw[4*p+j]*f.forward[k+j]
  }
  if(head!=="color")a+=f.forward[p];
  result[p]=Math.max(0,Math.min(1,a))
 }
 return result
}
