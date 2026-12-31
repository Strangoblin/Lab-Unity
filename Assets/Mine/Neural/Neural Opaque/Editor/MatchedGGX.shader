Shader "Hidden/Lab/Neural/MatchedGGX"
{
    Properties
    {
        _PeakWidth ("Sweep width", Float) = 1
        _Diagnostic ("Diagnostic group", Float) = 0
    }
    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "../Runtime/LobeTransport.hlsl"
    #include "../Runtime/L4Codes.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float _PeakWidth;
        float _Diagnostic;
    CBUFFER_END

    struct ReferenceInput
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float4 tangentOS : TANGENT;
    };

    struct ReferenceVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        float4 tangentWS : TEXCOORD2;
    };

    ReferenceVaryings Vert(ReferenceInput input)
    {
        ReferenceVaryings output;
        output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
        output.positionCS = TransformWorldToHClip(output.positionWS);
        output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        output.tangentWS = float4(TransformObjectToWorldDir(input.tangentOS.xyz,false),
                                  input.tangentOS.w*GetOddNegativeScale());
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  GGXClosure — normalize the decoded slope distribution. The first
    //  channel uses Schlick masking, the second height-correlated Smith.
    // ════════════════════════════════════════════════════════════
    float2 GGXClosure(float2 inverseAlpha, float3 l, float3 v, float3 h, float f)
    {
        float u = saturate(l.z), nv = saturate(v.z);
        float2 slope = h.xy*inverseAlpha;
        float d = dot(slope,slope)+h.z*h.z;
        float density = inverseAlpha.x*inverseAlpha.y/max(d*d,1e-8);
        float roughness = sqrt(rsqrt(inverseAlpha.x*inverseAlpha.y));
        float k = (roughness+1)*(roughness+1)*.125;
        float schlick = 4*lerp(k,1,u)*lerp(k,1,nv);
        // The reference clamps a slightly negative interpolated N.V to zero
        // in visibility only. Preserve the true half vector at the silhouette.
        float2 viewSlope = v.z < 0 ? normalize(v.xy) : v.xy;
        float smith = 2*(u*length(float3(viewSlope/inverseAlpha,nv))+
                         nv*length(float3(l.xy/inverseAlpha,u)));
        return density*f*u/max(float2(schlick,smith),1e-8);
    }

    // ════════════════════════════════════════════════════════════
    //  GGXSweep — grouped diagnostics. Preserve the original view for
    //  the half vector and clamp only the input of the trained decoder.
    // ════════════════════════════════════════════════════════════
    float3 GGXSweep(float3 l, float3 v)
    {
        const float rough = .42+.39*.5;
        const float alpha = rough*rough;
        float nv = clamp(v.z,.06,1);
        LobeParams p = DecodeLobes(L4Preset(1),nv);
        p.shape.xy /= _PeakWidth;
        float3 h = SafeNormalize(l+v);
        float f = .45+.55*pow(1-saturate(dot(v,h)),5);
        if (_Diagnostic < 1.5)
        {
            float3 tilted = float3(v.xy*sqrt(saturate(1-nv*nv)/max(dot(v.xy,v.xy),1e-10)),nv);
            float clamped = EvaluateLobes(p,l,tilted,l.z,float2(1,0)).y;
            float original = EvaluateLobes(p,l,v,l.z,float2(1,0)).y;
            // L4 teacher(t=.5). Width dilates slopes only, as in the original fit.
            const float k = (rough+1)*(rough+1)/8;
            float u = saturate(l.z);
            float2 slope = h.xy/(alpha*_PeakWidth);
            float d = dot(slope,slope)+h.z*h.z;
            float teacher = f*u/(4*alpha*alpha*d*d*lerp(k,1,u)*lerp(k,1,nv));
            return float3(clamped,original,teacher);
        }
        float2 response = GGXClosure(p.shape.xy,l,v,h,f);
        if (_Diagnostic > 2.5)
        {
            // Same visibility with no decoder, or a single normal-incidence
            // decode. The last channel checks the normalizing denominator.
            float2 frozen = DecodeLobes(L4Preset(1),1).shape.xy/_PeakWidth;
            float2 analytic = rcp(alpha*_PeakWidth).xx;
            float2 target = rcp(.55*.55).xx;
            return float3(GGXClosure(analytic,l,v,h,f).y,GGXClosure(frozen,l,v,h,f).y,
                          GGXClosure(target,l,v,h,f).y);
        }
        LobeParams reverse = DecodeLobes(L4Preset(1),clamp(l.z,.06,1));
        float2 symmetric = sqrt(p.shape.xy*(reverse.shape.xy/_PeakWidth));
        return float3(response,GGXClosure(symmetric,l,v,h,f).y);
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
        if (_Diagnostic > .5)
        {
            float3 t = input.tangentWS.xyz-n*dot(n,input.tangentWS.xyz);
            if (dot(t,t) < 1e-8)
                t = cross(abs(n.y)<.99 ? float3(0,1,0) : float3(1,0,0),n);
            t = normalize(t);
            float3x3 frame = float3x3(t,cross(n,t)*(input.tangentWS.w<0 ? -1 : 1),n);
            return float4(GGXSweep(mul(frame,l),mul(frame,v))*key.color*key.distanceAttenuation,1);
        }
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
