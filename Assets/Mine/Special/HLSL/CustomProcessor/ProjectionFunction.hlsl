// ════════════════════════════════════════════════════════════
// 轴向投影坐标和片元纹理采样。
// ════════════════════════════════════════════════════════════
#ifndef PROJECTIONFUNCTION_HLSL_INCLUDED
#define PROJECTIONFUNCTION_HLSL_INCLUDED

//direction weight function
float3 DirectionWeight(float3 normalWS, float sharpness)
{
    //sharpness is recommonded to be about 100
    float3 a = pow(abs(normalWS), sharpness);
    float  b = dot(a, float3(1.0, 1.0, 1.0));
    float3 weight = a / b;
    return weight;
}

float2 ProjectionAxisUV(float3 position, float3 remap, uint axis)
{
    float3 planeU = position.zxx * remap;
    float3 planeV = position.yzy;
    return float2(planeU[axis], planeV[axis]);
}

float2 ProjectionWeightedUV(float3 position, float3 remap, float3 weights)
{
    return float2(dot(position.zxx * remap, weights), dot(position.yzy, weights));
}

float3 ProjectionSampleAxis(Texture2D tex, SamplerState sam, float3 position, float3 positionDx, float3 positionDy, float3 remap, uint axis)
{
    float2 uv = ProjectionAxisUV(position, remap, axis);
    float2 uvDx = ProjectionAxisUV(positionDx, remap, axis);
    float2 uvDy = ProjectionAxisUV(positionDy, remap, axis);
    return tex.SampleGrad(sam, uv, uvDx, uvDy).rgb;
}

float2 LowCostTriplanarProjectionUV(float3 normalWS, float3 positionWS, float sharpness, float scale)
{
    float3 weight = round(DirectionWeight(normalWS, sharpness));
    float3 remap = sign(normalWS) * float3(1, 1, -1);
    return ProjectionWeightedUV(positionWS * scale, remap, weight);
}

float3 LowCostTriplanarProjectionTex(Texture2D tex, SamplerState sam, float3 normalWS, float3 positionWS, float sharpness, float scale)
{
    float3 weight = round(DirectionWeight(normalWS, sharpness));
    float3 remap = sign(normalWS) * float3(1, 1, -1);
    float3 positionUV = positionWS * scale;
    float2 uv = ProjectionWeightedUV(positionUV, remap, weight);
    float2 uvDx = ProjectionWeightedUV(ddx(positionUV), remap, weight);
    float2 uvDy = ProjectionWeightedUV(ddy(positionUV), remap, weight);
    return tex.SampleGrad(sam, uv, uvDx, uvDy).rgb;
}

float3 HighCostTriplanarProjectionTex(Texture2D tex, SamplerState sam, float3 normalWS, float3 positionWS, float sharpness, float scale)
{
    float3 weight = DirectionWeight(normalWS, sharpness);
    float3 remap  = sign(normalWS) * float3(1, 1, -1);
    float3 positionUV = positionWS * scale;
    float3 positionDx = ddx(positionUV);
    float3 positionDy = ddy(positionUV);
    float3 colorX = ProjectionSampleAxis(tex, sam, positionUV, positionDx, positionDy, remap, 0u);
    float3 colorY = ProjectionSampleAxis(tex, sam, positionUV, positionDx, positionDy, remap, 1u);
    float3 colorZ = ProjectionSampleAxis(tex, sam, positionUV, positionDx, positionDy, remap, 2u);
    return colorX * weight.x + colorY * weight.y + colorZ * weight.z;
}

// ════════════════════════════════════════════════════════════
// 双平面选轴 — 返回主轴、次轴与次轴权重，供同一表面的多张贴图复用。
// ════════════════════════════════════════════════════════════
float ProjectionSelectBiplanar(float3 normalWS, float sharpness, out uint primaryAxis, out uint secondaryAxis)
{
    float3 alignment = abs(normalWS);
    primaryAxis = alignment.x >= alignment.y ? 0u : 1u;
    secondaryAxis = 1u - primaryAxis;
    if (alignment.z > alignment[primaryAxis])
    {
        secondaryAxis = primaryAxis;
        primaryAxis = 2u;
    }
    else if (alignment.z > alignment[secondaryAxis])
    {
        secondaryAxis = 2u;
    }

    // The smallest component is at most length(normalWS) / sqrt(3).
    float threshold = length(normalWS) * 0.57735026919;
    float2 weights = max(float2(alignment[primaryAxis], alignment[secondaryAxis]) - threshold, 0.0);
    float secondaryWeight = 0.0;
    if (weights.y > 0.0)
        secondaryWeight = pow(saturate(weights.y / weights.x), max(sharpness, 0.0));
    return secondaryWeight / (1.0 + secondaryWeight);
}

// ════════════════════════════════════════════════════════════
// 双平面投影 — 沿选中的两个轴采样后混合。
// ════════════════════════════════════════════════════════════
float3 MidCostBiplanarProjectionTex(Texture2D tex, SamplerState sam, float3 normalWS, float3 positionWS, float sharpness, float scale)
{
    float3 positionUV = positionWS * scale;
    float3 positionDx = ddx(positionUV);
    float3 positionDy = ddy(positionUV);
    uint primaryAxis, secondaryAxis;
    float secondaryWeight = ProjectionSelectBiplanar(normalWS, sharpness, primaryAxis, secondaryAxis);

    float3 remap = sign(normalWS) * float3(1, 1, -1);
    float3 primaryColor = ProjectionSampleAxis(tex, sam, positionUV, positionDx, positionDy, remap, primaryAxis);
    float3 secondaryColor = ProjectionSampleAxis(tex, sam, positionUV, positionDx, positionDy, remap, secondaryAxis);
    return lerp(primaryColor, secondaryColor, secondaryWeight);
}

#endif
