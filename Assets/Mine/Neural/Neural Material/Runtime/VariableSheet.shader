Shader "Lab/Neural Material/Variable Sheet L1.5"
{
    Properties
    {
        [Header(Thin Sheet)]
        _OpticalDepth ("Core Thickness", Range(0.05, 1.8)) = 0.82
        _Pigment ("Pigment", Range(0, 1)) = 0.72
        _FrontSkin ("Front Skin Thickness", Range(0, 0.4)) = 0.08
        _BackSkin ("Back Skin Thickness", Range(0, 0.4)) = 0.26
        _Absorption ("Absorption", Range(0.25, 1.8)) = 1
        _Scattering ("Scattering", Range(0.35, 2.5)) = 1.55
        _Anisotropy ("Scattering Anisotropy", Range(-0.2, 0.8)) = 0.25
        _Roughness ("Surface Roughness", Range(0.24, 0.9)) = 0.48
        _Ior ("Index of Refraction", Range(1.25, 1.65)) = 1.43
        [ToggleUI] _Reverse ("Swap Front and Back", Float) = 0
        [ToggleUI] _BodyOnly ("Hide Surface Highlight", Float) = 0
        [Header(Comparison)]
        [KeywordEnum(Reference, Neural, LUT)] _Mode ("Output", Float) = 0
        [NoScaleOffset] _Transport ("Core R and T", 2D) = "black" {}
        [ToggleUI] _Sweep ("UV Parameter Sweep", Float) = 0
        _Azimuth ("Sweep Azimuth (radians)", Range(0, 3.141593)) = 2.6
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #define NEURAL_VARIABLE_SHEET
    #include "ThinInputs.hlsl"
    #include "ThinForward.hlsl"
    #include "VariableTransport.hlsl"

    float4 Frag(ThinVaryings input) : SV_Target
    {
        float3 lightColor;
        NeuralMaterialInput s = ThinInputs(input, lightColor);
        bool back = _Sweep < 0.5 && dot(input.normalWS, GetWorldSpaceNormalizeViewDir(input.positionWS)) < 0;
        float3 response = VariableResponse(s, back != (_Reverse > 0.5));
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
