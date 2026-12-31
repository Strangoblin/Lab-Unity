Shader "Lab/Neural Material/Shared Lobes L4"
{
    Properties
    {
        [Header(Shared Decoder)]
        [Enum(Slab,0,GGX,1,Brushed,2,Sheen,3,SingleCodeMix,4,Splice,5,Custom,6)]
        _Preset ("Response", Float) = 5
        _Code ("Custom Code", Vector) = (0.735157,-0.004662,0.284808,0.151101)
        _BodyFraction ("Splice Body Fraction", Range(0,1)) = 0.55
        _Tint ("Tint", Color) = (1,1,1,1)
        [Header(Independent Controls)]
        _Gain ("Body / Peak / Sheen", Vector) = (1,1,1,0)
        _PeakWidth ("Peak Width", Range(0.3,2.5)) = 1
        [ToggleUI] _NormalizePeak ("Compensate Peak Width (L5)", Float) = 0
        _PeakRotation ("Tangent Rotation (degrees)", Range(-90,90)) = 0
        _SheenPower ("Sheen Exponent Scale", Range(0.2,3)) = 1
        _BodyTilt ("Body Normal Slope (T / B)", Vector) = (0,0,0,0)
        _FrontSharpness ("Body Front Compression", Range(0,0.98)) = 0
        _BackSharpness ("Body Back Compression", Range(0,0.98)) = 0
        _Smoothness ("SSGI Smoothness", Range(0,1)) = 0
        [Header(Environment L4_5)]
        [Toggle(_LOBE_ENVIRONMENT)] _Environment ("Environment", Float) = 0
        [Enum(Lab.Neural.NeuralSkySource)] _Sky ("Source", Float) = 0
        [Enum(Auto,0,One,1,Three,3)] _PeakSamples ("Peak Samples", Float) = 0
        _DirectWeight ("Direct", Range(0,2)) = 1
        _SkyWeight ("Environment Intensity", Range(0,2)) = 1
        [Header(Classified HDR L4_6)]
        [NoScaleOffset] _LightTable ("Baked Light Table", 2D) = "black" {}
        [IntRange] _SkyIndex ("Panorama Index", Range(0,8)) = 0
        [Enum(FullSH,0,Centers,1,Adaptive,2,Four,3,LightBudget,4,JointBudget,5)] _Integrator ("Integrator", Float) = 2
        [ToggleUI] _DetailSH ("Use Background SH 3-4", Float) = 0
        [ToggleUI] _BodySH ("Use Body Response for SH", Float) = 0
        [Header(Preset Moments L5)]
        [Toggle(_LOBE_MOMENTS)] _UseMoments ("Use Cached Preset Moments", Float) = 0
        [NoScaleOffset] _MomentTable ("Preset Moment Table", 2D) = "black" {}
        [Header(Validation)]
        [ToggleUI] _Sweep ("UV Lobe Sweep", Float) = 0
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #if defined(_LOBE_ENVIRONMENT)
        #define _SCREENSPACEREFLECTIONS_OFF 1
    #endif
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PackNormalsTexture.hlsl"
    #include "LobeTransport.hlsl"
    #include "L4Codes.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float4 _Code, _Tint, _Gain, _BodyTilt;
        float _Preset, _BodyFraction, _PeakWidth, _PeakRotation;
        float _SheenPower, _FrontSharpness, _BackSharpness, _Smoothness, _Sweep;
        float _Environment, _Sky, _PeakSamples, _DirectWeight, _SkyWeight;
        float4 _LightTable_TexelSize;
        float _SkyIndex, _Integrator, _BodySH, _DetailSH;
        float4 _MomentTable_TexelSize;
        float _UseMoments, _NormalizePeak;
    CBUFFER_END

    struct LobeAttributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float4 tangentOS : TANGENT;
        float2 uv : TEXCOORD0;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct LobeVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        float4 tangentWS : TEXCOORD2;
        float2 uv : TEXCOORD3;
        float fog : TEXCOORD4;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  Vert — the brushed response follows the mesh tangent.
    // ════════════════════════════════════════════════════════════
    LobeVaryings Vert(LobeAttributes input)
    {
        LobeVaryings o = (LobeVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
        o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        o.positionCS = TransformWorldToHClip(o.positionWS);
        o.normalWS = TransformObjectToWorldNormal(input.normalOS);
        o.tangentWS = float4(TransformObjectToWorldDir(input.tangentOS.xyz, false),
                             input.tangentOS.w * GetOddNegativeScale());
        o.uv = input.uv;
        o.fog = ComputeFogFactor(o.positionCS.z);
        return o;
    }

    // ════════════════════════════════════════════════════════════
    //  DecodeMaterial — view cosine is always measured in the mesh frame.
    // ════════════════════════════════════════════════════════════
    LobeParams DecodeMaterial(float nv)
    {
        int choice = (int)_Preset;
        float4 code = choice == 6 ? _Code : L4Preset(choice == 5 ? 2 : choice);
        LobeParams p = DecodeLobes(code, nv);
        UNITY_BRANCH if (choice == 5)
        {
            LobeParams body = DecodeLobes(L4Preset(0), nv);
            p.front = body.front * sqrt(saturate(_BodyFraction));
            p.back = body.back * sqrt(saturate(_BodyFraction));
            p.gain *= 1.0-saturate(_BodyFraction);
        }
        return p;
    }

    // ════════════════════════════════════════════════════════════
    //  PrepareLobes — edit a copy after decoding, before either integrator.
    // ════════════════════════════════════════════════════════════
    LobeParams PrepareLobes(float nv)
    {
        LobeParams p = DecodeMaterial(nv);
        float width = max(.3, _PeakWidth);
        p.shape.xy /= width;
        // Preserve the GGX distribution prefactor for a two-axis slope dilation.
        if (_NormalizePeak > .5) p.gain.x /= width*width;
        p.shape.w *= max(.2, _SheenPower);
        return p;
    }

    // ════════════════════════════════════════════════════════════
    //  BodyAxisTS — an optional shading normal reserved for body response.
    //  Geometric V, TBN, visibility, depth and shadow passes stay unchanged.
    // ════════════════════════════════════════════════════════════
    float3 BodyAxisTS()
    {
        return normalize(float3(_BodyTilt.xy,1));
    }

    // ════════════════════════════════════════════════════════════
    //  LobeResponse — compress toward each light without replacing N or L.
    // ════════════════════════════════════════════════════════════
    float3 LobeResponse(LobeParams p, float3 l, float3 v)
    {
        float s, c;
        sincos(radians(_PeakRotation), s, c);
        float mu = dot(BodyAxisTS(),l);
        float styled = SlabStyleCosine(mu,_FrontSharpness,_BackSharpness);
        return max(0.0, _Gain.xyz)*EvaluateLobes(p,l,v,styled,float2(c,s));
    }

    // ════════════════════════════════════════════════════════════
    //  LobeLight — one inexpensive directional evaluation per light.
    // ════════════════════════════════════════════════════════════
    float3 LobeLight(LobeParams p, Light lamp, float3x3 frame, float3 v)
    {
        float3 l = mul(frame, SafeNormalize((float3)lamp.direction));
        float3 parts = LobeResponse(p,l,v);
        return (parts.x+parts.y+parts.z)*lamp.color*lamp.distanceAttenuation*lamp.shadowAttenuation;
    }

    // ════════════════════════════════════════════════════════════
    //  LobeSweep — return each lobe in a separate channel for verification.
    // ════════════════════════════════════════════════════════════
    float3 LobeSweep(float2 uv)
    {
        float u = 2*uv.x-1;
        float nv = .06+.94*uv.y;
        float3 v = float3(float2(cos(.35),sin(.35))*sqrt(saturate(1-nv*nv)),nv);
        float3 l = float3(float2(-1,0)*sqrt(saturate(1-u*u)),u);
        return LobeResponse(PrepareLobes(nv),l,v);
    }

    #if defined(_LOBE_ENVIRONMENT)
        #include "LobeEnvironment.hlsl"
    #endif

    // ════════════════════════════════════════════════════════════
    //  Frag — one shared view-dependent parameter set for Forward and Forward+.
    // ════════════════════════════════════════════════════════════
    float4 Frag(LobeVaryings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        #if defined(_LOBE_ENVIRONMENT)
            if (_Sweep > 1.5) return float4(EnvironmentSweep(input.uv),1);
        #endif
        if (_Sweep > .5) return float4(LobeSweep(input.uv),1);
        float3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float3 n = normalize(input.normalWS);
        n = dot(n,view) < 0 ? -n : n;
        float3 t = input.tangentWS.xyz - n*dot(n,input.tangentWS.xyz);
        if (dot(t,t) < 1e-8)
            t = cross(abs(n.y) < .99 ? float3(0,1,0) : float3(1,0,0), n);
        t = normalize(t);
        float3 b = cross(n,t)*(input.tangentWS.w < 0 ? -1 : 1);
        float3x3 frame = float3x3(t,b,n);
        float3 v = mul(frame,view);
        v.z = clamp(v.z,.06,1);
        v.xy *= sqrt(saturate(1-v.z*v.z)/max(dot(v.xy,v.xy),1e-10));
        LobeParams p = PrepareLobes(v.z);
        Light key = GetMainLight(TransformWorldToShadowCoord(input.positionWS,false),true,false);
        float3 color = LobeLight(p,key,frame,v);
        #if defined(_ADDITIONAL_LIGHTS)
            InputData inputData = (InputData)0;
            inputData.positionWS = input.positionWS;
            inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
            half4 mask = half4(1,1,1,1);
            #if USE_CLUSTER_LIGHT_LOOP
                UNITY_LOOP for (uint lightIndex=0; lightIndex<min(URP_FP_DIRECTIONAL_LIGHTS_COUNT,MAX_VISIBLE_LIGHTS); ++lightIndex)
                {
                    CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
                    Light lamp = GetAdditionalLight(lightIndex,input.positionWS,mask,true);
                    color += LobeLight(p,lamp,frame,v);
                }
            #endif
            uint count = GetAdditionalLightsCount();
            LIGHT_LOOP_BEGIN(count)
                Light lamp = GetAdditionalLight(lightIndex,input.positionWS,mask,true);
                color += LobeLight(p,lamp,frame,v);
            LIGHT_LOOP_END
        #endif
        #if defined(_LOBE_ENVIRONMENT)
            color = color*_DirectWeight + _SkyWeight*LobeEnvironment(p,frame,v,input.positionWS,
                GetNormalizedScreenSpaceUV(input.positionCS));
        #endif
        return float4(MixFog(color*_Tint.rgb,input.fog),1);
    }

    // ════════════════════════════════════════════════════════════
    //  FragNormals — unstyled camera normals and optional SSGI smoothness.
    // ════════════════════════════════════════════════════════════
    half4 FragNormals(LobeVaryings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float3 v = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float3 n = normalize(input.normalWS);
        half smoothness = 0;
        #if defined(_WRITE_SMOOTHNESS)
            smoothness = _Smoothness;
        #endif
        return half4(PackNormalWSToTexture(dot(n,v) < 0.0 ? -n : n), smoothness);
    }

    // ════════════════════════════════════════════════════════════
    //  FragDepth — emit device depth.
    // ════════════════════════════════════════════════════════════
    float FragDepth(LobeVaryings input) : SV_Target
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
            #pragma shader_feature_local_fragment _LOBE_ENVIRONMENT
            #pragma shader_feature_local_fragment _LOBE_MOMENTS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fog
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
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
