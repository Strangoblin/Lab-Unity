// ════════════════════════════════════════════════════════════
//  PBRScene — Unity 6 / URP 17 不透明场景材质
// ════════════════════════════════════════════════════════════
Shader "Render/PBRScene"
{
    Properties
    {
        [Header(Surface)]
        [MainTexture] _BaseMap ("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor ("Base Color", Color) = (1, 1, 1, 1)
        _Metallic ("Metallic", Range(0, 1)) = 0
        _Roughness ("Roughness", Range(0, 1)) = 0.55

        [Header(Normal)]
        [Toggle(_NORMALMAP)] _UseNormalMap ("Use Normal Map", Float) = 0
        [Normal] _NormalMap ("Normal Map", 2D) = "bump" {}
        _NormalScale ("Normal Strength", Range(0, 2)) = 1

        [Header(Projection)]
        [Toggle(_BIPLANAR)] _UseBiplanar ("Use Biplanar Mapping", Float) = 0
        _ProjectionScale ("Projection Repeats per Meter", Range(0.1, 20)) = 1
        _ProjectionSharpness ("Projection Blend Sharpness", Range(1, 8)) = 2

        [Header(Parallax)]
        [Toggle(_PARALLAXMAP)] _UseParallax ("Use Parallax", Float) = 0
        [NoScaleOffset] _HeightMap ("Height Map", 2D) = "white" {}
        _ParallaxDepth ("Parallax Depth", Range(0, 0.1)) = 0.015

        [Header(Emission)]
        [HDR] _EmissionColor ("Emission Color", Color) = (0, 0, 0, 0)
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/MetaInput.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
    #include "Assets/Mine/Special/HLSL/RenderProcessor.hlsl"
    #include "Assets/Mine/Special/HLSL/CustomProcessor.hlsl"

    TEXTURE2D(_BaseMap);
    SAMPLER(sampler_BaseMap);
    TEXTURE2D(_NormalMap);
    SAMPLER(sampler_NormalMap);

    CBUFFER_START(UnityPerMaterial)
        float4 _BaseMap_ST;
        half4 _BaseColor;
        half _Metallic;
        half _Roughness;
        float _UseNormalMap;
        float4 _NormalMap_ST;
        half _NormalScale;
        float _UseBiplanar;
        float _ProjectionScale;
        float _ProjectionSharpness;
        float _UseParallax;
        float _ParallaxDepth;
        half4 _EmissionColor;
    CBUFFER_END

    float3 _LightDirection;
    float3 _LightPosition;

    struct Attributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float4 tangentOS : TANGENT;
        float2 uv : TEXCOORD0;
        #if defined(LIGHTMAP_ON)
            float2 staticLightmapUV : TEXCOORD1;
        #endif
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct Varyings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        #if !defined(_BIPLANAR) && (defined(_NORMALMAP) || defined(_PARALLAXMAP))
            float4 tangentWS : TEXCOORD2;
        #endif
        float2 uv : TEXCOORD3;
        half fogFactor : TEXCOORD4;
        #if defined(_ADDITIONAL_LIGHTS_VERTEX)
            half3 vertexLighting : TEXCOORD5;
        #endif
        #if defined(LIGHTMAP_ON)
            float2 staticLightmapUV : TEXCOORD6;
        #elif defined(PROBE_VOLUMES_L1) || defined(PROBE_VOLUMES_L2)
            half3 vertexGI : TEXCOORD6;
        #endif
        UNITY_VERTEX_INPUT_INSTANCE_ID
        UNITY_VERTEX_OUTPUT_STEREO
    };

    #include "PBRSceneSurface.hlsl"

    // ════════════════════════════════════════════════════════════
    //  颜色与深度 Pass 共用几何和可选切线基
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
        output.uv = input.uv;
        output.fogFactor = ComputeFogFactor(output.positionCS.z);
        #if !defined(_BIPLANAR) && (defined(_NORMALMAP) || defined(_PARALLAXMAP))
            output.tangentWS = float4(TransformObjectToWorldDir(input.tangentOS.xyz),
                input.tangentOS.w * GetOddNegativeScale());
        #endif
        #if defined(_ADDITIONAL_LIGHTS_VERTEX)
            output.vertexLighting = VertexLighting(output.positionWS, output.normalWS);
        #endif
        #if defined(LIGHTMAP_ON)
            OUTPUT_LIGHTMAP_UV(input.staticLightmapUV, unity_LightmapST, output.staticLightmapUV);
        #elif defined(PROBE_VOLUMES_L1) || defined(PROBE_VOLUMES_L2)
            output.vertexGI = SampleProbeSHVertex(GetAbsolutePositionWS(output.positionWS), output.normalWS,
                GetWorldSpaceNormalizeViewDir(output.positionWS));
        #endif
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  使用几何法线对方向光与局部灯阴影应用 URP 偏置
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
    //  光照贴图、空间探针或旧版 SH 提供烘焙光，统一输出给间接 BRDF
    // ════════════════════════════════════════════════════════════
    half3 SampleBakedGI(Varyings input, InputData inputData)
    {
        #if defined(LIGHTMAP_ON)
            return SampleLightmap(input.staticLightmapUV, inputData.normalWS);
        #elif defined(PROBE_VOLUMES_L1) || defined(PROBE_VOLUMES_L2)
            return SampleProbeVolumePixel(input.vertexGI, GetAbsolutePositionWS(inputData.positionWS),
                inputData.normalWS, inputData.viewDirectionWS, input.positionCS.xy);
        #else
            return SampleSH(inputData.normalWS);
        #endif
    }

    // ════════════════════════════════════════════════════════════
    //  逐灯计算 Lambert + Cook–Torrance GGX，并应用衰减和阴影
    // ════════════════════════════════════════════════════════════
    float3 EvaluateLight(Light light, InputData inputData, float3 albedo, float metallic,
        float roughness, float NdotV, uint meshRenderingLayers)
    {
        #if defined(_LIGHT_LAYERS)
            if (!IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
                return 0;
        #endif

        float NdotL = saturate(dot(inputData.normalWS, light.direction));
        float attenuation = light.distanceAttenuation * light.shadowAttenuation;
        if (NdotL <= 0 || attenuation <= 0)
            return 0;

        float3 halfDirWS = SafeNormalize(inputData.viewDirectionWS + light.direction);
        float NdotH = saturate(dot(inputData.normalWS, halfDirWS));
        float VdotH = saturate(dot(inputData.viewDirectionWS, halfDirWS));
        float LdotH = saturate(dot(light.direction, halfDirWS));
        float3 brdf = BRDF_Classic(albedo, NdotL, NdotV, NdotH, VdotH, LdotH, roughness, metallic);
        return brdf * light.color * (attenuation * NdotL);
    }

    // ════════════════════════════════════════════════════════════
    //  合成烘焙光和环境反射，并为可见实时灯逐盏计算直接 BRDF
    // ════════════════════════════════════════════════════════════
    half4 Frag(Varyings input) : SV_Target
    {
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

        half metallic = saturate(_Metallic);
        half roughness = clamp(_Roughness, 0.05h, 1.0h);

        InputData inputData = (InputData)0;
        inputData.positionWS = input.positionWS;
        inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
        PBRSceneSurface surface = PBRSceneSampleSurface(input, inputData.viewDirectionWS, true);
        half3 albedo = surface.albedo;
        inputData.normalWS = surface.normalWS;
        inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
        #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
            inputData.shadowCoord = ComputeScreenPos(TransformWorldToHClip(input.positionWS));
        #else
            inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
        #endif

        half alpha = 1;
        BRDFData environmentBRDF;
        InitializeBRDFData(albedo, metallic, half3(0, 0, 0), 1 - roughness, alpha, environmentBRDF);
        float3 color = GlobalIllumination(environmentBRDF, (BRDFData)0, 0, SampleBakedGI(input, inputData),
            1, input.positionWS, inputData.normalWS, inputData.viewDirectionWS, inputData.normalizedScreenSpaceUV);

        float NdotV = max(saturate(dot(inputData.normalWS, inputData.viewDirectionWS)), 1e-4);
        uint meshRenderingLayers = GetMeshRenderingLayer();
        const half4 shadowMask = half4(1, 1, 1, 1);
        Light mainLight = GetMainLight(inputData.shadowCoord, input.positionWS, shadowMask);
        color += EvaluateLight(mainLight, inputData, albedo, metallic, roughness, NdotV, meshRenderingLayers);

        #if defined(_ADDITIONAL_LIGHTS)
            #if USE_CLUSTER_LIGHT_LOOP
                UNITY_LOOP for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); ++lightIndex)
                {
                    CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
                    Light light = GetAdditionalLight(lightIndex, input.positionWS, shadowMask);
                    color += EvaluateLight(light, inputData, albedo, metallic, roughness, NdotV, meshRenderingLayers);
                }
            #endif

            uint lightCount = GetAdditionalLightsCount();
            LIGHT_LOOP_BEGIN(lightCount)
                Light light = GetAdditionalLight(lightIndex, input.positionWS, shadowMask);
                color += EvaluateLight(light, inputData, albedo, metallic, roughness, NdotV, meshRenderingLayers);
            LIGHT_LOOP_END
        #elif defined(_ADDITIONAL_LIGHTS_VERTEX)
            color += input.vertexLighting * Diff_Lambert(environmentBRDF.diffuse);
        #endif

        return half4(MixFog(color + _EmissionColor.rgb, input.fogFactor), 1);
    }

    // ════════════════════════════════════════════════════════════
    //  不透明几何深度与 URP 世界法线输出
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
        PBRSceneSurface surface = PBRSceneSampleSurface(input, GetWorldSpaceNormalizeViewDir(input.positionWS), false);
        float3 normalWS = surface.normalWS;
        #if defined(_GBUFFER_NORMALS_OCT)
            float2 octNormal = PackNormalOctQuadEncode(normalWS);
            return half4(PackFloat2To888(saturate(octNormal * 0.5 + 0.5)), 0);
        #else
            return half4(normalWS, 0);
        #endif
    }

    struct MetaAttributes
    {
        float4 positionOS : POSITION;
        #if defined(_BIPLANAR)
            float3 normalOS : NORMAL;
        #endif
        float2 uv : TEXCOORD0;
        float2 staticLightmapUV : TEXCOORD1;
        float2 dynamicLightmapUV : TEXCOORD2;
    };

    struct MetaVaryings
    {
        float4 positionCS : SV_POSITION;
        float2 uv : TEXCOORD0;
        #if defined(EDITOR_VISUALIZATION)
            float2 vizUV : TEXCOORD1;
            float4 lightCoord : TEXCOORD2;
        #endif
        #if defined(_BIPLANAR)
            float3 positionWS : TEXCOORD3;
            float3 normalWS : TEXCOORD4;
        #endif
    };

    // ════════════════════════════════════════════════════════════
    //  向 Unity 光照烘焙器提供表面反射率和自发光
    // ════════════════════════════════════════════════════════════
    MetaVaryings VertMeta(MetaAttributes input)
    {
        MetaVaryings output = (MetaVaryings)0;
        output.positionCS = UnityMetaVertexPosition(input.positionOS.xyz, input.staticLightmapUV, input.dynamicLightmapUV);
        output.uv = input.uv;
        #if defined(_BIPLANAR)
            output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
            output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        #endif
        #if defined(EDITOR_VISUALIZATION)
            UnityEditorVizData(input.positionOS.xyz, input.uv, input.staticLightmapUV, input.dynamicLightmapUV,
                output.vizUV, output.lightCoord);
        #endif
        return output;
    }

    half4 FragMeta(MetaVaryings input) : SV_Target
    {
        half alpha = 1;
        BRDFData brdf;
        #if defined(_BIPLANAR)
            PBRSceneSurface surface = PBRSceneSampleBiplanar(input.positionWS,
                NormalizeNormalPerPixel(input.normalWS), 0, true, false, false);
            half3 albedo = surface.albedo;
        #else
            half3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, TRANSFORM_TEX(input.uv, _BaseMap)).rgb * _BaseColor.rgb;
        #endif
        InitializeBRDFData(albedo, saturate(_Metallic), half3(0, 0, 0),
            1 - clamp(_Roughness, 0.05h, 1.0h), alpha, brdf);
        MetaInput meta = (MetaInput)0;
        meta.Albedo = brdf.diffuse + brdf.specular * brdf.roughness * 0.5h;
        meta.Emission = _EmissionColor.rgb;
        #if defined(EDITOR_VISUALIZATION)
            meta.VizUV = input.vizUV;
            meta.LightCoord = input.lightCoord;
        #endif
        return UnityMetaFragment(meta);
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
            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _BIPLANAR
            #pragma shader_feature_local _PARALLAXMAP
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ProbeVolumeVariants.hlsl"
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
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
            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _BIPLANAR
            #pragma shader_feature_local _PARALLAXMAP
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            ENDHLSL
        }

        Pass
        {
            Name "Meta"
            Tags { "LightMode"="Meta" }
            Cull Off
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex VertMeta
            #pragma fragment FragMeta
            #pragma shader_feature EDITOR_VISUALIZATION
            #pragma shader_feature_local _BIPLANAR
            ENDHLSL
        }
    }
    Fallback Off
}
