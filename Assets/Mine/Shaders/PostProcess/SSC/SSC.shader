Shader "PostProcess/SSC"
{
    Properties
    {
        _BaseColorA ("Base Color", Color) = (1,1,1,1)
        _BaseColorB ("Base Color", Color) = (0,0,0,1)
        _MainTex2D ("Main Texture", 2D) = "white" {}
        _CloudParamA ("Cloud Param A", Vector) = (1,1,1,100)
        _CloudParamB ("Cloud Param B", Vector) = (1,1,1,0.5)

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
        _LightDistance ("Light Distance", Range(0,10)) = 10
        // Beer-Lambert 的消光长度：光学厚度 = 密度 * 步长 / softness。越大越柔。
        _Softness ("Softness", Range(0,10)) = 8

        _Jitter ("Jitter", Float) = 0.5
        _Count ("Count", Int) = 64
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/VolumeRendering.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Filtering.hlsl"
    #include "Assets/Mine/Special/HLSL/ScreenSpace/DeclareCustomTexture.hlsl"
    #include "Assets/Mine/Special/HLSL/Math/HashFunction.hlsl"
    #include "Assets/Mine/Special/HLSL/Math/SDF.hlsl"

    TEXTURE2D_X(_MainTex2D);
    SAMPLER(sampler_MainTex2D);
    TEXTURE2D_X(_SSCTex);

    CBUFFER_START(UnityPerMaterial)
        float4 _BaseColorA;
        float4 _BaseColorB;
        float4 _CloudParamA;
        float4 _CloudParamB;
        float4 _SSCTextureSize;
        float _SSCDownsample;
        float _CloudMiddle;
        float _CloudThreshold;
        float _PhaseG;
        float _SecondaryScattering;
        float _AmbientIntensity;
        float _LightDistance;
        float _Softness;
        float _Jitter;
        int _Count;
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
        float3 cameraPosWS;
        float3 directionWS;
        float nearDistance;
        float farDistance;
        float sceneDistance;
    };

    // 积分与全分辨率合成共用同一可见云段，避免低分辨率遮挡扩散到前景。
    bool CloudRayBounds(float2 uv, float rawDepth, out SSCRay ray)
    {
        ray = (SSCRay)0;
        ray.cameraPosWS = GetCameraPositionWS();
        float3 rayLengthWS = ReconstructWorldPos(uv, rawDepth) - ray.cameraPosWS;
        ray.sceneDistance = length(rayLengthWS);
        ray.directionWS = rayLengthWS / max(ray.sceneDistance, 0.00001);

        float3 cloudPositionWS = float3(0.0, _CloudParamA.w, 0.0);
        float3 halfSize = _CloudParamB.xyz * 0.5;
        float3 inverseDirectionWS = 1.0 / ray.directionWS;
        float3 tMin = (cloudPositionWS - halfSize - ray.cameraPosWS) * inverseDirectionWS;
        float3 tMax = (cloudPositionWS + halfSize - ray.cameraPosWS) * inverseDirectionWS;
        float3 t1 = min(tMin, tMax);
        float3 t2 = max(tMin, tMax);
        ray.nearDistance = max(max(t1.x, t1.y), t1.z);
        ray.farDistance = min(min(t2.x, t2.y), t2.z);
        return min(ray.farDistance, ray.sceneDistance) > max(ray.nearDistance, 0.0);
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

    // 单一噪声路径：XZ 平面上的 2D 循环纹理，R 通道。
    float Noise(float3 positionWS)
    {
        float2 uv = positionWS.xz / 256.0;
        return _MainTex2D.SampleLevel(sampler_MainTex2D, uv, 0).r;
    }

    // ════════════════════════════════════════════════════════════
    //  DensityLOD — 低频与多层高频按 0.5 混合，各层滚动速度递增
    // ════════════════════════════════════════════════════════════
    float DensityLOD(float3 positionWS, float3 transform, int lod)
    {
        float scale = transform.x;
        float speed = transform.y;
        float rotation = transform.z * 3.14159 / 180.0;
        float3 direction = float3(cos(rotation), 0, sin(rotation));

        float3 pos = positionWS * scale;
        float3 offset = speed * _Time.y * direction * scale;
        float mid = 0.0;
        float amp = 0.5;
        float low = Noise(pos + offset);
        float high = 0.0;

        static const float mul[4] = {2.02, 2.23, 2.41, 2.62};

        [unroll]
        for (int i = 0; i < lod; i++)
        {
            pos *= mul[i];
            offset *= mul[i];
            float layerSpeed = 1.0 + 0.15 * (i + 1);
            mid += amp * Noise(pos + offset * layerSpeed);
            amp *= 0.5;
            high = mid;
        }

        return low * 0.5 + high * 0.5;
    }

    // ════════════════════════════════════════════════════════════
    //  DensityH — 以 middle 为峰值，向上下边界线性衰减
    //  top/bottom 既可以是全局层，也可以是某一列的局部区间。
    //  两者重合时区间退化，max 兜底让剖面对所有高度都归零。
    // ════════════════════════════════════════════════════════════
    float DensityH(float3 positionWS, float3 paramUD, float cloudMiddle, float noiseDensity)
    {
        float top = paramUD.x;
        float bottom = paramUD.y;
        float thickness = paramUD.z;
        float middle = saturate(cloudMiddle);
        float height = saturate((positionWS.y - bottom) / max(top - bottom, 0.000001));

        float leftRange = max(0.00001, middle);
        float rightRange = max(0.00001, 1.0 - middle);

        float density = (height <= middle)
            ? (height / leftRange)
            : ((1.0 - height) / rightRange);

        float power = max(0.00001, 1.0 - thickness);
        return saturate(pow(density, power));
    }

    // ════════════════════════════════════════════════════════════
    //  CalculateDensity — 列密度决定局部云顶，剖面只在局部区间内取值
    //  不做域内早退：光照探针沿光方向偏移后必须完整采样，出层的部分
    //  由剖面自身的 saturate 归零（局部顶之上、层底之下高度权重恒为 0）。
    // ════════════════════════════════════════════════════════════
    float CalculateDensity(float3 positionWS, float3 cloudTrans, float3 paramUD, float cloudMiddle, float cloudThreshold, int lod)
    {
        float2 boundaryPosition = positionWS.xz / max(abs(_CloudParamB.xz) * 0.5, 1e-6);
        const float boundaryFade = 0.5;
        float boundaryDensity = smoothstep(0.0, boundaryFade,
            SDF_Circle(boundaryPosition, 1.0));

        float noiseDensity = DensityLOD(positionWS, cloudTrans, lod);
        float heightDensity = DensityH(positionWS, paramUD, cloudMiddle, noiseDensity);
        float density = noiseDensity * heightDensity;
        if (density < cloudThreshold)
            density = 0.0;
        return saturate(density) * boundaryDensity;
    }

    #define RAYMARCH(COUNT, LOD) \
        { \
        [loop] \
        for (int i = 0; i < COUNT; i++) \
        { \
            if (tCurrent >= tFar || tCurrent >= tScene || Density >= 1.0) \
            { \
                break; \
            } \
             \
            step = min(step, (tFar - tCurrent)); \
            float3 localPosWS = cameraPosWS + rayDirWS * tCurrent; \
            float localDensity = CalculateDensity(localPosWS, cloudTrans, paramUD, cloudMiddle, cloudThreshold, LOD); \
            [branch] \
            if (localDensity > 0.0) \
            { \
                float3 lightPosWS = localPosWS + lightDirWS * lightDistance; \
                float lightDensity = CalculateDensity(lightPosWS, cloudTrans, paramUD, cloudMiddle, cloudThreshold, LOD); \
                float opticalDepth = localDensity * step / softness; \
                float stepAlpha = (1.0 - exp(-opticalDepth)) * (1.0 - Density); \
                float stepShadow = 1.0 - lightDensity; \
                float heightT = saturate((localPosWS.y - cloudBottom) / (cloudTop - cloudBottom)); \
                float3 ambient = lerp(unity_AmbientGround.rgb, unity_AmbientSky.rgb, heightT) * ambientIntensity; \
                float colorWeight = stepShadow * stepShadow * stepShadow; \
                float3 albedo = lerp(_BaseColorB.rgb, _BaseColorA.rgb, colorWeight); \
                float3 directLight = lightColor * stepShadow * phase; \
                float3 scattering = directLight + ambient; \
                Diffuse += scattering * albedo * stepAlpha; \
                Density += stepAlpha; \
            } \
            tCurrent += step; \
        } \
        } \

    // ════════════════════════════════════════════════════════════
    //  EvaluateCloud — 单次 ray march，累积散射辐亮度与不透明度
    //  RGB 已按 stepAlpha 预乘；A 是前向合成后的覆盖率。
    // ════════════════════════════════════════════════════════════
    float4 EvaluateCloud(float2 uv)
    {
        SSCRay ray = (SSCRay)0;
        if (!CloudRayBounds(uv, SampleSceneDepth(uv), ray))
        {
            return 0.0;
        }

        float3 cameraPosWS = ray.cameraPosWS;
        float3 rayDirWS = ray.directionWS;
        float tNear = ray.nearDistance;
        float tFar = ray.farDistance;
        float tScene = ray.sceneDistance;
        float3 cloudSize = _CloudParamB.xyz;
        float3 cloudPosWS = float3(0.0, _CloudParamA.w, 0.0);

        int Count = 32;
        #if defined(SSC_RAY_COUNT_32)
            Count = 32;
        #elif defined(SSC_RAY_COUNT_64)
            Count = 64;
        #elif defined(SSC_RAY_COUNT_128)
            Count = 128;
        #elif defined(SSC_RAY_COUNT_256)
            Count = 256;
        #else
            Count = 32;
        #endif

        float jitter = Hash_Sine21(uv);
        float step = (tFar - tNear) / Count;
        float tCurrent = max(tNear, 0.0) + jitter * step * _Jitter;

        Light mainLight = GetMainLight();
        float3 lightDirWS = mainLight.direction;
        float3 lightColor = mainLight.color;

        float3 cloudTrans = _CloudParamA.xyz;
        float  cloudThick = _CloudParamB.w;
        float  cloudTop    = cloudPosWS.y + cloudSize.y * 0.5;
        float  cloudBottom = cloudPosWS.y - cloudSize.y * 0.5;
        float3 paramUD = float3(cloudTop, cloudBottom, cloudThick);
        float  cloudMiddle = saturate(_CloudMiddle);
        float  cloudThreshold = saturate(_CloudThreshold);
        float  ambientIntensity = max(0.0, _AmbientIntensity);
        float  lightDistance = max(0.0, _LightDistance);
        float  softness = max(_Softness, 0.001);

        // 双 HG：主 lobe 产生前向亮斑，HG0 作为加法各向同性项近似多次散射。
        // 两项相加而不是归一化混合，次 lobe 同时补充外圈能量和整体亮度。
        float cosineTheta = dot(rayDirWS, lightDirWS);
        float g = clamp(_PhaseG, -0.999, 0.999);
        float hgPhase = HenyeyGreensteinPhaseFunction(g, cosineTheta)
                      / HenyeyGreensteinPhaseFunction(g, 1.0);
        float isotropicHG = HenyeyGreensteinPhaseFunction(0.0, cosineTheta)
                          / HenyeyGreensteinPhaseFunction(0.0, 1.0);
        float phase = hgPhase + isotropicHG * max(0.0, _SecondaryScattering);

        // 只在累计覆盖率精确饱和时结束：余下 stepAlpha 为 0。
        // 不依赖 half 的舍入模式，HDR 背景与原覆盖率保持同一语义。
        float3 Diffuse = float3(0.0, 0.0, 0.0);
        float Density = 0.0;

        int CountLOD = Count / 4;
        RAYMARCH(CountLOD, 4);
        RAYMARCH(CountLOD, 3);
        RAYMARCH(CountLOD, 2);
        RAYMARCH(CountLOD, 1);

        return float4(Diffuse, saturate(Density));
    }
    #undef RAYMARCH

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
                    || (centerRay.sceneDistance < centerRay.farDistance && incompatibleDepth))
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
            #pragma multi_compile _ SSC_RAY_COUNT_32 SSC_RAY_COUNT_64 SSC_RAY_COUNT_128 SSC_RAY_COUNT_256
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_SSC
            ENDHLSL
        }

        Pass
        {
            Name "Composite"

            HLSLPROGRAM
            #pragma multi_compile _ SSC_RAY_COUNT_32 SSC_RAY_COUNT_64 SSC_RAY_COUNT_128 SSC_RAY_COUNT_256
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_Composite
            ENDHLSL
        }
    }
}
