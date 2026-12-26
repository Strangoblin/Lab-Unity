// ════════════════════════════════════════════════════════════
//  VolumeSpaceFunction — 体积锚点、局部米制坐标、归一化映射与射线区间
//  依赖 TransformFunction 和 RayStepFunction。size 为各轴完整长度，rotation 为局部到世界的四元数。
// ════════════════════════════════════════════════════════════
#ifndef VOLUMESPACEFUNCTION_HLSL_INCLUDED
#define VOLUMESPACEFUNCTION_HLSL_INCLUDED

struct VolumeSpace
{
    float3 anchorWS;
    float3 size;
    float4 rotation;
};

// ════════════════════════════════════════════════════════════
//  Volume_CreateSpace — 以中心为锚点，忽略负尺寸的符号
// ════════════════════════════════════════════════════════════
VolumeSpace Volume_CreateSpace(float3 anchorWS, float3 size, float4 rotation)
{
    VolumeSpace space;
    space.anchorWS = anchorWS;
    space.size = max(abs(size), 1e-6);
    space.rotation = rotation;
    return space;
}

// ════════════════════════════════════════════════════════════
//  Volume_ToLocal — 刚性逆变换，保留米制距离
// ════════════════════════════════════════════════════════════
float3 Volume_ToLocal(VolumeSpace space, float3 positionWS)
{
    return TRS3D_InverseRotate(positionWS - space.anchorWS, space.rotation);
}

// ════════════════════════════════════════════════════════════
//  Volume_LocalRay — 起点参与平移，方向只做逆旋转，距离区间保持不变
// ════════════════════════════════════════════════════════════
RayStepRay Volume_LocalRay(VolumeSpace space, RayStepRay rayWS)
{
    RayStepRay ray = rayWS;
    ray.origin = Volume_ToLocal(space, rayWS.origin);
    ray.direction = TRS3D_InverseRotate(rayWS.direction, space.rotation);
    return ray;
}

// ════════════════════════════════════════════════════════════
//  Volume_UVW — 盒中心为 0.5，保留越界坐标供光照探针判定
// ════════════════════════════════════════════════════════════
float3 Volume_UVW(float3 positionOS, float3 size)
{
    return positionOS / size + 0.5;
}

// ════════════════════════════════════════════════════════════
//  Volume_GroundUVW — groundY 与 positionOS.y 必须使用同一局部高度基准
// ════════════════════════════════════════════════════════════
float3 Volume_GroundUVW(float3 positionOS, float3 size, float groundY)
{
    float3 uvw = Volume_UVW(positionOS, size);
    uvw.y = (positionOS.y - groundY) / size.y;
    return uvw;
}

// ════════════════════════════════════════════════════════════
//  Volume_BoxInterval — 保留未裁剪的近远点，允许相机在盒内时 near < 0
// ════════════════════════════════════════════════════════════
bool Volume_BoxInterval(RayStepRay rayOS, float3 size, out float2 interval)
{
    float3 halfSize = size * 0.5;
    interval = float2(-1e30, 1e30);
    if (!RayStep_ClipInterval(rayOS.origin.x, rayOS.direction.x, float2(-halfSize.x, halfSize.x), interval))
        return false;
    if (!RayStep_ClipInterval(rayOS.origin.y, rayOS.direction.y, float2(-halfSize.y, halfSize.y), interval))
        return false;
    if (!RayStep_ClipInterval(rayOS.origin.z, rayOS.direction.z, float2(-halfSize.z, halfSize.z), interval))
        return false;
    return min(interval.y, rayOS.distanceRange.y) > max(interval.x, rayOS.distanceRange.x);
}

#endif // VOLUMESPACEFUNCTION_HLSL_INCLUDED

