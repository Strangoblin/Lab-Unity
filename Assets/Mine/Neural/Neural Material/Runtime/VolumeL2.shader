Shader "Lab/Neural Material/Volume L2"
{
    Properties
    {
        [Header(Ellipsoid)]
        _Radius ("Base optical radius", Range(0.52, 1.52)) = 1
        [Toggle(_SMALL_ON)] _Small ("Use 16-wide network", Float) = 0
        [Toggle(_RAW_MESH)] _RawMesh ("Use raw mesh boundary", Float) = 0
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "EllipsoidTransport.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float _Radius;
        float _Small;
        float _RawMesh;
    CBUFFER_END
    #if defined(_L2_VALIDATION)
        StructuredBuffer<VolumeQuery> _Queries;
        uint _Count;
    #endif

    struct VolumeAttributes
    {
        float3 positionOS : POSITION;
        float2 uv : TEXCOORD0;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct VolumeVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionOS : TEXCOORD0;
        float2 uv : TEXCOORD1;
        UNITY_VERTEX_INPUT_INSTANCE_ID
        UNITY_VERTEX_OUTPUT_STEREO
    };

    VolumeVaryings Vert(VolumeAttributes input)
    {
        VolumeVaryings output = (VolumeVaryings)0;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_TRANSFER_INSTANCE_ID(input, output);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
        output.positionOS = input.positionOS;
        #if !defined(_L2_VALIDATION) && !defined(_RAW_MESH)
            // Cover gaps between the primitive's triangles and its analytic silhouette.
            output.positionOS *= 1.025;
        #endif
        output.positionCS = TransformObjectToHClip(output.positionOS);
        output.uv = input.uv;
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  Mesh is a sphere centered at the origin. Scale defines the three semiaxes.
    // ════════════════════════════════════════════════════════════
    float4 Frag(VolumeVaryings input, out float depth : SV_Depth) : SV_Target
    {
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        depth = input.positionCS.z;
        #if defined(_L2_VALIDATION)
            uint2 pixel = (uint2)(input.uv * 512.0);
            uint index = pixel.y * 512u + pixel.x;
            if (index >= _Count) return 0;
            return float4(L2ScatteredRadiance(_Queries[index]), 1);
        #else
            float4x4 m = GetObjectToWorldMatrix();
            float3 scale = max(float3(length(m._m00_m10_m20), length(m._m01_m11_m21),
                                      length(m._m02_m12_m22)), 1e-5);
            float3 view = GetWorldSpaceNormalizeViewDir(TransformObjectToWorld(input.positionOS));
            Light sun = GetMainLight();
            VolumeQuery query;
            query.axes = scale * _Radius;
            query.view = normalize(TransformWorldToObjectDir(view, false) * scale);
            #if defined(_RAW_MESH)
                query.surface = normalize(input.positionOS);
            #else
                float3 q = input.positionOS * 2.0;
                float3 d = normalize(query.view / scale);
                float b = dot(q,d);
                float disc = b*b + 1.0 - dot(q,q);
                clip(disc);
                query.surface = q + d * (sqrt(max(0.0, disc)) - b);
                float4 projected = TransformObjectToHClip(0.5 * query.surface);
                depth = projected.z / projected.w;
                #if defined(SHADER_API_GLCORE) || defined(SHADER_API_GLES3)
                    depth = depth * 0.5 + 0.5;
                #endif
            #endif
            if (dot(sun.direction,sun.direction) < 1e-6) return float4(0,0,0,1);
            query.light = normalize(TransformWorldToObjectDir(sun.direction, false) * scale);
            return float4(L2ScatteredRadiance(query) * sun.color * sun.distanceAttenuation, 1);
        #endif
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" "RenderType"="Opaque" }
        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull Back
            ZWrite On
            ZTest LEqual
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_local_fragment _ _SMALL_ON
            #pragma multi_compile_local _ _L2_VALIDATION _RAW_MESH
            ENDHLSL
        }
    }
}
