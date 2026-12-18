#ifndef SSVGI_STATIC_GATHER_INCLUDED
#define SSVGI_STATIC_GATHER_INCLUDED

StructuredBuffer<StaticProbe> _StaticBefore;
RWStructuredBuffer<StaticProbe> _StaticAfter;
RWStructuredBuffer<uint> _StaticWinners;
int _StaticPhase;

[numthreads(64, 1, 1)]
void StaticClear(uint3 id : SV_DispatchThreadID)
{
    if (id.x < (uint)(_StaticGrid.x * _StaticGrid.y))
        _StaticWinners[id.x] = 0xffffffffu;
}

// ════════════════════════════════════════════════════════════
//  保留原世界坐标。缩远时同一格中优先保留离格心最近的可见旧点。
// ════════════════════════════════════════════════════════════
float2 ProjectStatic(float3 position)
{
    float4 clip = mul(_SSVGIViewProjection, float4(position, 1));
    float2 uv = clip.xy / max(clip.w, 1e-7) * 0.5 + 0.5;
    #if UNITY_UV_STARTS_AT_TOP
        uv.y = 1 - uv.y;
    #endif
    return clip.w > 0 ? uv * _StaticViewport.xy : -1;
}

[numthreads(64, 1, 1)]
void StaticReproject(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint)_StaticRegion.z)
        return;
    StaticProbe p = _StaticBefore[id.x];
    if (p.owner == 0)
        return;
    float2 screen = ProjectStatic(p.position);
    if (any(screen < 0) || any(screen >= _StaticViewport.xy))
        return;
    uint2 pixel = (uint2)screen;
    if (_StaticOwners.Load(int3(pixel, 0)) != p.owner)
        return;
    float3 delta = StaticPosition(pixel) - p.position;
    float3 n = SafeNormalize(_SSVGINormals.Load(int3(pixel, 0)).xyz);
    if (dot(p.normal, n) < 0.9 || abs(dot(p.normal, delta)) > _SSVGITiming.w)
        return;

    float2 tile = screen / _StaticGrid.z - _StaticRegion.xy;
    if (any(tile < 0) || any(tile >= _StaticGrid.xy))
        return;
    float2 d = frac(tile) - 0.5;
    uint score = (uint)(dot(d,d) * 120000);
    InterlockedMin(_StaticWinners[StaticIndex((uint2)tile)], (score << 16u) | id.x);
}

// ════════════════════════════════════════════════════════════
//  每格至多一个探针。空格尝试中心及四个象限，未覆盖格直接回收。
// ════════════════════════════════════════════════════════════
[numthreads(64, 1, 1)]
void StaticGather(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint)(_StaticGrid.x * _StaticGrid.y))
        return;
    StaticProbe p = (StaticProbe)0;
    uint winner = _StaticWinners[id.x];
    uint2 pixel = 0;
    if (winner != 0xffffffffu)
    {
        p = _StaticBefore[winner & 65535u];
        pixel = (uint2)max(ProjectStatic(p.position), 0);
    }
    else if (_StaticPhase >= 0)
    {
        uint2 lo = (StaticCell(id.x) + (uint2)_StaticRegion.xy) * (uint)_StaticGrid.z;
        uint2 size = min((uint2)_StaticViewport.xy - lo, (uint)_StaticGrid.z);
        [unroll]
        for (uint i = 0; i < 5; i++)
        {
            uint2 q = uint2((i - 1u) & 1u, ((i - 1u) >> 1u) & 1u);
            uint2 candidate = lo + (i == 0 ? size / 2u : size * (1u + 2u * q) / 4u);
            uint owner = _StaticOwners.Load(int3(candidate, 0));
            float3 n = _SSVGINormals.Load(int3(candidate, 0)).xyz;
            if (p.owner == 0 && owner != 0 && dot(n,n) > 0.25)
            {
                pixel = candidate;
                p.owner = owner;
                p.position = StaticPosition(candidate);
                p.normal = normalize(n);
                p.history.generation = owner;
            }
        }
    }

    if (p.owner != 0)
    {
        p.pixel = pixel.x | (pixel.y << 16u);
        if (_StaticPhase >= 0 && id.x % (uint)_StaticGrid.w == (uint)_StaticPhase)
        {
            float4 signal = _SSVGISignal.Load(int3(pixel, 0));
            if (_SSVGIKnownColors != 0)
                signal = p.position.x < 0 ? float4(0.80, 0.20, 0.05, 1) : float4(0.04, 0.30, 0.80, 1);
            float elapsed = max(_SSVGITiming.y, _SSVGITiming.x - p.history.lastTime);
            if (all(isfinite(signal)))
                AccumulateGI(p.history, signal, elapsed);
        }
    }
    _StaticAfter[id.x] = p;
}

#endif
