Shader "Lab/Neural Material/Single Slab L3"
{
    Properties
    {
        [Header(Single Layer)]
        _AlbedoRGB ("Scattering Albedo (linear RGB)", Vector) = (0.42, 0.93, 0.68, 0)
        _OpticalDepth ("Normal Optical Depth", Range(0.125,4)) = 1.9
        [Header(Style)]
        _ToonSharpnessFront ("Front Compression", Range(0,0.98)) = 0
        _ToonSharpnessBack ("Back Compression", Range(0,0.98)) = 0
        _Roughness ("Surface Roughness", Range(0.1,1)) = 0.36
        _SpecularWeight ("Surface Highlight", Range(0,1)) = 0
        [Header(Validation)]
        [ToggleUI] _Sweep ("UV Parameter Sweep", Float) = 0
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PackNormalsTexture.hlsl"
    #include "SlabTransport.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float4 _AlbedoRGB;
        float _OpticalDepth;
        float _ToonSharpnessFront;
        float _ToonSharpnessBack;
        float _Roughness;
        float _SpecularWeight;
        float _Sweep;
    CBUFFER_END

    struct SlabAttributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float2 uv : TEXCOORD0;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct SlabVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        float2 uv : TEXCOORD2;
        float fog : TEXCOORD3;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  Vert — share real mesh positions across camera passes.
    // ════════════════════════════════════════════════════════════
    SlabVaryings Vert(SlabAttributes input)
    {
        SlabVaryings o = (SlabVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
        o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        o.positionCS = TransformWorldToHClip(o.positionWS);
        o.normalWS = TransformObjectToWorldNormal(input.normalOS);
        o.uv = input.uv;
        o.fog = ComputeFogFactor(o.positionCS.z);
        return o;
    }

    // ════════════════════════════════════════════════════════════
    //  SlabDiffuse — style affects only the incident cosine of the body.
    // ════════════════════════════════════════════════════════════
    float3 SlabDiffuse(float nl, float nv)
    {
        float styled = SlabStyleCosine(nl, _ToonSharpnessFront, _ToonSharpnessBack);
        return SlabBody(styled, nv, _OpticalDepth, _AlbedoRGB.rgb);
    }

    // ════════════════════════════════════════════════════════════
    //  Frag — direct main light with an independent dielectric highlight.
    // ════════════════════════════════════════════════════════════
    float4 Frag(SlabVaryings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        if (_Sweep > 0.5)
            return float4(SlabDiffuse(2.0*input.uv.x-1.0, input.uv.y), 1.0);

        float3 v = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float3 n = normalize(input.normalWS);
        n = dot(n,v) < 0.0 ? -n : n;
        Light sun = GetMainLight(TransformWorldToShadowCoord(input.positionWS, false), true, false);
        float nl = clamp(dot(n, sun.direction), -1.0, 1.0);
        float3 response = SlabDiffuse(nl, saturate(dot(n,v)));
        if (_SpecularWeight > 0.0 && nl > 0.0)
        {
            BRDFData brdf = InitializeBRDFData(0.0h, 0.0h, 0.0h, 1.0h-_Roughness, 1.0h, false, false);
            response += _SpecularWeight*nl*brdf.specular*DirectBRDFSpecular(brdf, n, sun.direction, v);
        }
        float3 color = response * sun.color * sun.distanceAttenuation * sun.shadowAttenuation;
        return float4(MixFog(color, input.fog), 1.0);
    }

    // ════════════════════════════════════════════════════════════
    //  FragNormals — unstyled camera normals and optional SSGI smoothness.
    // ════════════════════════════════════════════════════════════
    half4 FragNormals(SlabVaryings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float3 v = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float3 n = normalize(input.normalWS);
        half smoothness = 0;
        #if defined(_WRITE_SMOOTHNESS)
            smoothness = _SpecularWeight > 0.0 ? 1.0h-_Roughness : 0.0h;
        #endif
        return half4(PackNormalWSToTexture(dot(n,v) < 0.0 ? -n : n), smoothness);
    }

    // ════════════════════════════════════════════════════════════
    //  FragDepth — emit device depth.
    // ════════════════════════════════════════════════════════════
    float FragDepth(SlabVaryings input) : SV_Target
    {
        return input.positionCS.z;
    }
    #include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" "RenderType"="Opaque" }
        Cull Off
        ZTest LEqual
        ZWrite On

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment FragDepth
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormalsOnly" }
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment FragNormals
            #pragma multi_compile_instancing
            #pragma multi_compile _ _WRITE_SMOOTHNESS
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ColorMask 0
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            ENDHLSL
        }
    }
}
