// ════════════════════════════════════════════════════════════
//  PBRToon — Unity 6 / URP 17 材质；保留 Toon、SSS 与描边算法
// ════════════════════════════════════════════════════════════
Shader "Render/PBRToon"
{
    Properties
    {
        [Header(Basic Textures)]
        [MainColor] _BaseColor ("Base Color", Color) = (1.0, 1.0, 1.0, 1.0)
        [MainTexture] _MainTex ("Base Color", 2D) = "white" {}
        _NormalTex ("Normal Map", 2D) = "bump" {}
        _AOTex ("AO Map", 2D) = "white" {}
        _EmissionTex ("Emission Map", 2D) = "black" {}

        [Header(PBR Parameters)]
        _Brightness ("Brightness", Range(0.0, 2.0)) = 1.0
        _Roughness ("Roughness", Range(0.0, 1.0)) = 0.5
        _Metallic ("Metallic", Range(0.0, 1.0)) = 0.0
        _Anisotropy ("Anisotropy", Range(-1.0, 1.0)) = 0.0

        [Header(SSS Parameters)]
        [ToggleUI]_EnableSSS ("Enable SSS", Float) = 1
        _SSSLut ("SSS Lut", 2D) = "black" {}
        _SSSScatter ("SSS Scatter", Range(0.0, 1.0)) = 0.15
        _SSSWeight ("SSS Weight", Range(0.0, 1.0)) = 0.5

        [Header(Micro Parameters)]
        [Toggle(ENABLE_MICRO)]_EnableMicro ("Enable Micro Height", Float) = 0
        _MicroTex ("Micro Height", 2D) = "grey" {}

        [Header(Fabric Parameters)]
        [Toggle(ENABLE_FABRIC)]_EnableFabric ("Enable Fabric", Float) = 0
        _FabricLut ("KM R/T Lut", 2D) = "grey" {}
        _FabricColor ("Fabric Color", Color) = (0.07, 0.06, 0.08, 1.0)
        _FabricCoverage ("Fabric Coverage", Range(0.0, 1.0)) = 0.5
        _FabricSheen ("Fabric Sheen", Range(0.0, 1.0)) = 0.4

        [Header(AddLight Parameters)]
        _FillLightIntensity ("Fill Light Intensity", Range(0.0, 2.0)) = 1.0
        _FillLightWeight ("Fill Light Direction Weight", Range(0.0, 1.0)) = 1.0

        [Header(Toon Parameters)]
        [Toggle(ENABLE_CELTOON)]_EnableCelToon ("Enable CelToon", Float) = 1
        _ToonWeight ("Toon Weight", Range(0.0, 1.0)) = 1.0
        _ToonRange ("Toon Range", Range(0.0, 1.0)) = 1.0
        _ToonSmoothness ("Toon Smoothness", Range(0.0, 1.0)) = 1.0

        [Header(Rim Parameters)]
        _RimRange ("Rim Range", Range(0.0, 1.0)) = 0.5
        _RimIntensity ("Rim Intensity", Range(0.0, 1.0)) = 0.5
        _FresnelColor ("Fresnel Color", Color) = (1.0, 1.0, 1.0, 1.0)

        [Header(Outline Parameters)]
        [Toggle(ENABLE_OUTLINE)]_EnableOutline ("Enable Outline", Float) = 1
        _OutlineColor ("Outline Color", Range(0.0, 1.0)) = 0.5
        _OutlineScale ("Outline Scale", Range(0.0, 1.0)) = 0.2

    }

    HLSLINCLUDE
    #include "PBRToonCommon.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
    #include "Assets/Mine/Special/HLSL/ImageProcessor.hlsl"
    #include "Assets/Mine/Special/HLSL/RenderProcessor.hlsl"
    #include "Assets/Mine/Special/HLSL/MathProcessor.hlsl"

    float3 _LightDirection;
    float3 _LightPosition;

    PBRVaryings Vert(PBRAttributes input)
    {
        return PBRToonBuildVertex(input);
    }

    // ════════════════════════════════════════════════════════════
    //  Vert_Outline — 复用基础顶点，将描边宽度换算为屏幕短边比例。
    // ════════════════════════════════════════════════════════════
    PBRVaryings Vert_Outline(PBRAttributes input)
    {
        PBRVaryings output = PBRToonBuildVertex(input);
        float alpha = _OutlineScale * 0.01 * (Noise_Sine3D(output.positionWS) * 0.5 + 0.5);
        output.positionCS = ComputeOutlineCS(output.positionWS, output.positionCS,
            output.normalWS, alpha);
        return output;
    }

    void PBRToonClipOutline()
    {
        #if !defined(ENABLE_OUTLINE)
        clip(-1);
        #endif
    }

    half4 Frag_Outline(PBRVaryings input) : SV_Target
    {
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        PBRToonClipOutline();
        half4 outline = _OutlineColor * PBRToonSampleBaseColor(input.uv);
        outline.rgb = MixFog(outline.rgb, input.fogFactor);
        return outline;
    }

    half4 Frag_OutlineDepth(PBRVaryings input) : SV_Target
    {
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        PBRToonClipOutline();
        clip(abs(_OutlineScale) > 0.0 ? 1.0 : -1.0);
        return 0;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_MaskBlur — 输出可见主体权重，深度纹理剔除被遮挡表面
    // ════════════════════════════════════════════════════════════
    half4 Frag_MaskBlur(PBRVaryings input) : SV_Target
    {
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
        float sceneDepth = SampleSceneDepth(screenUV);
        float visible = Mask_VisibleRawDepth(input.positionCS.z, sceneDepth, 0.0000001);
        return half4(visible, 0, 0, 1);
    }

    half4 Frag_DepthOnly(PBRVaryings input) : SV_Target
    {
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        return half4(0,0,0,0);
    }

    half4 Frag_DepthNormals(PBRVaryings input) : SV_Target
    {
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float3 normalWS = PBRToonNormalToWorld(input, PBRToonSampleNormalTS(input.uv));
        #if defined(_GBUFFER_NORMALS_OCT)
            float2 octNormal = PackNormalOctQuadEncode(normalWS);
            return half4(PackFloat2To888(saturate(octNormal * 0.5 + 0.5)), 0);
        #else
            return half4(normalWS, 0);
        #endif
    }
    // ════════════════════════════════════════════════════════════
    //  VertShadow — 共享基础几何，应用主光/局部光偏置与近裁剪
    // ════════════════════════════════════════════════════════════
    PBRVaryings VertShadow(PBRAttributes input)
    {
        PBRVaryings output = Vert(input);
        #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
            float3 lightDirectionWS = normalize(_LightPosition - output.positionWS);
        #else
            float3 lightDirectionWS = _LightDirection;
        #endif
        output.positionCS = TransformWorldToHClip(ApplyShadowBias(output.positionWS, output.normalWS, lightDirectionWS));
        output.positionCS = ApplyShadowClamping(output.positionCS);
        return output;
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        LOD 200
        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForwardOnly" }

            Cull Back
            ZWrite On
            ZTest LEqual
            Blend One Zero

            Stencil
            {
                Ref 1
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
            #pragma target 3.0
            #pragma multi_compile_instancing
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma instancing_options renderinglayer
            #pragma multi_compile_fog
            #pragma shader_feature_local ENABLE_CELTOON
            #pragma shader_feature_local ENABLE_FABRIC
            #pragma shader_feature_local ENABLE_MICRO
            #pragma shader_feature_local ENABLE_SSS
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH

            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ _LIGHT_LAYERS
            #include "PBRToonForward.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "Outline"
            Tags { "LightMode"="SRPDefaultUnlit" }

            Cull Front
            ZWrite On
            ZTest LEqual
            Blend One Zero

            HLSLPROGRAM
            #pragma target 3.0
            #pragma multi_compile_instancing
            #pragma vertex Vert_Outline
            #pragma fragment Frag_Outline
            #pragma multi_compile_fog
            #pragma shader_feature_local ENABLE_OUTLINE
            ENDHLSL
        }

        Pass
        {
            Name "MaskBlur"
            Tags { "LightMode" = "MaskBlur" }

            Cull Back
            ZWrite Off
            ZTest Always
            ColorMask R
            Blend One One
            BlendOp Max

            HLSLPROGRAM
            #pragma target 3.0
            #pragma multi_compile_instancing
            #pragma vertex Vert
            #pragma fragment Frag_MaskBlur
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            ColorMask 0
            Tags { "LightMode"="ShadowCaster" }

            Cull Back
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.0
            #pragma multi_compile_instancing
            #pragma vertex VertShadow
            #pragma fragment Frag_DepthOnly
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            ColorMask R
            Tags { "LightMode"="DepthOnly" }

            Cull Back
            ZWrite On
            ZTest LEqual
            Blend One Zero

            HLSLPROGRAM
            #pragma target 3.0
            #pragma multi_compile_instancing
            #pragma vertex Vert
            #pragma fragment Frag_DepthOnly
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormalsOnly" }

            Cull Back
            ZWrite On
            ZTest LEqual
            Blend One Zero

            HLSLPROGRAM
            #pragma target 3.0
            #pragma multi_compile_instancing
            #pragma vertex Vert
            #pragma fragment Frag_DepthNormals
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            ENDHLSL
        }

        Pass
        {
            Name "TransparentDepth"
            Tags { "LightMode" = "TransparentDepth" }

            Cull Front
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 3.0
            #pragma multi_compile_instancing
            #pragma vertex Vert_Outline
            #pragma fragment Frag_OutlineDepth
            #pragma shader_feature_local ENABLE_OUTLINE
            ENDHLSL
        }
    }
    Fallback Off
}
