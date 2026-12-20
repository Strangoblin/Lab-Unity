// ═══════════════════════════════════════════════════════════════
//  SpecularGI — SSSR screen trace with cubemap fallback.
// ═══════════════════════════════════════════════════════════════
Shader "PostProcess/SpecularGI"
{
    Properties { }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/EntityLighting.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/ImageBasedLighting.hlsl"
    #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareNormalsTexture.hlsl"

    TEXTURE2D_X(_SpecularGITexture);
    TEXTURE2D_X(_SSCCloudTexture);

    CBUFFER_START(UnityPerMaterial)
        float4 _TraceParams;
        float4 _SSGIPyramidSize;
        float4 _SSGICloudCenterMiddle;
        float4 _SSGICloudSize;
        float4 _SSGICloudTexSize;
        float4 _SSGIEnvFlags;
        int _SSGIPyramidMipCount;
        float _Roughness;
        float _Intensity;
        float _SpatialRadius;
        float _FrameIndex;
        float _DebugMode;
    CBUFFER_END

    #define SCREEN_TRACE_LOAD_DEPTH(pixel) LOAD_TEXTURE2D_X(_CameraDepthTexture, pixel).r
    #include "Assets/Mine/Special/HLSL/RayProcessor.hlsl"
    #undef SCREEN_TRACE_LOAD_DEPTH
    #include "Assets/Mine/Shaders/PostProcess/SSGI/ScreenSpaceTrace.hlsl"
    #include "Assets/Mine/Shaders/PostProcess/SSGI/SSGITransparentTrace.hlsl"

    bool SpecularGI_Receiver(float2 uv, out float rawDepth, out float3 normalWS)
    {
        float opaqueRaw = SST_SampleDepth(uv);
        float3 opaqueNormal = SampleSceneNormals(uv);
        bool selected = SSGI_SelectReceiver(uv, opaqueRaw, opaqueNormal, rawDepth, normalWS);
        return selected && dot(normalWS, normalWS) > 0.25;
    }

    #include "Assets/Mine/Shaders/PostProcess/SSGI/SpecularGI/SpecularGISampling.hlsl"
    #include "Assets/Mine/Shaders/PostProcess/SSGI/SpecularGI/SpecularGITrace.hlsl"
    #include "Assets/Mine/Shaders/PostProcess/SSGI/SpecularGI/SpecularGIFilter.hlsl"

    // ════════════════════════════════════════════════════════════
    //  Trace — screen hit first, cubemap on misses and low-confidence edges
    // ════════════════════════════════════════════════════════════
    half4 Frag_Trace(Varyings input) : SV_Target
    {
        float2 uv = input.texcoord;
        float2 sampleUV = SST_SnapToDepthPixelCenter(uv);
        float rawDepth;
        float3 normalWS;
        if (!SpecularGI_Receiver(sampleUV, rawDepth, normalWS))
            return 0.0;

        float3 positionWS = SST_WorldPosition(sampleUV, rawDepth);
        normalWS = normalize(normalWS);
        float3 viewDirectionWS = -GetWorldSpaceNormalizeViewDir(positionWS);
        if (dot(normalWS, -viewDirectionWS) <= 0.0)
            return 0.0;

        float roughness = SpecularGI_SampleRoughness(sampleUV);
        // Matte surfaces skip screen-space ray tracing when material smoothness mode is active.
        if (_SSGIEnvFlags.z > 0.5 && roughness > 0.85)
        {
            float3 mirrorDirWS = normalize(reflect(viewDirectionWS, normalWS));
            return float4(SpecularGI_SampleSky(mirrorDirWS, roughness), 0.0);
        }

        float3 rayDirectionWS = SpecularGI_CreateRayDirection(uv, normalWS, viewDirectionWS, roughness);
        if (dot(normalWS, rayDirectionWS) <= 0.0001)
            rayDirectionWS = normalize(reflect(viewDirectionWS, normalWS));

        float3 originWS = SST_OffsetTraceOrigin(
            positionWS, normalWS, viewDirectionWS, SST_EyeDepth(rawDepth), _TraceParams.z);
        ScreenTraceContext traceContext = SST_CreateTraceContext();
        SpecularTraceResult screenResult = SpecularGI_TraceScreenPrepared(
            originWS,
            rayDirectionWS,
            _TraceParams.x,
            _TraceParams.y,
            (int)_TraceParams.w,
            traceContext);

        float3 screenRadiance = screenResult.valid
            ? SST_ClampAndSanitizeColor(
                SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, screenResult.uv, 0).rgb, 32.0)
            : 0.0;
        // Fade rays firing back toward the camera where screen buffers lack backface visibility.
        float viewConeFade = smoothstep(-0.85, -0.45, dot(viewDirectionWS, rayDirectionWS));
        float screenConfidence = screenResult.valid ? screenResult.confidence * viewConeFade : 0.0;

        #if defined(SSGI_TRANSPARENT_DEPTH)
        float bias = max(_TraceParams.z, 0.001);
        float endDistance = screenResult.opaqueHit ? screenResult.distance - bias : _TraceParams.x;
        if (SSGI_TraceTransparent(originWS, rayDirectionWS, bias, endDistance,
            traceContext, (int)_TraceParams.w))
            screenConfidence = 0.0;
        #endif

        // Fallback chain: screen geometry -> (volumetric clouds at any distance) -> screen skybox -> cubemap.
        float3 envRadiance = SpecularGI_SampleSky(rayDirectionWS, roughness);
        UNITY_BRANCH
        if (_SSGIEnvFlags.x > 0.5)
        {
            float3 screenSkyColor;
            float screenSkyWeight = SpecularGI_SampleScreenSky(rayDirectionWS, traceContext, roughness, screenSkyColor);
            envRadiance = lerp(envRadiance, SST_ClampAndSanitizeColor(screenSkyColor, 32.0), screenSkyWeight);
        }

        UNITY_BRANCH
        if (_SSGIEnvFlags.y > 0.5)
        {
            float cloudEnter, cloudExit;
            float4 screenCloud = SpecularGI_SampleScreenCloud(
                originWS, rayDirectionWS, traceContext, roughness, cloudEnter, cloudExit);
            screenCloud.rgb = SST_ClampAndSanitizeColor(screenCloud.rgb, 32.0);
            envRadiance = envRadiance * (1.0 - saturate(screenCloud.a)) + screenCloud.rgb;
            if (screenResult.opaqueHit && cloudEnter < screenResult.distance)
            {
                float meshCloudFactor = saturate(
                    (screenResult.distance - cloudEnter) / max(cloudExit - cloudEnter, 0.001));
                float4 meshCloud = screenCloud * meshCloudFactor;
                screenRadiance = screenRadiance * (1.0 - saturate(meshCloud.a)) + meshCloud.rgb;
            }
        }

        float3 radiance = lerp(envRadiance, screenRadiance, screenConfidence);
        return float4(radiance, screenConfidence);
    }

    // ════════════════════════════════════════════════════════════
    //  Resolve stages — spatial geometry weights then temporal history
    // ════════════════════════════════════════════════════════════
    half4 Frag_Spatial(Varyings input) : SV_Target
    {
        return SpecularGI_SpatialResolve(input.texcoord);
    }

    half4 Frag_Upsample(Varyings input) : SV_Target
    {
        return SpecularGI_Upsample(input.texcoord);
    }

    // ════════════════════════════════════════════════════════════
    //  Composite and debug — Fresnel blend or source contribution view
    // ════════════════════════════════════════════════════════════
    half4 Frag_Composite(Varyings input) : SV_Target
    {
        float2 uv = input.texcoord;
        float4 sceneColor = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0);
        float rawDepth;
        float3 normalWS;
        if (!SpecularGI_Receiver(uv, rawDepth, normalWS) || _Intensity <= 0.0)
            return sceneColor;

        float3 positionWS = SST_WorldPosition(uv, rawDepth);
        normalWS = normalize(normalWS);
        float3 viewToCameraWS = GetWorldSpaceNormalizeViewDir(positionWS);
        float fresnel = 0.04 + 0.96 * pow(1.0 - saturate(dot(normalWS, viewToCameraWS)), 5.0);
        float roughness = SpecularGI_SampleRoughness(uv);
        float roughFade = _SSGIEnvFlags.z > 0.5 ? (1.0 - smoothstep(0.65, 0.85, roughness)) : 1.0;
        fresnel *= (1.0 - roughness * 0.5) * roughFade;

        float3 reflection = SAMPLE_TEXTURE2D_X_LOD(
            _SpecularGITexture,
            sampler_LinearClamp,
            uv,
            0).rgb;
        sceneColor.rgb = lerp(sceneColor.rgb, reflection, saturate(_Intensity * fresnel));
        return sceneColor;
    }

    half4 Frag_Debug(Varyings input) : SV_Target
    {
        float4 value = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, input.texcoord, 0);
        if (_DebugMode < 0.5)
            return value;
        if (_DebugMode < 1.5)
            return float4(saturate(value.a).xxx, 1.0);
        return float4(saturate(1.0 - value.a).xxx, 1.0);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            Name "Trace"
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag_Trace
            #pragma multi_compile_local_fragment _ SSGI_TRACE_RAY SSGI_TRACE_HIZ
            #pragma multi_compile_local_fragment _ SSGI_TRANSPARENT_DEPTH
            #pragma multi_compile_local_fragment _ SSGI_TRANSPARENT_NORMAL
            ENDHLSL
        }

        Pass
        {
            Name "SpatialResolve"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_Spatial
            #pragma multi_compile_local_fragment _ SSGI_TRANSPARENT_DEPTH
            #pragma multi_compile_local_fragment _ SSGI_TRANSPARENT_NORMAL
            ENDHLSL
        }

        Pass
        {
            Name "Upsample"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_Upsample
            #pragma multi_compile_local_fragment _ SSGI_TRANSPARENT_DEPTH
            #pragma multi_compile_local_fragment _ SSGI_TRANSPARENT_NORMAL
            ENDHLSL
        }

        Pass
        {
            Name "Composite"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_Composite
            #pragma multi_compile_local_fragment _ SSGI_TRANSPARENT_DEPTH
            #pragma multi_compile_local_fragment _ SSGI_TRANSPARENT_NORMAL
            ENDHLSL
        }

        Pass
        {
            Name "Debug"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_Debug
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
