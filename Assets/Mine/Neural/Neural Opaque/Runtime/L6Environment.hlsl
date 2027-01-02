#ifndef NEURAL_L6_ENVIRONMENT_INCLUDED
#define NEURAL_L6_ENVIRONMENT_INCLUDED
#include "L6EnvWeights.hlsl"

TEXTURE2D(_LightTable);

#if defined(_LOBE_MOMENTS)
    TEXTURE2D(_MomentTable);
    SAMPLER(sampler_MomentTable);
#endif

static const float3 kL6Window = float3(0.5, 0.0, -0.8660254);

// ════════════════════════════════════════════════════════════
//  LightRowL6 / BackgroundSHL6 — reads the existing .l46sky table
//  without coupling to L4 LobeParams structs.
// ════════════════════════════════════════════════════════════
float4 LightRowL6(int mode, int column)
{
    int last = max(0, (int)(_LightTable_TexelSize.w * 0.25) - 1);
    int row = 4 * clamp((int)_SkyIndex, 0, last) + mode;
    return LOAD_TEXTURE2D(_LightTable, int2(column, row));
}

float4 LightRecordL6(int column)
{
    int mode = _Integrator > 3.5 ? 2 : clamp((int)_Integrator, 0, 3);
    return LightRowL6(mode, column);
}

float3 BackgroundSHL6(float3 axis, float r, float second, float2 high)
{
    float x = axis.x, y = axis.y, z = axis.z;
    float3 l1 = x * LightRecordL6(1).rgb + y * LightRecordL6(2).rgb + z * LightRecordL6(3).rgb;
    float3 l2 = x * y * LightRecordL6(4).rgb + y * z * LightRecordL6(5).rgb + z * x * LightRecordL6(6).rgb
              + (x * x - y * y) * LightRecordL6(7).rgb + (3.0 * z * z - 1.0) * LightRecordL6(8).rgb;
    float3 result = LightRecordL6(0).rgb + r * l1 + second * l2;
    UNITY_BRANCH if (_DetailSH > 0.5 && _Integrator > 0.5)
    {
        float2 signal = float2(LightRowL6(0, 1).w, LightRowL6(0, 2).w);
        high *= smoothstep(0.005, 0.02, abs(high) * signal);
        float zz = z * z, a = x * x - y * y, b = 2.0 * x * y, c = x * a - y * b, s = y * a + x * b;
        UNITY_BRANCH if (high.x != 0.0)
            result += high.x * (z * (5.0 * zz - 3.0) * LightRowL6(0, 9).rgb
                      + (5.0 * zz - 1.0) * (x * LightRowL6(0, 10).rgb + y * LightRowL6(0, 11).rgb)
                      + z * (a * LightRowL6(0, 12).rgb + b * LightRowL6(0, 13).rgb)
                      + c * LightRowL6(0, 14).rgb + s * LightRowL6(0, 15).rgb);
        UNITY_BRANCH if (high.y != 0.0)
            result += high.y * ((35.0 * zz * zz - 30.0 * zz + 3.0) * LightRowL6(0, 16).rgb
                      + z * (7.0 * zz - 3.0) * (x * LightRowL6(0, 17).rgb + y * LightRowL6(0, 18).rgb)
                      + (7.0 * zz - 1.0) * (a * LightRowL6(0, 19).rgb + b * LightRowL6(0, 20).rgb)
                      + z * (c * LightRowL6(0, 21).rgb + s * LightRowL6(0, 22).rgb)
                      + (a * a - b * b) * LightRowL6(0, 23).rgb + 2.0 * a * b * LightRowL6(0, 24).rgb);
    }
    return max(0.0, result);
}

// ════════════════════════════════════════════════════════════
//  BodyMomentsL6 — exact 4-point Gauss-Legendre moments of the
//  symmetric Bernstein quadratic body factor against P0..P4.
// ════════════════════════════════════════════════════════════
float3 BodyMomentsL6(float3 diag, float3 off, float nv, float sharpness, out float2 high)
{
    float tv = sqrt(saturate(nv));
    float3 bv = float3((1.0 - tv) * (1.0 - tv), 2.0 * tv * (1.0 - tv), tv * tv);
    float3 row = float3(
        diag.x * bv.x + off.x * bv.y + off.y * bv.z,
        off.x * bv.x + diag.y * bv.y + off.z * bv.z,
        off.y * bv.x + off.z * bv.y + diag.z * bv.z);
    float4 u = float4(0.06943184, 0.33000948, 0.66999052, 0.93056816);
    float k = 1.0 - clamp(sharpness, 0.0, 0.98);
    float4 a = u * rsqrt(u * u + k * k * (1.0 - u * u));
    float4 t = sqrt(a);
    float4 f = row.x * (1.0 - t) * (1.0 - t) + 2.0 * row.y * t * (1.0 - t) + row.z * t * t;
    float4 w = float4(0.34785485, 0.65214515, 0.65214515, 0.34785485);
    float4 response = f * f * a / max(1e-4, a + nv);
    float4 u2 = u * u;
    high = float2(dot(w * u * (5.0 * u2 - 3.0) * 0.5, response),
                  dot(w * ((35.0 * u2 - 30.0) * u2 + 3.0) * 0.125, response));
    return float3(dot(w, response), dot(w * u, response), dot(w * (1.5 * u2 - 0.5), response));
}

float3 DiffuseSkyL6(float3 n)
{
    float3 result = 0.0;
    UNITY_BRANCH if (_Sky > 6.5) result = BackgroundSHL6(n, 2.0 / 3.0, 0.25, float2(0.0, -1.0 / 24.0));
    else if (_Sky < 0.5) result = max(0.0, EvaluateAmbientProbe(n));
    else if (_Sky < 1.5) result = 1.0;
    else if (_Sky < 2.5 || _Sky > 5.5)
        result = float3(0.5, 0.55, 0.6) + float3(0.4, 0.15, -0.35) * (2.0 / 3.0) * dot(n, float3(0.0, 0.8, -0.6));
    else result = float3(12.0, 7.0, 3.0) * (2.0 / 75.0) * saturate(dot(n, kL6Window));
    return result;
}

float3 BodySkyL6(float3 axis, float3 diag, float3 off, float nv, float sharpness)
{
    float2 high;
    float3 moments = BodyMomentsL6(diag, off, nv, sharpness, high);
    float3 light = 0.0;
    UNITY_BRANCH if (_Sky > 6.5 && _BodySH > 0.5)
    {
        float denom = max(1e-12, moments.x);
        float2 bands = moments.yz / denom;
        light = BackgroundSHL6(axis, bands.x, bands.y, high / denom);
    }
    else light = DiffuseSkyL6(axis);
    return moments.x * light;
}

float3 FilterSkyL6(float3 mean, float3 pos, float2 uv)
{
    float len = max(length(mean), 1e-6);
    float3 axis = mean / len;
    float r = clamp(len, 0.01, 0.995);
    float3 result = 0.0;
    UNITY_BRANCH if (_Sky > 6.5)
    {
        float a = saturate(len);
        float a4 = a * a * a * a;
        result = BackgroundSHL6(axis, a, 2.0 * a * a / (3.0 - a * a), a4 * a * a * float2(1.0, a4));
    }
    else if (_Sky < 0.5)
    {
        float roughness = saturate(max(0.5 + 2.0 * (0.8674 - r), 0.8 + 4.0 * (0.7255 - r)));
        result = GlossyEnvironmentReflection(axis, pos, roughness, 1.0, uv, true);
    }
    else if (_Sky < 1.5) result = 1.0;
    else if (_Sky < 2.5 || _Sky > 5.5)
        result = float3(0.5, 0.55, 0.6) + float3(0.4, 0.15, -0.35) * dot(mean, float3(0.0, 0.8, -0.6));
    else
    {
        float k = r * (3.0 - r * r) / (1.0 - r * r);
        float h = max(length(k * axis + 75.0 * kL6Window), 1e-4);
        float integral = (k / h) * exp(min(0.0, h - k - 75.0)) * (1.0 - exp(-2.0 * h)) / (1.0 - exp(-2.0 * k));
        result = float3(12.0, 7.0, 3.0) * integral;
    }
    return result;
}

float3 ExplicitSourcesL6(LobeParamsL6 p, float3x3 frame, float3 v)
{
    float3 result = 0.0;
    int count = clamp((int)LightRecordL6(0).w, 0, 16);
    UNITY_LOOP for (int i = 0; i < count; ++i)
    {
        float3 incoming = mul(frame, LightRecordL6(9 + 2 * i).xyz);
        float3 parts = LobeResponseL6(p, incoming, v);
        result += LightRecordL6(10 + 2 * i).rgb * (parts.x + parts.y + parts.z);
    }
    return result;
}

float3 KnownWindowL6(LobeParamsL6 p, float3x3 frame, float3 v)
{
    float3 parts = 0.0;
    if (_Sky < 4.5)
        parts = LobeResponseL6(p, mul(frame, kL6Window), v);
    else
    {
        const float z = 1.0 - 1.0 / 75.0;
        float r = sqrt(1.0 - z * z);
        float3 center = z * mul(frame, kL6Window);
        float3 x = r * mul(frame, float3(0.8660254, 0.0, 0.5));
        float3 y = r * mul(frame, float3(0.0, 1.0, 0.0));
        parts = 0.25 * (LobeResponseL6(p, center + x, v) + LobeResponseL6(p, center - x, v)
                      + LobeResponseL6(p, center + y, v) + LobeResponseL6(p, center - y, v));
    }
    return float3(12.0, 7.0, 3.0) * (2.0 / 75.0) * (parts.x + parts.y + parts.z);
}

// ════════════════════════════════════════════════════════════
//  EnvironmentMomentsL6 — 320 KiB preset cache (down to nv=0.02)
//  with exact live-network fallback for custom codes/edited shapes.
// ════════════════════════════════════════════════════════════
void EnvironmentMomentsL6(float3 shape, float2 xy, float nv,
                          out float4 a, out float4 d, out float4 e, out float4 h)
{
    a = d = e = h = 0.0;
    float nvClamped = clamp(nv, 0.02, 1.0);
    bool tableReady = false;
    float2 uv = 0.0;
    const float2 stepUV = float2(0.0, 32.0 / 640.0);
    #if defined(_LOBE_MOMENTS)
        int preset = (int)_Preset;
        tableReady = (preset >= 0 && preset <= 5 && all(_MomentTable_TexelSize.zw == float2(64.0, 640.0)));
        if (tableReady)
        {
            float theta = acos(nvClamped) / acos(0.02);
            float phi = atan2(abs(xy.y), max(abs(xy.x), 1e-7)) * (2.0 / PI);
            float tile = preset == 5 ? 2.0 : (float)preset;
            float2 pixel = 0.5 + saturate(float2(theta, phi)) * float2(63.0, 31.0);
            pixel.y += tile * 128.0;
            uv = pixel * _MomentTable_TexelSize.xy;
        }
    #endif

    // Separate Peak and Sheen cache gates so editing PeakWidth never disturbs Sheen (and vice versa).
    #if defined(_LOBE_MOMENTS)
        UNITY_BRANCH if (tableReady && _PeakWidth == 1.0)
        {
            a = SAMPLE_TEXTURE2D_LOD(_MomentTable, sampler_MomentTable, uv, 0);
            d = SAMPLE_TEXTURE2D_LOD(_MomentTable, sampler_MomentTable, uv + stepUV, 0);
            e = SAMPLE_TEXTURE2D_LOD(_MomentTable, sampler_MomentTable, uv + 2.0 * stepUV, 0);
        }
        else
    #endif
    {
        float2 codeXY = log2(max(shape.xy, 1e-6));
        float xyScale = sqrt(saturate(1.0 - nvClamped * nvClamped) / max(dot(xy, xy), 1e-10));
        float2 xyUnit = dot(xy, xy) > 1e-10 ? abs(xy) * xyScale : float2(0.0, 0.0);
        EnvPeakL6((codeXY - float2(1.0, 2.0)) * 0.5,
                  2.0 * float3(xyUnit, nvClamped) - 1.0, a, d, e);
    }

    #if defined(_LOBE_MOMENTS)
        UNITY_BRANCH if (tableReady && _SheenPower == 1.0)
        {
            h = SAMPLE_TEXTURE2D_LOD(_MomentTable, sampler_MomentTable, uv + 3.0 * stepUV, 0);
        }
        else
    #endif
    {
        float codeW = log2(max(shape.z, 1e-6));
        EnvSheenL6(float2(codeW / 3.0, 2.0 * nvClamped - 1.0), h);
    }
}

float3 FilteredEnvironmentL6(LobeParamsL6 p, float3x3 frame, float3 v, float3 pos, float2 uv)
{
    float nv = saturate(v.z);
    float3 n = frame[2];
    float3 bodyAxis = mul(BodyAxisTSL6(), frame);
    float3 body = BodySkyL6(bodyAxis, p.frontDiag, p.frontOff, nv, _FrontSharpness)
                + BodySkyL6(-bodyAxis, p.backDiag, p.backOff, nv, _BackSharpness);

    float s, c;
    sincos(radians(_PeakRotation), s, c);
    float3 t = c * frame[0] + s * frame[1];
    float3 b = c * frame[1] - s * frame[0];
    float2 xy = mul(float2x2(c, s, -s, c), v.xy);
    float3x3 axes = float3x3(xy.x < 0.0 ? -t : t, xy.y < 0.0 ? -b : b, n);

    float4 a, d, e, h;
    EnvironmentMomentsL6(p.shape, xy, nv, a, d, e, h);
    float3 w = exp2(clamp(float3(a.x, d.x, e.x), -24.0, 8.0)) * p.gain.x;

    // Reflection symmetry blending across tangent/bitangent axes prevents finite-fit seams.
    float2 blend = saturate(abs(xy) / 0.035);
    float2 pair = lerp(w.xz, w.zx, 0.5 * (1.0 - blend.x));
    w.xz = pair;
    float3 middle = 0.5 * (a.yzw + e.yzw * float3(-1.0, 1.0, 1.0));
    a.yzw = lerp(middle, a.yzw, blend.x);
    e.yzw = lerp(middle * float3(-1.0, 1.0, 1.0), e.yzw, blend.x);
    d.y *= blend.x;
    a.z *= blend.y;
    d.z *= blend.y;
    e.z *= blend.y;

    float3 peak = 0.0;
    bool split = _PeakSamples > 2.0 || (_PeakSamples < 0.5 && p.shape.y > 1.5 * p.shape.x);
    UNITY_BRANCH if (!split)
    {
        float total = w.x + w.y + w.z;
        float3 mu = (w.x * a.yzw + w.y * d.yzw + w.z * e.yzw) / max(total, 1e-12);
        peak = total * FilterSkyL6(mul(mu, axes), pos, uv);
    }
    else
    {
        peak = w.x * FilterSkyL6(mul(a.yzw, axes), pos, uv)
             + w.y * FilterSkyL6(mul(d.yzw, axes), pos, uv)
             + w.z * FilterSkyL6(mul(e.yzw, axes), pos, uv);
    }

    float3 along = (v.x * frame[0] + v.y * frame[1]) / max(0.035, length(v.xy));
    float3 sheen = p.gain.y * exp2(clamp(h.x, -24.0, 8.0)) * FilterSkyL6(h.y * along + h.w * n, pos, uv);
    return body * max(0.0, _Gain.x) + peak * max(0.0, _Gain.y) + sheen * max(0.0, _Gain.z);
}

float3 LobeEnvironmentL6(LobeParamsL6 p, float3x3 frame, float3 v, float3 pos, float2 uv)
{
    float3 result = 0.0;
    UNITY_BRANCH if (_Sky > 6.5) result = ExplicitSourcesL6(p, frame, v);
    else if (_Sky > 3.5) result = KnownWindowL6(p, frame, v);
    UNITY_BRANCH if ((_Sky < 3.5 || _Sky > 5.5) && _Sweep < 2.5)
        result += FilteredEnvironmentL6(p, frame, v, pos, uv);
    return result;
}

float3 EnvironmentSweepL6(float2 uv)
{
    float nv = 0.02 + 0.98 * uv.y;
    float s, c;
    sincos(2.0 * PI * uv.x, s, c);
    float3 v = float3(float2(c, s) * sqrt(saturate(1.0 - nv * nv)), nv);
    float3x3 frame = float3x3(1, 0, 0, 0, 1, 0, 0, 0, -1);
    if (_Sky > 6.5)
    {
        float y = 2.0 * uv.y - 1.0;
        float r = sqrt(saturate(1.0 - y * y));
        float3 n = float3(r * s, y, -r * c);
        float3 t = float3(c, 0.0, s);
        float2 q = frac(float2(5.0 * uv.x + 8.0 * uv.y, 3.0 * uv.x + 5.0 * uv.y));
        nv = 0.02 + 0.98 * q.y;
        sincos(2.0 * PI * q.x, s, c);
        v = float3(float2(c, s) * sqrt(saturate(1.0 - nv * nv)), nv);
        frame = float3x3(t, cross(n, t), n);
    }
    return LobeEnvironmentL6(PrepareLobesL6(), frame, v, 0.0, uv);
}
#endif
