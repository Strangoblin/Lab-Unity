// ═══════════════════════════════════════════════════════════════
//  WaterFunction.hlsl — Water 专属波浪、BRDF 界面与单步体积散射
//
//  依赖调用方定义：
//    · Core / Lighting / DeclareOpaqueTexture / DeclareDepthTexture
//    · PBRFunction / ENVFunction
//    · FFT displacement/normal 纹理、patch size 与 Water 材质参数
//  使用方式：由 Water.shader 在上述声明完成后 include。
// ═══════════════════════════════════════════════════════════════

#ifndef WATERFUNCTION_HLSL_INCLUDED
#define WATERFUNCTION_HLSL_INCLUDED

TEXTURE2D_X(_TransparentColorBeforeTexture);
TEXTURE2D_X_FLOAT(_TransparentOcclusionDepthTexture);
TEXTURE2D(_WaterCausticsMap);
SAMPLER(sampler_WaterCausticsMap);
float4 _WaterCausticsMap_TexelSize;
float _WaterCausticsTileSize;
TEXTURE2D(_WaterLocalCausticsMap);
SAMPLER(sampler_WaterLocalCausticsMap);
float4 _WaterLocalCausticsParams; // published center XZ, inverse extent (zero if inactive), resolution
float4 _TransparentColorBeforeTexture_TexelSize;
float4 _TransparentOcclusionDepthTexture_TexelSize;
float _TransparentColorBeforeReady;
float _TransparentDepthReady;

// ════════════════════════════════════════════════════════════
//  ComputeFFTWave — 3 级 cascade 波浪混合
// ════════════════════════════════════════════════════════════
float3 ComputeFFTWave(float3 positionWS)
{
    return SampleWaveDisplacementWS(positionWS) * _HeightIntensity;
}

// ════════════════════════════════════════════════════════════
//  ComputeFFTNormal — 3 级 cascade 法线混合
// ════════════════════════════════════════════════════════════
float3 ComputeFFTNormal(float3 positionWS, float3 defaultNormalWS)
{
    float3 normal = SampleWaveNormalBlendWS(positionWS);
    return normalize(lerp(defaultNormalWS, normal, _NormalIntensity));
}

// ════════════════════════════════════════════════════════════
//  ComputeInteractionWave — 交互高度场 → 垂直位移
// ════════════════════════════════════════════════════════════
float3 ComputeInteractionWave(float3 positionWS)
{
    float height = SampleInteractionHeight(positionWS);
    return float3(0.0, height * _InteractionHeightScale, 0.0);
}

// ════════════════════════════════════════════════════════════
//  ComputeInteractionNormal — 交互高度场梯度叠加到 FFT 法线
// ════════════════════════════════════════════════════════════
float3 ComputeInteractionNormal(float3 positionWS, float3 normalWS)
{
    float2 slope = InteractionSlopeXZ(positionWS, _InteractionHeightScale);
    return ApplyInteractionSlope(normalWS, slope, _InteractionNormalStrength);
}

// ════════════════════════════════════════════════════════════
//  Water_F0 — 界面反射率 F0 = ((n − 1) / (n + 1))²
// ════════════════════════════════════════════════════════════
float3 Water_F0()
{
    float f0 = (_IOR - 1.0) / (_IOR + 1.0);
    float f0sq = f0 * f0;
    return float3(f0sq, f0sq, f0sq);
}

// ════════════════════════════════════════════════════════════
//  Water_InterfaceFresnel — 界面 Fresnel，含全反射判断
// ════════════════════════════════════════════════════════════
float Water_InterfaceFresnel(float NdotV)
{
    return BSDF_Fresnel(NdotV, 1.0, _IOR);
}

// ════════════════════════════════════════════════════════════
//  Water_EnvReflection — 环境反射辐亮度，Fresnel 由调用方乘
// ════════════════════════════════════════════════════════════
float3 Water_EnvReflection(float3 normalWS, float3 viewDirWS, float roughness)
{
    float3 reflectDir = reflect(-viewDirWS, normalWS);
    const float kHorizonClamp = 0.05;
    reflectDir.y = max(reflectDir.y, kHorizonClamp);
    reflectDir   = normalize(reflectDir);

    float  mip = PerceptualRoughnessToMipmapLevel(saturate(roughness));
    return DecodeHDREnvironment(
        unity_SpecCube0.SampleLevel(samplerunity_SpecCube0, reflectDir, mip),
        unity_SpecCube0_HDR);
}

// ════════════════════════════════════════════════════════════
//  Water_SunSpecular — GGX 太阳高光，菲涅耳取 VdotH
// ════════════════════════════════════════════════════════════
float3 Water_SunSpecular(float3 normalWS, float3 viewDirWS, float3 lightDirWS,
                         float3 lightColor, float shadowAtten, float roughness)
{
    float3 halfVec = lightDirWS + viewDirWS;
    float  halfLenSq = dot(halfVec, halfVec);
    halfVec = halfLenSq > 1e-8 ? halfVec * rsqrt(halfLenSq) : normalWS;

    float NdotV = saturate(dot(normalWS, viewDirWS));
    float NdotL = saturate(dot(normalWS, lightDirWS));
    float NdotH = saturate(dot(normalWS, halfVec));
    float VdotH = saturate(dot(viewDirWS, halfVec));
    float r     = max(roughness, 0.02);

    float3 F = F_P5(Water_F0(), VdotH);
    float  D = Spec_CK(NdotH, NdotV, NdotL, VdotH, r);
    return D * F * lightColor * shadowAtten * NdotL;
}

// ════════════════════════════════════════════════════════════
//  Water_RefractionDirection — 水面折射方向（空气 → 水）
// ════════════════════════════════════════════════════════════
float3 Water_RefractionDirection(float3 normalWS, float3 viewDirWS)
{
    float3 refrDir = refract(-viewDirWS, normalWS, 1.0 / _IOR);
    return dot(refrDir, refrDir) > 1e-4 ? refrDir : -viewDirWS;
}

// ════════════════════════════════════════════════════════════
//  Water_LightDirectionUnderwater — 主光进入水体后的传播方向
// ════════════════════════════════════════════════════════════
float3 Water_LightDirectionUnderwater(float3 lightDirWS)
{
    float3 lightDirWater = refract(-lightDirWS, float3(0, 1, 0), 1.0 / _IOR);
    if (dot(lightDirWater, lightDirWater) < 1e-4)
    {
        lightDirWater = normalize(float3(lightDirWS.x, -max(lightDirWS.y, 0.1), lightDirWS.z));
    }
    return lightDirWater;
}

// ════════════════════════════════════════════════════════════
//  Water_RefractionOffsetWS — 折射的水平世界偏移，随水柱厚度缩放
// ════════════════════════════════════════════════════════════
float3 Water_RefractionOffsetWS(float3 refrDir, float verticalDepth)
{
    float scale = max(verticalDepth, 0.0) * _RefractionIntensity;
    return float3(refrDir.x, 0.0, refrDir.z) * scale;
}

// ════════════════════════════════════════════════════════════
//  Water_PathLength — 沿折射光线的水柱路径长度
// ════════════════════════════════════════════════════════════
float Water_PathLength(float verticalDepth, float3 refrDir)
{
    float pathLen = max(verticalDepth, 0.0) / max(abs(refrDir.y), 0.1);
    return pathLen;
}

// ════════════════════════════════════════════════════════════
//  Water_PhaseHG — 峰值归一化的 Henyey-Greenstein 相函数
// ════════════════════════════════════════════════════════════
float Water_PhaseHG(float cosTheta, float g)
{
    g = clamp(g, -0.99, 0.99);
    float g2 = g * g;
    float denom = max(1.0 + g2 - 2.0 * g * cosTheta, 1e-4);
    float denomForward = max(1.0 + g2 - 2.0 * g, 1e-4);
    return pow(denomForward / denom, 1.5);
}

// ════════════════════════════════════════════════════════════
//  Water_BodyCoverage — 水体覆盖率 (0..1)：薄水也要起色
// ════════════════════════════════════════════════════════════
float Water_BodyCoverage(float pathLen)
{
    return 1.0 - exp(-max(pathLen, 0.0) * _ScatterDensity);
}

// ════════════════════════════════════════════════════════════
//  Water_ScatterColor — 浅水/深水散射色，由路径长度插值
// ════════════════════════════════════════════════════════════
float3 Water_ScatterColor(float pathLen)
{
    float t = saturate(pathLen / max(_ScatterDepth, 0.001));
    return lerp(_baseColorA.rgb, _baseColorB.rgb, t);
}

// ════════════════════════════════════════════════════════════
//  Water_BodyRadiance — 深水极限的水体辐亮度（不含覆盖率）
// ════════════════════════════════════════════════════════════
float3 Water_BodyRadiance(float pathLen, float3 refrDir, float3 lightDirWater,
                          float3 lightColor, float shadowAtten)
{
    float  phase    = Water_PhaseHG(dot(refrDir, lightDirWater), _ScatterAnisotropy);
    float3 ambient  = SampleSH(float3(0.0, 1.0, 0.0));

    float  sunPath  = 1.0 + 1.0 / max(abs(lightDirWater.y), 0.1);
    float3 sunTerm  = lightColor * shadowAtten * phase / sunPath;

    return Water_ScatterColor(pathLen) * (sunTerm + ambient) * _ScatterIntensity;
}

// ════════════════════════════════════════════════════════════
//  Water_RefractionSS — 折射屏幕坐标
// ════════════════════════════════════════════════════════════
float4 Water_RefractionSS(float3 positionWS, float3 offsetWS)
{
    float4 positionCS = TransformWorldToHClip(positionWS + offsetWS);
    return ComputeScreenPos(positionCS);
}

// ════════════════════════════════════════════════════════════
//  Water_DepthToNDC — 将纹理深度转换为投影矩阵的深度范围
// ════════════════════════════════════════════════════════════
float Water_DepthToNDC(float rawDepth)
{
    #if UNITY_REVERSED_Z
        return rawDepth;
    #else
        return lerp(UNITY_NEAR_CLIP_VALUE, 1.0, rawDepth);
    #endif
}

// ════════════════════════════════════════════════════════════
//  Water_BeforeTransparentsUV — 按采集纹理的纹素尺寸限制采样坐标。
// ════════════════════════════════════════════════════════════
float2 Water_BeforeTransparentsUV(float2 uv, float2 texelSize)
{
    return ClampAndScaleUVForBilinear(UnityStereoTransformScreenSpaceTex(uv),
        texelSize);
}

// ════════════════════════════════════════════════════════════
//  Water_SelectRefractionUV — 直接比较投影深度，偏移取到前景时回退
// ════════════════════════════════════════════════════════════
float2 Water_SelectRefractionUV(float4 refractedSS, float2 basicUV, float basicDepth, out float sceneDepth)
{
    float2 refractedUV = refractedSS.xy / refractedSS.w;
    float refractedDepth = SampleSceneDepth(refractedUV);
    float occlusionDepth = refractedDepth;
    UNITY_BRANCH
    if (_TransparentDepthReady > 0.5)
    {
        float materialDepth = SAMPLE_TEXTURE2D_X_LOD(_TransparentOcclusionDepthTexture, sampler_PointClamp,
            Water_BeforeTransparentsUV(refractedUV, _TransparentOcclusionDepthTexture_TexelSize.xy), 0).r;
        #if UNITY_REVERSED_Z
            occlusionDepth = max(occlusionDepth, materialDepth);
        #else
            occlusionDepth = min(occlusionDepth, materialDepth);
        #endif
    }

    float surfaceDepthNDC = refractedSS.z / refractedSS.w;
    float sceneDepthNDC = Water_DepthToNDC(occlusionDepth);
    #if UNITY_REVERSED_Z
        bool behindSurface = sceneDepthNDC < surfaceDepthNDC;
    #else
        bool behindSurface = sceneDepthNDC > surfaceDepthNDC;
    #endif
    sceneDepth = behindSurface ? refractedDepth : basicDepth;
    return behindSurface ? refractedUV : basicUV;
}

// ════════════════════════════════════════════════════════════
//  Water_SampleRefractionColor — 用全分辨率点采样匹配前景深度边界
// ════════════════════════════════════════════════════════════
float3 Water_SampleRefractionColor(float2 uv)
{
    float3 color = 0.0;
    UNITY_BRANCH
    if (_TransparentColorBeforeReady > 0.5)
    {
        float2 snapshotUV = Water_BeforeTransparentsUV(uv, _TransparentColorBeforeTexture_TexelSize.xy);
        color = SAMPLE_TEXTURE2D_X_LOD(_TransparentColorBeforeTexture, sampler_PointClamp, snapshotUV, 0).rgb;
    }
    else
    {
        color = SampleSceneColor(uv);
    }
    return color;
}

// ════════════════════════════════════════════════════════════
//  ComputeFoam — 深度边缘泡沫
// ════════════════════════════════════════════════════════════
float ComputeFoam(float edge, float3 positionWS, float normalDiff)
{
    edge = saturate(exp(- edge * 10 * _FoamScale));
    float offset = normalDiff;
    float3 coord = float3(positionWS.y + offset, 1, edge + offset);
    float  edgeFoam = lerp(edge, SampleWaveFoam(coord), edge);
    float  waveFoam = SampleWaveFoam(positionWS);
    edgeFoam = saturate(edgeFoam);
    waveFoam = saturate(waveFoam);
    float  foam = lerp(edgeFoam, waveFoam, edge);
    foam = smoothstep(0.15, 0.16, foam);
    return foam * _FoamIntensity;
}

// ════════════════════════════════════════════════════════════
//  Water_CausticsEnergy — 仅在交互域外沿 8% 混合两张能量图
// ════════════════════════════════════════════════════════════
float3 Water_CausticsEnergy(float2 sourceXZ, float footprintSq)
{
    float bias = 0.35 + 1.4 * clamp(_CausticsScale, 0.0, 2.0);
    float4 domain = _WaterLocalCausticsParams;
    float2 centered = (sourceXZ - domain.xy) * domain.z;
    float edge = 0.5 - max(abs(centered.x), abs(centered.y));
    float3 localEnergy = 1.0;
    float weight = 0.0;
    UNITY_BRANCH
    if (domain.z > 0.0 && edge > 0.0)
    {
        float density = domain.z * domain.w;
        float mip = 0.5 * log2(max(footprintSq * density * density, 1.0)) + bias;
        localEnergy = SAMPLE_TEXTURE2D_LOD(_WaterLocalCausticsMap, sampler_WaterLocalCausticsMap, centered + 0.5, mip).rgb;
        weight = smoothstep(0.0, 0.08, edge);
    }

    // A flat surface transmits unit energy outside the interaction area when FFT is disabled.
    float3 baseEnergy = 1.0;
    UNITY_BRANCH
    if (_WaterCausticsTileSize > 0.0 && weight < 1.0)
    {
        float density = _WaterCausticsMap_TexelSize.z / _WaterCausticsTileSize;
        float mip = 0.5 * log2(max(footprintSq * density * density, 1.0)) + bias;
        baseEnergy = SAMPLE_TEXTURE2D_LOD(_WaterCausticsMap, sampler_WaterCausticsMap, sourceXZ / _WaterCausticsTileSize, mip).rgb;
    }
    return lerp(baseEnergy, localEnergy, weight);
}

// ════════════════════════════════════════════════════════════
//  Water_ProjectCaustics — 沿水下主光方向投影离屏焦散图
// ════════════════════════════════════════════════════════════
float3 Water_ProjectCaustics(float3 scenePosWS, float surfaceRefY, float2 screenUV,
                             float3 lightDirWS, float3 lightDirWater)
{
    float depth = surfaceRefY - scenePosWS.y;
    float2 lightSlope = lightDirWater.xz / max(-lightDirWater.y, 0.1);
    float2 sourceXZ = scenePosWS.xz - depth * lightSlope;
    float2 uvDX = ddx(sourceXZ);
    float2 uvDY = ddy(sourceXZ);
    float footprintSq = max(dot(uvDX, uvDX), dot(uvDY, uvDY));

    float3 caustics = 0.0;
    UNITY_BRANCH
    if (depth > 0.0 && depth < _ScatterDepth && lightDirWS.y > 0.0
        && _CausticsIntensity > 0.0 && _CausticsScale > 0.0
        && (_WaterCausticsTileSize > 0.0 || _WaterLocalCausticsParams.z > 0.0))
    {
        float3 energy = Water_CausticsEnergy(sourceXZ, footprintSq);
        // A unit value represents the uniform illumination of the virtual plane.
        float3 focusedEnergy = max(energy - 1.0, 0.0);
        float3 ridges = focusedEnergy / (focusedEnergy + 2.0);

        float receiver = saturate(dot(lightDirWS, SampleSceneNormals(screenUV)) * 0.5 + 0.5);
        float depthFade = smoothstep(0.0, 0.20, depth)
                        * (1.0 - smoothstep(_ScatterDepth * 0.75, _ScatterDepth, depth));
        caustics = ridges * (receiver * depthFade * _CausticsIntensity);
    }
    return caustics;
}

#endif // WATERFUNCTION_HLSL_INCLUDED
