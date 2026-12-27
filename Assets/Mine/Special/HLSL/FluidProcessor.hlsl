// FluidProcessor — 2D staggered velocity grid. Each texel stores the east and north
// face velocities in m/s. Cell centres hold the pressure impulse p * dt / density.
// Inputs use XZ metres, with independent spacing on each axis.
#ifndef FLUIDPROCESSOR_HLSL_INCLUDED
#define FLUIDPROCESSOR_HLSL_INCLUDED

float2 Fluid_StreamVelocity(float topRight, float topLeft, float bottomRight, float2 spacing)
{
    return float2((topRight - bottomRight) / spacing.y, (topLeft - topRight) / spacing.x);
}

float2 Fluid_CenterVelocity(float2 faces, float west, float south)
{
    return 0.5 * (faces + float2(west, south));
}

// The two components live half a cell apart. Interpolate transverse speed at each face.
float2 Fluid_AdvectVelocity(Texture2D<float2> field, SamplerState linearClamp,
    float2 uv, float2 texel, float2 velocity, float2 baseVelocity, float2 dtOverSize)
{
    float2 halfShift = 0.5 * float2(texel.x, -texel.y);
    float2 east = float2(velocity.x, field.SampleLevel(linearClamp, uv + halfShift, 0).y);
    float2 north = float2(field.SampleLevel(linearClamp, uv - halfShift, 0).x, velocity.y);
    float2 sourceX = uv - (baseVelocity + east) * dtOverSize;
    float2 sourceZ = uv - (baseVelocity + north) * dtOverSize;
    return float2(field.SampleLevel(linearClamp, sourceX, 0).x,
                  field.SampleLevel(linearClamp, sourceZ, 0).y);
}

float Fluid_Divergence(float2 faces, float west, float south, float2 spacing)
{
    return dot(faces - float2(west, south), rcp(spacing));
}

float Fluid_Curl(float2 faces, float northX, float eastZ, float2 spacing)
{
    return (eastZ - faces.y) / spacing.x - (northX - faces.x) / spacing.y;
}

// Weighted Jacobi suppresses the alternating grid mode when reusing last step's pressure.
float Fluid_Pressure(float center, float2 neighborSums, float divergence, float2 spacing)
{
    float2 weights = rcp(spacing * spacing);
    float estimate = (dot(neighborSums, weights) - divergence) / (2.0 * (weights.x + weights.y));
    return lerp(center, estimate, 2.0 / 3.0);
}

float2 Fluid_Project(float2 faces, float center, float east, float north, float2 spacing)
{
    return faces - (float2(east, north) - center) / spacing;
}

// Advect the history by the total flow. Add only the local velocity to the deformation.
float4 Fluid_AdvectDisplacement(Texture2D<float4> field, SamplerState linearClamp,
    float2 uv, float2 size, float2 baseVelocity, float2 localVelocity, float upperGain, float dt, float decay)
{
    float4 local = float4(localVelocity, localVelocity * upperGain);
    float4 src = uv.xyxy - (baseVelocity.xyxy + local) * (dt / size.xyxy);
    float4 history = float4(field.SampleLevel(linearClamp, src.xy, 0).xy,
                            field.SampleLevel(linearClamp, src.zw, 0).zw);
    return history * exp(-decay * dt) + local * dt;
}

float2 Fluid_LimitDisplacement(float2 delta, float maxDistance)
{
    return delta * rsqrt(1.0 + dot(delta, delta) / (maxDistance * maxDistance));
}

#endif
