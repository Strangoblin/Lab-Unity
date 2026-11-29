// ════════════════════════════════════════════════════════════
//  NPRFunction — 漫反射、高光、Fresnel 与深度偏移边缘光
//  使用 RimOffset 时，调用方先引入 URP 的 Core.hlsl 和 DeclareDepthTexture.hlsl。
// ════════════════════════════════════════════════════════════
#ifndef NPRFUNCTION_HLSL_INCLUDED
#define NPRFUNCTION_HLSL_INCLUDED

//half_lambert lighting function
float DiffuseLambert(float3 normalWS, float3 lightDirWS)
{
    float NdotL = dot(normalWS, lightDirWS);
    return NdotL;
}

//blinn-phong specular function
float SpecularBlinnPhong(float3 normalWS, float3 lightDirWS, float3 viewDirWS, float smoothness)
{
    if (smoothness <= 0.0)
        return 0.0;
    float3 halfDir = normalize(lightDirWS + viewDirWS);
    float NdotH = max(dot(normalWS, halfDir), 0.0);
    return pow(NdotH, smoothness * 64) * smoothness;
}

//fresnel rim lighting function
float RimFresnel(float3 normalWS, float3 viewDirWS, float rimPower)
{
    if (rimPower <= 0.0)
        return 0.0;
    float NdotV = dot(normalWS, viewDirWS);
    return pow(1.0 - saturate(NdotV), 4) * rimPower * 4;
}

float SpecularBlinnPhongPBR(float NdotH, float alpha)
{
    return (1 / alpha) * pow(NdotH, max((2 / alpha - 2), 1e-5));
}

float SpecularKajiyaKayPBR(float BdotH, float alpha)
{
    return (1 / alpha) * pow(BdotH, max((2 / alpha - 2), 1e-5));
}


#if defined(UNITY_DECLARE_DEPTH_TEXTURE_INCLUDED)
float RimOffset(float3 offsetDirWS, float2 uvOrigin, float rimRange)
{
    if (rimRange <= 0.0)
        return 0.0;

    float2 offsetDirVS = normalize(mul(UNITY_MATRIX_V, float4(offsetDirWS, 0.0)).xy);
    float offsetFactor = 0.01 / rimRange;
    float2 uvOffset = uvOrigin + offsetDirVS * offsetFactor;

    float eyeDepthOrigin = LinearEyeDepth(SampleSceneDepth(uvOrigin), _ZBufferParams);
    float eyeDepthOffset = LinearEyeDepth(SampleSceneDepth(uvOffset), _ZBufferParams);
    float depthDiff = abs(eyeDepthOffset - eyeDepthOrigin);
    return saturate(depthDiff);
}
#endif

#endif
