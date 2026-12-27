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
        float4 _CloudAnchors;
        float4 _CloudEdgeFade;
        float4 _CloudBoundsCenter;
        float4 _CloudBoundsSize;
    CBUFFER_END

    float3 ReconstructWorldPos(float2 uv, float rawDepth)
    {
        #if !UNITY_REVERSED_Z
            rawDepth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, rawDepth);
        #endif
        return ComputeWorldSpacePosition(uv, rawDepth, UNITY_MATRIX_I_VP);
    }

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
        float3 origin = GetCameraPositionWS();
        float3 delta = ReconstructWorldPos(uv, rawDepth) - origin;
        float sceneDistance = length(delta);
        if (!(sceneDistance > 1e-5) || !isfinite(sceneDistance)) return false;
        // Normalize by the same scene depth used for clipping, preserving SSC's sampling grid.
        ray.world.origin = origin;
        ray.world.direction = delta / sceneDistance;
        ray.world.distanceRange = float2(0.0, sceneDistance);

        RayStepRay local = ray.world;
        local.origin -= _CloudBoundsCenter.xyz;
        float2 interval;
        bool hit = Volume_BoxInterval(local, _CloudBoundsSize.xyz, interval);
        ray.farDistance = interval.y;
        return hit;
    }

    bool IsSkyDepth(float rawDepth)
    {
        #if UNITY_REVERSED_Z
            return rawDepth <= 0.00001;
        #else
            return rawDepth >= 0.99999;
        #endif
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
            layer.size.y, shape.frequency, march))
            return;

        VolumeLightingParams lighting = SSC_Lighting(second);
        VolumeLight source = Volume_PrepareLight(lighting, layer.rayOS.direction, sun.direction,
            sun.color, unity_AmbientGround.rgb, unity_AmbientSky.rgb);
        [branch]
        if (second)
            Volume_March(TEXTURE2D_ARGS(_Layer2Tex, sampler_Layer2Tex), layer.rayOS, layer.size,
                march, shape, lighting, source, 0.0, result);
        else
            Volume_March(TEXTURE2D_ARGS(_MainTex2D, sampler_MainTex2D), layer.rayOS, layer.size,
                march, shape, lighting, source, 0.0, result);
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
    }
}
