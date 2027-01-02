// Training labels only. All stages are evaluated before the display transfer.
// Stage boundaries follow the actual order of execution in compose19.
function capture111(f,scene,args,send){
 const state=prepare19(f,scene);
 const addition110=draw110(chart110(f,scene),null,1,1);
 const {y,delta}=compose19(f,{...state,addition110},{},true);
 const under=f.forward.slice(),lit=f.forward.slice();
 for(let i=0;i<y.length;i++){
  under[i]+=delta[0][i]+delta[1][i]+delta[2][i];
  lit[i]=under[i]+delta[3][i]+delta[4][i]
 }
 send("before",f.forward,3);
 send("under",under,3);
 send("lit",lit,3);
 send("after",y,3)
}
