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
    float centerRoughness = SpecularGI_SampleRoughness(uv);
    // Deterministic mirror rays (roughness <= 0.02) have no VNDF noise; skipping wide stride-2 blur
    // preserves sharp reflections and avoids stamping single-texel silhouette misses across neighbors.
    float roughnessFactor = smoothstep(0.02, 0.08, centerRoughness);
    float effectiveRadius = _SpatialRadius * roughnessFactor;
    if (effectiveRadius <= 0.001)
        return center;

    float centerDepth = SST_EyeDepth(rawDepth);
    centerNormal = normalize(centerNormal);
    float invDepthSigma = SpecularGI_InverseDepthSigma(centerDepth);

    if (_SSGIEnvFlags.z > 0.5)
    {
        float4 accumulated = 0.0;
        float totalWeight = 0.0;
        [unroll]
        for (int sampleY = -2; sampleY <= 2; ++sampleY)
        {
            [unroll]
            for (int sampleX = -2; sampleX <= 2; ++sampleX)
            {
                float2 offset = float2(sampleX, sampleY);
                float2 sampleUV = saturate(uv + offset * _BlitTexture_TexelSize.xy * effectiveRadius);
                float sampleRawDepth;
                float3 sampleNormal;
                if (!SpecularGI_Receiver(sampleUV, sampleRawDepth, sampleNormal))
                    continue;
                float4 sampleValue = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, sampleUV, 0);
                float sampleDepth = SST_EyeDepth(sampleRawDepth);
                float sampleRoughness = SpecularGI_SampleRoughness(sampleUV);
                float depthWeight = exp2(-abs(sampleDepth - centerDepth) * invDepthSigma);
                float normalWeight = pow(saturate(dot(centerNormal, sampleNormal)), 32.0);
                float roughWeight = exp2(-abs(sampleRoughness - centerRoughness) * 16.0);
                float spatialWeight = rcp(1.0 + dot(offset, offset));
                float weight = depthWeight * normalWeight * roughWeight * spatialWeight;
                accumulated += sampleValue * weight;
                totalWeight += weight;
            }
        }
        float4 resolvedBilateral = totalWeight > 0.0001 ? accumulated / totalWeight : center;
        resolvedBilateral.a = center.a;
        return resolvedBilateral;
    }

    float4 resolved = SSGISpatial_Resolve(uv, _BlitTexture_TexelSize.xy, effectiveRadius,
        centerDepth, centerNormal, invDepthSigma, 32.0, false, center);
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
    bool useRoughBilateral = _SSGIEnvFlags.z > 0.5;
    float centerRoughness = useRoughBilateral ? SpecularGI_SampleRoughness(uv) : _Roughness;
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
        float roughWeight = useRoughBilateral
            ? exp2(-abs(SpecularGI_SampleRoughness(sampleUV) - centerRoughness) * 16.0)
            : 1.0;
        float guideWeight = depthWeight * normalWeight * roughWeight;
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
