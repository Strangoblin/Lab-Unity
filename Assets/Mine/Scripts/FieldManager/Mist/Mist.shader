// ════════════════════════════════════════════════════════════
//  Mist — HDR 2.5D volumetric Mesh / AABB raymarch, bilateral upsample & debug views
// ════════════════════════════════════════════════════════════
Shader "Mist/Mist"
{
    Properties
    {
        _MistDensityTexture ("Density Texture", 2D) = "white" {}
        _Count ("Steps", Integer) = 0
        _TextureTaps ("Texture Taps", Integer) = 5
        [HDR] _MistBaseColorB ("Base Color B", Color) = (0.26, 0.34, 0.44, 1)
        [HDR] _MistBaseColorA ("Base Color A", Color) = (0.76, 0.84, 0.92, 1)
        [HDR] _MistGlobalColor ("Global Fog Color", Color) = (0.60, 0.69, 0.78, 1)
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Assets/Mine/Special/HLSL/VolumeProcessor.hlsl"
    #include "Assets/Mine/Special/HLSL/FluidProcessor.hlsl"
    #include "Assets/Mine/Scripts/FieldManager/Mist/MistField.hlsl"

    TEXTURE2D(_MistDisplacement);
    TEXTURE2D(_MistBodyDebug);
    TEXTURE2D(_MistDensityTexture);
    SAMPLER(sampler_MistDensityTexture);

    TEXTURE2D_X(_MistBufferTex);
    TEXTURE2D_X(_MistShellBounds);
    TEXTURE2D(_MistShellHeights);

    CBUFFER_START(UnityPerMaterial)
        // x = width, y = height, z = 1/width, w = 1/height
        float4 _MistBufferSize;
        // x = softness, y = planar flow enabled, z = bilateralDepthWeight, w = secondaryScattering
        float4 _MistDensityParams;
        // xyz = world center / full dimensions, w = extinction / vertical exponent per metre
        float4 _MistGlobalCenter;
        float4 _MistGlobalSize;
        int _Count;
        int _TextureTaps;
        float _MistObstacle;
        float _MistBodyActive;
        float4 _MistMeshBudget; // target, long-ray bonus, thin-layer limit
        float4 _MistNoiseParams; // cycles per metre, threshold, edge fade, billow amplitude
        float4 _MistScrollA, _MistScrollB, _MistScrollC;
        float4 _MistGridOffset; // xy = grid offset (m), z = slope cycle, w = unit-slope travel per cycle (m)
        float4 _MistBaseColorA;
        float4 _MistBaseColorB;
        float4 _MistGlobalColor;
        // x = phaseG, y = unused, z = ambientIntensity, w = shadowDistance
        float4 _MistLightParams;
        // x = debugMode, y = heightMin, z = heightMax, w = Mesh mode
        float4 _MistDebugParams;
    CBUFFER_END

    #include "Assets/Mine/Scripts/FieldManager/Mist/MistLighting.hlsl"
    #include "Assets/Mine/Scripts/FieldManager/Mist/MistIntegration.hlsl"

    // ════════════════════════════════════════════════════════════
    //  Mist_ReconstructRay — keep sky samples just inside the far plane
    // ════════════════════════════════════════════════════════════
    static const float MIST_SKY_TOLERANCE = 1e-6;

    bool Mist_ReconstructRay(float2 uv, out RayStepRay ray)
    {
        float3 positionWS = Volume_WorldPosition(uv, SampleSceneDepth(uv), MIST_SKY_TOLERANCE, UNITY_MATRIX_I_VP);
        return Volume_PerspectiveRay(GetCameraPositionWS(), positionWS, ray);
    }

    // ════════════════════════════════════════════════════════════
    //  Mist_HeightColorRamp — perceptual elevation ramp for GroundHeightRT debug
    // ════════════════════════════════════════════════════════════
    float3 Mist_HeightColorRamp(float t)
    {
        t = saturate(t);
        float3 c0 = float3(0.08, 0.16, 0.45);
        float3 c1 = float3(0.10, 0.58, 0.62);
        float3 c2 = float3(0.45, 0.80, 0.30);
        float3 c3 = float3(0.95, 0.72, 0.20);
        float3 c4 = float3(0.95, 0.95, 0.95);
        if (t < 0.25) return lerp(c0, c1, t * 4.0);
        if (t < 0.50) return lerp(c1, c2, (t - 0.25) * 4.0);
        if (t < 0.75) return lerp(c2, c3, (t - 0.50) * 4.0);
        return lerp(c3, c4, (t - 0.75) * 4.0);
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_MistGlobal — one full-resolution analytic pass with no local textures
    // ════════════════════════════════════════════════════════════
    float4 Frag_MistGlobal(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float2 uv = input.texcoord;
        float4 scene = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);
        RayStepRay ray;
        if (!Mist_ReconstructRay(uv, ray)) return scene;
        float tau = Volume_HeightOpticalDepth(ray, Mist_GlobalLayer(ray), ray.distanceRange);
        return float4(lerp(_MistGlobalColor.rgb, scene.rgb, exp(-tau)), scene.a);
    }

    // ════════════════════════════════════════════════════════════
    //  Pass 0: MistRayMarch — half/quarter-res HDR inscatter (RGB) & transmittance (A)
    // ════════════════════════════════════════════════════════════
    float4 Frag_MistRayMarch(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float2 uv = input.texcoord;

        RayStepRay ray;
        if (!Mist_ReconstructRay(uv, ray)) return float4(0, 0, 0, 1);
        return Mist_IntegrateRay(ray, uv);
    }

    // ════════════════════════════════════════════════════════════
    //  Pass 1: MistComposite — depth-aware bilateral upsample & HDR blend
    // ════════════════════════════════════════════════════════════
    float4 Frag_MistComposite(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float2 uv = input.texcoord;
        float4 scene = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);

        float fullRawDepth = SampleSceneDepth(uv);
        float fullEyeDepth = LinearEyeDepth(fullRawDepth, _ZBufferParams);

        float2 texel = _MistBufferSize.zw;
        float2 lowCoord = uv * _MistBufferSize.xy - 0.5;
        float4 accum = 0;
        float weightSum = 0.0;
        float depthSigma = max(_MistDensityParams.z, 0.01);

        #if defined(MIST_MESH)
            // A wider depth-guided kernel reduces grain at low sample counts.
            const int width = 3;
            float2 baseCell = floor(lowCoord + 0.5) - 1.0;
        #else
            const int width = 2;
            float2 baseCell = floor(lowCoord);
        #endif

        [unroll]
        for (int i = 0; i < width * width; i++)
        {
            float2 cell = baseCell + float2(i % width, i / width);
            float2 delta = abs(cell - lowCoord);
            #if defined(MIST_MESH)
                float spatial = exp2(-1.15 * dot(delta, delta));
            #else
                float spatial = (1.0 - delta.x) * (1.0 - delta.y);
            #endif
            float2 sampleUV = saturate((cell + 0.5) * texel);
            float4 mistSample = SAMPLE_TEXTURE2D_X(_MistBufferTex, sampler_PointClamp, sampleUV);
            float sampleEyeDepth = LinearEyeDepth(SampleSceneDepth(sampleUV), _ZBufferParams);

            float relDiff = abs(fullEyeDepth - sampleEyeDepth) / max(min(fullEyeDepth, sampleEyeDepth), 0.1);
            float depthWeight = exp(-relDiff * depthSigma);
            float w = spatial * depthWeight + 1e-6;

            accum += mistSample * w;
            weightSum += w;
        }

        float4 mist = accum / max(weightSum, 1e-5);
        float3 finalColor = scene.rgb * saturate(mist.a) + mist.rgb;
        return float4(finalColor, scene.a);
    }

    // ════════════════════════════════════════════════════════════
    //  Pass 2: MistDebug — GroundHeight / State / Velocity / Buffer / DomainMask
    // ════════════════════════════════════════════════════════════
    float4 Frag_MistDebug(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float2 uv = input.texcoord;
        float4 scene = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);
        int mode = (int)round(_MistDebugParams.x);

        if (mode == 4 || mode == 6)
        {
            float4 mist = SAMPLE_TEXTURE2D_X(_MistBufferTex, sampler_LinearClamp, uv);
            return float4(mist.rgb, 1.0);
        }

        float rawDepth = SampleSceneDepth(uv);
        bool isSky = Volume_IsSkyDepth(rawDepth, MIST_SKY_TOLERANCE);
        float3 worldPos = Volume_WorldPosition(uv, rawDepth, MIST_SKY_TOLERANCE, UNITY_MATRIX_I_VP);
        float2 domainUV = MistWorldToUV(worldPos);
        float inDomain = MistDomainMask(domainUV);
        float edgeFade = Mist_EdgeWeight(domainUV);

        if (isSky || inDomain < 0.5)
            return float4(scene.rgb * 0.25, scene.a);

        if (mode == 9)
        {
            if (_MistBodyActive == 0) return float4(scene.rgb * 0.18, 1);
            float4 body = SAMPLE_TEXTURE2D_LOD(_MistBodyDebug, sampler_PointClamp, domainUV, 0);
            float3 covered = lerp(scene.rgb * 0.18, float3(0.12, 0.9, 0.6), saturate(body.b));
            float3 signedRate = body.a > 0 ? float3(1, 0.22, 0.03) : float3(0.08, 0.35, 1);
            return float4(lerp(covered, signedRate, saturate(abs(body.a) * 0.25)), 1);
        }

        if (mode == 8)
        {
            [branch]
            if (_MistObstacle <= 0.0) return float4(scene.rgb * 0.18, 1);
            float thickness = _MistFieldHeightParams.z;
            bool mesh = _MistDebugParams.w > 0.5;
            if (!mesh) thickness = min(thickness, _MistFieldVerticalBounds.y - _MistFieldVerticalBounds.x);
            float bottom = mesh ? SampleMistGroundHeightWS(worldPos) : _MistFieldDomainParams.y - 0.5 * thickness;
            // A wall parallel to a cell edge reconstructs on either side of it.
            // In debug only, resolve that tie in favour of the occupied column.
            float2 e = float2(0.01, 0.01) * _MistFieldTexelParams.y;
            float top = max(max(_MistObstacleHeightTex.SampleLevel(sampler_MistObstacleHeightTex, domainUV - e, 0),
                                _MistObstacleHeightTex.SampleLevel(sampler_MistObstacleHeightTex, domainUV + e, 0)),
                            max(_MistObstacleHeightTex.SampleLevel(sampler_MistObstacleHeightTex, domainUV - float2(e.x,-e.y), 0),
                                _MistObstacleHeightTex.SampleLevel(sampler_MistObstacleHeightTex, domainUV + float2(e.x,-e.y), 0)));
            float blocked = _MistObstacle * Mist_Blockage(top, bottom, thickness);
            return float4(lerp(scene.rgb * 0.18, float3(1.0, 0.22, 0.04), blocked), 1);
        }

        if (mode == 1)
        {
            float groundY = SampleMistGroundHeightWS(worldPos);
            float normY = (groundY - _MistDebugParams.y) / max(_MistDebugParams.z - _MistDebugParams.y, 0.01);
            float3 ramp = Mist_HeightColorRamp(normY);
            // Subtle contour lines every 2 metres to verify height precision visually.
            float contour = smoothstep(0.08, 0.0, abs(frac(groundY * 0.5) - 0.5));
            return float4(lerp(ramp, float3(0.05, 0.05, 0.05), contour * 0.45), 1.0);
        }

        if (mode == 2)
        {
            float4 state = SampleMistStateWS(worldPos);
            float3 vis = float3(
                saturate(state.r * 0.5 + 0.5),
                saturate(state.g * 0.5 + 0.5),
                saturate(state.b * 0.25 + 0.5));
            return float4(lerp(scene.rgb * 0.3, vis, 0.8), 1.0);
        }

        if (mode == 3)
        {
            float2 vel = SampleMistVelocityWS(worldPos);
            float3 vis = float3(saturate(vel.x * 0.25 + 0.5), saturate(vel.y * 0.25 + 0.5), saturate(length(vel) * 0.25));
            return float4(lerp(scene.rgb * 0.3, vis, 0.8), 1.0);
        }

        if (mode == 7)
        {
            float2 dx = float2(_MistFieldTexelParams.y, 0);
            // Forward differences of face velocities produce curl at the north-east corner.
            float2 cornerUV = domainUV - 0.5 * dx.xx;
            float2 v = _MistVelocityTex.SampleLevel(sampler_MistVelocityTex, cornerUV, 0);
            float north = _MistVelocityTex.SampleLevel(sampler_MistVelocityTex, cornerUV + dx.yx, 0).x;
            float east = _MistVelocityTex.SampleLevel(sampler_MistVelocityTex, cornerUV + dx, 0).y;
            float curl = Fluid_Curl(v, north, east, float2(_MistFieldTexelParams.z, _MistFieldHeightParams.y));
            float3 signColor = curl > 0 ? float3(1, 0.4, 0.1) : float3(0.1, 0.7, 1);
            return float4(signColor * saturate(abs(curl)), 1);
        }

        if (mode == 5)
        {
            float3 innerCol = float3(0.15, 0.85, 0.35);
            float3 fadeCol  = float3(0.95, 0.65, 0.10);
            float3 vis = lerp(fadeCol, innerCol, edgeFade);
            return float4(lerp(scene.rgb * 0.45, vis, 0.6), 1.0);
        }

        return scene;
    }

    struct AttributesMesh
    {
        float3 positionOS : POSITION;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct MistShellVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  Vert_MistShell — align both caps and walls with the published field snapshot
    // ════════════════════════════════════════════════════════════
    MistShellVaryings Vert_MistShell(AttributesMesh input)
    {
        MistShellVaryings output = (MistShellVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
        float3 unit = input.positionOS.xyz + 0.5;
        uint width, height;
        _MistShellHeights.GetDimensions(width, height);
        uint2 index = (uint2)round(unit.xz * float2(width - 1, height - 1));
        float2 bounds = LOAD_TEXTURE2D(_MistShellHeights, index).rg;
        output.positionWS.xz = _MistFieldWorldToUV.xy + (float2(index) / float2(width - 1, height - 1)) / _MistFieldWorldToUV.zw;
        output.positionWS.y = lerp(bounds.x, bounds.y, unit.y);
        output.positionCS = TransformWorldToHClip(output.positionWS);
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_MistShell — Max blend keeps nearest front, farthest back and nearest back
    // ════════════════════════════════════════════════════════════
    float4 Frag_MistShell(MistShellVaryings input, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float d = distance(input.positionWS, GetCameraPositionWS());
        return float4(Volume_ShellFace(d, IS_FRONT_VFACE(face, true, false)), 0);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            Name "MistRayMarch"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_MistRayMarch
            #pragma multi_compile_local_fragment _ MIST_MESH
            ENDHLSL
        }

        Pass
        {
            Name "MistComposite"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_MistComposite
            #pragma multi_compile_local_fragment _ MIST_MESH
            ENDHLSL
        }

        Pass
        {
            Name "MistDebug"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_MistDebug
            ENDHLSL
        }

        Pass
        {
            Name "MistShellBounds"
            Tags { "LightMode" = "MistShellBounds" }
            Cull Off ZTest Always ZWrite Off ZClip Off
            Blend One One
            BlendOp Max
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert_MistShell
            #pragma fragment Frag_MistShell
            ENDHLSL
        }

        Pass
        {
            Name "MistGlobal"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_MistGlobal
            ENDHLSL
        }
    }
}
