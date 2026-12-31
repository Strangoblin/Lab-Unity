Shader "Hidden/Lab/Neural/MatchedGGX"
{
    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

    struct ReferenceInput
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
    };

    struct ReferenceVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
    };

    ReferenceVaryings Vert(ReferenceInput input)
    {
        ReferenceVaryings output;
        output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        output.positionCS = TransformWorldToHClip(output.positionWS);
        output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag — independent single-scatter Smith GGX in the unit Lambert convention.
    // ════════════════════════════════════════════════════════════
    float4 Frag(ReferenceVaryings input) : SV_Target
    {
        Light key = GetMainLight();
        float3 n = normalize(input.normalWS);
        float3 v = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float3 l = normalize(key.direction);
        float3 h = SafeNormalize(l+v);
        float u = saturate(dot(n,l)), nv = saturate(dot(n,v));
        float nh = saturate(dot(n,h));
        const float a2 = .55*.55*.55*.55;
        float d = 1+(a2-1)*nh*nh;
        float f = .45+.55*pow(1-saturate(dot(v,h)),5);
        float g = u*sqrt(a2+(1-a2)*nv*nv)+nv*sqrt(a2+(1-a2)*u*u);
        float response = a2*f*u/(d*d*max(2*g,1e-8));
        return float4(response*key.color*key.distanceAttenuation,1);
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
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            ENDHLSL
        }
    }
}
