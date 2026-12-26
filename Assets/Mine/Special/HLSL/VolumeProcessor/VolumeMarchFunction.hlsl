// ════════════════════════════════════════════════════════════
//  VolumeMarchFunction — 任意步数的体积步进与纹理密度积分
//  通过 VolumeProcessor 引入。ray 使用局部米制坐标，interval 为原始包围体区间。
// ════════════════════════════════════════════════════════════
#ifndef VOLUMEMARCHFUNCTION_HLSL_INCLUDED
#define VOLUMEMARCHFUNCTION_HLSL_INCLUDED

struct VolumeMarch
{
    int stepCount;
    float distance;
    float stride;
    float stop;
    float gridEnd;
};

// ════════════════════════════════════════════════════════════
//  Volume_BeginMarch — 分离采样格与可见区间，遮挡物只截断循环，不挪动前方样本
// ════════════════════════════════════════════════════════════
bool Volume_BeginMarch(float2 interval, float2 visibleRange, int steps, float jitter, out VolumeMarch march)
{
    march = (VolumeMarch)0;
    float start = max(interval.x, visibleRange.x);
    march.stop = min(interval.y, visibleRange.y);
    if (steps <= 0 || march.stop <= start)
        return false;
    march.stepCount = steps;
    march.stride = (interval.y - interval.x) / steps;
    march.gridEnd = interval.y;
    march.distance = start + saturate(jitter) * march.stride;
    return march.distance < march.stop;
}

// ════════════════════════════════════════════════════════════
//  Volume_BandEnd — 四段累计上界 ceil(count * band / 4)，最后一段正好结束在 count
// ════════════════════════════════════════════════════════════
int Volume_BandEnd(int count, int band)
{
    return (count / 4) * band + ((count % 4) * band + 3) / 4;
}

// ════════════════════════════════════════════════════════════
//  Volume_TakeStep — 共享采样网格，调用方决定密度映射和积分权重
// ════════════════════════════════════════════════════════════
bool Volume_TakeStep(inout VolumeMarch march, float transmittance, float earlyExit,
    out float distance, out float stepLength)
{
    distance = march.distance;
    stepLength = min(march.stride, march.gridEnd - distance);
    if (distance >= march.stop || transmittance <= earlyExit)
        return false;
    march.distance += stepLength;
    return true;
}

// ════════════════════════════════════════════════════════════
//  Volume_March — 同层的观察点和光探针使用相同的密度与纹理 LOD
// ════════════════════════════════════════════════════════════
void Volume_March(TEXTURE2D_PARAM(tex, samp), RayStepRay rayOS, float3 size, VolumeMarch march,
    VolumeSamplingParams shape, VolumeLightingParams lighting, VolumeLight source,
    float earlyExit, inout VolumeResult result)
{
    int index = 0;
    [unroll]
    for (int band = 1; band <= 4; ++band)
    {
        int end = Volume_BandEnd(march.stepCount, band);
        int lod = 5 - band;
        [loop]
        for (; index < end; ++index)
        {
            float distance, stepLength;
            if (!Volume_TakeStep(march, result.transmittance, earlyExit, distance, stepLength))
                return;

            float3 p = RayStep_Position(rayOS, distance);
            VolumeSample value = Volume_Sample(TEXTURE2D_ARGS(tex, samp), p.xz, Volume_UVW(p, size), shape, lod);
            [branch]
            if (value.density > 0.0)
            {
                float3 probe = p + source.probeOffsetOS;
                VolumeSample shadow = Volume_Sample(TEXTURE2D_ARGS(tex, samp), probe.xz, Volume_UVW(probe, size), shape, lod);
                float3 radiance = Volume_Radiance(lighting, source, value.height01, shadow.density);
                float opticalDepth = value.density * stepLength / max(lighting.softness, 0.001);
                Volume_IntegrateStep(result, radiance, opticalDepth);
            }
        }
    }
}

#endif // VOLUMEMARCHFUNCTION_HLSL_INCLUDED
