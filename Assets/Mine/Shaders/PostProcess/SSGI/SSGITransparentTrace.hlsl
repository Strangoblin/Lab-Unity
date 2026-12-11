// ════════════════════════════════════════════════════════════════
//  Sample TransparentFeature occlusion depth along the open ray segment.
//  Include after ScreenSpaceTrace.hlsl in the ray-tracing passes.
// ════════════════════════════════════════════════════════════════
#ifndef SSGI_TRANSPARENT_TRACE_INCLUDED
#define SSGI_TRANSPARENT_TRACE_INCLUDED

#if defined(SSGI_TRANSPARENT_DEPTH) && defined(SCREENSPACETRACEFUNCTION_HLSL_INCLUDED)
TEXTURE2D_X_FLOAT(_SSGITransparentDepth);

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
        float eye = SST_IsSurface(raw) ? SST_EyeDepth(raw) : 1e30;
        float a = start.weightedEyeDepth / start.reciprocalW;
        float b = end.weightedEyeDepth / end.reciprocalW;
        float epsilon = min(0.01, max(0.001, eye * 0.0005));
        if (eye >= min(a, b) - epsilon && eye <= max(a, b) + epsilon)
        {
            float opaqueRaw = LOAD_TEXTURE2D_X(_CameraDepthTexture, pixel).r;
            if (!SST_IsSurface(opaqueRaw) || eye < SST_EyeDepth(opaqueRaw))
                return true;
        }
        start = end;
    }
    return false;
}
#endif
#endif
