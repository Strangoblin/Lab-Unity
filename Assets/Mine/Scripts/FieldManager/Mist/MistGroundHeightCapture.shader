// ════════════════════════════════════════════════════════════
//  MistGroundHeightCapture — decode top-down orthographic depth to world-space Y
// ════════════════════════════════════════════════════════════
Shader "Mist/GroundHeightCapture"
{
    Properties { }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

    CBUFFER_START(UnityPerMaterial)
        // x = cameraY, y = nearClip, z = farClip, w = defaultGroundY (when empty)
        float4 _MistCaptureParams;
        float4 _MistCaptureXZ;       // centre, inverse size
        float4 _MistCaptureLayer;    // mesh, box floor, inverse thickness, inverse dt
        float4x4 _MistBodyNow, _MistBodyPrev;
        float4 _MistBodySigns;
        float4 _ToonMotionShape, _ToonMotionPivotOS, _MistOldShape;
        float _UseVertexSoftness;
    CBUFFER_END

    // ════════════════════════════════════════════════════════════
    //  Frag_DecodeWorldY — linear orthographic depth -> world-space Y (metres)
    // ════════════════════════════════════════════════════════════
    float4 Frag_DecodeWorldY(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float rawDepth = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, input.texcoord).r;

        #if UNITY_REVERSED_Z
            bool isVoid = rawDepth <= 1e-6;
            float t = 1.0 - rawDepth;
        #else
            bool isVoid = rawDepth >= (1.0 - 1e-6);
            float t = rawDepth;
        #endif

        float eyeDist = lerp(_MistCaptureParams.y, _MistCaptureParams.z, t);
        float worldY = isVoid ? _MistCaptureParams.w : (_MistCaptureParams.x - eyeDist);
        return float4(worldY, 0.0, 0.0, 1.0);
    }
    #define TOON_MOTION_SHAPE_ONLY
    #include "Assets/Mine/Shaders/Render/Toon/ToonMotion.hlsl"
    TEXTURE2D_FLOAT(_MistCaptureGround);

    struct BodyVertex
    {
        float3 positionOS : POSITION;
        float4 softness : TEXCOORD3;
    };

    struct BodySurface
    {
        float4 clip : SV_POSITION;
        float3 world : TEXCOORD0;
        float2 velocity : TEXCOORD1;
    };

    // Project both poses onto the same world grid. Neither camera motion nor
    // snapped anchor movement enters the velocity or the displaced volume.
    BodySurface Mist_ProjectBody(BodyVertex input, bool previous)
    {
        float weight = saturate(ToonMotion_VertexSoftness(input.softness).x);
        float3 nowOS = ToonMotion_SurfaceOS(input.positionOS, _ToonMotionShape, weight);
        float3 oldOS = ToonMotion_SurfaceOS(input.positionOS, _MistOldShape, weight);
        float3 now = mul(_MistBodyNow, float4(nowOS,1)).xyz;
        float3 old = mul(_MistBodyPrev, float4(oldOS,1)).xyz;
        BodySurface o;
        o.world = previous ? old : now;
        o.velocity = (now.xz - old.xz) * _MistCaptureLayer.w;
        float2 xy = (o.world.xz - _MistCaptureXZ.xy) * _MistCaptureXZ.zw * 2.0;
        #if UNITY_UV_STARTS_AT_TOP
            xy.y = -xy.y;
        #endif
        o.clip = float4(xy, 0.5, 1);
        return o;
    }

    BodySurface Vert_Body(BodyVertex i) { return Mist_ProjectBody(i, false); }
    BodySurface Vert_Previous(BodyVertex i) { return Mist_ProjectBody(i, true); }

    // Sum signed face heights clipped to the fog slab. For a closed mesh,
    // top minus bottom gives the covered fraction even for a submerged body.
    float Mist_FaceHeight(float3 world)
    {
        float2 uv = (world.xz - _MistCaptureXZ.xy) * _MistCaptureXZ.zw + 0.5;
        float bottom = _MistCaptureLayer.x > 0.5
            ? SAMPLE_TEXTURE2D_LOD(_MistCaptureGround, sampler_PointClamp, uv, 0).r
            : _MistCaptureLayer.y;
        return saturate((world.y - bottom) * _MistCaptureLayer.z);
    }

    float4 Frag_Body(BodySurface i, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
    {
        float h = Mist_FaceHeight(i.world) * IS_FRONT_VFACE(facing, 1.0, -1.0) * _MistBodySigns.x;
        return float4(i.velocity * h, h, 0);
    }

    float4 Frag_Previous(BodySurface i, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
    {
        float h = Mist_FaceHeight(i.world) * IS_FRONT_VFACE(facing, 1.0, -1.0) * _MistBodySigns.y;
        return float4(0, 0, 0, h);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            Name "DecodeWorldY"
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex Vert
            #pragma fragment Frag_DecodeWorldY
            ENDHLSL
        }

        Pass
        {
            Name "MistBody"
            Blend One One
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert_Body
            #pragma fragment Frag_Body
            ENDHLSL
        }

        Pass
        {
            Name "MistPreviousBody"
            Blend One One
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert_Previous
            #pragma fragment Frag_Previous
            ENDHLSL
        }
    }
}
