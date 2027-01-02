Shader "Lab/Neural Transparent/Thin Film T1.0"
{
    Properties
    {
        [Header(Thin Film)]
        _ThicknessNm ("Thickness (nm)", Range(0, 2000)) = 420
        _FilmIOR ("Film IOR (n1)", Range(1.2, 2.2)) = 1.50
        _SubstrateIOR ("Substrate IOR (n2)", Range(1.0, 2.0)) = 1.33
        _CoherenceSigma ("Thickness Spread Sigma (nm)", Range(0, 150)) = 32
        _AbsorptionK ("Absorption K (nm^-1)", Range(0, 0.0012)) = 0.00025

        [Header(Verification)]
        [Enum(NeuralR,0,NeuralT,1,ThreeWavR,2,ThreeWavT,3,IncoherentR,4)] _Mode ("Output", Float) = 0
        [ToggleUI] _Sweep ("UV Parameter Sweep", Float) = 0
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "ThinFilmSpectral.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float _ThicknessNm;
        float _FilmIOR;
        float _SubstrateIOR;
        float _CoherenceSigma;
        float _AbsorptionK;
        float _Mode;
        float _Sweep;
    CBUFFER_END

    struct ThinFilmAttributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float2 uv : TEXCOORD0;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct ThinFilmVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        float2 uv : TEXCOORD2;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  Vert — 世界位置、法线与 UV
    // ════════════════════════════════════════════════════════════
    ThinFilmVaryings Vert(ThinFilmAttributes input)
    {
        ThinFilmVaryings output = (ThinFilmVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
        output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        output.positionCS = TransformWorldToHClip(output.positionWS);
        output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        output.uv = input.uv;
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag — UV 参数扫描或 3D 球面双面薄膜反射/透射输出
    // ════════════════════════════════════════════════════════════
    float4 Frag(ThinFilmVaryings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        ThinFilmParams p;
        p.filmIOR = _FilmIOR;
        p.substrateIOR = _SubstrateIOR;
        p.coherenceSigmaNm = _CoherenceSigma;
        p.absorptionK = _AbsorptionK;

        if (_Sweep > 0.5)
        {
            p.thicknessNm = input.uv.x * 2000.0;
            p.cosI = lerp(0.02, 1.0, input.uv.y);
        }
        else
        {
            float3 v = GetWorldSpaceNormalizeViewDir(input.positionWS);
            float3 n = normalize(input.normalWS);
            p.cosI = abs(dot(n, v));
            p.thicknessNm = _ThicknessNm;
        }

        float3 r, t;
        if (_Mode < 1.5)
        {
            ThinFilm_EvaluateNeural(p, r, t);
            return float4(_Mode < 0.5 ? r : t, 1.0);
        }
        if (_Mode < 3.5)
        {
            ThinFilm_Evaluate3Wav(p, r, t);
            return float4(_Mode < 2.5 ? r : t, 1.0);
        }
        ThinFilm_EvaluateIncoherent(p, r, t);
        return float4(r, 1.0);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" "RenderType"="Opaque" }

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull Off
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
