Shader "Lab/Neural Material/Layered Sheet L1"
{
    Properties
    {
        [Header(Thin Sheet)]
        _OpticalDepth ("Optical Depth", Range(0, 2)) = 1
        _Pigment ("Pigment", Range(0, 1)) = 0.7
        [Header(Comparison)]
        [KeywordEnum(Reference, Neural, LUT)] _Mode ("Output", Float) = 0
        [NoScaleOffset] _Transport ("Layer R and T", 2D) = "black" {}
        [ToggleUI] _Sweep ("UV Parameter Sweep", Float) = 0
        _ViewCos ("Sweep View Cosine", Range(0, 1)) = 0.75
        _Azimuth ("Sweep Azimuth (radians)", Range(0, 3.141593)) = 1
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "LayeredTransport.hlsl"

    #include "ThinForward.hlsl"

    float4 Frag(ThinVaryings input) : SV_Target
    {
        float3 lightColor;
        NeuralMaterialInput s = ThinInputs(input, lightColor);
        #if defined(_MODE_NEURAL)
            float3 response = L1Evaluate(s);
        #elif defined(_MODE_LUT)
            float3 response = L1Lookup(s);
        #else
            float3 response = L1Reference(s);
        #endif
        return float4(lightColor * response, 1);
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
            #pragma multi_compile_local_fragment _ _MODE_REFERENCE _MODE_NEURAL _MODE_LUT
            ENDHLSL
        }
    }
}
