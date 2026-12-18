// ════════════════════════════════════════════════════════════
//  ToonOutline — 形变后的外扩壳，用 LIC 在运动区域绘制线条。
// ════════════════════════════════════════════════════════════
#ifndef TOONOUTLINE_HLSL_INCLUDED
#define TOONOUTLINE_HLSL_INCLUDED

#include "Assets/Mine/Special/HLSL/RenderProcessor.hlsl"
#include "Assets/Mine/Special/HLSL/MathProcessor.hlsl"

static const float k_ToonOutlineMinMotionInScreenHeights = 0.0 / 6000.0;

// ════════════════════════════════════════════════════════════
//  ToonOutline_MotionAspect — 以屏幕高度统一两轴的长度单位
// ════════════════════════════════════════════════════════════
float ToonOutline_MotionAspect()
{
    float2 size = GetScaledScreenParams().xy;
    return size.x / max(size.y, 1.0);
}

// ════════════════════════════════════════════════════════════
//  ToonOutline_SampleStableMotion — UV 位移转为归一化的等比位移
// ════════════════════════════════════════════════════════════
float2 ToonOutline_SampleStableMotion(float2 uv, float aspect)
{
    float2 motion = SAMPLE_TEXTURE2D_X_LOD(_StableMotionTexture, sampler_PointClamp,
        UnityStereoTransformScreenSpaceTex(uv), 0).rg;
    return TRS2D_UVToIsotropic(motion, aspect);
}

// ════════════════════════════════════════════════════════════
//  ToonOutline_SampleSpeedLine — 用局部速度滚动 Hash 噪声，两相交错淡化回绕
// ════════════════════════════════════════════════════════════
float ToonOutline_SampleSpeedLine(float2 uv, float aspect, float2 velocity)
{
    velocity = - velocity;
    const float cellsPerScreenHeight = 240.0;
    const float period = 0.25;
    const float flowSpeedScale = 0.5;
    float2 noiseScale = TRS2D_UVToIsotropic(cellsPerScreenHeight, aspect);
    float2 position = uv * noiseScale;
    float2 travel = velocity * (cellsPerScreenHeight * flowSpeedScale * period);
    float phase = frac(_Time.y / period);
    float secondPhase = frac(phase + 0.5);
    float first = Hash_FracGrid22(floor(position - travel * (phase - 0.5))).x;
    float second = Hash_FracGrid22(floor(position - travel * (secondPhase - 0.5))).x;
    float blend = smoothstep(0.35, 0.65, abs(phase * 2.0 - 1.0));
    return lerp(first, second, blend);
}

// ════════════════════════════════════════════════════════════
//  ToonOutline_SampleLIC — 沿屏幕运动场双向步进，求线纹样本的均值
// ════════════════════════════════════════════════════════════
float ToonOutline_SampleLIC(float2 seedUV, float aspect, float2 seedMotion, float seedSpeed)
{
    float2 stepScale = TRS2D_IsotropicToUV(1.0 / 240.0, aspect);
    float2 seedDirection = seedMotion / seedSpeed;
    float inverseFrameTime = unity_DeltaTime.x > 0.0 ? unity_DeltaTime.y : 0.0;
    float sum = ToonOutline_SampleSpeedLine(seedUV, aspect, seedMotion * inverseFrameTime);
    float count = 1.0;

    [unroll]
    for (int side = -1; side <= 1; side += 2)
    {
        float2 uv = seedUV + side * seedDirection * stepScale;
        [loop]
        for (int i = 0; i < 6; ++i)
        {
            if (any(uv < 0.0) || any(uv > 1.0))
                break;
            float2 motion = ToonOutline_SampleStableMotion(uv, aspect);
            float speed = length(motion);
            if (speed <= k_ToonOutlineMinMotionInScreenHeights)
                break;

            sum += ToonOutline_SampleSpeedLine(uv, aspect, motion * inverseFrameTime);
            count += 1.0;
            uv += side * (motion / speed) * stepScale;
        }
    }

    return sum / count;
}

// ════════════════════════════════════════════════════════════
//  Vert_Outline — 形变后外扩正面，同时保留原网格位置用于运动纹理查询
// ════════════════════════════════════════════════════════════
OutlineVaryings Vert_Outline(Attributes input)
{
    OutlineVaryings output = (OutlineVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    float4 softness = ToonMotion_VertexSoftness(input.softness);
    float3 restOS = input.positionOS.xyz;
    float3 deformedOS = ToonMotion_PositionOS(restOS, _ToonMotionShape);
    float3 displacementOS = deformedOS - restOS;
    float3 positionOS = restOS + saturate(softness.x) * displacementOS;
    float3 normalOS = ToonMotion_NormalOS(restOS, input.normalOS, _ToonMotionShape, softness, displacementOS);
    output.positionWS = TransformObjectToWorld(positionOS);
    output.normalWS = TransformObjectToWorldNormal(normalOS);
    output.positionCS = TransformWorldToHClip(output.positionWS + ComputeOutlineWS(output.normalWS, _OutlineWidth));
    return output;
}

// ════════════════════════════════════════════════════════════
//  Frag_Outline — 用 LIC 覆盖率和运动速度控制线条透明度
// ════════════════════════════════════════════════════════════
half4 Frag_Outline(OutlineVaryings input) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    // Inset the lookup within the original silhouette to avoid background at grazing angles.
    float3 normalWS = normalize(input.normalWS);
    float3 sourceWS = input.positionWS - ComputeOutlineWS(normalWS, _OutlineWidth * 0.125);
    float2 sourceUV = ComputeNormalizedDeviceCoordinates(sourceWS, UNITY_MATRIX_VP);
    float aspect = ToonOutline_MotionAspect();
    float2 motion = ToonOutline_SampleStableMotion(sourceUV, aspect);
    float speed = length(motion);
    float NdotV = saturate(dot(normalWS, normalize(_WorldSpaceCameraPos - sourceWS)));
    float fresnel = 1 - pow(1.0 - NdotV, 4.0);

    if (speed <= k_ToonOutlineMinMotionInScreenHeights)
        discard;
    float coverage = ToonOutline_SampleLIC(sourceUV, aspect, motion, speed) * fresnel;
    float alpha = smoothstep(0.6, 0.75, coverage) * saturate(speed * 200 * _OutlineSense);
    return half4(_LineColor.rgb, alpha);
}

#endif // TOONOUTLINE_HLSL_INCLUDED
