// ════════════════════════════════════════════════════════════
//  FiberFunction.hlsl — 纤维族入口：织物 KM/SGGX、毛发 R/TRT 与绒面 Charlie
//  用法：调用方引入 Assets/Mine/Special/HLSL/RenderProcessor.hlsl。
//  依赖：调用方先 include Core.hlsl，提供 real 类型与 PI；本库零 CBUFFER。
//  成员：FabricFunction（织物薄层）、HairFunction（毛发高光瓣）、SheenFunction（绒面高光瓣）。
//  家族入口是「零兄弟 include」规则的唯一例外；三个子库仍可独立 include。
// ════════════════════════════════════════════════════════════

#ifndef FIBERFUNCTION_HLSL_INCLUDED
#define FIBERFUNCTION_HLSL_INCLUDED

#include "Assets/Mine/Special/HLSL/RenderProcessor/FabricFunction.hlsl"
#include "Assets/Mine/Special/HLSL/RenderProcessor/HairFunction.hlsl"
#include "Assets/Mine/Special/HLSL/RenderProcessor/SheenFunction.hlsl"

#endif // FIBERFUNCTION_HLSL_INCLUDED
