// ════════════════════════════════════════════════════════════
//  TransparentShadowAnalyticFunction.hlsl — 透明阴影解析方程库（解析档 1 / 2 / 3）
//  用法：调用方引入 Assets/Mine/Special/HLSL/RenderProcessor.hlsl。
//  依赖：调用方先 include Core.hlsl；本库零 CBUFFER、零兄弟 include、零全局纹理声明，
//        不会与 TransparentShadowFunction.hlsl 等管线全局纹理产生重定义冲突。
//  内容：
//    - 光学标签打包/解包（ShadowColor.a >= 2.0，兼容旧版 a <= 1.0 染色阴影）
//    - 投射端解析 Schlick Fresnel + Beer-Lambert 单壁透射率
//    - 解析档 2：RG16F 双面深度 5-Tap Gullstrand 厚透镜雅可比焦散 1/|det J|（无 Splat）
//    - 解析档 3：前向折射总辐照度 Splat + 粗糙度自适应 3 尺度解析滤波（无网络）
// ════════════════════════════════════════════════════════════

#ifndef TRANSPARENTSHADOWANALYTICFUNCTION_HLSL_INCLUDED
#define TRANSPARENTSHADOWANALYTICFUNCTION_HLSL_INCLUDED

// ════════════════════════════════════════════════════════════
//  光学标签与光空间坐标 — 兼容 TransparentFeature 既有 5 项全局契约
// ════════════════════════════════════════════════════════════

/// <summary>将 (lensPower, dispNorm, roughNorm) 打包进 ShadowColor.a（>= 2.0，兼容旧版 a <= 1.0）。</summary>
float TransparentShadow_PackOptics(float lensPower, float dispNorm, float roughness)
{
    float lBin = floor(saturate(lensPower) * 15.0 + 0.5);
    float dBin = floor(saturate(dispNorm) * 15.0 + 0.5);
    float rBin = floor(saturate(roughness) * 15.0 + 0.5);
    return 2.0 + lBin * 256.0 + dBin * 16.0 + rBin;
}

/// <summary>解包 ShadowColor.a；若为旧版染色玻璃（a < 1.5）返回 false。</summary>
bool TransparentShadow_UnpackOptics(float packedA, out float lensPower, out float dispNorm, out float roughNorm)
{
    if (packedA < 1.5)
    {
        lensPower = 0.0;
        dispNorm = 0.0;
        roughNorm = 0.15;
        return false;
    }
    float code = max(packedA - 2.0, 0.0);
    float lBin = floor(code / 256.0);
    float rem = code - lBin * 256.0;
    float dBin = floor(rem / 16.0);
    float rBin = rem - dBin * 16.0;
    lensPower = saturate(lBin / 15.0);
    dispNorm = saturate(dBin / 15.0);
    roughNorm = saturate(rBin / 15.0);
    return true;
}

/// <summary>将光空间 XY 投影到与平台 RT 方向对齐的采样 UV。</summary>
float2 TransparentShadow_ProjectSampleUV(float2 positionLS_XY, float4 shadowParams)
{
    float2 uv = (positionLS_XY - shadowParams.xy) / max(shadowParams.zw, 1e-4) + 0.5;
    #if UNITY_UV_STARTS_AT_TOP
        uv.y = 1.0 - uv.y;
    #endif
    return uv;
}

/// <summary>归一化光空间深度到 [0, 1]。</summary>
float TransparentShadow_NormalizeDepthRange(float depthLS, float4 shadowDepthParams)
{
    return saturate((depthLS - shadowDepthParams.x) / max(shadowDepthParams.y - shadowDepthParams.x, 1e-4));
}

// ════════════════════════════════════════════════════════════
//  投射端辅助 — 解析 Schlick Fresnel + Beer-Lambert 单壁透射率
// ════════════════════════════════════════════════════════════

/// <summary>透明投影投射端单壁解析透射率（Cull Off 双壁叠乘后得完整双壁透射）。</summary>
float3 TransparentShadow_AnalyticWallTransmission(float absNdotL, float bulkIOR, float3 bodyAbsorptionRGB, float approxThickness)
{
    float cosL = clamp(absNdotL, 0.04, 1.0);
    float r0 = (bulkIOR - 1.0) / max(bulkIOR + 1.0, 1e-4);
    float f0 = r0 * r0;
    float f = f0 + (1.0 - f0) * pow(1.0 - cosL, 5.0);
    return saturate((1.0 - f) * exp(-bodyAbsorptionRGB * (approxThickness * cosL)));
}

// ════════════════════════════════════════════════════════════
//  解析档 2 — RG16F 双面深度 5-Tap Gullstrand 厚透镜雅可比焦散 1/|det J|
// ════════════════════════════════════════════════════════════

/// <summary>纯数学核心：由前后表面斜率/曲率、光学厚度与接收距高求 R/G/B 雅可比焦散增益。</summary>
float3 TransparentShadow_EvalJacobianGain(
    float2 fGrad, float2 bGrad, float2 fCurv, float2 bCurv,
    float thickness, float dz, float lensPower, float dispNorm, float roughNorm)
{
    float slope2 = 0.5 * (dot(fGrad, fGrad) + dot(bGrad, bGrad));
    float centerMask = exp(-2.8 * slope2);
    float rimShadow = clamp(1.0 / (1.0 + 2.2 * slope2 * lensPower), 0.15, 1.0);
    float epsRough = 0.45 + 0.90 * roughNorm * roughNorm;

    float nBase = 1.0 + 1.42 * lensPower;
    float dispVal = 0.08 * dispNorm;
    float3 nRGB = max(float3(nBase - 0.5 * dispVal, nBase, nBase + 0.5 * dispVal), 1.001);
    float3 nm1 = nRGB - 1.0;

    // Gullstrand 厚透镜光焦度：P = (n-1)(k_front - k_back) - (n-1)^2/n * d * k_front * (-k_back)
    float3 px = nm1 * (fCurv.x - bCurv.x) - (nm1 * nm1 / nRGB) * (thickness * fCurv.x * (-bCurv.x));
    float3 py = nm1 * (fCurv.y - bCurv.y) - (nm1 * nm1 / nRGB) * (thickness * fCurv.y * (-bCurv.y));
    float3 jx = 1.0 - dz * px;
    float3 jy = 1.0 - dz * py;
    float3 detJ = sqrt((jx * jy) * (jx * jy) + epsRough * epsRough);
    float3 rawGain = clamp(1.0 / max(detJ, epsRough), 0.25, 3.2);
    return rimShadow + centerMask * max(rawGain - 1.0, 0.0) * lensPower;
}

/// <summary>
/// 解析档 2 完整接收器：5-Tap 采样 RG16F 双面深度（R=zFront, G=1-zBack）与 ShadowColor，
/// 无 Compute Splat、无神经网络即可产生随距高变化的色散聚光与边缘暗环。
/// </summary>
float3 TransparentShadow_AnalyticJacobian(
    float3 positionWS,
    TEXTURE2D_PARAM(shadowColorTex, shadowColorSampler),
    TEXTURE2D_PARAM(shadowDepthRgTex, shadowDepthRgSampler),
    float4x4 worldToLight,
    float4 shadowParams,
    float4 shadowDepthParams,
    float stencilStepUV)
{
    if (shadowDepthParams.z < 0.5)
        return float3(1.0, 1.0, 1.0);

    float3 pLS = mul(worldToLight, float4(positionWS, 1.0)).xyz;
    float2 uv = TransparentShadow_ProjectSampleUV(pLS.xy, shadowParams);
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return float3(1.0, 1.0, 1.0);

    float2 rgC = SAMPLE_TEXTURE2D_LOD(shadowDepthRgTex, shadowDepthRgSampler, uv, 0).rg;
    float pointDepth = TransparentShadow_NormalizeDepthRange(pLS.z, shadowDepthParams);
    if (rgC.x >= 0.995 || pointDepth <= rgC.x + shadowDepthParams.w)
        return float3(1.0, 1.0, 1.0);

    float4 colC = SAMPLE_TEXTURE2D_LOD(shadowColorTex, shadowColorSampler, uv, 0);
    float lensPower, dispNorm, roughNorm;
    if (!TransparentShadow_UnpackOptics(colC.a, lensPower, dispNorm, roughNorm) || lensPower < 0.02)
        return colC.rgb;

    float2 du = float2(stencilStepUV, 0.0);
    float2 dv = float2(0.0, stencilStepUV);
    float2 rgL = SAMPLE_TEXTURE2D_LOD(shadowDepthRgTex, shadowDepthRgSampler, saturate(uv - du), 0).rg;
    float2 rgR = SAMPLE_TEXTURE2D_LOD(shadowDepthRgTex, shadowDepthRgSampler, saturate(uv + du), 0).rg;
    float2 rgD = SAMPLE_TEXTURE2D_LOD(shadowDepthRgTex, shadowDepthRgSampler, saturate(uv - dv), 0).rg;
    float2 rgU = SAMPLE_TEXTURE2D_LOD(shadowDepthRgTex, shadowDepthRgSampler, saturate(uv + dv), 0).rg;

    float zSpan = max(shadowDepthParams.y - shadowDepthParams.x, 1e-4);
    float zfC = shadowDepthParams.x + rgC.x * zSpan;
    float zbC = shadowDepthParams.x + (1.0 - rgC.y) * zSpan;
    float thick = max(zbC - zfC, 0.0);
    float dz = max(pLS.z - zbC, 0.0);

    bool mL = (rgL.x < 0.995);
    bool mR = (rgR.x < 0.995);
    bool mD = (rgD.x < 0.995);
    bool mU = (rgU.x < 0.995);

    float zfL = mL ? (shadowDepthParams.x + rgL.x * zSpan) : zfC;
    float zfR = mR ? (shadowDepthParams.x + rgR.x * zSpan) : zfC;
    float zfD = mD ? (shadowDepthParams.x + rgD.x * zSpan) : zfC;
    float zfU = mU ? (shadowDepthParams.x + rgU.x * zSpan) : zfC;

    float zbL = mL ? (shadowDepthParams.x + (1.0 - rgL.y) * zSpan) : zbC;
    float zbR = mR ? (shadowDepthParams.x + (1.0 - rgR.y) * zSpan) : zbC;
    float zbD = mD ? (shadowDepthParams.x + (1.0 - rgD.y) * zSpan) : zbC;
    float zbU = mU ? (shadowDepthParams.x + (1.0 - rgU.y) * zSpan) : zbC;

    float dxW = max(shadowParams.z * stencilStepUV, 1e-4);
    float dyW = max(shadowParams.w * stencilStepUV, 1e-4);
    float2 fGrad = float2((zfR - zfL) / (2.0 * dxW), (zfU - zfD) / (2.0 * dyW));
    float2 bGrad = float2((zbR - zbL) / (2.0 * dxW), (zbU - zbD) / (2.0 * dyW));
    float2 fCurv = float2(
        clamp((zfR - 2.0 * zfC + zfL) / (dxW * dxW), -10.0, 10.0),
        clamp((zfU - 2.0 * zfC + zfD) / (dyW * dyW), -10.0, 10.0)
    );
    float2 bCurv = float2(
        clamp((zbR - 2.0 * zbC + zbL) / (dxW * dxW), -10.0, 10.0),
        clamp((zbU - 2.0 * zbC + zbD) / (dyW * dyW), -10.0, 10.0)
    );

    float3 gain = TransparentShadow_EvalJacobianGain(fGrad, bGrad, fCurv, bCurv, thick, dz, lensPower, dispNorm, roughNorm);
    return clamp(colC.rgb * gain, 0.0, 6.0);
}

// ════════════════════════════════════════════════════════════
//  解析档 3 — 前向折射总辐照度 Splat + 粗糙度自适应 3 尺度解析滤波
// ════════════════════════════════════════════════════════════

/// <summary>9-Tap 磁盘滤波核（中心 + 4 轴向 + 4 对角，用于焦散图多尺度平滑）。</summary>
float3 TransparentShadow_BlurDisk9Tap(
    TEXTURE2D_PARAM(causticTex, causticSampler),
    float2 uv,
    float radiusUV)
{
    float r = radiusUV;
    float rd = radiusUV * 0.70710678;
    float3 acc = 0.20 * SAMPLE_TEXTURE2D_LOD(causticTex, causticSampler, uv, 0).rgb;
    acc += 0.12 * SAMPLE_TEXTURE2D_LOD(causticTex, causticSampler, saturate(uv + float2(-r, 0.0)), 0).rgb;
    acc += 0.12 * SAMPLE_TEXTURE2D_LOD(causticTex, causticSampler, saturate(uv + float2( r, 0.0)), 0).rgb;
    acc += 0.12 * SAMPLE_TEXTURE2D_LOD(causticTex, causticSampler, saturate(uv + float2(0.0, -r)), 0).rgb;
    acc += 0.12 * SAMPLE_TEXTURE2D_LOD(causticTex, causticSampler, saturate(uv + float2(0.0,  r)), 0).rgb;
    acc += 0.08 * SAMPLE_TEXTURE2D_LOD(causticTex, causticSampler, saturate(uv + float2(-rd, -rd)), 0).rgb;
    acc += 0.08 * SAMPLE_TEXTURE2D_LOD(causticTex, causticSampler, saturate(uv + float2(-rd,  rd)), 0).rgb;
    acc += 0.08 * SAMPLE_TEXTURE2D_LOD(causticTex, causticSampler, saturate(uv + float2( rd, -rd)), 0).rgb;
    acc += 0.08 * SAMPLE_TEXTURE2D_LOD(causticTex, causticSampler, saturate(uv + float2( rd,  rd)), 0).rgb;
    return acc;
}

/// <summary>
/// 解析档 3 完整接收器：消费前向折射总辐照度焦散图（含无遮挡直射 1.0 + 折射通量），
/// 按微表面粗糙度展宽 rough^2 * dz 与局部尖峰抑制权重在 3 尺度间解析融合，零神经网络开销。
/// </summary>
float3 TransparentShadow_AnalyticSplatFilter(
    float3 positionWS,
    TEXTURE2D_PARAM(shadowColorTex, shadowColorSampler),
    TEXTURE2D_PARAM(shadowDepthRgTex, shadowDepthRgSampler),
    TEXTURE2D_PARAM(causticTex, causticSampler),
    float4x4 worldToLight,
    float4 shadowParams,
    float4 shadowDepthParams,
    float causticTexelUV)
{
    if (shadowDepthParams.z < 0.5)
        return float3(1.0, 1.0, 1.0);

    float3 pLS = mul(worldToLight, float4(positionWS, 1.0)).xyz;
    float2 uv = TransparentShadow_ProjectSampleUV(pLS.xy, shadowParams);
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
        return float3(1.0, 1.0, 1.0);

    float4 colC = SAMPLE_TEXTURE2D_LOD(shadowColorTex, shadowColorSampler, uv, 0);
    float2 rgC = SAMPLE_TEXTURE2D_LOD(shadowDepthRgTex, shadowDepthRgSampler, uv, 0).rg;
    float pointDepth = TransparentShadow_NormalizeDepthRange(pLS.z, shadowDepthParams);
    float mC = (rgC.x < 0.995 && pointDepth > rgC.x + shadowDepthParams.w) ? 1.0 : 0.0;

    float3 s0 = SAMPLE_TEXTURE2D_LOD(causticTex, causticSampler, uv, 0).rgb;
    float3 s1 = TransparentShadow_BlurDisk9Tap(TEXTURE2D_ARGS(causticTex, causticSampler), uv, causticTexelUV * 2.0);
    float3 s2 = TransparentShadow_BlurDisk9Tap(TEXTURE2D_ARGS(causticTex, causticSampler), uv, causticTexelUV * 6.0);

    float l0 = dot(s0, float3(0.3333333, 0.3333333, 0.3333333));
    float l1 = dot(s1, float3(0.3333333, 0.3333333, 0.3333333));
    float l2 = dot(s2, float3(0.3333333, 0.3333333, 0.3333333));

    if (mC < 0.5 && abs(l0 - 1.0) < 0.015 && abs(l2 - 1.0) < 0.015)
        return float3(1.0, 1.0, 1.0);

    float lensPower, dispNorm, roughNorm;
    bool isPack = TransparentShadow_UnpackOptics(colC.a, lensPower, dispNorm, roughNorm);
    if (mC > 0.5 && (!isPack || lensPower < 0.02))
        return colC.rgb;

    float zSpan = max(shadowDepthParams.y - shadowDepthParams.x, 1e-4);
    float zBack = shadowDepthParams.x + (1.0 - rgC.y) * zSpan;
    float dzPx = mC > 0.5 ? max(pLS.z - zBack, 0.0) : 0.0;

    float spike = abs(l0 - l1) / max(l1 + 0.15, 0.15);
    float roughBlur = roughNorm * roughNorm * dzPx;
    float w2 = clamp(roughBlur / (0.14 + roughBlur) + 0.20 * tanh(spike), 0.0, 0.90);
    float w0 = clamp((1.0 - w2) * (0.45 * exp(-2.5 * spike) * exp(-8.0 * roughBlur)), 0.0, 0.45);
    float w1 = max(1.0 - w0 - w2, 0.0);
    return clamp(w0 * s0 + w1 * s1 + w2 * s2, 0.0, 6.0);
}

#endif // TRANSPARENTSHADOWANALYTICFUNCTION_HLSL_INCLUDED
