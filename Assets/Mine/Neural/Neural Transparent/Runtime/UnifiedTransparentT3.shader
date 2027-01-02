Shader "Lab/Neural Transparent/Style Transparent T3"
{
    Properties
    {
        [Header(Unified Neutral Decoder)]
        [Enum(SoapBubble,0,OilSlick,1,FrostedGlass,2,AmethystCrystal,3,CloudyIce,4,CoatedCrystal,5,Custom,6)] _Preset ("Material Preset", Float) = 5
        [Toggle(_T2_MOMENT_CACHE)] _UseMomentCache ("Use Cached Preset Moments", Float) = 1
        [NoScaleOffset] _MomentTable ("Preset Moment Cache (64x576)", 2D) = "black" {}

        [Header(Neutral Physical Parameters)]
        _Roughness ("Surface Roughness", Range(0.04, 0.90)) = 0.16
        _BulkIOR ("Bulk IOR (n2)", Range(1.00, 2.42)) = 1.85
        _Dispersion ("Cauchy Dispersion", Range(0.00, 0.09)) = 0.060
        _FilmThicknessNm ("Coating Thickness (nm)", Range(0, 1600)) = 340
        _ThicknessVariation ("Thickness Variation", Range(0, 1)) = 0.25
        _FilmIOR ("Coating IOR (n1)", Range(1.20, 2.20)) = 2.12
        _FilmSigmaNm ("Coating Spread Sigma (nm)", Range(0, 120)) = 6
        _BodyAbsorption ("Body Absorption RGB", Vector) = (0.16, 0.42, 0.12, 0)
        _ScatterTau ("Internal Scatter Optical Depth", Range(0, 2.5)) = 0.10
        _TirFactor ("Internal TIR Factor", Range(0, 1)) = 0.78

        [Header(Artistic Layer PBRToon Normal Compression)]
        _BodyFrontSharpness ("Body Front Compression", Range(0, 0.98)) = 0
        _BodyBackSharpness ("Body Back Compression", Range(0, 0.98)) = 0
        _BodyNormalSlope ("Body Normal Slope (T / B)", Vector) = (0, 0, 0, 0)

        [Header(Artistic Layer Highlight and Iridescence)]
        _PeakWidth ("Peak Width", Range(0.3, 2.5)) = 1
        [ToggleUI] _NormalizePeak ("Compensate Peak Width (L5)", Float) = 1
        _PeakAniso ("Peak Anisotropy", Range(0, 0.85)) = 0
        _PeakRotation ("Peak Tangent Rotation (deg)", Range(-90, 90)) = 0
        _ReflHueShift ("Refl Hue Shift (deg)", Range(-180, 180)) = 0

        [Header(Artistic Layer Refraction and Dispersion)]
        _RefractScaleArt ("Refraction Artistic Scale", Range(0, 2.5)) = 1
        _DispersionScaleArt ("Dispersion Artistic Scale", Range(0, 3.0)) = 1
        _TransBlurScale ("Background Blur Scale", Range(0.2, 2.0)) = 1

        [Header(Artistic Layer Post Component Gains and Tints)]
        _ComponentGain ("Gain (Refl / BgT / BackT / Int)", Vector) = (1, 1, 1, 1)
        _ReflTint ("Refl Tint", Color) = (1, 1, 1, 1)
        _BgTransTint ("Bg Trans Tint", Color) = (1, 1, 1, 1)
        _InternalTint ("Internal Tint", Color) = (1, 1, 1, 1)
        _RimIntensity ("Artistic Rim Intensity", Range(0, 2)) = 0
        _RimPower ("Artistic Rim Power", Range(1, 8)) = 3.5

        [Header(Single Pass Background and Lighting)]
        [NoScaleOffset] _BackgroundTex ("Background Snapshot", 2D) = "black" {}
        _HasBackgroundTex ("Has Background Texture", Float) = 0
        _BackgroundMaxMip ("Background Max Mip", Range(0, 7)) = 5.0
        _RefractionStrength ("Base Refraction UV Strength", Range(0, 0.25)) = 0.095
        _DispersionStrength ("Base Dispersion UV Scale", Range(0, 0.6)) = 0.34
        _DirectWeight ("Direct Weight", Range(0, 2)) = 1.0
        _EnvWeight ("Environment Weight", Range(0, 2)) = 0.85
        [Enum(URPProbe,0,WhiteFurnace,1,GradientSky,2,BrightWindow,3)] _EnvSource ("Env Source", Float) = 3

        [Header(Verification)]
        [Enum(Composite,0,ReflOnly,1,BgTransOnly,2,BackTransOnly,3,InternalOnly,4)] _ViewComponent ("View Component", Float) = 0
        [ToggleUI] _Sweep ("UV Isolation Sweep", Float) = 0
        _SweepViewCos ("Sweep View Cos", Range(0.04, 1.0)) = 0.72
        _SweepAzimuth ("Sweep Azimuth (rad)", Range(0, 3.141593)) = 0.5
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "TransparentStyle.hlsl"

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
        float  _BodyFrontSharpness;
        float  _BodyBackSharpness;
        float4 _BodyNormalSlope;
        float  _PeakWidth;
        float  _NormalizePeak;
        float  _PeakAniso;
        float  _PeakRotation;
        float  _ReflHueShift;
        float  _RefractScaleArt;
        float  _DispersionScaleArt;
        float  _TransBlurScale;
        float4 _ComponentGain;
        float4 _ReflTint;
        float4 _BgTransTint;
        float4 _InternalTint;
        float  _RimIntensity;
        float  _RimPower;
        float  _HasBackgroundTex;
        float  _BackgroundMaxMip;
        float  _RefractionStrength;
        float  _DispersionStrength;
        float  _DirectWeight;
        float  _EnvWeight;
        float  _EnvSource;
        float  _ViewComponent;
        float  _Sweep;
        float  _SweepViewCos;
        float  _SweepAzimuth;
    CBUFFER_END

    struct StyleAttributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float4 tangentOS : TANGENT;
        float2 uv : TEXCOORD0;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct StyleVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        float4 tangentWS : TEXCOORD2;
        float4 screenPos : TEXCOORD3;
        float2 uv : TEXCOORD4;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  Vert — 保留真实几何位置、法线、切线与屏幕投影坐标
    // ════════════════════════════════════════════════════════════
    StyleVaryings Vert(StyleAttributes input)
    {
        StyleVaryings o = (StyleVaryings)0;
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

    // ════════════════════════════════════════════════════════════
    //  BuildStyleParams — 从材质属性打包 T3 艺术参数结构
    // ════════════════════════════════════════════════════════════
    TransparentStyleParams BuildStyleParams()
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
        st.refractScaleArt = _RefractScaleArt;
        st.dispersionScaleArt = _DispersionScaleArt;
        st.transBlurScale = _TransBlurScale;
        st.componentGain = max(_ComponentGain, 0.0);
        st.reflTint = _ReflTint.rgb;
        st.bgTransTint = _BgTransTint.rgb;
        st.internalTint = _InternalTint.rgb;
        st.rimIntensity = max(_RimIntensity, 0.0);
        st.rimPower = max(_RimPower, 0.5);
        return st;
    }

    // ════════════════════════════════════════════════════════════
    //  DecodeNeutral — Layer 2 中性神经解码（仅依赖真实 N·V 与物理参数）
    // ════════════════════════════════════════════════════════════
    UnifiedTransparentMoments DecodeNeutral(float cosV, float thicknessMult)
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
    //  EvalEnvT3 — 环境光查询
    // ════════════════════════════════════════════════════════════
    float3 EvalEnvT3(float3 dirWS, float roughness)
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
    //  EvalSingleLightParts — 严格隔离四分量单灯求值（Refl / BackTrans / Internal）
    // ════════════════════════════════════════════════════════════
    void EvalSingleLightParts(UnifiedTransparentMoments m, UnifiedTransparentMoments neutral,
                              TransparentStyleParams st, float3 lTS, float3 vTS,
                              out float3 outRefl, out float3 outBackT, out float3 outInt)
    {
        outRefl = 0.0;
        outBackT = 0.0;
        outInt = 0.0;

        float NdotV = max(vTS.z, 0.04);
        float geomNdotL = lTS.z;
        float absGeomL = abs(geomNdotL);

        // 1) Refl: 仅用真实几何 lTS / vTS 与 Refl 专属艺术控制（不受体散射压缩/斜率/折射缩放影响）
        if (geomNdotL > 1e-5)
        {
            float microR = TransparentAnisoGGX(lTS, vTS, _Roughness,
                st.peakWidth, st.normalizePeak, st.peakAniso, st.peakRotationDeg);
            outRefl = m.envR * microR;
        }

        // 2) BackTrans: 使用中性透射粗糙度 + 背面压缩（不受正面压缩、斜率、峰宽、折射缩放影响）
        if (geomNdotL < -1e-5)
        {
            float alphaT = max(neutral.roughnessT * neutral.roughnessT, 0.0036);
            float3 mirrorL = float3(lTS.x, lTS.y, -lTS.z);
            float3 Ht = normalize(vTS + mirrorL);
            float microT = 3.14159265359 * Unified_D_GGX(saturate(Ht.z), alphaT)
                         * Unified_Vis_SmithJoint(NdotV, absGeomL, alphaT) * absGeomL;
            // PBRToon 背面压缩仅调节背光透射强度包络，不偏移半角方向
            float backCos = abs(TransparentStyleCosine(geomNdotL, 0.0, st.bodyBackSharpness));
            float backFactor = backCos / max(absGeomL, 1e-4);
            outBackT = neutral.envT * (microT * lerp(1.0, backFactor, 0.65));
        }

        // 3) Internal: 独立体散射轴 + PBRToon 正背面法线压缩（严禁污染 Refl / BgTrans）
        float bodyMu = dot(TransparentBodyAxisTS(st.bodyNormalSlope), lTS);
        float styledMu = TransparentStyleCosine(bodyMu, st.bodyFrontSharpness, st.bodyBackSharpness);
        float bodyWrap = saturate(0.45 + 0.55 * styledMu) * 0.65 + saturate(-styledMu) * 0.45;
        outInt = neutral.envInt * bodyWrap;
    }

    // ════════════════════════════════════════════════════════════
    //  SelectComponent — 按 _ViewComponent 输出合成或独立分量（供隔离回归检验）
    // ════════════════════════════════════════════════════════════
    float3 SelectComponent(float3 cRefl, float3 cBgT, float3 cBackT, float3 cInt)
    {
        if (_ViewComponent < 0.5) return cRefl + cBgT + cBackT + cInt;
        if (_ViewComponent < 1.5) return cRefl;
        if (_ViewComponent < 2.5) return cBgT;
        if (_ViewComponent < 3.5) return cBackT;
        return cInt;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_Forward — 三层正交透明主着色与 UV 分量隔离扫描
    // ════════════════════════════════════════════════════════════
    float4 Frag_Forward(StyleVaryings input, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        TransparentStyleParams st = BuildStyleParams();

        // UV Isolation Sweep: X = signed NdotL [-1,1], Y = cosV [0.04,1.0]
        if (_Sweep > 0.5)
        {
            float nv = lerp(0.04, 1.0, input.uv.y);
            float nl = clamp(2.0 * input.uv.x - 1.0, -1.0, 1.0);
            float sv = sqrt(max(1.0 - nv * nv, 0.0));
            float sl = sqrt(max(1.0 - nl * nl, 0.0));
            float3 vTS = float3(sv, 0.0, nv);
            float3 lTS = float3(sl * cos(_SweepAzimuth), sl * sin(_SweepAzimuth), nl);

            UnifiedTransparentMoments neutral = DecodeNeutral(nv, 1.0);
            UnifiedTransparentMoments styled = PrepareStyledMoments(neutral, st);

            float3 dRefl, dBackT, dInt;
            EvalSingleLightParts(styled, neutral, st, lTS, vTS, dRefl, dBackT, dInt);

            // Synthetic deterministic background test pattern for BgTrans isolation sweep
            float2 bgUV = saturate(input.uv + float2(-sv * 0.12, 0.06) * styled.refractScale * _RefractionStrength * 4.0);
            float d = styled.dispSpread * _DispersionStrength * 0.15;
            float3 bgPattern = float3(
                0.5 + 0.45 * sin((bgUV.x - d) * 18.0) * cos(bgUV.y * 12.0),
                0.5 + 0.45 * sin(bgUV.x * 18.0) * cos(bgUV.y * 12.0),
                0.5 + 0.45 * sin((bgUV.x + d) * 18.0) * cos(bgUV.y * 12.0)
            );
            // Smooth blur attenuation proxy representing roughnessT mip filtering
            bgPattern = lerp(bgPattern, float3(0.5, 0.5, 0.5), saturate(styled.roughnessT * 0.75));

            float3 cRefl = dRefl * _DirectWeight * st.componentGain.x * st.reflTint;
            float3 cBgT = bgPattern * neutral.envT * st.componentGain.y * st.bgTransTint;
            float3 cBackT = dBackT * _DirectWeight * st.componentGain.z;
            float3 cInt = (dInt * _DirectWeight + neutral.envInt * (st.rimIntensity * pow(saturate(1.0 - nv), st.rimPower)))
                        * st.componentGain.w * st.internalTint;
            return float4(SelectComponent(cRefl, cBgT, cBackT, cInt), 1.0);
        }

        float faceSign = IS_FRONT_VFACE(facing, 1.0, -1.0);
        float3 vWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float3 nWS = normalize(input.normalWS) * faceSign;
        if (dot(nWS, vWS) < 0.0)
            nWS = -nWS;

        float3x3 tbn = TransparentBuildTBN(nWS, input.tangentWS);
        float3 vTS = mul(tbn, vWS);
        float NdotV = clamp(vTS.z, 0.04, 1.0);

        float mult = 1.0;
        if (_ThicknessVariation > 1e-4)
        {
            float h = saturate(nWS.y * 0.5 + 0.5);
            float drainage = lerp(1.32, 0.48, h);
            float swirl = 0.5 + 0.5 * sin(input.positionWS.y * 8.5 + input.positionWS.x * 6.5 - input.positionWS.z * 5.0 + _Time.y * 0.35);
            mult = clamp(lerp(1.0, drainage * lerp(0.75, 1.25, swirl), saturate(_ThicknessVariation)), 0.40, 1.40);
        }

        // Layer 2: Neutral decode -> Layer 3a: Pre-integration copy edit
        UnifiedTransparentMoments neutral = DecodeNeutral(NdotV, mult);
        UnifiedTransparentMoments styled = PrepareStyledMoments(neutral, st);

        // Component 1: Single-Pass Refracted + Dispersed + Mip-Blurred Background Transmission
        float3 cBgT = 0.0;
        if (_HasBackgroundTex > 0.5)
        {
            float2 screenUV = input.screenPos.xy / max(input.screenPos.w, 1e-6);
            float3 nVS = normalize(TransformWorldToViewDir(nWS));
            float2 refractOff = -nVS.xy * (styled.refractScale * _RefractionStrength);
            float mip = styled.roughnessT * _BackgroundMaxMip;

            if (styled.dispSpread > 1e-3 && _DispersionStrength > 1e-4)
            {
                float d = styled.dispSpread * _DispersionStrength;
                float rBg = SAMPLE_TEXTURE2D_LOD(_BackgroundTex, sampler_BackgroundTex, saturate(screenUV + refractOff * (1.0 - d)), mip).r;
                float gBg = SAMPLE_TEXTURE2D_LOD(_BackgroundTex, sampler_BackgroundTex, saturate(screenUV + refractOff), mip).g;
                float bBg = SAMPLE_TEXTURE2D_LOD(_BackgroundTex, sampler_BackgroundTex, saturate(screenUV + refractOff * (1.0 + d)), mip).b;
                cBgT = float3(rBg, gBg, bBg) * neutral.envT;
            }
            else
            {
                cBgT = SAMPLE_TEXTURE2D_LOD(_BackgroundTex, sampler_BackgroundTex, saturate(screenUV + refractOff), mip).rgb * neutral.envT;
            }
        }

        // Direct lighting (Main + Additional)
        float3 cRefl = 0.0;
        float3 cBackT = 0.0;
        float3 cInt = 0.0;

        if (_DirectWeight > 0.0)
        {
            Light mainLight = GetMainLight();
            float3 lTS = mul(tbn, SafeNormalize((float3)mainLight.direction));
            float3 rad = mainLight.color * (mainLight.distanceAttenuation * mainLight.shadowAttenuation);
            float3 dr, dbt, di;
            EvalSingleLightParts(styled, neutral, st, lTS, vTS, dr, dbt, di);
            cRefl += rad * dr * _DirectWeight;
            cBackT += rad * dbt * _DirectWeight;
            cInt += rad * di * _DirectWeight;

            #if defined(_ADDITIONAL_LIGHTS)
            uint count = GetAdditionalLightsCount();
            for (uint li = 0u; li < count; ++li)
            {
                Light addL = GetAdditionalLight(li, input.positionWS);
                float3 alTS = mul(tbn, SafeNormalize((float3)addL.direction));
                float3 aRad = addL.color * (addL.distanceAttenuation * addL.shadowAttenuation);
                float3 ar, abt, ai;
                EvalSingleLightParts(styled, neutral, st, alTS, vTS, ar, abt, ai);
                cRefl += aRad * ar * _DirectWeight;
                cBackT += aRad * abt * _DirectWeight;
                cInt += aRad * ai * _DirectWeight;
            }
            #endif
        }

        // Environment reflection & internal ambient return (respecting component boundaries!)
        if (_EnvWeight > 0.0)
        {
            float reflRough = clamp(_Roughness * sqrt(clamp(st.peakWidth, 0.3, 2.5)), 0.04, 1.0);
            float3 reflEnv = EvalEnvT3(reflect(-vWS, nWS), reflRough);
            cRefl += styled.envR * reflEnv * _EnvWeight;

            // Internal ambient uses body axis (tilted by bodyNormalSlope, isolated from Refl!)
            float3 bodyAxisWS = normalize(mul(TransparentBodyAxisTS(st.bodyNormalSlope), tbn));
            float3 intDir = normalize(lerp(-vWS, bodyAxisWS, 0.35 + 0.45 * _ScatterTau / (1.0 + _ScatterTau)));
            float3 intEnv = EvalEnvT3(intDir, max(neutral.roughnessT, 0.35));
            cInt += neutral.envInt * intEnv * _EnvWeight;
        }

        // Optional stylized Fresnel contour rim (strictly isolated to Internal component!)
        if (st.rimIntensity > 0.0)
        {
            float rim = pow(saturate(1.0 - NdotV), st.rimPower) * st.rimIntensity;
            cInt += (0.35 + neutral.envInt) * rim;
        }

        // Layer 3b: Post-integration independent component gains & tints
        cRefl *= st.componentGain.x * st.reflTint;
        cBgT *= st.componentGain.y * st.bgTransTint;
        cBackT *= st.componentGain.z;
        cInt *= st.componentGain.w * st.internalTint;

        float3 color = SelectComponent(cRefl, cBgT, cBackT, cInt);
        float alpha = (_HasBackgroundTex > 0.5 || _ViewComponent >= 0.5)
            ? 1.0
            : saturate(1.0 - dot(neutral.envT, float3(0.3333, 0.3333, 0.3333)));
        return float4(color, alpha);
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_DepthOnly / Frag_DepthNormals — 保留真实几何，不受任何艺术参数污染
    // ════════════════════════════════════════════════════════════
    float4 Frag_DepthOnly(StyleVaryings input) : SV_Target
    {
        return float4(input.positionCS.z, 0.0, 0.0, 1.0);
    }

    float4 Frag_DepthNormals(StyleVaryings input) : SV_Target
    {
        float3 n = normalize(input.normalWS);
        return float4(n * 0.5 + 0.5, 1.0);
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
            #pragma fragment Frag_Forward
            #pragma multi_compile_instancing
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma shader_feature_local_fragment _T2_MOMENT_CACHE
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            Cull Back
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_DepthOnly
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormalsOnly" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_DepthNormals
            #pragma multi_compile_instancing
            ENDHLSL
        }
    }
}
