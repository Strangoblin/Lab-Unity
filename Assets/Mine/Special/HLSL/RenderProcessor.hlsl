// ═══════════════════════════════════════════════════════════
//  RenderProcessor — 灯光、风格化光照、描边、通用散射与材质模型。
// ═══════════════════════════════════════════════════════════
#ifndef RENDERPROCESSOR_HLSL_INCLUDED
#define RENDERPROCESSOR_HLSL_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

#include "Assets/Mine/Special/HLSL/RenderProcessor/NPRFunction.hlsl"
#include "Assets/Mine/Special/HLSL/RenderProcessor/LightFunction.hlsl"
#include "Assets/Mine/Special/HLSL/RenderProcessor/OutlineFunction.hlsl"
#include "Assets/Mine/Special/HLSL/RenderProcessor/ENVFunction.hlsl"
#include "Assets/Mine/Special/HLSL/RenderProcessor/PBRFunction.hlsl"
#include "Assets/Mine/Special/HLSL/RenderProcessor/FiberFunction.hlsl"
#include "Assets/Mine/Special/HLSL/RenderProcessor/GlitterFunction.hlsl"
#include "Assets/Mine/Special/HLSL/RenderProcessor/ThinFilmFunction.hlsl"
#include "Assets/Mine/Special/HLSL/RenderProcessor/SSSFunction.hlsl"
#include "Assets/Mine/Special/HLSL/RenderProcessor/TransparentShadowAnalyticFunction.hlsl"

#endif // RENDERPROCESSOR_HLSL_INCLUDED
