Shader "Lab/Neural Transparent/Shadow Receiver T45"
{
    Properties
    {
        _BaseColor ("Ground Albedo", Color) = (0.86, 0.86, 0.86, 1)
        [Enum(T4_Old_R16F,0,T45_RawSplat,1,T45_HybridNeural,2)] _ShadowMode ("Shadow Mode", Float) = 2
        _StencilStepUV ("T4 Stencil Step UV", Range(0.0005, 0.05)) = 0.0078125
        _CausticTexelUV ("Caustic Texel UV (1/128)", Range(0.001, 0.05)) = 0.0078125
        _GridStrength ("Grid Strength", Range(0, 1)) = 0.10
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "TransparentShadowT45.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float4 _BaseColor;
        float  _ShadowMode;
        float  _StencilStepUV;
        float  _CausticTexelUV;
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
        float  depthLS : TEXCOORD2;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  Vert_Forward — 接收面相机视角变换
    // ════════════════════════════════════════════════════════════
    RecvVaryings Vert_Forward(RecvAttributes input)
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
    //  Vert_LightSpaceDepth — 将任意 3D 不透明接收面写入光空间深度图
    // ════════════════════════════════════════════════════════════
    RecvVaryings Vert_LightSpaceDepth(RecvAttributes input)
    {
        RecvVaryings o = (RecvVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
        o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        float3 pLS = mul(_TransparentShadowWorldToLight, float4(o.positionWS, 1.0)).xyz;
        float2 uv = (pLS.xy - _TransparentShadowParams.xy) / max(_TransparentShadowParams.zw, 1e-4) + 0.5;
        o.positionCS = float4(uv * 2.0 - 1.0, 0.5, 1.0);
        o.depthLS = TransparentShadowT4_NormalizeDepth(pLS.z);
        return o;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_Forward — 对比 T4 旧 R16F 局部网络、T4.5 原始 Splat 与 T4.5 混合神经滤波
    // ════════════════════════════════════════════════════════════
    float4 Frag_Forward(RecvVaryings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        Light mainLight = GetMainLight();
        float3 n = normalize(input.normalWS);
        float ndl = saturate(dot(n, mainLight.direction));

        float3 shadowFactor = float3(1.0, 1.0, 1.0);
        if (_ShadowMode < 0.5)
            shadowFactor = TransparentShadowT4_NeuralCaustic(input.positionWS, _StencilStepUV);
        else if (_ShadowMode < 1.5)
            shadowFactor = TransparentShadowT45_RawSplat(input.positionWS);
        else
            shadowFactor = TransparentShadowT45_HybridCaustic(input.positionWS, _CausticTexelUV);

        float2 gx = abs(frac(input.positionWS.xz * 1.5 - 0.5) - 0.5) / max(fwidth(input.positionWS.xz * 1.5), 1e-4);
        float grid = 1.0 - _GridStrength * (1.0 - saturate(min(gx.x, gx.y)));
        float3 albedo = _BaseColor.rgb * grid;
        float3 direct = albedo * mainLight.color * ndl * shadowFactor;
        float3 ambient = albedo * float3(0.11, 0.13, 0.16);
        return float4(direct + ambient, 1.0);
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_LightSpaceDepth — 输出接收面归一化光空间深度（BlendOp Min）
    // ════════════════════════════════════════════════════════════
    float4 Frag_LightSpaceDepth(RecvVaryings input) : SV_Target
    {
        return float4(input.depthLS, 0.0, 0.0, 1.0);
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
            #pragma vertex Vert_Forward
            #pragma fragment Frag_Forward
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "LightSpaceReceiverDepth"
            Tags { "LightMode"="LightSpaceReceiverDepth" }
            Cull Off
            ZWrite Off
            ZTest Always
            BlendOp Min
            Blend One One

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert_LightSpaceDepth
            #pragma fragment Frag_LightSpaceDepth
            #pragma multi_compile_instancing
            ENDHLSL
        }
    }
}
