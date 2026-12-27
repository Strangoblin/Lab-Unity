// ════════════════════════════════════════════════════════════
//  MistIntegration — AABB / Mesh, Hash jitter, sculpted 2.5D density & analytic fog
// ════════════════════════════════════════════════════════════
#ifndef MISTINTEGRATION_HLSL_INCLUDED
#define MISTINTEGRATION_HLSL_INCLUDED

// ════════════════════════════════════════════════════════════
//  Mist_GlobalInterval — finite world-space layer, independent of the local anchor
// ════════════════════════════════════════════════════════════
float2 Mist_GlobalInterval(RayStepRay ray)
{
    if (_MistGlobalCenter.w <= 0.0) return 0.0;
    ray.origin -= _MistGlobalCenter.xyz;
    float2 hit;
    if (!Volume_BoxInterval(ray, _MistGlobalSize.xyz, hit)) return 0.0;
    return float2(max(hit.x, ray.distanceRange.x), min(hit.y, ray.distanceRange.y));
}

// ════════════════════════════════════════════════════════════
//  Mist_GlobalDepth — exact optical depth of the overlap, including horizontal rays
// ════════════════════════════════════════════════════════════
float Mist_GlobalDepth(RayStepRay ray, float2 bounds, float2 segment)
{
    float a = max(segment.x, bounds.x);
    float b = min(segment.y, bounds.y);
    if (b <= a) return 0.0;
    float floorY = _MistGlobalCenter.y - 0.5 * _MistGlobalSize.y;
    float lower = ray.origin.y - floorY + ray.direction.y * (ray.direction.y < 0 ? b : a);
    float k = _MistGlobalSize.w;
    float dy = abs(ray.direction.y) * (b - a) * k;
    float mean = dy < 0.001 ? 1.0 - 0.5 * dy : (1.0 - exp(-dy)) / dy;
    return _MistGlobalCenter.w * (b - a) * exp(-k * max(lower, 0.0)) * mean;
}

// ════════════════════════════════════════════════════════════
//  Mist_EdgeWeight — same rectangular footprint in local sampling and debug views
// ════════════════════════════════════════════════════════════
float Mist_EdgeWeight(float2 uv)
{
    return Volume_EdgeWeight(float3(uv.x, 0.5, uv.y), VOLUME_EDGE_RECTANGLE, _MistNoiseParams.z);
}

// ════════════════════════════════════════════════════════════
//  Mist_SampleLocalDensity — query terrain independently at the eye and light samples.
//  Local coordinates are in metres, with Y relative to the field anchor.
// ════════════════════════════════════════════════════════════
VolumeSample Mist_SampleLocalDensity(float3 p, VolumeSpace space, VolumeSamplingParams shape, float lod, float softness)
{
    VolumeSample value = (VolumeSample)0;
    float2 uv = Volume_UVW(p, space.size).xz;
    value.edgeFade = Mist_EdgeWeight(uv);
    if (value.edgeFade <= 0.0)
        return value;

    float worldY = p.y + space.anchorWS.y;
    if (worldY < _MistFieldVerticalBounds.x || worldY > _MistFieldVerticalBounds.y) return value;
    float4 state = _MistStateTex.SampleLevel(sampler_MistStateTex, uv, 0);
    #if defined(MIST_MESH)
        float ground = _MistGroundHeightTex.SampleLevel(sampler_MistGroundHeightTex, uv, 0) - space.anchorWS.y;
        float aboveY = p.y - ground;
        if (aboveY <= -0.25) return value;
        float3 uvw = Volume_GroundUVW(p, space.size, ground + state.b);
        if (uvw.y >= 1.9 + 0.5 * _MistNoiseParams.w) return value;
    #else
        float3 uvw = Volume_UVW(p, space.size);
    #endif
    float weightSum;
    float noise = Volume_TextureDensity(TEXTURE2D_ARGS(_MistDensityTexture, sampler_MistDensityTexture),
        p.xz + _MistGridOffset.xy, shape, lod, weightSum);
    // Keep constant textures independent of the number of active taps.
    noise = saturate(noise / weightSum + state.a * 0.18);
    float mask = smoothstep(shape.threshold, max(shape.threshold + 1e-5, min(1.0, shape.threshold + 0.3)), noise);
    #if defined(MIST_MESH)
        float relativeHeight = uvw.y - (mask - 0.5) * _MistNoiseParams.w;
        float cutoff = (1.0 - smoothstep(0.75, 1.9, relativeHeight)) * smoothstep(-0.25, 0.15, aboveY);
        float decay = exp(-max(relativeHeight, 0.0) * space.size.y * _MistFieldHeightParams.w);
    #else
        float relativeHeight = uvw.y;
        float cutoff = 1.0;
        float decay = exp(-relativeHeight * _MistFieldHeightParams.w);
    #endif
    value.height01 = saturate(relativeHeight);
    float delta = lerp(state.r, state.g, value.height01);
    float density = max(0.0, mask * decay / softness + delta);
    value.density = density * cutoff * value.edgeFade;
    return value;
}

// ════════════════════════════════════════════════════════════
//  Mist_Interval — shell distances or the capture box, clipped to camera depth
// ════════════════════════════════════════════════════════════
bool Mist_Interval(RayStepRay ray, VolumeSpace space, float2 screenUV, out float2 interval)
{
    #if defined(MIST_MESH)
        uint2 pixelCoord = (uint2)floor(screenUV * _MistBufferSize.xy);
        float3 shell = LOAD_TEXTURE2D_X(_MistShellBounds, pixelCoord).rgb;
        // A back face before the first front face means the camera starts inside.
        interval.x = shell.r > shell.b ? rcp(max(shell.r, 1e-6)) - 1.0 : 0.0;
        interval.y = shell.g;
        float2 limits = _MistFieldVerticalBounds.xy - space.anchorWS.y;
        if (!RayStep_ClipInterval(ray.origin.y, ray.direction.y, limits, interval)) return false;
    #else
        if (!Volume_BoxInterval(ray, space.size, interval)) return false;
    #endif
    interval.x = max(interval.x, ray.distanceRange.x);
    interval.y = min(interval.y, ray.distanceRange.y);
    return interval.y > interval.x;
}

// ════════════════════════════════════════════════════════════
//  Mist_StepCount — explicit steps override Mesh adaptation in all quality tiers
// ════════════════════════════════════════════════════════════
int Mist_StepCount(float span)
{
    if (_Count > 0) return _Count;
    float steps = round(lerp(4.0, _MistMeshBudget.x, saturate(span * 0.5)));
    steps += round(_MistMeshBudget.y * saturate((span - 4.0) / 5.0));
    // A shell can contain multiple disjoint ridges. Limit undersampling of thin layers.
    return (int)min(_MistMeshBudget.z, max(steps, ceil(1.25 * span)));
}

// ════════════════════════════════════════════════════════════
//  Mist_RayJitter — midpoint for fine strata, decorrelate undersampled silhouettes.
// ════════════════════════════════════════════════════════════
float Mist_RayJitter(float2 screenUV, float stride, int steps, float height, float frequency)
{
    // Compare the stride with both the vertical profile and 1/40 of a texture cycle.
    float footprint = stride * max(rcp(height), 40.0 * frequency);
    float coarse = smoothstep(0.5, 1.8, footprint);
    float sparse = (1.0 - smoothstep(6.0, 12.0, (float)steps)) * smoothstep(0.1, 0.6, footprint);
    return lerp(0.5, Hash_Sine21(screenUV), max(coarse, sparse));
}

// ════════════════════════════════════════════════════════════
//  Mist_IntegrateRay — analytic outer segments and a ground-aware local march
// ════════════════════════════════════════════════════════════
float4 Mist_IntegrateRay(float3 rayOrigin, float3 rayDir, float sceneDist, float2 screenUV)
{
    Light sun = GetMainLight();
    float3 globalColor = _MistGlobalColor.rgb;
    bool heatmap = _MistDebugParams.x == 6.0;
    float3 size = float3(_MistFieldDomainParams.w, _MistFieldVerticalBounds.y - _MistFieldVerticalBounds.x,
        _MistFieldHeightParams.x);
    #if defined(MIST_MESH)
        size.y = _MistFieldHeightParams.z;
    #endif
    VolumeSpace space = Volume_CreateSpace(_MistFieldDomainParams.xyz, size, float4(0,0,0,1));
    RayStepRay world;
    world.origin = rayOrigin;
    world.direction = rayDir;
    world.distanceRange = float2(0.0, sceneDist);
    float2 globalHit = Mist_GlobalInterval(world);
    RayStepRay ray = Volume_LocalRay(space, world);
    float2 interval;
    bool hit = Mist_Interval(ray, space, screenUV, interval);
    VolumeResult result = Volume_Empty();
    if (!hit || _MistFieldValid <= 0.5)
    {
        if (heatmap) return float4(0, 0, 0, 1);
        Volume_IntegrateStep(result, globalColor, Mist_GlobalDepth(world, globalHit, world.distanceRange));
        return float4(result.radiance, result.transmittance);
    }

    int steps = Mist_StepCount((interval.y - interval.x) / space.size.y);
    if (heatmap)
    {
        float ratio = saturate(steps / 12.0);
        return float4(ratio, 1.0 - ratio, saturate((steps - 12) / 52.0), 1.0);
    }

    Volume_IntegrateStep(result, globalColor, Mist_GlobalDepth(world, globalHit, float2(0, interval.x)));
    VolumeSamplingParams shape = (VolumeSamplingParams)0;
    shape.frequency = _MistNoiseParams.x;
    shape.threshold = _MistNoiseParams.y;
    shape.tapCount = _TextureTaps;
    shape.scrollA = _MistScrollA;
    shape.scrollB = _MistScrollB;
    shape.scrollC = _MistScrollC.xy;
    shape.detailBias = _MistScrollC.z;
    VolumeLightingParams lighting = Mist_Lighting();
    VolumeLight source = Volume_PrepareLight(lighting, ray.direction, sun.direction,
        sun.color, unity_AmbientGround.rgb, unity_AmbientSky.rgb);

    // The shell allocates its full step budget to the visible segment.
    VolumeMarch march;
    float jitter = Mist_RayJitter(screenUV, (interval.y - interval.x) / steps, steps, size.y, shape.frequency);
    if (Volume_BeginMarch(interval, ray.distanceRange, steps, jitter, march))
    {
        [loop]
        for (int i = 0; i < march.stepCount; ++i)
        {
            float t, remaining;
            if (!Volume_TakeStep(march, result.transmittance, 0.01, t, remaining)) break;
            // Full detail through 0.4 texture cycles, then fade one octave per distance doubling.
            // Use the same footprint for the eye and its light probe, independent of the shell exit.
            float lod = max(1.0, 4.0 - log2(max(1.0, t * shape.frequency * 2.5)));
            float3 p = RayStep_Position(ray, t);
            VolumeSample local = Mist_SampleLocalDensity(p, space, shape, lod, lighting.softness);
            // Integrate the exact global overlap per stratum, even for a thin second layer.
            float start = interval.x + i * march.stride;
            float outer = Mist_GlobalDepth(world, globalHit, float2(start, start + march.stride)) / march.stride;
            float extinction = local.density + outer;
            if (extinction <= 1e-5) continue;

            float3 scatter = outer * globalColor;
            [branch]
            if (local.density > 0.0)
            {
                VolumeSample probe = Mist_SampleLocalDensity(p + source.probeOffsetOS, space, shape, lod, lighting.softness);
                float occlusion = 1.0 - exp(-probe.density * lighting.lightDistance);
                scatter += local.density * Volume_Radiance(lighting, source, local.height01, occlusion);
            }
            // The jittered point represents its full stratum, including the last one.
            Volume_IntegrateStep(result, scatter / extinction, extinction * march.stride);
        }
    }

    if (result.transmittance > 0.01 && sceneDist > interval.y)
        Volume_IntegrateStep(result, globalColor, Mist_GlobalDepth(world, globalHit, float2(interval.y, sceneDist)));
    return float4(result.radiance, result.transmittance);
}

#endif // MISTINTEGRATION_HLSL_INCLUDED
