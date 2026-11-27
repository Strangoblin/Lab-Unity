// ════════════════════════════════════════════════════════════
//  ToonOutline — 主体与单层外扩轮廓，Fresnel 和 URP 运动矢量驱动速度线。
// ════════════════════════════════════════════════════════════
Shader "Render/ToonOutline"
{
    Properties
    {
        [MainColor] _BaseColor ("Body Color", Color) = (0.2, 0.57, 0.68, 1)

        [Header(Outline)]
        _OutlineWidth ("Outline Width (World Units)", Range(0, 0.2)) = 0.085
        _RimStart ("Fresnel Start", Range(0, 0.95)) = 0.58

        [Header(Speed Lines)]
        [NoScaleOffset] _LineMap ("Speed Line Texture", 2D) = "black" {}
        _LineRepeatPx ("Texture Repeat (Pixels)", Range(8, 80)) = 38
        _Cutoff ("Alpha Clip Threshold", Range(0.01, 1)) = 0.5
        _MinMotionPx ("Minimum Motion (Pixels per Frame)", Range(0.01, 2)) = 0.08
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Assets/Mine/Special/HLSL/OutlineFunction.hlsl"

    TEXTURE2D(_LineMap);
    SAMPLER(sampler_LineMap);
    TEXTURE2D_X(_StableMotionTexture);

    CBUFFER_START(UnityPerMaterial)
        float4 _BaseColor;
        float _OutlineWidth;
        float _RimStart;
        float _LineRepeatPx;
        float _Cutoff;
        float _MinMotionPx;
    CBUFFER_END

    struct ToonAttributes
    {
        float3 positionOS : POSITION;
        float3 normalOS : NORMAL;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct BodyVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 normalWS : TEXCOORD0;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    struct OutlineVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  Vert_Body — 投影未外扩的原网格。
    // ════════════════════════════════════════════════════════════
    BodyVaryings Vert_Body(ToonAttributes input)
    {
        BodyVaryings output = (BodyVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
        output.positionCS = TransformObjectToHClip(input.positionOS);
        output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_Body — 用主光形成便于辨认主体的明暗色阶。
    // ════════════════════════════════════════════════════════════
    half4 Frag_Body(BodyVaryings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        Light mainLight = GetMainLight();
        half diffuse = dot(normalize(input.normalWS), mainLight.direction);
        half lit = smoothstep(0.10, 0.18, diffuse);
        return half4(_BaseColor.rgb * (0.45 + mainLight.color * lit * 0.55), 1);
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_Depth — 预通道仅记录原网格深度。
    // ════════════════════════════════════════════════════════════
    float Frag_Depth(BodyVaryings input) : SV_Target
    {
        return input.positionCS.z;
    }

    // ════════════════════════════════════════════════════════════
    //  Vert_Outline — 外扩正面，同时保留原网格位置用于运动纹理查询。
    // ════════════════════════════════════════════════════════════
    OutlineVaryings Vert_Outline(ToonAttributes input)
    {
        OutlineVaryings output = (OutlineVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
        output.positionWS = TransformObjectToWorld(input.positionOS);
        output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        output.positionCS = TransformWorldToHClip(output.positionWS + ComputeOutlineWS(output.normalWS, _OutlineWidth));
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_Outline — Fresnel 定位 U，屏幕运动方向确定 V，Alpha 控制覆盖。
    // ════════════════════════════════════════════════════════════
    half4 Frag_Outline(OutlineVaryings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float3 normalWS = normalize(input.normalWS);
        float3 viewWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float fresnel = 1.0 - saturate(dot(normalWS, viewWS));
        float u = saturate((fresnel - _RimStart) / (1.0 - _RimStart));

        // Inset the lookup within the original silhouette to avoid background at grazing angles.
        float3 sourceWS = input.positionWS - ComputeOutlineWS(normalWS, _OutlineWidth * 0.125);
        float2 sourceUV = ComputeNormalizedDeviceCoordinates(sourceWS, UNITY_MATRIX_VP);
        float2 motion = SAMPLE_TEXTURE2D_X(_StableMotionTexture, sampler_PointClamp,
            UnityStereoTransformScreenSpaceTex(sourceUV)).rg;
        float2 motionPx = motion * GetScaledScreenParams().xy;
        float speed = length(motionPx);
        float2 acrossMotion = float2(-motionPx.y, motionPx.x) / max(speed, 1e-5);
        float v = dot(input.positionCS.xy, acrossMotion) / _LineRepeatPx;
        half alpha = SAMPLE_TEXTURE2D(_LineMap, sampler_LineMap, float2(u, v)).a;

        float coverage = min(min(fresnel - _RimStart, _OutlineWidth - 1e-5), speed - _MinMotionPx);
        clip(min(coverage, alpha - _Cutoff));
        return half4(0, 0, 0, 1);
    }
    ENDHLSL

    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "Body"
            Tags { "LightMode" = "UniversalForwardOnly" }
            Cull Back
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert_Body
            #pragma fragment Frag_Body
            ENDHLSL
        }

        Pass
        {
            Name "Outline"
            Tags { "LightMode" = "ToonOutline" }
            Cull Back
            ZWrite Off
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert_Outline
            #pragma fragment Frag_Outline
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            Cull Back
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert_Body
            #pragma fragment Frag_Depth
            ENDHLSL
        }

        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }
            Cull Back
            ColorMask RG

            HLSLPROGRAM
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ObjectMotionVectors.hlsl"
            ENDHLSL
        }
    }
    Fallback Off
}
