// ════════════════════════════════════════════════════════════════
//  Sample TransparentFeature occlusion depth along the open ray segment.
//  Include after ScreenSpaceTrace.hlsl in the ray-tracing passes.
// ════════════════════════════════════════════════════════════════
#ifndef SSGI_TRANSPARENT_TRACE_INCLUDED
#define SSGI_TRANSPARENT_TRACE_INCLUDED

#if defined(SSGI_TRANSPARENT_DEPTH) && defined(SCREEN_SPACE_TRACE_INCLUDED)
TEXTURE2D_X_FLOAT(_SSGITransparentDepth);
#endif
#if defined(SSGI_TRANSPARENT_NORMAL) && defined(SCREEN_SPACE_TRACE_INCLUDED)
TEXTURE2D_X_FLOAT(_SSGITransparentNormal);
#endif

#if defined(SCREEN_SPACE_TRACE_INCLUDED)
// Transparent surface wins the receiver mask when it is in front of the opaque depth.
bool SSGI_SelectReceiver(float2 uv, float opaqueRawDepth, float3 opaqueNormalWS,
    out float rawDepth, out float3 normalWS)
{
    rawDepth = opaqueRawDepth;
    normalWS = opaqueNormalWS;
#if defined(SSGI_TRANSPARENT_DEPTH) && defined(SSGI_TRANSPARENT_NORMAL)
    float2 sampleUV = ClampAndScaleUVForBilinear(UnityStereoTransformScreenSpaceTex(uv),
        _CameraDepthTexture_TexelSize.xy);
    float transparentRaw = SAMPLE_TEXTURE2D_X_LOD(_SSGITransparentDepth, sampler_PointClamp, sampleUV, 0).r;
    float4 transparentNormal = SAMPLE_TEXTURE2D_X_LOD(_SSGITransparentNormal, sampler_PointClamp, sampleUV, 0);
    if (SST_IsSurface(transparentRaw) && transparentNormal.a > 0.5
        && dot(transparentNormal.xyz, transparentNormal.xyz) > 0.25
        && (!SST_IsSurface(opaqueRawDepth)
            || SST_EyeDepth(transparentRaw) < SST_EyeDepth(opaqueRawDepth)))
    {
        rawDepth = transparentRaw;
        normalWS = transparentNormal.xyz;
        return true;
    }
#endif
    return SST_IsSurface(opaqueRawDepth);
}
#endif

#if defined(SSGI_TRANSPARENT_DEPTH) && defined(SCREENSPACETRACEFUNCTION_HLSL_INCLUDED)
bool SSGI_TraceTransparent(float3 originWS, float3 directionWS, float minDistance, float maxDistance,
    ScreenTraceContext context, int stepCount)
{
    RayStepRay ray;
    if (!RayStep_CreateRay(originWS, directionWS, float2(minDistance, maxDistance), ray))
        return false;

    RayStepProjectedRay projected;
    if (!RayStep_ProjectRay(ray, context.worldToView, context.viewToClip, context.uvScaleBias,
        context.clipPlanes, context.depthSize, projected))
        return false;

    float2 span = abs(projected.pixelDelta) * (projected.progressRange.y - projected.progressRange.x);
    int steps = clamp((int)ceil(max(span.x, span.y)), 1, stepCount);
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
        float raw = LOAD_TEXTURE2D_X(_SSGITransparentDepth, pixel).r;
        if (SST_IsSurface(raw))
        {
            float eye = SST_EyeDepth(raw);
            float a = start.weightedEyeDepth / start.reciprocalW;
            float b = end.weightedEyeDepth / end.reciprocalW;
            float epsilon = min(0.01, max(0.001, eye * 0.0005));
            if (eye >= min(a, b) - epsilon && eye <= max(a, b) + epsilon)
            {
                float opaqueRaw = LOAD_TEXTURE2D_X(_CameraDepthTexture, pixel).r;
                if (!SST_IsSurface(opaqueRaw) || eye < SST_EyeDepth(opaqueRaw))
                    return true;
            }
        }
        start = end;
    }
    return false;
}
#endif
#endif
