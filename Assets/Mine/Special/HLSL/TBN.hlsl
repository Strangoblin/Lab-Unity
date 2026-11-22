//TBN.hlsl
#ifndef TBN_HLSL_INCLUDED
#define TBN_HLSL_INCLUDED

void TBN(float3 normalOS, out float3 tangentOS, out float3 bitangentOS)
{
    float3 upOS = float3(0,1,0);
    if (normalOS.y > 0.999f || normalOS.y < -0.999f)
    {
        upOS = float3(0,0,1);
    }
    tangentOS = normalize(cross(upOS, normalOS));
    bitangentOS = cross(normalOS, tangentOS);
}

void BillboardTBN(float3 centerOS, out float3 tangentOS, out float3 bitangentOS, out float3 normalOS)
{
    float3 upOS = float3(0,1,0);
    float3 cameraOS = TransformWorldToObject(_WorldSpaceCameraPos);
    float3 toCameraOS = normalize(cameraOS - centerOS);
    if (toCameraOS.y > 0.999f || toCameraOS.y < -0.999f)
    {
        upOS = float3(0,0,1);
    }
    tangentOS = normalize(cross(upOS, toCameraOS));
    bitangentOS = cross(toCameraOS, tangentOS);
    normalOS = toCameraOS;
}

// ════════════════════════════════════════════════════════════
//  BillboardBasisWS — 世界空间轴向 billboard 基。
//  upWS 是叶片轴向（草用地形法线），weight 0 = 固定参考朝向、1 = 正对相机。
//  centerWS 用实例根部，整株绕根部刚性旋转；三个输入必须同处世界空间。
//  返回的 tangent / bitangent / normal 分别对应局部 +X / +Y / +Z。
// ════════════════════════════════════════════════════════════
void BillboardBasisWS(float3 centerWS, float3 upWS, float3 cameraPositionWS, float weight,
    out float3 tangentWS, out float3 bitangentWS, out float3 normalWS)
{
    float3 up = normalize(upWS);

    // 固定参考：世界 +Z 投影到垂直 up 的平面；up 贴近 ±Z 时退回 +X。
    float3 fixedForward = float3(0.0, 0.0, 1.0) - up * up.z;
    if (dot(fixedForward, fixedForward) < 1e-8)
        fixedForward = float3(1.0, 0.0, 0.0) - up * up.x;
    fixedForward = normalize(fixedForward);

    // 相机方向投影到垂直 up 的平面；相机落在 up 轴上时沿用固定参考。
    float3 toCamera = cameraPositionWS - centerWS;
    float3 cameraForward = toCamera - up * dot(toCamera, up);
    float cameraLengthSq = dot(cameraForward, cameraForward);
    cameraForward = cameraLengthSq > 1e-8 ? cameraForward * rsqrt(cameraLengthSq) : fixedForward;

    float3 forward = fixedForward + (cameraForward - fixedForward) * saturate(weight);
    float forwardLengthSq = dot(forward, forward);
    forward = forwardLengthSq > 1e-8 ? forward * rsqrt(forwardLengthSq) : cameraForward;

    tangentWS = normalize(cross(up, forward));
    bitangentWS = up;
    normalWS = forward;
}
#endif