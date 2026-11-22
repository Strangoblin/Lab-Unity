// ════════════════════════════════════════════════════════════
//  RampBaker — 把 ColorRampAsset 的 stop 数组烘焙为 1D 色带纹理
//
//  输出 Texture2D(width×1, RGBAHalf, linear)；shader 按 float2(t, 0.5)
//  一次采样。位置插值（Linear / Constant / Ease）与颜色路径
//  （LinearRGB / SrgbHSV / Spiral）全部在 CPU 烘焙阶段写入 texel，
//  运行时不需要循环 stop 或做色彩空间转换。
// ════════════════════════════════════════════════════════════

using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Mine.RampBaker
{
    /// <summary>
    /// 色带烘焙服务：无状态静态类，Bake 产出一张 1D 纹理，
    /// 所有权移交调用方（窗口生命周期内销毁）。
    /// </summary>
    public static class RampBaker
    {
        public const int MinResolution = 16;
        public const int MaxResolution = 1024;
        public const int DefaultResolution = 256;

        private const float k_NeutralSaturation = 1e-4f;
        private const float k_PositionEpsilon    = 1e-6f;

        // ════════════════════════════════════════════════════════
        //  公开 API — Bake / Evaluate / Diagnostics
        // ════════════════════════════════════════════════════════

        /// <summary>按资产设置烘焙色带纹理；结果由调用方负责销毁。</summary>
        public static Texture2D Bake(ColorRampAsset asset)
        {
            if (asset == null)
            {
                Debug.LogError("RampBaker: asset is null.");
                return null;
            }

            Texture2D texture = Bake(
                asset.Stops,
                asset.Interpolation,
                asset.ColorMode,
                asset.Resolution,
                asset.ArcDirection,
                asset.ArcTurns);

            if (texture != null && !string.IsNullOrEmpty(asset.name))
            {
                texture.name = asset.name + " Ramp";
            }

            return texture;
        }

        /// <summary>按显式参数烘焙色带纹理；结果由调用方负责销毁。</summary>
        public static Texture2D Bake(
            IReadOnlyList<RampStop> stops,
            RampInterpolation interpolation,
            RampColorMode colorMode,
            int resolution,
            float arcDirection,
            float arcTurns)
        {
            resolution = Mathf.Clamp(resolution, MinResolution, MaxResolution);

            List<RampStop> prepared = PrepareStops(stops);
            var texture = new Texture2D(resolution, 1, TextureFormat.RGBAHalf, false, true)
            {
                name       = "ColorRamp",
                filterMode = FilterMode.Bilinear,
                wrapMode   = TextureWrapMode.Clamp,
                anisoLevel = 0
            };

            var pixels = new Color[resolution];
            for (int i = 0; i < resolution; i++)
            {
                float t = resolution <= 1 ? 0f : i / (float)(resolution - 1);
                pixels[i] = EvaluatePrepared(prepared, interpolation, colorMode, t, arcDirection, arcTurns);
            }

            texture.SetPixels(pixels);
            texture.Apply(false, false);
            return texture;
        }

        /// <summary>CPU 求值，供预览 / 测试；与烘焙使用同一套插值。</summary>
        public static Color Evaluate(ColorRampAsset asset, float t)
        {
            if (asset == null)
            {
                return Color.black;
            }

            return EvaluatePrepared(
                PrepareStops(asset.Stops),
                asset.Interpolation,
                asset.ColorMode,
                t,
                asset.ArcDirection,
                asset.ArcTurns);
        }

        /// <summary>打印首 / 中 / 尾像素，供烘焙后快速核对。</summary>
        public static void LogDiagnostics(Texture2D texture)
        {
            if (texture == null)
            {
                return;
            }

            if (!texture.isReadable)
            {
                Debug.LogWarning("RampBaker: texture is not readable; diagnostics skipped.");
                return;
            }

            int last = texture.width - 1;
            Debug.Log(
                $"RampBaker Diagnostics ({texture.width}×{texture.height}):\n"
                + $"  first = {texture.GetPixel(0, 0)}\n"
                + $"  mid   = {texture.GetPixel(texture.width / 2, 0)}\n"
                + $"  last  = {texture.GetPixel(last, 0)}");
        }

        // ════════════════════════════════════════════════════════
        //  私有辅助 — stop 准备 / 求值 / 插值 / 颜色路径
        // ════════════════════════════════════════════════════════

        /// <summary>复制、钳制、稳定排序并合并同位置 stop；空数组回落到黑白。</summary>
        private static List<RampStop> PrepareStops(IReadOnlyList<RampStop> stops)
        {
            var result = new List<RampStop>();
            if (stops != null)
            {
                for (int i = 0; i < stops.Count; i++)
                {
                    RampStop stop = stops[i];
                    stop.position = Mathf.Clamp01(stop.position);
                    result.Add(stop);
                }
            }

            if (result.Count == 0)
            {
                result.Add(new RampStop { color = Color.black, position = 0f });
                result.Add(new RampStop { color = Color.white, position = 1f });
            }

            // OrderBy 是稳定排序；同位置时保留后加入的 stop
            result = result.OrderBy(stop => stop.position).ToList();

            for (int i = result.Count - 1; i > 0; i--)
            {
                if (Mathf.Abs(result[i].position - result[i - 1].position) < k_PositionEpsilon)
                {
                    result.RemoveAt(i - 1);
                }
            }

            return result;
        }

        /// <summary>在已排序 stop 上求 t 处颜色；两端按首 / 尾 stop 延伸。</summary>
        private static Color EvaluatePrepared(
            List<RampStop> stops,
            RampInterpolation interpolation,
            RampColorMode colorMode,
            float t,
            float arcDirection,
            float arcTurns)
        {
            t = Mathf.Clamp01(t);

            if (stops.Count == 1)
            {
                return stops[0].color;
            }

            if (t <= stops[0].position)
            {
                return stops[0].color;
            }

            int last = stops.Count - 1;
            if (t >= stops[last].position)
            {
                return stops[last].color;
            }

            int right = 1;
            while (right < last && stops[right].position <= t)
            {
                right++;
            }

            RampStop a = stops[right - 1];
            RampStop b = stops[right];
            float span = b.position - a.position;
            float u = span > k_PositionEpsilon ? (t - a.position) / span : 1f;

            u = ApplyInterpolation(u, interpolation);
            return Blend(a.color, b.color, u, colorMode, arcDirection, arcTurns);
        }

        /// <summary>段内位置曲线：Linear / Constant（左端常量）/ Ease（smoothstep）。</summary>
        private static float ApplyInterpolation(float u, RampInterpolation interpolation)
        {
            switch (interpolation)
            {
                case RampInterpolation.Constant:
                    return u >= 1f ? 1f : 0f;
                case RampInterpolation.Ease:
                    return u * u * (3f - 2f * u);
                default:
                    return u;
            }
        }

        /// <summary>按颜色模式混合两端；alpha 始终线性插值。</summary>
        private static Color Blend(
            Color a,
            Color b,
            float u,
            RampColorMode colorMode,
            float arcDirection,
            float arcTurns)
        {
            switch (colorMode)
            {
                case RampColorMode.SrgbHSV:
                    return BlendHsv(a, b, u, false, 1f, 0f);
                case RampColorMode.Spiral:
                    return BlendHsv(a, b, u, true, arcDirection, arcTurns);
                default:
                    return Color.LerpUnclamped(a, b, u);
            }
        }

        /// <summary>
        /// HSV / Spiral 路径：在 sRGB 编码空间做色相插值，再转回线性。
        /// directed = false 取最短弧；directed = true 沿 direction 扫并叠加 turns 圈。
        /// </summary>
        private static Color BlendHsv(
            Color a,
            Color b,
            float u,
            bool directed,
            float direction,
            float turns)
        {
            Color sa = ToPickerSpace(a);
            Color sb = ToPickerSpace(b);

            Color.RGBToHSV(sa, out float h0, out float s0, out float v0);
            Color.RGBToHSV(sb, out float h1, out float s1, out float v1);

            // 近中性端色相无意义，借用另一端避免从随机色相起扫
            if (s0 < k_NeutralSaturation) h0 = h1;
            if (s1 < k_NeutralSaturation) h1 = h0;

            float dh = h1 - h0;
            float dir = direction < 0f ? -1f : 1f;

            if (directed)
            {
                dh = dir > 0f ? Mathf.Repeat(dh, 1f) : -Mathf.Repeat(-dh, 1f);
                dh += dir * Mathf.Max(turns, 0f);
            }
            else
            {
                dh -= Mathf.Floor(dh + 0.5f);
            }

            float h = Mathf.Repeat(h0 + dh * u, 1f);
            float s = Mathf.LerpUnclamped(s0, s1, u);
            float v = Mathf.LerpUnclamped(v0, v1, u);

            Color rgb = FromPickerSpace(Color.HSVToRGB(h, s, v, true));
            rgb.a = Mathf.LerpUnclamped(a.a, b.a, u);
            return rgb;
        }

        /// <summary>线性颜色 → 取色器空间（Linear 项目下为 sRGB 编码）。</summary>
        private static Color ToPickerSpace(Color color)
        {
            return QualitySettings.activeColorSpace == ColorSpace.Linear ? color.gamma : color;
        }

        /// <summary>取色器空间 → 线性颜色（Linear 项目下为 sRGB 解码）。</summary>
        private static Color FromPickerSpace(Color color)
        {
            return QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color;
        }
    }
}
