// ════════════════════════════════════════════════════════════════
//  SSGI Composite — combine AO, diffuse and specular exactly once.
// ════════════════════════════════════════════════════════════════
Shader "PostProcess/SSGI/Composite"
{
    Properties { }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareNormalsTexture.hlsl"
    #include "Assets/Mine/Shaders/PostProcess/SSGI/ScreenSpaceTrace.hlsl"
    #include "Assets/Mine/Shaders/PostProcess/SSGI/SSGITransparentTrace.hlsl"

    TEXTURE2D_X(_SSGIAOTexture);
    TEXTURE2D_X(_SSGIDiffuseTexture);
    TEXTURE2D_X(_SSGIVertexDiffuseTexture);
    TEXTURE2D_X(_SSGISpecularTexture);

    CBUFFER_START(UnityPerMaterial)
        float4 _SSGIParams;
        float4 _SSGIModuleFlags;
        float _SSGIRoughness;
        float _SSGIDebugMode;
    CBUFFER_END

    // ════════════════════════════════════════════════════════════════
    //  Composite — preserve source alpha and blend reflection by Fresnel.
    // ════════════════════════════════════════════════════════════════
    float4 Frag_Composite(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float2 uv = input.texcoord;
        float4 scene = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, uv, 0);
        float opaqueRawDepth = SST_SampleDepth(uv);
        float3 opaqueNormalWS = SampleSceneNormals(uv);
        float rawDepth;
        float3 normalWS;
        if (!SSGI_SelectReceiver(uv, opaqueRawDepth, opaqueNormalWS, rawDepth, normalWS))
            return scene;
        normalWS = normalize(normalWS);

        if (_SSGIDebugMode > 0.5)
        {
            if (_SSGIDebugMode < 1.5)
            {
                float dbgVisibility = _SSGIModuleFlags.x > 0.5
                    ? saturate(SAMPLE_TEXTURE2D_X_LOD(_SSGIAOTexture, sampler_PointClamp, uv, 0).r)
                    : 1.0;
                return float4(dbgVisibility.xxx, 1.0);
            }
            if (_SSGIDebugMode < 2.5)
            {
                float3 dbgDiffuse = _SSGIModuleFlags.y > 0.5
                    ? max(SAMPLE_TEXTURE2D_X_LOD(_SSGIDiffuseTexture, sampler_PointClamp, uv, 0).rgb, 0.0)
                    : 0.0;
                if (_SSGIModuleFlags.w > 0.5)
                {
                    float4 vertexDiffuse = SAMPLE_TEXTURE2D_X_LOD(_SSGIVertexDiffuseTexture, sampler_PointClamp, uv, 0);
                    dbgDiffuse = lerp(dbgDiffuse, max(vertexDiffuse.rgb, 0.0), saturate(vertexDiffuse.a));
                }
                return float4(dbgDiffuse, 1.0);
            }
            float3 dbgReflection = _SSGIModuleFlags.z > 0.5
                ? max(SAMPLE_TEXTURE2D_X_LOD(_SSGISpecularTexture, sampler_LinearClamp, uv, 0).rgb, 0.0)
                : 0.0;
            return float4(dbgReflection, 1.0);
        }

        float visibility = _SSGIModuleFlags.x > 0.5
            ? saturate(SAMPLE_TEXTURE2D_X_LOD(_SSGIAOTexture, sampler_PointClamp, uv, 0).r)
            : 1.0;

        float3 diffuse = _SSGIModuleFlags.y > 0.5
            ? max(SAMPLE_TEXTURE2D_X_LOD(_SSGIDiffuseTexture, sampler_PointClamp, uv, 0).rgb, 0.0)
            : 0.0;
        if (_SSGIModuleFlags.w > 0.5)
        {
            float4 vertexDiffuse = SAMPLE_TEXTURE2D_X_LOD(_SSGIVertexDiffuseTexture, sampler_PointClamp, uv, 0);
            diffuse = lerp(diffuse, max(vertexDiffuse.rgb, 0.0), saturate(vertexDiffuse.a));
        }

        float aoFactor = 1.0 - saturate((1.0 - visibility) * _SSGIParams.x);
        float3 color = scene.rgb * aoFactor;
        color += diffuse * _SSGIParams.y * aoFactor;

        if (_SSGIModuleFlags.z > 0.5)
        {
            float3 reflection = max(SAMPLE_TEXTURE2D_X_LOD(_SSGISpecularTexture, sampler_LinearClamp, uv, 0).rgb, 0.0);
            float3 positionWS = SST_WorldPosition(uv, rawDepth);
            float3 viewToCameraWS = GetWorldSpaceNormalizeViewDir(positionWS);
            float fresnel = 0.04 + 0.96 * pow(1.0 - saturate(dot(normalWS, viewToCameraWS)), 5.0);
            float roughness = _SSGIRoughness;
            float roughFade = 1.0;
            if (_SSGIParams.w > 0.5)
            {
                float2 normUV = ClampAndScaleUVForBilinear(
                    UnityStereoTransformScreenSpaceTex(uv), _CameraNormalsTexture_TexelSize.xy);
                float rawAlpha = SAMPLE_TEXTURE2D_X_LOD(_CameraNormalsTexture, sampler_PointClamp, normUV, 0).a;
                roughness = rawAlpha < -0.5 ? 1.0 : saturate(1.0 - saturate(rawAlpha));
                roughFade = 1.0 - smoothstep(0.65, 0.85, roughness);
            }
            fresnel *= (1.0 - roughness * 0.5) * roughFade;
            color = lerp(color, reflection, saturate(_SSGIParams.z * fresnel));
        }

        return float4(color, scene.a);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always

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
    }
    Fallback Off
}
