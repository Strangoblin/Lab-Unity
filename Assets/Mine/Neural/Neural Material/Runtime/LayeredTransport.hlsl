#ifndef NEURAL_LAYERED_TRANSPORT_INCLUDED
#define NEURAL_LAYERED_TRANSPORT_INCLUDED

#include "ThinInputs.hlsl"
#include "L1Weights.hlsl"

TEXTURE2D(_Transport);
SAMPLER(sampler_Transport);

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

float LayerDepth(NeuralMaterialInput s)
{
    return s.opticalDepth * (1.0 + 0.25 * (2.0 - abs(s.NdotL) - s.NdotV));
}

float LayerGain(NeuralMaterialInput s)
{
    float i = 1.0 - abs(s.NdotL);
    float v = 1.0 - s.NdotV;
    return (1.0 - 0.18 * i * i) * (1.0 - 0.18 * v * v) * (0.9 - 0.1 * s.LdotV);
}

// ════════════════════════════════════════════════════════════
//  Analytic, bilinear transport atlas and end-to-end MLP.
// ════════════════════════════════════════════════════════════
float3 L1Reference(NeuralMaterialInput s)
{
    float d = LayerDepth(s);
    LayerFlux skin = LayerSlab(float3(0.09, 0.07, 0.12), 0.74, 0.12 * d);
    LayerFlux core = LayerSlab(0.065 + s.pigment * float3(1.32, 0.24, 1.86), 1.25, 0.76 * d);
    LayerFlux sheet = LayerPrepend(skin, LayerPrepend(core, skin));
    return LayerGain(s) * (max(s.NdotL, 0.0) * sheet.R + max(-s.NdotL, 0.0) * sheet.T);
}

float3 L1Lookup(NeuralMaterialInput s)
{
    float row = 5.0 * s.pigment + (s.NdotL < 0.0 ? 6.0 : 0.0);
    float2 uv = (float2(sqrt(LayerDepth(s) / 3.0) * 7.0, row) + 0.5) / float2(8.0, 12.0);
    return abs(s.NdotL) * LayerGain(s) * SAMPLE_TEXTURE2D_LOD(_Transport, sampler_Transport, uv, 0).rgb;
}

float3 L1Evaluate(NeuralMaterialInput s)
{
    return abs(s.NdotL) * L1Network(ThinEncode(s), 2.0 * s.pigment - 1.0);
}
#endif
