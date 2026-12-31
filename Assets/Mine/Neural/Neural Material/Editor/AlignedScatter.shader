Shader "Hidden/Lab/Neural/AlignedScatter"
{
    Properties
    {
        _AOTex ("White AO", 2D) = "white" {}
        [NoScaleOffset] _SSSLut ("SSS LUT", 2D) = "black" {}
        _EnableSSS ("SSS", Float) = 1
        _SSSScatter ("Scatter distance", Float) = 0.3
        _SSSWeight ("SSS weight", Float) = 1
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

    // ════════════════════════════════════════════════════════════
    //  FragScatter — one mesh frame and one light, changing only the
    //  reflectance kernel. Keep LUT derivatives outside the hemisphere gate.
    // ════════════════════════════════════════════════════════════
    float4 FragScatter(PBRVaryings input) : SV_Target
    {
        float3 n = normalize(input.normalWS);
        float3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
        Light key = GetMainLight();
        float mu = dot(n,SafeNormalize((float3)key.direction));
        float nv = clamp(dot(n,view),.06,1);
        #if defined(_SCATTER_FRAME)
            return float4(saturate(mu),saturate(-mu),nv,1);
        #elif defined(_SCATTER_NEURAL)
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
        #if !defined(_SCATTER_FRAME)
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
            #pragma shader_feature_local_fragment _ _SCATTER_NEURAL _SCATTER_FRAME
            #pragma shader_feature_local_fragment ENABLE_CELTOON
            ENDHLSL
        }
    }
}
