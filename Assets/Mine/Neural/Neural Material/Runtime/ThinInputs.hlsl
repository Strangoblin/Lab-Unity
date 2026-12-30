#ifndef NEURAL_THIN_INPUTS_INCLUDED
#define NEURAL_THIN_INPUTS_INCLUDED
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

float4 ThinEncode(NeuralMaterialInput s)
{
    return float4(0.5 * (s.NdotL + sign(s.NdotL)), 2.0 * s.NdotV - 1.0,
                      s.LdotV, s.opticalDepth - 1.0);
}
#endif
