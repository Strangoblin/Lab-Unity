// ════════════════════════════════════════════════════════════
//  PBRToonForward — 表面输入、Toon / SSS 入射光、PBR 本体、边缘光和织物层。
//  由 Forward Pass 引入，依赖 HLSLINCLUDE 中的 PBRToonCommon。
// ════════════════════════════════════════════════════════════
#ifndef PBRTOONFORWARD_HLSL_INCLUDED
#define PBRTOONFORWARD_HLSL_INCLUDED

#include "Assets/Mine/Special/HLSL/RenderProcessor.hlsl"

TEXTURE2D(_AOTex);
SAMPLER(sampler_AOTex);
TEXTURE2D(_EmissionTex);
SAMPLER(sampler_EmissionTex);

#if defined(ENABLE_FABRIC)
TEXTURE2D(_FabricLut);
SAMPLER(sampler_FabricLut);
#endif

struct PBRToonSurface
{
    float3 baseColor;
    float3 normalWS;
    float3 viewDirWS;
    float roughness;
};

struct PBRToonLighting
{
    float3 directionWS;
    float3 diffuseRadiance;
    float3 specularRadiance;
    float NdotL;
};

#if defined(ENABLE_MICRO)
#include "Assets/Mine/Special/HLSL/CustomProcessor/NormalFunction.hlsl"

TEXTURE2D(_MicroTex);
SAMPLER(sampler_MicroTex);

// ════════════════════════════════════════════════════════════
//  PBRToonSampleMicroNormalTS — 高度按纹素做前向差分，三次采样共用像素梯度。
// ════════════════════════════════════════════════════════════
float3 PBRToonSampleMicroNormalTS(float2 uv)
{
    float2 microUV = TRANSFORM_TEX(uv, _MicroTex);
    float2 uvDdx = ddx(microUV);
    float2 uvDdy = ddy(microUV);
    float2 texel = max(_MicroTex_TexelSize.xy, 1e-6);
    float h0 = SAMPLE_TEXTURE2D_GRAD(_MicroTex, sampler_MicroTex, microUV, uvDdx, uvDdy).r;
    float hR = SAMPLE_TEXTURE2D_GRAD(_MicroTex, sampler_MicroTex, microUV + float2(texel.x, 0.0), uvDdx, uvDdy).r;
    float hU = SAMPLE_TEXTURE2D_GRAD(_MicroTex, sampler_MicroTex, microUV + float2(0.0, texel.y), uvDdx, uvDdy).r;
    float2 slope = float2(hR - h0, hU - h0);
    return normalize(float3(-slope, 1.0));
}
#endif

// ════════════════════════════════════════════════════════════
//  PBRToonSampleSurface — 读取底色、基础法线与可选微法线。
// ════════════════════════════════════════════════════════════
PBRToonSurface PBRToonSampleSurface(PBRVaryings input)
{
    float3 normalTS = PBRToonSampleNormalTS(input.uv);
    #if defined(ENABLE_MICRO)
        normalTS = NormalBlend_Whiteout(normalTS, PBRToonSampleMicroNormalTS(input.uv), 1.0);
    #endif

    PBRToonSurface surface;
    surface.normalWS = PBRToonNormalToWorld(input, normalTS);
    surface.viewDirWS = normalize(GetCameraPositionWS() - input.positionWS);
    surface.baseColor = PBRToonSampleBaseColor(input.uv).rgb;
    surface.roughness = lerp(0.15, 1.0, _Roughness);
    return surface;
}

// ════════════════════════════════════════════════════════════
//  PBRToonEvaluateToon — 为直接漫反射和 SSS 提供各自的光照响应。
// ════════════════════════════════════════════════════════════
float PBRToonEvaluateToon(float signedNdotL, float NdotL, out float sssNdotL)
{
    #if defined(ENABLE_CELTOON)
        float halfNdotL = signedNdotL * 0.5 + 0.5;
        float steppedNdotL = smoothstep(
            _ToonRange - _ToonSmoothness * 0.5,
            _ToonRange + _ToonSmoothness * 0.5, halfNdotL);
        sssNdotL = steppedNdotL * 2.0 - 1.0;
        return lerp(halfNdotL, steppedNdotL, _ToonWeight);
    #else
        sssNdotL = signedNdotL;
        return NdotL;
    #endif
}

// ════════════════════════════════════════════════════════════
//  PBRToonEvaluateSSS — 用几何法线估计曲率，按材质开关叠加散射响应。
// ════════════════════════════════════════════════════════════
float3 PBRToonEvaluateSSS(PBRVaryings input, float diffuseResponse, float sssNdotL)
{
    float3 response = diffuseResponse.xxx;
    UNITY_BRANCH
    if (_EnableSSS > 0.5)
    {
        float3 sss = SSS_SampleLut(sssNdotL, input.positionWS, input.normalWS,
            _SSSScatter, _SSSLut_TexelSize);
        response = lerp(diffuseResponse, sss, _SSSWeight);
    }
    return response;
}

// ════════════════════════════════════════════════════════════
//  PBRToonEvaluateLighting — 合成主光、补光、漫反射响应和 AO。
// ════════════════════════════════════════════════════════════
PBRToonLighting PBRToonEvaluateLighting(PBRVaryings input, PBRToonSurface surface, float2 screenUV)
{
    Light mainLight = Light_GetMainLight(input.positionWS);
    float3 fillDirection;
    float fillDistanceAtten;
    float3 fillColor = Light_FillColor(input.positionWS, screenUV, fillDirection, fillDistanceAtten);
    float lightWeight = saturate(fillDistanceAtten * _FillLightWeight);
    PBRToonLighting lighting;
    lighting.directionWS = normalize(lerp(mainLight.direction, fillDirection, lightWeight));
    float signedNdotL = dot(surface.normalWS, lighting.directionWS);
    lighting.NdotL = max(0.0, signedNdotL);

    float sssNdotL;
    float diffuseResponse = PBRToonEvaluateToon(signedNdotL, lighting.NdotL, sssNdotL);
    float3 diffuseWithSSS = PBRToonEvaluateSSS(input, diffuseResponse, sssNdotL);
    float ao = SAMPLE_TEXTURE2D(_AOTex, sampler_AOTex, TRANSFORM_TEX(input.uv, _AOTex)).r;
    float mainShadow = lerp(1, mainLight.shadowAttenuation, saturate(dot(surface.normalWS, mainLight.direction)));
    float3 shadowArea = mainShadow * diffuseWithSSS * ao;
    lighting.diffuseRadiance = mainLight.color * mainLight.distanceAttenuation * shadowArea + fillColor * _FillLightIntensity;
    lighting.specularRadiance = mainLight.color * mainLight.distanceAttenuation * mainLight.shadowAttenuation * lighting.NdotL;
    return lighting;
}

// ════════════════════════════════════════════════════════════
//  PBRToonEvaluatePBR — 漫反射、各向异性镜面反射和环境光。
// ════════════════════════════════════════════════════════════
float3 PBRToonEvaluatePBR(PBRVaryings input, PBRToonSurface surface, PBRToonLighting lighting,
    float NdotV, out float3 ambient)
{
    float3 halfVec = normalize(lighting.directionWS + surface.viewDirWS);
    float NdotH = max(0.0, dot(surface.normalWS, halfVec));
    float VdotH = max(0.0, dot(surface.viewDirWS, halfVec));
    float LdotH = max(0.0, dot(lighting.directionWS, halfVec));
    float TdotH = dot(input.tangentWS, halfVec);
    float BdotH = dot(input.bitangentWS, halfVec);

    float3 F0 = lerp(0.04, surface.baseColor, _Metallic);
    float3 F = F_Fast(F0, VdotH);
    float3 diffuse = Diff_Lambert(surface.baseColor) * PI * lighting.diffuseRadiance * (1.0 - _Metallic) * (1.0 - F);
    float3 specular = Spec_Unity(NdotH, LdotH, VdotH, TdotH, BdotH, surface.roughness, _Anisotropy)
        * PI * lighting.specularRadiance * F;
    ambient = BRDF_Env(surface.baseColor, NdotV, surface.normalWS, surface.viewDirWS, surface.roughness, _Metallic,
        unity_SpecCube0, samplerunity_SpecCube0, unity_SpecCube0_HDR);
    return diffuse + specular + ambient;
}

// ════════════════════════════════════════════════════════════
//  PBRToonEvaluateRim — 深度偏移、掠射权重和世界朝向共同塑造边缘光。
// ════════════════════════════════════════════════════════════
float3 PBRToonEvaluateRim(PBRToonSurface surface, float2 screenUV, float rimFresnel, float3 specularRadiance)
{
    float rimLight = RimOffset(surface.normalWS, screenUV, _RimRange * 10);
    float rimVertical = surface.normalWS.y * 0.5 + 0.5;
    return rimLight * rimFresnel * rimVertical * specularRadiance * surface.baseColor * _RimIntensity * 10;
}

#if defined(ENABLE_FABRIC)
// ════════════════════════════════════════════════════════════
//  PBRToonApplyFabric — 将材质反射率和本体辐亮度分别交给织物层。
// ════════════════════════════════════════════════════════════
float3 PBRToonApplyFabric(PBRToonSurface surface, PBRToonLighting lighting,
    float3 bodyRadiance, float3 ambient, float3 emission, float NdotV)
{
    float3 bodyReflectance = saturate(surface.baseColor * (1.0 - _Metallic));
    return Fabric_ShadeLayer(
        TEXTURE2D_ARGS(_FabricLut, sampler_FabricLut), _FabricLut_TexelSize.xx,
        surface.normalWS, surface.viewDirWS, _FabricColor.rgb, _FabricCoverage, _FabricSheen,
        bodyReflectance, bodyRadiance, lighting.diffuseRadiance, ambient, emission, NdotV, lighting.NdotL);
}
#endif

// ════════════════════════════════════════════════════════════
//  Frag — 本体光照、边缘光、可选织物层与表面调色。
// ════════════════════════════════════════════════════════════
half4 Frag(PBRVaryings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);

    PBRToonSurface surface = PBRToonSampleSurface(input);
    PBRToonLighting lighting = PBRToonEvaluateLighting(input, surface, screenUV);
    float NdotV = max(0.0, dot(surface.normalWS, surface.viewDirWS));
    float3 ambient;
    float3 bodyRadiance = PBRToonEvaluatePBR(input, surface, lighting, NdotV, ambient);
    float rimFresnel = pow(1.0 - NdotV, 4);
    bodyRadiance += PBRToonEvaluateRim(surface, screenUV, rimFresnel, lighting.specularRadiance);

    float fresnelArea = pow(1.0 - NdotV, 1);
    float3 fresnel = lerp(1.0, _FresnelColor.rgb, fresnelArea);
    float3 emission = SAMPLE_TEXTURE2D(_EmissionTex, sampler_EmissionTex, TRANSFORM_TEX(input.uv, _EmissionTex)).rgb;
    float3 color;
    #if defined(ENABLE_FABRIC)
        color = PBRToonApplyFabric(surface, lighting, bodyRadiance, ambient, emission, NdotV);
        color *= fresnel * _Brightness;
    #else
        color = bodyRadiance * fresnel * _Brightness + emission;
    #endif
    return half4(MixFog(color, input.fogFactor), 1.0);
}

#endif // PBRTOONFORWARD_HLSL_INCLUDED
