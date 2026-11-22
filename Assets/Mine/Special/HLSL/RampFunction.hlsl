//RampFunction.hlsl
#ifndef RAMP_FUNCTION_INCLUDED
#define RAMP_FUNCTION_INCLUDED

// 色带采样库。
// 调用方需先 include URP Core.hlsl 声明 TEXTURE2D/SAMPLER 宏，
// 并在 Properties 中声明 _RampMap（[NoScaleOffset] 2D），
// 赋入 RampBaker 生成的 width×1 线性色带纹理。

TEXTURE2D(_RampMap);
SAMPLER(sampler_RampMap);

// 色带采样：t ∈ [0,1]，纹理高度为 1，v 固定 0.5。
half4 Ramp_Sample(float t)
{
    return SAMPLE_TEXTURE2D_LOD(_RampMap, sampler_RampMap, float2(saturate(t), 0.5), 0);
}

#endif
