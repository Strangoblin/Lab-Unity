// ═══════════════════════════════════════════════════════════
//  RayProcessor — 射线投影、步进与屏幕空间追踪。
//  仅用自定义深度时定义 SCREENSPACE_TRACE_ONLY 和两种 SCREEN_TRACE_LOAD 宏。
// ═══════════════════════════════════════════════════════════
#ifndef RAYPROCESSOR_HLSL_INCLUDED
#define RAYPROCESSOR_HLSL_INCLUDED

#if !defined(SCREENSPACE_TRACE_ONLY)
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#endif

#include "Assets/Mine/Special/HLSL/RayProcessor/RayStepFunction.hlsl"
#include "Assets/Mine/Special/HLSL/RayProcessor/ScreenSpaceTraceFunction.hlsl"

#endif // RAYPROCESSOR_HLSL_INCLUDED
