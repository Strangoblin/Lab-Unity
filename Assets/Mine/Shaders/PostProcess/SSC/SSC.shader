Shader "PostProcess/SSC"
{
    Properties
    {
        _BaseColorA ("Base Color", Color) = (1,1,1,1)
        _BaseColorB ("Base Color", Color) = (0,0,0,1)
        _BaseColor2A ("Layer2 Base Color A", Color) = (1,1,1,1)
        _BaseColor2B ("Layer2 Base Color B", Color) = (0,0,0,1)
        _MainTex2D ("Layer 1 Texture", 2D) = "white" {}
        _Layer2Tex ("Layer 2 Texture", 2D) = "white" {}
        _CloudParamA ("Cloud Param A", Vector) = (1,1,1,100)
        _CloudParamB ("Cloud Param B", Vector) = (1,1,1,0.5)
        _Cloud2ParamA ("Layer2 Cloud Param A", Vector) = (1,1,0,100)
        _Cloud2ParamB ("Layer2 Cloud Param B", Vector) = (1,1,1,0.5)
        _Cloud2Middle ("Layer2 Cloud Middle", Range(0,1)) = 0.5
        _Cloud2Threshold ("Layer2 Cloud Threshold", Range(0,1)) = 0.2
        _Cloud2PhaseG ("Layer2 Phase G", Range(-1,1)) = 0.8
        _Cloud2SecondaryScattering ("Layer2 Secondary Scattering", Range(0,2)) = 1.0
        _Cloud2AmbientIntensity ("Layer2 Ambient Intensity", Range(0,2)) = 1.0
        _Cloud2Enabled ("Layer2 Enabled", Float) = 1
        _Scroll1A ("Layer1 Scroll A", Vector) = (0,0,0,0)
        _Scroll1B ("Layer1 Scroll B", Vector) = (0,0,0,0)
        _Scroll1C ("Layer1 Scroll C", Vector) = (0,0,0,0)
        _Scroll2A ("Layer2 Scroll A", Vector) = (0,0,0,0)
        _Scroll2B ("Layer2 Scroll B", Vector) = (0,0,0,0)
        _Scroll2C ("Layer2 Scroll C", Vector) = (0,0,0,0)

        [Header(Cloud Shape)]
        _CloudMiddle ("Cloud Middle", Range(0,1)) = 0.5
        _CloudThreshold ("Cloud Threshold", Range(0,1)) = 0.2

        [Header(Scattering)]
        _PhaseG ("Phase G", Range(-1,1)) = 0.8
        _SecondaryScattering ("Secondary Scattering", Range(0,2)) = 1.0
        _AmbientIntensity ("Ambient Intensity", Range(0,2)) = 1.0

        [Header(Integration)]
        // 光照探针沿光线方向的世界距离。旧实现是 step * 20，而 step 随视线穿过云盒
        // 的长度变化（俯视约 0.3、平视约 7.8），等效距离在 6~156 间漂移。
        // 超过 10 世界单位后探针基本离开层体，画面不再变化，故范围为 0~10。
        _LightDistance ("Layer 1 Light Distance", Range(0,10)) = 10
        // Beer-Lambert 的消光长度：光学厚度 = 密度 * 步长 / softness。越大越柔。
        _Softness ("Layer 1 Softness", Range(0,10)) = 8
        _Cloud2LightDistance ("Layer 2 Light Distance", Range(0,10)) = 10
        _Cloud2Softness ("Layer 2 Softness", Range(0,10)) = 8

        _Count ("Steps per layer", Integer) = 64
        _TextureTaps ("Maximum texture samples", Integer) = 5
        _EdgeErosion ("Edge Erosion", Range(0,1)) = 0
        _FourPointShadow ("Four Point Shadow", Range(0,1)) = 0
        _CloudAnchors ("Layer centers XZ", Vector) = (0,0,0,0)
        _CloudEdgeFade ("Layer edge fades", Vector) = (0.5,0.5,0,0)
        _CloudBoundsCenter ("Union center", Vector) = (0,100,0,0)
        _CloudBoundsSize ("Union size", Vector) = (1,1,1,0)
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Filtering.hlsl"
    #include "Assets/Mine/Special/HLSL/CustomProcessor.hlsl"
    #include "Assets/Mine/Special/HLSL/MathProcessor.hlsl"

    #include "Assets/Mine/Special/HLSL/VolumeProcessor.hlsl"

    TEXTURE2D(_MainTex2D);
    SAMPLER(sampler_MainTex2D);
    TEXTURE2D(_Layer2Tex);
    SAMPLER(sampler_Layer2Tex);
    TEXTURE2D_X(_SSCTex);
    TEXTURE2D(_SSCErosion);
    TEXTURE2D(_SSCColumns); // RG 两层的覆盖密度，BA 两层的邻域高度（米）

    CBUFFER_START(UnityPerMaterial)
        float4 _BaseColorA;
        float4 _BaseColorB;
        float4 _CloudParamA;
        float4 _CloudParamB;
        float4 _BaseColor2A;
        float4 _BaseColor2B;
        float4 _Cloud2ParamA;
        float4 _Cloud2ParamB;
        float4 _SSCTextureSize;
        float _SSCDownsample;
        float _CloudMiddle;
        float _CloudThreshold;
        float _PhaseG;
        float _SecondaryScattering;
        float _AmbientIntensity;
        float _Cloud2Middle;
        float _Cloud2Threshold;
        float _Cloud2PhaseG;
        float _Cloud2SecondaryScattering;
        float _Cloud2AmbientIntensity;
        float _Cloud2Enabled;
        float4 _Scroll1A, _Scroll1B, _Scroll1C;
        float4 _Scroll2A, _Scroll2B, _Scroll2C;
        float _LightDistance;
        float _Softness;
        float _Cloud2LightDistance;
        float _Cloud2Softness;
        int _Count;
        int _TextureTaps;
        float _EdgeErosion;
        float _FourPointShadow;
        float4 _CloudAnchors;
        float4 _CloudEdgeFade;
        float4 _CloudBoundsCenter;
        float4 _CloudBoundsSize;
    CBUFFER_END

    struct SSCRay
    {
        RayStepRay world;
        float farDistance;
    };

    // ════════════════════════════════════════════════════════════
    //  CloudRayBounds — 与镜面 GI 共用 CPU 计算的云层并集包围盒
    // ════════════════════════════════════════════════════════════
    bool CloudRayBounds(float2 uv, float rawDepth, out SSCRay ray)
    {
        ray = (SSCRay)0;
        float3 positionWS = Volume_WorldPosition(uv, rawDepth, 0.0, UNITY_MATRIX_I_VP);
        if (!Volume_PerspectiveRay(GetCameraPositionWS(), positionWS, ray.world)) return false;

        float2 interval;
        bool hit = Volume_BoxInterval(ray.world, _CloudBoundsCenter.xyz, _CloudBoundsSize.xyz, interval);
        ray.farDistance = interval.y;
        return hit;
    }

    bool IsSkyDepth(float rawDepth)
    {
        return Volume_IsSkyDepth(rawDepth, 1e-5);
    }

    float CloudDepthWeight(float centerRawDepth, float sampleRawDepth, float centerEyeDepth)
    {
        bool centerIsSky = IsSkyDepth(centerRawDepth);
        bool sampleIsSky = IsSkyDepth(sampleRawDepth);
        if (centerIsSky || sampleIsSky)
        {
            return centerIsSky == sampleIsSky ? 1.0 : 0.0;
        }

        float sigma = max(0.01, 0.02 * centerEyeDepth);
        float sampleEyeDepth = LinearEyeDepth(sampleRawDepth, _ZBufferParams);
        return exp2(-abs(sampleEyeDepth - centerEyeDepth) / sigma);
    }

    struct SSCLayer
    {
        RayStepRay rayOS;
        float3 size;
        float2 interval;
        float entry;
    };

    // ════════════════════════════════════════════════════════════
    //  SSC_Layer — 每层只求交一次，方向角只决定纹理滚动方向
    // ════════════════════════════════════════════════════════════
    SSCLayer SSC_Layer(RayStepRay ray, float2 anchorXZ, float height, float3 size)
    {
        VolumeSpace space = Volume_CreateSpace(float3(anchorXZ.x, height, anchorXZ.y), size, float4(0,0,0,1));
        SSCLayer layer;
        layer.size = space.size;
        layer.rayOS = Volume_LocalRay(space, ray);
        bool hit = Volume_BoxInterval(layer.rayOS, space.size, layer.interval);
        layer.entry = hit ? max(layer.interval.x, ray.distanceRange.x) : 1e30;
        return layer;
    }

    // ════════════════════════════════════════════════════════════
    //  SSC_Shape — 保留每 256 米一个纹理周期的旧 scale 约定
    // ════════════════════════════════════════════════════════════
    VolumeSamplingParams SSC_Shape(bool second)
    {
        VolumeSamplingParams shape;
        shape.frequency = (second ? _Cloud2ParamA.x : _CloudParamA.x) / 256.0;
        shape.thickness = second ? _Cloud2ParamB.w : _CloudParamB.w;
        shape.middle = saturate(second ? _Cloud2Middle : _CloudMiddle);
        shape.threshold = saturate(second ? _Cloud2Threshold : _CloudThreshold);
        shape.edgeMode = VOLUME_EDGE_CIRCLE;
        shape.edgeFade = second ? _CloudEdgeFade.y : _CloudEdgeFade.x;
        shape.tapCount = _TextureTaps;
        shape.scrollA = second ? _Scroll2A : _Scroll1A;
        shape.scrollB = second ? _Scroll2B : _Scroll1B;
        shape.scrollC = second ? _Scroll2C.xy : _Scroll1C.xy;
        shape.detailBias = second ? _Scroll2C.z : _Scroll1C.z;
        return shape;
    }

    // ════════════════════════════════════════════════════════════
    //  XZ 列场 — 固定频段决定轮廓，平滑高度权重时保留原始覆盖范围
    // ════════════════════════════════════════════════════════════
    // 侵蚀只读第 3–5 个频段，不参与覆盖密度、邻域高度或步长计算。
    float SSC_ErosionMask(TEXTURE2D_PARAM(tex, samp), float2 p, VolumeSamplingParams shape)
    {
        [branch]
        if (_EdgeErosion <= 0.0 || shape.tapCount < 3 || shape.detailBias <= -1.0)
            return 1.0;

        float2 uv = p * shape.frequency * 2.02 * 2.23;
        float sum = 4.0 * SAMPLE_TEXTURE2D_LOD(tex, samp, uv + shape.scrollB.xy, 0).r;
        float weight = 4.0;
        [branch]
        if (shape.tapCount >= 4)
        {
            uv *= 2.41;
            sum += 2.0 * SAMPLE_TEXTURE2D_LOD(tex, samp, uv + shape.scrollB.zw, 0).r;
            weight += 2.0;
        }
        [branch]
        if (shape.tapCount >= 5)
        {
            sum += SAMPLE_TEXTURE2D_LOD(tex, samp, uv * 2.62 + shape.scrollC, 0).r;
            weight += 1.0;
        }
        float noise = saturate((sum / weight - 0.08) / 0.24);
        return lerp(1.0, noise, saturate(1.0 + shape.detailBias));
    }

    float2 SSC_Column(TEXTURE2D_PARAM(tex, samp), float2 uv, float2 size, bool second, out float erosion)
    {
        VolumeSamplingParams shape = SSC_Shape(second);
        float2 p = (uv - 0.5) * abs(size);
        float d = Volume_TextureDensity(TEXTURE2D_ARGS(tex, samp), p, shape, 4.0);
        erosion = SSC_ErosionMask(TEXTURE2D_ARGS(tex, samp), p, shape);
        // 由旧版 thickness = 0.5 的阈值剖面反解列厚。Thickness 仍负责局部密度剖面。
        float ratio = shape.threshold / max(d, 1e-5);
        return float2(d, d > shape.threshold ? saturate(1.0 - ratio * ratio) : 0.0);
    }

    void Frag_Columns(Varyings input, out float4 columns : SV_Target0, out float2 erosion : SV_Target1)
    {
        columns = 0;
        erosion = 1;
        columns.rb = SSC_Column(TEXTURE2D_ARGS(_MainTex2D, sampler_MainTex2D),
            input.texcoord, _CloudParamB.xz, false, erosion.x);
        if (_Cloud2Enabled > 0.5)
            columns.ga = SSC_Column(TEXTURE2D_ARGS(_Layer2Tex, sampler_Layer2Tex),
                input.texcoord, _Cloud2ParamB.xz, true, erosion.y);
    }

    // 可分离高斯，采样偏移按米换算到各层 UV。五次双线性读取近似 σ = 1.75 m。
    float SSC_BlurHeight(float2 uv, float2 axis, float2 size, float center, int channel)
    {
        float2 stepUV = axis * 1.05 / max(abs(size), 1e-5);
        float sum = center * 0.227027;
        [unroll]
        for (int signIndex = -1; signIndex <= 1; signIndex += 2)
        {
            float2 offset = stepUV * signIndex;
            sum += 0.316216 * SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv + offset * 1.384615, 0)[channel];
            sum += 0.0702705 * SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv + offset * 3.230769, 0)[channel];
        }
        return sum;
    }

    float4 SSC_BlurColumns(float2 uv, float2 axis)
    {
        float4 columns = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0);
        columns.b = SSC_BlurHeight(uv, axis, _CloudParamB.xz, columns.b, 2);
        if (_Cloud2Enabled > 0.5)
            columns.a = SSC_BlurHeight(uv, axis, _Cloud2ParamB.xz, columns.a, 3);
        return columns;
    }

    float4 Frag_HeightX(Varyings input) : SV_Target { return SSC_BlurColumns(input.texcoord, float2(1, 0)); }
    float4 Frag_HeightZ(Varyings input) : SV_Target
    {
        float4 columns = SSC_BlurColumns(input.texcoord, float2(0, 1));
        // 两方向滤波完成后再映射到米。弱列连续收至零，强列逐渐变平，满密度为 15 m。
        float2 support = columns.ba;
        columns.ba = min(abs(float2(_CloudParamB.y, _Cloud2ParamB.y)), 18.75 * support / (0.25 + support));
        return columns;
    }

    // ════════════════════════════════════════════════════════════
    //  SSC_Sample — 每层共用固定峰位，邻域只决定局部厚度。观察点与光探针共用。
    // ════════════════════════════════════════════════════════════
    float SSC_ErodeProfile(float profile, float radius, float2 uv, bool second)
    {
        float2 mask = SAMPLE_TEXTURE2D_LOD(_SSCErosion, sampler_LinearClamp, uv, 0).rg;
        float cut = min(0.99999, _EdgeErosion * (1.0 - (second ? mask.y : mask.x)));
        float shell = profile * radius;
        float carved = saturate((shell - cut) / (1.0 - cut));
        return profile * carved / max(shell, 1e-5);
    }

    VolumeSample SSC_Sample(float3 p, float3 size, VolumeSamplingParams shape, float lod, bool second)
    {
        VolumeSample value = (VolumeSample)0;
        float3 uvw = Volume_UVW(p, size);
        float4 columns = SAMPLE_TEXTURE2D_LOD(_SSCColumns, sampler_LinearClamp, uvw.xz, 0);
        float2 column = second ? columns.ga : columns.rb;
        float coverage = saturate((column.x - shape.threshold) / 0.04);
        float radius = sqrt(coverage * (2.0 - coverage));
        float span = column.y * radius;
        float peakY = (shape.middle - 0.5) * size.y;
        float fromPeak = p.y - peakY;
        if (span <= 1e-5 || fromPeak <= -shape.middle * span || fromPeak >= (1.0 - shape.middle) * span)
            return value;

        float localY = shape.middle + fromPeak / span;
        float profile = Volume_HeightProfile(localY, shape.middle, shape.thickness);
        [branch]
        if (_EdgeErosion > 0.0 && shape.tapCount >= 3 && shape.detailBias > -1.0)
        {
            profile = SSC_ErodeProfile(profile, radius, uvw.xz, second);
            if (profile <= 0.0) return value;
        }

        // 远距离只衰减内部细节，不再用高度衰减后的密度硬裁一次轮廓。
        float density = column.x;
        [branch]
        if (lod < shape.tapCount - 1 && shape.detailBias > -1.0)
        {
            float detail = second
                ? Volume_TextureDensity(TEXTURE2D_ARGS(_Layer2Tex, sampler_Layer2Tex), p.xz, shape, lod)
                : Volume_TextureDensity(TEXTURE2D_ARGS(_MainTex2D, sampler_MainTex2D), p.xz, shape, lod);
            density = lerp(density, detail, saturate(shape.tapCount - 1 - lod));
        }
        float edge = Volume_EdgeWeight(uvw, shape.edgeMode, shape.edgeFade);
        return Volume_ShapeSample(density, profile, 0.0, localY, 0.0, edge);
    }

    // ════════════════════════════════════════════════════════════
    //  SSC_Lighting — 两层独立光照参数，颜色沿用 ShaderLab 的线性转换
    // ════════════════════════════════════════════════════════════
    VolumeLightingParams SSC_Lighting(bool second)
    {
        VolumeLightingParams lighting;
        lighting.baseColorA = second ? _BaseColor2A.rgb : _BaseColorA.rgb;
        lighting.baseColorB = second ? _BaseColor2B.rgb : _BaseColorB.rgb;
        lighting.phaseG = second ? _Cloud2PhaseG : _PhaseG;
        lighting.secondaryScattering = second ? _Cloud2SecondaryScattering : _SecondaryScattering;
        lighting.ambientIntensity = second ? _Cloud2AmbientIntensity : _AmbientIntensity;
        lighting.lightDistance = second ? _Cloud2LightDistance : _LightDistance;
        lighting.softness = second ? _Cloud2Softness : _Softness;
        return lighting;
    }

    // 只混合光线上的密度，观察射线的采样位置、步数和透射率积分保持不变。
    float SSC_ShadowDensity(float3 p, float3 offset, float3 size, VolumeSamplingParams shape, float lod, bool second)
    {
        float endpoint = SSC_Sample(p + offset, size, shape, lod, second).density;
        [branch]
        if (_FourPointShadow <= 0.0 || dot(offset, offset) <= 0.0) return endpoint;

        float sum = endpoint;
        [loop]
        for (int j = 1; j < 4; ++j)
        {
            float3 q = p + offset * (0.25 * j);
            sum += SSC_Sample(q, size, shape, lod, second).density;
        }
        return lerp(endpoint, 0.25 * sum, _FourPointShadow);
    }

    // ════════════════════════════════════════════════════════════
    //  SSC_MarchLayer — 绑定当前层的循环纹理，传递前层的散射和透射率
    // ════════════════════════════════════════════════════════════
    void SSC_MarchLayer(SSCLayer layer, bool second, Light sun, float2 screenUV, inout VolumeResult result)
    {
        if (layer.entry == 1e30 || result.transmittance <= 0.0)
            return;

        VolumeSamplingParams shape = SSC_Shape(second);
        VolumeMarch march;
        if (!Volume_BeginAdaptiveMarch(layer.interval, layer.rayOS.distanceRange, _Count, screenUV,
            min(layer.size.y, 1.75), shape.frequency, march))
            return;

        VolumeLightingParams lighting = SSC_Lighting(second);
        VolumeLight source = Volume_PrepareLight(lighting, layer.rayOS.direction, sun.direction,
            sun.color, unity_AmbientGround.rgb, unity_AmbientSky.rgb);
        [loop]
        for (int i = 0; i < march.stepCount; ++i)
        {
            float2 segment;
            float distance;
            if (!Volume_TakeStep(march, i, result.transmittance, 0.0, segment, distance))
                break;
            float3 p = RayStep_Position(layer.rayOS, distance);
            float lod = Volume_DistanceLOD(distance, shape.frequency);
            VolumeSample value = SSC_Sample(p, layer.size, shape, lod, second);
            [branch]
            if (value.density > 0.0)
            {
                float shadow = SSC_ShadowDensity(p, source.probeOffsetOS, layer.size, shape, lod, second);
                Volume_IntegrateSample(result, lighting, source, value, shadow, segment.y - segment.x, 0.0, 0.0);
            }
        }
    }

    // ════════════════════════════════════════════════════════════
    //  IntegrateCloud — 按最近入口排序，SSC 对外输出预乘颜色与覆盖率
    // ════════════════════════════════════════════════════════════
    float4 IntegrateCloud(RayStepRay ray, float2 screenUV)
    {
        Light sun = GetMainLight();
        VolumeResult result = Volume_Empty();
        SSCLayer first = SSC_Layer(ray, _CloudAnchors.xy, _CloudParamA.w, _CloudParamB.xyz);
        SSCLayer second = (SSCLayer)0;
        bool hasSecond = _Cloud2Enabled > 0.5;
        if (hasSecond)
            second = SSC_Layer(ray, _CloudAnchors.zw, _Cloud2ParamA.w, _Cloud2ParamB.xyz);

        bool secondNearer = hasSecond && second.entry < first.entry;
        if (secondNearer) SSC_MarchLayer(second, true, sun, screenUV, result);
        SSC_MarchLayer(first, false, sun, screenUV, result);
        if (hasSecond && !secondNearer) SSC_MarchLayer(second, true, sun, screenUV, result);
        return float4(result.radiance, saturate(1.0 - result.transmittance));
    }

    // ════════════════════════════════════════════════════════════
    //  EvaluateCloud — AABB 全屏路径：解析求交后调用共享积分
    // ════════════════════════════════════════════════════════════
    float4 EvaluateCloud(float2 uv)
    {
        SSCRay ray = (SSCRay)0;
        if (!CloudRayBounds(uv, SampleSceneDepth(uv), ray))
        {
            return 0.0;
        }
        return IntegrateCloud(ray.world, uv);
    }

    half4 Frag_SSC(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        return EvaluateCloud(input.texcoord);
    }

    // 非负三次 B-spline 同时重建预乘 RGB 与覆盖率，不产生边缘振铃。
    // 天空中心的深度权重严格为 0/1，压入 16 位掩码，避免 16 个浮点跨分支存活。
    uint SSCReadSkyMask(float2 basePixel)
    {
        uint mask = 0u;
        [unroll]
        for (int y = 0; y < 4; ++y)
        {
            [unroll]
            for (int x = 0; x < 4; ++x)
            {
                float2 pixel = clamp(basePixel + float2(x - 1, y - 1), 0.0, _SSCTextureSize.zw - 1.0);
                float2 uv = (pixel + 0.5) * _SSCTextureSize.xy;
                if (IsSkyDepth(SampleSceneDepth(uv)))
                    mask |= 1u << (y * 4 + x);
            }
        }
        return mask;
    }

    float4 SSCSampleSkyBicubic(
        float2 basePixel, float2 weight0, float2 weight1, float2 weight2, float2 weight3)
    {
        // Core BSpline3 weights are grouped into two adjacent pairs per axis.
        // This is the four-bilinear-tap identity used by Core BicubicFilter;
        // explicit vectors retain the existing grid and avoid local out arrays.
        float2 pair0 = weight0 + weight1;
        float2 pair1 = weight2 + weight3;
        float2 pixel0 = basePixel - 1.0 + weight1 / pair0;
        float2 pixel1 = basePixel + 1.0 + weight3 / pair1;
        float2 minUV = _SSCTextureSize.xy * 0.5;
        float2 maxUV = 1.0 - minUV;
        float2 uv0 = clamp((pixel0 + 0.5) * _SSCTextureSize.xy, minUV, maxUV);
        float2 uv1 = clamp((pixel1 + 0.5) * _SSCTextureSize.xy, minUV, maxUV);

        float4 sample00 = SAMPLE_TEXTURE2D_X_LOD(
            _SSCTex, sampler_LinearClamp,
            UnityStereoTransformScreenSpaceTex(float2(uv0.x, uv0.y)), 0);
        float4 sample10 = SAMPLE_TEXTURE2D_X_LOD(
            _SSCTex, sampler_LinearClamp,
            UnityStereoTransformScreenSpaceTex(float2(uv1.x, uv0.y)), 0);
        float4 sample01 = SAMPLE_TEXTURE2D_X_LOD(
            _SSCTex, sampler_LinearClamp,
            UnityStereoTransformScreenSpaceTex(float2(uv0.x, uv1.y)), 0);
        float4 sample11 = SAMPLE_TEXTURE2D_X_LOD(
            _SSCTex, sampler_LinearClamp,
            UnityStereoTransformScreenSpaceTex(float2(uv1.x, uv1.y)), 0);

        // Normalize all four channels together, matching the slow reconstruction.
        float totalWeight = (pair0.x + pair1.x) * (pair0.y + pair1.y);
        float4 result = float4(0.0, 0.0, 0.0, 0.0);
        result = sample00 * pair0.x * pair0.y + sample10 * pair1.x * pair0.y
            + sample01 * pair0.x * pair1.y + sample11 * pair1.x * pair1.y;
        result /= totalWeight;
        return result;
    }

    float4 ReconstructCloud(float2 uv, float rawDepth, SSCRay centerRay, float backgroundRadiance)
    {
        float4 result = float4(0.0, 0.0, 0.0, 0.0);
        if (_SSCDownsample < 0.5)
        {
            result = SAMPLE_TEXTURE2D_X_LOD(
                _SSCTex, sampler_PointClamp, UnityStereoTransformScreenSpaceTex(uv), 0);
        }
        else
        {
            float2 sourcePixel = uv * _SSCTextureSize.zw - 0.5;
            float2 basePixel = floor(sourcePixel);
            float2 inverseFraction = 1.0 - frac(sourcePixel);
            float2 weight0 = BSpline3Leftmost(inverseFraction);
            float2 weight1 = BSpline3MiddleLeft(inverseFraction);
            float2 weight2 = BSpline3MiddleRight(inverseFraction);
            float2 weight3 = BSpline3Rightmost(inverseFraction);
            float4 weightsX = float4(weight0.x, weight1.x, weight2.x, weight3.x);
            float4 weightsY = float4(weight0.y, weight1.y, weight2.y, weight3.y);
            // 只有普通亮度的天空才尝试四次双线性重建；HDR 保留原精细路径。
            bool skyCenter = IsSkyDepth(rawDepth);
            bool testSkyMask = skyCenter && backgroundRadiance <= 1.0;
            uint skyMask = 0u;
            [branch]
            if (testSkyMask)
                skyMask = SSCReadSkyMask(basePixel);
            [branch]
            if (testSkyMask && skyMask == 65535u)
            {
                result = SSCSampleSkyBicubic(basePixel, weight0, weight1, weight2, weight3);
            }
            else
            {
                float centerEyeDepth = LinearEyeDepth(rawDepth, _ZBufferParams);
                float4 accumulated = 0.0;
                float totalWeight = 0.0;
                bool incompatibleDepth = false;
                [unroll]
                for (int y = 0; y < 4; ++y)
                {
                    [unroll]
                    for (int x = 0; x < 4; ++x)
                    {
                        float2 samplePixel = clamp(
                            basePixel + float2(x - 1, y - 1), 0.0, _SSCTextureSize.zw - 1.0);
                        float2 sampleUV = (samplePixel + 0.5) * _SSCTextureSize.xy;
                        float depthWeight = 0.0;
                        [branch]
                        if (testSkyMask)
                            depthWeight = (float)((skyMask >> (y * 4 + x)) & 1u);
                        else
                            depthWeight = CloudDepthWeight(rawDepth, SampleSceneDepth(sampleUV), centerEyeDepth);
                        incompatibleDepth = incompatibleDepth || depthWeight < 0.5;
                        float weight = weightsX[x] * weightsY[y] * depthWeight;
                        float4 sampleCloud = SAMPLE_TEXTURE2D_X_LOD(
                            _SSCTex, sampler_PointClamp, UnityStereoTransformScreenSpaceTex(sampleUV), 0);
                        accumulated += sampleCloud * weight;
                        totalWeight += weight;
                    }
                }
                if (totalWeight <= 0.0001
                    || (centerRay.world.distanceRange.y < centerRay.farDistance && incompatibleDepth))
                    result = EvaluateCloud(uv);
                else
                    result = accumulated / totalWeight;
            }
        }
        return result;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_Composite — 预乘 alpha 合成
    //  cloudColor.rgb 已含覆盖率权重，不能再乘一次 alpha；
    //  正确形式：scene * (1 - a) + premultipliedCloud.rgb。
    // ════════════════════════════════════════════════════════════
    half4 Frag_Composite(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float2 uv = input.texcoord;
        float4 sceneColor = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, uv);
        float rawDepth = SampleSceneDepth(uv);
        SSCRay ray = (SSCRay)0;
        if (!CloudRayBounds(uv, rawDepth, ray))
        {
            return sceneColor;
        }

        float3 sceneMagnitude = abs(sceneColor.rgb);
        float backgroundRadiance = max(max(sceneMagnitude.r, sceneMagnitude.g), sceneMagnitude.b);
        float4 cloudColor = ReconstructCloud(uv, rawDepth, ray, backgroundRadiance);
        float alpha = saturate(cloudColor.a);
        float3 composited = sceneColor.rgb * (1.0 - alpha) + cloudColor.rgb;
        return half4(composited, sceneColor.a);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" }
        LOD 100
        Blend One Zero
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            Name "SSC"

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_SSC
            ENDHLSL
        }

        Pass
        {
            Name "Composite"

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_Composite
            ENDHLSL
        }

        Pass
        {
            Name "Columns"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_Columns
            ENDHLSL
        }
        Pass
        {
            Name "Height X"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_HeightX
            ENDHLSL
        }
        Pass
        {
            Name "Height Z"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_HeightZ
            ENDHLSL
        }
    }
}
