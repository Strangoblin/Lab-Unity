using System;
using System.IO;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace Lab.Neural
{
    public enum NeuralSkySource { URP, White, Gradient, Window, WindowCenter, WindowRing, Hybrid, Classified }

    /// <summary>Import preclassified linear HDR coefficients without copying source panoramas into Assets.</summary>
    [ScriptedImporter(2, "l46sky")]
    public sealed class LightRoutingImporter : ScriptedImporter
    {
        [Serializable] class Emitter { public float degrees = 0; public int samples = 0; }
        [Serializable] class Sky { public float[] pixels = null; public Emitter[] lights = null; }
        [Serializable] class Table { public Sky[] skies = null; }

        public override void OnImportAsset(AssetImportContext ctx)
        {
            const int width = 41, modes = 4, length = width * modes * 4;
            var table = JsonUtility.FromJson<Table>(File.ReadAllText(ctx.assetPath));
            if (table?.skies == null || table.skies.Length == 0)
                throw new InvalidDataException("No L4.6 skies");
            var values = new float[length * table.skies.Length];
            for (int i = 0; i < table.skies.Length; ++i)
            {
                var pixels = table.skies[i].pixels;
                if (pixels?.Length != length || Array.Exists(pixels, x => !float.IsFinite(x)))
                    throw new InvalidDataException($"Invalid L4.6 sky {i}");
                pixels.CopyTo(values, i * length);
                // Preserve L4.6 RGB records. Unused alpha slots reference the detailed
                // clusters in the adaptive row. Older tables can still use that row.
                int centers = i * length + width * 4;
                int detailed = centers + width * 4;
                var lights = table.skies[i].lights;
                if (lights == null) continue;
                if (lights.Length > 4 || lights.Length != values[centers + 3])
                    throw new InvalidDataException($"Invalid source count in sky {i}");
                int start = 0, candidates = 0;
                for (int j = 0; j < lights.Length; ++j)
                {
                    var source = lights[j];
                    if (source == null || !float.IsFinite(source.degrees) || source.degrees < 0
                        || source.samples < 1 || source.samples > 4)
                        throw new InvalidDataException($"Invalid source {j} in sky {i}");
                    if (source.samples == 4)
                    {
                        int offset = centers + (9 + j * 2) * 4;
                        values[offset + 3] = source.degrees * Mathf.Deg2Rad;
                        values[offset + 7] = start + 1;
                        ++candidates;
                    }
                    start += source.samples;
                }
                if (start != values[detailed + 3]) throw new InvalidDataException($"Invalid cluster range in sky {i}");
                values[centers + 7] = candidates;
            }
            var texture = new Texture2D(width, modes * table.skies.Length, TextureFormat.RGBAFloat, false, true)
            {
                name = Path.GetFileNameWithoutExtension(ctx.assetPath),
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            texture.SetPixelData(values, 0);
            texture.Apply(false, true);
            ctx.AddObjectToAsset("LightRouting", texture);
            ctx.SetMainObject(texture);
        }
    }
}
