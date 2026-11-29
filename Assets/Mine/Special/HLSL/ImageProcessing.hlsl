// ═══════════════════════════════════════════════════════════
//  ImageProcessing — 图像滤波、色彩、HDR 方向采样、时域累积与标量遮罩。
//  完整接口建议使用 shader target 4.5。
// ═══════════════════════════════════════════════════════════
#ifndef IMAGEPROCESSING_HLSL_INCLUDED
#define IMAGEPROCESSING_HLSL_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
#include "Assets/Mine/Special/HLSL/Math/HashFunction.hlsl"

#include "Assets/Mine/Special/HLSL/ImageProcessing/BlurFunction.hlsl"
#include "Assets/Mine/Special/HLSL/ImageProcessing/HSV.hlsl"
#include "Assets/Mine/Special/HLSL/ImageProcessing/HDRMapFunction.hlsl"
#include "Assets/Mine/Special/HLSL/ImageProcessing/TemporalFunction.hlsl"
#include "Assets/Mine/Special/HLSL/ImageProcessing/MaskFunction.hlsl"

#endif // IMAGEPROCESSING_HLSL_INCLUDED
