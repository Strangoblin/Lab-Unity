Shader "Hidden/SSGI/SurfacePoints"
{
    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

    #if SHADER_TARGET >= 45
    #define SSVGI_POINT_DRAW
    #include "SSVGIVertexHistory.hlsl"

    uint _SSVGIInstanceBase, _SSVGIMeshBase, _SSVGIActiveCount;
    float _SSVGIRadius;
    #include "SSVGIPointQuery.hlsl"

    struct DotVaryings
    {
        float4 positionCS : SV_POSITION;
        float2 uv : TEXCOORD0;
        float3 color : TEXCOORD1;
        float activation : TEXCOORD2;
    };

    // ════════════════════════════════════════════════════════════
    //  按 GI 点和当前实例展开像素大小的圆点，背面剔除，使用场景深度遮挡
    // ════════════════════════════════════════════════════════════
    DotVaryings VertDot(uint id : SV_VertexID)
    {
        uint slot = id / 6;
        DotVaryings o = (DotVaryings)0;
        o.positionCS = float4(2, 2, 2, 1);
        if (slot >= _SSVGIActiveCount)
            return o;
        VGITransform t = _SSVGITransforms[_SSVGIInstanceBase + slot / _SSVGIVertexCount];
        VGIVertex v = _SSVGIVertices[_SSVGIMeshBase + slot % _SSVGIVertexCount];
        float3 world = mul(t.toWorld, float4(v.positionOS.xyz, 1)).xyz;
        float3 normal = SafeNormalize(mul((float3x3)t.normalToWorld, v.normalOS.xyz));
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
        o.activation = SSVGI_Activation(slot);
        o.color = valid ? float3(0.045, 0.94, 0.84) : float3(1, 0.34, 0.018);
        if (_PointStaticInvWeight > 0)
            o.color = lerp(o.color, float3(.55, .34, 1), smoothstep(0, 1, _PointStaticGI[slot].w * _PointStaticInvWeight));
        return o;
    }

    float4 FragDot(DotVaryings input) : SV_Target
    {
        return float4(input.color, input.activation * saturate(_SSVGIRadius + 0.5 - length(input.uv)));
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
            Name "PointDiffuse"
            Tags { "LightMode"="SSVGIPointDiffuse" }
            ZTest Equal ZWrite Off
            Blend One One
            ColorMask RGBA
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
