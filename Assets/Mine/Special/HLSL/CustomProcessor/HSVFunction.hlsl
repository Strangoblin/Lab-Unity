//HSV.hlsl
#ifndef HSVFUNCTION_HLSL_INCLUDED
#define HSVFUNCTION_HLSL_INCLUDED

//RGB to HSV conversion
float3 RGBtoHSV(float3 rgb)
{
    float4 K = float4(0.0, -1.0 / 3.0, 2.0 / 3.0, -1.0);
    float4 p = lerp(float4(rgb.bg, K.wz), float4(rgb.gb, K.xy), step(rgb.b, rgb.g));
    float4 q = lerp(float4(p.xyw, rgb.r), float4(rgb.r, p.yzx), step(p.x, rgb.r));

    float d = q.x - min(q.w, q.y);
    float e = 1.0e-10;
    float3 hsv;
    hsv.x = abs(q.z + (q.w - q.y) / (6.0 * d + e));
    hsv.y = d / (q.x + e);
    hsv.z = q.x;
    return hsv;
}

//HSV to RGB conversion
float3 HSVtoRGB(float3 hsv)
{
    float4 K = float4(1.0, 2.0 / 3.0, 1.0 / 3.0, 3.0);
    float3 p = abs(frac(hsv.x + K.xyz) * 6.0 - K.www);
    float3 rgb = hsv.z * lerp(K.xxx, saturate(p - K.xxx), hsv.y);
    return rgb;
}

// ════════════════════════════════════════════════════════════
//  HSVSpiralLerp — 色盘螺旋插值
//
//  色相沿 direction 方向从 c0 扫到 c1，并额外绕 turns 整圈；
//  饱和度与明度随 t 线性变化。c0/c1 与返回值同处一个色彩空间
//  （要与取色器一致时传 sRGB 编码值）。
//  direction > 0 = 色相增大方向，< 0 = 色相减小方向（0 按正向）；
//  turns 默认 1 = 单圈螺旋。
// ════════════════════════════════════════════════════════════
float3 HSVSpiralLerp(float3 c0, float3 c1, float t, float direction, float turns)
{
    float3 hsv0 = RGBtoHSV(c0);
    float3 hsv1 = RGBtoHSV(c1);

    // 近中性端色相无意义，借用另一端避免从随机色相起扫
    hsv0.x = hsv0.y < 1e-4 ? hsv1.x : hsv0.x;
    hsv1.x = hsv1.y < 1e-4 ? hsv0.x : hsv1.x;

    float dir = direction < 0.0 ? -1.0 : 1.0;

    // 有向弧 (0,1]，再叠加整圈
    float dh = hsv1.x - hsv0.x;
    dh = dir > 0.0 ? frac(dh) : -frac(-dh);
    dh += dir * max(turns, 0.0);

    float h = frac(hsv0.x + dh * t);
    float s = lerp(hsv0.y, hsv1.y, t);
    float v = lerp(hsv0.z, hsv1.z, t);
    return HSVtoRGB(float3(h, s, v));
}
#endif
