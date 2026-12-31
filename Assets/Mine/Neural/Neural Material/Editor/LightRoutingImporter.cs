using System;
using System.IO;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace Lab.Neural
{
    public enum NeuralSkySource { URP, White, Gradient, Window, WindowCenter, WindowRing, Hybrid, Classified }

    /// <summary>Import preclassified linear HDR coefficients without copying source panoramas into Assets.</summary>
    [ScriptedImporter(1, "l46sky")]
    public sealed class LightRoutingImporter : ScriptedImporter
    {
        [Serializable] class Sky { public float[] pixels = null; }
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
