// Scalar CPU evaluator used by the standalone comparison page and parity tests.
function createSheet(model) {
  const [l0, l1, l2] = model.layers;
  const x = new Float64Array(5), a = new Float64Array(16), b = new Float64Array(16);
  const rgb = new Float64Array(6), out = new Float64Array(9);
  const skin = [0.09, 0.07, 0.12], pigment = [1.32, 0.24, 1.86];
  const table = model.lut;
  const clamp = x => Math.min(1, Math.max(0, x));

  function layer(src, dst, weights, last) {
    let n = 0;
    for (let j=0; j<dst.length; ++j) {
      let v = weights[n++];
      for (let k=0; k<src.length; ++k) v += weights[n++] * src[k];
      dst[j] = last ? clamp(v) : Math.max(0, v);
    }
  }

  let R, T;
  function slab(k, s, d) {
    const g = Math.sqrt(k*(k+2*s)), e = Math.exp(-g*d), z = 1-e*e;
    const inv = 1/((k+s)*z+g*(1+e*e));
    R = s*z*inv;
    T = 2*g*e*inv;
  }
  function lookup(k, s) {
    const u = Math.log1p(k)*15/Math.log(12), v = Math.log1p(s)*15/Math.log(11);
    const i = Math.floor(u), j = Math.floor(v), f = u-i, h = v-j;
    const index = (j*16+i)*2;
    for (let ch=0; ch<2; ++ch) {
      const q = index+ch;
      const r0 = table[q]*(1-f)+table[q+2]*f;
      const r1 = table[q+32]*(1-f)+table[q+34]*f;
      if (ch) T = r0*(1-h)+r1*h;
      else R = r0*(1-h)+r1*h;
    }
  }

  // Result is reused until the next call. Values are linear RGB for reference, MLP and LUT.
  return function shade(mu, v, lv, controls, reverse, bodyOnly, depth=controls[0], p=controls[1]) {
    const u = Math.abs(mu), eta = controls[8], inv = 1/(eta*eta);
    const path = 0.5/Math.sqrt(1-(1-u*u)*inv)+0.5/Math.sqrt(1-(1-v*v)*inv);
    const swap = mu<0 ? controls[2]>controls[3] : reverse;
    const top = controls[swap?3:2]*path, bottom = controls[swap?2:3]*path;
    const g = controls[6], absorption = controls[4]*depth*path, sc = controls[5]*(1-g)*depth*path;
    x[0] = 3*top-0.6;
    x[1] = 3*bottom-0.6;
    x[2] = Math.sqrt(absorption)-1;
    x[3] = Math.sqrt(absorption*p)-0.7;
    x[4] = Math.sqrt(sc)-1.1;
    layer(x,a,l0,false);
    layer(a,b,l1,false);
    layer(b,rgb,l2,true);
    const f0 = ((eta-1)/(eta+1))**2;
    const gain = u*(1-f0)**2*(1-(1-u)**5)*(1-(1-v)**5)*(0.86-0.15*g*lv);
    let spec = 0;
    if (!bodyOnly && mu>0) {
      const vh = Math.sqrt(Math.max(1e-8,(1+lv)*0.5)), nh = clamp((u+v)/(2*vh));
      const a2 = controls[7]**4, q = 1+(a2-1)*nh*nh;
      spec = u*a2*(f0+(1-f0)*(1-vh)**5)/(q*q*(u+Math.sqrt(a2+(1-a2)*u*u))*(v+Math.sqrt(a2+(1-a2)*v*v)));
    }
    for (let c=0; c<3; ++c) {
      out[c+3] = gain*rgb[mu>=0?c:c+3]+spec;
      slab(skin[c],0.74,top);
      const rt=R, tt=T;
      slab(skin[c],0.74,bottom);
      const rb=R, tb=T, k=absorption*(0.065+p*pigment[c]);
      for (let method=0; method<2; ++method) {
        if (method) lookup(k,sc);
        else slab(k,sc,1);
        const r = R+T*T*rb/(1-R*rb), t = T*tb/(1-R*rb);
        const response = mu>=0 ? rt+tt*tt*r/(1-rt*r) : tt*t/(1-rt*r);
        out[method*6+c] = gain*response+spec;
      }
    }
    return out;
  };
}
