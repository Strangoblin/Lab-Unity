Shader "Lab/Neural Ambient/Transparent T3 Ambient"
{
    Properties
    {
        [Header(Unified Transparent T3 Material)]
        [Enum(SoapBubble,0,OilSlick,1,FrostedGlass,2,AmethystCrystal,3,CloudyIce,4,CoatedCrystal,5,Custom,6)] _Preset ("Material Preset", Float) = 5
        [Toggle(_T2_MOMENT_CACHE)] _UseMomentCache ("Use Cached Preset Moments", Float) = 1
        [NoScaleOffset] _MomentTable ("Preset Moment Cache (64x576)", 2D) = "black" {}
        _Roughness ("Surface Roughness", Range(0.04, 0.90)) = 0.16
        _BulkIOR ("Bulk IOR (n2)", Range(1.00, 2.42)) = 1.85
        _Dispersion ("Cauchy Dispersion", Range(0.00, 0.09)) = 0.060
        _FilmThicknessNm ("Coating Thickness (nm)", Range(0, 1600)) = 340
        _FilmIOR ("Coating IOR (n1)", Range(1.20, 2.20)) = 2.12
        _FilmSigmaNm ("Coating Spread Sigma (nm)", Range(0, 120)) = 6
        _BodyAbsorption ("Body Absorption RGB", Vector) = (0.16, 0.42, 0.12, 0)
        _ScatterTau ("Internal Scatter Optical Depth", Range(0, 2.5)) = 0.10
        _TirFactor ("Internal TIR Factor", Range(0, 1)) = 0.78

        [Header(T3 Artistic Controls)]
        _BodyFrontSharpness ("Body Front Compression", Range(0, 0.98)) = 0
        _BodyBackSharpness ("Body Back Compression", Range(0, 0.98)) = 0
        _BodyNormalSlope ("Body Normal Slope (T / B)", Vector) = (0, 0, 0, 0)
        _PeakWidth ("Peak Width", Range(0.3, 2.5)) = 1
        [ToggleUI] _NormalizePeak ("Compensate Peak Width", Float) = 1
        _PeakAniso ("Peak Anisotropy", Range(0, 0.85)) = 0
        _PeakRotation ("Peak Tangent Rotation (deg)", Range(-90, 90)) = 0
        _ReflHueShift ("Refl Hue Shift (deg)", Range(-180, 180)) = 0
        _ComponentGain ("Gain (Refl / BgT / BackT / Int)", Vector) = (1, 1, 1, 1)
        _ReflTint ("Refl Tint", Color) = (1, 1, 1, 1)
        _BgTransTint ("Bg Trans Tint", Color) = (1, 1, 1, 1)
        _InternalTint ("Internal Tint", Color) = (1, 1, 1, 1)

        [Header(Background Snapshot and Neural Ambient)]
        [NoScaleOffset] _BackgroundTex ("Background Snapshot", 2D) = "black" {}
        _HasBackgroundTex ("Has Background Texture", Float) = 0
        _BackgroundMaxMip ("Background Max Mip", Range(0, 7)) = 5.0
        _RefractionStrength ("Base Refraction UV Strength", Range(0, 0.25)) = 0.095
        _DispersionStrength ("Base Dispersion UV Scale", Range(0, 0.6)) = 0.34
        _DirectWeight ("Direct Weight", Range(0, 2)) = 1.0
        _AmbientWeight ("Ambient Weight", Range(0, 2)) = 1.0
        [Enum(GlobalSky,0,AnalyticSSGI_A0,1,Spatial24_A1,2,Hybrid24_A1,3,URPProbe,4)]
        _AmbientMode ("Ambient Mode", Float) = 3

        [Header(SSGI Input Hook)]
        [ToggleUI] _UseSSGITextures ("Read Global SSGI Textures", Float) = 0
        _TestSSGIAO ("Fallback/Test SSGI AO", Range(0,1)) = 1
        _TestSSGIDiffuse ("Fallback/Test SSGI Diffuse RGB", Vector) = (0,0,0,0)
        _TestSSGIConf ("Fallback/Test SSGI Confidence", Range(0,1)) = 0
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "../../Neural Transparent/Runtime/TransparentStyle.hlsl"
    #include "NeuralAmbient.hlsl"

    TEXTURE2D(_MomentTable);
    SAMPLER(sampler_MomentTable);
    TEXTURE2D(_BackgroundTex);
    SAMPLER(sampler_BackgroundTex);
    TEXTURE2D_X(_SSGIAOTexture);
    TEXTURE2D_X(_SSGIDiffuseTexture);

    CBUFFER_START(UnityPerMaterial)
        float _Preset, _UseMomentCache, _Roughness, _BulkIOR, _Dispersion;
        float _FilmThicknessNm, _FilmIOR, _FilmSigmaNm, _ScatterTau, _TirFactor;
        float4 _BodyAbsorption;
        float _BodyFrontSharpness, _BodyBackSharpness;
        float4 _BodyNormalSlope;
        float _PeakWidth, _NormalizePeak, _PeakAniso, _PeakRotation, _ReflHueShift;
        float4 _ComponentGain, _ReflTint, _BgTransTint, _InternalTint;
        float _HasBackgroundTex, _BackgroundMaxMip, _RefractionStrength, _DispersionStrength;
        float _DirectWeight, _AmbientWeight, _AmbientMode;
        float _UseSSGITextures, _TestSSGIAO, _TestSSGIConf;
        float4 _TestSSGIDiffuse;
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
        float4 screenPos : TEXCOORD3;
        float2 uv : TEXCOORD4;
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
        o.screenPos = ComputeScreenPos(o.positionCS);
        o.uv = input.uv;
        return o;
    }

    TransparentStyleParams BuildStyle()
    {
        TransparentStyleParams st;
        st.bodyFrontSharpness = _BodyFrontSharpness;
        st.bodyBackSharpness = _BodyBackSharpness;
        st.bodyNormalSlope = _BodyNormalSlope.xy;
        st.peakWidth = _PeakWidth;
        st.normalizePeak = _NormalizePeak;
        st.peakAniso = _PeakAniso;
        st.peakRotationDeg = _PeakRotation;
        st.reflHueShiftDeg = _ReflHueShift;
        st.refractScaleArt = 1.0;
        st.dispersionScaleArt = 1.0;
        st.transBlurScale = 1.0;
        st.componentGain = max(_ComponentGain, 0.0);
        st.reflTint = _ReflTint.rgb;
        st.bgTransTint = _BgTransTint.rgb;
        st.internalTint = _InternalTint.rgb;
        st.rimIntensity = 0.0;
        st.rimPower = 3.5;
        return st;
    }

    UnifiedTransparentMoments DecodeNeutral(float cosV)
    {
        UnifiedTransparentMoments result = (UnifiedTransparentMoments)0;
        int presetIdx = (int)round(_Preset);
        #if defined(_T2_MOMENT_CACHE)
        if (_UseMomentCache > 0.5 && presetIdx >= 0 && presetIdx <= 5)
        {
            result = UnifiedTransparent_SampleCache(_MomentTable, sampler_MomentTable, presetIdx, cosV, 1.0);
        }
        else
        #endif
        {
            UnifiedTransparentParams p;
            p.cosV = cosV;
            p.roughness = _Roughness;
            p.bulkIOR = _BulkIOR;
            p.dispersion = _Dispersion;
            p.filmThicknessNm = _FilmThicknessNm;
            p.filmIOR = _FilmIOR;
            p.filmSigmaNm = _FilmSigmaNm;
            p.bodyAbsorptionRGB = _BodyAbsorption.xyz;
            p.scatterTau = _ScatterTau;
            p.tirFactor = _TirFactor;
            result = UnifiedTransparent_EvaluateLive(p);
        }
        return result;
    }

    float4 Frag(Vary input, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        TransparentStyleParams st = BuildStyle();
        float faceSign = IS_FRONT_VFACE(facing, 1.0, -1.0);
        float3 vWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float3 nWS = normalize(input.normalWS) * faceSign;
        float3x3 tbn = TransparentBuildTBN(nWS, input.tangentWS);
        float3 vTS = mul(tbn, vWS);
        float NdotV = clamp(vTS.z, 0.04, 1.0);

        UnifiedTransparentMoments neutral = DecodeNeutral(NdotV);
        UnifiedTransparentMoments styled = PrepareStyledMoments(neutral, st);

        float2 screenUV = input.screenPos.xy / max(input.screenPos.w, 1e-6);
        float3 cBgT = 0.0;
        if (_HasBackgroundTex > 0.5)
        {
            float3 nVS = normalize(TransformWorldToViewDir(nWS));
            float2 refractOff = -nVS.xy * (styled.refractScale * _RefractionStrength);
            float mip = styled.roughnessT * _BackgroundMaxMip;
            float d = styled.dispSpread * _DispersionStrength;
            float rBg = SAMPLE_TEXTURE2D_LOD(_BackgroundTex, sampler_BackgroundTex, saturate(screenUV + refractOff * (1.0 - d)), mip).r;
            float gBg = SAMPLE_TEXTURE2D_LOD(_BackgroundTex, sampler_BackgroundTex, saturate(screenUV + refractOff), mip).g;
            float bBg = SAMPLE_TEXTURE2D_LOD(_BackgroundTex, sampler_BackgroundTex, saturate(screenUV + refractOff * (1.0 + d)), mip).b;
            cBgT = float3(rBg, gBg, bBg) * neutral.envT;
        }

        float3 cRefl = 0.0, cBackT = 0.0, cInt = 0.0;
        if (_DirectWeight > 0.0)
        {
            Light mainLight = GetMainLight(TransformWorldToShadowCoord(input.positionWS, true), true, true);
            float3 lTS = mul(tbn, SafeNormalize((float3)mainLight.direction));
            float3 rad = mainLight.color * (mainLight.distanceAttenuation * mainLight.shadowAttenuation);
            if (lTS.z > 1e-5)
            {
                float microR = TransparentAnisoGGX(lTS, vTS, _Roughness,
                    st.peakWidth, st.normalizePeak, st.peakAniso, st.peakRotationDeg);
                cRefl += rad * (styled.envR * microR) * _DirectWeight;
            }
            if (lTS.z < -1e-5)
            {
                float alphaT = max(neutral.roughnessT * neutral.roughnessT, 0.0036);
                float3 mirrorL = float3(lTS.x, lTS.y, -lTS.z);
                float3 Ht = normalize(vTS + mirrorL);
                float microT = 3.14159265359 * Unified_D_GGX(saturate(Ht.z), alphaT)
                             * Unified_Vis_SmithJoint(NdotV, abs(lTS.z), alphaT) * abs(lTS.z);
                cBackT += rad * (neutral.envT * microT) * _DirectWeight;
            }
            float bodyMu = dot(TransparentBodyAxisTS(st.bodyNormalSlope), lTS);
            float styledMu = TransparentStyleCosine(bodyMu, st.bodyFrontSharpness, st.bodyBackSharpness);
            float bodyWrap = saturate(0.45 + 0.55 * styledMu) * 0.65 + saturate(-styledMu) * 0.45;
            cInt += rad * (neutral.envInt * bodyWrap) * _DirectWeight;
        }

        // Unified Neural Ambient Query — upgrades Transparent with spatial color-bleeding,
        // local alcove occlusion, SSGI dynamic fusion AND anisotropic reflection!
        if (_AmbientWeight > 0.0)
        {
            AmbientQuery q;
            q.positionWS = input.positionWS;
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

            float baseRough = clamp(_Roughness * sqrt(clamp(st.peakWidth, 0.3, 2.5)), 0.04, 0.98);
            float aspect = sqrt(1.0 - 0.9 * saturate(st.peakAniso));
            float roughX = clamp(baseRough / max(aspect, 0.25), 0.04, 0.98);
            float roughY = clamp(baseRough * aspect, 0.04, 0.98);
            float sRot, cRot;
            sincos(radians(st.peakRotationDeg), sRot, cRot);
            float3 tRot = cRot * tbn[0] + sRot * tbn[1];
            float3 bRot = cRot * tbn[1] - sRot * tbn[0];
            float3 bodyAxisWS = normalize(mul(TransparentBodyAxisTS(st.bodyNormalSlope), tbn));
            float3 intDir = normalize(lerp(-vWS, bodyAxisWS, 0.35 + 0.45 * _ScatterTau / (1.0 + _ScatterTau)));

            float3 reflEnv = 0.0, intEnv = 0.0;
            int mode = (int)round(_AmbientMode);
            UNITY_BRANCH if (mode == 0)
            {
                reflEnv = NeuralAmbient_EvalFarSky(reflect(-vWS, nWS), baseRough);
                intEnv = NeuralAmbient_EvalFarSky(intDir, max(neutral.roughnessT, 0.35));
            }
            else if (mode == 1)
            {
                reflEnv = NeuralAmbient_EvalAnalyticA0(q, reflect(-vWS, nWS), baseRough);
                intEnv = NeuralAmbient_EvalAnalyticA0(q, intDir, max(neutral.roughnessT, 0.35));
            }
            else if (mode == 4)
            {
                reflEnv = GlossyEnvironmentReflection(reflect(-vWS, nWS), baseRough, 1.0);
                intEnv = GlossyEnvironmentReflection(intDir, max(neutral.roughnessT, 0.35), 1.0);
            }
            else
            {
                AmbientFieldSample field;
                if (mode == 2) field = NeuralAmbient_EvalSpatial(input.positionWS);
                else field = NeuralAmbient_EvalHybrid(q);
                reflEnv = NeuralAmbient_SampleAnisoReflection(field, vWS, nWS, tRot, bRot, roughX, roughY);
                intEnv = NeuralAmbient_SampleLobe(field, intDir, max(neutral.roughnessT, 0.35));
            }

            cRefl += styled.envR * reflEnv * _AmbientWeight;
            cInt += neutral.envInt * intEnv * _AmbientWeight;
        }

        cRefl *= st.componentGain.x * st.reflTint;
        cBgT *= st.componentGain.y * st.bgTransTint;
        cBackT *= st.componentGain.z;
        cInt *= st.componentGain.w * st.internalTint;
        return float4(cRefl + cBgT + cBackT + cInt, 1.0);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            Cull Off
            ZWrite On
            ZTest LEqual
            Blend One Zero
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma shader_feature_local_fragment _T2_MOMENT_CACHE
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            ENDHLSL
        }
    }
}
