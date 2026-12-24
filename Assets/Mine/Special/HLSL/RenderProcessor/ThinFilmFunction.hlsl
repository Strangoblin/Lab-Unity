// ════════════════════════════════════════════════════════════
//  ThinFilmFunction.hlsl — 薄膜干涉：空气—薄膜—基底的反射率（Airy 与二束近似）
//  用法：调用方引入 Assets/Mine/Special/HLSL/RenderProcessor.hlsl。
//  依赖：调用方先 include Core.hlsl，提供 real 类型与 PI；本库零 CBUFFER、零兄弟 include。
//  输出：RGB 薄膜反射率（三代表波长近似），透射率由调用方按 1 − R 分配；
//        膜厚与基底由材质参数传入，入射角余弦取空气侧 NdotV。
// ════════════════════════════════════════════════════════════

#ifndef THINFILMFUNCTION_HLSL_INCLUDED
#define THINFILMFUNCTION_HLSL_INCLUDED

// ════════════════════════════════════════════════════════════
//  常量 — RGB 三个代表波长（nm）；调用方可在 include 前重定义
// ════════════════════════════════════════════════════════════

#ifndef THINFILM_WAVELENGTH_R
#define THINFILM_WAVELENGTH_R 630.0
#endif

#ifndef THINFILM_WAVELENGTH_G
#define THINFILM_WAVELENGTH_G 532.0
#endif

#ifndef THINFILM_WAVELENGTH_B
#define THINFILM_WAVELENGTH_B 465.0
#endif

// ════════════════════════════════════════════════════════════
//  界面 — 单界面 s / p 振幅反射（实数，两侧折射率与余弦角）
// ════════════════════════════════════════════════════════════

/// <summary>s 偏振界面振幅反射：(nI·cosI − nJ·cosJ) / (nI·cosI + nJ·cosJ)。</summary>
real ThinFilm_InterfaceS(real nI, real cosI, real nJ, real cosJ)
{
    real denom = max(nI * cosI + nJ * cosJ, 1e-6);
    return (nI * cosI - nJ * cosJ) / denom;
}

/// <summary>p 偏振界面振幅反射：(nJ·cosI − nI·cosJ) / (nJ·cosI + nI·cosJ)。</summary>
real ThinFilm_InterfaceP(real nI, real cosI, real nJ, real cosJ)
{
    real denom = max(nJ * cosI + nI * cosJ, 1e-6);
    return (nJ * cosI - nI * cosJ) / denom;
}

/// <summary>Airy 多次内反射合成：|(r01 + r12·e^{2iβ}) / (1 + r01·r12·e^{2iβ})|²。</summary>
real ThinFilm_AiryReflectance(real r01, real r12, real cosTwoBeta, real sinTwoBeta)
{
    real numR = r01 + r12 * cosTwoBeta;
    real numI = r12 * sinTwoBeta;
    real denR = 1.0 + r01 * r12 * cosTwoBeta;
    real denI = r01 * r12 * sinTwoBeta;
    real num = numR * numR + numI * numI;
    real den = max(denR * denR + denI * denI, 1e-8);
    return saturate(num / den);
}

// ════════════════════════════════════════════════════════════
//  Airy — 单薄膜（n0 = 1，薄膜 n1，基底 n2）含多次内反射
// ════════════════════════════════════════════════════════════

/// <summary>单波长 Airy 反射率；cosI 为空气侧入射余弦，thickness 为膜厚（nm）。</summary>
real ThinFilm_AiryChannel(real cosI, real thicknessNm, real filmIOR, real substrateIOR,
    real wavelengthNm)
{
    cosI = saturate(abs(cosI));
    real n1 = max(filmIOR, 1.0);
    real n2 = max(substrateIOR, 1.0);
    real sinI2 = max(1.0 - cosI * cosI, 0.0);
    real cosT = sqrt(max(1.0 - sinI2 / (n1 * n1), 0.0));
    real cos2 = sqrt(max(1.0 - sinI2 / (n2 * n2), 0.0));

    real beta = 2.0 * PI * n1 * max(thicknessNm, 0.0) * cosT / max(wavelengthNm, 1.0);
    real cosTwoBeta = cos(2.0 * beta);
    real sinTwoBeta = sin(2.0 * beta);

    real r01s = ThinFilm_InterfaceS(1.0, cosI, n1, cosT);
    real r12s = ThinFilm_InterfaceS(n1, cosT, n2, cos2);
    real r01p = ThinFilm_InterfaceP(1.0, cosI, n1, cosT);
    real r12p = ThinFilm_InterfaceP(n1, cosT, n2, cos2);

    real Rs = ThinFilm_AiryReflectance(r01s, r12s, cosTwoBeta, sinTwoBeta);
    real Rp = ThinFilm_AiryReflectance(r01p, r12p, cosTwoBeta, sinTwoBeta);
    return 0.5 * (Rs + Rp);
}

/// <summary>RGB 薄膜反射率：三代表波长 Airy 求和，适用于肥皂泡、油膜等薄层。</summary>
real3 ThinFilm_Airy(real cosI, real thicknessNm, real filmIOR, real substrateIOR)
{
    real r = ThinFilm_AiryChannel(cosI, thicknessNm, filmIOR, substrateIOR, THINFILM_WAVELENGTH_R);
    real g = ThinFilm_AiryChannel(cosI, thicknessNm, filmIOR, substrateIOR, THINFILM_WAVELENGTH_G);
    real b = ThinFilm_AiryChannel(cosI, thicknessNm, filmIOR, substrateIOR, THINFILM_WAVELENGTH_B);
    return real3(r, g, b);
}

// ════════════════════════════════════════════════════════════
//  二束近似 — 只取两界面单次反射的干涉，忽略多次内反射
// ════════════════════════════════════════════════════════════

/// <summary>单波长二束干涉反射率：R01 + R12 + 2·r01·r12·cos(2β)。</summary>
real ThinFilm_TwoBeamChannel(real cosI, real thicknessNm, real filmIOR, real substrateIOR,
    real wavelengthNm)
{
    cosI = saturate(abs(cosI));
    real n1 = max(filmIOR, 1.0);
    real n2 = max(substrateIOR, 1.0);
    real sinI2 = max(1.0 - cosI * cosI, 0.0);
    real cosT = sqrt(max(1.0 - sinI2 / (n1 * n1), 0.0));
    real cos2 = sqrt(max(1.0 - sinI2 / (n2 * n2), 0.0));

    real beta = 2.0 * PI * n1 * max(thicknessNm, 0.0) * cosT / max(wavelengthNm, 1.0);
    real cosTwoBeta = cos(2.0 * beta);

    real r01s = ThinFilm_InterfaceS(1.0, cosI, n1, cosT);
    real r12s = ThinFilm_InterfaceS(n1, cosT, n2, cos2);
    real r01p = ThinFilm_InterfaceP(1.0, cosI, n1, cosT);
    real r12p = ThinFilm_InterfaceP(n1, cosT, n2, cos2);

    real Rs = r01s * r01s + r12s * r12s + 2.0 * r01s * r12s * cosTwoBeta;
    real Rp = r01p * r01p + r12p * r12p + 2.0 * r01p * r12p * cosTwoBeta;
    return saturate(0.5 * (Rs + Rp));
}

/// <summary>RGB 二束干涉反射率：廉价近似，颜色较 Airy 偏淡。</summary>
real3 ThinFilm_TwoBeam(real cosI, real thicknessNm, real filmIOR, real substrateIOR)
{
    real r = ThinFilm_TwoBeamChannel(cosI, thicknessNm, filmIOR, substrateIOR, THINFILM_WAVELENGTH_R);
    real g = ThinFilm_TwoBeamChannel(cosI, thicknessNm, filmIOR, substrateIOR, THINFILM_WAVELENGTH_G);
    real b = ThinFilm_TwoBeamChannel(cosI, thicknessNm, filmIOR, substrateIOR, THINFILM_WAVELENGTH_B);
    return real3(r, g, b);
}

#endif // THINFILMFUNCTION_HLSL_INCLUDED
