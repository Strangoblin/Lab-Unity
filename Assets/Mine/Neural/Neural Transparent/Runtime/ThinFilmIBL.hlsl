#ifndef NEURAL_TRANSPARENT_THINFILM_IBL_INCLUDED
#define NEURAL_TRANSPARENT_THINFILM_IBL_INCLUDED

#include "ThinFilmSpectral.hlsl"
#include "T12Weights.hlsl"

// ════════════════════════════════════════════════════════════
//  ThinFilm_EvaluateNeuralIBL — 7D 全光谱粗糙薄膜环境光方向反射率与透射率
//
//  输入：ThinFilmParams + 感知粗糙度 [0.04, 0.90]
//  输出：含 GGX 微表面粗糙退相干与多跳腔体能量补偿的 (envR, envT)，满足 envR + envT <= 1
// ════════════════════════════════════════════════════════════
void ThinFilm_EvaluateNeuralIBL(ThinFilmParams p, float roughness, out float3 envR, out float3 envT)
{
    float cosV = clamp(p.cosI, 0.04, 1.0);
    float rough = clamp(roughness, 0.04, 0.90);
    float dNm = max(p.thicknessNm, 0.0);
    float n1 = max(p.filmIOR, 1.0);
    float n2 = max(p.substrateIOR, 1.0);
    float sigmaNm = max(p.coherenceSigmaNm, 0.0);
    float absK = max(p.absorptionK, 0.0);

    float rPow = rough * sqrt(rough);
    float lift = (0.58 * rPow) / (0.35 + cosV + 0.58 * rPow);
    float cosEff = clamp(cosV + (1.0 - cosV) * lift, 0.04, 1.0);

    float sinE2 = max(1.0 - cosEff * cosEff, 0.0);
    float cosT = sqrt(max(1.0 - sinE2 / (n1 * n1), 1e-6));
    float cos2 = sqrt(max(1.0 - sinE2 / (n2 * n2), 1e-6));

    float r01s = (cosEff - n1 * cosT) / (cosEff + n1 * cosT);
    float r01p = (n1 * cosEff - cosT) / (n1 * cosEff + cosT);
    float r12s = (n1 * cosT - n2 * cos2) / (n1 * cosT + n2 * cos2);
    float r12p = (n2 * cosT - n1 * cos2) / (n2 * cosT + n1 * cos2);

    float aPass = exp(-absK * dNm / cosT);
    float a2 = aPass * aPass;
    float R01s = r01s * r01s, R12s = r12s * r12s;
    float R01p = r01p * r01p, R12p = r12p * r12p;
    float dens = max(1.0 - R01s * R12s * a2, 1e-6);
    float denp = max(1.0 - R01p * R12p * a2, 1e-6);

    float RsBase = R01s + (1.0 - R01s) * (1.0 - R01s) * R12s * a2 / dens;
    float RpBase = R01p + (1.0 - R01p) * (1.0 - R01p) * R12p * a2 / denp;
    float TsBase = (1.0 - R01s) * (1.0 - R12s) * aPass / dens;
    float TpBase = (1.0 - R01p) * (1.0 - R12p) * aPass / denp;
    float rBase = 0.5 * (RsBase + RpBase);
    float tBase = 0.5 * (TsBase + TpBase);

    float qs = r01s * r12s * aPass;
    float qp = r01p * r12p * aPass;
    float c0s = (1.0 - R01s) * (1.0 - R12s * a2) / dens;
    float c0p = (1.0 - R01p) * (1.0 - R12p * a2) / denp;
    float c1 = 0.5 * (c0s * qs + c0p * qp);
    float d1 = 0.5 * (TsBase * (-qs) + TpBase * (-qp));
    float c2 = 0.5 * (c0s * (-(qs * qs)) + c0p * (-(qp * qp)));

    float sigEff = min(sigmaNm, 0.45 * dNm);
    float opdUm = 2.0 * n1 * (dNm * 1e-3) * cosT;
    float sigFilmUm = 2.0 * n1 * (sigEff * 1e-3) * cosT;
    float dMu = 0.30 * (rough * rough) * (1.0 - 0.35 * cosV);
    float dCosT = (cosEff * dMu) / (n1 * n1 * cosT);
    float sigRoughUm = 2.0 * n1 * (dNm * 1e-3) * dCosT;
    float sigTotUm = sqrt(sigFilmUm * sigFilmUm + sigRoughUm * sigRoughUm + 1e-10);

    const float3 invLams = float3(1.0 / 0.610, 1.0 / 0.545, 1.0 / 0.460);
    float3 spi = 3.14159265359 * sigTotUm * invLams;
    float3 env = exp(-2.0 * spi * spi - float3(0.14, 0.16, 0.24) * (opdUm * opdUm));
    float env2g = env.y * env.y;
    float3 ph = 6.28318530718 * opdUm * invLams;
    float3 cPh = cos(ph);
    float3 sPh = sin(ph);

    float4 x0 = float4(c1 * env.x * cPh.x, c1 * env.y * cPh.y, c1 * env.z * cPh.z, c1 * env.y * sPh.y);
    float4 x1 = float4(c1 * env.x * sPh.x, c1 * env.z * sPh.z, c2 * env2g * cos(2.0 * ph.y), d1 * env.x * cPh.x);
    float4 x2 = float4(d1 * env.y * cPh.y, d1 * env.z * cPh.z, rough, cosV);
    float4 x3 = float4(opdUm / (1.0 + opdUm), sigTotUm / (0.2 + sigTotUm), rBase, aPass);

    float3 deltaR, deltaT;
    T12IBLDeltaNetwork(x0, x1, x2, x3, deltaR, deltaT);

    float3 r = saturate(rBase + deltaR);
    float3 t = saturate(tBase + deltaT);
    float3 tot = max(r + t, 1.0);
    envR = r / tot;
    envT = t / tot;
}

#endif // NEURAL_TRANSPARENT_THINFILM_IBL_INCLUDED
