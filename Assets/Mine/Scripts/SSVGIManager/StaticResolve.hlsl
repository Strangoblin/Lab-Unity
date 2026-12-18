#ifndef SSVGI_STATIC_RESOLVE_INCLUDED
#define SSVGI_STATIC_RESOLVE_INCLUDED
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "SSVGIVertexHistory.hlsl"
Texture2D<float> _SSVGIDepth;
Texture2D<float4> _SSVGINormals;
float4x4 _SSVGIInverseViewProjection;
#include "StaticSurface.hlsl"

StructuredBuffer<StaticProbe> _StaticPoints;
uint _StaticOwner;
int _StaticMarkers;
int _StaticHybrid;

float4 VertStaticOwner(float3 positionOS : POSITION) : SV_POSITION
{
    return TransformObjectToHClip(positionOS);
}

uint FragStaticOwner() : SV_Target
{
    return _StaticOwner;
}

float4 VertStaticResolve(uint vertex : SV_VertexID) : SV_POSITION
{
    return GetFullScreenTriangleVertexPosition(vertex);
}

// ════════════════════════════════════════════════════════════
//  投影邻域内用世界距离、法线和双侧切平面筛选，再按有效历史插值。
// ════════════════════════════════════════════════════════════
float4 ResolveStatic(float4 positionCS : SV_POSITION) : SV_Target
{
    uint2 pixel = (uint2)positionCS.xy;
    uint owner = _StaticOwners.Load(int3(pixel, 0));
    if (owner == 0)
        return 0;

    float3 position = StaticPosition(pixel);
    float3 n = SafeNormalize(_SSVGINormals.Load(int3(pixel, 0)).xyz);
    int2 cell = (int2)(pixel / (uint)_StaticGrid.z) - (int2)_StaticRegion.xy;
    float worldPitch = 2 * _StaticGrid.z * _StaticViewport.w *
        abs(TransformWorldToHClip(position).w / UNITY_MATRIX_P._m11);
    float plane = min(0.04, 0.2 * worldPitch);
    float4 light = 0;
    float total = 0;
    float support = 0;
    [loop]
    for (int y = max(0,cell.y-1); y <= min(cell.y+1,(int)_StaticGrid.y-1); y++)
    [loop]
    for (int x = max(0,cell.x-1); x <= min(cell.x+1,(int)_StaticGrid.x-1); x++)
    {
        StaticProbe p = _StaticPoints[StaticIndex(uint2(x,y))];
        if (p.owner == 0)
            continue;
        float2 dp = float2(StaticPixel(p.pixel)) - pixel;
        if (_StaticMarkers != 0 && dot(dp,dp) <= 1)
            return float4(0.05, 1, 0.65, 1);
        float3 delta = p.position - position;
        float align = dot(n,p.normal);
        if (align < 0.8 || max(abs(dot(n,delta)),abs(dot(p.normal,delta))) > plane)
            continue;
        float d2 = max(dot(dp,dp) / (2.25 * _StaticGrid.z * _StaticGrid.z),
            dot(delta,delta) / max(9 * worldPitch * worldPitch, 1e-10));
        if (d2 >= 1)
            continue;
        float4 observation = SSVGI_HistoryColor(p.history);
        if (observation.a <= 0)
            continue;
        float shape = (1 - d2) * (1 - d2) * align / max(d2, 1e-5);
        total += shape;
        light += shape * observation;
        support += (1 - smoothstep(0.25, 1, d2)) * observation.a;
    }
    float weight = light.a / max(total, 0.2);
    float alpha = smoothstep(0, 0.5, weight);
    // Hybrid needs several nearby observations before suppressing the screen estimate.
    if (_StaticHybrid != 0)
        alpha *= smoothstep(0, 3, support);
    return float4(light.rgb / max(light.a, 1e-8), alpha);
}

float4 FragStaticGI(float4 positionCS : SV_POSITION) : SV_Target
{
    float4 result = ResolveStatic(positionCS);
    return float4(result.rgb * result.a * (_SSVGIDisplay.w < 0 ? 1 : _SSVGIDisplay.w), 0);
}
#endif
