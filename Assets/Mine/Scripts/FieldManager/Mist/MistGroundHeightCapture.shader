// ════════════════════════════════════════════════════════════
//  MistGroundHeightCapture — decode top-down orthographic depth to world-space Y
// ════════════════════════════════════════════════════════════
Shader "Mist/GroundHeightCapture"
{
    Properties { }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

    CBUFFER_START(UnityPerMaterial)
        // x = cameraY, y = nearClip, z = farClip, w = defaultGroundY (when empty)
        float4 _MistCaptureParams;
    CBUFFER_END

    // ════════════════════════════════════════════════════════════
    //  Frag_DecodeWorldY — linear orthographic depth -> world-space Y (metres)
    // ════════════════════════════════════════════════════════════
    float4 Frag_DecodeWorldY(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float rawDepth = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, input.texcoord).r;

        #if UNITY_REVERSED_Z
            bool isVoid = rawDepth <= 1e-6;
            float t = 1.0 - rawDepth;
        #else
            bool isVoid = rawDepth >= (1.0 - 1e-6);
            float t = rawDepth;
        #endif

        float eyeDist = lerp(_MistCaptureParams.y, _MistCaptureParams.z, t);
        float worldY = isVoid ? _MistCaptureParams.w : (_MistCaptureParams.x - eyeDist);
        return float4(worldY, 0.0, 0.0, 1.0);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            Name "DecodeWorldY"
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex Vert
            #pragma fragment Frag_DecodeWorldY
            ENDHLSL
        }
    }
}
