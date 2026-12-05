// ════════════════════════════════════════════════════════════
// ToonMotion — 底部锚定的双截面弯曲、弹性缩放与下落拉伸。
// ════════════════════════════════════════════════════════════
Shader "Render/ToonMotion"
{
    Properties
    {
        [Header(Surface)]
        [MainTexture] _BaseMap ("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor ("Base Color", Color) = (0.35, 0.8, 1, 1)
        [ToggleUI] _UseVertexSoftness ("Vertex Softness (UV4)", Float) = 0

        [Header(Toon Lighting)]
        _ShadeColor ("Shade Color", Color) = (0.22, 0.29, 0.43, 1)
        _BandThreshold ("Band Threshold", Range(0, 1)) = 0.4

        [HideInInspector] _ToonMotionShape ("Shape", Vector) = (1, 0, 0, 0)
        [HideInInspector] _ToonMotionPrevShape ("Previous Shape", Vector) = (1, 0, 0, 0)
        [HideInInspector] _ToonMotionPivotOS ("Pivot OS", Vector) = (0, 0, 0, 0)
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/MotionVectorsCommon.hlsl"

    TEXTURE2D(_BaseMap);
    SAMPLER(sampler_BaseMap);

    CBUFFER_START(UnityPerMaterial)
        float4 _BaseMap_ST;
        half4 _BaseColor;
        half4 _ShadeColor;
        half _BandThreshold;
        float _UseVertexSoftness;
        float4 _ToonMotionShape;
        float4 _ToonMotionPrevShape;
        float4 _ToonMotionPivotOS;
    CBUFFER_END

    float3 _LightDirection;
    float3 _LightPosition;

    struct Attributes
    {
        float4 positionOS : POSITION;
        float3 normalOS : NORMAL;
        float2 uv : TEXCOORD0;
        float4 softness : TEXCOORD3;
        float3 previousPositionOS : TEXCOORD4;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct Varyings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float3 normalWS : TEXCOORD1;
        float2 uv : TEXCOORD2;
        half fogFactor : TEXCOORD3;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    struct MotionVaryings
    {
        float4 positionCS : SV_POSITION;
        float4 positionCSNoJitter : TEXCOORD0;
        float4 previousPositionCSNoJitter : TEXCOORD1;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    // ════════════════════════════════════════════════════════════
    // ToonMotion_BendProfile — 返回两张截面的侧移基函数与高度导数
    // ════════════════════════════════════════════════════════════
    float2 ToonMotion_BendProfile(float offsetY)
    {
        float height = _ToonMotionPivotOS.w;
        if (height <= 0.0001)
            return float2(offsetY, 1.0);

        float t = saturate(offsetY / height);
        float offset = height * t * t * (3.0 - t) * 0.5;
        offset += max(offsetY - height, 0.0) * 1.5;
        return float2(offset, t * (3.0 - 1.5 * t));
    }

    // ════════════════════════════════════════════════════════════
    // ToonMotion_VertexSoftness — UV4 存权重和局部空间梯度
    // ════════════════════════════════════════════════════════════
    float4 ToonMotion_VertexSoftness(float4 bakedSoftness)
    {
        return _UseVertexSoftness > 0.5 ? bakedSoftness : float4(1.0, 0.0, 0.0, 0.0);
    }

    // ════════════════════════════════════════════════════════════
    // ToonMotion_PositionOS — 横截面跟随弹簧缩放，纵轴叠加下落拉伸
    // ════════════════════════════════════════════════════════════
    float3 ToonMotion_PositionOS(float3 positionOS, float4 shape)
    {
        float3 offsetOS = positionOS - _ToonMotionPivotOS.xyz;
        float radialScale = sqrt((1.0 + shape.w) / shape.x);
        offsetOS.xz = offsetOS.xz * radialScale + ToonMotion_BendProfile(offsetOS.y).x * shape.yz;
        offsetOS.y *= shape.x;
        return _ToonMotionPivotOS.xyz + offsetOS;
    }

    // ════════════════════════════════════════════════════════════
    // ToonMotion_NormalOS — 使用当前高度处的逆转置雅可比更新法线
    // ════════════════════════════════════════════════════════════
    float3 ToonMotion_NormalOS(float3 positionOS, float3 normalOS, float4 shape, float4 softness, float3 displacementOS)
    {
        float bendSlope = ToonMotion_BendProfile(positionOS.y - _ToonMotionPivotOS.y).y;
        float radialScale = sqrt((1.0 + shape.w) / shape.x);
        if (_UseVertexSoftness <= 0.5)
        {
            normalOS.xz /= radialScale;
            normalOS.y = (normalOS.y - bendSlope * dot(normalOS.xz, shape.yz)) / shape.x;
            return normalOS;
        }

        // J = I + w (Jfull - I) + displacement * grad(w)^T.
        float weight = saturate(softness.x);
        float radial = lerp(1.0, radialScale, weight);
        float3 columnX = float3(radial, 0.0, 0.0) + displacementOS * softness.y;
        float3 columnY = float3(weight * bendSlope * shape.y, lerp(1.0, shape.x, weight), weight * bendSlope * shape.z)
            + displacementOS * softness.z;
        float3 columnZ = float3(0.0, 0.0, radial) + displacementOS * softness.w;
        float3 cofactorX = cross(columnY, columnZ);
        float3 transformed = cofactorX * normalOS.x + cross(columnZ, columnX) * normalOS.y + cross(columnX, columnY) * normalOS.z;
        float determinant = dot(columnX, cofactorX);
        return abs(determinant) > 0.000001 ? transformed * sign(determinant) : normalOS;
    }

    // ════════════════════════════════════════════════════════════
    // Vert — 正向、深度和深度法线使用相同几何
    // ════════════════════════════════════════════════════════════
    Varyings Vert(Attributes input)
    {
        Varyings output = (Varyings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

        float4 softness = ToonMotion_VertexSoftness(input.softness);
        float3 restOS = input.positionOS.xyz;
        float3 displacementOS = ToonMotion_PositionOS(restOS, _ToonMotionShape) - restOS;
        float3 positionOS = restOS + saturate(softness.x) * displacementOS;
        VertexPositionInputs vertex = GetVertexPositionInputs(positionOS);
        output.positionCS = vertex.positionCS;
        output.positionWS = vertex.positionWS;
        output.normalWS = TransformObjectToWorldNormal(ToonMotion_NormalOS(restOS, input.normalOS, _ToonMotionShape, softness, displacementOS));
        output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
        output.fogFactor = ComputeFogFactor(vertex.positionCS.z);
        return output;
    }

    // ════════════════════════════════════════════════════════════
    // Vert_Shadow — 用形变后的顶点与法线投影并施加阴影偏移
    // ════════════════════════════════════════════════════════════
    Varyings Vert_Shadow(Attributes input)
    {
        Varyings output = (Varyings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

        float4 softness = ToonMotion_VertexSoftness(input.softness);
        float3 restOS = input.positionOS.xyz;
        float3 displacementOS = ToonMotion_PositionOS(restOS, _ToonMotionShape) - restOS;
        float3 positionWS = TransformObjectToWorld(restOS + saturate(softness.x) * displacementOS);
        float3 normalWS = TransformObjectToWorldNormal(ToonMotion_NormalOS(restOS, input.normalOS, _ToonMotionShape, softness, displacementOS));
        #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
            float3 lightDirectionWS = normalize(_LightPosition - positionWS);
        #else
            float3 lightDirectionWS = _LightDirection;
        #endif
        output.positionCS = ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS)));
        return output;
    }

    // ════════════════════════════════════════════════════════════
    // Vert_Motion — 当前帧与上一帧分别应用各自的形变和变换矩阵
    // ════════════════════════════════════════════════════════════
    MotionVaryings Vert_Motion(Attributes input)
    {
        MotionVaryings output = (MotionVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

        float3 currentRestOS = input.positionOS.xyz;
        float3 previousRestOS = unity_MotionVectorsParams.x == 1 ? input.previousPositionOS : currentRestOS;
        float weight = saturate(ToonMotion_VertexSoftness(input.softness).x);
        float3 currentOS = lerp(currentRestOS, ToonMotion_PositionOS(currentRestOS, _ToonMotionShape), weight);
        float3 previousOS = lerp(previousRestOS, ToonMotion_PositionOS(previousRestOS, _ToonMotionPrevShape), weight);
        output.positionCS = TransformObjectToHClip(currentOS);
        output.positionCSNoJitter = mul(_NonJitteredViewProjMatrix, float4(TransformObjectToWorld(currentOS), 1.0));
        output.previousPositionCSNoJitter = mul(_PrevViewProjMatrix, mul(UNITY_PREV_MATRIX_M, float4(previousOS, 1.0)));
        return output;
    }

    // ════════════════════════════════════════════════════════════
    // Frag — 两段式主光与环境色，带抗锯齿的明暗分界
    // ════════════════════════════════════════════════════════════
    half4 Frag(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

        half3 normalWS = NormalizeNormalPerPixel(input.normalWS);
        #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
            float4 shadowCoord = ComputeScreenPos(TransformWorldToHClip(input.positionWS));
        #else
            float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
        #endif
        Light mainLight = GetMainLight(shadowCoord);
        half alignment = dot(normalWS, mainLight.direction);
        half edgeWidth = max(fwidth(alignment), 0.001h);
        half band = smoothstep(_BandThreshold - edgeWidth, _BandThreshold + edgeWidth, alignment);
        band *= mainLight.distanceAttenuation * mainLight.shadowAttenuation;
        half3 surface = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).rgb * _BaseColor.rgb;
        half3 color = surface * lerp(_ShadeColor.rgb, mainLight.color, band);
        return half4(MixFog(color, input.fogFactor), 1.0h);
    }

    // ════════════════════════════════════════════════════════════
    // Frag_Depth / Frag_Normals — 输出深度与 URP 法线编码
    // ════════════════════════════════════════════════════════════
    half4 Frag_Depth(Varyings input) : SV_Target
    {
        return 0;
    }

    half4 Frag_Normals(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float3 normalWS = NormalizeNormalPerPixel(input.normalWS);
        #if defined(_GBUFFER_NORMALS_OCT)
            float2 octNormal = PackNormalOctQuadEncode(normalWS);
            return half4(PackFloat2To888(saturate(octNormal * 0.5 + 0.5)), 0);
        #else
            return half4(normalWS, 0);
        #endif
    }

    // ════════════════════════════════════════════════════════════
    // Frag_Motion — 使用 URP 的 NDC 速度计算
    // ════════════════════════════════════════════════════════════
    float4 Frag_Motion(MotionVaryings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        return float4(CalcNdcMotionVectorFromCsPositions(input.positionCSNoJitter, input.previousPositionCSNoJitter), 0, 0);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" "DisableBatching" = "True" }
        Cull Back
        ZWrite On

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ColorMask 0

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert_Shadow
            #pragma fragment Frag_Depth
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_Depth
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormalsOnly" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag_Normals
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            ENDHLSL
        }

        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }
            ColorMask RG

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert_Motion
            #pragma fragment Frag_Motion
            #pragma multi_compile_instancing
            ENDHLSL
        }
    }

    FallBack Off
}
