// ════════════════════════════════════════════════════════════
//  VolumeLightingFunction — 双色体积光照、峰值归一化 HG 与前向透射积分
//  依赖 Core VolumeRendering。颜色使用线性空间，光照探针偏移和消光长度均按米。
// ════════════════════════════════════════════════════════════
#ifndef VOLUMELIGHTINGFUNCTION_HLSL_INCLUDED
#define VOLUMELIGHTINGFUNCTION_HLSL_INCLUDED

struct VolumeLightingParams
{
    float3 baseColorA;
    float3 baseColorB;
    float phaseG;
    float secondaryScattering;
    float ambientIntensity;
    float lightDistance;
    float softness;
};

struct VolumeLight
{
    float3 probeOffsetOS;
    float3 color;
    float phase;
    float3 ambientGround;
    float3 ambientSky;
};

struct VolumeResult
{
    float3 radiance;
    float transmittance;
};

// ════════════════════════════════════════════════════════════
//  Volume_Empty — 未进入介质时保持完全透射
// ════════════════════════════════════════════════════════════
VolumeResult Volume_Empty()
{
    VolumeResult result;
    result.radiance = 0.0;
    result.transmittance = 1.0;
    return result;
}

// ════════════════════════════════════════════════════════════
//  Volume_DualScattering — 前向 HG 加各向同性散射瓣，两个瓣均按正向峰值归一化
// ════════════════════════════════════════════════════════════
float Volume_DualScattering(float cosineTheta, float phaseG, float secondary)
{
    float g = clamp(phaseG, -0.999, 0.999);
    float phase = HenyeyGreensteinPhaseFunction(g, cosineTheta)
                / HenyeyGreensteinPhaseFunction(g, 1.0);
    return phase + max(0.0, secondary);
}

// ════════════════════════════════════════════════════════════
//  Volume_PrepareLight — 每条射线每层只计算一次主光相位与探针偏移
// ════════════════════════════════════════════════════════════
VolumeLight Volume_PrepareLight(VolumeLightingParams lighting, float3 rayDirOS,
    float3 lightDirOS, float3 lightColor, float3 ambientGround, float3 ambientSky)
{
    VolumeLight source;
    source.probeOffsetOS = lightDirOS * max(0.0, lighting.lightDistance);
    source.color = lightColor;
    source.phase = Volume_DualScattering(dot(rayDirOS, lightDirOS), lighting.phaseG, lighting.secondaryScattering);
    source.ambientGround = ambientGround;
    source.ambientSky = ambientSky;
    return source;
}

// ════════════════════════════════════════════════════════════
//  Volume_Radiance — 由探针遮光决定双色权重，按相对高度混合环境光
// ════════════════════════════════════════════════════════════
float3 Volume_Radiance(VolumeLightingParams lighting, VolumeLight source, float height01, float probeDensity)
{
    float shadow = 1.0 - saturate(probeDensity);
    float3 albedo = lerp(lighting.baseColorB, lighting.baseColorA, shadow * shadow * shadow);
    float3 ambient = lerp(source.ambientGround, source.ambientSky, height01) * max(0.0, lighting.ambientIntensity);
    return (source.color * shadow * source.phase + ambient) * albedo;
}

// ════════════════════════════════════════════════════════════
//  Volume_IntegrateStep — Beer-Lambert 消光，前层透射率同时作用于本步散射
// ════════════════════════════════════════════════════════════
void Volume_IntegrateStep(inout VolumeResult result, float3 radiance, float opticalDepth)
{
    float transmission = exp(-max(opticalDepth, 0.0));
    result.radiance += radiance * ((1.0 - transmission) * result.transmittance);
    result.transmittance *= transmission;
}

// ════════════════════════════════════════════════════════════
//  Volume_IntegrateSample — 探针直接提供遮光密度。Softness 只换算观察方向的光学厚度。
//  可选的第二介质传入该步内已积分的光学厚度，单层路径无需做加权除法。
// ════════════════════════════════════════════════════════════
void Volume_IntegrateSample(inout VolumeResult result, VolumeLightingParams lighting, VolumeLight source,
    VolumeSample value, float probeDensity, float stepLength, float3 otherColor, float otherDepth)
{
    if (value.density <= 0.0)
    {
        if (otherDepth > 0.0)
            Volume_IntegrateStep(result, otherColor, otherDepth);
        return;
    }

    float depth = value.density * stepLength / max(lighting.softness, 0.001);
    float3 radiance = Volume_Radiance(lighting, source, value.height01, probeDensity);
    if (otherDepth > 0.0)
        radiance = lerp(radiance, otherColor, otherDepth / (depth + otherDepth));
    Volume_IntegrateStep(result, radiance, depth + otherDepth);
}

#endif // VOLUMELIGHTINGFUNCTION_HLSL_INCLUDED
