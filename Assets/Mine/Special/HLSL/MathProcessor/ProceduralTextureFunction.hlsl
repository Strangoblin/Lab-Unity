// ════════════════════════════════════════════════════════════
//  ProceduralTextureFunction — 程序化纹理与轮廓起伏。
//  可直接 include 或从 MathProcessor.hlsl 引入；只依赖 HashFunction。
//  输入为连续坐标，先乘频率再采样，例如 Noise_Perlin1D(uv.x * 5.0)。
//  零 URP、纹理和全局参数依赖。
// ════════════════════════════════════════════════════════════
#ifndef PROCEDURALTEXTUREFUNCTION_HLSL_INCLUDED
#define PROCEDURALTEXTUREFUNCTION_HLSL_INCLUDED

#include "HashFunction.hlsl"

// 对应 Blender Noise Texture 的 1D、Detail=0 的 Fac 用法。输出 [0,1]。
float Noise_Perlin1D(float coordinate)
{
    float cell = floor(coordinate);
    float t = coordinate - cell;
    float leftGradient = step(0.5, Hash_FracGrid11(cell)) * 2.0 - 1.0;
    float rightGradient = step(0.5, Hash_FracGrid11(cell + 1.0)) * 2.0 - 1.0;
    float weight = t * t * t * (t * (t * 6.0 - 15.0) + 10.0);
    return lerp(leftGradient * t, rightGradient * (t - 1.0), weight) + 0.5;
}

// 对应 Blender Voronoi Texture 的 1D F1 Distance 用法。返回最近点距离 [0,1]，单位为格宽。
float Noise_Voronoi1D(float coordinate)
{
    float cell = floor(coordinate);
    float offset = coordinate - cell;
    // 特征点使用偏移后的格点键，与 Perlin 梯度错开。
    float key = cell + 19.0;
    float previousPoint = Hash_FracGrid11(key - 1.0);
    float currentPoint = Hash_FracGrid11(key);
    float nextPoint = Hash_FracGrid11(key + 1.0);
    return min(abs(offset - currentPoint), min(offset + 1.0 - previousPoint, nextPoint + 1.0 - offset));
}

// 平滑的有符号起伏 [-1,1]。轮廓位移可用 normalOS * amplitude * Noise_Sine3D(positionOS * frequency)。
float Noise_Sine3D(float3 position)
{
    float3 phase = float3(
        dot(position, float3(0.81, 0.37, 0.46)),
        dot(position, float3(-0.37, 0.92, 0.11)),
        dot(position, float3(-0.39, -0.26, 0.88))
    );
    float3 waves = sin(phase + sin(phase.yzx * 1.73 + float3(0.0, 1.7, 3.1)));
    return dot(waves, float3(0.5, 0.3, 0.2));
}

#endif // PROCEDURALTEXTUREFUNCTION_HLSL_INCLUDED
