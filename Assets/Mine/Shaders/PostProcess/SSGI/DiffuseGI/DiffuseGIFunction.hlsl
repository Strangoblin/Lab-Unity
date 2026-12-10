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
#if defined(DIFFUSE_GI_TRANSPARENT_DEPTH) && defined(SCREENSPACETRACEFUNCTION_HLSL_INCLUDED)
// Test the open segment to an opaque hit using the separate transparent layer.
bool DiffuseGI_TransparentBlocks(float3 originWS, float3 directionWS, float distance,
    ScreenTraceContext context, int stepCount)
{
    float bias = max(_GITraceParams.z, 0.001);
    RayStepRay ray;
    if (!RayStep_CreateRay(originWS, directionWS, float2(bias, distance - bias), ray))
        return false;

    RayStepProjectedRay projected;
    if (!RayStep_ProjectRay(ray, context.worldToView, context.viewToClip, context.uvScaleBias,
        context.clipPlanes, context.depthSize, projected))
        return false;

    float2 pixelSpan = abs(projected.pixelDelta) * (projected.progressRange.y - projected.progressRange.x);
    int steps = clamp((int)ceil(max(pixelSpan.x, pixelSpan.y)), 1, stepCount);
    RayStepDDAState start, increment;
    RayStep_CreateDDA(projected, steps, start, increment);
    [loop]
    for (int i = 0; i < steps; ++i)
    {
        RayStepDDAState end = start;
        RayStep_AdvanceDDA(end, increment, 1.0);
        float2 uv = (start.pixel + end.pixel) * (0.5 / context.depthSize);
        uv = uv * context.depthUvScaleBias.xy + context.depthUvScaleBias.zw;
        int2 pixel = clamp((int2)floor(uv * context.depthTextureSize), 0, (int2)context.depthTextureSize - 1);
        float depth = LOAD_TEXTURE2D_X(_GITransparentDepthTexture, pixel).r;
        if (SST_IsSurface(depth))
        {
            float eye = SST_EyeDepth(depth);
            float a = start.weightedEyeDepth / start.reciprocalW;
            float b = end.weightedEyeDepth / end.reciprocalW;
            float epsilon = min(0.01, max(0.001, eye * 0.0005));
            if (eye >= min(a, b) - epsilon && eye <= max(a, b) + epsilon)
                return true;
        }
        start = end;
    }
    return false;
}
#endif

float4 DiffuseGI_Gather(float2 uv)
{
    float rawDepth = SST_SampleDepth(uv);
    float3 normalWS = DiffuseGI_SampleNormal(uv);
    if (!SST_IsSurface(rawDepth) || dot(normalWS, normalWS) < 0.25)
        return 0.0;
    normalWS = normalize(normalWS);
    float3 originWS = SST_WorldPosition(uv, rawDepth) + normalWS * _GITraceParams.z;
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
        #if defined(DIFFUSE_GI_TRANSPARENT_DEPTH) && defined(SCREENSPACETRACEFUNCTION_HLSL_INCLUDED)
        if (DiffuseGI_TransparentBlocks(originWS, directionWS, hit.distance, traceContext, stepCount))
            continue;
        #endif
        float2 edge = abs(hit.uv * 2.0 - 1.0);
        float confidence = saturate(1.0 - pow(max(edge.x, edge.y), 4.0));
        float attenuation = rcp(1.0 + hit.distance * hit.distance * max(_GITraceParams.w, 0.0));
        float3 radiance = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, hit.uv, 0).rgb;
        sum += float4(max(radiance, 0.0) * confidence * attenuation, confidence);
    }
    return sum / rayCount;
}

// ════════════════════════════════════════════════════════════════
//  Guide weight — eye-depth and world-normal rejection, independent of alpha.
// ════════════════════════════════════════════════════════════════
float DiffuseGI_GuideWeight(float2 sampleUV, float centerDepth, float3 centerNormal)
{
    float rawDepth = SST_SampleDepth(sampleUV);
    float3 sampleNormal = DiffuseGI_SampleNormal(sampleUV);
    if (!SST_IsSurface(rawDepth) || dot(sampleNormal, sampleNormal) < 0.25)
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
    float rawDepth = SST_SampleDepth(uv);
    float3 normalWS = DiffuseGI_SampleNormal(uv);
    if (!SST_IsSurface(rawDepth) || dot(normalWS, normalWS) < 0.25)
        return 0.0;
    normalWS = normalize(normalWS);
    float centerDepth = SST_EyeDepth(rawDepth);
    return SSGISpatial_Resolve(uv, _GISourceSize.xy, _GIFilterParams.z,
        centerDepth, normalWS, 2.0, 32.0, true, 0.0);
}

// ════════════════════════════════════════════════════════════════
//  Resolve — depth/normal-guided four-tap upsample, zero if no compatible guide.
// ════════════════════════════════════════════════════════════════
float4 DiffuseGI_Resolve(float2 uv)
{
    float rawDepth = SST_SampleDepth(uv);
    float3 normalWS = DiffuseGI_SampleNormal(uv);
    if (!SST_IsSurface(rawDepth) || dot(normalWS, normalWS) < 0.25)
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
        float2 bilinear = lerp(1.0 - fraction, fraction, offset);
        float weight = bilinear.x * bilinear.y * DiffuseGI_GuideWeight(sampleUV, centerDepth, normalWS);
        sum += SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, sampleUV, 0) * weight;
        totalWeight += weight;
    }
    return totalWeight > 0.0001 ? sum / totalWeight : 0.0;
}

#endif
