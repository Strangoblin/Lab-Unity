// ════════════════════════════════════════════════════════════
//  Toon — 顶点形变与运动描边共用一个 Shader。
//  形变逻辑在 ToonMotion.hlsl，描边逻辑在 ToonOutline.hlsl。
// ════════════════════════════════════════════════════════════
Shader "Render/Toon"
{
    Properties
    {
        [Header(Surface)]
        [MainTexture] _BaseMap ("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor ("Base Color", Color) = (0.35, 0.8, 1, 1)
        [ToggleUI] _UseVertexSoftness ("Vertex Softness (UV4)", Float) = 0

        [Header(Toon Lighting)]
        _ShadeColor ("Shade Color", Color) = (0.22, 0.29, 0.43, 1)
        _BandThreshold ("Band Threshold", Range(0, 1)) = 0.4

        [Header(Outline)]
        _LineColor ("Line Color", Color) = (0, 0, 0, 1)
        _OutlineWidth ("Outline Width (World Units)", Range(0, 0.2)) = 0.085
        _OutlineSense ("Outline Sense", Range(0, 1)) = 0.5
        _SpeedlineDensity ("Speedline Density", Range(0, 1)) = 0.5

        [HideInInspector] _ToonMotionShape ("Shape", Vector) = (1, 0, 0, 0)
        [HideInInspector] _ToonMotionPrevShape ("Previous Shape", Vector) = (1, 0, 0, 0)
        [HideInInspector] _ToonMotionPivotOS ("Pivot OS", Vector) = (0, 0, 0, 0)
        [HideInInspector] _ToonMotionPrevRow0 ("Previous Mat Row 0", Vector) = (0, 0, 0, 0)
        [HideInInspector] _ToonMotionPrevRow1 ("Previous Mat Row 1", Vector) = (0, 0, 0, 0)
        [HideInInspector] _ToonMotionPrevRow2 ("Previous Mat Row 2", Vector) = (0, 0, 0, 0)
        [HideInInspector] _ToonMotionPrevRow3 ("Previous Mat Row 3", Vector) = (0, 0, 0, 0)
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/MotionVectorsCommon.hlsl"

    TEXTURE2D(_BaseMap);
    SAMPLER(sampler_BaseMap);
    TEXTURE2D_X(_StableMotionTexture);

    CBUFFER_START(UnityPerMaterial)
        float4 _BaseMap_ST;
        half4 _BaseColor;
        half4 _ShadeColor;
        half _BandThreshold;
        float _UseVertexSoftness;
        half4 _LineColor;
        float _OutlineWidth;
        float _OutlineSense;
        float _SpeedlineDensity;
        float4 _ToonMotionShape;
        float4 _ToonMotionPrevShape;
        float4 _ToonMotionPivotOS;
        float4 _ToonMotionPrevRow0;
        float4 _ToonMotionPrevRow1;
        float4 _ToonMotionPrevRow2;
        float4 _ToonMotionPrevRow3;
    CBUFFER_END

    float3 _LightDirection;
    float3 _LightPosition;

    struct Attributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float2 uv : TEXCOORD0;
        float4 softness : TEXCOORD3;
        float3 previousPositionOS : TEXCOORD4;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct Varyings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        float2 uv : TEXCOORD2;
        half fogFactor : TEXCOORD3;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    struct MotionVaryings
    {
        float4 positionCS : SV_POSITION;
        float4 positionCSNoJitter : TEXCOORD0;
        float4 previousPositionCSNoJitter : TEXCOORD1;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    struct WorldMotionVaryings
    {
        float4 positionCS : SV_POSITION;
        float4 currentCS : TEXCOORD0;
        float4 previousCS : TEXCOORD1;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    struct OutlineVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    #include "Assets/Mine/Shaders/Render/Toon/ToonMotion.hlsl"
    #include "Assets/Mine/Shaders/Render/Toon/ToonOutline.hlsl"
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" "DisableBatching" = "True" }
        Cull Back
        ZWrite On

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            ENDHLSL
        }

        Pass
        {
            Name "Outline"
            Tags { "LightMode" = "ToonOutline" }
            Cull Back
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert_Outline
            #pragma fragment Frag_Outline
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ColorMask 0

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert_Shadow
            #pragma fragment Frag_Depth
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_Depth
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormalsOnly" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_Normals
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            ENDHLSL
        }

        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }
            ColorMask RG

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert_Motion
            #pragma fragment Frag_Motion
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "WorldMotion"
            Tags { "LightMode" = "ToonWorldMotion" }
            Cull Back
            ZWrite Off
            ZTest LEqual
            ColorMask RG

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert_WorldMotion
            #pragma fragment Frag_WorldMotion
            #pragma multi_compile_instancing
            ENDHLSL
        }
    }

    Fallback Off
}
