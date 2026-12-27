// ════════════════════════════════════════════════════════════
//  MistIntegration — AABB / Mesh, Hash jitter, sculpted 2.5D density & analytic fog
// ════════════════════════════════════════════════════════════
#ifndef MISTINTEGRATION_HLSL_INCLUDED
#define MISTINTEGRATION_HLSL_INCLUDED

// ════════════════════════════════════════════════════════════
//  Mist_GlobalLayer — bind the world-space box and its two inverse-metre coefficients
// ════════════════════════════════════════════════════════════
VolumeHeightLayer Mist_GlobalLayer(RayStepRay ray)
{
    return Volume_HeightLayer(ray, _MistGlobalCenter.xyz, _MistGlobalSize.xyz, _MistGlobalCenter.w, _MistGlobalSize.w);
}

// ════════════════════════════════════════════════════════════
//  Mist_EdgeWeight — same rectangular footprint in local sampling and debug views
// ════════════════════════════════════════════════════════════
float Mist_EdgeWeight(float2 uv)
{
    return Volume_EdgeWeight(float3(uv.x, 0.5, uv.y), VOLUME_EDGE_RECTANGLE, _MistNoiseParams.z);
}

// A steady flow converges to a stationary warp. Use the same downhill vector for
// continuous texture transport, fading each UV out before it wraps.
float Mist_TransportDensity(float2 position, float2 uv, float groundY, VolumeSamplingParams shape, float lod)
{
    #if defined(MIST_MESH)
        [branch]
        if (_MistGridOffset.w > 0.0)
        {
            float2 dx = float2(_MistFieldTexelParams.y, 0);
            float2 neighbor = float2(
                _MistGroundHeightTex.SampleLevel(sampler_MistGroundHeightTex, uv + dx, 0),
                _MistGroundHeightTex.SampleLevel(sampler_MistGroundHeightTex, uv + dx.yx, 0));
            float2 slope = Mist_DownhillGradient(groundY, neighbor,
                float2(_MistFieldTexelParams.z, _MistFieldHeightParams.y), _MistFieldVerticalBounds.z);
            [branch]
            if (any(slope != 0.0))
            {
                // Stagger the crossfade by world height. Both phases travel downhill.
                float2 travel = Fluid_LimitDisplacement(slope * _MistGridOffset.w, 12.0);
                float2 phase = frac(_MistGridOffset.z + groundY * 0.04 + float2(0, 0.5)) - 0.5;
                float a = Volume_TextureDensity(TEXTURE2D_ARGS(_MistDensityTexture, sampler_MistDensityTexture),
                    position - travel * phase.x, shape, lod);
                float b = Volume_TextureDensity(TEXTURE2D_ARGS(_MistDensityTexture, sampler_MistDensityTexture),
                    position - travel * phase.y, shape, lod);
                return lerp(a, b, smoothstep(0.0, 0.5, abs(phase.x)));
            }
        }
    #endif
    return Volume_TextureDensity(TEXTURE2D_ARGS(_MistDensityTexture, sampler_MistDensityTexture), position, shape, lod);
}

// ════════════════════════════════════════════════════════════
//  Mist_SampleLocalDensity — query terrain independently at the eye and light samples.
//  Local coordinates are in metres, with Y relative to the field anchor.
// ════════════════════════════════════════════════════════════
VolumeSample Mist_SampleLocalDensity(float3 p, VolumeSpace space, VolumeSamplingParams shape, float lod)
{
    VolumeSample value = (VolumeSample)0;
    float2 uv = Volume_UVW(p, space.size).xz;
    value.edgeFade = Mist_EdgeWeight(uv);
    if (value.edgeFade <= 0.0)
        return value;

    float worldY = p.y + space.anchorWS.y;
    if (worldY < _MistFieldVerticalBounds.x || worldY > _MistFieldVerticalBounds.y) return value;
    float4 state = _MistStateTex.SampleLevel(sampler_MistStateTex, uv, 0);
    float groundY = 0;
    #if defined(MIST_MESH)
        groundY = _MistGroundHeightTex.SampleLevel(sampler_MistGroundHeightTex, uv, 0);
        float ground = groundY - space.anchorWS.y;
        float aboveY = p.y - ground;
        if (aboveY <= -0.25) return value;
        float3 uvw = Volume_GroundUVW(p, space.size, ground + state.b);
        if (uvw.y >= 1.9 + 0.5 * _MistNoiseParams.w) return value;
    #else
        float3 uvw = Volume_UVW(p, space.size);
        if (uvw.y < 0.0 || uvw.y > 1.0) return value;
        groundY = space.anchorWS.y - 0.5 * space.size.y;
    #endif

    // Each obstacle is a solid column. Low obstacles leave the upper layer open.
    [branch]
    if (_MistObstacle > 0.0)
    {
        float obstacleTop = _MistObstacleHeightTex.SampleLevel(sampler_MistObstacleHeightTex, uv, 0);
        float blocked = Mist_Blockage(obstacleTop, groundY, space.size.y);
        if (blocked >= 1.0 || (blocked > 0.0 && worldY <= obstacleTop))
        {
            if (_MistObstacle >= 1.0) return value;
            value.edgeFade *= 1.0 - _MistObstacle;
        }
    }
    float2 texturePosition = p.xz + _MistGridOffset.xy;
    [branch]
    if (_MistDensityParams.y > 0.5)
    {
        // Use geometric height before billow to avoid feeding the warped noise back into its UV.
        float4 offsets = SAMPLE_TEXTURE2D_LOD(_MistDisplacement, sampler_LinearClamp, uv, 0);
        float2 deltaXZ = lerp(offsets.xy, offsets.zw, smoothstep(0.0, 1.0, uvw.y));
        texturePosition -= Fluid_LimitDisplacement(deltaXZ, 3.0);
    }
    float noise = Mist_TransportDensity(texturePosition, uv, groundY, shape, lod);
    noise = saturate(noise + state.a * 0.18);
    #if defined(MIST_MESH)
        // The billow only displaces the ground-relative profile, never the sample density.
        float billow = smoothstep(shape.threshold, max(shape.threshold + 1e-5, min(1.0, shape.threshold + 0.3)), noise);
        float relativeHeight = uvw.y - (billow - 0.5) * _MistNoiseParams.w;
        float cutoff = (1.0 - smoothstep(0.75, 1.9, relativeHeight)) * smoothstep(-0.25, 0.15, aboveY);
        float decay = Volume_HeightDecay(relativeHeight * space.size.y, _MistFieldHeightParams.w);
    #else
        float relativeHeight = uvw.y;
        float cutoff = 1.0;
        float decay = Volume_HeightDecay(relativeHeight, _MistFieldHeightParams.w);
    #endif
    // Relative wake density follows the local texture and height profile, including light rays.
    float delta = noise * decay * lerp(state.r, state.g, saturate(relativeHeight));
    value = Volume_ShapeSample(noise, decay, delta, relativeHeight, shape.threshold, cutoff * value.edgeFade);
    // A moving pile also increases optical thickness where the shape has
    // saturated. Apply the same bounded response to eye and light samples.
    value.density *= 1.0 + 4.0 * saturate(2.0 * state.r);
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
        interval = Volume_ShellInterval(shell);
        float2 limits = _MistFieldVerticalBounds.xy - space.anchorWS.y;
        if (!RayStep_ClipInterval(ray.origin.y, ray.direction.y, limits, interval)) return false;
    #else
        if (!Volume_BoxInterval(ray, space.size, interval)) return false;
    #endif
    interval = Volume_Overlap(interval, ray.distanceRange);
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
//  Mist_IntegrateRay — analytic outer segments and a ground-aware local march
// ════════════════════════════════════════════════════════════
float4 Mist_IntegrateRay(RayStepRay world, float2 screenUV)
{
    Light sun = GetMainLight();
    float3 globalColor = _MistGlobalColor.rgb;
    bool heatmap = _MistDebugParams.x == 6.0;
    float3 size = float3(_MistFieldDomainParams.w, _MistFieldHeightParams.z, _MistFieldHeightParams.x);
    #if !defined(MIST_MESH)
        size.y = min(size.y, _MistFieldVerticalBounds.y - _MistFieldVerticalBounds.x);
    #endif
    VolumeSpace space = Volume_CreateSpace(_MistFieldDomainParams.xyz, size, float4(0,0,0,1));
    VolumeHeightLayer globalLayer = Mist_GlobalLayer(world);
    RayStepRay ray = Volume_LocalRay(space, world);
    float2 interval;
    bool hit = Mist_Interval(ray, space, screenUV, interval);
    VolumeResult result = Volume_Empty();
    if (!hit || _MistFieldValid <= 0.5)
    {
        if (heatmap) return float4(0, 0, 0, 1);
        Volume_IntegrateStep(result, globalColor, Volume_HeightOpticalDepth(world, globalLayer, world.distanceRange));
        return float4(result.radiance, result.transmittance);
    }

    int steps = Mist_StepCount((interval.y - interval.x) / space.size.y);
    if (heatmap)
    {
        float ratio = saturate(steps / 12.0);
        return float4(ratio, 1.0 - ratio, saturate((steps - 12) / 52.0), 1.0);
    }

    Volume_IntegrateStep(result, globalColor, Volume_HeightOpticalDepth(world, globalLayer, float2(world.distanceRange.x, interval.x)));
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
    if (Volume_BeginAdaptiveMarch(interval, ray.distanceRange, steps, screenUV, space.size.y, shape.frequency, march))
    {
        [loop]
        for (int i = 0; i < march.stepCount; ++i)
        {
            float2 segment;
            float t;
            if (!Volume_TakeStep(march, i, result.transmittance, 0.01, segment, t)) break;
            float lod = Volume_DistanceLOD(t, shape.frequency);
            float3 p = RayStep_Position(ray, t);
            VolumeSample local = Mist_SampleLocalDensity(p, space, shape, lod);
            float probeDensity = 0.0;
            [branch]
            if (local.density > 0.0)
                probeDensity = Mist_SampleLocalDensity(p + source.probeOffsetOS, space, shape, lod).density;

            // The global layer contributes its exact optical depth across this stratum.
            float outer = Volume_HeightOpticalDepth(world, globalLayer, segment);
            Volume_IntegrateSample(result, lighting, source, local, probeDensity, segment.y - segment.x, globalColor, outer);
        }
    }

    if (result.transmittance > 0.01 && world.distanceRange.y > interval.y)
        Volume_IntegrateStep(result, globalColor, Volume_HeightOpticalDepth(world, globalLayer, float2(interval.y, world.distanceRange.y)));
    return float4(result.radiance, result.transmittance);
}

#endif // MISTINTEGRATION_HLSL_INCLUDED
