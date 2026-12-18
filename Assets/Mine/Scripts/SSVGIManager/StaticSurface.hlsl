#ifndef SSVGI_STATIC_SURFACE_INCLUDED
#define SSVGI_STATIC_SURFACE_INCLUDED

struct StaticProbe
{
    float3 position;
    uint owner;
    float3 normal;
    uint pixel;
    VertexHistory history;
};

float4 _StaticGrid; // columns, rows, pitch, update phases
float4 _StaticRegion; // origin in tiles, previous slot count, reserved
float4 _StaticViewport; // width, height, 1/width, 1/height
Texture2D<uint> _StaticOwners;

float3 StaticPosition(uint2 pixel)
{
    float depth = _SSVGIDepth.Load(int3(pixel, 0));
    #if !UNITY_REVERSED_Z
        depth = lerp(UNITY_NEAR_CLIP_VALUE, 1, depth);
    #endif
    return ComputeWorldSpacePosition((pixel + 0.5) * _StaticViewport.zw, depth, _SSVGIInverseViewProjection);
}

uint2 StaticCell(uint index)
{
    return uint2(index % (uint)_StaticGrid.x, index / (uint)_StaticGrid.x);
}

uint StaticIndex(uint2 cell)
{
    return cell.x + cell.y * (uint)_StaticGrid.x;
}

uint2 StaticPixel(uint packed)
{
    return uint2(packed & 65535u, packed >> 16u);
}
#endif
