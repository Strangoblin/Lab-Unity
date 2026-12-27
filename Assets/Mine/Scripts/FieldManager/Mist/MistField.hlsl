// ════════════════════════════════════════════════════════════
//  MistField — shared 2.5D mist state, velocity and ground height sampling
//  Self-declared global resources; usable from material, post-process and Compute shaders.
// ════════════════════════════════════════════════════════════
#ifndef MISTFIELD_HLSL_INCLUDED
#define MISTFIELD_HLSL_INCLUDED

Texture2D<float>  _MistGroundHeightTex;
SamplerState      sampler_MistGroundHeightTex;

Texture2D<float> _MistObstacleHeightTex;
SamplerState sampler_MistObstacleHeightTex;

float Mist_Blockage(float obstacleTop, float fogBottom, float thickness)
{
    return saturate((obstacleTop - fogBottom) / max(thickness, 1e-4));
}

Texture2D<float4> _MistStateTex;
SamplerState      sampler_MistStateTex;

Texture2D<float2> _MistVelocityTex;
SamplerState      sampler_MistVelocityTex;

Texture2D<float>  _MistPressureTex;
SamplerState      sampler_MistPressureTex;

// xy = domain originXZ, zw = 1 / areaSizeXZ
float4 _MistFieldWorldToUV;
// xyz = snappedCenterWS, w = sizeX
float4 _MistFieldDomainParams;
// x = resolution, y = 1 / resolution, z = texelSizeX, w = domainFadeWidth
float4 _MistFieldTexelParams;
// x = sizeZ, y = texelSizeZ, z = base thickness, w = height fade
float4 _MistFieldHeightParams;
// x = aabbMinY, y = aabbMaxY, z = defaultGroundY, w = unused
float4 _MistFieldVerticalBounds;

float _MistFieldValid;
float _MistFieldTime;
float _MistFieldVersion;

// ════════════════════════════════════════════════════════════
//  MistWorldToUV — world XZ to local mist domain UV [0, 1]
// ════════════════════════════════════════════════════════════
float2 MistWorldToUV(float3 positionWS)
{
    return (positionWS.xz - _MistFieldWorldToUV.xy) * _MistFieldWorldToUV.zw;
}

// ════════════════════════════════════════════════════════════
//  MistDomainMask — hard inside/outside coverage check
// ════════════════════════════════════════════════════════════
float MistDomainMask(float2 uv)
{
    float2 inside = step(abs(uv - 0.5), 0.5);
    return inside.x * inside.y * saturate(_MistFieldValid);
}

// ════════════════════════════════════════════════════════════
//  MistDomainEdgeFade — smooth edge weight for local-to-global transition
// ════════════════════════════════════════════════════════════
float MistDomainEdgeFade(float2 uv)
{
    float fadeWidth = max(_MistFieldTexelParams.w, 0.001);
    float2 lo = smoothstep(0.0, fadeWidth, uv);
    float2 hi = smoothstep(0.0, fadeWidth, 1.0 - uv);
    return lo.x * lo.y * hi.x * hi.y * saturate(_MistFieldValid);
}

// ════════════════════════════════════════════════════════════
//  SampleMistGroundHeightWS — world-space terrain/surface Y in metres
// ════════════════════════════════════════════════════════════
float SampleMistGroundHeightWS(float3 positionWS)
{
    float2 uv = MistWorldToUV(positionWS);
    float mask = MistDomainMask(uv);
    float sampledY = _MistGroundHeightTex.SampleLevel(sampler_MistGroundHeightTex, saturate(uv), 0);
    return lerp(_MistFieldVerticalBounds.z, sampledY, mask);
}

// Negative height gradient at the two outgoing faces. Ignore missing ground.
float2 Mist_DownhillGradient(float center, float2 neighbor, float2 spacing, float floorY)
{
    float2 drop = float2(min(center, neighbor.x) > floorY ? center - neighbor.x : 0.0,
                         min(center, neighbor.y) > floorY ? center - neighbor.y : 0.0);
    return drop / spacing;
}

// ════════════════════════════════════════════════════════════
//  SampleMistStateWS — delta state (fractional DensityLow/High, HeightOffset, Turbulence)
// ════════════════════════════════════════════════════════════
float4 SampleMistStateWS(float3 positionWS)
{
    float2 uv = MistWorldToUV(positionWS);
    float mask = MistDomainMask(uv);
    float4 state = _MistStateTex.SampleLevel(sampler_MistStateTex, saturate(uv), 0);
    return state * mask;
}

// ════════════════════════════════════════════════════════════
//  SampleMistVelocityWS — local horizontal perturbation velocity (vx, vz) in m/s
// ════════════════════════════════════════════════════════════
float2 SampleMistVelocityWS(float3 positionWS)
{
    float2 uv = MistWorldToUV(positionWS);
    float mask = MistDomainMask(uv);
    // The X and Z channels are stored on the east and north faces respectively.
    float2 halfCell = float2(0.5 * _MistFieldTexelParams.y, 0.0);
    float2 vel = float2(
        _MistVelocityTex.SampleLevel(sampler_MistVelocityTex, saturate(uv - halfCell), 0).x,
        _MistVelocityTex.SampleLevel(sampler_MistVelocityTex, saturate(uv - halfCell.yx), 0).y);
    return vel * mask;
}

// ════════════════════════════════════════════════════════════
//  SampleMistPressureWS — 2D projection pressure (Phase 2B warm-start)
// ════════════════════════════════════════════════════════════
float SampleMistPressureWS(float3 positionWS)
{
    float2 uv = MistWorldToUV(positionWS);
    float mask = MistDomainMask(uv);
    float pressure = _MistPressureTex.SampleLevel(sampler_MistPressureTex, saturate(uv), 0);
    return pressure * mask;
}

#endif // MISTFIELD_HLSL_INCLUDED
