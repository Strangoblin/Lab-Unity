// ═══════════════════════════════════════════════════════════
//  ScreenSpace — 屏幕纹理采样、深度比较、投影步进与屏幕空间追踪。
//  自定义追踪深度资源时，先定义 SCREEN_TRACE_LOAD_DEPTH / SCREEN_TRACE_LOAD_PYRAMID。
//  仅用自定义深度运行追踪时，可再定义 SCREENSPACE_TRACE_ONLY。
// ═══════════════════════════════════════════════════════════
#ifndef SCREENSPACE_HLSL_INCLUDED
#define SCREENSPACE_HLSL_INCLUDED

#if !defined(SCREENSPACE_TRACE_ONLY)
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"

#include "Assets/Mine/Special/HLSL/ScreenSpace/DeclareCustomTexture.hlsl"
#include "Assets/Mine/Special/HLSL/ScreenSpace/DepthDiffFunction.hlsl"
#endif

#include "Assets/Mine/Special/HLSL/ScreenSpace/RayStepFunction.hlsl"
#include "Assets/Mine/Special/HLSL/ScreenSpace/ScreenSpaceTraceFunction.hlsl"

#endif // SCREENSPACE_HLSL_INCLUDED
