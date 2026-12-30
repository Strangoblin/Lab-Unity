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

    #include "ThinForward.hlsl"

    float4 Frag(ThinVaryings input) : SV_Target
    {
        float3 lightColor;
        NeuralMaterialInput s = ThinInputs(input, lightColor);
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
