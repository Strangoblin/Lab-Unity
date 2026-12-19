// ════════════════════════════════════════════════════════════════
//  SSGI temporal reconstruction — motion reprojection, depth rejection and variance clamp.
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

    float rawDepth = SST_SampleDepth(uv);
    if (!SST_IsSurface(rawDepth))
        return current;

    float3 positionWS = SST_WorldPosition(uv, rawDepth);
    float2 historyUV;
    if (_SSGIUseCameraMotion > 0.5)
    {
        float4 prevCS = mul(_SSGIPreviousViewProjection, float4(positionWS, 1.0));
        if (prevCS.w <= 0.00001)
            return current;
        #if UNITY_UV_STARTS_AT_TOP
            prevCS.y = -prevCS.y;
        #endif
        historyUV = prevCS.xy / prevCS.w * 0.5 + 0.5;
    }
    else
    {
        float2 motion = SAMPLE_TEXTURE2D_X_LOD(_SSGIMotionTexture, sampler_LinearClamp, uv, 0).xy;
        historyUV = uv - motion;
    }
    if (any(historyUV <= 0.0) || any(historyUV >= 1.0))
        return current;

    float expectedDepth = -mul(_SSGIPreviousViewMatrix, float4(positionWS, 1.0)).z;
    float historyDepth = SAMPLE_TEXTURE2D_X_LOD(
        _SSGIHistoryDepth, sampler_PointClamp, historyUV, 0).r;
    float4 history = SAMPLE_TEXTURE2D_X_LOD(
        _SSGIHistoryColor, sampler_LinearClamp, historyUV, 0);

    float threshold = max(0.05, expectedDepth * 0.05);
    float confidence = 1.0 - saturate(abs(expectedDepth - historyDepth) / threshold);
    if (history.a < 0.0)
        return current;
    if (reuse)
        return confidence > 0.0 ? history : current;

    // Motion-adaptive 3x3 neighborhood variance clamping:
    // Stationary frames keep full temporal convergence; moving frames clamp parallax & disocclusion trails.
    float pixelMotion = length((uv - historyUV) * _SSGITexelSize.zw);
    float motionFactor = saturate(max(pixelMotion * 0.5, _SSGIClampParams.z * 5.0));
    if (_SSGIClampParams.x > 0.0 && motionFactor > 0.001)
    {
        float2 stepUV = _SSGITexelSize.xy * _SSGIClampParams.y;
        float2 uvMin = _SSGITexelSize.xy * 0.5;
        float2 uvMax = 1.0 - uvMin;
        float4 m1 = current;
        float4 m2 = current * current;
        [unroll]
        for (int oy = -1; oy <= 1; ++oy)
        {
            [unroll]
            for (int ox = -1; ox <= 1; ++ox)
            {
                if (ox == 0 && oy == 0)
                    continue;
                float4 s = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp,
                    clamp(uv + float2(ox, oy) * stepUV, uvMin, uvMax), 0);
                m1 += s;
                m2 += s * s;
            }
        }
        float4 mean = m1 * (1.0 / 9.0);
        float4 stdDev = sqrt(max(m2 * (1.0 / 9.0) - mean * mean, 0.0));
        float4 clampedHistory = clamp(history,
            mean - stdDev * _SSGIClampParams.x,
            mean + stdDev * _SSGIClampParams.x);
        history = lerp(history, clampedHistory, motionFactor);
    }

    float weight = _SSGITemporalBlend * confidence;
    return lerp(current, history, weight);
}

#endif
