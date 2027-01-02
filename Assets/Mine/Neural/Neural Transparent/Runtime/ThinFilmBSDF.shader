Shader "Lab/Neural Transparent/Thin Film BSDF"
{
    Properties
    {
        [Header(Thin Film Optics)]
        _ThicknessNm ("Thickness (nm)", Range(0, 2000)) = 780
        _ThicknessVariation ("Thickness Variation", Range(0, 1)) = 0
        _FilmIOR ("Film IOR (n1)", Range(1.2, 2.2)) = 1.50
        _SubstrateIOR ("Substrate IOR (n2)", Range(1.0, 2.0)) = 1.33
        _CoherenceSigma ("Thickness Spread Sigma (nm)", Range(0, 150)) = 32
        _AbsorptionK ("Absorption K (nm^-1)", Range(0, 0.0012)) = 0.00025

        [Header(Microfacet BSDF)]
        _Roughness ("Roughness", Range(0.04, 1.0)) = 0.22
        _DirectWeight ("Direct Light Weight", Range(0, 2)) = 1
        _BacklitWeight ("Backlit Transmission Weight", Range(0, 2)) = 1
        _EnvWeight ("Environment Weight", Range(0, 2)) = 0
        [Enum(Off,0,Front,1,Back,2)] _Cull ("Cull Mode", Float) = 0

        [Header(Environment Source)]
        [Enum(URPProbe,0,WhiteFurnace,1,GradientSky,2,BrightWindow,3)] _EnvSource ("Env Source", Float) = 0
        [Toggle(_THINFILM_NEURAL_IBL)] _UseNeuralIBL ("Use Neural Rough IBL (T1.2)", Float) = 0

        [Header(Verification)]
        [Enum(FullNeural,0,Full3Wav,1,DirectNeural,2,Direct3Wav,3,BgTransNeural,4,EnvOnly,5)] _Mode ("Output Mode", Float) = 0
        [ToggleUI] _Sweep ("UV Parameter Sweep", Float) = 0
        _SweepViewCos ("Sweep View Cos", Range(0.02, 1.0)) = 0.70
        _SweepAzimuth ("Sweep Azimuth (rad)", Range(0, 3.141593)) = 0
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "ThinFilmBSDF.hlsl"
    #if defined(_THINFILM_NEURAL_IBL)
        #include "ThinFilmIBL.hlsl"
    #endif

    CBUFFER_START(UnityPerMaterial)
        float _ThicknessNm;
        float _ThicknessVariation;
        float _FilmIOR;
        float _SubstrateIOR;
        float _CoherenceSigma;
        float _AbsorptionK;
        float _Roughness;
        float _DirectWeight;
        float _BacklitWeight;
        float _EnvWeight;
        float _Cull;
        float _EnvSource;
        float _UseNeuralIBL;
        float _Mode;
        float _Sweep;
        float _SweepViewCos;
        float _SweepAzimuth;
    CBUFFER_END

    struct BSDFAppAttributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float2 uv : TEXCOORD0;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct BSDFVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        float2 uv : TEXCOORD2;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  Vert — 世界空间位置、法线与 UV
    // ════════════════════════════════════════════════════════════
    BSDFVaryings Vert(BSDFAppAttributes input)
    {
        BSDFVaryings output = (BSDFVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
        output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        output.positionCS = TransformWorldToHClip(output.positionWS);
        output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        output.uv = input.uv;
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  PrepareSurface — 组装法线、视线、膜厚场与薄膜参数
    // ════════════════════════════════════════════════════════════
    void PrepareSurface(BSDFVaryings input, float faceSign, out float3 nWS, out float3 vWS, out float thicknessNm)
    {
        vWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
        nWS = normalize(input.normalWS) * faceSign;
        if (dot(nWS, vWS) < 0.0)
            nWS = -nWS;
        thicknessNm = ThinFilm_ModulateThickness(_ThicknessNm, _ThicknessVariation, input.positionWS, nWS, _Time.y);
    }

    // ════════════════════════════════════════════════════════════
    //  EvalAnalyticEnvColor — 隔离环境光源采样（供白炉、渐变、亮窗与 URP 探针验证）
    // ════════════════════════════════════════════════════════════
    float3 EvalEnvDirection(float3 dirWS, float roughness)
    {
        if (_EnvSource < 0.5)
        {
            return GlossyEnvironmentReflection(dirWS, roughness, 1.0);
        }
        if (_EnvSource < 1.5)
        {
            return float3(1.0, 1.0, 1.0);
        }
        if (_EnvSource < 2.5)
        {
            float t = saturate(dirWS.y * 0.5 + 0.5);
            return lerp(float3(0.22, 0.28, 0.36), float3(1.15, 1.05, 0.92), t);
        }
        // BrightWindow: spherical Gaussian window centered at normalize(0.45, 0.62, -0.64)
        float3 winDir = normalize(float3(0.45, 0.62, -0.64));
        float kappa = 36.0 / (1.0 + 36.0 * roughness * roughness);
        float sg = exp(kappa * (dot(dirWS, winDir) - 1.0));
        return float3(0.14, 0.16, 0.20) + float3(6.5, 5.2, 3.8) * sg;
    }

    // ════════════════════════════════════════════════════════════
    //  EvaluateBackgroundT — 计算每通道背景透射率（平滑或 T1.2 粗糙积分）
    // ════════════════════════════════════════════════════════════
    float3 EvaluateBackgroundT(float NdotV, float thicknessNm, bool useThreeWav)
    {
        ThinFilmParams fp;
        fp.cosI = max(NdotV, 0.02);
        fp.thicknessNm = thicknessNm;
        fp.filmIOR = _FilmIOR;
        fp.substrateIOR = _SubstrateIOR;
        fp.coherenceSigmaNm = _CoherenceSigma;
        fp.absorptionK = _AbsorptionK;

        float3 r, t;
        #if defined(_THINFILM_NEURAL_IBL)
        if (!useThreeWav)
        {
            float3 envR, envT;
            ThinFilm_EvaluateNeuralIBL(fp, _Roughness, envR, envT);
            return envT;
        }
        #endif
        if (useThreeWav)
            ThinFilm_Evaluate3Wav(fp, r, t);
        else
            ThinFilm_EvaluateNeural(fp, r, t);
        return t;
    }

    // ════════════════════════════════════════════════════════════
    //  Pass 0: TransmissionMultiply — 将背后场景按每通道互补透射率衰减
    // ════════════════════════════════════════════════════════════
    float4 Frag_Transmission(BSDFVaryings input, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        if (_Sweep > 0.5 || _Mode >= 1.5)
            return float4(1.0, 1.0, 1.0, 1.0);

        float faceSign = IS_FRONT_VFACE(facing, 1.0, -1.0);
        float3 nWS, vWS;
        float thicknessNm;
        PrepareSurface(input, faceSign, nWS, vWS, thicknessNm);

        float NdotV = saturate(dot(nWS, vWS));
        bool useThreeWav = (_Mode >= 0.5 && _Mode < 1.5);
        float3 bgT = EvaluateBackgroundT(NdotV, thicknessNm, useThreeWav);
        return float4(bgT, 1.0);
    }

    // ════════════════════════════════════════════════════════════
    //  Pass 1: Forward — 直射反射、背光粗糙透射与环境光叠加
    // ════════════════════════════════════════════════════════════
    float4 Frag_Forward(BSDFVaryings input, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        bool useThreeWav = (_Mode >= 0.5 && _Mode < 1.5) || (_Mode >= 2.5 && _Mode < 3.5);

        if (_Sweep > 0.5)
        {
            ThinFilmBSDFInput s;
            float nv = clamp(_SweepViewCos, 0.02, 1.0);
            float nl = clamp(2.0 * input.uv.x - 1.0, -1.0, 1.0);
            float sv = sqrt(max(1.0 - nv * nv, 0.0));
            float sl = sqrt(max(1.0 - nl * nl, 0.0));
            s.normalWS = float3(0.0, 0.0, 1.0);
            s.viewDirWS = float3(sv, 0.0, nv);
            s.lightDirWS = float3(sl * cos(_SweepAzimuth), sl * sin(_SweepAzimuth), nl);
            s.thicknessNm = _Mode >= 4.5 ? (input.uv.x * 2000.0) : _ThicknessNm;
            s.filmIOR = _FilmIOR;
            s.substrateIOR = _SubstrateIOR;
            s.coherenceSigmaNm = _CoherenceSigma;
            s.absorptionK = _AbsorptionK;
            s.roughness = _Mode >= 4.5 ? lerp(0.04, 0.90, input.uv.y) : lerp(0.04, 0.90, input.uv.y);

            if (_Mode >= 4.5)
            {
                // EnvOnly sweep: X = thickness 0..2000 nm, Y = roughness 0.04..0.90 at _SweepViewCos
                ThinFilmParams fp;
                fp.cosI = nv;
                fp.thicknessNm = input.uv.x * 2000.0;
                fp.filmIOR = _FilmIOR;
                fp.substrateIOR = _SubstrateIOR;
                fp.coherenceSigmaNm = _CoherenceSigma;
                fp.absorptionK = _AbsorptionK;
                float3 envR, envT;
                #if defined(_THINFILM_NEURAL_IBL)
                ThinFilm_EvaluateNeuralIBL(fp, s.roughness, envR, envT);
                #else
                if (useThreeWav) ThinFilm_Evaluate3Wav(fp, envR, envT);
                else ThinFilm_EvaluateNeural(fp, envR, envT);
                #endif
                return float4(envR, dot(envT, float3(0.3333, 0.3333, 0.3333)));
            }

            if (_Mode >= 3.5 && _Mode < 4.5)
            {
                float3 bgT = EvaluateBackgroundT(lerp(0.02, 1.0, input.uv.y), input.uv.x * 2000.0, false);
                return float4(bgT, 1.0);
            }

            float3 dr, dt;
            ThinFilm_EvaluateDirectBSDF(s, useThreeWav, dr, dt);
            return float4(dr * _DirectWeight + dt * _BacklitWeight, 1.0);
        }

        float faceSign = IS_FRONT_VFACE(facing, 1.0, -1.0);
        float3 nWS, vWS;
        float thicknessNm;
        PrepareSurface(input, faceSign, nWS, vWS, thicknessNm);
        float NdotV = max(dot(nWS, vWS), 0.02);

        if (_Mode >= 3.5 && _Mode < 4.5)
        {
            return float4(EvaluateBackgroundT(NdotV, thicknessNm, false), 1.0);
        }

        float3 total = 0.0;

        // Direct lighting (Main + Additional URP lights)
        if (_Mode < 3.5 && (_DirectWeight > 0.0 || _BacklitWeight > 0.0))
        {
            ThinFilmBSDFInput s;
            s.normalWS = nWS;
            s.viewDirWS = vWS;
            s.thicknessNm = thicknessNm;
            s.filmIOR = _FilmIOR;
            s.substrateIOR = _SubstrateIOR;
            s.coherenceSigmaNm = _CoherenceSigma;
            s.absorptionK = _AbsorptionK;
            s.roughness = _Roughness;

            Light mainLight = GetMainLight();
            s.lightDirWS = mainLight.direction;
            float3 dr, dt;
            ThinFilm_EvaluateDirectBSDF(s, useThreeWav, dr, dt);
            float3 mainRad = mainLight.color * (mainLight.distanceAttenuation * mainLight.shadowAttenuation);
            total += mainRad * (dr * _DirectWeight + dt * _BacklitWeight);

            #if defined(_ADDITIONAL_LIGHTS)
            uint lightCount = GetAdditionalLightsCount();
            for (uint li = 0u; li < lightCount; ++li)
            {
                Light addLight = GetAdditionalLight(li, input.positionWS);
                s.lightDirWS = addLight.direction;
                float3 ar, at;
                ThinFilm_EvaluateDirectBSDF(s, useThreeWav, ar, at);
                float3 addRad = addLight.color * (addLight.distanceAttenuation * addLight.shadowAttenuation);
                total += addRad * (ar * _DirectWeight + at * _BacklitWeight);
            }
            #endif
        }

        // Environment IBL Reflection (+ rough-integrated transmittance for WhiteFurnace check)
        if ((_Mode < 1.5 || _Mode >= 4.5) && _EnvWeight > 0.0)
        {
            ThinFilmParams fp;
            fp.cosI = NdotV;
            fp.thicknessNm = thicknessNm;
            fp.filmIOR = _FilmIOR;
            fp.substrateIOR = _SubstrateIOR;
            fp.coherenceSigmaNm = _CoherenceSigma;
            fp.absorptionK = _AbsorptionK;

            float3 envR, envT;
            #if defined(_THINFILM_NEURAL_IBL)
            if (!useThreeWav)
            {
                ThinFilm_EvaluateNeuralIBL(fp, _Roughness, envR, envT);
            }
            else
            {
                ThinFilm_Evaluate3Wav(fp, envR, envT);
            }
            #else
            if (useThreeWav)
                ThinFilm_Evaluate3Wav(fp, envR, envT);
            else
                ThinFilm_EvaluateNeural(fp, envR, envT);
            #endif

            float3 reflDir = reflect(-vWS, nWS);
            float3 envColor = EvalEnvDirection(reflDir, _Roughness);
            total += envR * envColor * _EnvWeight;
        }

        return float4(total, 1.0);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }

        Pass
        {
            Name "TransmissionMultiply"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull [_Cull]
            ZWrite Off
            ZTest LEqual
            Blend Zero SrcColor

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_Transmission
            #pragma multi_compile_instancing
            #pragma shader_feature_local_fragment _THINFILM_NEURAL_IBL
            ENDHLSL
        }

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            Cull [_Cull]
            ZWrite Off
            ZTest LEqual
            Blend One One

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_Forward
            #pragma multi_compile_instancing
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma shader_feature_local_fragment _THINFILM_NEURAL_IBL
            ENDHLSL
        }
    }
}
