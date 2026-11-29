// ═══════════════════════════════════════════════════════════
//  UniversalRendering — 灯光查询、风格化光照、法线处理、描边与材质模型。
//  完整接口建议使用 shader target 4.5。
// ═══════════════════════════════════════════════════════════
#ifndef UNIVERSALRENDERING_HLSL_INCLUDED
#define UNIVERSALRENDERING_HLSL_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

#include "Assets/Mine/Special/HLSL/UniversalRendering/LightFunction.hlsl"
#include "Assets/Mine/Special/HLSL/UniversalRendering/NPRFunction.hlsl"
#include "Assets/Mine/Special/HLSL/UniversalRendering/AdditionalLightsFunction.hlsl"
#include "Assets/Mine/Special/HLSL/UniversalRendering/NormalFunction.hlsl"
#include "Assets/Mine/Special/HLSL/UniversalRendering/BlendFunction.hlsl"
#include "Assets/Mine/Special/HLSL/UniversalRendering/RampFunction.hlsl"
#include "Assets/Mine/Special/HLSL/UniversalRendering/OutlineFunction.hlsl"
#include "Assets/Mine/Special/HLSL/UniversalRendering/ENVFunction.hlsl"
#include "Assets/Mine/Special/HLSL/UniversalRendering/HairFunction.hlsl"
#include "Assets/Mine/Special/HLSL/UniversalRendering/FabricFunction.hlsl"
#include "Assets/Mine/Special/HLSL/UniversalRendering/PBRFunction.hlsl"
#include "Assets/Mine/Special/HLSL/UniversalRendering/SSSFunction.hlsl"
#include "Assets/Mine/Special/HLSL/UniversalRendering/ParallaxFunction.hlsl"

#endif // UNIVERSALRENDERING_HLSL_INCLUDED
