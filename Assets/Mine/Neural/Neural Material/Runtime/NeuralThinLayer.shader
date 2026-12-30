Shader "Lab/Neural Material/Thin Layer L0"
{
    Properties
    {
        [Header(Thin Sheet)]
        _OpticalDepth ("Optical Depth", Range(0, 2)) = 1
        _Pigment ("Pigment", Range(0, 1)) = 0.7
        [Header(Comparison)]
        [Enum(Reference,0,Neural,1,AbsoluteError,2,Split,3)] _Mode ("Output", Float) = 1
        _ErrorGain ("Error Gain", Range(1, 100)) = 20
        [ToggleUI] _Sweep ("UV Parameter Sweep", Float) = 0
        _ViewCos ("Sweep View Cosine", Range(0, 1)) = 0.75
        _Azimuth ("Sweep Azimuth (radians)", Range(0, 3.141593)) = 1
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "NeuralThinLayer.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float _OpticalDepth;
        float _Pigment;
        float _Mode;
        float _ErrorGain;
        float _Sweep;
        float _ViewCos;
        float _Azimuth;
    CBUFFER_END

    struct ThinAttributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float2 uv : TEXCOORD0;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct ThinVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        float2 uv : TEXCOORD2;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    ThinVaryings Vert(ThinAttributes input)
    {
        ThinVaryings output = (ThinVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
        output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        output.positionCS = TransformWorldToHClip(output.positionWS);
        output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        output.uv = input.uv;
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  UV sweep and two-sided object shading share the same evaluation.
    // ════════════════════════════════════════════════════════════
    float4 Frag(ThinVaryings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        NeuralMaterialInput s;
        s.pigment = _Pigment;
        float3 lightColor = 1.0;
        if (_Sweep > 0.5)
        {
            s.NdotL = 2.0 * input.uv.x - 1.0;
            s.NdotV = _ViewCos;
            s.LdotV = s.NdotL * s.NdotV
                    + sqrt(saturate((1.0 - s.NdotL*s.NdotL) * (1.0 - s.NdotV*s.NdotV))) * cos(_Azimuth);
            s.opticalDepth = 2.0 * input.uv.y;
        }
        else
        {
            Light sun = GetMainLight();
            float3 v = GetWorldSpaceNormalizeViewDir(input.positionWS);
            float3 n = normalize(input.normalWS);
            n = dot(n, v) < 0.0 ? -n : n;
            s.NdotL = clamp(dot(n, sun.direction), -1.0, 1.0);
            s.NdotV = saturate(dot(n, v));
            s.LdotV = clamp(dot(sun.direction, v), -1.0, 1.0);
            s.opticalDepth = _OpticalDepth;
            lightColor = sun.color * sun.distanceAttenuation;
        }
        if (_Mode < 0.5) return float4(lightColor * L0Reference(s), 1);
        float3 prediction = NeuralMaterial_Evaluate(s);
        if (_Mode < 1.5) return float4(lightColor * prediction, 1);
        if (_Mode < 2.5) return float4(abs(prediction - L0Reference(s)) * _ErrorGain, 1);
        return float4(lightColor * (input.uv.x < 0.5 ? L0Reference(s) : prediction), 1);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" "RenderType"="Opaque" }
        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull Off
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
