// ════════════════════════════════════════════════════════════
//  ColoredGlass — 彩窗玻璃（普通透明队列 + 光空间透射图）
//
//  Forward：普通透明玻璃。Blend + ZWrite Off，由 URP 按距离正常排序；
//          放在 TransparentWithShadow 层即可被主管线画出来。
//  TransparentShadowColor / TransparentShadowDepth：主光空间透射色和归一化深度。
// ════════════════════════════════════════════════════════════
Shader "Render/ColoredGlass"
{
    Properties
    {
        _BaseMap ("Base Map", 2D) = "white" { }
        _BaseColor ("Base Color", Color) = (1, 1, 1, 1)
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Assets/Mine/Special/Renderer/Transparent/TransparentShadowFunction.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            float4 _BaseColor;
        CBUFFER_END

        TEXTURE2D(_BaseMap);
        SAMPLER(sampler_BaseMap);

        half4 SampleGlass(float2 uv)
        {
            return SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, TRANSFORM_TEX(uv, _BaseMap)) * _BaseColor;
        }

        struct ShadowAttributes
        {
            float4 positionOS : POSITION;
            float2 uv : TEXCOORD0;
        };

        struct ShadowVaryings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
            float depthLS : TEXCOORD1;
        };

        ShadowVaryings VertShadow(ShadowAttributes input)
        {
            ShadowVaryings output;
            float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
            float3 positionLS = mul(_TransparentShadowWorldToLight, float4(positionWS, 1.0)).xyz;
            float2 uv = TransparentShadow_ProjectUV(positionLS.xy);
            output.positionCS = float4(uv * 2.0 - 1.0, 0.5, 1.0);
            output.uv = input.uv;
            output.depthLS = positionLS.z;
            return output;
        }

        half4 FragShadowColor(ShadowVaryings input) : SV_Target
        {
            return half4(SampleGlass(input.uv).rgb, 1.0);
        }

        half FragShadowDepth(ShadowVaryings input) : SV_Target
        {
            return TransparentShadow_NormalizeDepth(input.depthLS);
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv         : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                return SampleGlass(input.uv);
            }
            ENDHLSL
        }

        Pass
        {
            Name "SSGITransparentSurface"
            Tags { "LightMode" = "SSGITransparentSurface" }

            Cull Off
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex VertSSGISurface
            #pragma fragment FragSSGISurface

            struct SSGISurfaceAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct SSGISurfaceVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float2 uv : TEXCOORD1;
            };

            SSGISurfaceVaryings VertSSGISurface(SSGISurfaceAttributes input)
            {
                SSGISurfaceVaryings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.uv = input.uv;
                return output;
            }

            void FragSSGISurface(SSGISurfaceVaryings input, out half4 normal : SV_Target0,
                out half4 radiance : SV_Target1)
            {
                half4 color = SampleGlass(input.uv);
                clip(color.a - (1.0h / 255.0h));
                normal = half4(normalize(input.normalWS), 1.0h);
                radiance = color;
            }
            ENDHLSL
        }

        Pass
        {
            Name "TransparentShadowColor"
            Tags { "LightMode" = "TransparentShadowColor" }

            Cull Off
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex VertShadow
            #pragma fragment FragShadowColor
            ENDHLSL
        }

        Pass
        {
            Name "TransparentHDRColor"
            Tags { "LightMode" = "TransparentHDRColor" }

            Cull Off
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex VertView
            #pragma fragment FragView
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Assets/Mine/Special/HLSL/ImageProcessor.hlsl"

            struct ViewAttributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct ViewVaryings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float eyeDepth : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            ViewVaryings VertView(ViewAttributes input)
            {
                ViewVaryings output = (ViewVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                VertexPositionInputs pos = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = pos.positionCS;
                output.eyeDepth = -pos.positionVS.z;
                output.uv = input.uv;
                return output;
            }

            float4 FragView(ViewVaryings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = GetNormalizedScreenSpaceUV(input.positionCS);
                float opaqueDepth = SampleSceneDepth(uv);
                clip(Mask_VisibleRawDepth(input.positionCS.z, opaqueDepth, 0.0000001) - 0.5);
                return float4(SampleGlass(input.uv).rgb, input.eyeDepth);
            }
            ENDHLSL
        }

        Pass
        {
            Name "TransparentShadowDepth"
            Tags { "LightMode" = "TransparentShadowDepth" }

            Cull Off
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex VertShadow
            #pragma fragment FragShadowDepth
            ENDHLSL
        }
    }

    FallBack Off
}
