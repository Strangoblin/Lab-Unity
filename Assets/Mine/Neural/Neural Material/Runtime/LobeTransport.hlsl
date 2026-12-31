#ifndef NEURAL_LOBE_TRANSPORT_INCLUDED
#define NEURAL_LOBE_TRANSPORT_INCLUDED
#include "L4Weights.hlsl"
#include "SlabTransport.hlsl" // SlabStyleCosine only. The L3 decoder is unused.

// ════════════════════════════════════════════════════════════
//  LobeParams — six signed body controls, squared peak and sheen gains,
//  two inverse slope widths, masking factor and sheen exponent.
// ════════════════════════════════════════════════════════════
struct LobeParams
{
    float3 front;
    float3 back;
    float2 gain;
    float4 shape;
};

// ════════════════════════════════════════════════════════════
//  DecodeLobes — no light direction or family index enters the network.
// ════════════════════════════════════════════════════════════
LobeParams DecodeLobes(float4 code, float nv)
{
    float4 a, b, c;
    L4Decode(code, nv, a, b, c);
    LobeParams p;
    p.front = a.xyz;
    p.back = float3(a.w, b.xy);
    p.gain = b.zw*b.zw;
    p.shape = exp2(clamp(c, -5.0, 4.0))*float4(3, 3, 0.3, 1);
    return p;
}

// ════════════════════════════════════════════════════════════
//  EvaluateLobes — local TBN, light and view point out of the surface.
//  Only the body sees the artistic cosine. Rotate peak slopes only, so
//  sheen and the half vector are independent of the highlight orientation.
// ════════════════════════════════════════════════════════════
float3 EvaluateLobes(LobeParams p, float3 l, float3 v, float bodyCosine, float2 peakAxis)
{
    float a = abs(bodyCosine);
    float t = sqrt(a);
    float3 c = bodyCosine >= 0 ? p.front : p.back;
    float b = dot(c, float3((1-t)*(1-t), 2*t*(1-t), t*t));
    float body = b*b*a/(max(.06,a)+v.z);

    float3 h = v+l;
    float len = max(length(h), 1e-6);
    h /= len;
    float u = saturate(l.z);
    float2 slope = float2(dot(h.xy,peakAxis),dot(h.xy,float2(-peakAxis.y,peakAxis.x)))*p.shape.xy;
    float d = dot(slope,slope)+h.z*h.z;
    float peak = p.gain.x/((u+(1-u)*p.shape.z)*max(1e-7,d*d));
    float sheen = p.gain.y*pow(max(1-h.z*h.z, 1.0/128.0),p.shape.w)/(u+v.z-u*v.z);
    float g = saturate(1-.5*len);
    float f = .45+.55*g*g*g*g*g;
    return float3(body, u*f*peak, u*f*sheen);
}
#endif
