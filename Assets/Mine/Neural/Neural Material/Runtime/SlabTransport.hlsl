#ifndef NEURAL_SLAB_TRANSPORT_INCLUDED
#define NEURAL_SLAB_TRANSPORT_INCLUDED
#include "L3Weights.hlsl"

// ════════════════════════════════════════════════════════════
//  SlabStyleCosine — PBRToon normal compression along the incident direction.
// ════════════════════════════════════════════════════════════
float SlabStyleCosine(float mu, float front, float back)
{
    float k = 1.0 - clamp(mu >= 0.0 ? front : back, 0.0, 0.98);
    return mu * rsqrt(mu*mu + k*k*saturate(1.0-mu*mu));
}

// ════════════════════════════════════════════════════════════
//  SlabChannel — reuse one two-output network for every wavelength.
// ════════════════════════════════════════════════════════════
float SlabChannel(float3 common, float albedo, bool transmission)
{
    float2 rt = L3Network(float4(common, 1.0-2.0*sqrt(1.0-albedo)));
    float root = transmission ? rt.y : rt.x;
    return albedo * root * root;
}

// ════════════════════════════════════════════════════════════
//  SlabBody — unit Lambert response, projected area already included.
// ════════════════════════════════════════════════════════════
float3 SlabBody(float mu, float nv, float opticalDepth, float3 albedo)
{
    float u = clamp(abs(mu), 0.06, 1.0);
    float v = clamp(nv, 0.06, 1.0);
    float tau = clamp(opticalDepth, 0.125, 4.0);
    albedo = clamp(albedo, 0.0, 0.98);
    float3 common = float3(0.25*log2(tau*(rcp(u)+rcp(v)))-0.6,
                           sqrt(u+v)-1.0, 0.4*log2(tau)+0.2);
    float3 response = float3(SlabChannel(common, albedo.r, mu < 0.0),
                             SlabChannel(common, albedo.g, mu < 0.0),
                             SlabChannel(common, albedo.b, mu < 0.0));
    return response * (2.0*saturate(abs(mu))/(u+v));
}
#endif
