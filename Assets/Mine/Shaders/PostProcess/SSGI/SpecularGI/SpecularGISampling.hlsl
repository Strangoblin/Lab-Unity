// ═══════════════════════════════════════════════════════════════
//  SpecularGI Sampling — reflection rays and cubemap radiance.
//  内部依赖：HashFunction.hlsl（通用随机映射）。
// ═══════════════════════════════════════════════════════════════
#ifndef SPECULAR_GI_SAMPLING_INCLUDED
#define SPECULAR_GI_SAMPLING_INCLUDED

#include "Assets/Mine/Special/HLSL/MathProcessor.hlsl"

float2 SpecularGI_Hash22(float2 value)
{
    return Hash_FracGrid22(value);
}

float3 SpecularGI_SampleGGXVNDF(float2 randomValue, float roughness, float3 normalWS, float3 viewToCameraWS)
{
    float3 tangentWS = abs(normalWS.y) < 0.999
        ? normalize(cross(float3(0.0, 1.0, 0.0), normalWS))
        : float3(1.0, 0.0, 0.0);
    float3 bitangentWS = cross(normalWS, tangentWS);
    float3 viewLocal = float3(
        dot(viewToCameraWS, tangentWS),
        dot(viewToCameraWS, bitangentWS),
        dot(viewToCameraWS, normalWS));

    float alpha = max(roughness * roughness, 0.0025);
    float3 viewHemisphere = normalize(float3(alpha * viewLocal.xy, max(viewLocal.z, 0.0001)));
    float lensSquared = dot(viewHemisphere.xy, viewHemisphere.xy);
    float3 tangent1 = lensSquared > 0.0001
        ? float3(-viewHemisphere.y, viewHemisphere.x, 0.0) * rsqrt(lensSquared)
        : float3(1.0, 0.0, 0.0);
    float3 tangent2 = cross(viewHemisphere, tangent1);

    float radius = sqrt(randomValue.x);
    float phi = TWO_PI * randomValue.y;
    float sampleX = radius * cos(phi);
    float sampleY = radius * sin(phi);
    float interpolation = 0.5 * (1.0 + viewHemisphere.z);
    sampleY = lerp(sqrt(saturate(1.0 - sampleX * sampleX)), sampleY, interpolation);

    float3 normalHemisphere = sampleX * tangent1
        + sampleY * tangent2
        + sqrt(saturate(1.0 - sampleX * sampleX - sampleY * sampleY)) * viewHemisphere;
    float3 halfLocal = normalize(float3(alpha * normalHemisphere.xy, max(normalHemisphere.z, 0.0)));
    return normalize(
        tangentWS * halfLocal.x
        + bitangentWS * halfLocal.y
        + normalWS * halfLocal.z);
}

float SpecularGI_SampleRoughness(float2 uv)
{
    if (_SSGIEnvFlags.z < 0.5)
        return _Roughness;
    float2 normUV = ClampAndScaleUVForBilinear(
        UnityStereoTransformScreenSpaceTex(uv), _CameraNormalsTexture_TexelSize.xy);
    float rawAlpha = SAMPLE_TEXTURE2D_X_LOD(_CameraNormalsTexture, sampler_PointClamp, normUV, 0).a;
    // Thin surfaces (a < -0.5, e.g. grass) are non-specular matte.
    if (rawAlpha < -0.5)
        return 1.0;
    return saturate(1.0 - saturate(rawAlpha));
}

float3 SpecularGI_CreateRayDirection(float2 uv, float3 normalWS, float3 viewDirectionWS, float roughness)
{
    if (roughness <= 0.02)
        return normalize(reflect(viewDirectionWS, normalWS));

    float2 randomValue = SpecularGI_Hash22(uv * _ScreenParams.xy + _FrameIndex * float2(0.754877, 0.569840));
    float3 halfVectorWS = SpecularGI_SampleGGXVNDF(randomValue, roughness, normalWS, -viewDirectionWS);
    return normalize(reflect(viewDirectionWS, halfVectorWS));
}

float SpecularGI_EdgeConfidence(float2 uv)
{
    float2 edge = abs(uv * 2.0 - 1.0);
    return 1.0 - smoothstep(0.80, 1.0, max(edge.x, edge.y));
}

float SpecularGI_EnvironmentRoughnessFade(float roughness)
{
    // Unprefiltered mip-0 screen sky/clouds fade smoothly to prefiltered cubemap at high roughness.
    return 1.0 - smoothstep(0.35, 0.75, roughness);
}

float3 SpecularGI_SampleSky(float3 directionWS, float roughness)
{
    float mipLevel = PerceptualRoughnessToMipmapLevel(saturate(roughness));
    float4 encoded = SAMPLE_TEXTURECUBE_LOD(_GlossyEnvironmentCubeMap, sampler_GlossyEnvironmentCubeMap, directionWS, mipLevel);
    return DecodeHDREnvironment(encoded, _GlossyEnvironmentCubeMap_HDR);
}

#if defined(SCREENSPACETRACEFUNCTION_HLSL_INCLUDED)
// Second-to-last fallback: project direction to projective infinity and sample pure sky pixels.
float SpecularGI_SampleScreenSky(float3 directionWS, ScreenTraceContext context, float roughness, out float3 skyColor)
{
    skyColor = 0.0;
    if (context.orthographic != 0)
        return 0.0;

    float3 dirVS = mul((float3x3)context.worldToView, directionWS);
    float4 clipPos = mul(context.viewToClip, float4(dirVS, 0.0));
    if (!all(isfinite(clipPos)) || clipPos.w <= 0.00001)
        return 0.0;

    float2 skyUV = clipPos.xy / clipPos.w * context.uvScaleBias.xy + context.uvScaleBias.zw;
    if (any(skyUV <= 0.0) || any(skyUV >= 1.0))
        return 0.0;

    float baseWeight = SpecularGI_EdgeConfidence(skyUV) * SpecularGI_EnvironmentRoughnessFade(roughness);
    if (baseWeight <= 0.0001)
        return 0.0;

    float2 depthSize = context.depthSize;
    float2 invDepthSize = rcp(depthSize);
    float2 fPixel = skyUV * depthSize - 0.5;
    int2 basePx = (int2)floor(fPixel);
    float2 fracPx = frac(fPixel);
    int2 maxPx = (int2)depthSize - 1;

    int2 p00 = clamp(basePx + int2(0, 0), int2(0, 0), maxPx);
    int2 p10 = clamp(basePx + int2(1, 0), int2(0, 0), maxPx);
    int2 p01 = clamp(basePx + int2(0, 1), int2(0, 0), maxPx);
    int2 p11 = clamp(basePx + int2(1, 1), int2(0, 0), maxPx);

    float dummyEye;
    bool s00 = !ScreenTrace_LoadDepth(p00, context, dummyEye);
    bool s10 = !ScreenTrace_LoadDepth(p10, context, dummyEye);
    bool s01 = !ScreenTrace_LoadDepth(p01, context, dummyEye);
    bool s11 = !ScreenTrace_LoadDepth(p11, context, dummyEye);

    if (s00 && s10 && s01 && s11)
    {
        skyColor = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, skyUV, 0).rgb;
        return baseWeight;
    }

    if (!(s00 || s10 || s01 || s11))
        return 0.0;

    float w00 = s00 ? (1.0 - fracPx.x) * (1.0 - fracPx.y) : 0.0;
    float w10 = s10 ? fracPx.x * (1.0 - fracPx.y) : 0.0;
    float w01 = s01 ? (1.0 - fracPx.x) * fracPx.y : 0.0;
    float w11 = s11 ? fracPx.x * fracPx.y : 0.0;
    float skyFraction = w00 + w10 + w01 + w11;
    if (skyFraction <= 0.0001)
        return 0.0;

    float3 accum = 0.0;
    if (w00 > 0.0)
        accum += SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, ((float2)p00 + 0.5) * invDepthSize, 0).rgb * w00;
    if (w10 > 0.0)
        accum += SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, ((float2)p10 + 0.5) * invDepthSize, 0).rgb * w10;
    if (w01 > 0.0)
        accum += SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, ((float2)p01 + 0.5) * invDepthSize, 0).rgb * w01;
    if (w11 > 0.0)
        accum += SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, ((float2)p11 + 0.5) * invDepthSize, 0).rgb * w11;

    skyColor = accum / skyFraction;
    return baseWeight * skyFraction;
}

bool SpecularGI_ProjectPointUnboundedFar(float3 positionWS, ScreenTraceContext context,
    out float2 uv, out float eyeDepth)
{
    float3 positionVS = mul(context.worldToView, float4(positionWS, 1.0)).xyz;
    float4 positionCS = mul(context.viewToClip, float4(positionVS, 1.0));
    eyeDepth = -positionVS.z;
    uv = 0.0;
    if (!all(isfinite(positionCS)) || positionCS.w <= 0.00001 || eyeDepth < context.clipPlanes.x)
        return false;
    uv = positionCS.xy / positionCS.w * context.uvScaleBias.xy + context.uvScaleBias.zw;
    return all(uv > 0.0) && all(uv < 1.0);
}

// Sample premultiplied SSC volumetric clouds at finite slab parallax regardless of ray distance.
float4 SpecularGI_SampleScreenCloud(float3 originWS, float3 directionWS, ScreenTraceContext context,
    float roughness, out float tEnter, out float tExit)
{
    tEnter = 0.0;
    tExit = 0.0;

    float3 cloudCenter = _SSGICloudCenterMiddle.xyz;
    float cloudMiddle = saturate(_SSGICloudCenterMiddle.w);
    float3 halfSize = _SSGICloudSize.xyz * 0.5;
    float3 safeDir = float3(
        abs(directionWS.x) > 1e-6 ? directionWS.x : (directionWS.x >= 0.0 ? 1e-6 : -1e-6),
        abs(directionWS.y) > 1e-6 ? directionWS.y : (directionWS.y >= 0.0 ? 1e-6 : -1e-6),
        abs(directionWS.z) > 1e-6 ? directionWS.z : (directionWS.z >= 0.0 ? 1e-6 : -1e-6));
    float3 invDir = rcp(safeDir);
    float3 tMin = (cloudCenter - halfSize - originWS) * invDir;
    float3 tMax = (cloudCenter + halfSize - originWS) * invDir;
    float3 t1 = min(tMin, tMax);
    float3 t2 = max(tMin, tMax);
    float tNear = max(max(t1.x, t1.y), t1.z);
    float tFar = min(min(t2.x, t2.y), t2.z);

    tEnter = max(tNear, 0.0);
    tExit = tFar;
    if (tExit <= tEnter)
        return 0.0;

    float tSample = lerp(tEnter, tExit, cloudMiddle);
    float3 cloudPosWS = originWS + directionWS * tSample;
    float2 cloudUV;
    float cloudEyeDepth;
    if (!SpecularGI_ProjectPointUnboundedFar(cloudPosWS, context, cloudUV, cloudEyeDepth))
        return 0.0;

    float baseWeight = SpecularGI_EdgeConfidence(cloudUV) * SpecularGI_EnvironmentRoughnessFade(roughness);
    if (baseWeight <= 0.0001)
        return 0.0;

    float3 cloudEnterWS = originWS + directionWS * tEnter;
    float cloudEnterEyeDepth = max(-mul(context.worldToView, float4(cloudEnterWS, 1.0)).z, context.clipPlanes.x);
    float minUnoccludedDepth = min(cloudEnterEyeDepth, cloudEyeDepth) * 0.98;

    float2 cloudTexSize = max(_SSGICloudTexSize.zw, 1.0);
    float2 invCloudTexSize = rcp(cloudTexSize);
    float2 fPixel = cloudUV * cloudTexSize - 0.5;
    float2 basePx = floor(fPixel);
    float2 fracPx = frac(fPixel);
    float2 maxPx = cloudTexSize - 1.0;

    float2 uv00 = (clamp(basePx + float2(0.0, 0.0), 0.0, maxPx) + 0.5) * invCloudTexSize;
    float2 uv10 = (clamp(basePx + float2(1.0, 0.0), 0.0, maxPx) + 0.5) * invCloudTexSize;
    float2 uv01 = (clamp(basePx + float2(0.0, 1.0), 0.0, maxPx) + 0.5) * invCloudTexSize;
    float2 uv11 = (clamp(basePx + float2(1.0, 1.0), 0.0, maxPx) + 0.5) * invCloudTexSize;

    float sceneEye;
    bool v00 = !ScreenTrace_LoadUV(uv00, context, sceneEye) || sceneEye >= minUnoccludedDepth;
    bool v10 = !ScreenTrace_LoadUV(uv10, context, sceneEye) || sceneEye >= minUnoccludedDepth;
    bool v01 = !ScreenTrace_LoadUV(uv01, context, sceneEye) || sceneEye >= minUnoccludedDepth;
    bool v11 = !ScreenTrace_LoadUV(uv11, context, sceneEye) || sceneEye >= minUnoccludedDepth;

    if (v00 && v10 && v01 && v11)
    {
        float4 cloud = SAMPLE_TEXTURE2D_X_LOD(
            _SSCCloudTexture, sampler_LinearClamp, UnityStereoTransformScreenSpaceTex(cloudUV), 0);
        return max(cloud, 0.0) * baseWeight;
    }

    if (!(v00 || v10 || v01 || v11))
        return 0.0;

    float w00 = v00 ? (1.0 - fracPx.x) * (1.0 - fracPx.y) : 0.0;
    float w10 = v10 ? fracPx.x * (1.0 - fracPx.y) : 0.0;
    float w01 = v01 ? (1.0 - fracPx.x) * fracPx.y : 0.0;
    float w11 = v11 ? fracPx.x * fracPx.y : 0.0;
    float validFraction = w00 + w10 + w01 + w11;
    if (validFraction <= 0.0001)
        return 0.0;

    float4 accum = 0.0;
    if (w00 > 0.0)
        accum += SAMPLE_TEXTURE2D_X_LOD(_SSCCloudTexture, sampler_PointClamp, UnityStereoTransformScreenSpaceTex(uv00), 0) * w00;
    if (w10 > 0.0)
        accum += SAMPLE_TEXTURE2D_X_LOD(_SSCCloudTexture, sampler_PointClamp, UnityStereoTransformScreenSpaceTex(uv10), 0) * w10;
    if (w01 > 0.0)
        accum += SAMPLE_TEXTURE2D_X_LOD(_SSCCloudTexture, sampler_PointClamp, UnityStereoTransformScreenSpaceTex(uv01), 0) * w01;
    if (w11 > 0.0)
        accum += SAMPLE_TEXTURE2D_X_LOD(_SSCCloudTexture, sampler_PointClamp, UnityStereoTransformScreenSpaceTex(uv11), 0) * w11;

    return max(accum / validFraction, 0.0) * (baseWeight * validFraction);
}
#endif

#endif
