#ifndef NEURAL_TRANSPARENT_THINFILM_SPECTRAL_INCLUDED
#define NEURAL_TRANSPARENT_THINFILM_SPECTRAL_INCLUDED

#include "T10Weights.hlsl"

// ════════════════════════════════════════════════════════════
//  ThinFilmParams — 单层薄膜干涉介质的物理输入契约
// ════════════════════════════════════════════════════════════
struct ThinFilmParams
{
    float cosI;             // [0.02, 1.0] 空气侧入射余弦
    float thicknessNm;      // [0, 2000] 膜厚 (nm)
    float filmIOR;          // [1.2, 2.2] 薄膜折射率 n1
    float substrateIOR;     // [1.0, 2.0] 基底折射率 n2
    float coherenceSigmaNm; // [0, 150] 亚像素膜厚方差 (nm)
    float absorptionK;      // [0, 0.0012] 薄膜单程吸收系数 (nm^-1)
};

// ════════════════════════════════════════════════════════════
//  ThinFilm_EvaluateNeural — 显式非相干基线 + OPD 相位编码神经残差
//
//  输出：R (反射率线性 RGB), T (互补透射率线性 RGB)，满足 R + T <= 1
// ════════════════════════════════════════════════════════════
void ThinFilm_EvaluateNeural(ThinFilmParams p, out float3 outR, out float3 outT)
{
    float cosI = clamp(p.cosI, 0.02, 1.0);
    float dNm = max(p.thicknessNm, 0.0);
    float n1 = max(p.filmIOR, 1.0);
    float n2 = max(p.substrateIOR, 1.0);
    float sigmaNm = max(p.coherenceSigmaNm, 0.0);
    float absK = max(p.absorptionK, 0.0);

    float sinI2 = max(1.0 - cosI * cosI, 0.0);
    float cosT = sqrt(max(1.0 - sinI2 / (n1 * n1), 1e-6));
    float cos2 = sqrt(max(1.0 - sinI2 / (n2 * n2), 1e-6));

    float r01s = (cosI - n1 * cosT) / (cosI + n1 * cosT);
    float r01p = (n1 * cosI - cosT) / (n1 * cosI + cosT);
    float r12s = (n1 * cosT - n2 * cos2) / (n1 * cosT + n2 * cos2);
    float r12p = (n2 * cosT - n1 * cos2) / (n2 * cosT + n1 * cos2);

    float aPass = exp(-absK * dNm / cosT);
    float a2 = aPass * aPass;

    float R01s = r01s * r01s;
    float R12s = r12s * r12s;
    float R01p = r01p * r01p;
    float R12p = r12p * r12p;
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
    float qMag = 0.5 * (abs(qs) + abs(qp));

    float sigEff = min(sigmaNm, 0.45 * dNm);
    float opdUm = 2.0 * n1 * (dNm * 1e-3) * cosT;
    float sigOpdUm = 2.0 * n1 * (sigEff * 1e-3) * cosT;

    const float3 invLams = float3(1.0 / 0.610, 1.0 / 0.545, 1.0 / 0.460);
    float3 spi = 3.14159265359 * sigOpdUm * invLams;
    float3 env = exp(-2.0 * spi * spi - float3(0.14, 0.16, 0.24) * (opdUm * opdUm));
    float3 env2 = env * env;
    float3 ph = 6.28318530718 * opdUm * invLams;
    float3 cPh = cos(ph);
    float3 sPh = sin(ph);
    float3 c2Ph = cos(2.0 * ph);

    float4 x0 = float4(c1 * env.x * cPh.x, c1 * env.y * cPh.y, c1 * env.z * cPh.z, c1 * env.y * sPh.y);
    float4 x1 = float4(c1 * env.x * sPh.x, c1 * env.z * sPh.z, c2 * env2.x * c2Ph.x, c2 * env2.y * c2Ph.y);
    float4 x2 = float4(c2 * env2.z * c2Ph.z, d1 * env.x * cPh.x, d1 * env.y * cPh.y, d1 * env.z * cPh.z);
    float4 x3 = float4(qMag, opdUm / (1.0 + opdUm), sigOpdUm / (0.2 + sigOpdUm), aPass);

    float3 deltaR, deltaT;
    T10DeltaNetwork(x0, x1, x2, x3, deltaR, deltaT);

    float3 r = saturate(rBase + deltaR);
    float3 t = saturate(tBase + deltaT);
    float3 tot = max(r + t, 1.0);
    outR = r / tot;
    outT = t / tot;
}

// ════════════════════════════════════════════════════════════
//  ThinFilm_EvaluateIncoherent — 纯几何光学非相干基线（零干涉极限）
// ════════════════════════════════════════════════════════════
void ThinFilm_EvaluateIncoherent(ThinFilmParams p, out float3 outR, out float3 outT)
{
    float cosI = clamp(p.cosI, 0.02, 1.0);
    float dNm = max(p.thicknessNm, 0.0);
    float n1 = max(p.filmIOR, 1.0);
    float n2 = max(p.substrateIOR, 1.0);
    float absK = max(p.absorptionK, 0.0);

    float sinI2 = max(1.0 - cosI * cosI, 0.0);
    float cosT = sqrt(max(1.0 - sinI2 / (n1 * n1), 1e-6));
    float cos2 = sqrt(max(1.0 - sinI2 / (n2 * n2), 1e-6));

    float r01s = (cosI - n1 * cosT) / (cosI + n1 * cosT);
    float r01p = (n1 * cosI - cosT) / (n1 * cosI + cosT);
    float r12s = (n1 * cosT - n2 * cos2) / (n1 * cosT + n2 * cos2);
    float r12p = (n2 * cosT - n1 * cos2) / (n2 * cosT + n1 * cos2);

    float aPass = exp(-absK * dNm / cosT);
    float a2 = aPass * aPass;
    float R01s = r01s * r01s, R12s = r12s * r12s;
    float R01p = r01p * r01p, R12p = r12p * r12p;
    float dens = max(1.0 - R01s * R12s * a2, 1e-6);
    float denp = max(1.0 - R01p * R12p * a2, 1e-6);

    float rBase = 0.5 * (R01s + (1.0 - R01s) * (1.0 - R01s) * R12s * a2 / dens
                       + R01p + (1.0 - R01p) * (1.0 - R01p) * R12p * a2 / denp);
    float tBase = 0.5 * ((1.0 - R01s) * (1.0 - R12s) * aPass / dens
                       + (1.0 - R01p) * (1.0 - R12p) * aPass / denp);
    outR = rBase.xxx;
    outT = tBase.xxx;
}

// ════════════════════════════════════════════════════════════
//  ThinFilm_Evaluate3Wav — 三波长 Airy 对照基线 (630/532/465 nm)
// ════════════════════════════════════════════════════════════
void ThinFilm_Evaluate3Wav(ThinFilmParams p, out float3 outR, out float3 outT)
{
    float cosI = clamp(p.cosI, 0.02, 1.0);
    float dNm = max(p.thicknessNm, 0.0);
    float n1 = max(p.filmIOR, 1.0);
    float n2 = max(p.substrateIOR, 1.0);
    float absK = max(p.absorptionK, 0.0);

    float sinI2 = max(1.0 - cosI * cosI, 0.0);
    float cosT = sqrt(max(1.0 - sinI2 / (n1 * n1), 1e-6));
    float cos2 = sqrt(max(1.0 - sinI2 / (n2 * n2), 1e-6));

    float r01s = (cosI - n1 * cosT) / (cosI + n1 * cosT);
    float r01p = (n1 * cosI - cosT) / (n1 * cosI + cosT);
    float r12s = (n1 * cosT - n2 * cos2) / (n1 * cosT + n2 * cos2);
    float r12p = (n2 * cosT - n1 * cos2) / (n2 * cosT + n1 * cos2);
    float t01s = (2.0 * cosI) / (cosI + n1 * cosT);
    float t01p = (2.0 * cosI) / (n1 * cosI + cosT);
    float t12s = (2.0 * n1 * cosT) / (n1 * cosT + n2 * cos2);
    float t12p = (2.0 * n1 * cosT) / (n2 * cosT + n1 * cos2);

    float tFactor = (n2 * cos2) / max(cosI, 1e-6);
    float aPass = exp(-absK * dNm / cosT);
    float3 twoBeta = (12.5663706144 * n1 * dNm * cosT) / float3(630.0, 532.0, 465.0);
    float3 c2b = cos(twoBeta);
    float3 s2b = sin(twoBeta);

    float r12sa = r12s * aPass;
    float3 denS = max((1.0 + r01s * r12sa * c2b) * (1.0 + r01s * r12sa * c2b)
                    + (r01s * r12sa * s2b) * (r01s * r12sa * s2b), 1e-8);
    float3 Rs = ((r01s + r12sa * c2b) * (r01s + r12sa * c2b) + (r12sa * s2b) * (r12sa * s2b)) / denS;
    float3 Ts = (tFactor * (t01s * t12s) * (t01s * t12s) * aPass) / denS;

    float r12pa = r12p * aPass;
    float3 denP = max((1.0 + r01p * r12pa * c2b) * (1.0 + r01p * r12pa * c2b)
                    + (r01p * r12pa * s2b) * (r01p * r12pa * s2b), 1e-8);
    float3 Rp = ((r01p + r12pa * c2b) * (r01p + r12pa * c2b) + (r12pa * s2b) * (r12pa * s2b)) / denP;
    float3 Tp = (tFactor * (t01p * t12p) * (t01p * t12p) * aPass) / denP;

    outR = saturate(0.5 * (Rs + Rp));
    outT = saturate(0.5 * (Ts + Tp));
}

#endif // NEURAL_TRANSPARENT_THINFILM_SPECTRAL_INCLUDED
