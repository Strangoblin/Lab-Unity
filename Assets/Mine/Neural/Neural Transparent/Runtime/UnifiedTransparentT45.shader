Shader "Lab/Neural Transparent/Shadow Caster T45"
{
    Properties
    {
        [Header(Unified Transparent Preset T2)]
        [Enum(SoapBubble,0,OilSlick,1,FrostedGlass,2,AmethystCrystal,3,CloudyIce,4,CoatedCrystal,5)] _Preset ("Preset", Float) = 3
        [Toggle(_T2_MOMENT_CACHE)] _UseMomentCache ("Use 288 KiB Moment Cache", Float) = 1
        [NoScaleOffset] _MomentTable ("Preset Moment Cache (64x576)", 2D) = "black" {}

        [Header(Material Physics)]
        _Roughness ("Roughness", Range(0.04, 0.88)) = 0.12
        _BulkIOR ("Bulk IOR", Range(1.00, 2.42)) = 1.78
        _Dispersion ("Dispersion", Range(0.0, 0.08)) = 0.055
        _FilmThicknessNm ("Film Thickness (nm)", Range(0, 1600)) = 0
        _ThicknessVariation ("Thickness Variation", Range(0, 1)) = 0.0
        _FilmIOR ("Film IOR", Range(1.20, 2.45)) = 1.78
        _FilmSigmaNm ("Film Variance Sigma (nm)", Range(0, 60)) = 0
        _BodyAbsorption ("Body Absorption RGB", Vector) = (0.42, 1.55, 0.20, 0)
        _ScatterTau ("Volume Scatter Tau", Range(0, 3)) = 0.06
        _TirFactor ("Internal TIR Factor", Range(0, 1)) = 0.82

        [Header(Forward Background Refraction)]
        [NoScaleOffset] _BackgroundTex ("Background Snapshot", 2D) = "black" {}
        _HasBackgroundTex ("Has Background Snapshot", Float) = 0
        _BackgroundMaxMip ("Background Max Mip", Float) = 6
        _RefractionStrength ("Refraction UV Scale", Range(0, 0.12)) = 0.048
        _DispersionStrength ("RGB Dispersion Scale", Range(0, 1.5)) = 0.65
        _DirectWeight ("Direct Weight", Range(0, 2)) = 1.0
        _EnvWeight ("Environment Weight", Range(0, 2)) = 1.0
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "UnifiedTransparent.hlsl"
    #include "TransparentShadowT4.hlsl"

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
    CBUFFER_END

    struct T45Attributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct T45Varyings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        float4 screenPos : TEXCOORD2;
        float  depthLS : TEXCOORD3;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  DecodeT45 — 复用 T2 共享解码器与 288 KiB 方向矩缓存
    // ════════════════════════════════════════════════════════════
    UnifiedTransparentMoments DecodeT45(float cosAngle, float3 positionWS, float3 normalWS)
    {
        float mult = 1.0;
        if (_ThicknessVariation > 1e-4)
        {
            float h = saturate(normalWS.y * 0.5 + 0.5);
            float drainage = lerp(1.32, 0.48, h);
            float swirl = 0.5 + 0.5 * sin(positionWS.y * 8.5 + positionWS.x * 6.5 - positionWS.z * 5.0 + _Time.y * 0.35);
            mult = clamp(lerp(1.0, drainage * lerp(0.75, 1.25, swirl), saturate(_ThicknessVariation)), 0.40, 1.40);
        }

        UnifiedTransparentMoments m = (UnifiedTransparentMoments)0;
        bool useCache = false;
        int presetIdx = (int)round(_Preset);
        #if defined(_T2_MOMENT_CACHE)
        if (_UseMomentCache > 0.5 && presetIdx >= 0 && presetIdx <= 5)
        {
            m = UnifiedTransparent_SampleCache(_MomentTable, sampler_MomentTable, presetIdx, cosAngle, mult);
            useCache = true;
        }
        #endif

        if (!useCache)
        {
            UnifiedTransparentParams p;
            p.cosV = cosAngle;
            p.roughness = _Roughness;
            p.bulkIOR = _BulkIOR;
            p.dispersion = _Dispersion;
            p.filmThicknessNm = clamp(_FilmThicknessNm * mult, 0.0, 1600.0);
            p.filmIOR = _FilmIOR;
            p.filmSigmaNm = _FilmSigmaNm;
            p.bodyAbsorptionRGB = _BodyAbsorption.xyz;
            p.scatterTau = _ScatterTau;
            p.tirFactor = _TirFactor;
            m = UnifiedTransparent_EvaluateLive(p);
        }
        return m;
    }

    // ════════════════════════════════════════════════════════════
    //  Vert_Forward — 相机视角顶点变换
    // ════════════════════════════════════════════════════════════
    T45Varyings Vert_Forward(T45Attributes input)
    {
        T45Varyings o = (T45Varyings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
        o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        o.positionCS = TransformWorldToHClip(o.positionWS);
        o.normalWS = TransformObjectToWorldNormal(input.normalOS);
        o.screenPos = ComputeScreenPos(o.positionCS);
        return o;
    }

    // ════════════════════════════════════════════════════════════
    //  Vert_LightSpace — 对齐 TransparentLightPass 自定义光空间裁剪投影
    // ════════════════════════════════════════════════════════════
    T45Varyings Vert_LightSpace(T45Attributes input)
    {
        T45Varyings o = (T45Varyings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
        o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        o.normalWS = TransformObjectToWorldNormal(input.normalOS);
        float3 pLS = mul(_TransparentShadowWorldToLight, float4(o.positionWS, 1.0)).xyz;
        float2 uv = (pLS.xy - _TransparentShadowParams.xy) / max(_TransparentShadowParams.zw, 1e-4) + 0.5;
        o.positionCS = float4(uv * 2.0 - 1.0, 0.5, 1.0);
        o.depthLS = TransparentShadowT4_NormalizeDepth(pLS.z);
        return o;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_Forward — 相机可见透明本体（复用 T2 单 Pass）
    // ════════════════════════════════════════════════════════════
    float4 Frag_Forward(T45Varyings input, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float faceSign = IS_FRONT_VFACE(facing, 1.0, -1.0);
        float3 vWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float3 nWS = normalize(input.normalWS) * faceSign;
        if (dot(nWS, vWS) < 0.0) nWS = -nWS;

        float NdotV = clamp(dot(nWS, vWS), 0.04, 1.0);
        UnifiedTransparentMoments m = DecodeT45(NdotV, input.positionWS, nWS);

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
                bgTerm.r = SAMPLE_TEXTURE2D_LOD(_BackgroundTex, sampler_BackgroundTex, saturate(screenUV + refractOff * (1.0 - d)), mip).r;
                bgTerm.g = SAMPLE_TEXTURE2D_LOD(_BackgroundTex, sampler_BackgroundTex, saturate(screenUV + refractOff), mip).g;
                bgTerm.b = SAMPLE_TEXTURE2D_LOD(_BackgroundTex, sampler_BackgroundTex, saturate(screenUV + refractOff * (1.0 + d)), mip).b;
                bgTerm *= m.envT;
            }
            else
            {
                bgTerm = SAMPLE_TEXTURE2D_LOD(_BackgroundTex, sampler_BackgroundTex, saturate(screenUV + refractOff), mip).rgb * m.envT;
            }
        }

        Light mainLight = GetMainLight();
        float3 lWS = mainLight.direction;
        float sNdotL = dot(nWS, lWS);
        float aNdotL = abs(sNdotL);
        float alphaR = max(_Roughness * _Roughness, 0.0016);
        float3 direct = 0.0;
        if (sNdotL > 1e-5)
        {
            float3 H = normalize(vWS + lWS);
            direct += m.envR * (3.14159265359 * Unified_D_GGX(saturate(dot(nWS, H)), alphaR)
                              * Unified_Vis_SmithJoint(NdotV, aNdotL, alphaR) * aNdotL);
        }
        direct += m.envInt * (saturate(0.45 + 0.55 * sNdotL) * 0.65 + saturate(-sNdotL) * 0.45);
        direct *= mainLight.color * _DirectWeight;

        float3 reflDir = reflect(-vWS, nWS);
        float3 win1 = normalize(float3(0.45, 0.65, -0.60));
        float k = 32.0 / (1.0 + 32.0 * _Roughness * _Roughness);
        float3 envC = float3(0.16, 0.19, 0.24) + float3(5.4, 4.9, 4.2) * exp(k * (dot(reflDir, win1) - 1.0));
        float3 color = bgTerm + direct + (m.envR * envC + m.envInt * float3(0.28, 0.30, 0.34)) * _EnvWeight;
        float alpha = _HasBackgroundTex > 0.5 ? 1.0 : saturate(1.0 - dot(m.envT, float3(0.3333, 0.3333, 0.3333)));
        return float4(color, alpha);
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_ShadowColor — TransparentShadowColor Pass（同步 TransparentFeature）
    // ════════════════════════════════════════════════════════════
    float4 Frag_ShadowColor(T45Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        Light mainLight = GetMainLight();
        float3 nWS = normalize(input.normalWS);
        float cosL = clamp(abs(dot(nWS, mainLight.direction)), 0.04, 1.0);
        UnifiedTransparentMoments m = DecodeT45(cosL, input.positionWS, nWS);

        float3 wallT = sqrt(saturate(m.envT));
        float lensPower = saturate((_BulkIOR - 1.0) / 1.42);
        if (_FilmThicknessNm > 1.0 && _TirFactor < 0.05)
            lensPower = 0.0;
        float dispNorm = saturate(_Dispersion / 0.08);
        float packedA = TransparentShadowT4_PackOptics(lensPower, dispNorm, _Roughness);
        return float4(wallT, packedA);
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_ShadowDepthRG — 缺口 1 补齐：RG16F 双面深度 (R=minZ, G=1-maxZ)
    //  单次 BlendOp Min 即可同时写入最近入射面与最远出射面，兼容 D3D12 与 Metal。
    // ════════════════════════════════════════════════════════════
    float4 Frag_ShadowDepthRG(T45Varyings input) : SV_Target
    {
        return float4(input.depthLS, 1.0 - input.depthLS, 0.0, 1.0);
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
            #pragma vertex Vert_Forward
            #pragma fragment Frag_Forward
            #pragma multi_compile_instancing
            #pragma shader_feature_local_fragment _T2_MOMENT_CACHE
            ENDHLSL
        }

        Pass
        {
            Name "TransparentShadowColor"
            Tags { "LightMode"="TransparentShadowColor" }
            Cull Off
            ZWrite Off
            ZTest Always
            BlendOp Add, Max
            Blend Zero SrcColor, One One

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert_LightSpace
            #pragma fragment Frag_ShadowColor
            #pragma multi_compile_instancing
            #pragma shader_feature_local_fragment _T2_MOMENT_CACHE
            ENDHLSL
        }

        Pass
        {
            Name "TransparentShadowDepthRG"
            Tags { "LightMode"="TransparentShadowDepth" }
            Cull Off
            ZWrite Off
            ZTest Always
            BlendOp Min
            Blend One One

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert_LightSpace
            #pragma fragment Frag_ShadowDepthRG
            #pragma multi_compile_instancing
            ENDHLSL
        }
    }
}
