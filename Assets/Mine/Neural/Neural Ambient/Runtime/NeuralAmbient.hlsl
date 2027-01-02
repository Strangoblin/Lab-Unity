#ifndef NEURAL_AMBIENT_INCLUDED
#define NEURAL_AMBIENT_INCLUDED

#include "A1AmbientWeights.hlsl"
#include "A1SpatialWeights.hlsl"

// ════════════════════════════════════════════════════════════
//  Neural Ambient — Unified Cross-Material Environment Contract
//  Decoupled from Opaque (L6) and Transparent (T3) BSDF internals.
//  Combines:
//    1) Zero-texture Far-Field Base (L1 sky dipole + 1 dominant sun/sky portal)
//    2) Lightweight SSGI + Spatial Neural Ambient Field (12->24->24->12 SiLU, 2.42 KiB)
//    3) Analytic SG Lobe & Diffuse/Compressed-Diffuse Convolvers
// ════════════════════════════════════════════════════════════

// Global far-field sky & room bounds constants (matching A0/A1 scene; overrideable via material/globals).
static const float3 kAmbientSkyL0      = float3(0.38, 0.46, 0.62);
static const float3 kAmbientSkyL1Dir   = float3(0.25087962, 0.92323699, -0.29102036); // normalize(0.25, 0.92, -0.29)
static const float3 kAmbientSkyL1Col   = float3(0.14, 0.18, 0.28);
static const float3 kAmbientSunDir     = float3(0.72028816, 0.58023213, -0.38015209); // normalize(0.72, 0.58, -0.38)
static const float3 kAmbientSunRad     = float3(4.8, 4.1, 3.1);
static const float  kAmbientSunK       = 28.0;
static const float3 kAmbientBoundsMid  = float3(0.0, 1.25, 0.0);
static const float3 kAmbientBoundsHalf = float3(2.0, 1.25, 2.0);

struct AmbientQuery
{
    float3 positionWS;
    float3 normalWS;
    float  ssgiAO;       // [0, 1] local sky visibility from previous-frame SSGI / SSVGI
    float3 ssgiDiffuse;  // RGB scalar diffuse GI from previous-frame SSGI / SSVGI
    float  ssgiConf;     // [0, 1] SSGI hit / VGI confidence (0 = disoccluded / off-screen)
};

struct AmbientFieldSample
{
    float3 nearIso;      // Near-field isotropic local bounce radiance (RGB >= 0)
    float  visBias;      // Directional sky visibility logit bias [-6, 6]
    float3 skyOpenVec;   // Directional sky-opening vector (direction = portal, magnitude = sharpness)
    float3 domDirWS;     // Dominant near-field bounce direction (unit WS)
    float  domSharpness; // Dominant lobe concentration [0, 1]
    float3 domColor;     // Dominant directional bounce radiance (RGB >= 0)
    float  dynTrust;     // Learned confidence gate for online SSGI dynamic color deltas
};

float3 NeuralAmbient_Softplus3(float3 x)
{
    // Exact beta=2.0 softplus: log(1 + exp(2x)) / 2, numerically stable for large x
    float3 ax = 2.0 * x;
    return (max(ax, 0.0) + log(1.0 + exp(-abs(ax)))) * 0.5;
}

float NeuralAmbient_Sigmoid(float x)
{
    return 1.0 / (1.0 + exp(-x));
}

// ════════════════════════════════════════════════════════════
//  Far-Field Sky + Dominant Sun Portal (0 texture lookups!)
// ════════════════════════════════════════════════════════════
float3 NeuralAmbient_EvalFarSky(float3 dirWS, float roughness)
{
    float r = clamp(roughness, 0.04, 1.0);
    float r2 = r * r;
    float l1Att = 1.0 - 0.5 * r2;
    float dotL1 = dot(dirWS, kAmbientSkyL1Dir);
    float3 sky = max(kAmbientSkyL0 + kAmbientSkyL1Col * (dotL1 * l1Att), 0.02);

    float kQ = r >= 0.99 ? 2.13 : 24.0 / (1.0 + 48.0 * r2);
    float kEff = (kAmbientSunK * kQ) / (kAmbientSunK + kQ);
    float dotSun = dot(dirWS, kAmbientSunDir);
    float3 sun = kAmbientSunRad * (kEff / kAmbientSunK) * exp(kEff * (dotSun - 1.0));
    return sky + sun;
}

// ════════════════════════════════════════════════════════════
//  Tier 1 (A0): Pure Analytic SSGI + Far-Field Fusion (0 B network)
// ════════════════════════════════════════════════════════════
float3 NeuralAmbient_EvalAnalyticA0(AmbientQuery q, float3 dirWS, float roughness)
{
    float3 farSky = NeuralAmbient_EvalFarSky(dirWS, roughness);
    float effVis = lerp(1.0, saturate(q.ssgiAO), saturate(q.ssgiConf));
    float3 nearEst = clamp(max(q.ssgiDiffuse, 0.0) / (1.0 - effVis + 0.15), 0.0, 4.0);
    return effVis * farSky
         + (1.0 - effVis) * saturate(q.ssgiConf) * nearEst
         + (1.0 - effVis) * (1.0 - saturate(q.ssgiConf)) * (kAmbientSkyL0 * 0.45);
}

// ════════════════════════════════════════════════════════════
//  Tier 2 (A1-Spatial): Pure Spatial Field f(posWS) (4->24->24->12)
// ════════════════════════════════════════════════════════════
AmbientFieldSample NeuralAmbient_EvalSpatial(float3 positionWS)
{
    float3 pn = clamp((positionWS - kAmbientBoundsMid) / kAmbientBoundsHalf, -1.5, 1.5);
    float4 p0, p1, p2, p3;
    A1SpatialNetwork(float4(pn, 0.0), p0, p1, p2, p3);

    AmbientFieldSample s;
    s.nearIso = NeuralAmbient_Softplus3(p0.xyz);
    s.visBias = clamp(p0.w, -6.0, 6.0);
    s.domDirWS = normalize(p1.xyz + float3(0.0, 1e-5, 0.0));
    s.domSharpness = NeuralAmbient_Sigmoid(p1.w);
    s.domColor = NeuralAmbient_Softplus3(p2.xyz);
    s.dynTrust = NeuralAmbient_Sigmoid(p2.w);
    s.skyOpenVec = clamp(p3.xyz, -8.0, 8.0);
    return s;
}

// ════════════════════════════════════════════════════════════
//  Tier 3 (A1-Hybrid, Primary): SSGI + Spatial Neural Ambient Field
//  12->24->24->16 SiLU MLP (2.62 KiB FP16) + directional sky visibility + dynamic residual
// ════════════════════════════════════════════════════════════
AmbientFieldSample NeuralAmbient_EvalHybrid(AmbientQuery q)
{
    float3 pn = clamp((q.positionWS - kAmbientBoundsMid) / kAmbientBoundsHalf, -1.5, 1.5);
    float ao = saturate(q.ssgiAO);
    float conf = saturate(q.ssgiConf);
    float3 diff = max(q.ssgiDiffuse, 0.0);
    float3 diffLog = log(1.0 + diff);

    float4 x0 = float4(pn, 2.0 * ao - 1.0);
    float4 x1 = float4(q.normalWS, 2.0 * conf - 1.0);
    float4 x2 = float4(diffLog, conf * (1.0 - ao));

    float4 p0, p1, p2, p3;
    A1HybridNetwork(x0, x1, x2, p0, p1, p2, p3);

    AmbientFieldSample s;
    s.nearIso = NeuralAmbient_Softplus3(p0.xyz);
    s.visBias = clamp(p0.w, -6.0, 6.0);
    s.domDirWS = normalize(p1.xyz + float3(0.0, 1e-5, 0.0));
    s.domSharpness = NeuralAmbient_Sigmoid(p1.w);
    s.domColor = NeuralAmbient_Softplus3(p2.xyz);
    s.dynTrust = NeuralAmbient_Sigmoid(p2.w);
    s.skyOpenVec = clamp(p3.xyz, -8.0, 8.0);

    // Confidence-gated dynamic color-bounce residual (tracks unseen runtime emissives)
    float visMean = NeuralAmbient_Sigmoid(s.visBias);
    float3 predBounce = (1.0 - visMean) * (s.nearIso + 0.35 * s.domColor);
    float3 excess = clamp(diff - predBounce, -1.0, 4.0);
    float gate = conf * s.dynTrust;
    s.nearIso = max(0.0, s.nearIso + gate * excess / (1.0 - visMean + 0.20));
    float aoC = clamp(ao, 0.03, 0.97);
    float aoLogit = log(aoC / (1.0 - aoC));
    s.visBias = clamp(lerp(s.visBias, aoLogit, 0.25 * gate), -6.0, 6.0);
    return s;
}

// ════════════════════════════════════════════════════════════
//  Universal Cross-Material Evaluators (Opaque L6 & Transparent T3)
// ════════════════════════════════════════════════════════════
float3 NeuralAmbient_SampleLobe(AmbientFieldSample s, float3 dirWS, float roughness)
{
    float r = clamp(roughness, 0.04, 1.0);
    float r2 = r * r;
    float kQ = r >= 0.99 ? 2.13 : 24.0 / (1.0 + 48.0 * r2);

    float3 farSky = NeuralAmbient_EvalFarSky(dirWS, r);

    float kDom = 1.5 + 14.0 * s.domSharpness * s.domSharpness;
    float kEff = (kDom * kQ) / (kDom + kQ);
    float dotDom = dot(dirWS, s.domDirWS);
    float3 nearLobe = s.nearIso + s.domColor * (kEff / kDom) * exp(kEff * (dotDom - 1.0));

    float openAtt = 1.0 / (1.0 + 2.5 * r2);
    float vis = NeuralAmbient_Sigmoid(s.visBias + dot(dirWS, s.skyOpenVec) * openAtt);
    return vis * farSky + (1.0 - vis) * nearLobe;
}

// Diffuse / Stylized-Compressed Diffuse Irradiance (for Opaque Body & Transparent Internal)
float3 NeuralAmbient_SampleDiffuse(AmbientFieldSample s, float3 bodyAxisWS, float compressionSharpness)
{
    // Higher PBRToon compression narrows the effective diffuse integration lobe around bodyAxisWS
    float effRough = lerp(1.0, 0.42, saturate(compressionSharpness));
    return NeuralAmbient_SampleLobe(s, bodyAxisWS, effRough);
}

// Shared Anisotropic Reflection Helper (lets BOTH Opaque Brushed and Transparent Aniso Crystal query bent lobes!)
float3 NeuralAmbient_SampleAnisoReflection(AmbientFieldSample s, float3 vWS, float3 nWS, float3 tWS, float3 bWS,
                                           float roughX, float roughY)
{
    float3 result = 0.0;
    float rMean = sqrt(max(roughX * roughY, 0.0016));
    float anisoDiff = abs(roughX - roughY);
    if (anisoDiff < 0.04)
    {
        float3 refl = reflect(-vWS, nWS);
        // Grazing roughness shift toward normal (energy-preserving bent reflection)
        float3 bent = normalize(lerp(refl, nWS, saturate(rMean * rMean * 0.45)));
        result = NeuralAmbient_SampleLobe(s, bent, rMean);
    }
    else
    {
        // Anisotropic 2-tap tangent-spread query along the rougher microsurface axis
        float3 spreadAxis = roughX > roughY ? tWS : bWS;
        float spread = clamp(anisoDiff * 0.55, 0.0, 0.42);
        float3 n1 = normalize(nWS + spread * spreadAxis);
        float3 n2 = normalize(nWS - spread * spreadAxis);
        float3 r1 = normalize(lerp(reflect(-vWS, n1), n1, saturate(rMean * rMean * 0.35)));
        float3 r2 = normalize(lerp(reflect(-vWS, n2), n2, saturate(rMean * rMean * 0.35)));
        float tapRough = min(roughX, roughY) * 0.65 + rMean * 0.35;
        result = 0.5 * (NeuralAmbient_SampleLobe(s, r1, tapRough) + NeuralAmbient_SampleLobe(s, r2, tapRough));
    }
    return result;
}

#endif // NEURAL_AMBIENT_INCLUDED
