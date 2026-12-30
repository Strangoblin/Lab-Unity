// ════════════════════════════════════════════════════════════
//  LandformPreview — 仅供实验场景观察网格和单通道地貌，不做材质细节。
// ════════════════════════════════════════════════════════════
Shader "TerrainSurface/LandformPreview"
{
    Properties
    {
        [NoScaleOffset] _Landform ("Landform", 2D) = "gray" {}
        [Toggle] _Mountain ("Snow mountain", Float) = 0
        [Enum(Combined,0,Geometry,1,Landform,2)] _View ("View", Float) = 0
    }
    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    TEXTURE2D(_Landform);
    SAMPLER(sampler_Landform);
    CBUFFER_START(UnityPerMaterial)
        float4 _Landform_TexelSize;
        float _Mountain;
        float _View;
    CBUFFER_END

    struct Attributes
    {
        float3 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float2 uv : TEXCOORD0;
    };
    struct Varyings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        float2 uv : TEXCOORD2;
    };
    Varyings Vert(Attributes input)
    {
        Varyings o;
        o.positionWS = TransformObjectToWorld(input.positionOS);
        o.positionCS = TransformWorldToHClip(o.positionWS);
        o.normalWS = TransformObjectToWorldNormal(input.normalOS);
        o.uv = input.uv + (.5 - input.uv) * _Landform_TexelSize.xy;
        return o;
    }

    half4 Frag(Varyings input) : SV_Target
    {
        float mask = SAMPLE_TEXTURE2D(_Landform, sampler_Landform, input.uv).r;
        if (_View > 1.5) return half4(mask.xxx, 1);
        float3 n = normalize(input.normalWS);
        float3 lightDir = GetMainLight().direction;
        float ndl = dot(n, lightDir);
        float tone = smoothstep(-.16, .84, ndl);
        if (_View > .5) return half4(lerp(.09, .82, tone).xxx, 1);

        float3 sand = lerp(float3(.148,.032,.025), float3(1.03,.544,.195), smoothstep(-.04,.69,ndl));
        sand *= 1 + .23 * (mask - .5);
        float3 rock = lerp(float3(.013,.026,.068), float3(.24,.215,.205), tone);
        float3 snow = lerp(float3(.142,.277,.53), float3(1.04,.978,.895), tone);
        float3 color = lerp(sand, lerp(rock, snow, mask), _Mountain);
        float distanceWS = distance(_WorldSpaceCameraPos, input.positionWS);
        float fog = (1 - exp(-.000003 * distanceWS * distanceWS)) * exp(-.012 * max(input.positionWS.y, 0));
        return half4(lerp(color, float3(.68,.79,.91), fog), 1);
    }
    ENDHLSL
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            ENDHLSL
        }
        UsePass "TerrainSurface/TerrainSurface/DepthOnly"
        UsePass "TerrainSurface/TerrainSurface/DepthNormals"
    }
}
