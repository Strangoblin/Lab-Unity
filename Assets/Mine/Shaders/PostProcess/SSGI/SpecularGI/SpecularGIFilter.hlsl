// ═══════════════════════════════════════════════════════════════
//  SpecularGI Filter — geometry-aware spatial and temporal reconstruction.
// ═══════════════════════════════════════════════════════════════
#ifndef SPECULAR_GI_FILTER_INCLUDED
#define SPECULAR_GI_FILTER_INCLUDED

#include "Assets/Mine/Shaders/PostProcess/SSGI/SSGISpatialFilter.hlsl"

float SpecularGI_InverseDepthSigma(float centerDepth)
{
    // Preserve 0.5m sigma at near distances; scale proportionally at grazing/far depths.
    return rcp(max(0.5, centerDepth * 0.12));
}

float4 SpecularGI_SpatialResolve(float2 uv)
{
    float rawDepth;
    float3 centerNormal;
    if (!SpecularGI_Receiver(uv, rawDepth, centerNormal))
        return 0.0;

    float4 center = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0);
    // Deterministic mirror rays (roughness <= 0.02) have no VNDF noise; skipping wide stride-2 blur
    // preserves sharp reflections and avoids stamping single-texel silhouette misses across neighbors.
    float roughnessFactor = smoothstep(0.02, 0.08, _Roughness);
    float effectiveRadius = _SpatialRadius * roughnessFactor;
    if (effectiveRadius <= 0.001)
        return center;

    float centerDepth = SST_EyeDepth(rawDepth);
    centerNormal = normalize(centerNormal);
    float4 resolved = SSGISpatial_Resolve(uv, _BlitTexture_TexelSize.xy, effectiveRadius,
        centerDepth, centerNormal, SpecularGI_InverseDepthSigma(centerDepth), 32.0, false, center);
    resolved.a = center.a;
    return resolved;
}

float4 SpecularGI_Upsample(float2 uv)
{
    float rawDepth;
    float3 centerNormal;
    if (!SpecularGI_Receiver(uv, rawDepth, centerNormal))
        return 0.0;

    float centerDepth = SST_EyeDepth(rawDepth);
    float3 centerPosWS = SST_WorldPosition(uv, rawDepth);
    centerNormal = normalize(centerNormal);
    float planeSigma = max(0.25, centerDepth * 0.03);
    float2 pixel = uv * _BlitTexture_TexelSize.zw - 0.5;
    float2 basePixel = floor(pixel);
    float2 fraction = frac(pixel);
    float4 accumulated = 0.0;
    float totalWeight = 0.0;
    float4 bestSample = 0.0;
    float bestGuideWeight = -1.0;

    [unroll]
    for (int tap = 0; tap < 4; ++tap)
    {
        float2 offset = float2(tap & 1, tap >> 1);
        float2 sampleUV = (basePixel + offset + 0.5) * _BlitTexture_TexelSize.xy;
        if (any(sampleUV <= 0.0) || any(sampleUV >= 1.0))
            continue;

        float sampleRawDepth;
        float3 sampleNormal;
        if (!SpecularGI_Receiver(sampleUV, sampleRawDepth, sampleNormal))
            continue;

        float3 samplePosWS = SST_WorldPosition(sampleUV, sampleRawDepth);
        float planeDistance = abs(dot(samplePosWS - centerPosWS, centerNormal));
        float depthWeight = exp2(-planeDistance / planeSigma);
        float normalWeight = pow(saturate(dot(centerNormal, normalize(sampleNormal))), 32.0);
        float guideWeight = depthWeight * normalWeight;
        float2 bilinear = lerp(1.0 - fraction, fraction, offset);
        float weight = bilinear.x * bilinear.y * guideWeight;
        float4 sampleValue = SAMPLE_TEXTURE2D_X_LOD(
            _BlitTexture, sampler_PointClamp, sampleUV, 0);
        accumulated += sampleValue * weight;
        totalWeight += weight;
        if (guideWeight > bestGuideWeight)
        {
            bestGuideWeight = guideWeight;
            bestSample = sampleValue;
        }
    }

    if (totalWeight > 0.0001)
        return accumulated / totalWeight;
    if (bestGuideWeight >= 0.0)
        return bestSample;
    return SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0);
}

#endif
