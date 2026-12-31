Shader "Hidden/Lab/Neural/AlignedScatter"
{
    Properties
    {
        _AOTex ("White AO", 2D) = "white" {}
        _NormalTex ("Normal Map", 2D) = "bump" {}
        [NoScaleOffset] _SSSLut ("SSS LUT", 2D) = "black" {}
        _EnableSSS ("SSS", Float) = 1
        _SSSScatter ("Scatter distance", Float) = 0.3
        _SSSWeight ("SSS weight", Float) = 1
        _Roughness ("Roughness", Float) = 0.5
        _Anisotropy ("Anisotropy", Float) = 0.8
        _FillLightIntensity ("Fill", Float) = 0
        _ToonSharpnessFront ("Front compression", Float) = 0
        _ToonSharpnessBack ("Back compression", Float) = 0
    }

    HLSLINCLUDE
    #include "Assets/Mine/Shaders/Render/PBRToon/PBRToonCommon.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
    #include "Assets/Mine/Special/HLSL/ImageProcessor.hlsl"
    #include "Assets/Mine/Special/HLSL/RenderProcessor.hlsl"
    #include "Assets/Mine/Special/HLSL/MathProcessor.hlsl"
    #include "Assets/Mine/Shaders/Render/PBRToon/PBRToonForward.hlsl"
    #include "../Runtime/LobeTransport.hlsl"
    #include "../Runtime/L4Codes.hlsl"
    #include "../Runtime/ScatterRGB.hlsl"

    // ════════════════════════════════════════════════════════════
    //  ToonReflection — PBRToon's white dielectric direct terms. Only
    //  the RGB diffusion evaluation changes. No BTDF or ambient term.
    // ════════════════════════════════════════════════════════════
    float3 ToonReflection(PBRVaryings input, Light key, float3 n, float3 view, float mu)
    {
        float nl = saturate(dot(n,key.direction));
        #if defined(_RGB_LUT)
            float3 radiance = PBRToonDiffuseRadiance(input,key,n,mu,nl,0);
        #else
            float u = mu;
            #if defined(ENABLE_CELTOON)
                u = SlabStyleCosine(mu,_ToonSharpnessFront,_ToonSharpnessBack);
            #endif
            float spread = _SSSScatter * SSS_Curvature(input.positionWS,input.normalWS);
            #if defined(_RGB_INTEGRAL)
                float3 sss = SSS_Integrate(u,spread,float3(1,.35,.2),1024u);
            #else
                float3 sss = NeuralScatterRGB(u,spread);
            #endif
            float wrap = u*.5+.5;
            float3 radiance = lerp(wrap*wrap,sss,_SSSWeight)*key.color*key.distanceAttenuation;
        #endif

        float3 h = SafeNormalize(key.direction+view);
        float vh = saturate(dot(view,h));
        float3 f = F_Fast(float3(.04,.04,.04),vh);
        float roughness = lerp(.1,1.,_Roughness);
        float3 spec = Spec_Unity(saturate(dot(n,h)),saturate(dot(key.direction,h)),vh,
                                dot(input.tangentWS,h),dot(input.bitangentWS,h),roughness,_Anisotropy);
        return radiance*(1-f) + spec*PI*key.color*key.distanceAttenuation*nl*f;
    }

    // ════════════════════════════════════════════════════════════
    //  FragScatter — one mesh frame and one light, changing only the
    //  reflectance kernel. Keep LUT derivatives outside the hemisphere gate.
    // ════════════════════════════════════════════════════════════
    float4 FragScatter(PBRVaryings input) : SV_Target
    {
        #if defined(_RGB_SPREAD) || defined(_RGB_LUT) || defined(_RGB_NETWORK) || defined(_RGB_INTEGRAL)
            float3 n = PBRToonNormalToWorld(input,PBRToonSampleNormalTS(input.uv));
        #else
            float3 n = normalize(input.normalWS);
        #endif
        float3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
        Light key = GetMainLight();
        float mu = dot(n,SafeNormalize((float3)key.direction));
        float nv = clamp(dot(n,view),.06,1);
        #if defined(_SCATTER_FRAME)
            return float4(saturate(mu),saturate(-mu),nv,1);
        #elif defined(_RGB_SPREAD)
            return float4(_SSSScatter*SSS_Curvature(input.positionWS,input.normalWS),saturate(mu),saturate(-mu),1);
        #elif defined(_RGB_LUT) || defined(_RGB_NETWORK) || defined(_RGB_INTEGRAL)
            return float4(ToonReflection(input,key,n,view,mu),1);
        #else
        #if defined(_SCATTER_NEURAL)
            LobeParams p = DecodeLobes(L4Preset(0),nv);
            p.back = 0;
            p.gain = 0;
            float u = mu;
            #if defined(ENABLE_CELTOON)
                u = SlabStyleCosine(mu,_ToonSharpnessFront,_ToonSharpnessBack);
            #endif
            float3 l = float3(sqrt(saturate(1-mu*mu)),0,mu);
            float3 v = float3(sqrt(saturate(1-nv*nv)),0,nv);
            float body = EvaluateLobes(p,l,v,u,float2(1,0)).x;
            float3 rgb = body*key.color*key.distanceAttenuation;
        #else
            float3 rgb = PBRToonDiffuseRadiance(input,key,n,mu,saturate(mu),float3(0,0,0));
        #endif
            return float4(mu > 0 ? rgb : 0,1);
        #endif
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull Back
            ZWrite On
            ZTest LEqual
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex PBRToonBuildVertex
            #pragma fragment FragScatter
            #pragma shader_feature_local_fragment _ _SCATTER_NEURAL _SCATTER_FRAME _RGB_SPREAD _RGB_LUT _RGB_NETWORK _RGB_INTEGRAL
            #pragma shader_feature_local_fragment ENABLE_CELTOON
            ENDHLSL
        }
    }
}
