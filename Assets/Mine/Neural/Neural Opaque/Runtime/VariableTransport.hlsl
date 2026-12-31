#ifndef NEURAL_VARIABLE_TRANSPORT_INCLUDED
#define NEURAL_VARIABLE_TRANSPORT_INCLUDED
#include "TwoFlux.hlsl"
#include "L15Weights.hlsl"

TEXTURE2D(_Transport);
SAMPLER(sampler_Transport);

// ════════════════════════════════════════════════════════════
//  A single RG table represents two-flux core coefficients for one wavelength.
// ════════════════════════════════════════════════════════════
float2 CoreFluxLookup(float kd, float sd)
{
    float2 uv = log2(1.0 + float2(kd, sd)) / log2(float2(12.0, 11.0));
    return SAMPLE_TEXTURE2D_LOD(_Transport, sampler_Transport, (uv * 15.0 + 0.5) / 16.0, 0).rg;
}

LayerFlux VariableFlux(NeuralMaterialInput s, bool reverse)
{
    float2 cosines = float2(s.NdotL, s.NdotV);
    float2 paths = rsqrt(1.0 - (1.0 - cosines * cosines) / (_Ior * _Ior));
    float path = 0.5 * (paths.x + paths.y);
    float2 skins = float2(_FrontSkin, _BackSkin) * path;
    if (reverse) skins = skins.yx;
    if (s.NdotL < 0.0 && skins.x > skins.y) skins = skins.yx;
    float a = _Absorption * s.opticalDepth * path;
    float p = a * s.pigment;
    float b = _Scattering * (1.0 - _Anisotropy) * s.opticalDepth * path;
    #if defined(_MODE_NEURAL)
        LayerFlux predicted;
        float4 features = float4(skins * 3.0 - 0.6, sqrt(a) - 1.0, sqrt(p) - 0.7);
        L15Network(features, sqrt(b) - 1.1, predicted.R, predicted.T);
        return predicted;
    #else
        float3 k = 0.065 * a + p * float3(1.32, 0.24, 1.86);
        LayerFlux core;
        #if defined(_MODE_LUT)
            float2 red = CoreFluxLookup(k.r, b);
            float2 green = CoreFluxLookup(k.g, b);
            float2 blue = CoreFluxLookup(k.b, b);
            core.R = float3(red.x, green.x, blue.x);
            core.T = float3(red.y, green.y, blue.y);
        #else
            core = LayerSlab(k, b, 1.0);
        #endif
        float3 skinK = float3(0.09, 0.07, 0.12);
        LayerFlux top = LayerSlab(skinK, 0.74, skins.x);
        LayerFlux bottom = LayerSlab(skinK, 0.74, skins.y);
        return LayerPrepend(top, LayerPrepend(core, bottom));
    #endif
}

// ════════════════════════════════════════════════════════════
//  Common boundary losses and direct dielectric GGX in unit Lambert convention.
// ════════════════════════════════════════════════════════════
float SheetFresnel(float c, float f0)
{
    float m = 1.0 - c;
    return f0 + (1.0 - f0) * m * m * m * m * m;
}

float3 VariableResponse(NeuralMaterialInput s, bool reverse)
{
    LayerFlux sheet = VariableFlux(s, reverse);
    float u = abs(s.NdotL);
    float v = s.NdotV;
    float f0 = (_Ior - 1.0) / (_Ior + 1.0);
    f0 *= f0;
    float gain = (1.0 - SheetFresnel(u, f0)) * (1.0 - SheetFresnel(v, f0))
               * (0.86 - 0.15 * _Anisotropy * s.LdotV);
    float3 body = gain * u * (s.NdotL >= 0.0 ? sheet.R : sheet.T);
    if (_BodyOnly > 0.5 || s.NdotL <= 0.0) return body;
    float vh = sqrt(max(1e-8, 0.5 * (1.0 + s.LdotV)));
    float nh = saturate((u + v) / (2.0 * vh));
    float a2 = _Roughness * _Roughness;
    a2 *= a2;
    float q = 1.0 + (a2 - 1.0) * nh * nh;
    float2 c = float2(u, v);
    float2 smith = c + sqrt(a2 + (1.0 - a2) * c * c);
    return body + u * a2 * SheetFresnel(vh, f0) / (q * q * smith.x * smith.y);
}
#endif
