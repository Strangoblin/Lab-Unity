#ifndef SSVGI_PROBE_HISTORY_INCLUDED
#define SSVGI_PROBE_HISTORY_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "SSVGIVertexHistory.hlsl"

struct SSVGIProbeAnchor { float4 positionA, normalA, positionB, normalB; };
StructuredBuffer<SSVGIProbeAnchor> _SSVGIAnchors;
StructuredBuffer<uint> _SSVGIProbeGrid;
float4 _SSVGIProbeParams; // inverse radius, plane tolerance, normal threshold, bucket mask
uint _SSVGIProbeMask;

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
//  接收端插值 — 与 SurfaceProbeSet.Query 使用相同的几何门限和距离权重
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
        float4 anchor = _SSVGIAnchors[id].positionA;
        if ((_SSVGIProbeMask & (1u << ((uint)anchor.w - 1u))) == 0u)
            continue;
        float3 delta = anchor.xyz - input.positionWS;
        float3 scaled = delta * _SSVGIProbeParams.x;
        float d2 = dot(scaled, scaled);
        if (d2 >= 1 || abs(dot(normal, delta)) > _SSVGIProbeParams.y)
            continue;

        float3 direction = _SSVGIAnchors[id].normalA.xyz;
        float alignment = dot(normal, direction);
        if (alignment < _SSVGIProbeParams.z || abs(dot(direction, delta)) > _SSVGIProbeParams.y)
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
