// ═══════════════════════════════════════════════════════════
//  ImageProcessor — 滤波、HDR 方向采样、时域累积与覆盖度。
//  自行绑定相机资源的 Compute 可在引入前定义 IMAGEPROCESSING_TEMPORAL_ONLY。
// ═══════════════════════════════════════════════════════════
#ifndef IMAGEPROCESSOR_HLSL_INCLUDED
#define IMAGEPROCESSOR_HLSL_INCLUDED

#if !defined(IMAGEPROCESSING_TEMPORAL_ONLY)
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
#include "Assets/Mine/Special/HLSL/MathProcessor/HashFunction.hlsl"

#include "Assets/Mine/Special/HLSL/ImageProcessor/BlurFunction.hlsl"
#include "Assets/Mine/Special/HLSL/ImageProcessor/HDRMapFunction.hlsl"
#include "Assets/Mine/Special/HLSL/ImageProcessor/MaskFunction.hlsl"
#endif

#include "Assets/Mine/Special/HLSL/ImageProcessor/TemporalFunction.hlsl"

#endif // IMAGEPROCESSOR_HLSL_INCLUDED
