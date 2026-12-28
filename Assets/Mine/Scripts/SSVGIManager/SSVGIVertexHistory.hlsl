// SSVGI receiver history and interpolation shared by the two vertex passes.
#ifndef SSVGI_VERTEX_HISTORY_INCLUDED
#define SSVGI_VERTEX_HISTORY_INCLUDED

struct VGIVertex
{
    float4 positionOS;
    float4 normalOS;
};
StructuredBuffer<VGIVertex> _SSVGIVertices;
struct VGITransform
{
    float4x4 toWorld;
    float4x4 normalToWorld;
};
StructuredBuffer<VGITransform> _SSVGITransforms;

// Match SSVGIManager.VertexHistory (24 bytes per camera slot).
struct VertexHistory
{
    float3 mean;
    uint count;
    float lastTime;
    float confidence;
};

#if defined(SSVGI_VERTEX_DRAW) || defined(SSVGI_POINT_DRAW)
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

StructuredBuffer<VertexHistory> _SSVGIHistory;
uint _SSVGIHistoryBase, _SSVGIVertexCount;
float4 _SSVGIDisplay; // time, hold, fade, intensity or debug mode
#ifdef SSVGI_POINT_DRAW
uint _PointDynamicReceiver;
#endif

#ifdef SSVGI_VERTEX_DRAW
struct GIAttributes
{
    float3 positionOS : POSITION;
    uint vertexId : SV_VertexID;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct GIVaryings { float4 positionCS : SV_POSITION; float4 color : TEXCOORD0; };
#endif

// ════════════════════════════════════════════════════════════
//  根据观测次数和年龄生成预乘颜色与权重
// ════════════════════════════════════════════════════════════
float4 SSVGI_HistoryColor(VertexHistory history)
{
    float age = max(0, _SSVGIDisplay.x - history.lastTime);
    if (_SSVGIDisplay.w < -1.5)
        return float4(history.count > 0 ? lerp(float3(0.03, 0.3, 0.6), float3(0.65, 0.05, 0),
            saturate(age / 2)) : 0, 1);
    if (_SSVGIDisplay.w < 0)
        return float4(saturate(history.count / 8.0) * float3(0.08, 0.7, 0.25), 1);
    float readiness = saturate(history.count / 8.0);
    #ifdef SSVGI_POINT_DRAW
        // Moving receivers invalidate every frame. Their first valid sample
        // must retain full brightness even if the point never reaches count 8.
        if (_PointDynamicReceiver != 0) readiness = history.count > 0 ? 1 : 0;
    #endif
    float weight = readiness * (1 - saturate((age - _SSVGIDisplay.y) / max(0.01, _SSVGIDisplay.z)));
    return float4(history.mean * weight, weight);
}

// ════════════════════════════════════════════════════════════
//  按原网格索引读取相机历史，交由光栅器插值
// ════════════════════════════════════════════════════════════
#ifdef SSVGI_VERTEX_DRAW
GIVaryings VertGI(GIAttributes input)
{
    UNITY_SETUP_INSTANCE_ID(input);
    uint slot = _SSVGIHistoryBase + input.vertexId;
    #if defined(UNITY_INSTANCING_ENABLED)
        slot += unity_InstanceID * _SSVGIVertexCount;
    #endif
    GIVaryings output;
    output.positionCS = TransformObjectToHClip(input.positionOS);
    output.color = SSVGI_HistoryColor(_SSVGIHistory[slot]);
    return output;
}

#endif
#endif
#endif
