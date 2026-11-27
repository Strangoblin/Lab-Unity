Shader "Hidden/PostProcess/Motion"
{
    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

    TEXTURE2D_X_FLOAT(_MotionInputDepth);
    TEXTURE2D_X(_MotionHistoryTexture);
    float _MotionHoldFrames;
    float _MotionDepthTolerance;

    // ════════════════════════════════════════════════════════════
    //  Frag_StableMotion — 在补帧上限内复用运动。RG 为 UV 位移，B 为历史年龄加一，A 为有效运动时的线性深度。
    // ════════════════════════════════════════════════════════════
    float4 Frag_StableMotion(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float2 uv = UnityStereoTransformScreenSpaceTex(input.texcoord);
        float rawDepth = SAMPLE_TEXTURE2D_X_LOD(_MotionInputDepth, sampler_PointClamp, uv, 0).r;
        #if UNITY_REVERSED_Z
            if (rawDepth <= 0.0)
        #else
            if (rawDepth >= 1.0)
        #endif
                return float4(0, 0, 0, 1);

        float depth = IsPerspectiveProjection()
            ? Linear01Depth(rawDepth, _ZBufferParams)
            : LinearDepthToEyeDepth(rawDepth) * _ProjectionParams.w;
        float2 motion = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, uv, 0).rg;
        if (any(motion != 0.0))
            return float4(motion, 1, depth);

        if (_MotionHoldFrames > 0.0)
        {
            float4 previous = SAMPLE_TEXTURE2D_X_LOD(_MotionHistoryTexture, sampler_PointClamp, uv, 0);
            float tolerance = max(depth * _MotionDepthTolerance, 1e-5);
            if (previous.z >= 1.0 && previous.z <= _MotionHoldFrames && abs(previous.w - depth) <= tolerance)
                return float4(previous.xy, previous.z + 1.0, previous.w);
        }
        return float4(0, 0, 0, depth);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            Name "StableMotion"

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag_StableMotion
            ENDHLSL
        }
    }
    Fallback Off
}
