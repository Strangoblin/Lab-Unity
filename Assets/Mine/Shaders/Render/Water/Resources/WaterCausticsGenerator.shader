// ════════════════════════════════════════════════════════════
//  WaterCausticsGenerator — trace filtered FFT heights into a virtual reference plane.
// ════════════════════════════════════════════════════════════
Shader "Water/WaterCausticsGenerator"
{
    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

    TEXTURE2D(_CausticsWaveDisplacement);
    SAMPLER(sampler_CausticsWaveDisplacement);
    TEXTURE2D(_CausticsInteractionHeight);
    SAMPLER(sampler_CausticsInteractionHeight);
    TEXTURE2D(_CausticsEnergy);
    SAMPLER(sampler_CausticsEnergy);

    CBUFFER_START(UnityPerMaterial)
        float4 _CausticsWaveParams; // patch size (m), mip texel (UV), mip, maximum ray offset (UV)
        float4 _CausticsTraceParams; // depth in periods, cubic height, interaction gain, FFT available
        float4 _CausticsDomain;      // center XZ, world size, grid cells
        float4 _CausticsInteractionParams; // local to capture UV offset, interaction texel size, unused
        float4 _CausticsResolveParams; // energy filter mip, dispersion in texels
        float _CausticsGeneratorResolution;
    CBUFFER_END

    struct Attributes
    {
        float3 positionOS : POSITION;
    };

    struct Varyings
    {
        float4 positionCS : SV_POSITION;
        float2 sourceUV : TEXCOORD0;
    };

    // ════════════════════════════════════════════════════════════
    //  Caustics_SampleHeight — read the filtered Y displacement of the shared wave.
    // ════════════════════════════════════════════════════════════
    float Caustics_SampleHeight(float2 uv)
    {
        return SAMPLE_TEXTURE2D_LOD(_CausticsWaveDisplacement, sampler_CausticsWaveDisplacement,
                                    uv, _CausticsWaveParams.z).g;
    }

    // ════════════════════════════════════════════════════════════
    //  Caustics_LinearSurface — estimate the slope with four filtered samples.
    // ════════════════════════════════════════════════════════════
    float3 Caustics_LinearSurface(float2 uv)
    {
        float stepUV = _CausticsWaveParams.y;
        float2 stepX = float2(stepUV, 0.0);
        float2 stepZ = float2(0.0, stepUV);
        float left = Caustics_SampleHeight(uv - stepX);
        float right = Caustics_SampleHeight(uv + stepX);
        float nearZ = Caustics_SampleHeight(uv - stepZ);
        float farZ = Caustics_SampleHeight(uv + stepZ);
        float height = (left + right + nearZ + farZ) * 0.25;
        return float3(height, float2(right - left, farZ - nearZ) * 0.5);
    }

    // ════════════════════════════════════════════════════════════
    //  Caustics_CubicAxis — group pairs of same-sign spline weights into bilinear taps.
    // ════════════════════════════════════════════════════════════
    float4 Caustics_CubicAxis(float cell, float4 weights)
    {
        float2 pairs = weights.xz + weights.yw;
        float2 coords = (cell + float2(-0.5, 1.5) + weights.yw / pairs) * _CausticsWaveParams.y;
        return float4(coords, pairs);
    }

    // ════════════════════════════════════════════════════════════
    //  Caustics_CubicWeights — cubic B-spline basis and its continuous derivative.
    // ════════════════════════════════════════════════════════════
    void Caustics_CubicWeights(float t, out float4 value, out float4 derivative)
    {
        float tt = t * t;
        float ttt = tt * t;
        float other = 1.0 - t;
        value = float4(other * other * other, 4.0 - 6.0 * tt + 3.0 * ttt,
                       1.0 + 3.0 * (t + tt - ttt), ttt) / 6.0;
        derivative = float4(-0.5 * other * other, 1.5 * tt - 2.0 * t,
                            0.5 + t - 1.5 * tt, 0.5 * tt);
    }

    // ════════════════════════════════════════════════════════════
    //  Caustics_CubicSample — apply two paired axes as four bilinear height reads.
    // ════════════════════════════════════════════════════════════
    float Caustics_CubicSample(float4 x, float4 z)
    {
        float2 row0 = float2(Caustics_SampleHeight(float2(x.x, z.x)), Caustics_SampleHeight(float2(x.y, z.x)));
        float2 row1 = float2(Caustics_SampleHeight(float2(x.x, z.y)), Caustics_SampleHeight(float2(x.y, z.y)));
        return dot(float2(dot(row0, x.zw), dot(row1, x.zw)), z.zw);
    }

    // ════════════════════════════════════════════════════════════
    //  Caustics_CubicSurface — reconstruct height and slope from one continuous spline.
    // ════════════════════════════════════════════════════════════
    float3 Caustics_CubicSurface(float2 uv)
    {
        float2 texel = uv / _CausticsWaveParams.y - 0.5;
        float2 cell = floor(texel);
        float2 t = texel - cell;
        float4 xValue, xDerivative, zValue, zDerivative;
        Caustics_CubicWeights(t.x, xValue, xDerivative);
        Caustics_CubicWeights(t.y, zValue, zDerivative);
        float4 valueX = Caustics_CubicAxis(cell.x, xValue);
        float4 valueZ = Caustics_CubicAxis(cell.y, zValue);
        float4 slopeX = Caustics_CubicAxis(cell.x, xDerivative);
        float4 slopeZ = Caustics_CubicAxis(cell.y, zDerivative);
        return float3(Caustics_CubicSample(valueX, valueZ),
                      Caustics_CubicSample(slopeX, valueZ), Caustics_CubicSample(valueX, slopeZ));
    }

    // ════════════════════════════════════════════════════════════
    //  Interaction heights are nonperiodic. The simulation already absorbs waves at the boundary.
    // ════════════════════════════════════════════════════════════
    float Caustics_InteractionHeight(float2 uv)
    {
        float h = SAMPLE_TEXTURE2D_LOD(_CausticsInteractionHeight, sampler_CausticsInteractionHeight, uv, 0).r;
        return all(abs(uv - 0.5) <= 0.5) ? h : 0.0;
    }

    float3 Caustics_InteractionSurface(float2 uv)
    {
        float2 dx = float2(_CausticsInteractionParams.z, 0);
        float2 slope = float2(Caustics_InteractionHeight(uv + dx) - Caustics_InteractionHeight(uv - dx),
                              Caustics_InteractionHeight(uv + dx.yx) - Caustics_InteractionHeight(uv - dx.yx));
        slope /= 2.0 * _CausticsInteractionParams.z * _CausticsDomain.z;
        return float3(Caustics_InteractionHeight(uv), slope) * _CausticsTraceParams.z;
    }

    // ════════════════════════════════════════════════════════════
    //  Caustics_Vert — combine world-space height and slope before refraction.
    // ════════════════════════════════════════════════════════════
    Varyings Caustics_Vert(Attributes input)
    {
        float2 uv = input.positionOS.xy;
        float patchSize = _CausticsWaveParams.x;
        float areaSize = _CausticsDomain.z;
        float2 waveUV = uv;
        float3 surface = 0;
        UNITY_BRANCH
        if (_CausticsTraceParams.z > 0.0)
        {
            // Keep vertices on a world lattice when the window shifts by one interaction texel.
            float2 cell = _CausticsDomain.xy * (_CausticsDomain.w / areaSize);
            uv += (round(cell) - cell) / _CausticsDomain.w;
            waveUV = (_CausticsDomain.xy + (uv - 0.5) * areaSize) / patchSize;
            surface = Caustics_InteractionSurface(uv + _CausticsInteractionParams.xy);
        }
        UNITY_BRANCH
        if (_CausticsTraceParams.w > 0.5)
        {
            float3 wave;
            UNITY_BRANCH
            if (_CausticsTraceParams.y > 0.5)
                wave = Caustics_CubicSurface(waveUV);
            else
                wave = Caustics_LinearSurface(waveUV);
            surface += float3(wave.x, wave.yz / (_CausticsWaveParams.y * patchSize));
        }
        float2 slope = surface.yz;
        float3 normal = normalize(float3(-slope.x, 1.0, -slope.y));
        float3 ray = refract(float3(0.0, -1.0, 0.0), normal, 1.0 / 1.333);
        float rayDepthInTiles = max(_CausticsTraceParams.x * patchSize + surface.x, 0.0) / areaSize;
        float2 offsetUV = ray.xz * (rayDepthInTiles / -ray.y);
        float maxOffsetUV = _CausticsWaveParams.w;
        float2 clip = (uv + clamp(offsetUV, -maxOffsetUV, maxOffsetUV)) * 2.0 - 1.0;
        #if UNITY_UV_STARTS_AT_TOP
            clip.y = -clip.y;
        #endif

        Varyings output;
        output.positionCS = float4(clip, 0.5, 1.0);
        output.sourceUV = uv;
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  Caustics_Frag — accumulate incident area per unit receiver area.
    // ════════════════════════════════════════════════════════════
    float4 Caustics_Frag(Varyings input) : SV_Target
    {
        float2 sourceX = ddx(input.sourceUV) * _CausticsGeneratorResolution;
        float2 sourceY = ddy(input.sourceUV) * _CausticsGeneratorResolution;
        float energy = min(abs(sourceX.x * sourceY.y - sourceX.y * sourceY.x), 16.0);
        return float4(energy, 0.0, 0.0, 0.0);
    }

    // ════════════════════════════════════════════════════════════
    //  Caustics_ResolveVert — draw a full-tile triangle.
    // ════════════════════════════════════════════════════════════
    Varyings Caustics_ResolveVert(uint vertexID : SV_VertexID)
    {
        Varyings output;
        output.positionCS = GetFullScreenTriangleVertexPosition(vertexID);
        output.sourceUV = GetFullScreenTriangleTexCoord(vertexID);
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  Caustics_ResolveFrag — filter the energy tile and encode its RGB offsets.
    // ════════════════════════════════════════════════════════════
    float4 Caustics_ResolveFrag(Varyings input) : SV_Target
    {
        float2 uv = input.sourceUV;
        float mip = _CausticsResolveParams.x;
        float dispersion = _CausticsResolveParams.y;
        float3 energy = SAMPLE_TEXTURE2D_LOD(_CausticsEnergy, sampler_CausticsEnergy, uv, mip).rrr;
        UNITY_BRANCH
        if (dispersion > 0.0)
        {
            float2 fringeUV = float2(0.8, 0.6) * (dispersion / _CausticsGeneratorResolution);
            energy.r = SAMPLE_TEXTURE2D_LOD(_CausticsEnergy, sampler_CausticsEnergy, uv - fringeUV, mip).r;
            energy.b = SAMPLE_TEXTURE2D_LOD(_CausticsEnergy, sampler_CausticsEnergy, uv + fringeUV, mip).r;
        }
        return float4(energy, 1.0);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "Accumulate"
            Tags { "LightMode" = "WaterCaustics" }
            Cull Off
            ZWrite Off
            ZTest Always
            Blend One One
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Caustics_Vert
            #pragma fragment Caustics_Frag
            ENDHLSL
        }

        Pass
        {
            Name "ResolveRgb"
            Tags { "LightMode" = "WaterCaustics" }
            Cull Off
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Caustics_ResolveVert
            #pragma fragment Caustics_ResolveFrag
            ENDHLSL
        }
    }
}
