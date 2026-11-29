// ════════════════════════════════════════════════════════════
//  SheenFunction — 织物绒面高光的 Charlie 分布与 Neubelt 可见性。
//  由 RenderProcessor.hlsl 提供 Core 的 real 和 PI。
//  BRDF_Sheen 返回绒面散射响应，漫射、灯光与阴影由调用方叠加。
// ════════════════════════════════════════════════════════════
#ifndef SHEENFUNCTION_HLSL_INCLUDED
#define SHEENFUNCTION_HLSL_INCLUDED

/// <summary>Charlie 布料光泽分布；roughness 为感知粗糙度，与原式一致，不再平方。</summary>
real Spec_D_Charlie(real NdotH, real roughness)
{
    real invAlpha = 1.0 / max(roughness, 1e-4);
    real sinTH2   = max(1.0 - NdotH * NdotH, 0.0078125);
    return (2.0 + invAlpha) * pow(sinTH2, invAlpha * 0.5) / (2.0 * PI);
}

/// <summary>Neubelt 布料可见性，分母形式天然抑制掠射角的高光过曝。</summary>
real Spec_V_Neubelt(real NdotL, real NdotV)
{
    return 1.0 / max(4.0 * (NdotL + NdotV - NdotL * NdotV), 1e-5);
}

/// <summary>Charlie 布料光泽瓣：分布 × 可见性 × 绒面色，漫射由调用方另行提供。</summary>
real3 BRDF_Sheen(real3 sheenColor, real NdotL, real NdotV, real NdotH, real LdotH, real roughness)
{
    real3 F = sheenColor + (1.0 - sheenColor) * pow(saturate(1.0 - LdotH), 5.0);
    return F * (Spec_D_Charlie(NdotH, roughness) * Spec_V_Neubelt(NdotL, NdotV));
}

#endif // SHEENFUNCTION_HLSL_INCLUDED
