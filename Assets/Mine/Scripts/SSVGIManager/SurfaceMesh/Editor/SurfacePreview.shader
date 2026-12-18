Shader "Hidden/Mine/SurfaceMesh/CottagePreview"
{
    SubShader
    {
        Pass
        {
            Name "SurfacePreview"
            Stencil { Ref 1 Comp Always Pass Replace }
            Cull Off
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"

            float4x4 _LocalToClip, _NormalToWorld;
            float4 _Tint;
            int _View;

            struct Attributes
            {
                float3 position : POSITION;
                float3 normal : NORMAL;
                float3 bary : TEXCOORD0;
                float3 edges : TEXCOORD1;
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                float3 normal : TEXCOORD0;
                float3 bary : TEXCOORD1;
                nointerpolation float3 edges : TEXCOORD2;
            };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                o.position = mul(_LocalToClip, float4(v.position, 1));
                o.normal = normalize(mul((float3x3)_NormalToWorld, v.normal));
                o.bary = v.bary;
                o.edges = v.edges;
                return o;
            }

            // Same ordering as SurfaceMesh.EdgeKind.
            float3 EdgeColor(int kind)
            {
                if (kind == 0) return float3(0.11, 0.22, 0.34);
                if (kind == 1) return float3(0.02, 0.92, 0.82);
                if (kind == 2) return float3(1, 0.32, 0.025);
                if (kind == 3) return float3(0.52, 0.66, 1);
                if (kind == 4) return float3(0.7, 0.2, 1);
                return float3(1, 0.025, 0.2);
            }

            float4 Frag(Varyings i) : SV_Target
            {
                float3 n = normalize(i.normal);
                float light = 0.42 + 0.58 * saturate(dot(n, normalize(float3(-0.45, 0.81, -0.5))));
                float3 base = _Tint.rgb * light;
                if (_View < 2) return float4(base, 1);
                if (_View == 5) return float4(n * 0.5 + 0.5, 1);

                float3 dx = ddx(i.bary), dy = ddy(i.bary);
                float3 distancePx = i.bary * rsqrt(max(dx * dx + dy * dy, 1e-12));
                float3 background = (0.024 + base * 0.18) * float3(0.68, 0.86, 1);
                if (_View >= 6) return float4(background, 1);
                if (_View == 3 || _View == 4)
                {
                    // Convert the three barycentric offsets to pixel distances.
                    float det = dx.x * dy.y - dx.y * dy.x;
                    float2 u = float2(dy.y, -dx.y);
                    float2 v = float2(-dy.x, dx.x);
                    float2 p = i.bary.x * u + i.bary.y * v;
                    float radius = min(length(p), min(length(p-u), length(p-v))) / max(abs(det), 1e-12);
                    float alpha = 1 - smoothstep(1.4, 2.5, radius);
                    float3 marker = _View == 3 ? float3(0.1, 1, 0.76) : float3(1, 0.55, 0.08);
                    return float4(lerp(background, marker, alpha), 1);
                }

                float d = min(distancePx.x, min(distancePx.y, distancePx.z));
                int kind = (int)(d == distancePx.x ? i.edges.x : d == distancePx.y ? i.edges.y : i.edges.z);
                float alpha = 1 - smoothstep(0.15, kind == 0 ? 0.8 : 1.35, d);
                return float4(lerp(background, EdgeColor(kind), alpha), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "SurfaceSamples"
            Cull Off
            ZWrite Off
            ZTest LEqual
            Stencil { Ref 1 Comp Equal }
            Blend SrcAlpha OneMinusSrcAlpha, Zero One

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex VertSample
            #pragma fragment FragSample
            #include "UnityCG.cginc"

            StructuredBuffer<float4> _Samples;
            float4x4 _LocalToClip, _PlaneToClip;
            float2 _PixelSize;

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 offset : TEXCOORD0;
                nointerpolation float kind : TEXCOORD1;
            };

            Varyings VertSample(uint id : SV_VertexID)
            {
                const float2 corners[6] = { float2(-1,-1), float2(1,-1), float2(-1,1),
                    float2(-1,1), float2(1,-1), float2(1,1) };
                uint start = 2 * (id / 6);
                Varyings o;
                o.position = mul(_LocalToClip, float4(_Samples[start].xyz, 1));
                o.kind = _Samples[start].w;
                o.offset = corners[id % 6] * (o.kind == 1 ? 3.5 : 2.5);
                float2 delta = o.offset * _PixelSize;
                o.position.xy += delta;
                // Match the triangle depth across the marker in orthographic projection.
                float3 plane = mul((float3x3)_PlaneToClip, _Samples[start + 1].xyz);
                float dz = abs(plane.z) > 1e-6 ? -dot(plane.xy, delta) / plane.z : 0;
                o.position.z += clamp(dz, -0.001, 0.001);
                #if UNITY_REVERSED_Z
                    o.position.z += 1e-6;
                #else
                    o.position.z -= 1e-6;
                #endif
                return o;
            }

            float4 FragSample(Varyings i) : SV_Target
            {
                float3 color = float3(0.08, 0.95, 1);
                if (i.kind == 1) color = float3(1, 0.48, 0.025);
                if (i.kind == 2) color = float3(0.06, 1, 0.27);
                if (i.kind == 3) color = float3(1, 0.045, 0.13);
                float radius = i.kind == 1 ? 3.45 : 2.45;
                return float4(color, 1 - smoothstep(radius - 1.2, radius, length(i.offset)));
            }
            ENDHLSL
        }
    }
}
