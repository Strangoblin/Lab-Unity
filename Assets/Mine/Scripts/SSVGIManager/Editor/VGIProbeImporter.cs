using UnityEngine;
using UnityEditor.AssetImporters;
using System;
using System.Collections.Generic;
using System.IO;
using Mine.Surfaces;
using Sample = Mine.SSVGI.VGIProbeAsset.Sample;

namespace Mine.SSVGI.Editor
{
    /// <summary>读取 Unity 局部坐标的 .vgi 文件。规则平面可用网格简写，任意表面可直接给点。</summary>
    [ScriptedImporter(1, "vgi")]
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
            public Grid[] grids;
        }

        [Serializable]
        struct Grid
        {
            public Vector3 origin, u, v;
            public int columns, rows;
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

            long count = file.samples?.Length ?? 0;
            foreach (var grid in file.grids ?? Array.Empty<Grid>())
            {
                if (grid.columns <= 0 || grid.rows <= 0 || !Unit(grid.u) || !Unit(grid.v) ||
                    !(Mathf.Abs(Vector3.Dot(grid.u, grid.v)) < 0.0001f))
                    throw new InvalidDataException("VGI grid requires positive dimensions and orthonormal axes.");
                count += (long)grid.columns * grid.rows;
                if (count > MaxSamples)
                    throw new InvalidDataException("VGI grid exceeds the template limit.");
            }
            if (count < 1 || count > MaxSamples)
                throw new InvalidDataException($"Expected 1 to {MaxSamples} VGI samples.");

            var samples = new List<Sample>((int)count);
            if (file.samples != null)
                samples.AddRange(file.samples);
            foreach (var grid in file.grids ?? Array.Empty<Grid>())
                Expand(grid, file.spacing, samples);

            bool coarse = false;
            var seen = new HashSet<(Vector3, Vector3)>();
            for (int i = 0; i < samples.Count; i++)
            {
                var p = samples[i];
                if (!float.IsFinite(p.position.sqrMagnitude) || !Unit(p.normal) || p.lastLevel < 0 ||
                    p.lastLevel > SurfaceSampleLod.MaxLevel || !seen.Add((p.position, p.normal)))
                    throw new InvalidDataException($"Invalid or duplicate VGI sample at index {i}.");
                coarse |= p.lastLevel == SurfaceSampleLod.MaxLevel;
            }
            if (!coarse)
                throw new InvalidDataException("Missing VGI LOD 2 sample.");
            return VGIProbeAsset.CreateImported(samples.ToArray(), file.spacing, Hash128.Compute(json));
        }

        static bool Unit(Vector3 v) => Mathf.Abs(v.sqrMagnitude - 1) < 0.0001f;

        static void Expand(Grid grid, float spacing, List<Sample> samples)
        {
            var normal = Vector3.Cross(grid.u, grid.v).normalized;
            for (int row = 0; row < grid.rows; row++)
            for (int column = 0; column < grid.columns; column++)
            {
                int x = column - grid.columns / 2;
                int y = row - grid.rows / 2;
                int level = 0;
                while (level < SurfaceSampleLod.MaxLevel &&
                    x % (2 << level) == 0 && y % (2 << level) == 0)
                    level++;
                samples.Add(new Sample
                {
                    position = grid.origin + (column * grid.u + row * grid.v) * spacing,
                    normal = normal,
                    lastLevel = level
                });
            }
        }
    }
}
