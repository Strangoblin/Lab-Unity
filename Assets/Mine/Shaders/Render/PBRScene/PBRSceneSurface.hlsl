// ════════════════════════════════════════════════════════════
//  PBRSceneSurface — 网格 UV、双平面投影及逐平面单步视差。
//  依赖 PBRScene 的材质常量和 Varyings，以及 CustomProcessor。
// ════════════════════════════════════════════════════════════
#ifndef PBRSCENESURFACE_HLSL_INCLUDED
#define PBRSCENESURFACE_HLSL_INCLUDED

struct PBRSceneSurface
{
    half3 albedo;
    float3 normalWS;
};

float2 PBRSceneParallax(float2 uv, float2 uvDx, float2 uvDy, float3 viewDirTS)
{
    // Extreme grazing angles reveal UV offsets beyond the mesh silhouette.
    float amount = _ParallaxDepth * smoothstep(0.08, 0.28, viewDirTS.z);
    return GetParallaxOffsetSingleGrad(uv, uvDx, uvDy, viewDirTS, amount);
}

#if defined(_BIPLANAR)

struct PBRSceneProjectedSample
{
    half3 albedo;
    float3 gradientWS;
};

// ════════════════════════════════════════════════════════════
//  在选定平面偏移一次 UV，底色与法线共用坐标和原始梯度。
// ════════════════════════════════════════════════════════════
PBRSceneProjectedSample PBRSceneSampleAxis(float3 position, float3 positionDx, float3 positionDy,
    float3 axisSign, uint axis, float3 viewDirWS, bool sampleAlbedo, bool sampleNormal, bool applyParallax)
{
    float3 remap = axisSign * float3(1, 1, -1);
    float2 uv = TRANSFORM_TEX(ProjectionAxisUV(position, remap, axis), _BaseMap);
    float2 uvDx = ProjectionAxisUV(positionDx, remap, axis) * _BaseMap_ST.xy;
    float2 uvDy = ProjectionAxisUV(positionDy, remap, axis) * _BaseMap_ST.xy;
    float3 tangentWS = axis == 0u ? float3(0, 0, remap.x) : float3(remap[axis], 0, 0);
    float3 bitangentWS = axis == 1u ? float3(0, 0, 1) : float3(0, 1, 0);

    #if defined(_PARALLAXMAP)
        if (applyParallax)
        {
            float3 viewDirTS = float3(dot(viewDirWS, tangentWS), dot(viewDirWS, bitangentWS),
                viewDirWS[axis] * axisSign[axis]);
            float2 offset = PBRSceneParallax(uv, uvDx, uvDy, viewDirTS);
            uv -= offset * (_ProjectionScale * _BaseMap_ST.xy);
        }
    #endif

    PBRSceneProjectedSample surface = (PBRSceneProjectedSample)0;
    if (sampleAlbedo)
        surface.albedo = SAMPLE_TEXTURE2D_GRAD(_BaseMap, sampler_BaseMap, uv, uvDx, uvDy).rgb;

    #if defined(_NORMALMAP)
        if (sampleNormal)
        {
            float4 packedNormal = SAMPLE_TEXTURE2D_GRAD(_NormalMap, sampler_NormalMap, uv, uvDx, uvDy);
            float3 normalTS = UnpackNormalScale(packedNormal, _NormalScale);
            float2 slope = normalTS.xy * sign(_BaseMap_ST.xy) / max(normalTS.z, 0.15);
            surface.gradientWS = tangentWS * slope.x + bitangentWS * slope.y;
        }
    #endif
    return surface;
}

// ════════════════════════════════════════════════════════════
//  几何法线决定选轴。合并两轴的凹凸梯度后重建表面法线。
// ════════════════════════════════════════════════════════════
PBRSceneSurface PBRSceneSampleBiplanar(float3 positionWS, float3 normalWS, float3 viewDirWS,
    bool sampleAlbedo, bool sampleNormal, bool applyParallax)
{
    float3 position = GetAbsolutePositionWS(positionWS) * _ProjectionScale;
    float3 positionDx = ddx(position);
    float3 positionDy = ddy(position);
    float3 axisSign = sign(normalWS);
    uint primaryAxis, secondaryAxis;
    float blend = ProjectionSelectBiplanar(normalWS, _ProjectionSharpness, primaryAxis, secondaryAxis);

    PBRSceneProjectedSample primary = PBRSceneSampleAxis(position, positionDx, positionDy, axisSign,
        primaryAxis, viewDirWS, sampleAlbedo, sampleNormal, applyParallax);
    if (blend > 0)
    {
        PBRSceneProjectedSample secondary = PBRSceneSampleAxis(position, positionDx, positionDy, axisSign,
            secondaryAxis, viewDirWS, sampleAlbedo, sampleNormal, applyParallax);
        primary.albedo = lerp(primary.albedo, secondary.albedo, blend);
        primary.gradientWS = lerp(primary.gradientWS, secondary.gradientWS, blend);
    }

    PBRSceneSurface surface;
    surface.albedo = primary.albedo * _BaseColor.rgb;
    float3 tangentGradient = primary.gradientWS - normalWS * dot(primary.gradientWS, normalWS);
    surface.normalWS = NormalizeNormalPerPixel(normalWS + tangentGradient);
    return surface;
}

#endif

// ════════════════════════════════════════════════════════════
//  Forward 与 DepthNormals 共享采样和视差偏移。
// ════════════════════════════════════════════════════════════
PBRSceneSurface PBRSceneSampleSurface(Varyings input, float3 viewDirWS, bool sampleAlbedo)
{
    float3 normalWS = NormalizeNormalPerPixel(input.normalWS);
    #if defined(_BIPLANAR)
        return PBRSceneSampleBiplanar(input.positionWS, normalWS, viewDirWS, sampleAlbedo, true, true);
    #else
        PBRSceneSurface surface;
        surface.albedo = 0;
        surface.normalWS = normalWS;
        float2 uv = input.uv;
        #if defined(_NORMALMAP) || defined(_PARALLAXMAP)
            float3 tangentWS = normalize(input.tangentWS.xyz);
            float3 bitangentWS = cross(normalWS, tangentWS) * input.tangentWS.w;
        #endif
        #if defined(_PARALLAXMAP)
            float2 uvDx = ddx(uv);
            float2 uvDy = ddy(uv);
            float3 viewDirTS = float3(dot(viewDirWS, tangentWS), dot(viewDirWS, bitangentWS), dot(viewDirWS, normalWS));
            uv -= PBRSceneParallax(TRANSFORM_TEX(uv, _BaseMap), uvDx * _BaseMap_ST.xy, uvDy * _BaseMap_ST.xy, viewDirTS);
        #endif

        if (sampleAlbedo)
        {
            float2 baseUV = TRANSFORM_TEX(uv, _BaseMap);
            #if defined(_PARALLAXMAP)
                surface.albedo = SAMPLE_TEXTURE2D_GRAD(_BaseMap, sampler_BaseMap, baseUV,
                    uvDx * _BaseMap_ST.xy, uvDy * _BaseMap_ST.xy).rgb * _BaseColor.rgb;
            #else
                surface.albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, baseUV).rgb * _BaseColor.rgb;
            #endif
        }

        #if defined(_NORMALMAP)
            float2 normalUV = TRANSFORM_TEX(uv, _NormalMap);
            #if defined(_PARALLAXMAP)
                float4 packedNormal = SAMPLE_TEXTURE2D_GRAD(_NormalMap, sampler_NormalMap, normalUV,
                    uvDx * _NormalMap_ST.xy, uvDy * _NormalMap_ST.xy);
            #else
                float4 packedNormal = SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, normalUV);
            #endif
            float3 normalTS = UnpackNormalScale(packedNormal, _NormalScale);
            surface.normalWS = NormalizeNormalPerPixel(TransformTangentToWorld(normalTS,
                float3x3(tangentWS, bitangentWS, normalWS)));
        #endif
        return surface;
    #endif
}

#endif
