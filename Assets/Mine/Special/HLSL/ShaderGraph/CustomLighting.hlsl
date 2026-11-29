// ════════════════════════════════════════════════════════════
//  CustomLighting — DEPRECATED：现有 Shader Graph 的主光节点适配
// ════════════════════════════════════════════════════════════
// 主光转发到 LightFunction，并提供现有节点所用的 _float / _half 接口。
#ifndef CUSTOM_LIGHTING_INCLUDED
#define CUSTOM_LIGHTING_INCLUDED

#if !defined(SHADERGRAPH_PREVIEW)
#include "Assets/Mine/Special/HLSL/RenderProcessor/NPRFunction.hlsl"
#include "Assets/Mine/Special/HLSL/RenderProcessor/LightFunction.hlsl"
#endif

#pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
#pragma multi_compile _ _SHADOWS_SOFT

// Main Light Functions
void MainLight_float(float3 WorldPos, out float3 Direction, out float3 Color, out float DistanceAtten, out float ShadowAtten)
{
#if SHADERGRAPH_PREVIEW
    Direction = float3(0.5, 0.5, 0);
    Color = 1;
    DistanceAtten = 1;
    ShadowAtten = 1;
#else
    Light mainLight = Light_GetMainLight(WorldPos);
    Direction = mainLight.direction;
    Color = mainLight.color;
    DistanceAtten = mainLight.distanceAttenuation;
    ShadowAtten = mainLight.shadowAttenuation;

#endif
}

void MainLight_half(float3 WorldPos, out half3 Direction, out half3 Color, out half DistanceAtten, out half ShadowAtten)
{
    float3 direction;
    float3 color;
    float distanceAtten;
    float shadowAtten;
    MainLight_float(WorldPos, direction, color, distanceAtten, shadowAtten);
    Direction = half3(direction);
    Color = half3(color);
    DistanceAtten = half(distanceAtten);
    ShadowAtten = half(shadowAtten);
}

#endif
