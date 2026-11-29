// ════════════════════════════════════════════════════════════
//  ToonOutline — 主体与外扩壳，用 LIC 在运动区域绘制半透明线条。
// ════════════════════════════════════════════════════════════
Shader "Render/ToonOutline"
{
    Properties
    {
        _BaseColor ("Body Color", Color) = (0.2, 0.57, 0.68, 1)
        _LineColor ("Line Color", Color) = (0, 0, 0, 1)
        _OutlineWidth ("Outline Width (World Units)", Range(0, 0.2)) = 0.085
        _SpeedlineDensity ("Speedline Density", Range(0, 1)) = 0.5
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Assets/Mine/Special/HLSL/UniversalRendering/OutlineFunction.hlsl"
    #include "Assets/Mine/Special/HLSL/Math/HashFunction.hlsl"
    #include "Assets/Mine/Special/HLSL/Math/TransformFunction.hlsl"

    TEXTURE2D_X(_StableMotionTexture);
    static const float k_MinMotionInScreenHeights = 0.0 / 6000.0;

    CBUFFER_START(UnityPerMaterial)
        float4 _BaseColor;
        float4 _LineColor;
        float _OutlineWidth;
        float _SpeedlineDensity;
    CBUFFER_END

    struct ToonAttributes
    {
        float3 positionOS : POSITION;
        float3 normalOS : NORMAL;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct BodyVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 normalWS : TEXCOORD0;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    struct OutlineVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    //  Vert_Body — 投影未外扩的原网格。
    // ════════════════════════════════════════════════════════════
    BodyVaryings Vert_Body(ToonAttributes input)
    {
        BodyVaryings output = (BodyVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
        output.positionCS = TransformObjectToHClip(input.positionOS);
        output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_Body — 用主光形成便于辨认主体的明暗色阶。
    // ════════════════════════════════════════════════════════════
    half4 Frag_Body(BodyVaryings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        Light mainLight = GetMainLight();
        half diffuse = dot(normalize(input.normalWS), mainLight.direction);
        half lit = smoothstep(0.10, 0.18, diffuse);
        return half4(_BaseColor.rgb * (0.45 + mainLight.color * lit * 0.55), 1);
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_Depth — 预通道仅记录原网格深度。
    // ════════════════════════════════════════════════════════════
    float Frag_Depth(BodyVaryings input) : SV_Target
    {
        return input.positionCS.z;
    }

    // ════════════════════════════════════════════════════════════
    //  MotionAspect — 以屏幕高度统一两轴的长度单位。
    // ════════════════════════════════════════════════════════════
    float MotionAspect()
    {
        float2 size = GetScaledScreenParams().xy;
        return size.x / max(size.y, 1.0);
    }

    // ════════════════════════════════════════════════════════════
    //  SampleStableMotion — UV 位移转为归一化的等比位移。
    // ════════════════════════════════════════════════════════════
    float2 SampleStableMotion(float2 uv, float aspect)
    {
        float2 motion = SAMPLE_TEXTURE2D_X_LOD(_StableMotionTexture, sampler_PointClamp,
            UnityStereoTransformScreenSpaceTex(uv), 0).rg;
        return TRS2D_UVToIsotropic(motion, aspect);
    }

    // ════════════════════════════════════════════════════════════
    //  SampleSpeedLine — 用局部速度滚动 Hash 噪声，两相交错淡化回绕。
    // ════════════════════════════════════════════════════════════
    float SampleSpeedLine(float2 uv, float aspect, float2 velocity)
    {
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
    //  SampleLIC — 沿屏幕运动场双向步进，求线纹样本的均值。
    // ════════════════════════════════════════════════════════════
    float SampleLIC(float2 seedUV, float aspect, float2 seedMotion, float seedSpeed)
    {
        float2 stepScale = TRS2D_IsotropicToUV(1.0 / 240.0, aspect);
        float2 seedDirection = seedMotion / seedSpeed;
        float inverseFrameTime = unity_DeltaTime.x > 0.0 ? unity_DeltaTime.y : 0.0;
        float sum = SampleSpeedLine(seedUV, aspect, seedMotion * inverseFrameTime);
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
                float2 motion = SampleStableMotion(uv, aspect);
                float speed = length(motion);
                if (speed <= k_MinMotionInScreenHeights)
                    break;

                sum += SampleSpeedLine(uv, aspect, motion * inverseFrameTime);
                count += 1.0;
                uv += side * (motion / speed) * stepScale;
            }
        }

        return sum / count;
    }

    // ════════════════════════════════════════════════════════════
    //  Vert_Outline — 外扩正面，同时保留原网格位置用于运动纹理查询。
    // ════════════════════════════════════════════════════════════
    OutlineVaryings Vert_Outline(ToonAttributes input)
    {
        OutlineVaryings output = (OutlineVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
        output.positionWS = TransformObjectToWorld(input.positionOS);
        output.normalWS = TransformObjectToWorldNormal(input.normalOS);
        output.positionCS = TransformWorldToHClip(output.positionWS + ComputeOutlineWS(output.normalWS, _OutlineWidth));
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag_Outline — 用 LIC 覆盖率和运动速度控制线条透明度。
    // ════════════════════════════════════════════════════════════
    half4 Frag_Outline(OutlineVaryings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        // Inset the lookup within the original silhouette to avoid background at grazing angles.
        float3 normalWS = normalize(input.normalWS);
        float3 sourceWS = input.positionWS - ComputeOutlineWS(normalWS, _OutlineWidth * 0.125);
        float2 sourceUV = ComputeNormalizedDeviceCoordinates(sourceWS, UNITY_MATRIX_VP);
        float aspect = MotionAspect();
        float2 motion = SampleStableMotion(sourceUV, aspect);
        float speed = length(motion);

        if (speed <= k_MinMotionInScreenHeights)
            discard;
        float coverage = SampleLIC(sourceUV, aspect, motion, speed);
        float alpha = smoothstep(0.6, 0.75, coverage) * saturate(speed * 100);
        return half4(_LineColor.rgb, alpha);
    }
    ENDHLSL

    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "Body"
            Tags { "LightMode" = "UniversalForwardOnly" }
            Cull Back
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert_Body
            #pragma fragment Frag_Body
            ENDHLSL
        }

        Pass
        {
            Name "Outline"
            Tags { "LightMode" = "ToonOutline" }
            Cull Back
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert_Outline
            #pragma fragment Frag_Outline
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            Cull Back
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert_Body
            #pragma fragment Frag_Depth
            ENDHLSL
        }

        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }
            Cull Back
            ColorMask RG

            HLSLPROGRAM
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ObjectMotionVectors.hlsl"
            ENDHLSL
        }

    }
    Fallback Off
}
