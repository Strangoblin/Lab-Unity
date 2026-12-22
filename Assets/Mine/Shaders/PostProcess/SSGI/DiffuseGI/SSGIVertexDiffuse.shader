Shader "Hidden/SSGI/VertexDiffuse"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "ProbeDiffuse"
            Tags { "LightMode"="SSVGIProbeDiffuse" }
            ZTest Equal
            ZWrite Off
            Blend Off
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex VertProbe
            #pragma fragment FragProbeDiffuse
            #include "Assets/Mine/Scripts/SSVGIManager/SSVGIProbeHistory.hlsl"
            ENDHLSL
        }
    }
    FallBack Off
}
