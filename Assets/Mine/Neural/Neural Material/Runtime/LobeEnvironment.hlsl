#ifndef NEURAL_LOBE_ENVIRONMENT_INCLUDED
#define NEURAL_LOBE_ENVIRONMENT_INCLUDED
#include "L45Weights.hlsl"
#include "LightRouting.hlsl"
#include "JointRouting.hlsl"

static const float3 kWindow = float3(.5, 0, -.8660254);

// ════════════════════════════════════════════════════════════
//  BodyMoments — integrate styled K against P0 through P4 of the original
//  light cosine. Art changes the kernel, never the incoming light directions.
// ════════════════════════════════════════════════════════════
float3 BodyMoments(float3 coeff, float nv, float sharpness, out float2 high)
{
    float4 u = float4(.06943184, .33000948, .66999052, .93056816);
    float k = 1-clamp(sharpness, 0, .98);
    float4 a = u*rsqrt(u*u+k*k*(1-u*u));
    float4 t = sqrt(a);
    float4 f = coeff.x*(1-t)*(1-t)+2*coeff.y*t*(1-t)+coeff.z*t*t;
    float4 w = float4(.34785485, .65214515, .65214515, .34785485);
    float4 response = f*f*a/(max(.06,a)+nv);
    float4 u2 = u*u;
    high = float2(dot(w*u*(5*u2-3)*.5,response),dot(w*((35*u2-30)*u2+3)*.125,response));
    return float3(dot(w,response),dot(w*u,response),dot(w*(1.5*u*u-.5),response));
}

// ════════════════════════════════════════════════════════════
//  DiffuseSky — SH is already cosine filtered. The synthetic window
//  uses its solid angle times the cosine at the window center.
// ════════════════════════════════════════════════════════════
float3 DiffuseSky(float3 n)
{
    float3 result = 0;
    UNITY_BRANCH if (_Sky > 6.5) result = BackgroundSH(n,2.0/3.0,.25,float2(0,-1.0/24));
    else if (_Sky < .5) result = max(0, EvaluateAmbientProbe(n));
    else if (_Sky < 1.5) result = 1;
    else if (_Sky < 2.5 || _Sky > 5.5)
        result = float3(.5,.55,.6)+float3(.4,.15,-.35)*(2.0/3.0)*dot(n,float3(0,.8,-.6));
    else result = float3(12,7,3)*(2.0/75.0)*saturate(dot(n,kWindow));
    return result;
}

// ════════════════════════════════════════════════════════════
//  BodySky — the classified table stores radiance SH. Unity's native
//  probe already contains diffuse convolution and keeps its original path.
// ════════════════════════════════════════════════════════════
float3 BodySky(float3 axis, float3 coeff, float nv, float sharpness)
{
    float2 high;
    float3 moments = BodyMoments(coeff,nv,sharpness,high);
    float3 light = 0;
    UNITY_BRANCH if (_Sky > 6.5 && _BodySH > .5)
    {
        float2 bands = moments.yz/max(1e-12,moments.x);
        light = BackgroundSH(axis,bands.x,bands.y,high/max(1e-12,moments.x));
    }
    else light = DiffuseSky(axis);
    return moments.x*light;
}

// ════════════════════════════════════════════════════════════
//  FilterSky — the mean vector encodes both direction and angular spread.
//  For probes, approximate the GGX mip by its cosine-weighted mean.
//  For a synthetic SG window, convolve two spherical Gaussians analytically.
// ════════════════════════════════════════════════════════════
float3 FilterSky(float3 mean, float3 pos, float2 uv)
{
    float len = max(length(mean), 1e-6);
    float3 axis = mean/len;
    float r = clamp(len, .01, .995);
    float3 result = 0;
    UNITY_BRANCH if (_Sky > 6.5)
    {
        float a = saturate(len);
        // Heat kernel approximation for higher bands, A_l = a^(l(l+1)/2).
        float a4 = a*a*a*a;
        result = BackgroundSH(axis,a,2*a*a/(3-a*a),a4*a*a*float2(1,a4));
    }
    else if (_Sky < .5)
    {
        float roughness = saturate(max(.5+2*(.8674-r), .8+4*(.7255-r)));
        result = GlossyEnvironmentReflection(axis,pos,roughness,1,uv,true);
    }
    else if (_Sky < 1.5) result = 1;
    else if (_Sky < 2.5 || _Sky > 5.5)
        result = float3(.5,.55,.6)+float3(.4,.15,-.35)*dot(mean,float3(0,.8,-.6));
    else
    {
        float k = r*(3-r*r)/(1-r*r);
        float h = max(length(k*axis+75*kWindow), 1e-4);
        float integral = (k/h)*exp(min(0,h-k-75))*(1-exp(-2*h))/(1-exp(-2*k));
        result = float3(12,7,3)*integral;
    }
    return result;
}

// ════════════════════════════════════════════════════════════
//  KnownWindow — isolated SG with concentration 75. Match its solid angle
//  and mean cosine with a symmetric ring. No probe contains this source.
// ════════════════════════════════════════════════════════════
float3 KnownWindow(LobeParams p, float3x3 frame, float3 v)
{
    float3 parts = 0;
    if (_Sky < 4.5)
        parts = LobeResponse(p,mul(frame,kWindow),v);
    else
    {
        const float z = 1-1.0/75;
        float r = sqrt(1-z*z);
        float3 center = z*mul(frame,kWindow);
        float3 x = r*mul(frame,float3(.8660254,0,.5));
        float3 y = r*mul(frame,float3(0,1,0));
        parts = .25*(LobeResponse(p,center+x,v)+LobeResponse(p,center-x,v)
                    +LobeResponse(p,center+y,v)+LobeResponse(p,center-y,v));
    }
    return float3(12,7,3)*(2.0/75.0)*(parts.x+parts.y+parts.z);
}

#if defined(_LOBE_MOMENTS)
    TEXTURE2D(_MomentTable);
    SAMPLER(sampler_MomentTable);
#endif

// ════════════════════════════════════════════════════════════
//  EnvironmentMoments — cache only unedited preset shapes. Splicing
//  changes the body and gains, retaining the brushed peak and sheen.
// ════════════════════════════════════════════════════════════
void EnvironmentMoments(float4 shape, float2 xy, float nv,
                        out float4 a, out float4 d, out float4 e, out float4 h)
{
    a = d = e = h = 0;
    #if defined(_LOBE_MOMENTS)
        int preset = (int)_Preset;
        UNITY_BRANCH if (preset >= 0 && preset <= 5 && _PeakWidth == 1 && _SheenPower == 1
                         && all(_MomentTable_TexelSize.zw == float2(64,640)))
        {
            float theta = acos(saturate(nv))/acos(.06);
            float phi = atan2(abs(xy.y),max(abs(xy.x),1e-7))*(2/PI);
            float tile = preset == 5 ? 2 : preset;
            float2 pixel = .5 + saturate(float2(theta,phi))*float2(63,31);
            pixel.y += tile*128;
            float2 uv = pixel*_MomentTable_TexelSize.xy;
            const float2 stepUV = float2(0,32.0/640.0);
            a = SAMPLE_TEXTURE2D_LOD(_MomentTable,sampler_MomentTable,uv,0);
            d = SAMPLE_TEXTURE2D_LOD(_MomentTable,sampler_MomentTable,uv+stepUV,0);
            e = SAMPLE_TEXTURE2D_LOD(_MomentTable,sampler_MomentTable,uv+2*stepUV,0);
            h = SAMPLE_TEXTURE2D_LOD(_MomentTable,sampler_MomentTable,uv+3*stepUV,0);
        }
        else
    #endif
    {
        float4 code = log2(shape);
        EnvPeak(float4((code.xyz-float3(1,2,-1))*.5,2*abs(xy.x)-1),
                2*float2(abs(xy.y),nv)-1,a,d,e);
        EnvSheen(float2(code.w/3,2*nv-1),h);
    }
}

// ════════════════════════════════════════════════════════════
//  FilteredEnvironment — model inputs depend on shape and view only.
//  Directions are transformed back through the rotated material frame.
// ════════════════════════════════════════════════════════════
float3 FilteredEnvironment(LobeParams p, float3x3 frame, float3 v, float3 pos, float2 uv)
{
    float3 n = frame[2];
    float3 bodyAxis = mul(BodyAxisTS(),frame);
    float3 body = BodySky(bodyAxis,p.front,v.z,_FrontSharpness)
                + BodySky(-bodyAxis,p.back,v.z,_BackSharpness);
    float s, c;
    sincos(radians(_PeakRotation),s,c);
    float3 t = c*frame[0]+s*frame[1];
    float3 b = c*frame[1]-s*frame[0];
    float2 xy = mul(float2x2(c,s,-s,c),v.xy);
    float3x3 axes = float3x3(xy.x < 0 ? -t : t, xy.y < 0 ? -b : b, n);
    float4 a, d, e, h;
    EnvironmentMoments(p.shape,xy,v.z,a,d,e,h);
    float3 w = exp2(clamp(float3(a.x,d.x,e.x),-24,8))*p.gain.x/(p.shape.x*p.shape.y);
    // Enforce reflection symmetry at the axes to avoid seams from finite fitting error.
    float2 blend = saturate(abs(xy)/.035);
    float2 pair = lerp(w.xz, w.zx, .5*(1-blend.x));
    w.xz = pair;
    float3 middle = .5*(a.yzw+e.yzw*float3(-1,1,1));
    a.yzw = lerp(middle,a.yzw,blend.x);
    e.yzw = lerp(middle*float3(-1,1,1),e.yzw,blend.x);
    d.y *= blend.x;
    a.z *= blend.y;
    d.z *= blend.y;
    e.z *= blend.y;
    float3 peak = 0;
    // A fixed tangent split can create false anisotropy for near-circular peaks.
    bool split = _PeakSamples > 2 || (_PeakSamples < .5 && p.shape.y > 1.5*p.shape.x);
    UNITY_BRANCH if (!split)
    {
        float total = w.x+w.y+w.z;
        float3 mu = (w.x*a.yzw+w.y*d.yzw+w.z*e.yzw)/max(total,1e-12);
        peak = total*FilterSky(mul(mu,axes),pos,uv);
    }
    else
    {
        peak = w.x*FilterSky(mul(a.yzw,axes),pos,uv)
             + w.y*FilterSky(mul(d.yzw,axes),pos,uv)
             + w.z*FilterSky(mul(e.yzw,axes),pos,uv);
    }
    float3 along = (v.x*frame[0]+v.y*frame[1])/max(.035,length(v.xy));
    float3 sheen = p.gain.y*exp2(clamp(h.x,-24,8))*FilterSky(h.y*along+h.w*n,pos,uv);
    return body*max(0,_Gain.x)+peak*max(0,_Gain.y)+sheen*max(0,_Gain.z);
}

// ════════════════════════════════════════════════════════════
//  LobeEnvironment — only combine disjoint light sources.
// ════════════════════════════════════════════════════════════
float3 LobeEnvironment(LobeParams p, float3x3 frame, float3 v, float3 pos, float2 uv)
{
    float3 result = 0;
    UNITY_BRANCH if (_Sky > 6.5) result = RoutedSources(p,frame,v);
    else if (_Sky > 3.5) result = KnownWindow(p,frame,v);
    UNITY_BRANCH if ((_Sky < 3.5 || _Sky > 5.5) && _Sweep < 2.5)
        result += FilteredEnvironment(p,frame,v,pos,uv);
    return result;
}

// ════════════════════════════════════════════════════════════
//  EnvironmentSweep — T=X, B=Y, N=-Z. Vary view azimuth and cosine.
// ════════════════════════════════════════════════════════════
float3 EnvironmentSweep(float2 uv)
{
    float nv = .06+.94*uv.y;
    float s, c;
    sincos(2*PI*uv.x,s,c);
    float3 v = float3(float2(c,s)*sqrt(1-nv*nv),nv);
    float3x3 frame = float3x3(1,0,0, 0,1,0, 0,0,-1);
    if (_Sky > 6.5)
    {
        // Uniform solid angle for N. Permute the view independently of N.
        float y = 2*uv.y-1;
        float r = sqrt(1-y*y);
        float3 n = float3(r*s,y,-r*c);
        float3 t = float3(c,0,s);
        float2 q = frac(float2(5*uv.x+8*uv.y,3*uv.x+5*uv.y));
        nv = .06+.94*q.y;
        sincos(2*PI*q.x,s,c);
        v = float3(float2(c,s)*sqrt(1-nv*nv),nv);
        frame = float3x3(t,cross(n,t),n);
    }
    return LobeEnvironment(PrepareLobes(nv),frame,v,0,uv);
}
#endif
