// ════════════════════════════════════════════════════════════
//  VolumeProcessor — 体积坐标、采样、散射和步进公共入口
//  调用方先引入 URP Core。仅依赖几何射线层，无屏幕首命中与全局纹理绑定。
// ════════════════════════════════════════════════════════════
#ifndef VOLUMEPROCESSOR_HLSL_INCLUDED
#define VOLUMEPROCESSOR_HLSL_INCLUDED

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/VolumeRendering.hlsl"
#include "Assets/Mine/Special/HLSL/MathProcessor/HashFunction.hlsl"
#include "Assets/Mine/Special/HLSL/MathProcessor/TransformFunction.hlsl"
#include "Assets/Mine/Special/HLSL/MathProcessor/SDFFunction.hlsl"
#include "Assets/Mine/Special/HLSL/RayProcessor/RayStepFunction.hlsl"
#include "Assets/Mine/Special/HLSL/VolumeProcessor/VolumeSpaceFunction.hlsl"
#include "Assets/Mine/Special/HLSL/VolumeProcessor/VolumeSamplingFunction.hlsl"
#include "Assets/Mine/Special/HLSL/VolumeProcessor/VolumeLightingFunction.hlsl"
#include "Assets/Mine/Special/HLSL/VolumeProcessor/VolumeMarchFunction.hlsl"

#endif // VOLUMEPROCESSOR_HLSL_INCLUDED
