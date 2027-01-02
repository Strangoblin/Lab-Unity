Shader "Hidden/Lab/Neural/MatchedAnisoReference"
{
    Properties
    {
        _Roughness ("Roughness", Float) = 0.615
        _Aspect ("Anisotropy Aspect", Float) = 0.57
        _Rotation ("Tangent Rotation (deg)", Float) = 0
        _F0 ("Specular F0", Float) = 0.45
    }
    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float _Roughness;
        float _Aspect;
        float _Rotation;
        float _F0;
    CBUFFER_END

    struct RefInput
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float4 tangentOS : TANGENT;
    };

    struct RefVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        float4 tangentWS : TEXCOORD2;
    };

    RefVaryings Vert(RefInput input)
    {
        RefVaryings o;
        o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        o.positionCS = TransformWorldToHClip(o.positionWS);
        o.normalWS = TransformObjectToWorldNormal(input.normalOS);
        o.tangentWS = float4(TransformObjectToWorldDir(input.tangentOS.xyz, false),
                             input.tangentOS.w * GetOddNegativeScale());
        return o;
    }

    // Exact anisotropic height-correlated Smith GGX in unit Lambert convention (pi * f_r * N.L).
    float4 Frag(RefVaryings input) : SV_Target
    {
        Light key = GetMainLight();
        float3 n = normalize(input.normalWS);
        float3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float3 light = normalize(key.direction);
        float3 t = input.tangentWS.xyz - n * dot(n, input.tangentWS.xyz);
        if (dot(t, t) < 1e-8)
            t = cross(abs(n.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0), n);
        t = normalize(t);
        float3 b = cross(n, t) * (input.tangentWS.w < 0.0 ? -1.0 : 1.0);
        float3x3 frame = float3x3(t, b, n);

        float3 v = mul(frame, view);
        float3 l = mul(frame, light);
        float u = saturate(l.z);
        float nv = saturate(v.z);
        float3 h = SafeNormalize(l + v);
        float vh = saturate(dot(v, h));
        float f = _F0 + (1.0 - _F0) * pow(1.0 - vh, 5.0);

        float s, c;
        sincos(radians(_Rotation), s, c);
        float2 axis = float2(c, s);
        float2 perp = float2(-s, c);
        float2 hRot = float2(dot(h.xy, axis), dot(h.xy, perp));
        float2 vRot = float2(dot(v.xy, axis), dot(v.xy, perp));
        float2 lRot = float2(dot(l.xy, axis), dot(l.xy, perp));

        float a = _Roughness * _Roughness;
        float2 invAlpha = float2(_Aspect / a, 1.0 / (a * _Aspect));
        float2 slope = hRot * invAlpha;
        float d = dot(slope, slope) + h.z * h.z;
        float density = (invAlpha.x * invAlpha.y) / max(1e-8, d * d);
        float2 viewXY = v.z < 0.0 ? normalize(vRot + float2(1e-12, 0.0)) : vRot;
        float projV = length(float3(viewXY / invAlpha, nv));
        float projL = length(float3(lRot / invAlpha, u));
        float smith = max(1e-8, 2.0 * (u * projV + nv * projL));
        float response = density * f * u / smith;
        return float4(response * key.color * key.distanceAttenuation, 1.0);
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
