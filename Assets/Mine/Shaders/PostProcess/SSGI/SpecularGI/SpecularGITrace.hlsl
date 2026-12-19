// ═══════════════════════════════════════════════════════════════
//  SpecularGI Trace — geometry-only screen-space intersection contract.
// ═══════════════════════════════════════════════════════════════
#ifndef SPECULAR_GI_TRACE_INCLUDED
#define SPECULAR_GI_TRACE_INCLUDED

struct SpecularTraceResult
{
    float2 uv;
    float distance;
    float confidence;
    bool valid;
    bool opaqueHit;
};

#if defined(SCREENSPACETRACEFUNCTION_HLSL_INCLUDED)
static const float SPECULAR_GI_DEPTH_THICKNESS_SCALE = 0.4;

float SpecularGI_EffectiveThickness(float baseThickness, float sceneDepth)
{
    return baseThickness * (1.0 + max(sceneDepth, 0.0) * SPECULAR_GI_DEPTH_THICKNESS_SCALE);
}
#endif

#if defined(SCREENSPACETRACEFUNCTION_HLSL_INCLUDED) && !defined(SSGI_TRACE_RAY) && !defined(SSGI_TRACE_HIZ)
float SpecularGI_DDAStepProgress(float fraction, float linearWeight, float2 progressRange)
{
    // Near-dense, far-sparse progression: f(u) = a * u + (1 - a) * u^2.
    float u = saturate(fraction);
    float mapped = linearWeight * u + (1.0 - linearWeight) * (u * u);
    return lerp(progressRange.x, progressRange.y, mapped);
}

bool SpecularGI_RefineDDADistant(RayStepDDAState front, RayStepDDAState back,
    ScreenTraceContext context, ScreenTraceConfig config, inout ScreenTraceHit hit)
{
    int refineSteps = max(config.refinementSteps, 8);
    [loop]
    for (int refineIndex = 0; refineIndex < refineSteps; ++refineIndex)
    {
        RayStepDDAState middle = RayStep_MidpointDDA(front, back);
        float sceneDepth;
        hit.depthQueries++;
        if (ScreenTrace_LoadUV(middle.pixel / context.depthSize, context, sceneDepth)
            && middle.weightedEyeDepth / middle.reciprocalW >= sceneDepth)
            back = middle;
        else
            front = middle;
    }

    float sceneDepth;
    hit.depthQueries++;
    if (!ScreenTrace_LoadUV(back.pixel / context.depthSize, context, sceneDepth))
        return false;
    float frontDepth = front.weightedEyeDepth / front.reciprocalW;
    float backDepth = back.weightedEyeDepth / back.reciprocalW;
    float delta = backDepth - sceneDepth;
    // Allow both depth-scaled surface thickness and the residual post-refinement bracket span.
    float allowedThickness = SpecularGI_EffectiveThickness(config.thickness, sceneDepth)
        + max(backDepth - frontDepth, 0.0);
    if (delta < 0.0 || delta > allowedThickness)
        return false;
    return ScreenTrace_SetHit(back, context, hit);
}

bool SpecularGI_TraceDDADistant(RayStepRay ray, ScreenTraceContext context, ScreenTraceConfig config,
    out ScreenTraceHit hit)
{
    if (!ScreenTrace_Validate(ray, context, config, hit))
        return false;

    RayStepProjectedRay projected;
    if (!ScreenTrace_PrepareDDA(ray, context, projected, hit))
        return false;

    float2 spanPixels = projected.pixelDelta * (projected.progressRange.y - projected.progressRange.x);
    float rayPixels = length(spanPixels);
    float nearStepPixels = max(1.5, max(context.depthSize.x, context.depthSize.y) * (1.0 / 960.0));
    float linearWeight = rayPixels > 1e-4
        ? clamp((nearStepPixels * (float)config.maxSteps) / rayPixels, 0.05, 1.0)
        : 1.0;

    RayStepDDAState state = RayStep_DDAAt(projected, projected.progressRange.x);
    float startSceneDepth;
    hit.depthQueries++;
    bool startSurface = ScreenTrace_LoadUV(state.pixel / context.depthSize, context, startSceneDepth);
    float startRayDepth = state.weightedEyeDepth / state.reciprocalW;
    if (startSurface && startRayDepth >= startSceneDepth)
        return false;

    // Sky has infinite depth, so the ray remains strictly in front of sky pixels.
    bool previousInFront = true;
    float previousSceneDepth = startSurface ? startSceneDepth : context.clipPlanes.y;
    int refineBudget = 3;
    float invMaxSteps = rcp((float)config.maxSteps);

    [loop]
    for (int stepIndex = 1; stepIndex <= config.maxSteps; ++stepIndex)
    {
        RayStepDDAState previous = state;
        float progress = stepIndex == config.maxSteps
            ? projected.progressRange.y
            : SpecularGI_DDAStepProgress((float)stepIndex * invMaxSteps, linearWeight, projected.progressRange);
        state = RayStep_DDAAt(projected, progress);

        hit.steps++;
        hit.depthQueries++;
        float sceneDepth;
        bool surface = ScreenTrace_LoadUV(state.pixel / context.depthSize, context, sceneDepth);
        float rayDepth = state.weightedEyeDepth / state.reciprocalW;
        float delta = rayDepth - sceneDepth;

        if (surface && delta >= 0.0)
        {
            if (previousInFront)
            {
                if (refineBudget > 0)
                {
                    refineBudget--;
                    if (SpecularGI_RefineDDADistant(previous, state, context, config, hit))
                        return true;
                }
                else if (delta <= SpecularGI_EffectiveThickness(config.thickness, sceneDepth))
                {
                    return ScreenTrace_SetHit(state, context, hit);
                }
            }
            else if (sceneDepth > previousSceneDepth + SpecularGI_EffectiveThickness(config.thickness, previousSceneDepth)
                && delta <= SpecularGI_EffectiveThickness(config.thickness, sceneDepth))
            {
                return ScreenTrace_SetHit(state, context, hit);
            }
        }

        previousInFront = !surface || delta < 0.0;
        previousSceneDepth = surface ? sceneDepth : context.clipPlanes.y;
    }

    hit.status = ScreenTrace_EndStatus(projected, ray);
    return false;
}
#endif

SpecularTraceResult SpecularGI_TraceScreenPrepared(
    float3 originWS,
    float3 directionWS,
    float maxDistance,
    float thickness,
    int stepCount
#if defined(SCREENSPACETRACEFUNCTION_HLSL_INCLUDED)
    , ScreenTraceContext traceContext
#endif
    )
{
    SpecularTraceResult result = (SpecularTraceResult)0;
    ScreenSpaceTraceHit hit;
    #if defined(SCREENSPACETRACEFUNCTION_HLSL_INCLUDED) && defined(SSGI_TRACE_HIZ)
        // Distant-compatible cell-boundary Hi-Z: depth-adaptive thickness, sky front bracket,
        // foreground backface continuation and wide-occluder budget protection.
        if (!SST_TraceHiZExPrepared(originWS, directionWS, maxDistance, traceContext,
            SST_CreateTraceConfig(thickness, stepCount),
            SPECULAR_GI_DEPTH_THICKNESS_SCALE, true, hit))
            return result;
    #elif defined(SCREENSPACETRACEFUNCTION_HLSL_INCLUDED) && !defined(SSGI_TRACE_RAY)
        hit = (ScreenSpaceTraceHit)0;
        hit.status = SCREEN_TRACE_INVALID;
        RayStepRay ray;
        bool found = false;
        if (RayStep_CreateRay(originWS, directionWS, float2(0.0, maxDistance), ray))
        {
            ScreenTraceHit geometry;
            found = SpecularGI_TraceDDADistant(ray, traceContext,
                SST_CreateTraceConfig(thickness, stepCount), geometry);
            hit.uv = geometry.uv;
            hit.distance = geometry.distance;
            hit.eyeDepth = geometry.eyeDepth;
            hit.status = geometry.status;
            hit.steps = geometry.steps;
            hit.depthQueries = geometry.depthQueries;
        }
        if (!found)
            return result;
    #elif defined(SCREENSPACETRACEFUNCTION_HLSL_INCLUDED)
        if (!SST_TracePrepared(originWS, directionWS, maxDistance, traceContext,
            SST_CreateTraceConfig(thickness, stepCount), hit))
            return result;
    #else
        if (!SST_Trace(originWS, directionWS, maxDistance, thickness, stepCount, hit))
            return result;
    #endif

    float3 hitNormalWS = SampleSceneNormals(hit.uv);
    // 薄壳（_CameraNormalsTexture.a == -1：草、植被、双面卡片）的法线不是几何朝向，
    // 背面判定会把整片叶子判成假命中；这些像素不接受朝向衰减，只保留屏幕边缘衰减。
    float facing = SST_HitSurfaceIsClosed(hit.uv)
        ? saturate(dot(hitNormalWS, -directionWS)) : 1.0;
    result.opaqueHit = true;
    result.uv = hit.uv;
    result.distance = hit.distance;
    result.confidence = SpecularGI_EdgeConfidence(hit.uv) * smoothstep(0.0, 0.1, facing);
    result.valid = result.confidence > 0.0001;
    return result;
}

SpecularTraceResult SpecularGI_TraceScreen(
    float3 originWS,
    float3 directionWS,
    float maxDistance,
    float thickness,
    int stepCount)
{
    #if defined(SCREENSPACETRACEFUNCTION_HLSL_INCLUDED)
        return SpecularGI_TraceScreenPrepared(originWS, directionWS, maxDistance,
            thickness, stepCount, SST_CreateTraceContext());
    #else
        return SpecularGI_TraceScreenPrepared(originWS, directionWS, maxDistance,
            thickness, stepCount);
    #endif
}

#endif
