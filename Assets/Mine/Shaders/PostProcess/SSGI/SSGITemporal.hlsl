// ════════════════════════════════════════════════════════════════
//  SSGI temporal reconstruction — motion reprojection and depth rejection.
// ════════════════════════════════════════════════════════════════
#ifndef SSGI_TEMPORAL_INCLUDED
#define SSGI_TEMPORAL_INCLUDED

float4 SSGITemporal_Resolve(float2 uv)
{
    // A skipped diffuse observation has no current signal. Mark newly exposed pixels
    // so the next observation replaces them immediately instead of blending with black.
    bool reuse = _SSGIReuseHistory > 0.5;
    float4 current = reuse ? float4(0, 0, 0, -1)
        : SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0);
    if (_SSGIHistoryValid < 0.5)
        return current;

    float2 sampleUV = SST_SnapToDepthPixelCenter(uv);
    float rawDepth = SST_SampleDepth(sampleUV);
    if (!SST_IsSurface(rawDepth))
        return current;

    float3 positionWS = SST_WorldPosition(sampleUV, rawDepth);
    float2 prevDepthUV;
    if (_SSGIUseCameraMotion > 0.5)
    {
        float4 prevCS = mul(_SSGIPreviousViewProjection, float4(positionWS, 1.0));
        if (prevCS.w <= 0.00001)
            return current;
        #if UNITY_UV_STARTS_AT_TOP
            prevCS.y = -prevCS.y;
        #endif
        prevDepthUV = prevCS.xy / prevCS.w * 0.5 + 0.5;
    }
    else
    {
        float2 motion = SAMPLE_TEXTURE2D_X_LOD(_SSGIMotionTexture, sampler_PointClamp, sampleUV, 0).xy;
        prevDepthUV = sampleUV - motion;
    }
    // Preserve exact low-res texel center when stationary while matching full-res depth lookup.
    float2 historyUV = uv - (sampleUV - prevDepthUV);
    if (any(prevDepthUV <= 0.0) || any(prevDepthUV >= 1.0)
        || any(historyUV <= 0.0) || any(historyUV >= 1.0))
        return current;

    float expectedDepth = -mul(_SSGIPreviousViewMatrix, float4(positionWS, 1.0)).z;
    float historyDepth = SAMPLE_TEXTURE2D_X_LOD(
        _SSGIHistoryDepth, sampler_PointClamp, prevDepthUV, 0).r;
    float4 history = SAMPLE_TEXTURE2D_X_LOD(
        _SSGIHistoryColor, sampler_LinearClamp, historyUV, 0);

    float threshold = max(0.05, expectedDepth * 0.05);
    float confidence = 1.0 - saturate(abs(expectedDepth - historyDepth) / threshold);
    if (history.a < 0.0)
        return current;
    if (reuse)
        return confidence > 0.0 ? history : current;

    float weight = _SSGITemporalBlend * confidence;
    return lerp(current, history, weight);
}

#endif
