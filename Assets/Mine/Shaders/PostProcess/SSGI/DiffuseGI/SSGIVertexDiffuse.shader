Shader "Hidden/SSGI/VertexDiffuse"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "VertexDiffuse"
            Tags { "LightMode"="SSVGIVertexDiffuse" }
            ZTest Equal
            ZWrite Off
            Blend Off
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex VertGI
            #pragma fragment FragVertexDiffuse
            #define SSVGI_VERTEX_DRAW
            #include "Assets/Mine/Scripts/SSVGIManager/SSVGIVertexHistory.hlsl"

            float4 FragVertexDiffuse(GIVaryings input) : SV_Target
            {
                return ResolveVertexGI(input);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
