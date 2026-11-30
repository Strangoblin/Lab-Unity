// ════════════════════════════════════════════════════════════
//  PBRToonCommon — 材质布局、贴图输入和各 Pass 共用的顶点处理。
// ════════════════════════════════════════════════════════════
#ifndef PBRTOONCOMMON_HLSL_INCLUDED
#define PBRTOONCOMMON_HLSL_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"

TEXTURE2D(_MainTex);
SAMPLER(sampler_MainTex);
TEXTURE2D(_NormalTex);
SAMPLER(sampler_NormalTex);

// 所有 Pass 使用同一份布局，变体开关不影响材质字段。
CBUFFER_START(UnityPerMaterial)
    float4 _BaseColor;
    float4 _MainTex_ST;
    float4 _NormalTex_ST;
    float4 _AOTex_ST;
    float4 _EmissionTex_ST;
    float4 _MicroTex_ST;
    float _EnableCelToon;
    float _EnableOutline;
    float _EnableFabric;
    float _EnableMicro;
    float _Brightness;
    float _Roughness;
    float _Metallic;
    float _FillLightIntensity;
    float _FillLightWeight;
    float _Anisotropy;
    float _SSSScatter;
    float _SSSWeight;
    float _ToonWeight;
    float _ToonRange;
    float _ToonSmoothness;
    float _RimRange;
    float _RimIntensity;
    float _OutlineColor;
    float _OutlineScale;
    float _MaskBlurWeight;
    float _FabricCoverage;
    float _FabricSheen;
    float4 _ShadowColor;
    float4 _FresnelColor;
    float4 _FabricColor;
    float4 _SSSLut_TexelSize;
    float4 _FabricLut_TexelSize;
    float4 _MicroTex_TexelSize;
CBUFFER_END

struct PBRAttributes
{
    float4 positionOS  : POSITION;
    float3 normalOS    : NORMAL;
    float4 tangentOS   : TANGENT;
    float2 uv          : TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct PBRVaryings
{
    float4 positionCS  : SV_POSITION;
    float3 positionWS  : TEXCOORD0;
    float3 normalWS    : TEXCOORD1;
    float3 tangentWS   : TEXCOORD2;
    float3 bitangentWS : TEXCOORD3;
    float2 uv          : TEXCOORD4;
    half fogFactor     : TEXCOORD5;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

// ════════════════════════════════════════════════════════════
//  PBRToonSampleBaseColor — Forward 与描边共用底色采样。
// ════════════════════════════════════════════════════════════
float4 PBRToonSampleBaseColor(float2 uv)
{
    return SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, TRANSFORM_TEX(uv, _MainTex)) * _BaseColor;
}

// ════════════════════════════════════════════════════════════
//  PBRToonSampleNormalTS — 使用法线贴图自身的 UV 变换。
// ════════════════════════════════════════════════════════════
float3 PBRToonSampleNormalTS(float2 uv)
{
    return UnpackNormal(SAMPLE_TEXTURE2D(_NormalTex, sampler_NormalTex, TRANSFORM_TEX(uv, _NormalTex)));
}

// ════════════════════════════════════════════════════════════
//  PBRToonNormalToWorld — 使用插值后的全精度切线基变换法线。
// ════════════════════════════════════════════════════════════
float3 PBRToonNormalToWorld(PBRVaryings input, float3 normalTS)
{
    return normalize(
        input.tangentWS   * normalTS.x +
        input.bitangentWS * normalTS.y +
        input.normalWS    * normalTS.z);
}

// ════════════════════════════════════════════════════════════
//  PBRToonBuildVertex — 共用实例、立体与切线基初始化；描边在投影前外扩。
// ════════════════════════════════════════════════════════════
PBRVaryings PBRToonBuildVertex(PBRAttributes input, bool outline)
{
    PBRVaryings output = (PBRVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
    output.normalWS = TransformObjectToWorldNormal(input.normalOS);
    if (outline)
        output.positionWS += output.normalWS * _OutlineScale * 0.01;

    output.positionCS = TransformWorldToHClip(output.positionWS);
    output.tangentWS = TransformObjectToWorldDir(input.tangentOS.xyz);
    float tangentSign = input.tangentOS.w * unity_WorldTransformParams.w;
    output.bitangentWS = cross(output.normalWS, output.tangentWS) * tangentSign;
    output.uv = input.uv;
    output.fogFactor = ComputeFogFactor(output.positionCS.z);
    return output;
}

#endif // PBRTOONCOMMON_HLSL_INCLUDED
