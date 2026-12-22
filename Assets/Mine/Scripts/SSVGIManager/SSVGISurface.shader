Shader "SSVGI/PrototypeSurface"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.7, 0.7, 0.7, 1)
        [HDR] _EmissionColor ("Emission", Color) = (0, 0, 0, 0)
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    CBUFFER_START(UnityPerMaterial)
        half4 _BaseColor;
        half4 _EmissionColor;
    CBUFFER_END

    struct Attributes { float3 positionOS : POSITION; float3 normalOS : NORMAL; };
    struct Varyings { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; };

    Varyings Vert(Attributes input)
    {
        Varyings output;
        output.positionCS = TransformObjectToHClip(input.positionOS);
        output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        return output;
    }

    half4 BaseFrag(Varyings input) : SV_Target
    {
        float3 n = normalize(input.normalWS);
        float key = saturate(dot(n, normalize(float3(-0.48, 0.72, -0.5))));
        float rim = saturate(dot(n, normalize(float3(0.32, 0.57, 0.75))));
        float3 light = float3(0.24, 0.28, 0.34) + key * float3(0.56, 0.48, 0.39)
            + rim * float3(0.13, 0.17, 0.24);
        return half4(_BaseColor.rgb * light + _EmissionColor.rgb, 1);
    }

    half4 NormalFrag(Varyings input) : SV_Target
    {
        return half4(normalize(input.normalWS), 1);
    }

    half4 DepthFrag(Varyings input) : SV_Target { return 0; }

    #if SHADER_TARGET >= 45
    #define SSVGI_VERTEX_DRAW
    #include "SSVGIVertexHistory.hlsl"

    // ════════════════════════════════════════════════════════════
    //  小屋预览按覆盖率和显示强度叠加漫反射
    // ════════════════════════════════════════════════════════════
    float4 FragVertexGI(GIVaryings input) : SV_Target
    {
        float4 gi = ResolveVertexGI(input);
        return float4(gi.rgb * gi.a * (_SSVGIDisplay.w < 0 ? 1 : _SSVGIDisplay.w), 0);
    }
    uint _SSVGIInstanceBase, _SSVGIMeshBase;
    float _SSVGIRadius;
    #include "SSVGIPointQuery.hlsl"

    struct DotVaryings
    {
        float4 positionCS : SV_POSITION;
        float2 uv : TEXCOORD0;
        float3 color : TEXCOORD1;
    };

    // ════════════════════════════════════════════════════════════
    //  按真实顶点和当前实例展开像素大小的圆点，背面剔除，使用场景深度遮挡
    // ════════════════════════════════════════════════════════════
    DotVaryings VertDot(uint id : SV_VertexID)
    {
        uint slot = id / 6;
        VGITransform t = _SSVGITransforms[_SSVGIInstanceBase + slot / _SSVGIVertexCount];
        VGIVertex v = _SSVGIVertices[_SSVGIMeshBase + slot % _SSVGIVertexCount];
        float3 world = mul(t.toWorld, float4(v.positionOS.xyz, 1)).xyz;
        float3 normal = SafeNormalize(mul((float3x3)t.normalToWorld, v.normalOS.xyz));
        DotVaryings o = (DotVaryings)0;
        o.positionCS = float4(2, 2, 2, 1);
        if (dot(GetWorldSpaceNormalizeViewDir(world), normal) <= 0.035)
            return o;

        const float2 corners[6] = { float2(-1,-1), float2(1,-1), float2(1,1),
                                    float2(-1,-1), float2(1,1), float2(-1,1) };
        o.uv = corners[id % 6] * (_SSVGIRadius + 0.5);
        float3 view = TransformWorldToView(world);
        float4 clip = TransformWViewToHClip(view);
        if (clip.w <= 0)
            return o;
        float pixel = 2 * clip.w / (abs(UNITY_MATRIX_P._m11) * _ScaledScreenParams.y);
        view.z += min(0.04, pixel * _SSVGIRadius);
        o.positionCS = TransformWViewToHClip(view);
        o.positionCS.xy = (clip.xy / clip.w + o.uv * 2 / _ScaledScreenParams.xy) * o.positionCS.w;
        VertexHistory h = _SSVGIHistory[_SSVGIHistoryBase + slot];
        bool valid = h.count > 0 && _SSVGIDisplay.x - h.lastTime < _SSVGIDisplay.y + _SSVGIDisplay.z;
        o.color = valid ? float3(0.045, 0.94, 0.84) : float3(1, 0.34, 0.018);
        return o;
    }

    float4 FragDot(DotVaryings input) : SV_Target
    {
        return float4(input.color, saturate(_SSVGIRadius + 0.5 - length(input.uv)));
    }
    #endif

    float4 VertDim(uint id : SV_VertexID) : SV_POSITION { return GetFullScreenTriangleVertexPosition(id); }
    float4 FragDim() : SV_Target { return float4(0.002, 0.004, 0.009, 0.88); }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Name "Base"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment BaseFrag
            ENDHLSL
        }
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormals" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment NormalFrag
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ColorMask 0
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment DepthFrag
            ENDHLSL
        }
        Pass
        {
            Name "VertexGI"
            Tags { "LightMode"="SSVGIVertexGI" }
            ZTest Equal
            ZWrite Off
            Blend One One
            ColorMask RGB
            HLSLPROGRAM
            #pragma target 4.5
            #pragma multi_compile_instancing
            #pragma vertex VertGI
            #pragma fragment FragVertexGI
            ENDHLSL
        }
        Pass
        {
            Name "PointGI"
            Tags { "LightMode"="SSVGIPointGI" }
            ZTest Equal ZWrite Off
            Blend One One
            ColorMask RGB
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex VertPoint
            #pragma fragment FragPoint
            ENDHLSL
        }
        Pass
        {
            Name "DimScene"
            Tags { "LightMode"="SSVGIDim" }
            ZTest Always ZWrite Off Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex VertDim
            #pragma fragment FragDim
            ENDHLSL
        }
        Pass
        {
            Name "VertexDistribution"
            Tags { "LightMode"="SSVGIDots" }
            ZTest LEqual ZWrite Off Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex VertDot
            #pragma fragment FragDot
            ENDHLSL
        }
    }
    FallBack Off
}
