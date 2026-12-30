#ifndef NEURAL_ELLIPSOID_TRANSPORT_INCLUDED
#define NEURAL_ELLIPSOID_TRANSPORT_INCLUDED

#if defined(_SMALL_ON)
    #include "L2SmallWeights.hlsl"
#else
    #include "L2Weights.hlsl"
#endif

// ════════════════════════════════════════════════════════════
//  Unit-sphere coordinates, physical lengths in mean-free-path model units.
// ════════════════════════════════════════════════════════════
struct VolumeQuery
{
    float3 surface;
    float3 axes;
    float3 view;
    float3 light;
};

float L2Exit(float3 q, float3 d)
{
    float a = dot(d, d);
    float b = dot(q, d);
    return max(0.0, sqrt(max(0.0, b*b + a*(1.0-dot(q,q)))) - b) / a;
}

float3 L2ScatteredRadiance(VolumeQuery query)
{
    float3 q = query.surface;
    float3 axes = query.axes;
    float3 v = query.view;
    float3 l = query.light;
    float3 n = normalize(q/axes);
    float3 dv = -v/axes;
    float3 dl = l/axes;
    float chord = max(0.0, -2.0*dot(q, dv)/dot(dv, dv));
    float probability = 1.0 - exp(-1.55 * chord);
    float reach = chord / (1.0 + chord);
    float3 distances = float3(0.10*reach, 0.65*reach, min(1.65*reach, 0.94*chord));
    float3 exits = float3(L2Exit(q + distances.x*dv, dl), L2Exit(q + distances.y*dv, dl),
                          L2Exit(q + distances.z*dv, dl));
    float4 x0 = float4(2.0*dot(n,v)-1.0, dot(n,l), dot(v,l), chord-1.0);
    float4 x1 = float4((axes.x+axes.y+axes.z)/3.0-1.0, dot(q,dl), dot(dv,dl), dot(q/axes,q/axes)-1.0);
    float4 x2 = float4(dot(dv,dv)-1.0, dot(dl,dl)-1.0, probability, rcp(1.0625+0.5*x0.z));
    float4 x3 = float4(exp(-2.0*exits), exits.y-0.5);
    #if defined(_SMALL_ON)
        float3 root = L2SmallNetwork(x0, x1, x2, x3);
    #else
        float3 root = L2Network(x0, x1, x2, x3);
    #endif
    return root * root * probability;
}
#endif
