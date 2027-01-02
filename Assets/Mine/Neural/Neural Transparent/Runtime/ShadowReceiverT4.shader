Shader "Lab/Neural Transparent/Shadow Receiver T4"
{
    Properties
    {
        _BaseColor ("Ground Albedo", Color) = (0.86, 0.86, 0.86, 1)
        [Enum(LegacyFlat,0,T4A_DirectNeuralT,1,T4B_NeuralCaustic,2)] _ShadowMode ("Shadow Mode", Float) = 2
        _StencilStepUV ("Light-Space Stencil Step UV", Range(0.0005, 0.05)) = 0.0078125
        _GridStrength ("Grid Strength", Range(0, 1)) = 0.10
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "TransparentShadowT4.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float4 _BaseColor;
        float  _ShadowMode;
        float  _StencilStepUV;
        float  _GridStrength;
    CBUFFER_END

    struct RecvAttributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct RecvVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  Vert — 接收面世界位置与法线
    // ════════════════════════════════════════════════════════════
    RecvVaryings Vert(RecvAttributes input)
    {
        RecvVaryings o = (RecvVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
        o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        o.positionCS = TransformWorldToHClip(o.positionWS);
        o.normalWS = TransformObjectToWorldNormal(input.normalOS);
        return o;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag — 按模式对比传统染色阴影、T4-A 神经透射阴影与 T4-B 神经焦散阴影
    // ════════════════════════════════════════════════════════════
    float4 Frag(RecvVaryings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        Light mainLight = GetMainLight();
        float3 n = normalize(input.normalWS);
        float ndl = saturate(dot(n, mainLight.direction));

        float3 shadowFactor = float3(1.0, 1.0, 1.0);
        if (_ShadowMode < 0.5)
        {
            // Legacy flat tint approximation: collapses neural RGB to soft flat tinted shadow
            float3 t = TransparentShadowT4_DirectTransmission(input.positionWS);
            float lum = dot(t, float3(0.3333, 0.3333, 0.3333));
            shadowFactor = lum < 0.999 ? lerp(float3(0.45, 0.45, 0.45), t, 0.65) : float3(1.0, 1.0, 1.0);
        }
        else if (_ShadowMode < 1.5)
        {
            shadowFactor = TransparentShadowT4_DirectTransmission(input.positionWS);
        }
        else
        {
            shadowFactor = TransparentShadowT4_NeuralCaustic(input.positionWS, _StencilStepUV);
        }

        float2 gx = abs(frac(input.positionWS.xz * 1.5 - 0.5) - 0.5) / max(fwidth(input.positionWS.xz * 1.5), 1e-4);
        float grid = 1.0 - _GridStrength * (1.0 - saturate(min(gx.x, gx.y)));
        float3 albedo = _BaseColor.rgb * grid;
        float3 direct = albedo * mainLight.color * ndl * shadowFactor;
        float3 ambient = albedo * float3(0.11, 0.13, 0.16);
        return float4(direct + ambient, 1.0);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" "RenderType"="Opaque" }

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            Cull Back
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            ENDHLSL
        }
    }
}
