#ifndef NEURAL_TRANSPARENT_T2_UNIFIED_INCLUDED
#define NEURAL_TRANSPARENT_T2_UNIFIED_INCLUDED

#include "T2Weights.hlsl"

// ════════════════════════════════════════════════════════════
//  UnifiedTransparentParams — 统一透明材质族的 12D 连续物性输入
// ════════════════════════════════════════════════════════════
struct UnifiedTransparentParams
{
    float  cosV;
    float  roughness;
    float  bulkIOR;
    float  dispersion;
    float  filmThicknessNm;
    float  filmIOR;
    float  filmSigmaNm;
    float3 bodyAbsorptionRGB;
    float  scatterTau;
    float  tirFactor;
};

// ════════════════════════════════════════════════════════════
//  UnifiedTransparentMoments — 单一共享解码器输出的 12 维显式透明瓣参数
// ════════════════════════════════════════════════════════════
struct UnifiedTransparentMoments
{
    float3 envR;          // 表面反射能量 RGB（含薄膜干涉与粗糙卷积）
    float  roughnessT;    // 背景透射有效模糊粗糙度 [0.04, 1.0]
    float3 envT;          // 背景/折射透射能量 RGB
    float  refractScale;  // Snell 折射偏移尺度 [0, 1]
    float3 envInt;        // 内部多跳 TIR 回光 + 体散射能量 RGB
    float  dispSpread;    // RGB 色散分离尺度 [0, 1]
};

// ════════════════════════════════════════════════════════════
//  UnifiedTransparent_EvaluateLive — 实时 20->32->32->12 物理条件共享解码器
// ════════════════════════════════════════════════════════════
UnifiedTransparentMoments UnifiedTransparent_EvaluateLive(UnifiedTransparentParams p)
{
    float cosV = clamp(p.cosV, 0.04, 1.0);
    float rough = clamp(p.roughness, 0.04, 0.90);
    float n2 = clamp(p.bulkIOR, 1.00, 2.42);
    float disp = clamp(p.dispersion, 0.0, 0.09);
    float dNm = max(p.filmThicknessNm, 0.0);
    float n1 = clamp(p.filmIOR, 1.00, 2.20);
    float sigmaNm = max(p.filmSigmaNm, 0.0);
    float3 absRgb = max(p.bodyAbsorptionRGB, 0.0);
    float scatter = max(p.scatterTau, 0.0);
    float tir = clamp(p.tirFactor, 0.0, 1.0);

    float rPow = rough * sqrt(rough);
    float lift = (0.58 * rPow) / (0.35 + cosV + 0.58 * rPow);
    float cosEff = clamp(cosV + (1.0 - cosV) * lift, 0.04, 1.0);

    float sinE2 = max(1.0 - cosEff * cosEff, 0.0);
    float cosT1 = sqrt(max(1.0 - sinE2 / (n1 * n1), 1e-6));
    float cosT2 = sqrt(max(1.0 - sinE2 / (n2 * n2), 1e-6));

    float r01s = (cosEff - n1 * cosT1) / (cosEff + n1 * cosT1);
    float r01p = (n1 * cosEff - cosT1) / (n1 * cosEff + cosT1);
    float r12s = (n1 * cosT1 - n2 * cosT2) / (n1 * cosT1 + n2 * cosT2);
    float r12p = (n2 * cosT1 - n1 * cosT2) / (n2 * cosT1 + n1 * cosT2);

    float r02s = (cosEff - n2 * cosT2) / (cosEff + n2 * cosT2);
    float r02p = (n2 * cosEff - cosT2) / (n2 * cosEff + cosT2);
    float rBare = 0.5 * (r02s * r02s + r02p * r02p);

    float R01s = r01s * r01s, R12s = r12s * r12s;
    float R01p = r01p * r01p, R12p = r12p * r12p;
    float dens = max(1.0 - R01s * R12s, 1e-6);
    float denp = max(1.0 - R01p * R12p, 1e-6);
    float rFilmIncoh = 0.5 * (R01s + (1.0 - R01s) * (1.0 - R01s) * R12s / dens
                            + R01p + (1.0 - R01p) * (1.0 - R01p) * R12p / denp);
    float filmGate = dNm / (dNm + 12.0);
    float rBase = rBare * (1.0 - filmGate) + rFilmIncoh * filmGate;

    float qs = r01s * r12s;
    float qp = r01p * r12p;
    float c0s = (1.0 - R01s) * (1.0 - R12s) / dens;
    float c0p = (1.0 - R01p) * (1.0 - R12p) / denp;
    float c1 = 0.5 * (c0s * qs + c0p * qp) * filmGate;
    float c2 = 0.5 * (c0s * (-(qs * qs)) + c0p * (-(qp * qp))) * filmGate;

    float sigEff = min(sigmaNm, 0.45 * dNm);
    float opdUm = 2.0 * n1 * (dNm * 1e-3) * cosT1;
    float sigFilmUm = 2.0 * n1 * (sigEff * 1e-3) * cosT1;
    float dMu = 0.30 * (rough * rough) * (1.0 - 0.35 * cosV);
    float dCosT = (cosEff * dMu) / (n1 * n1 * cosT1);
    float sigRoughUm = 2.0 * n1 * (dNm * 1e-3) * dCosT;
    float sigTotUm = sqrt(sigFilmUm * sigFilmUm + sigRoughUm * sigRoughUm + 1e-10);

    const float3 invLams = float3(1.0 / 0.610, 1.0 / 0.545, 1.0 / 0.460);
    float3 spi = 3.14159265359 * sigTotUm * invLams;
    float3 env = exp(-2.0 * spi * spi - float3(0.14, 0.16, 0.24) * (opdUm * opdUm));
    float3 ph = 6.28318530718 * opdUm * invLams;
    float3 cPh = cos(ph);
    float3 sPh = sin(ph);

    float chord = 1.0 / max(cosT2, 0.15);
    float3 pureAbs = exp(-absRgb);
    float3 att = exp(-(absRgb + scatter) * chord);
    float3 tBase = (1.0 - rBase) * att;
    float sinInt = sqrt(max(1.0 - cosT2 * cosT2, 0.0));
    float tirProx = clamp(n2 * sinInt * (0.4 + 0.6 * tir), 0.0, 2.0) * 0.5;

    float4 x0 = float4(c1 * env.x * cPh.x, c1 * env.y * cPh.y, c1 * env.z * cPh.z, c1 * env.y * sPh.y);
    float4 x1 = float4(c1 * env.x * sPh.x, c1 * env.z * sPh.z, c2 * (env.y * env.y) * cos(2.0 * ph.y), (n1 - 1.0) / 1.2);
    float4 x2 = float4(cosV, rough, (n2 - 1.0) / 1.42, disp / 0.08);
    float4 x3 = float4(pureAbs.x, pureAbs.y, pureAbs.z, scatter / (1.0 + scatter));
    float4 x4 = float4(tir, tirProx, opdUm / (1.0 + opdUm), sigTotUm / (0.2 + sigTotUm));

    float4 d0, d1, d2;
    T2UnifiedDeltaNetwork(x0, x1, x2, x3, x4, d0, d1, d2);

    float3 er = saturate(rBase + d0.xyz);
    float3 et = saturate(tBase + d1.xyz);
    float3 eint = saturate(d2.xyz);
    float3 tot = max(er + et + eint, 1.0);

    UnifiedTransparentMoments m;
    m.envR = er / tot;
    m.roughnessT = clamp(d0.w, 0.04, 1.0);
    m.envT = et / tot;
    m.refractScale = saturate(d1.w);
    m.envInt = eint / tot;
    m.dispSpread = saturate(d2.w);
    return m;
}

// ════════════════════════════════════════════════════════════
//  UnifiedTransparent_SampleCache — 3 次硬件双线性纹理采样复用预烘焙方向矩
//
//  纹理尺寸：64 (cosV) x 576 (3 块 x 6 预设 x 32 厚度缩放)，RGBAHalf。
// ════════════════════════════════════════════════════════════
UnifiedTransparentMoments UnifiedTransparent_SampleCache(
    TEXTURE2D(momentTex), SAMPLER(momentSampler),
    int presetIndex, float cosV, float thicknessMult)
{
    float u = ((clamp(cosV, 0.04, 1.0) - 0.04) / 0.96 * 63.0 + 0.5) / 64.0;
    float s = clamp((thicknessMult - 0.40) / 1.00, 0.0, 1.0) * 31.0;
    float pBase = clamp(presetIndex, 0, 5) * 32.0 + s + 0.5;

    float4 m0 = SAMPLE_TEXTURE2D_LOD(momentTex, momentSampler, float2(u, pBase / 576.0), 0);
    float4 m1 = SAMPLE_TEXTURE2D_LOD(momentTex, momentSampler, float2(u, (192.0 + pBase) / 576.0), 0);
    float4 m2 = SAMPLE_TEXTURE2D_LOD(momentTex, momentSampler, float2(u, (384.0 + pBase) / 576.0), 0);

    UnifiedTransparentMoments m;
    m.envR = m0.xyz;
    m.roughnessT = clamp(m0.w, 0.04, 1.0);
    m.envT = m1.xyz;
    m.refractScale = saturate(m1.w);
    m.envInt = m2.xyz;
    m.dispSpread = saturate(m2.w);
    return m;
}

// ════════════════════════════════════════════════════════════
//  GGX 微表面直接光求值（与 T1.1 共用 Smith 高度相关公式）
// ════════════════════════════════════════════════════════════
float Unified_D_GGX(float NdotH, float alpha)
{
    float a2 = alpha * alpha;
    float d = NdotH * NdotH * (a2 - 1.0) + 1.0;
    return a2 / max(3.14159265359 * d * d, 1e-8);
}

float Unified_Vis_SmithJoint(float NdotV, float NdotL, float alpha)
{
    float a2 = alpha * alpha;
    float lamV = NdotL * sqrt(NdotV * NdotV * (1.0 - a2) + a2);
    float lamL = NdotV * sqrt(NdotL * NdotL * (1.0 - a2) + a2);
    return 0.5 / max(lamV + lamL, 1e-7);
}

#endif // NEURAL_TRANSPARENT_T2_UNIFIED_INCLUDED
