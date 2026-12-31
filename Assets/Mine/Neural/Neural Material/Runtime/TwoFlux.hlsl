#ifndef NEURAL_TWO_FLUX_INCLUDED
#define NEURAL_TWO_FLUX_INCLUDED

// ════════════════════════════════════════════════════════════
//  Two-flux slab and symmetric layer addition. K and S are positive.
// ════════════════════════════════════════════════════════════
struct LayerFlux
{
    float3 R;
    float3 T;
};

LayerFlux LayerSlab(float3 k, float scatter, float thickness)
{
    float3 gamma = sqrt(k * (k + 2.0 * scatter));
    float3 e = exp(-gamma * thickness);
    float3 a = 1.0 - e * e;
    float3 inv = rcp((k + scatter) * a + gamma * (1.0 + e * e));
    LayerFlux layer;
    layer.R = scatter * a * inv;
    layer.T = 2.0 * gamma * e * inv;
    return layer;
}

LayerFlux LayerPrepend(LayerFlux top, LayerFlux lower)
{
    float3 bounce = rcp(1.0 - top.R * lower.R);
    LayerFlux combined;
    combined.R = top.R + top.T * top.T * lower.R * bounce;
    combined.T = top.T * lower.T * bounce;
    return combined;
}

#endif
