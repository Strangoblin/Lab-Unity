#ifndef NEURAL_TRANSPARENT_T4_SHADOW_INCLUDED
#define NEURAL_TRANSPARENT_T4_SHADOW_INCLUDED

#include "T4CausticWeights.hlsl"

// ════════════════════════════════════════════════════════════
//  与 TransparentFeature 完全同步的 5 项全局阴影契约（零新增管线 RT）
// ════════════════════════════════════════════════════════════
TEXTURE2D(_TransparentShadowColorTexture);
SAMPLER(sampler_TransparentShadowColorTexture);
TEXTURE2D(_TransparentShadowDepthTexture);
SAMPLER(sampler_TransparentShadowDepthTexture);

float4x4 _TransparentShadowWorldToLight;
float4   _TransparentShadowParams; // xy = light-space bounds center, zw = size
float4   _TransparentShadowDepth;  // x = minZ, y = maxZ, z = enabled, w = depthBias

// ════════════════════════════════════════════════════════════
//  光空间坐标投影与平台 V 翻转（对齐 TransparentShadowFunction.hlsl）
// ════════════════════════════════════════════════════════════
float2 TransparentShadowT4_ProjectUV(float2 positionLS)
{
    float2 uv = (positionLS - _TransparentShadowParams.xy) / _TransparentShadowParams.zw + 0.5;
    #if UNITY_UV_STARTS_AT_TOP
        uv.y = 1.0 - uv.y;
    #endif
    return uv;
}

float TransparentShadowT4_NormalizeDepth(float depthLS)
{
    return saturate((depthLS - _TransparentShadowDepth.x) / max(_TransparentShadowDepth.y - _TransparentShadowDepth.x, 1e-5));
}

// ════════════════════════════════════════════════════════════
//  Pack / Unpack — 将折射/色散/粗糙特征无损打包进现有 RGBA16F.a (>= 2.0)
//  老版 ColoredGlass 输出 a <= 1.0，自动回退纯染色阴影，100% 向后兼容。
// ════════════════════════════════════════════════════════════
float TransparentShadowT4_PackOptics(float lensPower, float dispNorm, float roughNorm)
{
    float qL = floor(saturate(lensPower) * 7.0 + 0.5);
    float qD = floor(saturate(dispNorm) * 7.0 + 0.5);
    float qR = floor(saturate(roughNorm) * 15.0 + 0.5);
    return 2.0 + qL * 128.0 + qD * 16.0 + qR;
}

bool TransparentShadowT4_UnpackOptics(float packedA, out float lensPower, out float dispNorm, out float roughNorm)
{
    if (packedA < 1.5)
    {
        lensPower = 0.0;
        dispNorm = 0.0;
        roughNorm = 0.1;
        return false;
    }
    float code = max(floor(packedA - 2.0 + 0.5), 0.0);
    float qL = floor(code / 128.0);
    float rem = code - qL * 128.0;
    float qD = floor(rem / 16.0);
    float qR = rem - qD * 16.0;
    lensPower = saturate(qL / 7.0);
    dispNorm = saturate(qD / 7.0);
    roughNorm = clamp(qR / 15.0, 0.04, 0.90);
    return true;
}

// ════════════════════════════════════════════════════════════
//  TransparentShadowT4_DirectTransmission — T4-A 通用彩色/互补色透射阴影
// ════════════════════════════════════════════════════════════
float3 TransparentShadowT4_DirectTransmission(float3 positionWS)
{
    if (_TransparentShadowDepth.z < 0.5)
        return float3(1.0, 1.0, 1.0);

    float3 pLS = mul(_TransparentShadowWorldToLight, float4(positionWS, 1.0)).xyz;
    float2 uv = TransparentShadowT4_ProjectUV(pLS.xy);
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return float3(1.0, 1.0, 1.0);

    float glassDepth = SAMPLE_TEXTURE2D_LOD(_TransparentShadowDepthTexture, sampler_TransparentShadowDepthTexture, uv, 0).r;
    float pointDepth = TransparentShadowT4_NormalizeDepth(pLS.z);
    if (pointDepth > glassDepth + _TransparentShadowDepth.w)
        return SAMPLE_TEXTURE2D_LOD(_TransparentShadowColorTexture, sampler_TransparentShadowColorTexture, uv, 0).rgb;
    return float3(1.0, 1.0, 1.0);
}

// ════════════════════════════════════════════════════════════
//  TransparentShadowT4_NeuralCaustic — T4-B 同步 2-RT 的神经焦散阴影接收器
//
//  仅消费 TransparentFeature 现有 2 张 RT：5 点光空间深度差分估算局部斜率与曲率，
//  结合接收距离 dz 与打包光学标签，经 24 宽神经解码器输出 HDR 聚光与色散彩边。
// ════════════════════════════════════════════════════════════
float3 TransparentShadowT4_NeuralCaustic(float3 positionWS, float texelStepUV)
{
    if (_TransparentShadowDepth.z < 0.5)
        return float3(1.0, 1.0, 1.0);

    float3 pLS = mul(_TransparentShadowWorldToLight, float4(positionWS, 1.0)).xyz;
    float2 uv = TransparentShadowT4_ProjectUV(pLS.xy);
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return float3(1.0, 1.0, 1.0);

    float4 cC = SAMPLE_TEXTURE2D_LOD(_TransparentShadowColorTexture, sampler_TransparentShadowColorTexture, uv, 0);
    float dC = SAMPLE_TEXTURE2D_LOD(_TransparentShadowDepthTexture, sampler_TransparentShadowDepthTexture, uv, 0).r;
    float pointDepth = TransparentShadowT4_NormalizeDepth(pLS.z);

    // 5-tap light-space stencil
    float2 du = float2(texelStepUV, 0.0);
    float2 dv = float2(0.0, texelStepUV);
    float dL = SAMPLE_TEXTURE2D_LOD(_TransparentShadowDepthTexture, sampler_TransparentShadowDepthTexture, saturate(uv - du), 0).r;
    float dR = SAMPLE_TEXTURE2D_LOD(_TransparentShadowDepthTexture, sampler_TransparentShadowDepthTexture, saturate(uv + du), 0).r;
    float dD = SAMPLE_TEXTURE2D_LOD(_TransparentShadowDepthTexture, sampler_TransparentShadowDepthTexture, saturate(uv - dv), 0).r;
    float dU = SAMPLE_TEXTURE2D_LOD(_TransparentShadowDepthTexture, sampler_TransparentShadowDepthTexture, saturate(uv + dv), 0).r;

    float4 cL = SAMPLE_TEXTURE2D_LOD(_TransparentShadowColorTexture, sampler_TransparentShadowColorTexture, saturate(uv - du), 0);
    float4 cR = SAMPLE_TEXTURE2D_LOD(_TransparentShadowColorTexture, sampler_TransparentShadowColorTexture, saturate(uv + du), 0);
    float4 cD = SAMPLE_TEXTURE2D_LOD(_TransparentShadowColorTexture, sampler_TransparentShadowColorTexture, saturate(uv - dv), 0);
    float4 cU = SAMPLE_TEXTURE2D_LOD(_TransparentShadowColorTexture, sampler_TransparentShadowColorTexture, saturate(uv + dv), 0);

    float mC = (dC < 0.995 && pointDepth > dC + _TransparentShadowDepth.w) ? 1.0 : 0.0;
    float mL = (dL < 0.995 && pointDepth > dL + _TransparentShadowDepth.w) ? 1.0 : 0.0;
    float mR = (dR < 0.995 && pointDepth > dR + _TransparentShadowDepth.w) ? 1.0 : 0.0;
    float mD = (dD < 0.995 && pointDepth > dD + _TransparentShadowDepth.w) ? 1.0 : 0.0;
    float mU = (dU < 0.995 && pointDepth > dU + _TransparentShadowDepth.w) ? 1.0 : 0.0;
    float nbrCov = 0.25 * (mL + mR + mD + mU);

    // Completely unobstructed region -> fast early out
    if (mC < 0.5 && nbrCov < 0.01)
        return float3(1.0, 1.0, 1.0);

    // Unpack optical lens/dispersion/roughness code from strongest caster tap
    float bestA = max(cC.a, max(max(cL.a, cR.a), max(cD.a, cU.a)));
    float lensPower, dispNorm, roughNorm;
    if (!TransparentShadowT4_UnpackOptics(bestA, lensPower, dispNorm, roughNorm))
        return mC > 0.5 ? cC.rgb : float3(1.0, 1.0, 1.0);

    // Pure thin-film in air (lensPower ~ 0) needs no refractive caustic focusing -> exact complementary shadow
    if (lensPower < 0.02)
        return mC > 0.5 ? cC.rgb : float3(1.0, 1.0, 1.0);

    float zSpan = max(_TransparentShadowDepth.y - _TransparentShadowDepth.x, 1e-4);
    float zC = _TransparentShadowDepth.x + dC * zSpan;
    float zL = mL > 0.5 ? (_TransparentShadowDepth.x + dL * zSpan) : zC;
    float zR = mR > 0.5 ? (_TransparentShadowDepth.x + dR * zSpan) : zC;
    float zD = mD > 0.5 ? (_TransparentShadowDepth.x + dD * zSpan) : zC;
    float zU = mU > 0.5 ? (_TransparentShadowDepth.x + dU * zSpan) : zC;

    float dzPx = max(pLS.z - zC, 0.0);
    float dxWorld = max(_TransparentShadowParams.z * texelStepUV, 1e-4);
    float dyWorld = max(_TransparentShadowParams.w * texelStepUV, 1e-4);

    float gx = (zR - zL) / (2.0 * dxWorld);
    float gy = (zU - zD) / (2.0 * dyWorld);
    float slope = sqrt(gx * gx + gy * gy);
    float slopeN = slope / (1.0 + slope);

    float kxx = (zR - 2.0 * zC + zL) / (dxWorld * dxWorld);
    float kyy = (zU - 2.0 * zC + zD) / (dyWorld * dyWorld);
    float kMean = clamp(0.5 * (kxx + kyy), -8.0, 8.0);
    float kDiff = clamp(0.5 * abs(kxx - kyy), 0.0, 8.0);

    float focusRatio = dzPx * max(kMean, 0.0) * lensPower;
    float focusSig = focusRatio / (1.0 + focusRatio);
    float focusPeak = exp(-1.5 * (focusRatio - 1.0) * (focusRatio - 1.0));

    float tAvg = 0.2 * (
        dot(cC.rgb, float3(0.3333, 0.3333, 0.3333))
      + dot(cL.rgb, float3(0.3333, 0.3333, 0.3333))
      + dot(cR.rgb, float3(0.3333, 0.3333, 0.3333))
      + dot(cD.rgb, float3(0.3333, 0.3333, 0.3333))
      + dot(cU.rgb, float3(0.3333, 0.3333, 0.3333)));

    float4 f0 = float4(dzPx / (1.0 + dzPx), focusSig, focusPeak, slopeN);
    float4 f1 = float4(tanh(0.35 * kMean), tanh(0.35 * kDiff), nbrCov, mC);
    float4 f2 = float4(lensPower, dispNorm, roughNorm, tAvg);

    float4 raw = T4CausticNetwork(f0, f1, f2);
    float gain = exp(clamp(raw.x, -2.5, 2.2));
    float dispS = tanh(raw.y) * 0.45 * dispNorm;
    float3 rgbMod = max(float3(1.0 - dispS, 1.0, 1.0 + dispS), 0.1);
    float3 insideIrrad = cC.rgb * gain * rgbMod;
    float outsideBoost = log(1.0 + exp(clamp(raw.z - 2.0, -10.0, 10.0))) * 0.35 * nbrCov;
    float3 outsideIrrad = float3(1.0, 1.0, 1.0) + outsideBoost;
    return lerp(outsideIrrad, insideIrrad, mC);
}

#endif // NEURAL_TRANSPARENT_T4_SHADOW_INCLUDED
