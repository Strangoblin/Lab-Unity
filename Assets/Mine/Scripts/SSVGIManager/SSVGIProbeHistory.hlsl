#ifndef SSVGI_PROBE_HISTORY_INCLUDED
#define SSVGI_PROBE_HISTORY_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "SSVGIVertexHistory.hlsl"

StructuredBuffer<VertexHistory> _SSVGIHistory;
float4 _SSVGIDisplay; // time, hold, fade, intensity or debug mode
StructuredBuffer<uint> _SSVGIProbeGrid;
float4 _SSVGIProbeParams; // inverse cell size, radius scale, normal threshold, bucket mask
uint _SSVGIProbeMask;

float4 SSVGI_HistoryColor(VertexHistory history)
{
    float age = max(0, _SSVGIDisplay.x - history.lastTime);
    if (_SSVGIDisplay.w < -1.5)
        return float4(history.count > 0 ? lerp(float3(0.03, 0.3, 0.6), float3(0.65, 0.05, 0),
            saturate(age / 2)) : 0, 1);
    if (_SSVGIDisplay.w < 0)
        return float4(saturate(history.count / 8.0) * float3(0.08, 0.7, 0.25), 1);
    float weight = saturate(history.count / 8.0)
        * (1 - saturate((age - _SSVGIDisplay.y) / max(0.01, _SSVGIDisplay.z)));
    return float4(history.mean * weight, weight);
}

struct ProbeVaryings
{
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float3 normalWS : TEXCOORD1;
};

// ════════════════════════════════════════════════════════════
//  原网格重绘 — 保留原始深度，在片元处查询世界空间探针
// ════════════════════════════════════════════════════════════
ProbeVaryings VertProbe(float3 positionOS : POSITION, float3 normalOS : NORMAL)
{
    ProbeVaryings o;
    o.positionCS = TransformObjectToHClip(positionOS);
    o.positionWS = TransformObjectToWorld(positionOS);
    o.normalWS = TransformObjectToWorldNormal(normalOS);
    return o;
}

// ════════════════════════════════════════════════════════════
//  接收端插值 — 按每个资产顶点的世界间距选择邻域半径和切平面容差
// ════════════════════════════════════════════════════════════
float4 FragProbeDiffuse(ProbeVaryings input) : SV_Target
{
    float3 normal = SafeNormalize(input.normalWS);
    uint3 cell = asuint((int3)floor(input.positionWS * _SSVGIProbeParams.x));
    uint bucket = (cell.x * 73856093u + cell.y * 19349663u + cell.z * 83492791u)
        & (uint)_SSVGIProbeParams.w;
    uint start = _SSVGIProbeGrid[bucket];
    uint end = _SSVGIProbeGrid[bucket + 1u];
    float4 light = 0;
    float total = 0;
    [loop]
    for (uint i = start; i < end; i++)
    {
        uint id = _SSVGIProbeGrid[i];
        VGIVertex vertex = _SSVGIAnchors[id];
        float4 anchor = vertex.positionLayer;
        if ((_SSVGIProbeMask & (1u << (uint)anchor.w)) == 0u)
            continue;
        float3 delta = anchor.xyz - input.positionWS;
        float spacing = vertex.normalSpacing.w;
        float planeTolerance = min(0.04, spacing * 0.2);
        float3 scaled = delta * rcp(spacing * _SSVGIProbeParams.y);
        float d2 = dot(scaled, scaled);
        if (d2 >= 1 || abs(dot(normal, delta)) > planeTolerance)
            continue;

        float3 direction = vertex.normalSpacing.xyz;
        float alignment = dot(normal, direction);
        if (alignment < _SSVGIProbeParams.z || abs(dot(direction, delta)) > planeTolerance)
            continue;

        // A valid zero-bounce observation can have zero trace-hit confidence.
        float4 observation = SSVGI_HistoryColor(_SSVGIHistory[id]);
        if (observation.w <= 0)
            continue;
        float shape = (1 - d2) * (1 - d2) * alignment / max(d2, 1e-6);
        total += shape;
        light += shape * observation;
    }

    // Fade at the outer rim of an isolated probe. Never let hidden probes darken a neighbour.
    float weight = light.w / max(total, 0.2);
    return float4(light.rgb / max(light.w, 1e-8), smoothstep(0, 0.5, weight));
}

// ════════════════════════════════════════════════════════════
//  小屋预览 — 沿用原型的漫反射强度与采样计数、年龄显示
// ════════════════════════════════════════════════════════════
float4 FragProbeGI(ProbeVaryings input) : SV_Target
{
    float4 gi = FragProbeDiffuse(input);
    return float4(gi.rgb * gi.a * (_SSVGIDisplay.w < 0 ? 1 : _SSVGIDisplay.w), 0);
}

#endif
