Shader "Lab/Neural Transparent/Unified Transparent T2"
{
    Properties
    {
        [Header(Unified Preset and Cache)]
        [Enum(SoapBubble,0,OilSlick,1,FrostedGlass,2,AmethystCrystal,3,CloudyIce,4,CoatedCrystal,5,Custom,6)] _Preset ("Material Preset", Float) = 3
        [Toggle(_T2_MOMENT_CACHE)] _UseMomentCache ("Use Cached Preset Moments (L5)", Float) = 1
        [NoScaleOffset] _MomentTable ("Preset Moment Cache (64x576)", 2D) = "black" {}

        [Header(Unified Physical Parameters)]
        _Roughness ("Surface Roughness", Range(0.04, 0.90)) = 0.12
        _BulkIOR ("Bulk IOR (n2)", Range(1.00, 2.42)) = 1.78
        _Dispersion ("Cauchy Dispersion", Range(0.00, 0.09)) = 0.055
        _FilmThicknessNm ("Coating Thickness (nm)", Range(0, 1600)) = 0
        _ThicknessVariation ("Thickness Variation", Range(0, 1)) = 0
        _FilmIOR ("Coating IOR (n1)", Range(1.20, 2.20)) = 1.78
        _FilmSigmaNm ("Coating Spread Sigma (nm)", Range(0, 120)) = 0
        _BodyAbsorption ("Body Absorption RGB", Vector) = (0.42, 1.55, 0.20, 0)
        _ScatterTau ("Internal Scatter Optical Depth", Range(0, 2.5)) = 0.06
        _TirFactor ("Internal TIR Factor", Range(0, 1)) = 0.82

        [Header(Single Pass Background Refraction)]
        [NoScaleOffset] _BackgroundTex ("Background Snapshot (Isolated)", 2D) = "black" {}
        _HasBackgroundTex ("Has Background Texture", Float) = 0
        _BackgroundMaxMip ("Background Max Mip", Range(0, 7)) = 5.0
        _RefractionStrength ("Refraction UV Strength", Range(0, 0.25)) = 0.085
        _DispersionStrength ("Chromatic Dispersion UV Scale", Range(0, 0.6)) = 0.28

        [Header(Lighting and Composition)]
        _DirectWeight ("Direct Weight", Range(0, 2)) = 1.0
        _EnvWeight ("Environment Weight", Range(0, 2)) = 0.85
        [Enum(URPProbe,0,WhiteFurnace,1,GradientSky,2,BrightWindow,3)] _EnvSource ("Env Source", Float) = 3

        [Header(Verification)]
        [Enum(FullUnified,0,EnvR,1,EnvT,2,EnvInt,3,AuxChannels,4)] _Mode ("Output Mode", Float) = 0
        [ToggleUI] _Sweep ("UV Parameter Sweep", Float) = 0
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "UnifiedTransparent.hlsl"

    TEXTURE2D(_MomentTable);
    SAMPLER(sampler_MomentTable);
    TEXTURE2D(_BackgroundTex);
    SAMPLER(sampler_BackgroundTex);

    CBUFFER_START(UnityPerMaterial)
        float  _Preset;
        float  _UseMomentCache;
        float  _Roughness;
        float  _BulkIOR;
        float  _Dispersion;
        float  _FilmThicknessNm;
        float  _ThicknessVariation;
        float  _FilmIOR;
        float  _FilmSigmaNm;
        float4 _BodyAbsorption;
        float  _ScatterTau;
        float  _TirFactor;
        float  _HasBackgroundTex;
        float  _BackgroundMaxMip;
        float  _RefractionStrength;
        float  _DispersionStrength;
        float  _DirectWeight;
        float  _EnvWeight;
        float  _EnvSource;
        float  _Mode;
        float  _Sweep;
    CBUFFER_END

    struct UnifiedAttributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float2 uv : TEXCOORD0;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct UnifiedVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        float4 screenPos : TEXCOORD2;
        float2 uv : TEXCOORD3;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  Vert — 世界位置、法线与屏幕投影坐标
    // ════════════════════════════════════════════════════════════
    UnifiedVaryings Vert(UnifiedAttributes input)
    {
        UnifiedVaryings output = (UnifiedVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
        output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        output.positionCS = TransformWorldToHClip(output.positionWS);
        output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        output.screenPos = ComputeScreenPos(output.positionCS);
        output.uv = input.uv;
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  ComputeThicknessMult — 重力排水与流动厚度倍率 [0.4, 1.4]
    // ════════════════════════════════════════════════════════════
    float ComputeThicknessMult(float variation, float3 positionWS, float3 normalWS)
    {
        if (variation <= 1e-4)
            return 1.0;
        float h = saturate(normalWS.y * 0.5 + 0.5);
        float drainage = lerp(1.32, 0.48, h);
        float swirl = 0.5 + 0.5 * sin(positionWS.y * 8.5 + positionWS.x * 6.5 - positionWS.z * 5.0 + _Time.y * 0.35);
        return clamp(lerp(1.0, drainage * lerp(0.75, 1.25, swirl), saturate(variation)), 0.40, 1.40);
    }

    // ════════════════════════════════════════════════════════════
    //  DecodeMoments — 按预设缓存开关走 3 次查表或实时 32 宽共享网络
    // ════════════════════════════════════════════════════════════
    UnifiedTransparentMoments DecodeMoments(float cosV, float thicknessMult)
    {
        int presetIdx = (int)round(_Preset);
        #if defined(_T2_MOMENT_CACHE)
        if (_UseMomentCache > 0.5 && presetIdx >= 0 && presetIdx <= 5)
        {
            return UnifiedTransparent_SampleCache(_MomentTable, sampler_MomentTable, presetIdx, cosV, thicknessMult);
        }
        #endif

        UnifiedTransparentParams p;
        p.cosV = cosV;
        p.roughness = _Roughness;
        p.bulkIOR = _BulkIOR;
        p.dispersion = _Dispersion;
        p.filmThicknessNm = clamp(_FilmThicknessNm * thicknessMult, 0.0, 1600.0);
        p.filmIOR = _FilmIOR;
        p.filmSigmaNm = _FilmSigmaNm;
        p.bodyAbsorptionRGB = _BodyAbsorption.xyz;
        p.scatterTau = _ScatterTau;
        p.tirFactor = _TirFactor;
        return UnifiedTransparent_EvaluateLive(p);
    }

    // ════════════════════════════════════════════════════════════
    //  EvalEnv — 环境光采样（支持 URP 探针、白炉、渐变与摄影棚亮窗）
    // ════════════════════════════════════════════════════════════
    float3 EvalEnv(float3 dirWS, float roughness)
    {
        if (_EnvSource < 0.5)
            return GlossyEnvironmentReflection(dirWS, roughness, 1.0);
        if (_EnvSource < 1.5)
            return float3(1.0, 1.0, 1.0);
        if (_EnvSource < 2.5)
            return lerp(float3(0.20, 0.25, 0.34), float3(1.15, 1.08, 0.96), saturate(dirWS.y * 0.5 + 0.5));

        float3 win1 = normalize(float3(0.45, 0.65, -0.60));
        float3 win2 = normalize(float3(-0.62, 0.35, -0.70));
        float k = 32.0 / (1.0 + 32.0 * roughness * roughness);
        float s1 = exp(k * (dot(dirWS, win1) - 1.0));
        float s2 = exp(k * (dot(dirWS, win2) - 1.0));
        return float3(0.14, 0.17, 0.22) + float3(5.8, 5.2, 4.4) * s1 + float3(2.2, 2.8, 4.2) * s2;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag — 单 Pass 统一透明着色（背景折射/色散/粗糙模糊 + 直射 + 内部多跳）
    // ════════════════════════════════════════════════════════════
    float4 Frag(UnifiedVaryings input, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

        // UV Sweep mode: X = cosV [0.04, 1.0], Y = thicknessMult [0.40, 1.40]
        if (_Sweep > 0.5)
        {
            float cosV = lerp(0.04, 1.0, input.uv.x);
            float mult = lerp(0.40, 1.40, input.uv.y);
            UnifiedTransparentMoments m = DecodeMoments(cosV, mult);
            if (_Mode < 1.5) return float4(m.envR, m.roughnessT);
            if (_Mode < 2.5) return float4(m.envT, m.refractScale);
            if (_Mode < 3.5) return float4(m.envInt, m.dispSpread);
            return float4(m.roughnessT, m.refractScale, m.dispSpread, 1.0);
        }

        float faceSign = IS_FRONT_VFACE(facing, 1.0, -1.0);
        float3 vWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float3 nWS = normalize(input.normalWS) * faceSign;
        if (dot(nWS, vWS) < 0.0)
            nWS = -nWS;

        float NdotV = clamp(dot(nWS, vWS), 0.04, 1.0);
        float mult = ComputeThicknessMult(_ThicknessVariation, input.positionWS, nWS);
        UnifiedTransparentMoments m = DecodeMoments(NdotV, mult);

        if (_Mode >= 0.5 && _Mode < 1.5) return float4(m.envR, 1.0);
        if (_Mode >= 1.5 && _Mode < 2.5) return float4(m.envT, 1.0);
        if (_Mode >= 2.5 && _Mode < 3.5) return float4(m.envInt, 1.0);
        if (_Mode >= 3.5) return float4(m.roughnessT, m.refractScale, m.dispSpread, 1.0);

        // 1. Single-Pass Refracted + Chromatically Dispersed + Rough-Blurred Background Transmission
        float3 bgTerm = 0.0;
        if (_HasBackgroundTex > 0.5)
        {
            float2 screenUV = input.screenPos.xy / max(input.screenPos.w, 1e-6);
            float3 nVS = normalize(TransformWorldToViewDir(nWS));
            float2 refractOff = -nVS.xy * (m.refractScale * _RefractionStrength);
            float mip = m.roughnessT * _BackgroundMaxMip;

            if (m.dispSpread > 1e-3 && _DispersionStrength > 1e-4)
            {
                float d = m.dispSpread * _DispersionStrength;
                float rBg = SAMPLE_TEXTURE2D_LOD(_BackgroundTex, sampler_BackgroundTex, saturate(screenUV + refractOff * (1.0 - d)), mip).r;
                float gBg = SAMPLE_TEXTURE2D_LOD(_BackgroundTex, sampler_BackgroundTex, saturate(screenUV + refractOff), mip).g;
                float bBg = SAMPLE_TEXTURE2D_LOD(_BackgroundTex, sampler_BackgroundTex, saturate(screenUV + refractOff * (1.0 + d)), mip).b;
                bgTerm = float3(rBg, gBg, bBg) * m.envT;
            }
            else
            {
                float3 bg = SAMPLE_TEXTURE2D_LOD(_BackgroundTex, sampler_BackgroundTex, saturate(screenUV + refractOff), mip).rgb;
                bgTerm = bg * m.envT;
            }
        }

        // 2. Environment Reflection + Multi-Bounce Internal TIR / Body Environment Return
        float3 envTerm = 0.0;
        if (_EnvWeight > 0.0)
        {
            float3 reflDir = reflect(-vWS, nWS);
            float3 reflEnv = EvalEnv(reflDir, _Roughness);
            // Internal TIR / volumetric glow samples a broad, chromatically offset internal direction
            float3 intDir = normalize(lerp(-vWS, nWS, 0.35 + 0.45 * _ScatterTau / (1.0 + _ScatterTau)));
            float3 intEnv;
            if (m.dispSpread > 0.05)
            {
                float3 tAxis = normalize(cross(abs(nWS.y) < 0.9 ? float3(0,1,0) : float3(1,0,0), nWS));
                float dAng = m.dispSpread * 0.22;
                intEnv.r = EvalEnv(normalize(intDir - tAxis * dAng), max(m.roughnessT, 0.28)).r;
                intEnv.g = EvalEnv(intDir, max(m.roughnessT, 0.28)).g;
                intEnv.b = EvalEnv(normalize(intDir + tAxis * dAng), max(m.roughnessT, 0.28)).b;
            }
            else
            {
                intEnv = EvalEnv(intDir, max(m.roughnessT, 0.35));
            }
            envTerm = (m.envR * reflEnv + m.envInt * intEnv) * _EnvWeight;
        }

        // 3. Direct Light (Main + Additional): GGX Front Specular + Backlit Rough Trans + Internal Body Scatter
        float3 directTerm = 0.0;
        if (_DirectWeight > 0.0)
        {
            float alphaR = max(_Roughness * _Roughness, 0.0016);
            float alphaT = max(m.roughnessT * m.roughnessT, 0.0036);
            Light mainLight = GetMainLight();
            float3 lWS = mainLight.direction;
            float3 rad = mainLight.color * (mainLight.distanceAttenuation * mainLight.shadowAttenuation);
            float sNdotL = dot(nWS, lWS);
            float aNdotL = abs(sNdotL);

            if (sNdotL > 1e-5)
            {
                float3 H = normalize(vWS + lWS);
                float microR = 3.14159265359 * Unified_D_GGX(saturate(dot(nWS, H)), alphaR)
                             * Unified_Vis_SmithJoint(NdotV, aNdotL, alphaR) * aNdotL;
                directTerm += rad * m.envR * microR;
            }
            else if (aNdotL > 1e-5)
            {
                float3 mirrorL = lWS - 2.0 * sNdotL * nWS;
                float3 Ht = normalize(vWS + mirrorL);
                float microT = 3.14159265359 * Unified_D_GGX(saturate(dot(nWS, Ht)), alphaT)
                             * Unified_Vis_SmithJoint(NdotV, aNdotL, alphaT) * aNdotL;
                directTerm += rad * m.envT * microT;
            }
            // Internal TIR & volumetric body scatter responds to both front and back illumination
            float wrap = saturate(0.45 + 0.55 * sNdotL) * 0.65 + saturate(-sNdotL) * 0.45;
            directTerm += rad * m.envInt * wrap;

            #if defined(_ADDITIONAL_LIGHTS)
            uint lightCount = GetAdditionalLightsCount();
            for (uint li = 0u; li < lightCount; ++li)
            {
                Light addL = GetAdditionalLight(li, input.positionWS);
                float3 al = addL.direction;
                float3 aRad = addL.color * (addL.distanceAttenuation * addL.shadowAttenuation);
                float snl = dot(nWS, al);
                float anl = abs(snl);
                if (snl > 1e-5)
                {
                    float3 H = normalize(vWS + al);
                    float microR = 3.14159265359 * Unified_D_GGX(saturate(dot(nWS, H)), alphaR)
                                 * Unified_Vis_SmithJoint(NdotV, anl, alphaR) * anl;
                    directTerm += aRad * m.envR * microR;
                }
                else if (anl > 1e-5)
                {
                    float3 Ht = normalize(vWS + (al - 2.0 * snl * nWS));
                    float microT = 3.14159265359 * Unified_D_GGX(saturate(dot(nWS, Ht)), alphaT)
                                 * Unified_Vis_SmithJoint(NdotV, anl, alphaT) * anl;
                    directTerm += aRad * m.envT * microT;
                }
                directTerm += aRad * m.envInt * (saturate(0.45 + 0.55 * snl) * 0.65 + saturate(-snl) * 0.45);
            }
            #endif
            directTerm *= _DirectWeight;
        }

        float3 color = bgTerm + envTerm + directTerm;
        float alpha = _HasBackgroundTex > 0.5 ? 1.0 : saturate(1.0 - dot(m.envT, float3(0.3333, 0.3333, 0.3333)));
        return float4(color, alpha);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            Cull Back
            ZWrite Off
            ZTest LEqual
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma shader_feature_local_fragment _T2_MOMENT_CACHE
            ENDHLSL
        }
    }
}
