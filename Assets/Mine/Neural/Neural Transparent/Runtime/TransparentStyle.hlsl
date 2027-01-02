#ifndef NEURAL_TRANSPARENT_T3_STYLE_INCLUDED
#define NEURAL_TRANSPARENT_T3_STYLE_INCLUDED

#include "UnifiedTransparent.hlsl"

// ════════════════════════════════════════════════════════════
//  TransparentStyleParams — T3 透明三层正交艺术控制参数
// ════════════════════════════════════════════════════════════
struct TransparentStyleParams
{
    // 积分前：体散射 / 内部回光（严格沿用 PBRToon 法线压缩与独立散射轴）
    float  bodyFrontSharpness; // [0, 0.98] 正面法线压缩
    float  bodyBackSharpness;  // [0, 0.98] 背面法线压缩
    float2 bodyNormalSlope;    // 切线 / 副切线散射轴斜率

    // 积分前：表面高光（仅作用于 Refl）
    float  peakWidth;          // [0.3, 2.5] 峰宽缩放
    float  normalizePeak;      // >0.5 开启 L5 式双轴宽度平方补偿
    float  peakAniso;          // [0, 0.85] 各向异性拉伸
    float  peakRotationDeg;    // [-90, 90] 切线旋转角（度）
    float  reflHueShiftDeg;    // [-180, 180] 反射干涉色相偏移（仅 Refl）

    // 积分前：背景折射与色散（仅作用于 BgTrans）
    float  refractScaleArt;    // [0, 2.5] 折射畸变倍率
    float  dispersionScaleArt; // [0, 3.0] 色散火彩倍率
    float  transBlurScale;     // [0.2, 2.0] 背景模糊倍率

    // 积分后：分量增益与风格轮廓
    float4 componentGain;      // x=Refl, y=BgTrans, z=BackTrans, w=Internal
    float3 reflTint;
    float3 bgTransTint;
    float3 internalTint;
    float  rimIntensity;       // [0, 2] 风格化透明轮廓光（仅归于 Internal 扩展或独立叠加）
    float  rimPower;           // [1, 8]
};

// ════════════════════════════════════════════════════════════
//  TransparentStyleCosine — 严格沿用 PBRToon / L4.7 的正背面法线压缩公式
//
//  等价于沿同一单位光方向做法线投影再归一化，保持符号与明暗交界过零。
// ════════════════════════════════════════════════════════════
float TransparentStyleCosine(float mu, float frontSharpness, float backSharpness)
{
    float k = 1.0 - clamp(mu >= 0.0 ? frontSharpness : backSharpness, 0.0, 0.98);
    return mu * rsqrt(mu * mu + k * k * saturate(1.0 - mu * mu));
}

// ════════════════════════════════════════════════════════════
//  TransparentBodyAxisTS — 仅用于内部体散射的独立切空间着色轴
// ════════════════════════════════════════════════════════════
float3 TransparentBodyAxisTS(float2 slope)
{
    return normalize(float3(slope.x, slope.y, 1.0));
}

// ════════════════════════════════════════════════════════════
//  TransparentHueRotate — 沿亮度轴 (1,1,1) 旋转线性 RGB 色相（保亮度）
// ════════════════════════════════════════════════════════════
float3 TransparentHueRotate(float3 rgb, float angleDeg)
{
    if (abs(angleDeg) <= 1e-4)
        return rgb;
    float rad = radians(angleDeg);
    float c = cos(rad);
    float s = sin(rad);
    const float3 k = float3(0.57735027, 0.57735027, 0.57735027);
    float3 rot = rgb * c + cross(k, rgb) * s + k * dot(k, rgb) * (1.0 - c);
    return max(rot, 0.0);
}

// ════════════════════════════════════════════════════════════
//  TransparentAnisoGGX — 支持切线旋转与 L5 宽度补偿的表面高光瓣（仅 Refl）
// ════════════════════════════════════════════════════════════
float TransparentAnisoGGX(float3 lTS, float3 vTS, float roughness,
                          float peakWidth, float normalizePeak, float aniso, float rotDeg)
{
    float u = lTS.z;
    float v = max(vTS.z, 0.04);
    if (u <= 1e-5)
        return 0.0;

    float3 h = vTS + lTS;
    float hLen = length(h);
    if (hLen <= 1e-6)
        return 0.0;
    h /= hLen;

    float w = clamp(peakWidth, 0.3, 2.5);
    float baseAlpha = max(roughness * roughness, 0.0016);
    float alpha = clamp(baseAlpha * w, 0.0016, 1.0);
    float aspect = sqrt(max(1.0 - clamp(aniso, 0.0, 0.85) * 0.9, 0.1));
    float ax = max(alpha / aspect, 0.0016);
    float ay = max(alpha * aspect, 0.0016);

    float s, c;
    sincos(radians(rotDeg), s, c);
    float2 hr = float2(h.x * c + h.y * s, -h.x * s + h.y * c);
    float denom = (hr.x / ax) * (hr.x / ax) + (hr.y / ay) * (hr.y / ay) + h.z * h.z;
    float D = 1.0 / max(3.14159265359 * ax * ay * denom * denom, 1e-8);

    // Smith height-correlated visibility using isotropic effective alpha for stability
    float vis = Unified_Vis_SmithJoint(v, u, alpha);
    float peak = 3.14159265359 * D * vis * u;
    if (normalizePeak > 0.5)
        peak /= (w * w);
    return peak;
}

// ════════════════════════════════════════════════════════════
//  PrepareStyledMoments — 在中性解码副本上实施积分前受限编辑
//
//  严格不修改几何输入，各字段修改相互正交隔离。
// ════════════════════════════════════════════════════════════
UnifiedTransparentMoments PrepareStyledMoments(UnifiedTransparentMoments neutral, TransparentStyleParams st)
{
    UnifiedTransparentMoments m = neutral;
    m.envR = TransparentHueRotate(neutral.envR, st.reflHueShiftDeg);
    m.refractScale = clamp(neutral.refractScale * max(st.refractScaleArt, 0.0), 0.0, 2.5);
    m.dispSpread = clamp(neutral.dispSpread * max(st.dispersionScaleArt, 0.0), 0.0, 3.0);
    m.roughnessT = clamp(neutral.roughnessT * clamp(st.transBlurScale, 0.2, 2.0), 0.04, 1.0);
    return m;
}

// ════════════════════════════════════════════════════════════
//  TransparentBuildTBN — 从真实网格法线与切线构造正交局部基（缺切线时安全回退）
// ════════════════════════════════════════════════════════════
float3x3 TransparentBuildTBN(float3 nWS, float4 tangentWS)
{
    float3 n = normalize(nWS);
    float3 t = tangentWS.xyz - n * dot(n, tangentWS.xyz);
    float tLenSq = dot(t, t);
    if (tLenSq < 1e-6)
    {
        float3 up = abs(n.y) < 0.99 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
        t = normalize(cross(up, n));
    }
    else
    {
        t *= rsqrt(tLenSq);
    }
    float signB = tangentWS.w < 0.0 ? -1.0 : 1.0;
    float3 b = cross(n, t) * signB;
    return float3x3(t, b, n);
}

#endif // NEURAL_TRANSPARENT_T3_STYLE_INCLUDED
