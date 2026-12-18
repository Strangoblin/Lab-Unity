// SSVGI receiver history and interpolation shared by the two vertex passes.
#ifndef SSVGI_VERTEX_HISTORY_INCLUDED
#define SSVGI_VERTEX_HISTORY_INCLUDED

struct VertexHistory
{
    float3 mean;
    uint count;
    uint lastFrame;
    uint generation;
    float lastTime;
    float confidence;
};
StructuredBuffer<VertexHistory> _SSVGIHistory;
uint _SSVGIVertexBase;
float4 _SSVGIDisplay; // time, hold, fade, intensity or debug mode

struct GIVaryings { float4 positionCS : SV_POSITION; float4 color : TEXCOORD0; };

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

GIVaryings VertGI(float3 positionOS : POSITION, uint vertexId : SV_VertexID)
{
    GIVaryings output;
    output.positionCS = TransformObjectToHClip(positionOS);
    output.color = SSVGI_HistoryColor(_SSVGIHistory[_SSVGIVertexBase + vertexId]);
    return output;
}

#endif
