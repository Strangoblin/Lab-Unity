// ════════════════════════════════════════════════════════════
//  VolumeMarchFunction — 任意步数的体积步进与纹理密度积分
//  通过 VolumeProcessor 引入。ray 使用局部米制坐标，interval 为原始包围体区间。
// ════════════════════════════════════════════════════════════
#ifndef VOLUMEMARCHFUNCTION_HLSL_INCLUDED
#define VOLUMEMARCHFUNCTION_HLSL_INCLUDED

struct VolumeMarch
{
    int stepCount;
    float start;
    float stride;
    float stop;
    float jitter;
};

// ════════════════════════════════════════════════════════════
//  Volume_HeightLayer — 求一次世界空间盒与可见射线的交集，供整段或分步积分
// ════════════════════════════════════════════════════════════
struct VolumeHeightLayer
{
    float2 interval;
    float floorY;
    float extinction;
    float heightFade;
};

VolumeHeightLayer Volume_HeightLayer(RayStepRay rayWS, float3 centerWS, float3 size,
    float extinction, float heightFade)
{
    VolumeHeightLayer layer = (VolumeHeightLayer)0;
    if (extinction <= 0.0) return layer;
    float2 hit;
    if (!Volume_BoxInterval(rayWS, centerWS, size, hit)) return layer;
    layer.interval = Volume_Overlap(hit, rayWS.distanceRange);
    layer.floorY = centerWS.y - 0.5 * size.y;
    layer.extinction = extinction;
    layer.heightFade = max(0.0, heightFade);
    return layer;
}

// ════════════════════════════════════════════════════════════
//  Volume_HeightOpticalDepth — 从较低端积分指数高度雾，近水平或零衰减时使用极限展开
// ════════════════════════════════════════════════════════════
float Volume_HeightOpticalDepth(RayStepRay rayWS, VolumeHeightLayer layer, float2 segment)
{
    float2 span = Volume_Overlap(layer.interval, segment);
    float lengthWS = span.y - span.x;
    if (lengthWS <= 0.0) return 0.0;
    float lower = rayWS.origin.y - layer.floorY + rayWS.direction.y * (rayWS.direction.y < 0 ? span.y : span.x);
    float dy = abs(rayWS.direction.y) * lengthWS * layer.heightFade;
    float mean = dy < 0.001 ? 1.0 - 0.5 * dy : (1.0 - exp(-dy)) / dy;
    return layer.extinction * lengthWS * Volume_HeightDecay(lower, layer.heightFade) * mean;
}

// ════════════════════════════════════════════════════════════
//  Volume_BeginMarch — 分离采样格与可见区间，遮挡物只截断循环，不挪动前方样本
// ════════════════════════════════════════════════════════════
bool Volume_BeginMarch(float2 interval, float2 visibleRange, int steps, float jitter, out VolumeMarch march)
{
    march = (VolumeMarch)0;
    float2 visible = Volume_Overlap(interval, visibleRange);
    march.start = visible.x;
    march.stop = visible.y;
    if (steps <= 0 || march.stop <= march.start)
        return false;
    march.stepCount = steps;
    march.stride = (interval.y - interval.x) / steps;
    march.jitter = saturate(jitter);
    return true;
}

// ════════════════════════════════════════════════════════════
//  Volume_AdaptiveJitter — 短步采中心，长步或低预算逐渐引入屏幕 Hash 抑制条带
// ════════════════════════════════════════════════════════════
float Volume_AdaptiveJitter(float2 screenUV, float stride, int steps, float height, float frequency)
{
    // Compare the stride with the vertical profile and 1/40 of a texture cycle.
    float footprint = stride * max(rcp(max(height, 1e-5)), 40.0 * abs(frequency));
    float coarse = smoothstep(0.5, 1.8, footprint);
    float sparse = (1.0 - smoothstep(6.0, 12.0, (float)steps)) * smoothstep(0.1, 0.6, footprint);
    return lerp(0.5, Hash_Sine21(screenUV), max(coarse, sparse));
}

// ════════════════════════════════════════════════════════════
//  Volume_BeginAdaptiveMarch — 由每层实际步长、层高和频率确定采样偏移
// ════════════════════════════════════════════════════════════
bool Volume_BeginAdaptiveMarch(float2 interval, float2 visibleRange, int steps, float2 screenUV,
    float height, float frequency, out VolumeMarch march)
{
    if (!Volume_BeginMarch(interval, visibleRange, steps, 0.5, march))
        return false;
    float stride = min(march.stride, march.stop - march.start);
    march.jitter = Volume_AdaptiveJitter(screenUV, stride, steps, height, frequency);
    return true;
}

// ════════════════════════════════════════════════════════════
//  Volume_TakeStep — 先裁剪本步积分区间，再在区间内抖动。索引定位避免累计漂移。
// ════════════════════════════════════════════════════════════
bool Volume_TakeStep(VolumeMarch march, int index, float transmittance, float earlyExit,
    out float2 segment, out float distance)
{
    segment.x = march.start + index * march.stride;
    segment.y = index + 1 == march.stepCount ? march.stop : min(march.stop, march.start + (index + 1) * march.stride);
    distance = lerp(segment.x, segment.y, march.jitter);
    return segment.y > segment.x && transmittance > earlyExit;
}

// ════════════════════════════════════════════════════════════
//  Volume_March — 同层的观察点和光探针使用相同的密度与纹理 LOD
// ════════════════════════════════════════════════════════════
void Volume_March(TEXTURE2D_PARAM(tex, samp), RayStepRay rayOS, float3 size, VolumeMarch march,
    VolumeSamplingParams shape, VolumeLightingParams lighting, VolumeLight source,
    float earlyExit, inout VolumeResult result)
{
    [loop]
    for (int i = 0; i < march.stepCount; ++i)
    {
        float2 segment;
        float distance;
        if (!Volume_TakeStep(march, i, result.transmittance, earlyExit, segment, distance))
            break;

        float lod = Volume_DistanceLOD(distance, shape.frequency);
        float3 p = RayStep_Position(rayOS, distance);
        VolumeSample value = Volume_Sample(TEXTURE2D_ARGS(tex, samp), p.xz, Volume_UVW(p, size), shape, lod);
        [branch]
        if (value.density > 0.0)
        {
            float3 probe = p + source.probeOffsetOS;
            VolumeSample shadow = Volume_Sample(TEXTURE2D_ARGS(tex, samp), probe.xz, Volume_UVW(probe, size), shape, lod);
            Volume_IntegrateSample(result, lighting, source, value, shadow.density, segment.y - segment.x, 0.0, 0.0);
        }
    }
}

#endif // VOLUMEMARCHFUNCTION_HLSL_INCLUDED
