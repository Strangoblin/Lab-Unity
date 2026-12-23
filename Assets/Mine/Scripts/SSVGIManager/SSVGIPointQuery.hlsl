#ifndef SSVGI_POINT_QUERY_INCLUDED
#define SSVGI_POINT_QUERY_INCLUDED

StructuredBuffer<uint> _PointTable;
float _PointInvRadius;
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

// Only candidates whose compact support reaches this fragment contribute.
// History alpha encodes freshness, independently from the geometric weight.
float4 FragPoint(PointVaryings input) : SV_Target
{
    uint start = SSVGI_PointList(input);
    uint count = _PointTable[start];
    if (_PointDiagnostic == 4)
        return float4(SSVGI_CountColor(count), 0);

    float4 sum = 0;
    uint covered = 0, observed = 0;
    float supportedWeight = 0;
    float squaredWeight = 0;
    [loop]
    for (uint i = 0; i < count; ++i)
    {
        uint id = _PointTable[start + 1 + i];
        float3 delta = _SSVGIVertices[_SSVGIMeshBase + id].positionOS.xyz - input.positionOS;
        float q = length(delta) * _PointInvRadius;
        if (q >= 1) continue;
        covered++;
        float4 gi = SSVGI_HistoryColor(_SSVGIHistory[_SSVGIHistoryBase + id]);
        observed += gi.a > 0 ? 1u : 0u;
        float s = 1 - q;
        float weight = s * s * s * s * (4 * q + 1);
        if (gi.a > 0) supportedWeight += weight;
        if (_PointDiagnostic == 5) squaredWeight += (gi.a * weight) * (gi.a * weight);
        sum += gi * weight;
    }
    // Diagnostic RGB stores list length, live support and effective contributor count.
    if (_PointDiagnostic == 5)
        return float4(count, observed, sum.a * sum.a / max(squaredWeight, 1e-30), 0);
    if (_PointDiagnostic == 2 || _PointDiagnostic == 3)
        return float4(SSVGI_CountColor(_PointDiagnostic == 2 ? covered : observed), 0);

    // Exclude unobserved points from normalization, retain the warmup and expiry fade.
    float3 color = sum.rgb / max(supportedWeight, 1e-7);
    float scale = _PointDiagnostic == 1 || _SSVGIDisplay.w < 0 ? 1 : _SSVGIDisplay.w;
    return float4(color * scale, 0);
}
#endif
