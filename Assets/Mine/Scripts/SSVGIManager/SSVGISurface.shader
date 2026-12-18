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
            #pragma vertex VertGI
            #pragma fragment FragGI
            #include "SSVGIVertexHistory.hlsl"

            float4 FragGI(GIVaryings input) : SV_Target
            {
                float weight = input.color.w;
                float3 mean = input.color.rgb / max(weight, 0.00001);
                return float4(mean * smoothstep(0, 0.5, weight) * (_SSVGIDisplay.w < 0 ? 1 : _SSVGIDisplay.w), 0);
            }
            ENDHLSL
        }
        Pass
        {
            Name "ProbeGI"
            Tags { "LightMode"="SSVGIProbeGI" }
            ZTest Equal
            ZWrite Off
            Blend One One
            ColorMask RGB
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex VertProbe
            #pragma fragment FragProbeGI
            #include "SSVGIProbeHistory.hlsl"
            ENDHLSL
        }
        Pass
        {
            Name "StaticOwner"
            Tags { "LightMode"="SSVGIStaticOwner" }
            ZTest Equal
            ZWrite Off
            Blend Off
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex VertStaticOwner
            #pragma fragment FragStaticOwner
            #include "Assets/Mine/Scripts/SSVGIManager/StaticResolve.hlsl"
            ENDHLSL
        }
        Pass
        {
            Name "StaticResolve"
            Tags { "LightMode"="SSVGIStaticResolve" }
            ZTest Always
            ZWrite Off
            Cull Off
            Blend One One
            ColorMask RGB
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex VertStaticResolve
            #pragma fragment FragStaticGI
            #include "Assets/Mine/Scripts/SSVGIManager/StaticResolve.hlsl"
            ENDHLSL
        }
    }
    FallBack Off
}
