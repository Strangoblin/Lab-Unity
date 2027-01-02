#ifndef NEURAL_TRANSPARENT_THINFILM_BSDF_INCLUDED
#define NEURAL_TRANSPARENT_THINFILM_BSDF_INCLUDED

#include "ThinFilmSpectral.hlsl"

// ════════════════════════════════════════════════════════════
//  ThinFilmBSDFInput — 粗糙薄膜干涉透明 BSDF 的几何与物性输入
// ════════════════════════════════════════════════════════════
struct ThinFilmBSDFInput
{
    float3 normalWS;        // 已翻转至观察半球的单位表面法线
    float3 viewDirWS;       // 指向观察者的单位向量
    float3 lightDirWS;      // 指向光源的单位向量
    float  thicknessNm;     // 膜厚 (nm)
    float  filmIOR;         // 薄膜折射率 n1
    float  substrateIOR;    // 基底折射率 n2
    float  coherenceSigmaNm;// 膜厚方差 sigma_d (nm)
    float  absorptionK;     // 薄膜单程吸收系数 (nm^-1)
    float  roughness;       // 感知粗糙度 [0.04, 1.0]
};

// ════════════════════════════════════════════════════════════
//  Smith 高度相关 GGX 微表面分布与可见性项（物理 sr^-1 约定）
// ════════════════════════════════════════════════════════════
float ThinFilm_D_GGX(float NdotH, float alpha)
{
    float a2 = alpha * alpha;
    float d = NdotH * NdotH * (a2 - 1.0) + 1.0;
    return a2 / max(3.14159265359 * d * d, 1e-8);
}

float ThinFilm_Vis_SmithJoint(float NdotV, float NdotL, float alpha)
{
    float a2 = alpha * alpha;
    float lambdaV = NdotL * sqrt(NdotV * NdotV * (1.0 - a2) + a2);
    float lambdaL = NdotV * sqrt(NdotL * NdotL * (1.0 - a2) + a2);
    return 0.5 / max(lambdaV + lambdaL, 1e-7);
}

// ════════════════════════════════════════════════════════════
//  ThinFilm_ModulateThickness — 重力排水梯度与缓慢流动起伏（可选）
// ════════════════════════════════════════════════════════════
float ThinFilm_ModulateThickness(float baseThicknessNm, float variation, float3 positionWS, float3 normalWS, float timeSec)
{
    if (variation <= 1e-4)
        return baseThicknessNm;
    float h = saturate(normalWS.y * 0.5 + 0.5);
    float drainage = lerp(1.38, 0.42, h);
    float swirl = 0.5 + 0.5 * sin(positionWS.y * 8.5 + positionWS.x * 6.5 - positionWS.z * 5.0 + timeSec * 0.35);
    float factor = lerp(1.0, drainage * lerp(0.72, 1.28, swirl), saturate(variation));
    return clamp(baseThicknessNm * factor, 0.0, 2000.0);
}

// ════════════════════════════════════════════════════════════
//  ThinFilm_EvaluateDirectBSDF — 双半球直射 BSDF（单位 Lambert 约定，已含 |N·L|）
//
//  正光 (N·L > 0) 产生镜面反射 outR；背光 (N·L < 0) 产生薄壳粗糙前向透射 outT。
//  useThreeWav = true 时走 3 波长对照路径。
// ════════════════════════════════════════════════════════════
void ThinFilm_EvaluateDirectBSDF(ThinFilmBSDFInput s, bool useThreeWav, out float3 outR, out float3 outT)
{
    outR = 0.0;
    outT = 0.0;

    float NdotV = max(dot(s.normalWS, s.viewDirWS), 0.02);
    float signedNdotL = dot(s.normalWS, s.lightDirWS);
    float absNdotL = abs(signedNdotL);
    if (absNdotL <= 1e-5)
        return;

    float r = clamp(s.roughness, 0.04, 1.0);
    float alpha = max(r * r, 0.0016);

    // 背光方向沿表面切平面镜像，统一微表面半角向量与入射余弦
    float3 evalL = signedNdotL >= 0.0
        ? s.lightDirWS
        : (s.lightDirWS - 2.0 * signedNdotL * s.normalWS);

    float3 H = s.viewDirWS + evalL;
    float hLen = length(H);
    if (hLen <= 1e-6)
        return;
    H /= hLen;

    float NdotH = saturate(dot(s.normalWS, H));
    float VdotH = saturate(dot(s.viewDirWS, H));

    ThinFilmParams fp;
    fp.cosI = max(VdotH, 0.02);
    fp.thicknessNm = s.thicknessNm;
    fp.filmIOR = s.filmIOR;
    fp.substrateIOR = s.substrateIOR;
    fp.coherenceSigmaNm = s.coherenceSigmaNm;
    fp.absorptionK = s.absorptionK;

    float3 filmR, filmT;
    if (useThreeWav)
        ThinFilm_Evaluate3Wav(fp, filmR, filmT);
    else
        ThinFilm_EvaluateNeural(fp, filmR, filmT);

    float micro = 3.14159265359 * ThinFilm_D_GGX(NdotH, alpha)
                * ThinFilm_Vis_SmithJoint(NdotV, absNdotL, alpha) * absNdotL;

    if (signedNdotL >= 0.0)
        outR = filmR * micro;
    else
        outT = filmT * micro;
}

#endif // NEURAL_TRANSPARENT_THINFILM_BSDF_INCLUDED
