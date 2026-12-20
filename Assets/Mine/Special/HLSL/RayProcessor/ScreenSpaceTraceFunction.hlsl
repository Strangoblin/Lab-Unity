// ═══════════════════════════════════════════════════════════════
//  ScreenSpaceTraceFunction — SSR-style RAY / incremental DDA / cell-boundary HiZ queries.
//  Include Core and RayStepFunction first, or override both depth-load macros.
//  No color, BRDF, normal bias, confidence or temporal policy is applied here.
// ═══════════════════════════════════════════════════════════════
#ifndef SCREENSPACETRACEFUNCTION_HLSL_INCLUDED
#define SCREENSPACETRACEFUNCTION_HLSL_INCLUDED

#ifndef SCREEN_TRACE_LOAD_DEPTH
TEXTURE2D_X(_ScreenTraceDepth);
#define SCREEN_TRACE_LOAD_DEPTH(pixel) LOAD_TEXTURE2D_X(_ScreenTraceDepth, pixel).r
#endif

#ifndef SCREEN_TRACE_LOAD_PYRAMID
TEXTURE2D_X(_ScreenTraceDepthPyramid);
#define SCREEN_TRACE_LOAD_PYRAMID(pixel, mip) LOAD_TEXTURE2D_X_LOD(_ScreenTraceDepthPyramid, pixel, mip).r
#endif

static const uint SCREEN_TRACE_HIT = 0;
static const uint SCREEN_TRACE_MISS = 1;
static const uint SCREEN_TRACE_LEFT_VIEW = 2;
static const uint SCREEN_TRACE_BUDGET = 3;
static const uint SCREEN_TRACE_INVALID = 4;
static const uint SCREEN_TRACE_UNAVAILABLE = 5;

struct ScreenTraceContext
{
    float4x4 worldToView;
    float4x4 viewToClip;
    float4 uvScaleBias;
    float4 depthUvScaleBias;
    float4 zBufferParams;
    float2 clipPlanes;
    float2 depthSize;
    float2 depthTextureSize;
    uint depthIsLinear;
    uint orthographic;
    uint reversedZ;
    int pyramidMipCount;
    uint pyramidIsDeviceDepth;
};

struct ScreenTraceConfig
{
    int maxSteps;
    int refinementSteps;
    float thickness;
};

struct ScreenTraceHit
{
    float2 uv;
    float distance;
    float eyeDepth;
    uint status;
    uint steps;
    uint depthQueries;
};

// Shared input and depth mapping

bool ScreenTrace_Validate(RayStepRay ray, ScreenTraceContext context, ScreenTraceConfig config,
    out ScreenTraceHit hit)
{
    hit = (ScreenTraceHit)0;
    hit.status = SCREEN_TRACE_INVALID;

    bool validRay = all(isfinite(ray.origin)) && all(isfinite(ray.direction)) && all(isfinite(ray.distanceRange))
        && abs(dot(ray.direction, ray.direction) - 1.0) < 0.001
        && ray.distanceRange.x >= 0.0 && ray.distanceRange.y > ray.distanceRange.x;
    bool validView = all(isfinite(context.worldToView[0])) && all(isfinite(context.worldToView[1]))
        && all(isfinite(context.worldToView[2])) && all(isfinite(context.worldToView[3]))
        && all(isfinite(context.viewToClip[0])) && all(isfinite(context.viewToClip[1]))
        && all(isfinite(context.viewToClip[2])) && all(isfinite(context.viewToClip[3]));
    bool validDepthMapping = all(isfinite(context.depthSize)) && all(isfinite(context.depthTextureSize))
        && all(context.depthSize == floor(context.depthSize))
        && all(context.depthTextureSize == floor(context.depthTextureSize))
        && all(isfinite(context.uvScaleBias)) && all(isfinite(context.depthUvScaleBias))
        && all(abs(context.uvScaleBias.xy) > 0.0) && all(abs(context.depthUvScaleBias.xy) > 0.0)
        && all(context.depthSize >= 1.0) && all(context.depthTextureSize >= 1.0);
    bool validDepthRange = all(isfinite(context.clipPlanes)) && all(isfinite(context.zBufferParams))
        && context.clipPlanes.x > 0.0 && context.clipPlanes.y > context.clipPlanes.x;
    bool validConfig = config.maxSteps > 0 && config.refinementSteps >= 0 && config.refinementSteps <= 16
        && isfinite(config.thickness) && config.thickness >= 0.0;
    return validRay && validView && validDepthMapping && validDepthRange && validConfig;
}

bool ScreenTrace_ProjectPoint(float3 positionWS, ScreenTraceContext context, out float2 uv, out float eyeDepth)
{
    float3 positionVS = mul(context.worldToView, float4(positionWS, 1.0)).xyz;
    float4 positionCS = mul(context.viewToClip, float4(positionVS, 1.0));
    eyeDepth = -positionVS.z;
    uv = 0.0;
    if (!all(isfinite(positionCS)) || positionCS.w <= 0.00001
        || eyeDepth < context.clipPlanes.x || eyeDepth > context.clipPlanes.y)
        return false;
    uv = positionCS.xy / positionCS.w * context.uvScaleBias.xy + context.uvScaleBias.zw;
    return all(uv > 0.0) && all(uv < 1.0);
}

bool ScreenTrace_LoadDepth(int2 pixel, ScreenTraceContext context, out float eyeDepth)
{
    float2 depthUV = ((float2)pixel + 0.5) / context.depthSize;
    depthUV = depthUV * context.depthUvScaleBias.xy + context.depthUvScaleBias.zw;
    int2 sourcePixel = (int2)floor(depthUV * context.depthTextureSize);
    eyeDepth = context.clipPlanes.y;
    if (any(sourcePixel < 0) || any(sourcePixel >= (int2)context.depthTextureSize))
        return false;

    float depth = SCREEN_TRACE_LOAD_DEPTH(sourcePixel);
    if (!isfinite(depth) || (context.depthIsLinear == 0 && (depth < 0.0 || depth > 1.0)))
        return false;
    if (context.depthIsLinear != 0)
    {
        eyeDepth = depth;
        return depth > 0.0 && depth < context.clipPlanes.y;
    }

    bool hasSurface = context.reversedZ != 0 ? depth > 0.000001 : depth < 0.999999;
    if (!hasSurface)
        return false;
    eyeDepth = context.orthographic != 0
        ? lerp(context.clipPlanes.x, context.clipPlanes.y, context.reversedZ != 0 ? 1.0 - depth : depth)
        : rcp(context.zBufferParams.z * depth + context.zBufferParams.w);
    return isfinite(eyeDepth) && eyeDepth > 0.0;
}

bool ScreenTrace_LoadUV(float2 uv, ScreenTraceContext context, out float eyeDepth)
{
    return ScreenTrace_LoadDepth(clamp((int2)floor(uv * context.depthSize), int2(0, 0),
        (int2)context.depthSize - 1), context, eyeDepth);
}

// RAY — world-space steps, then refine the first front-to-back bracket.

struct ScreenTraceRaySample
{
    float2 uv;
    float rayEyeDepth;
    float sceneEyeDepth;
    bool hasSurface;
};

bool ScreenTrace_SampleRay(RayStepRay ray, float distance, ScreenTraceContext context,
    out ScreenTraceRaySample sample, inout ScreenTraceHit hit)
{
    sample = (ScreenTraceRaySample)0;
    if (!ScreenTrace_ProjectPoint(RayStep_Position(ray, distance), context, sample.uv, sample.rayEyeDepth))
    {
        hit.status = SCREEN_TRACE_LEFT_VIEW;
        return false;
    }

    hit.depthQueries++;
    sample.hasSurface = ScreenTrace_LoadUV(sample.uv, context, sample.sceneEyeDepth);
    return true;
}

bool ScreenTrace_RefineRay(RayStepRay ray, float frontDistance, float backDistance,
    ScreenTraceContext context, ScreenTraceConfig config, inout ScreenTraceHit hit)
{
    ScreenTraceRaySample sample;
    [loop]
    for (int refineIndex = 0; refineIndex < config.refinementSteps; ++refineIndex)
    {
        float middleDistance = (frontDistance + backDistance) * 0.5;
        if (!ScreenTrace_SampleRay(ray, middleDistance, context, sample, hit))
            return false;
        if (sample.hasSurface && sample.rayEyeDepth >= sample.sceneEyeDepth)
            backDistance = middleDistance;
        else
            frontDistance = middleDistance;
    }

    // Recheck the final back sample against the allowed thickness.
    if (!ScreenTrace_SampleRay(ray, backDistance, context, sample, hit))
        return false;
    float delta = sample.rayEyeDepth - sample.sceneEyeDepth;
    if (!sample.hasSurface || delta < 0.0 || delta > config.thickness)
        return false;

    hit.uv = sample.uv;
    hit.distance = backDistance;
    hit.eyeDepth = sample.rayEyeDepth;
    hit.status = SCREEN_TRACE_HIT;
    return true;
}

bool ScreenTrace_TraceRay(RayStepRay ray, ScreenTraceContext context, ScreenTraceConfig config,
    out ScreenTraceHit hit)
{
    if (!ScreenTrace_Validate(ray, context, config, hit))
        return false;

    hit.status = SCREEN_TRACE_MISS;
    float previousDistance = ray.distanceRange.x;
    ScreenTraceRaySample sample;
    if (!ScreenTrace_SampleRay(ray, previousDistance, context, sample, hit))
        return false;
    bool previousInFront = sample.hasSurface && sample.rayEyeDepth < sample.sceneEyeDepth;
    if (sample.hasSurface && !previousInFront)
        return false;

    float stepLength = (ray.distanceRange.y - ray.distanceRange.x) / config.maxSteps;
    [loop]
    for (int stepIndex = 1; stepIndex <= config.maxSteps; ++stepIndex)
    {
        hit.steps++;
        float distance = ray.distanceRange.x + stepLength * stepIndex;
        if (!ScreenTrace_SampleRay(ray, distance, context, sample, hit))
            return false;

        float delta = sample.rayEyeDepth - sample.sceneEyeDepth;
        if (sample.hasSurface && delta >= 0.0)
        {
            if (!previousInFront)
                return false;
            return ScreenTrace_RefineRay(ray, previousDistance, distance, context, config, hit);
        }
        previousInFront = sample.hasSurface && delta < 0.0;
        previousDistance = distance;
    }
    return false;
}

// DDA and HiZ — shared projection, starting depth, and bracket refinement.

bool ScreenTrace_OriginInFront(RayStepRay ray, ScreenTraceContext context, inout ScreenTraceHit hit)
{
    float2 uv;
    float rayDepth;
    if (!ScreenTrace_ProjectPoint(RayStep_Position(ray, ray.distanceRange.x), context, uv, rayDepth))
        return true;
    float sceneDepth;
    hit.depthQueries++;
    return !ScreenTrace_LoadUV(uv, context, sceneDepth)
        || rayDepth < sceneDepth - max(1.0, sceneDepth) * 0.000001;
}

bool ScreenTrace_SetHit(RayStepDDAState state,
    ScreenTraceContext context, inout ScreenTraceHit hit)
{
    hit.uv = state.pixel / context.depthSize;
    hit.distance = state.weightedDistance / state.reciprocalW;
    hit.eyeDepth = state.weightedEyeDepth / state.reciprocalW;
    hit.status = SCREEN_TRACE_HIT;
    return true;
}

uint ScreenTrace_EndStatus(RayStepProjectedRay projected, RayStepRay ray)
{
    return RayStep_Distance(projected, projected.progressRange.y) < ray.distanceRange.y - 0.0001
        ? SCREEN_TRACE_LEFT_VIEW : SCREEN_TRACE_MISS;
}

bool ScreenTrace_PrepareDDA(RayStepRay ray, ScreenTraceContext context,
    out RayStepProjectedRay projected, inout ScreenTraceHit hit)
{
    projected = (RayStepProjectedRay)0;
    hit.status = SCREEN_TRACE_MISS;
    if (!ScreenTrace_OriginInFront(ray, context, hit))
        return false;
    if (!RayStep_ProjectRay(ray, context.worldToView, context.viewToClip, context.uvScaleBias,
        context.clipPlanes, context.depthSize, projected))
    {
        hit.status = SCREEN_TRACE_LEFT_VIEW;
        return false;
    }
    return true;
}

// Sky is a valid start but does not establish the front of a hit bracket.
bool ScreenTrace_CheckDDAStart(RayStepDDAState state, ScreenTraceContext context,
    out bool previousInFront, inout ScreenTraceHit hit)
{
    hit.depthQueries++;
    float sceneDepth;
    bool surface = ScreenTrace_LoadUV(state.pixel / context.depthSize, context, sceneDepth);
    previousInFront = surface && state.weightedEyeDepth / state.reciprocalW < sceneDepth;
    return !surface || previousInFront;
}

bool ScreenTrace_RefineDDA(RayStepDDAState front, RayStepDDAState back,
    ScreenTraceContext context, ScreenTraceConfig config, inout ScreenTraceHit hit)
{
    [loop]
    for (int refineIndex = 0; refineIndex < config.refinementSteps; ++refineIndex)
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
    float delta = back.weightedEyeDepth / back.reciprocalW - sceneDepth;
    if (delta < 0.0 || delta > config.thickness)
        return false;
    return ScreenTrace_SetHit(back, context, hit);
}

// DDA — step a fixed screen-space increment along the clipped ray.

bool ScreenTrace_TraceDDA(RayStepRay ray, ScreenTraceContext context, ScreenTraceConfig config,
    out ScreenTraceHit hit)
{
    if (!ScreenTrace_Validate(ray, context, config, hit))
        return false;

    RayStepProjectedRay projected;
    if (!ScreenTrace_PrepareDDA(ray, context, projected, hit))
        return false;
    RayStepDDAState state;
    RayStepDDAState increment;
    RayStep_CreateDDA(projected, config.maxSteps, state, increment);
    bool previousInFront;
    if (!ScreenTrace_CheckDDAStart(state, context, previousInFront, hit))
        return false;

    [loop]
    for (int stepIndex = 0; stepIndex < config.maxSteps; ++stepIndex)
    {
        RayStepDDAState previous = state;
        RayStep_AdvanceDDA(state, increment, 1.0);
        // Sample the exact clipped endpoint on the final step.
        if (stepIndex == config.maxSteps - 1)
            state = RayStep_DDAAt(projected, projected.progressRange.y);

        hit.steps++;
        hit.depthQueries++;
        float sceneDepth;
        bool surface = ScreenTrace_LoadUV(state.pixel / context.depthSize, context, sceneDepth);
        float delta = state.weightedEyeDepth / state.reciprocalW - sceneDepth;
        if (surface && delta >= 0.0)
        {
            if (!previousInFront)
                return false;
            return ScreenTrace_RefineDDA(previous, state, context, config, hit);
        }
        previousInFront = surface && delta < 0.0;
    }
    hit.status = ScreenTrace_EndStatus(projected, ray);
    return false;
}

// HiZ — conservative cell-boundary traversal with analytic plane advance and mip-0 intersection.

bool ScreenTrace_LoadPyramidCell(int2 cell, int mip, ScreenTraceContext context, out float sceneDepth)
{
    sceneDepth = SCREEN_TRACE_LOAD_PYRAMID(cell, mip);
    return isfinite(sceneDepth) && sceneDepth > 0.0 && sceneDepth < context.clipPlanes.y;
}

bool ScreenTrace_LoadPyramidDepth(float2 uv, int mip, ScreenTraceContext context, out float sceneDepth)
{
    int2 mipSize = max(int2(1, 1), (int2)context.depthSize >> mip);
    int2 pixel = clamp((int2)floor(uv * mipSize), int2(0, 0), mipSize - 1);
    return ScreenTrace_LoadPyramidCell(pixel, mip, context, sceneDepth);
}

bool ScreenTrace_OriginInFrontPyramid(RayStepRay ray, ScreenTraceContext context, inout ScreenTraceHit hit)
{
    float2 uv;
    float rayDepth;
    if (!ScreenTrace_ProjectPoint(RayStep_Position(ray, ray.distanceRange.x), context, uv, rayDepth))
        return true;
    float sceneDepth;
    hit.depthQueries++;
    return !ScreenTrace_LoadPyramidDepth(uv, 0, context, sceneDepth)
        || rayDepth < sceneDepth - max(1.0, sceneDepth) * 0.000001;
}

float ScreenTrace_EyeToStoredDeviceDepth(float eyeDepth, ScreenTraceContext context)
{
    float raw = context.orthographic != 0
        ? (context.reversedZ != 0
            ? 1.0 - (eyeDepth - context.clipPlanes.x) / (context.clipPlanes.y - context.clipPlanes.x)
            : (eyeDepth - context.clipPlanes.x) / (context.clipPlanes.y - context.clipPlanes.x))
        : (rcp(eyeDepth) - context.zBufferParams.w) / context.zBufferParams.z;
    return context.reversedZ != 0 ? -raw : raw;
}

float ScreenTrace_StoredDeviceToEyeDepth(float storedDepth, ScreenTraceContext context)
{
    float raw = context.reversedZ != 0 ? -storedDepth : storedDepth;
    return context.orthographic != 0
        ? lerp(context.clipPlanes.x, context.clipPlanes.y, context.reversedZ != 0 ? 1.0 - raw : raw)
        : rcp(context.zBufferParams.z * raw + context.zBufferParams.w);
}

bool ScreenTrace_LoadPyramidCellDevice(int2 cell, int mip, ScreenTraceContext context, out float storedDepth)
{
    storedDepth = SCREEN_TRACE_LOAD_PYRAMID(cell, mip);
    float skyLimit = context.reversedZ != 0 ? -0.000001 : 0.999999;
    return isfinite(storedDepth) && storedDepth < skyLimit;
}

bool ScreenTrace_LoadPyramidDepthDevice(float2 uv, int mip, ScreenTraceContext context, out float storedDepth)
{
    int2 mipSize = max(int2(1, 1), (int2)context.depthSize >> mip);
    int2 pixel = clamp((int2)floor(uv * mipSize), int2(0, 0), mipSize - 1);
    return ScreenTrace_LoadPyramidCellDevice(pixel, mip, context, storedDepth);
}

bool ScreenTrace_OriginInFrontPyramidDevice(RayStepRay ray, ScreenTraceContext context, inout ScreenTraceHit hit)
{
    float2 uv;
    float rayDepth;
    if (!ScreenTrace_ProjectPoint(RayStep_Position(ray, ray.distanceRange.x), context, uv, rayDepth))
        return true;
    float storedDepth;
    hit.depthQueries++;
    if (!ScreenTrace_LoadPyramidDepthDevice(uv, 0, context, storedDepth))
        return true;
    float sceneEye = ScreenTrace_StoredDeviceToEyeDepth(storedDepth, context);
    return rayDepth < sceneEye - max(1.0, sceneEye) * 0.000001;
}

bool ScreenTrace_TraceHiZExDevice(RayStepRay ray, ScreenTraceContext context, ScreenTraceConfig config,
    float depthThicknessScale, bool allowBackfaceContinuation, out ScreenTraceHit hit)
{
    hit = (ScreenTraceHit)0;
    hit.status = SCREEN_TRACE_MISS;
    if (!ScreenTrace_OriginInFrontPyramidDevice(ray, context, hit))
        return false;

    RayStepProjectedRay projected;
    if (!RayStep_ProjectRay(ray, context.worldToView, context.viewToClip, context.uvScaleBias,
        context.clipPlanes, context.depthSize, projected))
    {
        hit.status = SCREEN_TRACE_LEFT_VIEW;
        return false;
    }

    RayStepDDAState startState = RayStep_DDAAt(projected, projected.progressRange.x);
    RayStepDDAState endState = RayStep_DDAAt(projected, projected.progressRange.y);

    int2 depthSizeInt = (int2)context.depthSize;
    float2 invDepthSize = rcp(context.depthSize);
    float2 uvStart = startState.pixel * invDepthSize;
    float2 uvEnd = endState.pixel * invDepthSize;
    float2 uvDelta = uvEnd - uvStart;

    float dWStart = startState.weightedDistance;
    float dWDelta = endState.weightedDistance - dWStart;
    float invWStart = startState.reciprocalW;
    float invWDelta = endState.reciprocalW - invWStart;

    // Signed device depth (-raw for Reversed-Z, +raw for Standard-Z): strictly linear in screen UV,
    // preserves full Reversed-Z float32 far-plane precision, and uses uniform '<' / min ordering.
    float eyeStart = startState.weightedEyeDepth / invWStart;
    float eyeEnd = endState.weightedEyeDepth / endState.reciprocalW;
    float dStart = ScreenTrace_EyeToStoredDeviceDepth(eyeStart, context);
    float dEnd = ScreenTrace_EyeToStoredDeviceDepth(eyeEnd, context);
    float dDelta = dEnd - dStart;
    bool hasDeltaD = abs(dDelta) > 1e-10;
    float invDDelta = hasDeltaD ? rcp(dDelta) : 0.0;
    float farSentinel = context.reversedZ != 0 ? 0.0 : 1.0;

    bool hasDeltaX = abs(uvDelta.x) > 1e-8;
    bool hasDeltaY = abs(uvDelta.y) > 1e-8;
    float2 invUvDelta = float2(hasDeltaX ? rcp(uvDelta.x) : 0.0, hasDeltaY ? rcp(uvDelta.y) : 0.0);
    float2 cellExitOffset = float2(uvDelta.x >= 0.0 ? 1.0 : 0.0, uvDelta.y >= 0.0 ? 1.0 : 0.0);

    float rayPixels = length(endState.pixel - startState.pixel);
    float crossEps = max(1e-6, 1e-3 / max(rayPixels, 1.0));

    float2 startCoord = uvStart * context.depthSize;
    int2 startCell = (int2)floor(startCoord);
    if (uvDelta.x < 0.0 && startCoord.x == (float)startCell.x && startCell.x > 0)
        startCell.x--;
    if (uvDelta.y < 0.0 && startCoord.y == (float)startCell.y && startCell.y > 0)
        startCell.y--;
    startCell = clamp(startCell, int2(0, 0), depthSizeInt - 1);

    hit.depthQueries++;
    float startSceneStored;
    bool startSurface = ScreenTrace_LoadPyramidCellDevice(startCell, 0, context, startSceneStored);
    if (startSurface && dStart >= startSceneStored)
        return false;

    float s = 0.0;
    if (rayPixels > 1e-6)
    {
        float2 startBoundaryUV = ((float2)startCell + cellExitOffset) * invDepthSize;
        float startSx = hasDeltaX ? (startBoundaryUV.x - uvStart.x) * invUvDelta.x : 1.0;
        float startSy = hasDeltaY ? (startBoundaryUV.y - uvStart.y) * invUvDelta.y : 1.0;
        float sStartExit = clamp(min(startSx, startSy), 0.0, 1.0);
        if (sStartExit < 1.0 - 1e-6)
            s = min(max(sStartExit + crossEps, crossEps), 1.0);
    }

    int maxMip = context.pyramidMipCount - 1;
    int mip = 0;
    bool previousInFront = true;
    float previousSceneStored = startSurface ? startSceneStored : farSentinel;
    int behindCount = 0;
    int budget = max(config.maxSteps * 2, 1);

    [loop]
    for (int stepIndex = 0; stepIndex < budget; ++stepIndex)
    {
        float2 uv = uvStart + uvDelta * s;
        int2 mipSize = max(int2(1, 1), depthSizeInt >> mip);
        float2 mipSizeF = (float2)mipSize;
        float2 cellCoord = uv * mipSizeF;
        int2 cell = (int2)floor(cellCoord);
        if (uvDelta.x < 0.0 && cellCoord.x == (float)cell.x && cell.x > 0)
            cell.x--;
        if (uvDelta.y < 0.0 && cellCoord.y == (float)cell.y && cell.y > 0)
            cell.y--;
        cell = clamp(cell, int2(0, 0), mipSize - 1);

        float2 boundaryUV = ((float2)cell + cellExitOffset) * rcp(mipSizeF);
        float sx = hasDeltaX ? (boundaryUV.x - uvStart.x) * invUvDelta.x : 1.0;
        float sy = hasDeltaY ? (boundaryUV.y - uvStart.y) * invUvDelta.y : 1.0;
        float sCellExit = clamp(min(sx, sy), s, 1.0);

        // Division-free linear depth bounds in signed device-depth space.
        float dEnter = dStart + dDelta * s;
        float dExit = dStart + dDelta * sCellExit;
        float dMaxRay = max(dEnter, dExit);

        hit.steps++;
        hit.depthQueries++;
        float sceneStored;
        bool surface = ScreenTrace_LoadPyramidCellDevice(cell, mip, context, sceneStored);

        if (!surface || dMaxRay < sceneStored)
        {
            previousInFront = true;
            previousSceneStored = surface ? sceneStored : farSentinel;
            behindCount = 0;
            if (sCellExit >= 1.0 - 1e-6)
            {
                hit.status = ScreenTrace_EndStatus(projected, ray);
                return false;
            }
            s = min(max(sCellExit + crossEps, s + crossEps), 1.0);
            mip = min(mip + 1, maxMip);
            continue;
        }

        if (mip > 0)
        {
            // Division-free analytic depth-plane advance inside the coarse cell.
            if (dEnter < sceneStored && dExit >= sceneStored && hasDeltaD)
            {
                float sPlane = (sceneStored - dStart) * invDDelta;
                float planeBackoff = max(1e-5, (sCellExit - s) * 1e-4);
                s = clamp(sPlane - planeBackoff, s, sCellExit);
            }
            mip--;
            continue;
        }

        // mip == 0: exact pixel intersection test.
        if (dEnter < sceneStored && dExit >= sceneStored)
        {
            float sHit = hasDeltaD ? clamp((sceneStored - dStart) * invDDelta, s, sCellExit) : sCellExit;
            float hitInvW = invWStart + invWDelta * sHit;
            hit.uv = uvStart + uvDelta * sHit;
            hit.distance = (dWStart + dWDelta * sHit) / hitInvW;
            hit.eyeDepth = ScreenTrace_StoredDeviceToEyeDepth(dStart + dDelta * sHit, context);
            hit.status = SCREEN_TRACE_HIT;
            return true;
        }

        float sceneEye = ScreenTrace_StoredDeviceToEyeDepth(sceneStored, context);
        float rayEye = ScreenTrace_StoredDeviceToEyeDepth(dEnter, context);
        float delta = rayEye - sceneEye;
        float effThickness = config.thickness * (1.0 + max(sceneEye, 0.0) * depthThicknessScale);
        bool validBracket = previousInFront;
        if (!validBracket && allowBackfaceContinuation)
        {
            float prevSkyLimit = context.reversedZ != 0 ? -0.000001 : 0.999999;
            float prevEye = previousSceneStored < prevSkyLimit
                ? ScreenTrace_StoredDeviceToEyeDepth(previousSceneStored, context)
                : context.clipPlanes.y;
            float prevEffThickness = config.thickness * (1.0 + max(prevEye, 0.0) * depthThicknessScale);
            validBracket = sceneEye > prevEye + prevEffThickness;
        }
        if (validBracket && delta >= 0.0 && delta <= effThickness)
        {
            float hitInvW = invWStart + invWDelta * s;
            hit.uv = uvStart + uvDelta * s;
            hit.distance = (dWStart + dWDelta * s) / hitInvW;
            hit.eyeDepth = rayEye;
            hit.status = SCREEN_TRACE_HIT;
            return true;
        }

        previousInFront = dExit < sceneStored;
        previousSceneStored = sceneStored;
        if (sCellExit >= 1.0 - 1e-6)
        {
            hit.status = ScreenTrace_EndStatus(projected, ray);
            return false;
        }
        float stepSpan = max(sCellExit - s, crossEps);
        if (allowBackfaceContinuation && !previousInFront)
        {
            behindCount++;
            if (behindCount >= 8 && stepIndex > (budget >> 1))
                stepSpan *= 2.0;
        }
        else
        {
            behindCount = 0;
        }
        s = min(s + stepSpan + crossEps, 1.0);
    }

    hit.status = SCREEN_TRACE_BUDGET;
    return false;
}

bool ScreenTrace_TraceHiZEx(RayStepRay ray, ScreenTraceContext context, ScreenTraceConfig config,
    float depthThicknessScale, bool allowBackfaceContinuation, out ScreenTraceHit hit)
{
    if (!ScreenTrace_Validate(ray, context, config, hit))
        return false;

    int maxMipCount = 1 + (int)floor(log2(max(context.depthSize.x, context.depthSize.y)));
    if (context.pyramidMipCount <= 0 || context.pyramidMipCount > maxMipCount)
    {
        hit.status = SCREEN_TRACE_UNAVAILABLE;
        return false;
    }

    if (context.pyramidIsDeviceDepth != 0 && context.depthIsLinear == 0)
        return ScreenTrace_TraceHiZExDevice(ray, context, config, depthThicknessScale, allowBackfaceContinuation, hit);

    hit.status = SCREEN_TRACE_MISS;
    if (!ScreenTrace_OriginInFrontPyramid(ray, context, hit))
        return false;

    RayStepProjectedRay projected;
    if (!RayStep_ProjectRay(ray, context.worldToView, context.viewToClip, context.uvScaleBias,
        context.clipPlanes, context.depthSize, projected))
    {
        hit.status = SCREEN_TRACE_LEFT_VIEW;
        return false;
    }

    RayStepDDAState startState = RayStep_DDAAt(projected, projected.progressRange.x);
    RayStepDDAState endState = RayStep_DDAAt(projected, projected.progressRange.y);

    int2 depthSizeInt = (int2)context.depthSize;
    float2 invDepthSize = rcp(context.depthSize);
    float2 uvStart = startState.pixel * invDepthSize;
    float2 uvEnd = endState.pixel * invDepthSize;
    float2 uvDelta = uvEnd - uvStart;

    float zWStart = startState.weightedEyeDepth;
    float zWDelta = endState.weightedEyeDepth - zWStart;
    float dWStart = startState.weightedDistance;
    float dWDelta = endState.weightedDistance - dWStart;
    float invWStart = startState.reciprocalW;
    float invWDelta = endState.reciprocalW - invWStart;

    bool hasDeltaX = abs(uvDelta.x) > 1e-8;
    bool hasDeltaY = abs(uvDelta.y) > 1e-8;
    float2 invUvDelta = float2(hasDeltaX ? rcp(uvDelta.x) : 0.0, hasDeltaY ? rcp(uvDelta.y) : 0.0);
    float2 cellExitOffset = float2(uvDelta.x >= 0.0 ? 1.0 : 0.0, uvDelta.y >= 0.0 ? 1.0 : 0.0);

    float rayPixels = length(endState.pixel - startState.pixel);
    float crossEps = max(1e-6, 1e-3 / max(rayPixels, 1.0));

    // Verify clipped start is not already on/behind a known surface, and advance out of the
    // starting pixel so grazing rays on sloped surfaces never self-hit startCell's flat depth.
    float2 startCoord = uvStart * context.depthSize;
    int2 startCell = (int2)floor(startCoord);
    if (uvDelta.x < 0.0 && startCoord.x == (float)startCell.x && startCell.x > 0)
        startCell.x--;
    if (uvDelta.y < 0.0 && startCoord.y == (float)startCell.y && startCell.y > 0)
        startCell.y--;
    startCell = clamp(startCell, int2(0, 0), depthSizeInt - 1);

    hit.depthQueries++;
    float startSceneDepth;
    bool startSurface = ScreenTrace_LoadPyramidCell(startCell, 0, context, startSceneDepth);
    float startRayDepth = zWStart / invWStart;
    if (startSurface && startRayDepth >= startSceneDepth)
        return false;

    float s = 0.0;
    if (rayPixels > 1e-6)
    {
        float2 startBoundaryUV = ((float2)startCell + cellExitOffset) * invDepthSize;
        float startSx = hasDeltaX ? (startBoundaryUV.x - uvStart.x) * invUvDelta.x : 1.0;
        float startSy = hasDeltaY ? (startBoundaryUV.y - uvStart.y) * invUvDelta.y : 1.0;
        float sStartExit = clamp(min(startSx, startSy), 0.0, 1.0);
        if (sStartExit < 1.0 - 1e-6)
            s = min(max(sStartExit + crossEps, crossEps), 1.0);
    }

    int maxMip = context.pyramidMipCount - 1;
    int mip = 0;
    bool previousInFront = true;
    float previousSceneDepth = startSurface ? startSceneDepth : context.clipPlanes.y;
    int behindCount = 0;
    int budget = max(config.maxSteps * 2, 1);

    [loop]
    for (int stepIndex = 0; stepIndex < budget; ++stepIndex)
    {
        float2 uv = uvStart + uvDelta * s;
        int2 mipSize = max(int2(1, 1), depthSizeInt >> mip);
        float2 cellCoord = uv * (float2)mipSize;
        int2 cell = (int2)floor(cellCoord);
        if (uvDelta.x < 0.0 && cellCoord.x == (float)cell.x && cell.x > 0)
            cell.x--;
        if (uvDelta.y < 0.0 && cellCoord.y == (float)cell.y && cell.y > 0)
            cell.y--;
        cell = clamp(cell, int2(0, 0), mipSize - 1);

        // Compute exact exit progress out of the current mip cell.
        float2 boundaryUV = ((float2)cell + cellExitOffset) / (float2)mipSize;
        float sx = hasDeltaX ? (boundaryUV.x - uvStart.x) * invUvDelta.x : 1.0;
        float sy = hasDeltaY ? (boundaryUV.y - uvStart.y) * invUvDelta.y : 1.0;
        float sCellExit = clamp(min(sx, sy), s, 1.0);

        float zEnter = (zWStart + zWDelta * s) / (invWStart + invWDelta * s);
        float zExit = (zWStart + zWDelta * sCellExit) / (invWStart + invWDelta * sCellExit);
        float zMaxRay = max(zEnter, zExit);

        hit.steps++;
        hit.depthQueries++;
        float sceneDepth;
        bool surface = ScreenTrace_LoadPyramidCell(cell, mip, context, sceneDepth);

        if (!surface || zMaxRay < sceneDepth)
        {
            // Conservative proof that [s, sCellExit] stays strictly in front of geometry.
            previousInFront = true;
            previousSceneDepth = surface ? sceneDepth : context.clipPlanes.y;
            behindCount = 0;
            if (sCellExit >= 1.0 - 1e-6)
            {
                hit.status = ScreenTrace_EndStatus(projected, ray);
                return false;
            }
            s = min(max(sCellExit + crossEps, s + crossEps), 1.0);
            mip = min(mip + 1, maxMip);
            continue;
        }

        if (mip > 0)
        {
            // Advance directly to the depth-plane intersection inside the coarse cell and descend.
            if (zEnter < sceneDepth && zExit >= sceneDepth)
            {
                float denom = zWDelta - sceneDepth * invWDelta;
                if (abs(denom) > 1e-8)
                {
                    float sPlane = (sceneDepth * invWStart - zWStart) / denom;
                    float planeBackoff = max(1e-5, (sCellExit - s) * 1e-4);
                    s = clamp(sPlane - planeBackoff, s, sCellExit);
                }
            }
            mip--;
            continue;
        }

        // mip == 0: exact pixel intersection test.
        float effThickness = config.thickness * (1.0 + max(sceneDepth, 0.0) * depthThicknessScale);
        if (zEnter < sceneDepth && zExit >= sceneDepth)
        {
            float denom = zWDelta - sceneDepth * invWDelta;
            float sHit = abs(denom) > 1e-8
                ? clamp((sceneDepth * invWStart - zWStart) / denom, s, sCellExit)
                : sCellExit;
            float hitInvW = invWStart + invWDelta * sHit;
            hit.uv = uvStart + uvDelta * sHit;
            hit.distance = (dWStart + dWDelta * sHit) / hitInvW;
            hit.eyeDepth = (zWStart + zWDelta * sHit) / hitInvW;
            hit.status = SCREEN_TRACE_HIT;
            return true;
        }

        float delta = zEnter - sceneDepth;
        float prevEffThickness = config.thickness * (1.0 + max(previousSceneDepth, 0.0) * depthThicknessScale);
        bool validBracket = previousInFront
            || (allowBackfaceContinuation && sceneDepth > previousSceneDepth + prevEffThickness);
        if (validBracket && delta >= 0.0 && delta <= effThickness)
        {
            float hitInvW = invWStart + invWDelta * s;
            hit.uv = uvStart + uvDelta * s;
            hit.distance = (dWStart + dWDelta * s) / hitInvW;
            hit.eyeDepth = zEnter;
            hit.status = SCREEN_TRACE_HIT;
            return true;
        }

        // Ray passed behind a foreground occluder (or unbracketed backface): advance past this pixel.
        previousInFront = zExit < sceneDepth;
        previousSceneDepth = sceneDepth;
        if (sCellExit >= 1.0 - 1e-6)
        {
            hit.status = ScreenTrace_EndStatus(projected, ray);
            return false;
        }
        float stepSpan = max(sCellExit - s, crossEps);
        if (allowBackfaceContinuation && !previousInFront)
        {
            behindCount++;
            if (behindCount >= 8 && stepIndex > (budget >> 1))
                stepSpan *= 2.0;
        }
        else
        {
            behindCount = 0;
        }
        s = min(s + stepSpan + crossEps, 1.0);
    }

    hit.status = SCREEN_TRACE_BUDGET;
    return false;
}

bool ScreenTrace_TraceHiZ(RayStepRay ray, ScreenTraceContext context, ScreenTraceConfig config,
    out ScreenTraceHit hit)
{
    return ScreenTrace_TraceHiZEx(ray, context, config, 0.0, false, hit);
}

#endif
