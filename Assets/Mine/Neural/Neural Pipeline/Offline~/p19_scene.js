 // Appended inside buildScene() before the geometry and sky caches are built.
 function bay(){
  // Reserve stable slots even when a material is occluded or absent in a view.
  const palette=[sea,0xe1f2eb,stone,rock,0x565d69,0x998e81,green,0x1d5054,pine,0x44835c,
    0xe68b96,0xfbc7bc,0xe48184,white,wood,red,iron,gold,0x254960,0x447376,0xffc160];
  for(const col of palette){
   colors.set(col,materials.length);
   materials.push([16,8,0].map(k=>(((col>>k)&255)/255)**2.2))
  }
  const cx=.42,cz=-.37,rx=4.76,rz=3.14;
  ball([cx,-.32,cz],[rx,.32,rz],sea,28);
  for(let i=0;i<44;i++){
   const a=TAU*random(),r=.64+.30*random();
   box([cx+rx*r*Math.cos(a),-.313+.32*Math.sqrt(1-r*r),cz+rz*r*Math.sin(a)],
       .11+.17*random(),.012,.029,0xe1f2eb,Math.atan2(-rz*Math.cos(a),-rx*Math.sin(a)))
  }
  // Left bank, a stand of firs and a flowering tree on the near slope.
  ball([-1.89,.18,-.47],[1.63,.95,1.65],green,17);
  for(let i=0;i<21;i++){
   const t=i*TAU/21;
   boulder(-1.89+1.46*Math.cos(t),-.1,-.47+1.46*Math.sin(t),.41+.27*random())
  }
  fir(-2.45,.62,-1.30,2.78);fir(-1.67,.78,-1.51,3.45);fir(-.97,.65,-1.17,2.24);
  const fork=[-2.48,2.04,.48];
  rod([-2.16,.66,.29],fork,.19,wood,.13,8);
  for(let i=0;i<8;i++){
   const t=2.4*i,p=add(fork,[.66*Math.cos(t),.55+.68*random(),.48*Math.sin(t)]);
   rod(fork,p,.093,wood,.042,7);
   ball(p,[.58,.48,.52],[0xe68b96,0xfbc7bc,0xe48184][i%3],5,false)
  }
  // Raised instrument deck with open water below.
  const dock=[2.72,0,-.28];
  for(let i=0;i<8;i++){
   const t=i*TAU/8;
   cyl(dock[0]+1.27*Math.cos(t),-.17,dock[2]+1.27*Math.sin(t),.104,1.08,wood)
  }
  cyl(dock[0],.71,dock[2],1.62,.17,wood);
  cyl(dock[0],.88,dock[2],1.63,.06,gold);
  cyl(dock[0],.94,dock[2],1.59,.045,0x447376);
  ring([dock[0],.992,dock[2]],up,1.43,.021,gold,40);
  const mount=add(dock,[0,2.52,0]);
  for(let j=0;j<3;j++){
   const angle=TAU*j/3+.21,end=add(dock,[.88*Math.cos(angle),.99,.88*Math.sin(angle)]);
   rod(end,mount,.095,wood,.072,9);rod(end,add(end,mul(sub(mount,end),.11)),.112,iron)
  }
  cyl(dock[0],2.43,dock[2],.17,.47,gold);
  const axis=unit([-.74,.58,.42]),at=t=>add(add(dock,[0,2.99,0]),mul(axis,t));
  rod(at(-1.61),at(-.82),.19,gold,.19,24);
  rod(at(-.88),at(1.18),.334,0x254960,.334,32);
  for(const t of [-.84,-.66,.39,.94])rod(at(t),at(t+.084),.361,gold,.361,32);
  rod(at(1.13),at(1.56),.39,gold,.39,32);
  rod(at(1.551),at(1.59),.338,iron,.338,32);
  // A narrower, oblique footbridge and a squat beacon at the approach.
  const path=(i,s)=>[-.86+.168*i,1.01+.19*Math.sin(Math.PI*i/14),.29-.047*i+s*.39];
  for(let i=0;i<14;i++){
   quad(path(i,-1),path(i,1),path(i+1,1),path(i+1,-1),wood);
   for(const s of [-1,1]){
    for(const h of [-.07,.42])rod(add(path(i,s),[0,h,0]),add(path(i+1,s),[0,h,0]),h<0?.079:.044,red);
    if(i%2===0){
     rod(path(i,s),add(path(i,s),[0,.5,0]),.046,red);
     ball(add(path(i,s),[0,.52,0]),[.06,.06,.06],gold,4)
    }
   }
  }
  cyl(-1.28,.61,.69,.20,.68,stone,.16,8);
  cyl(-1.28,1.29,.69,.24,.09,iron,.24,8);
  box([-1.28,1.57,.69],.31,.39,.31,0xffc160);
  cyl(-1.28,1.76,.69,.34,.27,iron,.03,8);
  cyl(-1.28,2.02,.69,.065,.12,gold);
  box([3.51,1.08,.25],.42,.17,.58,white,.42)
 }
 [cape,garden,observatory,bay][id]();
