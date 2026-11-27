// ════════════════════════════════════════════════════════════
//  Plant — TBN 旋转与 UV 屏幕拉伸对照
// ════════════════════════════════════════════════════════════
Shader "Render/Plant"
{
    Properties
    {
        [MainColor] _BaseColor ("Quad Color", Color) = (0.23, 0.52, 0.12, 1)
        [Enum(UV Screen Stretch, 0, TBN Rotation, 1)] _BillboardMode ("Billboard Mode", Float) = 1
        _BillboardSize ("UV Stretch Radius", Range(0, 0.5)) = 0.16
        [Enum(Quad Edges, 0, Half Lambert, 1)] _DisplayMode ("Display Mode", Float) = 1
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RealtimeLights.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
    #include "Assets/Mine/Special/HLSL/TBN.hlsl"

    CBUFFER_START(UnityPerMaterial)
        half4 _BaseColor;
        float _BillboardMode;
        float _BillboardSize;
        float _DisplayMode;
    CBUFFER_END

    struct Attributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float2 uv : TEXCOORD0;
        float3 quadCenterOS : TEXCOORD1;
        float3 quadNormalOS : TEXCOORD2;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct Varyings
    {
        float4 positionCS : SV_POSITION;
        float2 uv : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  PlantTBNOffsetWS — 在两套正交基之间旋转原始角点偏移
    // ════════════════════════════════════════════════════════════
    float3 PlantTBNOffsetWS(float3 cornerWS, float3 normalOS, float3 sourceNormalWS, float3 facingWS)
    {
        float3 sourceTangentOS;
        float3 sourceBitangentOS;
        TBN(normalOS, sourceTangentOS, sourceBitangentOS);
        float3 sourceTangentWS = TransformObjectToWorldDir(sourceTangentOS);
        float3 sourceBitangentWS = cross(sourceNormalWS, sourceTangentWS);

        float3 cameraUpWS = TransformViewToWorldDir(float3(0, 1, 0));
        float3 facingTangentWS = cross(cameraUpWS, facingWS);
        float3 facingBitangentWS;
        float tangentLengthSq = dot(facingTangentWS, facingTangentWS);
        if (tangentLengthSq > 1e-8)
        {
            facingTangentWS *= rsqrt(tangentLengthSq);
            facingBitangentWS = cross(facingWS, facingTangentWS);
        }
        else
        {
            TBN(facingWS, facingTangentWS, facingBitangentWS);
        }

        return facingTangentWS * dot(cornerWS, sourceTangentWS)
             + facingBitangentWS * dot(cornerWS, sourceBitangentWS)
             + facingWS * dot(cornerWS, sourceNormalWS);
    }

    // ════════════════════════════════════════════════════════════
    //  PlantScreenStretchOffsetWS — 原 UV 拉伸偏移，按最小对象轴缩放
    // ════════════════════════════════════════════════════════════
    float3 PlantScreenStretchOffsetWS(float2 uv)
    {
        float2 corner = uv * 2.0 - 1.0;
        float3 cameraOffset = mul(float3(corner, 0), (float3x3)UNITY_MATRIX_V);
        cameraOffset *= rsqrt(max(dot(cameraOffset, cameraOffset), 1e-8));
        float scaleX = length(TransformObjectToWorldDir(float3(1, 0, 0), false));
        float scaleY = length(TransformObjectToWorldDir(float3(0, 1, 0), false));
        float scaleZ = length(TransformObjectToWorldDir(float3(0, 0, 1), false));
        return cameraOffset * clamp(_BillboardSize, 0, 0.5) * min(scaleX, min(scaleY, scaleZ));
    }

    // ════════════════════════════════════════════════════════════
    //  Vert — 用面法线旋转 quad，平滑光照保留资产法线
    // ════════════════════════════════════════════════════════════
    Varyings Vert(Attributes input)
    {
        Varyings output = (Varyings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

        float3 positionWS;
        float3 quadNormalOS = dot(input.quadNormalOS, input.quadNormalOS) > 1e-8
            ? input.quadNormalOS : input.normalOS;
        float3 geometryNormalWS = TransformObjectToWorldNormal(quadNormalOS);
        if (_BillboardMode < 0.5)
        {
            positionWS = TransformObjectToWorld(input.positionOS.xyz) + PlantScreenStretchOffsetWS(input.uv);
        }
        else
        {
            float3 centerWS = TransformObjectToWorld(input.quadCenterOS);
            float3 cornerWS = TransformObjectToWorldDir(input.positionOS.xyz - input.quadCenterOS, false);
            float3 toCameraWS = GetWorldSpaceViewDir(centerWS);
            float distanceSq = dot(toCameraWS, toCameraWS);
            float3 facingWS = distanceSq > 1e-8 ? toCameraWS * rsqrt(distanceSq) : geometryNormalWS;
            positionWS = centerWS + PlantTBNOffsetWS(cornerWS, quadNormalOS, geometryNormalWS, facingWS);
            geometryNormalWS = facingWS;
        }

        output.positionCS = TransformWorldToHClip(positionWS);
        output.uv = input.uv;
        output.normalWS = _DisplayMode > 0.5
            ? TransformObjectToWorldNormal(input.normalOS, false) : geometryNormalWS;
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag — 显示 UV 边线或用资产平滑法线计算半兰伯特
    // ════════════════════════════════════════════════════════════
    half4 Frag(Varyings input) : SV_Target
    {
        if (_DisplayMode > 0.5)
        {
            Light light = GetMainLight();
            float3 normalWS = NormalizeNormalPerPixel(input.normalWS);
            half diffuse = saturate(dot(normalWS, light.direction) * 0.5 + 0.5);
            return half4(_BaseColor.rgb * light.color * diffuse * light.distanceAttenuation, 1);
        }

        float2 uvEdge = min(input.uv, 1.0 - input.uv);
        float edge = min(uvEdge.x, uvEdge.y);
        half fill = smoothstep(0.02, 0.02 + max(fwidth(edge), 1e-4), edge);
        return half4(_BaseColor.rgb * lerp(0.25, 1.0, fill), 1);
    }

    // ════════════════════════════════════════════════════════════
    //  FragDepth — 记录变形后 quad 的深度
    // ════════════════════════════════════════════════════════════
    half4 FragDepth(Varyings input) : SV_Target
    {
        return 0;
    }

    // ════════════════════════════════════════════════════════════
    //  FragNormals — 输出当前显示模式使用的世界空间法线
    // ════════════════════════════════════════════════════════════
    half4 FragNormals(Varyings input) : SV_Target
    {
        float3 normalWS = NormalizeNormalPerPixel(input.normalWS);
        #if defined(_GBUFFER_NORMALS_OCT)
            float2 octNormal = PackNormalOctQuadEncode(normalWS);
            return half4(PackFloat2To888(saturate(octNormal * 0.5 + 0.5)), 0);
        #else
            return half4(normalWS, 0);
        #endif
    }
    ENDHLSL

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
            "DisableBatching" = "True"
        }
        Cull Off
        ZWrite On
        ZTest LEqual

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment FragDepth
            #pragma multi_compile_instancing
            ENDHLSL
        }
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormalsOnly" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment FragNormals
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            ENDHLSL
        }
    }
    Fallback Off
}
