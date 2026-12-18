Shader "Hidden/SSGI/VertexDiffuse"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "VertexDiffuse"
            ZTest Equal
            ZWrite Off
            Blend Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex VertGI
            #pragma fragment FragVertexDiffuse
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Assets/Mine/Scripts/SSVGIManager/SSVGIVertexHistory.hlsl"

            float4 FragVertexDiffuse(GIVaryings input) : SV_Target
            {
                float weight = input.color.w;
                float3 radiance = input.color.rgb / max(weight, 0.00001);
                return float4(radiance, smoothstep(0, 0.5, weight));
            }
            ENDHLSL
        }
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
