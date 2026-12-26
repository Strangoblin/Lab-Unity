// ════════════════════════════════════════════════════════════
//  ThinFilm — 肥皂泡类薄膜干涉材质：Airy / 二束反射率，透明预乘叠加
//  依赖 RenderProcessor 的 ThinFilmFunction / PBRFunction / ENVFunction；
//  膜厚随重力排水梯度与流动起伏变化，透射按 1 − R 由混合系数近似。
// ════════════════════════════════════════════════════════════
Shader "Render/ThinFilm"
{
    Properties
    {
        [Header(Film)]
        _FilmThickness ("Film Thickness (nm)", Range(0, 1500)) = 420
        _ThicknessVariation ("Thickness Variation", Range(0, 1)) = 0.6
        _FilmIOR ("Film IOR", Range(1, 2)) = 1.33
        _SubstrateIOR ("Substrate IOR", Range(1, 2)) = 1.0
        [Toggle(_TWO_BEAM)] _UseTwoBeam ("Use Two-Beam Approx", Float) = 0

        [Header(Surface)]
        _Roughness ("Roughness", Range(0.01, 1)) = 0.06
        _Opacity ("Transmission Attenuation", Range(0, 2)) = 1
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Assets/Mine/Special/HLSL/RenderProcessor.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float _FilmThickness;
        float _ThicknessVariation;
        float _FilmIOR;
        float _SubstrateIOR;
        float _UseTwoBeam;
        float _Roughness;
        float _Opacity;
    CBUFFER_END

    struct Attributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct Varyings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        UNITY_VERTEX_INPUT_INSTANCE_ID
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  Vert — 世界位置与法线
    // ════════════════════════════════════════════════════════════
    Varyings Vert(Attributes input)
    {
        Varyings output = (Varyings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_TRANSFER_INSTANCE_ID(input, output);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

        output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        output.positionCS = TransformWorldToHClip(output.positionWS);
        output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag — 厚度场驱动的薄膜反射率、环境反射与主光高光
    // ════════════════════════════════════════════════════════════
    half4 Frag(Varyings input, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
    {
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

        float faceSign = IS_FRONT_VFACE(facing, 1.0, -1.0);
        float3 normalWS = normalize(input.normalWS) * faceSign;
        float3 viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float NdotV = saturate(dot(normalWS, viewDirWS));

        float height = saturate(normalWS.y * 0.5 + 0.5);
        float drainage = lerp(1.35, 0.45, height);
        float swirl = 0.5 + 0.5 * sin(input.positionWS.y * 9.0 + input.positionWS.x * 7.0 + _Time.y * 0.35);
        float thickness = _FilmThickness
            * lerp(1.0, drainage * lerp(0.75, 1.25, swirl), saturate(_ThicknessVariation));

        #if defined(_TWO_BEAM)
            real3 filmFresnel = ThinFilm_TwoBeam(NdotV, thickness, _FilmIOR, _SubstrateIOR);
        #else
            real3 filmFresnel = ThinFilm_Airy(NdotV, thickness, _FilmIOR, _SubstrateIOR);
        #endif

        float roughness = clamp(_Roughness, 0.01, 1.0);
        float3 envReflection = BRDF_Env(filmFresnel, max(NdotV, 1e-4), normalWS, viewDirWS,
            roughness, 1.0, unity_SpecCube0, samplerunity_SpecCube0, unity_SpecCube0_HDR);

        Light mainLight = GetMainLight();
        float NdotL = saturate(dot(normalWS, mainLight.direction));
        float3 H = SafeNormalize(mainLight.direction + viewDirWS);
        float NdotH = saturate(dot(normalWS, H));
        float VdotH = saturate(dot(viewDirWS, H));
        float3 sunSpec = filmFresnel
            * Spec_CK(NdotH, max(NdotV, 1e-4), max(NdotL, 1e-4), VdotH, roughness)
            * mainLight.color * (mainLight.distanceAttenuation * mainLight.shadowAttenuation * NdotL);

        float opacity = saturate(dot(filmFresnel, float3(0.3333, 0.3333, 0.3333)) * _Opacity);
        return half4(envReflection + sunSpec, opacity);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent" }
        Cull Off
        ZWrite Off
        Blend One OneMinusSrcAlpha

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma shader_feature_local_fragment _TWO_BEAM
            ENDHLSL
        }
    }
    Fallback Off
}
