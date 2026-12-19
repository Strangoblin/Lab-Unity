// ════════════════════════════════════════════════════════════════
//  DiffuseGI — cosine hemisphere gather and geometry-guided spatial filtering.
// ════════════════════════════════════════════════════════════════
#ifndef DIFFUSE_GI_FUNCTION_INCLUDED
#define DIFFUSE_GI_FUNCTION_INCLUDED

#include "Assets/Mine/Special/HLSL/MathProcessor.hlsl"
#include "Assets/Mine/Shaders/PostProcess/SSGI/SSGISpatialFilter.hlsl"

// ════════════════════════════════════════════════════════════════
//  Normal sample — explicit mip zero with URP stereo UVs and oct decoding.
// ════════════════════════════════════════════════════════════════
float3 DiffuseGI_SampleNormal(float2 uv)
{
    uv = ClampAndScaleUVForBilinear(UnityStereoTransformScreenSpaceTex(uv), _CameraNormalsTexture_TexelSize.xy);
    float3 normalWS = SAMPLE_TEXTURE2D_X_LOD(_CameraNormalsTexture, sampler_PointClamp, uv, 0).xyz;
    #if defined(_GBUFFER_NORMALS_OCT)
        float2 octNormalWS = Unpack888ToFloat2(normalWS) * 2.0 - 1.0;
        normalWS = UnpackNormalOctQuadEncode(octNormalWS);
    #endif
    return normalWS;
}

bool DiffuseGI_Receiver(float2 uv, out float rawDepth, out float3 normalWS)
{
    float opaqueRaw = SST_SampleDepth(uv);
    float3 opaqueNormal = DiffuseGI_SampleNormal(uv);
#if defined(SSGI_TRANSPARENT_TRACE_INCLUDED) && defined(SCREEN_SPACE_TRACE_INCLUDED)
    bool selected = SSGI_SelectReceiver(uv, opaqueRaw, opaqueNormal, rawDepth, normalWS);
#else
    rawDepth = opaqueRaw;
    normalWS = opaqueNormal;
    bool selected = SST_IsSurface(opaqueRaw);
#endif
    return selected && SST_IsSurface(rawDepth) && dot(normalWS, normalWS) > 0.25;
}

// ════════════════════════════════════════════════════════════════
//  Pixel rotation with frame sequence when temporal history is active.
// ════════════════════════════════════════════════════════════════
float2 DiffuseGI_Noise(float2 pixel)
{
    uint2 cell = (uint2)pixel & 7u;
    uint first = ((cell.x & 1u) << 5) | ((cell.y & 1u) << 4)
        | ((cell.x & 2u) << 2) | ((cell.y & 2u) << 1)
        | ((cell.x & 4u) >> 1) | ((cell.y & 4u) >> 2);
    uint second = (cell.x & 1u) * 32u ^ (cell.y & 1u) * 48u
        ^ ((cell.x >> 1) & 1u) * 40u ^ ((cell.y >> 1) & 1u) * 60u
        ^ ((cell.x >> 2) & 1u) * 34u ^ ((cell.y >> 2) & 1u) * 51u;
    float2 spatial = float2(first, second) * (1.0 / 64.0);
    float2 scramble = Hash_FracGrid22(floor(pixel * (1.0 / 8.0)));
    return frac(spatial + scramble
        + float2(_DiffuseGIFrameIndex * 0.75487766, _DiffuseGIFrameIndex * 0.5698403));
}

// ════════════════════════════════════════════════════════════════
//  Cosine hemisphere — orthonormal world frame around the receiver normal.
// ════════════════════════════════════════════════════════════════
float3 DiffuseGI_Direction(float2 xi, float3 normalWS)
{
    float3 referenceAxis = abs(normalWS.z) < 0.999 ? float3(0, 0, 1) : float3(0, 1, 0);
    float3 tangentWS = normalize(cross(referenceAxis, normalWS));
    float3 bitangentWS = cross(normalWS, tangentWS);
    float radius = sqrt(xi.x);
    float angle = TWO_PI * xi.y;
    return tangentWS * (radius * cos(angle)) + bitangentWS * (radius * sin(angle))
        + normalWS * sqrt(max(1.0 - xi.x, 0.0));
}

// ════════════════════════════════════════════════════════════════
//  Gather — average all rays (including misses); alpha stores confidence only.
// ════════════════════════════════════════════════════════════════
float4 DiffuseGI_Gather(float2 uv)
{
    float2 sampleUV = SST_SnapToDepthPixelCenter(uv);
    float rawDepth;
    float3 normalWS;
    if (!DiffuseGI_Receiver(sampleUV, rawDepth, normalWS))
        return 0.0;
    normalWS = normalize(normalWS);
    float3 positionWS = SST_WorldPosition(sampleUV, rawDepth);
    float3 viewDirectionWS = unity_OrthoParams.w > 0.5
        ? -UNITY_MATRIX_V[2].xyz
        : -GetWorldSpaceNormalizeViewDir(positionWS);
    float3 originWS = SST_OffsetTraceOrigin(
        positionWS, normalWS, viewDirectionWS, SST_EyeDepth(rawDepth), _GITraceParams.z);
    float2 rotation = DiffuseGI_Noise(floor(uv * _GISourceSize.zw));
    float4 sum = 0.0;
    #if defined(DIFFUSE_GI_LOW)
        int rayCount = 4;
        int stepCount = 24;
    #elif defined(DIFFUSE_GI_MEDIUM)
        int rayCount = 6;
        int stepCount = 48;
    #elif defined(DIFFUSE_GI_HIGH)
        int rayCount = 8;
        int stepCount = 64;
    #else
        int rayCount = clamp(_GIRayCount, 1, 8);
        int stepCount = _GIStepCount;
    #endif
    #if defined(SCREENSPACETRACEFUNCTION_HLSL_INCLUDED)
        ScreenTraceContext traceContext = SST_CreateTraceContext();
        ScreenTraceConfig traceConfig = SST_CreateTraceConfig(_GITraceParams.y, stepCount);
    #endif
    [loop]
    for (int rayIndex = 0; rayIndex < rayCount; ++rayIndex)
    {
        float2 xi = float2((rayIndex + rotation.x) / rayCount,
            frac(rayIndex * 0.61803398875 + rotation.y));
        float3 directionWS = DiffuseGI_Direction(xi, normalWS);
        ScreenSpaceTraceHit hit;
        #if defined(SCREENSPACETRACEFUNCTION_HLSL_INCLUDED)
            bool found = SST_TracePrepared(originWS, directionWS, _GITraceParams.x, traceContext, traceConfig, hit);
        #else
            bool found = SST_Trace(originWS, directionWS, _GITraceParams.x, _GITraceParams.y, stepCount, hit);
        #endif
        if (!found)
            continue;
        float3 hitNormalWS = DiffuseGI_SampleNormal(hit.uv);
        // 背面剔除只对不透明闭合物生效；薄壳（_CameraNormalsTexture.a == -1）退回纯深度判据。
        if (hit.distance < _GITraceParams.z
            || (SST_HitSurfaceIsClosed(hit.uv) && dot(hitNormalWS, -directionWS) <= 0.0))
            continue;
        #if defined(SSGI_TRANSPARENT_DEPTH) && defined(SCREENSPACETRACEFUNCTION_HLSL_INCLUDED)
        float bias = max(_GITraceParams.z, 0.001);
        if (SSGI_TraceTransparent(originWS, directionWS, bias, hit.distance - bias, traceContext,
            stepCount))
            continue;
        #endif
        float2 edge = abs(hit.uv * 2.0 - 1.0);
        float confidence = saturate(1.0 - pow(max(edge.x, edge.y), 4.0));
        float attenuation = rcp(1.0 + hit.distance * hit.distance * max(_GITraceParams.w, 0.0));
        float3 radiance = SST_ClampAndSanitizeColor(
            SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, hit.uv, 0).rgb, 32.0);
        sum += float4(radiance * confidence * attenuation, confidence);
    }
    return sum / rayCount;
}

// ════════════════════════════════════════════════════════════════
//  Guide weight — eye-depth and world-normal rejection, independent of alpha.
// ════════════════════════════════════════════════════════════════
float DiffuseGI_GuideWeight(float2 sampleUV, float centerDepth, float3 centerNormal)
{
    float rawDepth;
    float3 sampleNormal;
    if (!DiffuseGI_Receiver(sampleUV, rawDepth, sampleNormal))
        return 0.0;
    float depthDifference = abs(SST_EyeDepth(rawDepth) - centerDepth);
    float depthWeight = exp2(-depthDifference / max(_GIFilterParams.x, 0.0001));
    float normalWeight = pow(saturate(dot(centerNormal, normalize(sampleNormal))), max(_GIFilterParams.y, 1.0));
    return depthWeight * normalWeight;
}

// ════════════════════════════════════════════════════════════════
//  Spatial resolve — shared Specular-style wide radiance reconstruction.
// ════════════════════════════════════════════════════════════════
float4 DiffuseGI_SpatialResolve(float2 uv)
{
    float rawDepth;
    float3 normalWS;
    if (!DiffuseGI_Receiver(uv, rawDepth, normalWS))
        return 0.0;
    normalWS = normalize(normalWS);
    float centerDepth = SST_EyeDepth(rawDepth);
    return SSGISpatial_Resolve3x3(uv, _GISourceSize.xy, _GIFilterParams.z,
        centerDepth, normalWS, 2.0, 32.0, true, 0.0);
}

// ════════════════════════════════════════════════════════════════
//  Resolve — depth/normal-guided four-tap upsample, zero if no compatible guide.
// ════════════════════════════════════════════════════════════════
float4 DiffuseGI_Resolve(float2 uv)
{
    float rawDepth;
    float3 normalWS;
    if (!DiffuseGI_Receiver(uv, rawDepth, normalWS))
        return 0.0;
    normalWS = normalize(normalWS);
    float centerDepth = SST_EyeDepth(rawDepth);
    float2 pixel = uv * _GISourceSize.zw - 0.5;
    float2 basePixel = floor(pixel);
    float2 fraction = frac(pixel);
    float4 sum = 0.0;
    float totalWeight = 0.0;
    [unroll]
    for (int tap = 0; tap < 4; ++tap)
    {
        float2 offset = float2(tap & 1, tap >> 1);
        float2 sampleUV = (basePixel + offset + 0.5) * _GISourceSize.xy;
        if (any(sampleUV <= 0.0) || any(sampleUV >= 1.0))
            continue;
        float4 sampleValue = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, sampleUV, 0);
        if (sampleValue.a < 0.0)
            continue;
        float2 bilinear = lerp(1.0 - fraction, fraction, offset);
        float weight = bilinear.x * bilinear.y * DiffuseGI_GuideWeight(sampleUV, centerDepth, normalWS);
        sum += sampleValue * weight;
        totalWeight += weight;
    }
    return totalWeight > 0.0001 ? sum / totalWeight : 0.0;
}

#endif
