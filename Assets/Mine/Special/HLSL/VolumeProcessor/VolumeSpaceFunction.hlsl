// ════════════════════════════════════════════════════════════
//  VolumeSpaceFunction — 体积锚点、局部米制坐标、归一化映射与射线区间
//  依赖 URP Core、TransformFunction 和 RayStepFunction。size 为各轴完整长度，rotation 为局部到世界的四元数。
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
//  Volume_IsSkyDepth — 深度纹理的远平面判定，容差由调用方指定
// ════════════════════════════════════════════════════════════
bool Volume_IsSkyDepth(float rawDepth, float tolerance)
{
    #if UNITY_REVERSED_Z
        return rawDepth <= tolerance;
    #else
        return rawDepth >= 1.0 - tolerance;
    #endif
}

// ════════════════════════════════════════════════════════════
//  Volume_WorldPosition — 输入设备深度。farInset 可将天空样本移离远平面，0 保留原深度。
// ════════════════════════════════════════════════════════════
float3 Volume_WorldPosition(float2 uv, float rawDepth, float farInset, float4x4 inverseVP)
{
    #if UNITY_REVERSED_Z
        rawDepth = max(rawDepth, farInset);
    #else
        rawDepth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, min(rawDepth, 1.0 - farInset));
    #endif
    return ComputeWorldSpacePosition(uv, rawDepth, inverseVP);
}

// ════════════════════════════════════════════════════════════
//  Volume_PerspectiveRay — 用同一米制长度归一化方向并限制场景可见距离
// ════════════════════════════════════════════════════════════
bool Volume_PerspectiveRay(float3 originWS, float3 positionWS, out RayStepRay ray)
{
    ray = (RayStepRay)0;
    float3 delta = positionWS - originWS;
    float sceneDistance = length(delta);
    if (!(sceneDistance > 1e-5) || !isfinite(sceneDistance)) return false;
    ray.origin = originWS;
    ray.direction = delta / sceneDistance;
    ray.distanceRange = float2(0.0, sceneDistance);
    return true;
}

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
//  Volume_Overlap — 射线区间求交，终点不大于起点表示无可积长度
// ════════════════════════════════════════════════════════════
float2 Volume_Overlap(float2 a, float2 b)
{
    return float2(max(a.x, b.x), min(a.y, b.y));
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
    float2 visible = Volume_Overlap(interval, rayOS.distanceRange);
    return visible.y > visible.x;
}

// ════════════════════════════════════════════════════════════
//  Volume_BoxInterval — 世界空间轴对齐盒，仍返回未裁剪区间
// ════════════════════════════════════════════════════════════
bool Volume_BoxInterval(RayStepRay rayWS, float3 centerWS, float3 size, out float2 interval)
{
    rayWS.origin -= centerWS;
    return Volume_BoxInterval(rayWS, size, interval);
}

// ════════════════════════════════════════════════════════════
//  Volume_ShellFace — RGB 以零清屏并逐通道 Max 混合，记录最近正面、最远背面和最近背面
// ════════════════════════════════════════════════════════════
float3 Volume_ShellFace(float distance, bool frontFace)
{
    float nearest = rcp(1.0 + distance);
    return frontFace ? float3(nearest, 0, 0) : float3(0, distance, nearest);
}

// ════════════════════════════════════════════════════════════
//  Volume_ShellInterval — 先遇到背面时相机在壳内。非凸壳只返回包住全部交点的区间。
// ════════════════════════════════════════════════════════════
float2 Volume_ShellInterval(float3 bounds)
{
    float entry = bounds.r > bounds.b ? rcp(max(bounds.r, 1e-6)) - 1.0 : 0.0;
    return float2(entry, bounds.g);
}

#endif // VOLUMESPACEFUNCTION_HLSL_INCLUDED
