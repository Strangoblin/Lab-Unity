Shader "Hidden/SSGI/VertexDiffuse"
{
    HLSLINCLUDE
    #define SSVGI_VERTEX_DRAW
    #include "Assets/Mine/Scripts/SSVGIManager/SSVGIVertexHistory.hlsl"

    // ════════════════════════════════════════════════════════════
    //  原网格与烘焙点均输出预乘漫反射和有效覆盖率
    // ════════════════════════════════════════════════════════════
    float4 FragVertexDiffuse(GIVaryings input) : SV_Target
    {
        return input.color;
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

        UsePass "Hidden/SSGI/SurfacePoints/POINTDIFFUSE"
        UsePass "Hidden/SSGI/SurfacePoints/POINTGI"
        UsePass "Hidden/SSGI/SurfacePoints/DIMSCENE"
        UsePass "Hidden/SSGI/SurfacePoints/VERTEXDISTRIBUTION"
    }
    FallBack Off
}
