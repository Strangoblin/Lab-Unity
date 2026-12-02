// ════════════════════════════════════════════════════════════
//  PBRToonForward — 微法线采样、风格化光照与织物合成。
//  由 Forward Pass 引入，依赖 HLSLINCLUDE 中的 PBRToonCommon。
// ════════════════════════════════════════════════════════════
#ifndef PBRTOONFORWARD_HLSL_INCLUDED
#define PBRTOONFORWARD_HLSL_INCLUDED

#include "Assets/Mine/Special/HLSL/RenderProcessor.hlsl"

TEXTURE2D(_AOTex);
SAMPLER(sampler_AOTex);
TEXTURE2D(_EmissionTex);
SAMPLER(sampler_EmissionTex);
TEXTURE2D(_FabricLut);
SAMPLER(sampler_FabricLut);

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
//  PBRToonDiffuseRadiance — Toon 阶梯、SSS、AO 与补光合成漫反射入射光。
// ════════════════════════════════════════════════════════════
float3 PBRToonDiffuseRadiance(PBRVaryings input, Light mainLight, float3 normalWS,
    float signedNdotL, float NdotL, float3 fillColor)
{
    float shadowNdotL;
    float sssNdotL;
    #if defined(ENABLE_CELTOON)
        float halfNdotL = signedNdotL * 0.5 + 0.5;
        float steppedNdotL = smoothstep(
            _ToonRange - _ToonSmoothness * 0.5,
            _ToonRange + _ToonSmoothness * 0.5, halfNdotL);
        sssNdotL = steppedNdotL * 2.0 - 1.0;
        shadowNdotL = lerp(halfNdotL, steppedNdotL, _ToonWeight);
    #else
        sssNdotL = signedNdotL;
        shadowNdotL = NdotL;
    #endif

    float3 sssShadow = shadowNdotL.xxx;
    UNITY_BRANCH
    if (_EnableSSS > 0.5)
    {
        float3 sss = SSS_SampleLut(sssNdotL, input.positionWS, input.normalWS,
            _SSSScatter, _SSSLut_TexelSize);
        sssShadow = lerp(shadowNdotL, sss, _SSSWeight);
    }

    float ao = SAMPLE_TEXTURE2D(_AOTex, sampler_AOTex, TRANSFORM_TEX(input.uv, _AOTex)).r;
    float mainShadow = lerp(1, mainLight.shadowAttenuation, saturate(dot(normalWS, mainLight.direction)));
    float3 shadowArea = mainShadow * sssShadow * ao;
    return mainLight.color * mainLight.distanceAttenuation * shadowArea + fillColor * _FillLightIntensity;
}

// ════════════════════════════════════════════════════════════
//  Frag — 重建表面，计算本体光照，再合成可选织物层和表面调色。
// ════════════════════════════════════════════════════════════
half4 Frag(PBRVaryings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);

    float3 normalTS = PBRToonSampleNormalTS(input.uv);
    #if defined(ENABLE_MICRO)
        normalTS = NormalBlend_Whiteout(normalTS, PBRToonSampleMicroNormalTS(input.uv), 1.0);
    #endif
    float3 normalWS = PBRToonNormalToWorld(input, normalTS);
    float3 viewDirWS = normalize(GetCameraPositionWS() - input.positionWS);
    float3 baseColor = PBRToonSampleBaseColor(input.uv).rgb;
    float roughness = lerp(0.1, 1.0, _Roughness);

    Light mainLight = Light_GetMainLight(input.positionWS);
    float3 fillDirection;
    float fillDistanceAtten;
    float3 fillColor = Light_FillColor(input.positionWS, screenUV, fillDirection, fillDistanceAtten);
    float lightWeight = saturate(fillDistanceAtten * _FillLightWeight);
    float3 lightDirWS = normalize(lerp(mainLight.direction, fillDirection, lightWeight));

    float3 halfVec = normalize(lightDirWS + viewDirWS);
    float signedNdotL = dot(normalWS, lightDirWS);
    float NdotL = max(0.0, signedNdotL);
    float NdotV = max(0.0, dot(normalWS, viewDirWS));
    float NdotH = max(0.0, dot(normalWS, halfVec));
    float VdotH = max(0.0, dot(viewDirWS, halfVec));
    float LdotH = max(0.0, dot(lightDirWS, halfVec));
    float TdotH = dot(input.tangentWS, halfVec);
    float BdotH = dot(input.bitangentWS, halfVec);

    float3 diffuseRadiance = PBRToonDiffuseRadiance(input, mainLight, normalWS, signedNdotL, NdotL, fillColor);
    float3 specularRadiance = mainLight.color * mainLight.distanceAttenuation * mainLight.shadowAttenuation * NdotL;
    float3 F0 = lerp(0.04, baseColor, _Metallic);
    float3 F = F_Fast(F0, VdotH);
    float3 diffuse = Diff_Lambert(baseColor) * PI * diffuseRadiance * (1.0 - _Metallic) * (1.0 - F);
    float3 specular = Spec_Unity(NdotH, LdotH, VdotH, TdotH, BdotH, roughness, _Anisotropy) * PI * specularRadiance * F;
    float3 ambient = BRDF_Env(baseColor, NdotV, normalWS, viewDirWS, roughness, _Metallic, unity_SpecCube0, samplerunity_SpecCube0, unity_SpecCube0_HDR);

    float rimLight = RimOffset(normalWS, screenUV, _RimRange * 10);
    float rimFresnel = pow(1.0 - NdotV, 4);
    float rimVertical = normalWS.y * 0.5 + 0.5;
    float3 rim = rimLight * rimFresnel * rimVertical * specularRadiance * baseColor * _RimIntensity * 10;
    float3 bodyRadiance = diffuse + specular + ambient + rim;

    float3 fresnel = lerp(1.0, _FresnelColor.rgb, rimFresnel);
    float3 emission = SAMPLE_TEXTURE2D(_EmissionTex, sampler_EmissionTex, TRANSFORM_TEX(input.uv, _EmissionTex)).rgb;
    float3 color;
    #if defined(ENABLE_FABRIC)
        float3 bodyReflectance = saturate(baseColor * (1.0 - _Metallic));
        color = Fabric_ShadeLayer(
            TEXTURE2D_ARGS(_FabricLut, sampler_FabricLut), _FabricLut_TexelSize.xx,
            normalWS, viewDirWS, _FabricColor.rgb, _FabricCoverage, _FabricSheen,
            bodyReflectance, bodyRadiance, diffuseRadiance, ambient, emission,
            NdotV, NdotL);
        color *= fresnel * _Brightness;
    #else
        color = bodyRadiance * fresnel * _Brightness + emission;
    #endif
    return half4(MixFog(color, input.fogFactor), 1.0);
}

#endif // PBRTOONFORWARD_HLSL_INCLUDED
