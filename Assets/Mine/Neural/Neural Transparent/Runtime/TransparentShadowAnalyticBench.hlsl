// ════════════════════════════════════════════════════════════
//  TransparentShadowAnalyticBench.hlsl — T4.6 基准薄封装（复用项目共享 HLSL 库）
//
//  解析档 2（厚透镜雅可比）与解析档 3（前向 Splat + 解析粗糙度滤波）现已正式收入
//  Assets/Mine/Special/HLSL/RenderProcessor/TransparentShadowAnalyticFunction.hlsl，
//  本文件仅负责将全局纹理绑定转调至共享无状态函数。
// ════════════════════════════════════════════════════════════
#ifndef NEURAL_TRANSPARENT_SHADOW_ANALYTIC_BENCH_INCLUDED
#define NEURAL_TRANSPARENT_SHADOW_ANALYTIC_BENCH_INCLUDED

#include "TransparentShadowT45.hlsl"
#include "Assets/Mine/Special/HLSL/RenderProcessor/TransparentShadowAnalyticFunction.hlsl"

// ════════════════════════════════════════════════════════════
//  TransparentShadowBench_AnalyticFresnelBeer — 解析档 1（1-Tap 物理直透）
// ════════════════════════════════════════════════════════════
float3 TransparentShadowBench_AnalyticFresnelBeer(float3 positionWS)
{
    return TransparentShadowT4_DirectTransmission(positionWS);
}

// ════════════════════════════════════════════════════════════
//  TransparentShadowBench_AnalyticJacobian — 解析档 2（转调共享库）
// ════════════════════════════════════════════════════════════
float3 TransparentShadowBench_AnalyticJacobian(float3 positionWS, float stencilStepUV)
{
    return TransparentShadow_AnalyticJacobian(
        positionWS,
        TEXTURE2D_ARGS(_TransparentShadowColorTexture, sampler_TransparentShadowColorTexture),
        TEXTURE2D_ARGS(_TransparentShadowDepthTexture, sampler_TransparentShadowDepthTexture),
        _TransparentShadowWorldToLight,
        _TransparentShadowParams,
        _TransparentShadowDepth,
        stencilStepUV);
}

// ════════════════════════════════════════════════════════════
//  TransparentShadowBench_AnalyticSplatFilter — 解析档 3（转调共享库）
// ════════════════════════════════════════════════════════════
float3 TransparentShadowBench_AnalyticSplatFilter(float3 positionWS, float causticTexelUV)
{
    return TransparentShadow_AnalyticSplatFilter(
        positionWS,
        TEXTURE2D_ARGS(_TransparentShadowColorTexture, sampler_TransparentShadowColorTexture),
        TEXTURE2D_ARGS(_TransparentShadowDepthTexture, sampler_TransparentShadowDepthTexture),
        TEXTURE2D_ARGS(_TransparentCausticTexture, sampler_TransparentCausticTexture),
        _TransparentShadowWorldToLight,
        _TransparentShadowParams,
        _TransparentShadowDepth,
        causticTexelUV);
}

#endif
