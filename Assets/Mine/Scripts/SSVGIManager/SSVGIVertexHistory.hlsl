// Shared GPU layout for imported VGI vertices and camera history.
#ifndef SSVGI_VERTEX_HISTORY_INCLUDED
#define SSVGI_VERTEX_HISTORY_INCLUDED

struct VGIVertex
{
    float4 positionLayer;
    float4 normalSpacing;
};
StructuredBuffer<VGIVertex> _SSVGIAnchors;

struct VertexHistory
{
    float3 mean;
    uint count;
    uint lastFrame;
    uint firstFrame;
    float lastTime;
    float confidence;
};

#endif
