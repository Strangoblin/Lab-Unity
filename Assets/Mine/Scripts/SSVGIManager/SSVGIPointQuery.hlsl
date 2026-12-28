#ifndef SSVGI_POINT_QUERY_INCLUDED
#define SSVGI_POINT_QUERY_INCLUDED

StructuredBuffer<uint> _PointTable;
StructuredBuffer<float4> _PointStaticGI;
float _PointStaticInvWeight;

// The camera's observation age and sample count always describe the dynamic layer.
float4 SSVGI_PointColor(uint id)
{
    float4 live = SSVGI_HistoryColor(_SSVGIHistory[_SSVGIHistoryBase + id]);
    if (_PointStaticInvWeight > 0 && _SSVGIDisplay.w >= 0)
    {
        float4 cached = _PointStaticGI[id];
        if (cached.w > 0)
        {
            // Blend premultiplied radiance and support together, so a cold camera
            // cannot darken the cache and a weak estimate has limited influence.
            float blend = smoothstep(0, 1, cached.w * _PointStaticInvWeight);
            return lerp(live, float4(cached.rgb, 1), blend);
        }
    }
    // Preserve the original fade for the camera-only fallback, including valid black.
    return float4(live.rgb, live.a > 0 ? 1 : 0);
}

float _PointInvRadius;
uint _PointActiveCount, _PointSolidCount;
StructuredBuffer<float> _PointPhases;
float _PointLodBlend;

float SSVGI_Activation(uint id)
{
    if (id < _PointSolidCount) return 1;
    return smoothstep(0, 1, _PointPhases[_SSVGIHistoryBase + id]);
}

uint _PointDiagnostic;

struct PointVaryings
{
    float4 positionCS : SV_POSITION;
    float3 positionOS : TEXCOORD0;
    float2 grid : TEXCOORD1;
    nointerpolation uint2 range : TEXCOORD2;
};

PointVaryings VertPoint(float3 positionOS : POSITION, float4 query : TEXCOORD3)
{
    PointVaryings o;
    o.positionCS = TransformObjectToHClip(positionOS);
    o.positionOS = positionOS;
    o.grid = query.xy * query.w;
    o.range = (uint2)query.zw;
    return o;
}

// The last diagonal cell owns the triangle boundary too.
uint SSVGI_PointList(PointVaryings input)
{
    uint n = input.range.y;
    uint2 cell = min((uint2)max(0, floor(input.grid)), n - 1);
    cell.x = min(cell.x, n - 1 - cell.y);
    uint row = cell.y * (2 * n + 1 - cell.y) / 2;
    return _PointTable[input.range.x + row + cell.x];
}

float3 SSVGI_CountColor(uint count)
{
    if (count == 0) return float3(1, 0, 0);
    if (count <= 2) return float3(1, 0.38, 0.02);
    if (count <= 6) return float3(0.03, 0.65, 0.32);
    if (count <= 12) return float3(0.02, 0.32, 0.95);
    return float3(0.55, 0.05, 0.8);
}

// Balanced has zero slope at both the center and the support boundary.
float SSVGI_PointWeight(float q)
{
    float s = 1 - q;
    return s * s * (2 * q + 1);
}

// Diagnostic draws alone revisit the list to measure the final, corrected weights.
float4 SSVGI_WeightStats(uint start, uint count, float3 positionOS, float3 correction)
{
    float mass = 0, squared = 0, peak = 0;
    uint observed = 0;
    [loop]
    for (uint i = 0; i < count; ++i)
    {
        uint id = _PointTable[start + 1 + i];
        if (id >= _PointActiveCount) continue;
        float3 delta = _SSVGIVertices[_SSVGIMeshBase + id].positionOS.xyz - positionOS;
        float q = length(delta) * _PointInvRadius;
        if (q >= 1) continue;
        float alpha = SSVGI_PointColor(id).a;
        observed += alpha > 0 ? 1u : 0u;
        float w = alpha * SSVGI_Activation(id) * SSVGI_PointWeight(q) * (1 - dot(delta * _PointInvRadius, correction));
        mass += w;
        squared += w * w;
        peak = max(peak, w);
    }
    if (_PointDiagnostic == 5)
        return float4(count, observed, mass * mass / max(squared, 1e-30), 0);
    float share = peak / max(mass, 1e-30);
    return float4(share.xxx, 0);
}

// Only candidates whose compact support reaches this fragment contribute.
// History alpha encodes freshness, independently from the geometric weight.
float4 FragPoint(PointVaryings input) : SV_Target
{
    uint start = SSVGI_PointList(input);
    uint count = _PointTable[start];
    if (_PointDiagnostic == 4)
        return _PointLodBlend * float4(SSVGI_CountColor(count), 0);

    float4 sum = 0;
    uint covered = 0, observed = 0;
    float4 momentX = 0, momentY = 0, momentZ = 0;
    [loop]
    for (uint i = 0; i < count; ++i)
    {
        uint id = _PointTable[start + 1 + i];
        if (id >= _PointActiveCount) continue;
        float3 delta = _SSVGIVertices[_SSVGIMeshBase + id].positionOS.xyz - input.positionOS;
        float q = length(delta) * _PointInvRadius;
        if (q >= 1) continue;
        covered++;
        float4 gi = SSVGI_PointColor(id);
        if (gi.a <= 0) continue;
        observed++;
        float4 value = gi * (SSVGI_Activation(id) * SSVGI_PointWeight(q));
        sum += value;
        float3 offset = delta * _PointInvRadius;
        momentX += offset.x * value;
        momentY += offset.y * value;
        momentZ += offset.z * value;
    }
    if (_PointDiagnostic == 2 || _PointDiagnostic == 3)
        return _PointLodBlend * float4(SSVGI_CountColor(_PointDiagnostic == 2 ? covered : observed), 0);

    // Attenuate the crowded side by 1 - dot(offset, correction). Both vectors
    // have length < 1, so weights stay positive even for one-sided support.
    float3 center = float3(momentX.a, momentY.a, momentZ.a) / max(sum.a, 1e-20);
    // Second moment along one axis of a smoothstep disk in radius units.
    const float variance = 5.0 / 42.0;
    float3 correction = center * rsqrt(dot(center, center) + variance * variance);
    sum -= correction.x * momentX + correction.y * momentY + correction.z * momentZ;
    if (_PointDiagnostic == 5 || _PointDiagnostic == 6)
        return _PointLodBlend * SSVGI_WeightStats(start, count, input.positionOS, correction);

    float3 color = sum.rgb / max(sum.a, 1e-7);
    float scale = _PointDiagnostic == 1 || _SSVGIDisplay.w < 0 ? 1 : _SSVGIDisplay.w;
    // Additive Stage draws accumulate premultiplied radiance and coverage.
    // Observed black still covers the screen signal in Hybrid mode.
    return _PointLodBlend * float4(color * scale, saturate(sum.a * 1e7));
}
#endif
