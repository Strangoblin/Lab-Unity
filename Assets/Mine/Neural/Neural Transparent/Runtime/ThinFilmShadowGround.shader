Shader "Lab/Neural Transparent/Shadow Ground Preview"
{
    Properties
    {
        _BaseColor ("Ground Albedo", Color) = (0.85, 0.85, 0.85, 1)
        _SphereCenter ("Occluder Sphere Center", Vector) = (0, 0.65, 0, 0.5)
        _ThicknessNm ("Thickness (nm)", Range(0, 2000)) = 340
        _ThicknessVariation ("Thickness Variation", Range(0, 1)) = 0
        _FilmIOR ("Film IOR", Range(1.2, 2.2)) = 2.05
        _SubstrateIOR ("Substrate IOR", Range(1.0, 2.0)) = 1.52
        _CoherenceSigma ("Thickness Spread Sigma", Range(0, 150)) = 6
        _AbsorptionK ("Absorption K", Range(0, 0.0012)) = 0
        _Roughness ("Roughness", Range(0.04, 0.90)) = 0.18
        _DoubleWall ("Double Wall Shell", Float) = 1
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "ThinFilmBSDF.hlsl"
    #include "ThinFilmIBL.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float4 _BaseColor;
        float4 _SphereCenter;
        float _ThicknessNm;
        float _ThicknessVariation;
        float _FilmIOR;
        float _SubstrateIOR;
        float _CoherenceSigma;
        float _AbsorptionK;
        float _Roughness;
        float _DoubleWall;
    CBUFFER_END

    struct GroundAttributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct GroundVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  Vert — 地面世界位置与法线
    // ════════════════════════════════════════════════════════════
    GroundVaryings Vert(GroundAttributes input)
    {
        GroundVaryings output = (GroundVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
        output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        output.positionCS = TransformWorldToHClip(output.positionWS);
        output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  EvalWallTransmission — 解析球壳交点处的薄膜互补透射率
    // ════════════════════════════════════════════════════════════
    float3 EvalWallTransmission(float3 hitPosWS, float3 sphereCenter, float3 lightDirWS)
    {
        float3 nWS = normalize(hitPosWS - sphereCenter);
        float cosL = max(abs(dot(nWS, lightDirWS)), 0.04);
        ThinFilmParams fp;
        fp.cosI = cosL;
        fp.thicknessNm = ThinFilm_ModulateThickness(_ThicknessNm, _ThicknessVariation, hitPosWS, nWS, _Time.y);
        fp.filmIOR = _FilmIOR;
        fp.substrateIOR = _SubstrateIOR;
        fp.coherenceSigmaNm = _CoherenceSigma;
        fp.absorptionK = _AbsorptionK;
        float3 envR, envT;
        ThinFilm_EvaluateNeuralIBL(fp, _Roughness, envR, envT);
        return envT;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag — 独立模拟透明球壳的互补彩色投影（不依赖 PC_Renderer 阴影管线）
    // ════════════════════════════════════════════════════════════
    float4 Frag(GroundVaryings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        Light mainLight = GetMainLight();
        float3 nG = normalize(input.normalWS);
        float ndl = saturate(dot(nG, mainLight.direction));

        // Ray from ground point toward main light intersected with occluder sphere
        float3 c = _SphereCenter.xyz;
        float r = _SphereCenter.w;
        float3 oc = input.positionWS - c;
        float b = dot(oc, mainLight.direction);
        float disc = b * b - (dot(oc, oc) - r * r);

        float3 shadowT = float3(1.0, 1.0, 1.0);
        if (disc > 0.0)
        {
            float s = sqrt(disc);
            float t0 = -b - s;
            float t1 = -b + s;
            if (t0 > 1e-4)
            {
                shadowT *= EvalWallTransmission(input.positionWS + t0 * mainLight.direction, c, mainLight.direction);
            }
            if (_DoubleWall > 0.5 && t1 > 1e-4)
            {
                shadowT *= EvalWallTransmission(input.positionWS + t1 * mainLight.direction, c, mainLight.direction);
            }
        }

        // Subtle grid on ground for spatial grounding
        float2 gx = abs(frac(input.positionWS.xz * 1.5 - 0.5) - 0.5) / max(fwidth(input.positionWS.xz * 1.5), 1e-4);
        float grid = 1.0 - 0.12 * (1.0 - saturate(min(gx.x, gx.y)));
        float3 albedo = _BaseColor.rgb * grid;
        float3 direct = albedo * mainLight.color * ndl * shadowT;
        float3 ambient = albedo * float3(0.14, 0.16, 0.19);
        return float4(direct + ambient, 1.0);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" "RenderType"="Opaque" }

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            Cull Back
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            ENDHLSL
        }
    }
}
