// ════════════════════════════════════════════════════════════
//  ToonOutline — 主体与单层外扩轮廓，速度线随根节点位移排列。
// ════════════════════════════════════════════════════════════
Shader "Render/ToonOutline"
{
    Properties
    {
        [MainColor] _BaseColor ("Body Color", Color) = (0.2, 0.57, 0.68, 1)

        [Header(Outline)]
        _OutlineColor ("Outline Color", Color) = (0.035, 0.067, 0.12, 1)
        _OutlineWidth ("Outline Width (World Units)", Range(0, 0.2)) = 0.085

        [Header(Speed Lines)]
        _StripeColor ("Line Color", Color) = (0.24, 0.93, 1, 1)
        _StripeSpacingPx ("Line Spacing (Pixels)", Range(6, 40)) = 14
        _StripeWidth ("Line Width Fraction", Range(0.05, 0.6)) = 0.32
        _FullSpeedPx ("Full Strength Speed (Pixels per Second)", Range(40, 800)) = 220
        [HideInInspector] _PreviousPivotWS ("Previous Pivot / Inverse Frame Time", Vector) = (0, 0, 0, 0)
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Assets/Mine/Special/HLSL/OutlineFunction.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float4 _BaseColor;
        float4 _OutlineColor;
        float4 _StripeColor;
        float4 _PreviousPivotWS;
        float _OutlineWidth;
        float _StripeSpacingPx;
        float _StripeWidth;
        float _FullSpeedPx;
    CBUFFER_END

    struct Attributes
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
        nointerpolation float2 pivotPx : TEXCOORD2;
        nointerpolation float2 velocityPx : TEXCOORD3;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  Vert_Body — 投影未外扩的原网格。
    // ════════════════════════════════════════════════════════════
    BodyVaryings Vert_Body(Attributes input)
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
    //  ClipToPixel — 转到与片元 SV_POSITION 同向的像素坐标。
    // ════════════════════════════════════════════════════════════
    float2 ClipToPixel(float4 positionCS, float2 screenSize)
    {
        float2 ndc = positionCS.xy / positionCS.w;
        #if UNITY_UV_STARTS_AT_TOP
            ndc.y = -ndc.y;
        #endif
        return (ndc * 0.5 + 0.5) * screenSize;
    }

    // ════════════════════════════════════════════════════════════
    //  Vert_Outline — 外扩背面并以当前相机投影两帧的根节点位置。
    // ════════════════════════════════════════════════════════════
    OutlineVaryings Vert_Outline(Attributes input)
    {
        OutlineVaryings output = (OutlineVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
        output.positionWS = TransformObjectToWorld(input.positionOS);
        output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        output.positionCS = TransformWorldToHClip(output.positionWS + ComputeOutlineWS(output.normalWS, _OutlineWidth));

        if (_PreviousPivotWS.w > 0.0)
        {
            float4 pivotCS = TransformObjectToHClip(float3(0, 0, 0));
            float4 previousCS = TransformWorldToHClip(_PreviousPivotWS.xyz);
            if (min(pivotCS.w, previousCS.w) > 1e-4)
            {
                float2 screenSize = GetScaledScreenParams().xy;
                output.pivotPx = ClipToPixel(pivotCS, screenSize);
                float2 previousPx = ClipToPixel(previousCS, screenSize);
                output.velocityPx = (output.pivotPx - previousPx) * _PreviousPivotWS.w;
            }
        }
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_Outline — 跨运动方向采样条纹，用背面 Fresnel 控制强度。
    // ════════════════════════════════════════════════════════════
    half4 Frag_Outline(OutlineVaryings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float speed = length(input.velocityPx);
        float speedFade = smoothstep(_FullSpeedPx * 0.08, _FullSpeedPx, speed);
        if (speedFade <= 0.0)
            return half4(_OutlineColor.rgb, 1);

        float2 direction = input.velocityPx / speed;
        float2 perpendicular = float2(-direction.y, direction.x);
        float2 pixelOffset = input.positionCS.xy - input.pivotPx;
        float phase = dot(pixelOffset, perpendicular) / _StripeSpacingPx;
        float distanceToLine = abs(frac(phase + 0.5) - 0.5);
        float feather = max(fwidth(phase) * 0.5, 1e-4);
        float halfWidth = _StripeWidth * 0.5;
        float stripe = 1.0 - smoothstep(halfWidth - feather, halfWidth + feather, distanceToLine);

        float3 viewWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float rim = 1.0 - saturate(abs(dot(normalize(input.normalWS), viewWS)));
        float rimFade = smoothstep(0.28, 0.98, rim);
        float leading = smoothstep(-_StripeSpacingPx, _StripeSpacingPx, dot(pixelOffset, direction));
        float strength = stripe * speedFade * rimFade * lerp(1.0, 0.25, leading);
        return half4(lerp(_OutlineColor.rgb, _StripeColor.rgb, strength), 1);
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
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Front
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert_Outline
            #pragma fragment Frag_Outline
            ENDHLSL
        }
    }
    Fallback Off
}
