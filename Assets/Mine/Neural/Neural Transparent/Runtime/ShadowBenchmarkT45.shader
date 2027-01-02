Shader "Lab/Neural Transparent/Shadow Benchmark T46"
{
    Properties
    {
        _BaseColor ("Ground Albedo", Color) = (0.86, 0.86, 0.86, 1)
        [Enum(AnalyticT1_FresnelBeer,0,AnalyticT2_Jacobian5Tap,1,AnalyticT3_SplatAnalytic,2,NeuralT4_LocalMLP,3,NeuralT45_SplatNeural,4)] _BenchMode ("Benchmark Mode", Float) = 4
        _StencilStepUV ("Light-Space Stencil Step UV", Range(0.0005, 0.05)) = 0.0078125
        _CausticTexelUV ("Caustic Texel UV", Range(0.001, 0.05)) = 0.0078125
        _GridStrength ("Grid Strength", Range(0, 1)) = 0.10
        _BenchPlaneExtent ("Microbench World Half Extent", Float) = 1.15
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "TransparentShadowAnalyticBench.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float4 _BaseColor;
        float  _BenchMode;
        float  _StencilStepUV;
        float  _CausticTexelUV;
        float  _GridStrength;
        float  _BenchPlaneExtent;
    CBUFFER_END

    struct BenchAttributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct BenchVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        float  depthLS : TEXCOORD2;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  EvaluateShadowBenchMode — 统一调度 5 种透明阴影方程
    // ════════════════════════════════════════════════════════════
    float3 EvaluateShadowBenchMode(float3 positionWS)
    {
        int mode = (int)round(_BenchMode);
        float3 res = float3(1.0, 1.0, 1.0);
        if (mode == 0)
            res = TransparentShadowBench_AnalyticFresnelBeer(positionWS);
        else if (mode == 1)
            res = TransparentShadowBench_AnalyticJacobian(positionWS, _StencilStepUV);
        else if (mode == 2)
            res = TransparentShadowBench_AnalyticSplatFilter(positionWS, _CausticTexelUV);
        else if (mode == 3)
            res = TransparentShadowT4_NeuralCaustic(positionWS, _StencilStepUV);
        else
            res = TransparentShadowT45_HybridCaustic(positionWS, _CausticTexelUV);
        return res;
    }

    // ════════════════════════════════════════════════════════════
    //  Vert_Forward — 3D 接收面相机视角变换
    // ════════════════════════════════════════════════════════════
    BenchVaryings Vert_Forward(BenchAttributes input)
    {
        BenchVaryings o = (BenchVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
        o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        o.positionCS = TransformWorldToHClip(o.positionWS);
        o.normalWS = TransformObjectToWorldNormal(input.normalOS);
        return o;
    }

    // ════════════════════════════════════════════════════════════
    //  Vert_FullscreenBench — 全屏 2048x2048 阴影方程纯 GPU 微基准顶点
    //  将全屏 UV 直接映射到地面 y=0 的有效阴影区域，剥离 URP 相机开销。
    // ════════════════════════════════════════════════════════════
    BenchVaryings Vert_FullscreenBench(uint vertexID : SV_VertexID)
    {
        BenchVaryings o = (BenchVaryings)0;
        float2 uv = float2((vertexID << 1) & 2, vertexID & 2);
        o.positionCS = float4(uv * 2.0 - 1.0, 0.5, 1.0);
        float2 xz = (uv * 2.0 - 1.0) * _BenchPlaneExtent;
        o.positionWS = float3(xz.x, 0.0, xz.y);
        o.normalWS = float3(0.0, 1.0, 0.0);
        return o;
    }

    // ════════════════════════════════════════════════════════════
    //  Vert_LightSpaceDepth — 写入光空间接收面深度
    // ════════════════════════════════════════════════════════════
    BenchVaryings Vert_LightSpaceDepth(BenchAttributes input)
    {
        BenchVaryings o = (BenchVaryings)0;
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
    //  Frag_Forward — 3D 场景接收面着色
    // ════════════════════════════════════════════════════════════
    float4 Frag_Forward(BenchVaryings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        Light mainLight = GetMainLight();
        float3 n = normalize(input.normalWS);
        float ndl = saturate(dot(n, mainLight.direction));
        float3 shadowFactor = EvaluateShadowBenchMode(input.positionWS);

        float2 gx = abs(frac(input.positionWS.xz * 1.5 - 0.5) - 0.5) / max(fwidth(input.positionWS.xz * 1.5), 1e-4);
        float grid = 1.0 - _GridStrength * (1.0 - saturate(min(gx.x, gx.y)));
        float3 albedo = _BaseColor.rgb * grid;
        float3 direct = albedo * mainLight.color * ndl * shadowFactor;
        float3 ambient = albedo * float3(0.11, 0.13, 0.16);
        return float4(direct + ambient, 1.0);
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_FullscreenBench — 纯阴影方程 2048x2048 全屏微基准片元
    // ════════════════════════════════════════════════════════════
    float4 Frag_FullscreenBench(BenchVaryings input) : SV_Target
    {
        float3 shadowFactor = EvaluateShadowBenchMode(input.positionWS);
        return float4(shadowFactor, 1.0);
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_LightSpaceDepth — 输出光空间接收面深度
    // ════════════════════════════════════════════════════════════
    float4 Frag_LightSpaceDepth(BenchVaryings input) : SV_Target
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
            Name "MicrobenchFullscreen"
            Cull Off
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert_FullscreenBench
            #pragma fragment Frag_FullscreenBench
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
