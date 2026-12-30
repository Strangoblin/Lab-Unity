#ifndef NEURAL_THIN_LAYER_INCLUDED
#define NEURAL_THIN_LAYER_INCLUDED

#include "L0Weights.hlsl"

// ════════════════════════════════════════════════════════════
//  Unit light response, including the projected area of the thin sheet.
// ════════════════════════════════════════════════════════════
struct NeuralMaterialInput
{
    float NdotL;
    float NdotV;
    float LdotV;
    float opticalDepth;
    float pigment;
};

float3 NeuralMaterial_Evaluate(NeuralMaterialInput s)
{
    float mu = s.NdotL;
    float4 x = float4(0.5 * (mu + sign(mu)), 2.0 * s.NdotV - 1.0,
                      s.LdotV, s.opticalDepth - 1.0);
    return abs(mu) * L0Network(x, 2.0 * s.pigment - 1.0);
}

// ════════════════════════════════════════════════════════════
//  L0 analytic control. Keep synchronized with Offline~/l0.py.
// ════════════════════════════════════════════════════════════
float3 L0Reference(NeuralMaterialInput s)
{
    float3 k = 0.55 + s.pigment * float3(1.15, 0.25, 1.65);
    float3 r = (1.0 - exp(-1.6 * s.opticalDepth))
             * (0.58 - s.pigment * float3(0.34, 0.06, 0.43));
    float3 t = exp(-s.opticalDepth * k * (1.3 - 0.3 * abs(s.NdotL)));
    t *= (0.84 - 0.16 * s.LdotV) * (0.87 + 0.13 * s.NdotV);
    return max(s.NdotL, 0.0) * r + max(-s.NdotL, 0.0) * t;
}
#endif
