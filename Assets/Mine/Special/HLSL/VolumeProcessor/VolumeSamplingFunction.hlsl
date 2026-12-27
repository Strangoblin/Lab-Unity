// ════════════════════════════════════════════════════════════
//  VolumeSamplingFunction — 物体空间多频纹理采样、垂直剖面与边缘权重
//  依赖 SDFFunction。调用方绑定循环纹理和双精度时钟换算的各频段 UV 相位。
// ════════════════════════════════════════════════════════════
#ifndef VOLUMESAMPLINGFUNCTION_HLSL_INCLUDED
#define VOLUMESAMPLINGFUNCTION_HLSL_INCLUDED

static const int VOLUME_EDGE_NONE = 0;
static const int VOLUME_EDGE_CIRCLE = 1;
static const int VOLUME_EDGE_RECTANGLE = 2;
static const int VOLUME_EDGE_BOX = 3;

struct VolumeSamplingParams
{
    float frequency;
    float middle;
    float thickness;
    float threshold;
    float edgeFade;
    int edgeMode;
    int tapCount;
    float4 scrollA;
    float4 scrollB;
    float2 scrollC;
    float detailBias; // -1 base only, 0 original mix, +1 detail only when available
};

struct VolumeSample
{
    float density;
    float height01;
    float edgeFade;
};

// ════════════════════════════════════════════════════════════
//  Volume_EdgeWeight — 归一化体积边缘权重，宽度按半尺寸计
// ════════════════════════════════════════════════════════════
float Volume_EdgeWeight(float3 uvw, int mode, float fade)
{
    float3 p = 2.0 * uvw - 1.0;
    float coverage;
    if (mode == VOLUME_EDGE_CIRCLE) coverage = SDF_Circle(p.xz, 1.0);
    else if (mode == VOLUME_EDGE_RECTANGLE) coverage = SDF_Square(p.xz, 1.0);
    else if (mode == VOLUME_EDGE_BOX) coverage = SDF_Box(p, 1.0);
    else return 1.0;
    return smoothstep(0.0, max(fade, 1e-6), coverage);
}

// ════════════════════════════════════════════════════════════
//  Volume_TextureDensity — 一次基频采样，按 LOD 最多追加四次倍频采样
// ════════════════════════════════════════════════════════════
float Volume_TextureDensity(TEXTURE2D_PARAM(tex, samp), float2 positionOS, VolumeSamplingParams shape, float lod,
    out float weightSum)
{
    float2 uv = positionOS * shape.frequency;
    float low = SAMPLE_TEXTURE2D_LOD(tex, samp, uv + shape.scrollA.xy, 0).r;
    float octaves = clamp(min(lod, (float)(shape.tapCount - 1)), 0.0, 4.0);
    float detail = 0.0;
    float weight = 0.5;
    weightSum = 1.0;
    static const float ratios[4] = {2.02, 2.23, 2.41, 2.62};
    [unroll]
    for (int i = 0; i < 4; ++i)
    {
        [branch]
        if (i < octaves)
        {
            uv *= ratios[i];
            float2 phase = i == 0 ? shape.scrollA.zw : (i == 1 ? shape.scrollB.xy : (i == 2 ? shape.scrollB.zw : shape.scrollC));
            // Only the finest active octave can be fractional. No second LOD lookup.
            float activeWeight = weight * saturate(octaves - i);
            detail += activeWeight * SAMPLE_TEXTURE2D_LOD(tex, samp, uv + phase, 0).r;
            weightSum += activeWeight;
            weight *= 0.5;
        }
    }
    // Transfer weight between base and detail without changing the total at this LOD.
    // The first detail tap weighs 0.5. Below that, fade back to the base as it disappears.
    float detailWeight = weightSum - 1.0;
    float gain = 1.0 + min(shape.detailBias, 0.0) + max(shape.detailBias, 0.0) / max(detailWeight, 0.5);
    float mixed = low * max(0.0, weightSum - gain * detailWeight) + detail * gain;
    // Retain SSC's original scale at every integer LOD, including a single base tap.
    float scale = 1.0 - 0.5 * saturate(octaves);
    weightSum *= scale;
    return mixed * scale;
}

// ════════════════════════════════════════════════════════════
//  Volume_TextureDensity — 归一化频段权重，避免 LOD 或 tap 数改变均匀介质的密度
// ════════════════════════════════════════════════════════════
float Volume_TextureDensity(TEXTURE2D_PARAM(tex, samp), float2 positionOS, VolumeSamplingParams shape, float lod)
{
    float weightSum;
    float density = Volume_TextureDensity(TEXTURE2D_ARGS(tex, samp), positionOS, shape, lod, weightSum);
    return density / weightSum;
}

// ════════════════════════════════════════════════════════════
//  Volume_HeightProfile — middle 指定密度峰值高度，thickness 调节上下轮廓
// ════════════════════════════════════════════════════════════
float Volume_HeightProfile(float height01, float middle, float thickness)
{
    float left = height01 / max(middle, 1e-5);
    float right = (1.0 - height01) / max(1.0 - middle, 1e-5);
    float profile = height01 <= middle ? left : right;
    return saturate(pow(max(profile, 0.0), max(1e-5, 1.0 - thickness)));
}

// ════════════════════════════════════════════════════════════
//  Volume_HeightDecay — 高度和衰减系数分别使用米与每米，或归一化高度与每层衰减
// ════════════════════════════════════════════════════════════
float Volume_HeightDecay(float height, float fade)
{
    return exp(-max(height, 0.0) * max(fade, 0.0));
}

// ════════════════════════════════════════════════════════════
//  Volume_ShapeSample — 先形成无量纲密度，再裁剪和淡出。观察点与光探针使用同一规则。
// ════════════════════════════════════════════════════════════
VolumeSample Volume_ShapeSample(float noise, float profile, float delta, float height01,
    float threshold, float edgeFade)
{
    VolumeSample value;
    value.height01 = saturate(height01);
    value.edgeFade = edgeFade;
    float density = noise * profile + delta;
    value.density = density < threshold ? 0.0 : saturate(density) * edgeFade;
    return value;
}

// ════════════════════════════════════════════════════════════
//  Volume_Sample — uvw 管理剖面和边界，局部 XZ 米制坐标独立管理纹理频率
// ════════════════════════════════════════════════════════════
VolumeSample Volume_Sample(TEXTURE2D_PARAM(tex, samp), float2 positionOS, float3 uvw,
    VolumeSamplingParams shape, float lod)
{
    float noise = Volume_TextureDensity(TEXTURE2D_ARGS(tex, samp), positionOS, shape, lod);
    float profile = Volume_HeightProfile(saturate(uvw.y), shape.middle, shape.thickness);
    float edge = Volume_EdgeWeight(uvw, shape.edgeMode, shape.edgeFade);
    return Volume_ShapeSample(noise, profile, 0.0, uvw.y, shape.threshold, edge);
}

#endif // VOLUMESAMPLINGFUNCTION_HLSL_INCLUDED
