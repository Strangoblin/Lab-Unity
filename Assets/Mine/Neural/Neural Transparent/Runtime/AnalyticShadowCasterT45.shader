Shader "Lab/Neural Transparent/Analytic Shadow Caster T46"
{
    Properties
    {
        [Header(Analytic Physical Shadow Parameters)]
        _Roughness ("Roughness", Range(0.04, 0.88)) = 0.12
        _BulkIOR ("Bulk IOR", Range(1.00, 2.42)) = 1.78
        _Dispersion ("Dispersion", Range(0.0, 0.08)) = 0.055
        _BodyAbsorption ("Body Absorption RGB", Vector) = (0.42, 1.55, 0.20, 0)
        _ApproxThickness ("Approx Wall Thickness", Range(0.0, 2.0)) = 0.50
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "TransparentShadowT4.hlsl"
    #include "Assets/Mine/Special/HLSL/RenderProcessor/TransparentShadowAnalyticFunction.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float  _Roughness;
        float  _BulkIOR;
        float  _Dispersion;
        float4 _BodyAbsorption;
        float  _ApproxThickness;
    CBUFFER_END

    struct ACAttributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct ACVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 normalWS : TEXCOORD0;
        float  depthLS : TEXCOORD1;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  Vert_LightSpace — 对齐 TransparentLightPass 光空间投影
    // ════════════════════════════════════════════════════════════
    ACVaryings Vert_LightSpace(ACAttributes input)
    {
        ACVaryings o = (ACVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
        float3 posWS = TransformObjectToWorld(input.positionOS.xyz);
        o.normalWS = TransformObjectToWorldNormal(input.normalOS);
        float3 pLS = mul(_TransparentShadowWorldToLight, float4(posWS, 1.0)).xyz;
        float2 uv = (pLS.xy - _TransparentShadowParams.xy) / max(_TransparentShadowParams.zw, 1e-4) + 0.5;
        o.positionCS = float4(uv * 2.0 - 1.0, 0.5, 1.0);
        o.depthLS = TransparentShadowT4_NormalizeDepth(pLS.z);
        return o;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_AnalyticColor — 纯解析 Schlick Fresnel + Beer-Lambert 投射端（零网络/零缓存采样）
    // ════════════════════════════════════════════════════════════
    float4 Frag_AnalyticColor(ACVaryings input) : SV_Target
    {
        Light mainLight = GetMainLight();
        float3 nWS = normalize(input.normalWS);
        float absNdotL = abs(dot(nWS, mainLight.direction));
        float3 wallT = TransparentShadow_AnalyticWallTransmission(absNdotL, _BulkIOR, _BodyAbsorption.xyz, _ApproxThickness);

        float lensPower = saturate((_BulkIOR - 1.0) / 1.42);
        float dispNorm = saturate(_Dispersion / 0.08);
        float packedA = TransparentShadow_PackOptics(lensPower, dispNorm, _Roughness);
        return float4(wallT, packedA);
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_ShadowDepthRG — RG16F 双面深度 (R=minZ, G=1-maxZ)
    // ════════════════════════════════════════════════════════════
    float4 Frag_ShadowDepthRG(ACVaryings input) : SV_Target
    {
        return float4(input.depthLS, 1.0 - input.depthLS, 0.0, 1.0);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }

        Pass
        {
            Name "TransparentShadowColor"
            Tags { "LightMode"="TransparentShadowColor" }
            Cull Off
            ZWrite Off
            ZTest Always
            BlendOp Add, Max
            Blend Zero SrcColor, One One

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert_LightSpace
            #pragma fragment Frag_AnalyticColor
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "TransparentShadowDepthRG"
            Tags { "LightMode"="TransparentShadowDepth" }
            Cull Off
            ZWrite Off
            ZTest Always
            BlendOp Min
            Blend One One

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert_LightSpace
            #pragma fragment Frag_ShadowDepthRG
            #pragma multi_compile_instancing
            ENDHLSL
        }
    }
}
