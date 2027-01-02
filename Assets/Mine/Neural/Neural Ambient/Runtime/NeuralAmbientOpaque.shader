Shader "Lab/Neural Ambient/Opaque L6 Ambient"
{
    Properties
    {
        [Header(Opaque L6 Material)]
        [Enum(Slab,0,GGX,1,Brushed,2,Sheen,3,SingleCodeMix,4,Splice,5,Custom,6)]
        _Preset ("Response", Float) = 5
        _Code ("Custom Code", Vector) = (0,0,0,0)
        _BodyFraction ("Splice Body Fraction", Range(0,1)) = 0.55
        _Tint ("Tint", Color) = (1,1,1,1)
        _SpecularF0 ("Specular F0", Range(0.02,1)) = 0.45
        _Gain ("Body / Peak / Sheen", Vector) = (1,1,1,0)
        _PeakWidth ("Peak Width", Range(0.3,2.5)) = 1
        _PeakRotation ("Tangent Rotation (degrees)", Range(-90,90)) = 0
        _SheenPower ("Sheen Exponent Scale", Range(0.2,3)) = 1
        _BodyTilt ("Body Normal Slope (T / B)", Vector) = (0,0,0,0)
        _FrontSharpness ("Body Front Compression", Range(0,0.98)) = 0
        _BackSharpness ("Body Back Compression", Range(0,0.98)) = 0
        _Smoothness ("SSGI Smoothness", Range(0,1)) = 0

        [Header(Neural Ambient Backend)]
        [Enum(GlobalSky,0,AnalyticSSGI_A0,1,Spatial24_A1,2,Hybrid24_A1,3,URPProbe,4)]
        _AmbientMode ("Ambient Mode", Float) = 3
        _DirectWeight ("Direct Weight", Range(0,2)) = 1
        _AmbientWeight ("Ambient Weight", Range(0,2)) = 1

        [Header(SSGI Input Hook)]
        [ToggleUI] _UseSSGITextures ("Read Global SSGI Textures", Float) = 0
        _TestSSGIAO ("Fallback/Test SSGI AO", Range(0,1)) = 1
        _TestSSGIDiffuse ("Fallback/Test SSGI Diffuse RGB", Vector) = (0,0,0,0)
        _TestSSGIConf ("Fallback/Test SSGI Confidence", Range(0,1)) = 0

        [Header(Validation)]
        [ToggleUI] _Sweep ("UV Ambient Parity Sweep", Float) = 0
        _SweepRoughness ("Sweep Roughness", Range(0.04,1)) = 0.45
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PackNormalsTexture.hlsl"
    #include "../../Neural Opaque/Runtime/L6Transport.hlsl"
    #include "NeuralAmbient.hlsl"

    TEXTURE2D_X(_SSGIAOTexture);
    TEXTURE2D_X(_SSGIDiffuseTexture);

    CBUFFER_START(UnityPerMaterial)
        float4 _Code, _Tint, _Gain, _BodyTilt;
        float _Preset, _BodyFraction, _SpecularF0, _PeakWidth, _PeakRotation;
        float _SheenPower, _FrontSharpness, _BackSharpness, _Smoothness;
        float _AmbientMode, _DirectWeight, _AmbientWeight;
        float _UseSSGITextures, _TestSSGIAO, _TestSSGIConf;
        float4 _TestSSGIDiffuse;
        float _Sweep, _SweepRoughness;
    CBUFFER_END

    struct Attr
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float4 tangentOS : TANGENT;
        float2 uv : TEXCOORD0;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct Vary
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        float4 tangentWS : TEXCOORD2;
        float2 uv : TEXCOORD3;
        float fog : TEXCOORD4;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    Vary Vert(Attr input)
    {
        Vary o = (Vary)0;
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

    LobeParamsL6 PrepareOpaqueL6()
    {
        int choice = (int)_Preset;
        LobeParamsL6 p;
        UNITY_BRANCH if (choice == 6) p = DecodeLobesL6(_Code);
        else if (choice == 5)
        {
            p = DecodePresetL6(2);
            LobeParamsL6 body = DecodePresetL6(0);
            float bf = sqrt(saturate(_BodyFraction));
            p.frontDiag = body.frontDiag * bf;
            p.frontOff = body.frontOff * bf;
            p.backDiag = body.backDiag * bf;
            p.backOff = body.backOff * bf;
            p.gain *= (1.0 - saturate(_BodyFraction));
        }
        else p = DecodePresetL6(clamp(choice, 0, 4));

        float width = max(0.3, _PeakWidth);
        p.shape.xy /= width;
        p.shape.z *= max(0.2, _SheenPower);
        return p;
    }

    float3 EvalDirectL6(LobeParamsL6 p, Light lamp, float3x3 frame, float3 v)
    {
        float3 l = mul(frame, SafeNormalize((float3)lamp.direction));
        float s, c;
        sincos(radians(_PeakRotation), s, c);
        float mu = dot(normalize(float3(_BodyTilt.xy, 1.0)), l);
        float styled = SlabStyleCosine(mu, _FrontSharpness, _BackSharpness);
        float3 parts = max(0.0, _Gain.xyz) * EvaluateLobesL6(p, l, v, styled, float2(c, s), _SpecularF0);
        return (parts.x + parts.y + parts.z) * lamp.color * lamp.distanceAttenuation * lamp.shadowAttenuation;
    }

    // Analytic 4-point hemisphere energy of L6 symmetric Bernstein body for ambient weighting
    float BodyHemisphereEnergy(float3 diag, float3 off, float nv, float sharpness)
    {
        float tv = sqrt(saturate(nv));
        float3 bv = float3((1.0 - tv) * (1.0 - tv), 2.0 * tv * (1.0 - tv), tv * tv);
        float3 row = float3(
            diag.x * bv.x + off.x * bv.y + off.y * bv.z,
            off.x * bv.x + diag.y * bv.y + off.z * bv.z,
            off.y * bv.x + off.z * bv.y + diag.z * bv.z);
        float4 u = float4(0.06943184, 0.33000948, 0.66999052, 0.93056816);
        float k = 1.0 - clamp(sharpness, 0.0, 0.98);
        float4 a = u * rsqrt(u * u + k * k * (1.0 - u * u));
        float4 t = sqrt(a);
        float4 f = row.x * (1.0 - t) * (1.0 - t) + 2.0 * row.y * t * (1.0 - t) + row.z * t * t;
        float4 w = float4(0.34785485, 0.65214515, 0.65214515, 0.34785485);
        return dot(w, f * f * a / max(1e-4, a + nv));
    }

    // Lightweight analytic directional reflectance approximation for GGX peak & sheen under Neural Ambient
    float2 SpecSheenAmbientEnergy(LobeParamsL6 p, float nv, float f0)
    {
        float rMean = sqrt(clamp(rsqrt(max(p.shape.x * p.shape.y, 1e-4)), 0.04, 1.0));
        float oneMinusNV = 1.0 - saturate(nv);
        float fresnel = f0 + (1.0 - f0) * pow(oneMinusNV, 4.0) * (1.0 - 0.55 * rMean);
        float peakE = p.gain.x * fresnel * (1.0 - 0.28 * rMean * (1.0 - 0.5 * nv));
        float sheenE = p.gain.y * f0 * (0.28 + 0.42 * pow(oneMinusNV, 1.5)) / (1.0 + 0.35 * p.shape.z);
        return float2(peakE, sheenE);
    }

    float3 EvalAmbientOpaque(LobeParamsL6 p, float3x3 frame, float3 posWS, float3 vWS, float3 vTS, float2 screenUV)
    {
        float3 nWS = frame[2];
        float nv = saturate(vTS.z);
        float3 bodyAxisWS = normalize(mul(normalize(float3(_BodyTilt.xy, 1.0)), frame));
        float eFront = BodyHemisphereEnergy(p.frontDiag, p.frontOff, nv, _FrontSharpness);
        float eBack = BodyHemisphereEnergy(p.backDiag, p.backOff, nv, _BackSharpness);
        float2 eSpecSheen = SpecSheenAmbientEnergy(p, nv, _SpecularF0);

        // Rotate tangent axes for anisotropic reflection query
        float sRot, cRot;
        sincos(radians(_PeakRotation), sRot, cRot);
        float3 tRot = cRot * frame[0] + sRot * frame[1];
        float3 bRot = cRot * frame[1] - sRot * frame[0];
        float roughX = clamp(sqrt(1.0 / max(p.shape.x, 0.04)), 0.05, 0.98);
        float roughY = clamp(sqrt(1.0 / max(p.shape.y, 0.04)), 0.05, 0.98);

        AmbientQuery q;
        q.positionWS = posWS;
        q.normalWS = nWS;
        if (_UseSSGITextures > 0.5)
        {
            q.ssgiAO = saturate(SAMPLE_TEXTURE2D_X_LOD(_SSGIAOTexture, sampler_LinearClamp, screenUV, 0).r);
            float4 diffSample = SAMPLE_TEXTURE2D_X_LOD(_SSGIDiffuseTexture, sampler_LinearClamp, screenUV, 0);
            q.ssgiDiffuse = max(diffSample.rgb, 0.0);
            q.ssgiConf = saturate(diffSample.a);
        }
        else
        {
            q.ssgiAO = _TestSSGIAO;
            q.ssgiDiffuse = _TestSSGIDiffuse.rgb;
            q.ssgiConf = _TestSSGIConf;
        }

        float3 ambBody = 0.0, ambPeak = 0.0, ambSheen = 0.0;
        int mode = (int)round(_AmbientMode);
        UNITY_BRANCH if (mode == 0)
        {
            // Global Sky only
            ambBody = eFront * NeuralAmbient_EvalFarSky(bodyAxisWS, lerp(1.0, 0.42, _FrontSharpness))
                    + eBack * NeuralAmbient_EvalFarSky(-bodyAxisWS, lerp(1.0, 0.42, _BackSharpness));
            float rMean = sqrt(roughX * roughY);
            ambPeak = eSpecSheen.x * NeuralAmbient_EvalFarSky(reflect(-vWS, nWS), rMean);
            ambSheen = eSpecSheen.y * NeuralAmbient_EvalFarSky(nWS, 0.72);
        }
        else if (mode == 1)
        {
            // A0 Analytic SSGI + Far-Field
            ambBody = eFront * NeuralAmbient_EvalAnalyticA0(q, bodyAxisWS, lerp(1.0, 0.42, _FrontSharpness))
                    + eBack * NeuralAmbient_EvalAnalyticA0(q, -bodyAxisWS, lerp(1.0, 0.42, _BackSharpness));
            float rMean = sqrt(roughX * roughY);
            ambPeak = eSpecSheen.x * NeuralAmbient_EvalAnalyticA0(q, reflect(-vWS, nWS), rMean);
            ambSheen = eSpecSheen.y * NeuralAmbient_EvalAnalyticA0(q, nWS, 0.72);
        }
        else if (mode == 4)
        {
            // URP Native Probe baseline
            ambBody = eFront * max(0.0, EvaluateAmbientProbe(bodyAxisWS))
                    + eBack * max(0.0, EvaluateAmbientProbe(-bodyAxisWS));
            float rMean = sqrt(roughX * roughY);
            ambPeak = eSpecSheen.x * GlossyEnvironmentReflection(reflect(-vWS, nWS), posWS, rMean, 1.0, screenUV, true);
            ambSheen = eSpecSheen.y * GlossyEnvironmentReflection(nWS, posWS, 0.72, 1.0, screenUV, true);
        }
        else
        {
            // A1 Spatial24 (mode == 2) or A1 Hybrid24 SSGI+Spatial (mode == 3)
            AmbientFieldSample field;
            if (mode == 2) field = NeuralAmbient_EvalSpatial(posWS);
            else field = NeuralAmbient_EvalHybrid(q);
            ambBody = eFront * NeuralAmbient_SampleDiffuse(field, bodyAxisWS, _FrontSharpness)
                    + eBack * NeuralAmbient_SampleDiffuse(field, -bodyAxisWS, _BackSharpness);
            ambPeak = eSpecSheen.x * NeuralAmbient_SampleAnisoReflection(field, vWS, nWS, tRot, bRot, roughX, roughY);
            ambSheen = eSpecSheen.y * NeuralAmbient_SampleLobe(field, normalize(lerp(nWS, vWS, 0.25)), 0.72);
        }

        return ambBody * max(0.0, _Gain.x) + ambPeak * max(0.0, _Gain.y) + ambSheen * max(0.0, _Gain.z);
    }

    // Deterministic UV parity sweep verifying GPU == CPU bit-exact parity of NeuralAmbient.hlsl
    float3 AmbientParitySweep(float2 uv)
    {
        float3 posWS = float3(lerp(-1.85, 1.85, uv.x), lerp(0.15, 2.35, uv.y), 0.35 * sin(6.2831853 * uv.x));
        float phi = 6.2831853 * uv.x;
        float nz = 2.0 * uv.y - 1.0;
        float nr = sqrt(saturate(1.0 - nz * nz));
        float3 dirWS = normalize(float3(nr * cos(phi), nz, nr * sin(phi)));

        AmbientQuery q;
        q.positionWS = posWS;
        q.normalWS = normalize(float3(0.4 * cos(phi), 0.85, 0.4 * sin(phi)));
        q.ssgiAO = _TestSSGIAO;
        q.ssgiDiffuse = _TestSSGIDiffuse.rgb;
        q.ssgiConf = _TestSSGIConf;

        int mode = (int)round(_AmbientMode);
        if (mode == 0) return NeuralAmbient_EvalFarSky(dirWS, _SweepRoughness);
        if (mode == 1) return NeuralAmbient_EvalAnalyticA0(q, dirWS, _SweepRoughness);
        AmbientFieldSample s;
        if (mode == 2) s = NeuralAmbient_EvalSpatial(posWS);
        else s = NeuralAmbient_EvalHybrid(q);
        return NeuralAmbient_SampleLobe(s, dirWS, _SweepRoughness);
    }

    float4 Frag(Vary input, FRONT_FACE_TYPE cullFace : FRONT_FACE_SEMANTIC) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        if (_Sweep > 0.5) return float4(AmbientParitySweep(input.uv), 1.0);

        float3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float3 n = normalize(input.normalWS);
        n = IS_FRONT_VFACE(cullFace, n, -n);
        float3 t = input.tangentWS.xyz - n * dot(n, input.tangentWS.xyz);
        if (dot(t, t) < 1e-8)
            t = cross(abs(n.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0), n);
        t = normalize(t);
        float3 b = cross(n, t) * (input.tangentWS.w < 0.0 ? -1.0 : 1.0);
        float3x3 frame = float3x3(t, b, n);
        float3 vTS = mul(frame, view);

        LobeParamsL6 p = PrepareOpaqueL6();
        float3 direct = 0.0;
        if (_DirectWeight > 0.0)
        {
            Light key = GetMainLight(TransformWorldToShadowCoord(input.positionWS, false), true, false);
            direct = EvalDirectL6(p, key, frame, vTS);
            #if defined(_ADDITIONAL_LIGHTS)
                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                half4 mask = half4(1, 1, 1, 1);
                #if USE_CLUSTER_LIGHT_LOOP
                    UNITY_LOOP for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); ++lightIndex)
                    {
                        CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
                        Light lamp = GetAdditionalLight(lightIndex, input.positionWS, mask, true);
                        direct += EvalDirectL6(p, lamp, frame, vTS);
                    }
                #endif
                uint count = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(count)
                    Light lamp = GetAdditionalLight(lightIndex, input.positionWS, mask, true);
                    direct += EvalDirectL6(p, lamp, frame, vTS);
                LIGHT_LOOP_END
            #endif
        }

        float3 ambient = 0.0;
        if (_AmbientWeight > 0.0)
        {
            float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
            ambient = EvalAmbientOpaque(p, frame, input.positionWS, view, vTS, screenUV);
        }

        float3 color = direct * _DirectWeight + ambient * _AmbientWeight;
        return float4(MixFog(color * _Tint.rgb, input.fog), 1.0);
    }

    half4 FragNormals(Vary input, FRONT_FACE_TYPE cullFace : FRONT_FACE_SEMANTIC) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float3 n = normalize(input.normalWS);
        half smoothness = 0.0;
        #if defined(_WRITE_SMOOTHNESS)
            smoothness = _Smoothness;
        #endif
        return half4(PackNormalWSToTexture(IS_FRONT_VFACE(cullFace, n, -n)), smoothness);
    }

    float FragDepth(Vary input) : SV_Target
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
