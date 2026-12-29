// ════════════════════════════════════════════════════════════
//  Glitter — 离散微片闪粉：PBR 基底 + 世界锚定 cell 微片窄瓣闪烁
//  依赖 RenderProcessor 的 GlitterFunction / PBRFunction / ENVFunction；
//  像素足迹增大时由 Glitter_FadeToSmooth 淡回平滑 GGX。
// ════════════════════════════════════════════════════════════
Shader "Render/Glitter"
{
    Properties
    {
        [Header(Surface)]
        [MainColor] _BaseColor ("Base Color", Color) = (0.16, 0.16, 0.18, 1)
        _Metallic ("Metallic", Range(0, 1)) = 0
        _Roughness ("Roughness", Range(0.05, 1)) = 0.45

        [Header(Flake)]
        [HDR] _FlakeColor ("Flake Color", Color) = (0.9, 0.85, 1.0, 1)
        _FlakeDensity ("Flake Density (cells / m)", Range(10, 1000)) = 160
        _FlakeSize ("Flake Radius (cell units)", Range(0.03, 0.45)) = 0.18
        _FlakeSpread ("Flake Tilt Slope", Range(0.01, 1)) = 0.35
        _FlakeSharpness ("Glint Sharpness", Range(1, 4096)) = 512
        _GlitterStrength ("Glitter Strength", Range(0, 8)) = 3
        _FadeStart ("Footprint Fade Start (cells)", Range(0, 4)) = 0.25
        _FadeEnd ("Footprint Fade End (cells)", Range(0.01, 8)) = 1.0
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
    #include "Assets/Mine/Special/HLSL/RenderProcessor.hlsl"

    CBUFFER_START(UnityPerMaterial)
        half4 _BaseColor;
        half _Metallic;
        half _Roughness;
        half4 _FlakeColor;
        float _FlakeDensity;
        half _FlakeSize;
        half _FlakeSpread;
        half _FlakeSharpness;
        half _GlitterStrength;
        half _FadeStart;
        half _FadeEnd;
    CBUFFER_END

    float3 _LightDirection;
    float3 _LightPosition;

    struct Attributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float2 uv : TEXCOORD0;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct Varyings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        half fogFactor : TEXCOORD2;
        UNITY_VERTEX_INPUT_INSTANCE_ID
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  Vert — 位置、法线与雾因子
    // ════════════════════════════════════════════════════════════
    Varyings Vert(Attributes input)
    {
        Varyings output = (Varyings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_TRANSFER_INSTANCE_ID(input, output);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

        output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        output.positionCS = TransformWorldToHClip(output.positionWS);
        output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        output.fogFactor = ComputeFogFactor(output.positionCS.z);
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  VertShadow — 阴影投射用的法线偏置位置
    // ════════════════════════════════════════════════════════════
    Varyings VertShadow(Attributes input)
    {
        Varyings output = Vert(input);
        #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
            float3 lightDirectionWS = SafeNormalize(_LightPosition - output.positionWS);
        #else
            float3 lightDirectionWS = _LightDirection;
        #endif
        float3 biasedPositionWS = ApplyShadowBias(output.positionWS, output.normalWS, lightDirectionWS);
        output.positionCS = ApplyShadowClamping(TransformWorldToHClip(biasedPositionWS));
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  EvaluateGlitterLight — 基底 PBR 与离散微片闪烁，按衰减与阴影累加
    // ════════════════════════════════════════════════════════════
    half3 EvaluateGlitterLight(Light light, float3 normalWS, float3 viewDirWS, float NdotV,
        float3 albedo, float metallic, float roughness,
        float3 cellNormal, float flakeMask, float fadeWeight, float3 flakeF0, uint meshRenderingLayers)
    {
        #if defined(_LIGHT_LAYERS)
            if (!IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
                return 0;
        #endif

        float3 lightDir = light.direction;
        float NdotL = saturate(dot(normalWS, lightDir));
        float attenuation = light.distanceAttenuation * light.shadowAttenuation;
        if (NdotL <= 0 || attenuation <= 0)
            return 0;

        float3 H = SafeNormalize(lightDir + viewDirWS);
        float NdotH = saturate(dot(normalWS, H));
        float VdotH = saturate(dot(viewDirWS, H));
        float LdotH = saturate(dot(lightDir, H));

        float3 baseBrdf = BRDF_Classic(albedo, NdotL, NdotV, NdotH, VdotH, LdotH, roughness, metallic);

        float3 flakeFresnel = F_P5(flakeF0, VdotH);
        float3 smoothSpec = Spec_CK(NdotH, NdotV, NdotL, VdotH, max(_FlakeSpread, 0.05)) * flakeFresnel;
        float3 glint = Glitter_Microfacet(flakeF0, cellNormal, lightDir, viewDirWS, H, _FlakeSharpness)
            * (_GlitterStrength * flakeMask);
        float3 spec = Glitter_FadeToSmooth(glint, smoothSpec, fadeWeight);

        return (baseBrdf + spec) * light.color * (attenuation * NdotL);
    }

    // ════════════════════════════════════════════════════════════
    //  Frag — 环境反射、主光与额外光的基底加闪粉
    // ════════════════════════════════════════════════════════════
    half4 Frag(Varyings input) : SV_Target
    {
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

        float3 normalWS = NormalizeNormalPerPixel(input.normalWS);
        float3 viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float NdotV = max(saturate(dot(normalWS, viewDirWS)), 1e-4);
        float3 albedo = _BaseColor.rgb;
        float metallic = saturate(_Metallic);
        float roughness = clamp(_Roughness, 0.05, 1.0);

        float2 cellCoord = Glitter_ProjectCell(input.positionWS, normalWS, _FlakeDensity);
        float2 cell = floor(cellCoord);
        float3 tangentWS, bitangentWS;
        Glitter_Basis(normalWS, tangentWS, bitangentWS);
        float3 cellNormal = Glitter_CellNormal(normalWS, tangentWS, bitangentWS,
            cell, _FlakeSpread);
        float flakeMask = Glitter_CellMask(cellCoord, _FlakeSize);
        float fadeWeight = Glitter_FootprintFade(cellCoord, _FadeStart, _FadeEnd);
        float3 flakeF0 = _FlakeColor.rgb;

        float3 color = BRDF_Env(albedo, NdotV, normalWS, viewDirWS, roughness, metallic,
            unity_SpecCube0, samplerunity_SpecCube0, unity_SpecCube0_HDR);

        const half4 shadowMask = half4(1, 1, 1, 1);
        #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
            float4 shadowCoord = ComputeScreenPos(TransformWorldToHClip(input.positionWS));
        #else
            float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
        #endif
        uint meshRenderingLayers = GetMeshRenderingLayer();
        Light mainLight = GetMainLight(shadowCoord, input.positionWS, shadowMask);
        color += EvaluateGlitterLight(mainLight, normalWS, viewDirWS, NdotV, albedo, metallic,
            roughness, cellNormal, flakeMask, fadeWeight, flakeF0, meshRenderingLayers);

        #if defined(_ADDITIONAL_LIGHTS)
            #if USE_CLUSTER_LIGHT_LOOP
                // URP 的 LIGHT_LOOP_BEGIN 通过 inputData 定位当前像素所属的光照簇。
                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);

                UNITY_LOOP for (uint lightIndex = 0;
                    lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS);
                    ++lightIndex)
                {
                    CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
                    Light light = GetAdditionalLight(lightIndex, input.positionWS, shadowMask);
                    color += EvaluateGlitterLight(light, normalWS, viewDirWS, NdotV, albedo, metallic,
                        roughness, cellNormal, flakeMask, fadeWeight, flakeF0, meshRenderingLayers);
                }
            #endif

            uint lightCount = GetAdditionalLightsCount();
            LIGHT_LOOP_BEGIN(lightCount)
                Light light = GetAdditionalLight(lightIndex, input.positionWS, shadowMask);
                color += EvaluateGlitterLight(light, normalWS, viewDirWS, NdotV, albedo, metallic,
                    roughness, cellNormal, flakeMask, fadeWeight, flakeF0, meshRenderingLayers);
            LIGHT_LOOP_END
        #endif

        return half4(MixFog(color, input.fogFactor), 1);
    }

    // ════════════════════════════════════════════════════════════
    //  FragDepth / FragNormals — 深度与世界法线通道
    // ════════════════════════════════════════════════════════════
    half4 FragDepth(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        return input.positionCS.z;
    }

    half4 FragNormals(Varyings input) : SV_Target
    {
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float3 normalWS = NormalizeNormalPerPixel(input.normalWS);
        #if defined(_GBUFFER_NORMALS_OCT)
            float2 octNormal = PackNormalOctQuadEncode(normalWS);
            return half4(PackFloat2To888(saturate(octNormal * 0.5 + 0.5)), 0);
        #else
            return half4(normalWS, 0);
        #endif
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Cull Back
        ZWrite On
        ZTest LEqual

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _LIGHT_LAYERS
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ColorMask 0
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex VertShadow
            #pragma fragment FragDepth
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment FragDepth
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormalsOnly" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment FragNormals
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            ENDHLSL
        }
    }
    Fallback Off
}
