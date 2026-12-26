// ════════════════════════════════════════════════════════════
//  GlitterFunction.hlsl — 离散微表面闪粉：每 cell 一片小镜面与窄瓣闪烁响应
//  用法：调用方引入 Assets/Mine/Special/HLSL/RenderProcessor.hlsl。
//  依赖：调用方先 include Core.hlsl，提供 real 类型与 PI；本库零 CBUFFER、零兄弟 include。
//  输出：cell 坐标、离散微片法线、窄瓣闪烁响应与像素足迹淡回权重；
//        平滑高光回退（Spec_CK）、光照与阴影由调用方组合。
// ════════════════════════════════════════════════════════════

#ifndef GLITTERFUNCTION_HLSL_INCLUDED
#define GLITTERFUNCTION_HLSL_INCLUDED

// ════════════════════════════════════════════════════════════
//  格点与方向 — 世界锚定 cell、正交基与离散微片法线
// ════════════════════════════════════════════════════════════

/// <summary>格点 Hash：由整数 cell 返回两个 [0,1) 去相关随机数。</summary>
float2 Glitter_Hash21(float2 cell)
{
    float3 p3 = frac(float3(cell.xyx) * float3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.xx + p3.yz) * p3.zy);
}

/// <summary>连续 cell 坐标：按法线主轴向世界平面投影并乘密度；floor 后作微片格点，原值供 fwidth。</summary>
float2 Glitter_ProjectCell(float3 positionWS, float3 normalWS, float density)
{
    float3 absNormal = abs(normalWS);
    float2 projected;
    if (absNormal.x >= absNormal.y && absNormal.x >= absNormal.z)
        projected = positionWS.zy;
    else if (absNormal.y >= absNormal.z)
        projected = positionWS.xz;
    else
        projected = positionWS.xy;
    return projected * max(density, 1e-4);
}

/// <summary>由法线构造任意正交基，供微片倾斜方向使用。</summary>
void Glitter_Basis(float3 normalWS, out float3 tangentWS, out float3 bitangentWS)
{
    float3 helper = abs(normalWS.y) < 0.99 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
    tangentWS = normalize(cross(helper, normalWS));
    bitangentWS = cross(normalWS, tangentWS);
}

/// <summary>cell 内微片法线：圆盘斜率均匀分布，spread 为最大倾斜斜率 tan(tilt)。</summary>
float3 Glitter_CellNormal(float3 normalWS, float3 tangentWS, float3 bitangentWS,
    float2 cell, float spread)
{
    float2 rnd = Glitter_Hash21(cell);
    float slope = sqrt(rnd.x) * max(spread, 0.0);
    float phi = 2.0 * PI * rnd.y;
    float3 offset = tangentWS * (cos(phi) * slope) + bitangentWS * (sin(phi) * slope);
    return normalize(normalWS + offset);
}

// ════════════════════════════════════════════════════════════
//  微片圆盘 — cell 内随机片心与抗锯齿遮罩（亮斑不铺满整个 cell）
// ════════════════════════════════════════════════════════════

/// <summary>cell 内片心：在 [radius, 1−radius] 内随机，保证圆盘不跨 cell 边界。</summary>
float2 Glitter_CellCenter(float2 cell, float flakeSize)
{
    float2 rnd = Glitter_Hash21(cell + 37.0);
    float r = saturate(flakeSize);
    return lerp(float2(r, r), float2(1.0 - r, 1.0 - r), rnd);
}

/// <summary>cell 内微片圆盘遮罩：片缘按像素足迹软化，亚像素时按面积覆盖率衰减；仅片元阶段调用。</summary>
float Glitter_CellMask(float2 coord, float flakeSize)
{
    float2 cell = floor(coord);
    float2 local = coord - cell;
    float r = clamp(flakeSize, 0.02, 0.45);
    float2 center = Glitter_CellCenter(cell, r);
    float dist = length(local - center);
    float footprint = max(fwidth(coord.x), fwidth(coord.y));
    float edge = max(footprint, 0.005);
    float shape = 1.0 - smoothstep(r - edge, r + edge, dist);
    float coverage = saturate(r / max(footprint, 1e-4));
    return shape * coverage * coverage;
}

// ════════════════════════════════════════════════════════════
//  闪烁响应 — 单微片窄瓣与像素足迹淡回
// ════════════════════════════════════════════════════════════

/// <summary>单微片闪烁响应：归一化 Blinn-Phong 窄瓣 × 朝向遮蔽 × Schlick 菲涅耳。</summary>
real3 Glitter_Microfacet(real3 F0, real3 Nf, real3 L, real3 V, real3 H, real sharpness)
{
    real NdotLf = dot(Nf, L);
    real NdotVf = dot(Nf, V);
    real VdotH  = saturate(dot(V, H));
    real visible = step(0.0, NdotLf) * step(0.0, NdotVf);

    real exponent = max(sharpness, 1.0);
    real lobe = (exponent + 2.0) / (2.0 * PI) * pow(saturate(dot(Nf, H)), exponent);
    real3 F = F0 + (1.0 - F0) * pow(1.0 - VdotH, 5.0);
    return F * (lobe * visible);
}

/// <summary>像素足迹覆盖的 cell 数 → 闪烁权重：小于 fadeStart 满闪，大于 fadeEnd 归零；仅片元阶段调用。</summary>
real Glitter_FootprintFade(real2 coord, real fadeStart, real fadeEnd)
{
    real footprint = max(fwidth(coord.x), fwidth(coord.y));
    real start = max(fadeStart, 1e-4);
    real end = max(fadeEnd, start + 1e-4);
    return 1.0 - saturate((footprint - start) / (end - start));
}

/// <summary>按已算好的闪烁权重在离散闪烁与平滑高光之间过渡，供逐灯循环复用同一次 fwidth。</summary>
real3 Glitter_FadeToSmooth(real3 glint, real3 smooth, real fadeWeight)
{
    return lerp(smooth, glint, saturate(fadeWeight));
}

/// <summary>随像素足迹在离散闪烁与平滑高光之间过渡，避免远距离闪烁走样；仅片元阶段调用。</summary>
real3 Glitter_FadeToSmooth(real3 glint, real3 smooth, real2 coord, real fadeStart, real fadeEnd)
{
    return Glitter_FadeToSmooth(glint, smooth, Glitter_FootprintFade(coord, fadeStart, fadeEnd));
}

#endif // GLITTERFUNCTION_HLSL_INCLUDED
