using UnityEngine;
using UnityEditor.AssetImporters;
using System;
using System.Collections.Generic;
using System.IO;
using Sample = Mine.SSVGI.VGIProbeAsset.Sample;

namespace Mine.SSVGI.Editor
{
    /// <summary>读取 Unity 局部坐标的 .vgi 文件。仅接收显式资产顶点。</summary>
    [ScriptedImporter(2, "vgi")]
    public sealed class VGIProbeImporter : ScriptedImporter
    {
        const int MaxSamples = 262144;

#pragma warning disable CS0649 // JsonUtility populates the file model.
        [Serializable]
        sealed class Document
        {
            public int version;
            public float spacing;
            public Sample[] samples;
        }
#pragma warning restore CS0649

        public override void OnImportAsset(AssetImportContext context)
        {
            var asset = Parse(File.ReadAllText(context.assetPath));
            context.AddObjectToAsset("layout", asset);
            context.SetMainObject(asset);
        }

        public static VGIProbeAsset Parse(string json)
        {
            var file = JsonUtility.FromJson<Document>(json);
            if (file == null || file.version != 1 || !(file.spacing > 0) || !float.IsFinite(file.spacing))
                throw new InvalidDataException("Expected VGI version 1 and finite positive spacing.");

            var samples = file.samples;
            if (samples == null || samples.Length < 1 || samples.Length > MaxSamples)
                throw new InvalidDataException($"Expected 1 to {MaxSamples} explicit VGI vertices.");

            bool coarse = false;
            var seen = new HashSet<(Vector3, Vector3)>();
            for (int i = 0; i < samples.Length; i++)
            {
                var p = samples[i];
                if (!float.IsFinite(p.position.sqrMagnitude) || !Unit(p.normal) || p.lastLevel < 0 ||
                    p.lastLevel > VGIProbeAsset.MaxLevel || !seen.Add((p.position, p.normal)))
                    throw new InvalidDataException($"Invalid or duplicate VGI sample at index {i}.");
                coarse |= p.lastLevel == VGIProbeAsset.MaxLevel;
            }
            if (!coarse)
                throw new InvalidDataException("Missing VGI LOD 2 sample.");
            return VGIProbeAsset.CreateImported(samples, file.spacing, Hash128.Compute(json));
        }

        static bool Unit(Vector3 v) => Mathf.Abs(v.sqrMagnitude - 1) < 0.0001f;
    }
}
