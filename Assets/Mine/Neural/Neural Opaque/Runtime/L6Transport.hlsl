#ifndef NEURAL_L6_TRANSPORT_INCLUDED
#define NEURAL_L6_TRANSPORT_INCLUDED
#include "L6Weights.hlsl"
#include "L6Codes.hlsl"
#include "SlabTransport.hlsl" // SlabStyleCosine only.

// ════════════════════════════════════════════════════════════
//  LobeParamsL6 — strictly view-independent material parameters:
//  two signed symmetric 3x3 Bernstein factors (front/back),
//  squared peak & sheen gains, inverse microsurface slopes (invAx, invAy)
//  and sheen power.
// ════════════════════════════════════════════════════════════
struct LobeParamsL6
{
    float3 frontDiag;
    float3 frontOff;
    float3 backDiag;
    float3 backOff;
    float2 gain;
    float3 shape;
};

LobeParamsL6 UnpackLobesL6(float4 p0, float4 p1, float4 p2, float4 p3, float4 p4)
{
    LobeParamsL6 p;
    p.frontDiag = p0.xyz;
    p.frontOff = float3(p0.w, p1.xy);
    p.backDiag = float3(p1.zw, p2.x);
    p.backOff = p2.yzw;
    p.gain = p3.xy * p3.xy;
    p.shape = exp2(clamp(float3(p3.zw, p4.x), -5.0, 4.0)) * float3(3.0, 3.0, 1.0);
    return p;
}

// ════════════════════════════════════════════════════════════
//  DecodeLobesL6 — view-independent decoder for custom 4D codes.
// ════════════════════════════════════════════════════════════
LobeParamsL6 DecodeLobesL6(float4 code)
{
    float4 p0, p1, p2, p3, p4;
    L6Decode(code, p0, p1, p2, p3, p4);
    return UnpackLobesL6(p0, p1, p2, p3, p4);
}

// ════════════════════════════════════════════════════════════
//  DecodePresetL6 — zero-MLP fast path for fixed presets 0..4.
//  Bit-exact parity with DecodeLobesL6(L6Preset(index)).
// ════════════════════════════════════════════════════════════
LobeParamsL6 DecodePresetL6(int index)
{
    float4 p0, p1, p2, p3, p4;
    L6PresetRaw(index, p0, p1, p2, p3, p4);
    return UnpackLobesL6(p0, p1, p2, p3, p4);
}

// ════════════════════════════════════════════════════════════
//  EvaluateLobesL6 — strictly reciprocal physical closure in local TBN.
//  Body uses symmetric Bernstein quadratic form; Peak uses exact
//  anisotropic height-correlated Smith GGX; Sheen uses reciprocal
//  microfiber visibility. True un-clamped view/light geometry is kept.
// ════════════════════════════════════════════════════════════
float3 EvaluateLobesL6(LobeParamsL6 p, float3 l, float3 v, float bodyCosine, float2 peakAxis, float f0)
{
    float a = abs(bodyCosine);
    float nv = saturate(v.z);
    float tu = sqrt(a);
    float tv = sqrt(nv);
    float3 bu = float3((1.0 - tu) * (1.0 - tu), 2.0 * tu * (1.0 - tu), tu * tu);
    float3 bv = float3((1.0 - tv) * (1.0 - tv), 2.0 * tv * (1.0 - tv), tv * tv);
    float3 diag = bodyCosine >= 0.0 ? p.frontDiag : p.backDiag;
    float3 off = bodyCosine >= 0.0 ? p.frontOff : p.backOff;
    float s = dot(diag, bu * bv)
            + off.x * (bu.x * bv.y + bu.y * bv.x)
            + off.y * (bu.x * bv.z + bu.z * bv.x)
            + off.z * (bu.y * bv.z + bu.z * bv.y);
    float body = s * s * a / max(1e-4, a + nv);

    float3 h = v + l;
    float hLen = max(length(h), 1e-6);
    h /= hLen;
    float u = saturate(l.z);
    float vh = saturate(dot(v, h));
    float oneMinusVH = 1.0 - vh;
    float oneMinusVH2 = oneMinusVH * oneMinusVH;
    float f = f0 + (1.0 - f0) * (oneMinusVH2 * oneMinusVH2 * oneMinusVH);

    // Rotate tangent frame for anisotropic peak NDF and Smith masking-shadowing together.
    float2 perpAxis = float2(-peakAxis.y, peakAxis.x);
    float2 hRot = float2(dot(h.xy, peakAxis), dot(h.xy, perpAxis));
    float2 vRot = float2(dot(v.xy, peakAxis), dot(v.xy, perpAxis));
    float2 lRot = float2(dot(l.xy, peakAxis), dot(l.xy, perpAxis));
    float2 slope = hRot * p.shape.xy;
    float d = dot(slope, slope) + h.z * h.z;
    float density = (p.shape.x * p.shape.y) / max(1e-8, d * d);
    float2 viewXY = v.z < 0.0 ? normalize(vRot + float2(1e-12, 0.0)) : vRot;
    float projV = length(float3(viewXY / p.shape.xy, nv));
    float projL = length(float3(lRot / p.shape.xy, u));
    float smith = max(1e-8, 2.0 * (u * projV + nv * projL));
    float peak = p.gain.x * density * f * u / smith;

    float sin2H = max(1.0 - h.z * h.z, 1.0 / 128.0);
    float sheen = p.gain.y * pow(sin2H, p.shape.z) * f * u / max(1e-5, 4.0 * (u + nv - u * nv));
    return float3(body, peak, sheen);
}
#endif
