Shader "Hidden/SSGI/VertexDiffuse"
{
    HLSLINCLUDE
    #define SSVGI_VERTEX_DRAW
    #include "Assets/Mine/Scripts/SSVGIManager/SSVGIVertexHistory.hlsl"

    // ════════════════════════════════════════════════════════════
    //  正式合成输出归一化漫反射和有效覆盖率
    // ════════════════════════════════════════════════════════════
    float4 FragVertexDiffuse(GIVaryings input) : SV_Target
    {
        return ResolveVertexGI(input);
    }
    ENDHLSL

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
            #pragma multi_compile_instancing
            #pragma vertex VertGI
            #pragma fragment FragVertexDiffuse
            ENDHLSL
        }
    }
    FallBack Off
}
