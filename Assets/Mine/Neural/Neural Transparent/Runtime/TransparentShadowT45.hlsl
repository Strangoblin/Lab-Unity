// ════════════════════════════════════════════════════════════
//  TransparentShadowT45.hlsl — T4.5 升级版透明投影与混合神经焦散接收库
//
//  在 T4 既有 5 项全局契约基础上消费两项新增管线信号：
//    1. _TransparentShadowDepthTexture (RG16F): R = zFront, G = 1 - zBack（零新增 RT）
//    2. _TransparentCausticTexture (RGBA16F): Compute 前向双面折射焦散累加图
//  经 3 尺度采样 + T45CausticFilterNetwork (16->24->24->4) 实现自适应降噪与非局部焦散合成。
// ════════════════════════════════════════════════════════════
#ifndef NEURAL_TRANSPARENT_SHADOW_T45_INCLUDED
#define NEURAL_TRANSPARENT_SHADOW_T45_INCLUDED

#include "TransparentShadowT4.hlsl"
#include "T45CausticWeights.hlsl"

TEXTURE2D(_TransparentCausticTexture);
SAMPLER(sampler_TransparentCausticTexture);

// ════════════════════════════════════════════════════════════
//  TransparentShadowT45_BlurDisk — 9-Tap 磁盘滤波（与 Python _blur_disk 同权重）
// ════════════════════════════════════════════════════════════
float3 TransparentShadowT45_BlurDisk(float2 uv, float radiusUV)
{
    float r = radiusUV;
    float rd = radiusUV * 0.70710678;
    float3 acc = 0.20 * SAMPLE_TEXTURE2D_LOD(_TransparentCausticTexture, sampler_TransparentCausticTexture, uv, 0).rgb;
    acc += 0.12 * SAMPLE_TEXTURE2D_LOD(_TransparentCausticTexture, sampler_TransparentCausticTexture, saturate(uv + float2(-r, 0.0)), 0).rgb;
    acc += 0.12 * SAMPLE_TEXTURE2D_LOD(_TransparentCausticTexture, sampler_TransparentCausticTexture, saturate(uv + float2( r, 0.0)), 0).rgb;
    acc += 0.12 * SAMPLE_TEXTURE2D_LOD(_TransparentCausticTexture, sampler_TransparentCausticTexture, saturate(uv + float2(0.0, -r)), 0).rgb;
    acc += 0.12 * SAMPLE_TEXTURE2D_LOD(_TransparentCausticTexture, sampler_TransparentCausticTexture, saturate(uv + float2(0.0,  r)), 0).rgb;
    acc += 0.08 * SAMPLE_TEXTURE2D_LOD(_TransparentCausticTexture, sampler_TransparentCausticTexture, saturate(uv + float2(-rd, -rd)), 0).rgb;
    acc += 0.08 * SAMPLE_TEXTURE2D_LOD(_TransparentCausticTexture, sampler_TransparentCausticTexture, saturate(uv + float2(-rd,  rd)), 0).rgb;
    acc += 0.08 * SAMPLE_TEXTURE2D_LOD(_TransparentCausticTexture, sampler_TransparentCausticTexture, saturate(uv + float2( rd, -rd)), 0).rgb;
    acc += 0.08 * SAMPLE_TEXTURE2D_LOD(_TransparentCausticTexture, sampler_TransparentCausticTexture, saturate(uv + float2( rd,  rd)), 0).rgb;
    return acc;
}

// ════════════════════════════════════════════════════════════
//  TransparentShadowT45_RawSplat — 原始非局部前向 Splat（对照用）
// ════════════════════════════════════════════════════════════
float3 TransparentShadowT45_RawSplat(float3 positionWS)
{
    if (_TransparentShadowDepth.z < 0.5)
        return float3(1.0, 1.0, 1.0);

    float3 pLS = mul(_TransparentShadowWorldToLight, float4(positionWS, 1.0)).xyz;
    float2 uv = TransparentShadowT4_ProjectUV(pLS.xy);
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return float3(1.0, 1.0, 1.0);

    float3 s0 = SAMPLE_TEXTURE2D_LOD(_TransparentCausticTexture, sampler_TransparentCausticTexture, uv, 0).rgb;
    return clamp(s0, 0.0, 6.0);
}

// ════════════════════════════════════════════════════════════
//  TransparentShadowT45_HybridCaustic — T4.5 RG16F + Splat + 神经焦散滤波
// ════════════════════════════════════════════════════════════
float3 TransparentShadowT45_HybridCaustic(float3 positionWS, float causticTexelUV)
{
    if (_TransparentShadowDepth.z < 0.5)
        return float3(1.0, 1.0, 1.0);

    float3 pLS = mul(_TransparentShadowWorldToLight, float4(positionWS, 1.0)).xyz;
    float2 uv = TransparentShadowT4_ProjectUV(pLS.xy);
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return float3(1.0, 1.0, 1.0);

    float4 colC = SAMPLE_TEXTURE2D_LOD(_TransparentShadowColorTexture, sampler_TransparentShadowColorTexture, uv, 0);
    float2 rgC = SAMPLE_TEXTURE2D_LOD(_TransparentShadowDepthTexture, sampler_TransparentShadowDepthTexture, uv, 0).rg;
    float pointDepth = TransparentShadowT4_NormalizeDepth(pLS.z);
    float mC = (rgC.x < 0.995 && pointDepth > rgC.x + _TransparentShadowDepth.w) ? 1.0 : 0.0;

    // 3-scale caustic splat reads (exact match to Python training at 64-grid equivalent spacing)
    float3 s0 = SAMPLE_TEXTURE2D_LOD(_TransparentCausticTexture, sampler_TransparentCausticTexture, uv, 0).rgb;
    float3 s1 = TransparentShadowT45_BlurDisk(uv, causticTexelUV * 2.0);
    float3 s2 = TransparentShadowT45_BlurDisk(uv, causticTexelUV * 6.0);

    float l0 = dot(s0, float3(0.3333333, 0.3333333, 0.3333333));
    float l1 = dot(s1, float3(0.3333333, 0.3333333, 0.3333333));
    float l2 = dot(s2, float3(0.3333333, 0.3333333, 0.3333333));

    // Fast early out in clean lit background with no caustic deviation from unit direct light
    if (mC < 0.5 && abs(l0 - 1.0) < 0.015 && abs(l2 - 1.0) < 0.015)
        return float3(1.0, 1.0, 1.0);

    // Check optical tags; backward compatible with legacy ColoredGlass (a <= 1.0) and crisp thin films (lensPower < 0.02)
    float lensPower, dispNorm, roughNorm;
    bool isT45 = TransparentShadowT4_UnpackOptics(colC.a, lensPower, dispNorm, roughNorm);
    if (mC > 0.5 && (!isT45 || lensPower < 0.02))
        return colC.rgb;

    // If outside caster shadow (non-local caustic wing), borrow nearest neighbor optics if needed
    float2 du = float2(causticTexelUV * 2.0, 0.0);
    float2 dv = float2(0.0, causticTexelUV * 2.0);
    float dL = SAMPLE_TEXTURE2D_LOD(_TransparentShadowDepthTexture, sampler_TransparentShadowDepthTexture, saturate(uv - du), 0).r;
    float dR = SAMPLE_TEXTURE2D_LOD(_TransparentShadowDepthTexture, sampler_TransparentShadowDepthTexture, saturate(uv + du), 0).r;
    float dD = SAMPLE_TEXTURE2D_LOD(_TransparentShadowDepthTexture, sampler_TransparentShadowDepthTexture, saturate(uv - dv), 0).r;
    float dU = SAMPLE_TEXTURE2D_LOD(_TransparentShadowDepthTexture, sampler_TransparentShadowDepthTexture, saturate(uv + dv), 0).r;
    float nbrCov = 0.25 * (
        ((dL < 0.995 && pointDepth > dL + _TransparentShadowDepth.w) ? 1.0 : 0.0) +
        ((dR < 0.995 && pointDepth > dR + _TransparentShadowDepth.w) ? 1.0 : 0.0) +
        ((dD < 0.995 && pointDepth > dD + _TransparentShadowDepth.w) ? 1.0 : 0.0) +
        ((dU < 0.995 && pointDepth > dU + _TransparentShadowDepth.w) ? 1.0 : 0.0)
    );

    float zSpan = max(_TransparentShadowDepth.y - _TransparentShadowDepth.x, 1e-4);
    float zFront = _TransparentShadowDepth.x + rgC.x * zSpan;
    float zBack = _TransparentShadowDepth.x + (1.0 - rgC.y) * zSpan;
    float thick = mC > 0.5 ? max(zBack - zFront, 0.0) : 0.0;
    float dzPx = mC > 0.5 ? max(pLS.z - zBack, 0.0) : 0.0;

    float spike = abs(l0 - l1) / max(l1 + 0.15, 0.15);
    float spread = abs(l1 - l2) / max(l2 + 0.15, 0.15);
    float chromaRB = (s1.b - s1.r) / max(l1 + 0.15, 0.15);
    float tLum = dot(colC.rgb, float3(0.3333333, 0.3333333, 0.3333333));
    float roughBlur = roughNorm * roughNorm * dzPx;

    float asinhL0 = log(l0 + sqrt(l0 * l0 + 1.0)) * 0.4;
    float asinhL1 = log(l1 + sqrt(l1 * l1 + 1.0)) * 0.4;
    float asinhL2 = log(l2 + sqrt(l2 * l2 + 1.0)) * 0.4;
    float lm = max(l0, l2);
    float asinhLm = log(lm + sqrt(lm * lm + 1.0)) * 0.4;

    float4 f0 = float4(asinhL0, asinhL1, asinhL2, tanh(spike));
    float4 f1 = float4(tanh(spread), tanh(chromaRB), mC, nbrCov);
    float4 f2 = float4(thick / (1.0 + thick), dzPx / (1.0 + dzPx), roughBlur / (0.25 + roughBlur), tLum);
    float4 f3 = float4(lensPower, dispNorm, roughNorm, asinhLm);

    float4 raw = T45CausticFilterNetwork(f0, f1, f2, f3);
    float mLog = max(raw.x, max(raw.y, raw.z));
    float3 ew = exp(raw.xyz - mLog);
    float3 w = ew / max(ew.x + ew.y + ew.z, 1e-6);

    float3 cf = w.x * s0 + w.y * s1 + w.z * s2;
    float cal = exp(clamp(raw.w, -0.45, 0.45));
    return clamp(cf * cal, 0.0, 6.0);
}

#endif
