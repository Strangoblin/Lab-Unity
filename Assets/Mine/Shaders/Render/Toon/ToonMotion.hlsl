// ════════════════════════════════════════════════════════════
//  ToonMotion — 底部锚定的双截面弯曲、弹性缩放与下落拉伸。
// ════════════════════════════════════════════════════════════
#ifndef TOONMOTION_HLSL_INCLUDED
#define TOONMOTION_HLSL_INCLUDED

// ════════════════════════════════════════════════════════════
//  ToonMotion_BendProfile — 返回两张截面的侧移基函数与高度导数
// ════════════════════════════════════════════════════════════
float2 ToonMotion_BendProfile(float offsetY)
{
    float height = _ToonMotionPivotOS.w;
    if (height <= 0.0001)
        return float2(offsetY, 1.0);

    float t = saturate(offsetY / height);
    float offset = height * t * t * (3.0 - t) * 0.5;
    offset += max(offsetY - height, 0.0) * 1.5;
    return float2(offset, t * (3.0 - 1.5 * t));
}

// ════════════════════════════════════════════════════════════
//  ToonMotion_VertexSoftness — UV4 存权重和局部空间梯度
// ════════════════════════════════════════════════════════════
float4 ToonMotion_VertexSoftness(float4 bakedSoftness)
{
    return _UseVertexSoftness > 0.5 ? bakedSoftness : float4(1.0, 0.0, 0.0, 0.0);
}

// ════════════════════════════════════════════════════════════
//  ToonMotion_PositionOS — 横截面跟随弹簧缩放，纵轴叠加下落拉伸
// ════════════════════════════════════════════════════════════
float3 ToonMotion_PositionOS(float3 positionOS, float4 shape)
{
    float3 offsetOS = positionOS - _ToonMotionPivotOS.xyz;
    float radialScale = sqrt((1.0 + shape.w) / shape.x);
    offsetOS.xz = offsetOS.xz * radialScale + ToonMotion_BendProfile(offsetOS.y).x * shape.yz;
    offsetOS.y *= shape.x;
    return _ToonMotionPivotOS.xyz + offsetOS;
}

// Capture passes can reuse the surface deformation without the Toon lighting interface.
float3 ToonMotion_SurfaceOS(float3 restOS, float4 shape, float weight)
{
    return lerp(restOS, ToonMotion_PositionOS(restOS, shape), weight);
}

#ifndef TOON_MOTION_SHAPE_ONLY
// ════════════════════════════════════════════════════════════
//  ToonMotion_NormalOS — 使用当前高度处的逆转置雅可比更新法线
// ════════════════════════════════════════════════════════════
float3 ToonMotion_NormalOS(float3 positionOS, float3 normalOS, float4 shape, float4 softness, float3 displacementOS)
{
    float bendSlope = ToonMotion_BendProfile(positionOS.y - _ToonMotionPivotOS.y).y;
    float radialScale = sqrt((1.0 + shape.w) / shape.x);
    if (_UseVertexSoftness <= 0.5)
    {
        normalOS.xz /= radialScale;
        normalOS.y = (normalOS.y - bendSlope * dot(normalOS.xz, shape.yz)) / shape.x;
        return normalOS;
    }

    // J = I + w (Jfull - I) + displacement * grad(w)^T.
    float weight = saturate(softness.x);
    float radial = lerp(1.0, radialScale, weight);
    float3 columnX = float3(radial, 0.0, 0.0) + displacementOS * softness.y;
    float3 columnY = float3(weight * bendSlope * shape.y, lerp(1.0, shape.x, weight), weight * bendSlope * shape.z)
        + displacementOS * softness.z;
    float3 columnZ = float3(0.0, 0.0, radial) + displacementOS * softness.w;
    float3 cofactorX = cross(columnY, columnZ);
    float3 transformed = cofactorX * normalOS.x + cross(columnZ, columnX) * normalOS.y + cross(columnX, columnY) * normalOS.z;
    float determinant = dot(columnX, cofactorX);
    return abs(determinant) > 0.000001 ? transformed * sign(determinant) : normalOS;
}

// ════════════════════════════════════════════════════════════
//  Vert — 正向、深度和深度法线使用相同几何
// ════════════════════════════════════════════════════════════
Varyings Vert(Attributes input)
{
    Varyings output = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    float4 softness = ToonMotion_VertexSoftness(input.softness);
    float3 restOS = input.positionOS.xyz;
    float3 displacementOS = ToonMotion_PositionOS(restOS, _ToonMotionShape) - restOS;
    float3 positionOS = restOS + saturate(softness.x) * displacementOS;
    VertexPositionInputs vertex = GetVertexPositionInputs(positionOS);
    output.positionCS = vertex.positionCS;
    output.positionWS = vertex.positionWS;
    output.normalWS = TransformObjectToWorldNormal(ToonMotion_NormalOS(restOS, input.normalOS, _ToonMotionShape, softness, displacementOS));
    output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
    output.fogFactor = ComputeFogFactor(vertex.positionCS.z);
    return output;
}

// ════════════════════════════════════════════════════════════
//  Vert_Shadow — 用形变后的顶点与法线投影并施加阴影偏移
// ════════════════════════════════════════════════════════════
Varyings Vert_Shadow(Attributes input)
{
    Varyings output = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    float4 softness = ToonMotion_VertexSoftness(input.softness);
    float3 restOS = input.positionOS.xyz;
    float3 displacementOS = ToonMotion_PositionOS(restOS, _ToonMotionShape) - restOS;
    float3 positionWS = TransformObjectToWorld(restOS + saturate(softness.x) * displacementOS);
    float3 normalWS = TransformObjectToWorldNormal(ToonMotion_NormalOS(restOS, input.normalOS, _ToonMotionShape, softness, displacementOS));
    #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
        float3 lightDirectionWS = normalize(_LightPosition - positionWS);
    #else
        float3 lightDirectionWS = _LightDirection;
    #endif
    output.positionCS = ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS)));
    return output;
}

// ════════════════════════════════════════════════════════════
//  Vert_Motion — 当前帧与上一帧分别应用各自的形变和变换矩阵
// ════════════════════════════════════════════════════════════
MotionVaryings Vert_Motion(Attributes input)
{
    MotionVaryings output = (MotionVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    float3 currentRestOS = input.positionOS.xyz;
    float3 previousRestOS = unity_MotionVectorsParams.x == 1 ? input.previousPositionOS : currentRestOS;
    float weight = saturate(ToonMotion_VertexSoftness(input.softness).x);
    float3 currentOS = lerp(currentRestOS, ToonMotion_PositionOS(currentRestOS, _ToonMotionShape), weight);
    float3 previousOS = lerp(previousRestOS, ToonMotion_PositionOS(previousRestOS, _ToonMotionPrevShape), weight);
    output.positionCS = TransformObjectToHClip(currentOS);
    output.positionCSNoJitter = mul(_NonJitteredViewProjMatrix, float4(TransformObjectToWorld(currentOS), 1.0));
    output.previousPositionCSNoJitter = mul(_PrevViewProjMatrix, mul(UNITY_PREV_MATRIX_M, float4(previousOS, 1.0)));
    return output;
}

// ════════════════════════════════════════════════════════════
//  Vert_WorldMotion — 用当前相机投影当前与上一帧世界位置
// ════════════════════════════════════════════════════════════
WorldMotionVaryings Vert_WorldMotion(Attributes input)
{
    WorldMotionVaryings output = (WorldMotionVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    float4 softness = ToonMotion_VertexSoftness(input.softness);
    float3 restOS = input.positionOS.xyz;
    float weight = saturate(softness.x);
    float3 currentOS = ToonMotion_SurfaceOS(restOS, _ToonMotionShape, weight);
    float3 previousOS = ToonMotion_SurfaceOS(restOS, _ToonMotionPrevShape, weight);
    float3 currentWS = TransformObjectToWorld(currentOS);
    float4x4 previousObjectToWorld = float4x4(_ToonMotionPrevRow0, _ToonMotionPrevRow1,
        _ToonMotionPrevRow2, _ToonMotionPrevRow3);
    float3 previousWS = mul(previousObjectToWorld, float4(previousOS, 1.0)).xyz;
    output.positionCS = TransformWorldToHClip(currentWS);
    output.currentCS = mul(_NonJitteredViewProjMatrix, float4(currentWS, 1.0));
    output.previousCS = mul(_NonJitteredViewProjMatrix, float4(previousWS, 1.0));
    return output;
}

// ════════════════════════════════════════════════════════════
//  Frag_WorldMotion — 输出世界位移在当前相机下的屏幕 UV 投影
// ════════════════════════════════════════════════════════════
float4 Frag_WorldMotion(WorldMotionVaryings input) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    if (input.previousCS.w <= 0.0001)
        return float4(0.0, 0.0, 0.0, 0.0);

    float2 currentNDC = input.currentCS.xy * rcp(input.currentCS.w);
    float2 previousNDC = input.previousCS.xy * rcp(input.previousCS.w);
    float2 motion = currentNDC - previousNDC;
    #if UNITY_UV_STARTS_AT_TOP
        motion.y = -motion.y;
    #endif
    motion *= 0.5;
    return float4(motion, 0.0, 0.0);
}

// ════════════════════════════════════════════════════════════
//  Frag — 两段式主光与环境色，带抗锯齿的明暗分界
// ════════════════════════════════════════════════════════════
half4 Frag(Varyings input) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    half3 normalWS = NormalizeNormalPerPixel(input.normalWS);
    #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
        float4 shadowCoord = ComputeScreenPos(TransformWorldToHClip(input.positionWS));
    #else
        float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
    #endif
    Light mainLight = GetMainLight(shadowCoord);
    half alignment = dot(normalWS, mainLight.direction);
    half edgeWidth = max(fwidth(alignment), 0.001h);
    half band = smoothstep(_BandThreshold - edgeWidth, _BandThreshold + edgeWidth, alignment);
    band *= mainLight.distanceAttenuation * mainLight.shadowAttenuation;
    half3 surface = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).rgb * _BaseColor.rgb;
    half3 color = surface * lerp(_ShadeColor.rgb, mainLight.color, band);
    return half4(MixFog(color, input.fogFactor), 1.0h);
}

// ════════════════════════════════════════════════════════════
//  Frag_Depth / Frag_Normals — 输出深度与 URP 法线编码
// ════════════════════════════════════════════════════════════
half4 Frag_Depth(Varyings input) : SV_Target
{
    return 0;
}

half4 Frag_Normals(Varyings input) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    float3 normalWS = NormalizeNormalPerPixel(input.normalWS);
    #if defined(_GBUFFER_NORMALS_OCT)
        float2 octNormal = PackNormalOctQuadEncode(normalWS);
        return half4(PackFloat2To888(saturate(octNormal * 0.5 + 0.5)), 0);
    #else
        return half4(normalWS, 0);
    #endif
}

// ════════════════════════════════════════════════════════════
//  Frag_Motion — 使用 URP 的 NDC 速度计算
// ════════════════════════════════════════════════════════════
float4 Frag_Motion(MotionVaryings input) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    return float4(CalcNdcMotionVectorFromCsPositions(input.positionCSNoJitter, input.previousPositionCSNoJitter), 0, 0);
}

#endif // TOON_MOTION_SHAPE_ONLY
#endif // TOONMOTION_HLSL_INCLUDED
