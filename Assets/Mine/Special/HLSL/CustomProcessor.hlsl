// ═══════════════════════════════════════════════════════════
//  CustomProcessor — 自定义屏幕采样、深度差、色彩、法线、视差、投影及色带。
// ═══════════════════════════════════════════════════════════
#ifndef CUSTOMPROCESSOR_HLSL_INCLUDED
#define CUSTOMPROCESSOR_HLSL_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"

#include "Assets/Mine/Special/HLSL/CustomProcessor/DeclareCustomTexture.hlsl"
#include "Assets/Mine/Special/HLSL/CustomProcessor/DepthDiffFunction.hlsl"
#include "Assets/Mine/Special/HLSL/CustomProcessor/HSVFunction.hlsl"
#include "Assets/Mine/Special/HLSL/CustomProcessor/NormalFunction.hlsl"
#include "Assets/Mine/Special/HLSL/CustomProcessor/ParallaxFunction.hlsl"
#include "Assets/Mine/Special/HLSL/CustomProcessor/ProjectionFunction.hlsl"
#include "Assets/Mine/Special/HLSL/CustomProcessor/RampFunction.hlsl"

#endif // CUSTOMPROCESSOR_HLSL_INCLUDED
