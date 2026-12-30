using System;
using System.IO;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Mine.SSVGI.Editor
{
    /// <summary>GI 点烘焙入口：基础生成 → 场处理 → 网格/布局写回。</summary>
    public static class SurfaceBakePipeline
    {
        public enum BaseSampling { Chord, Geodesic, Weighted, Direct }

        [Serializable]
        public sealed class Settings
        {
            public BaseSampling sampling = BaseSampling.Chord;
            [Min(.01f)] public float spacing = .18f;
            [Min(0)] public int budget = 0;
            public bool processFields = true;
            public SurfacePointBaker.FieldSettings fields = new();

            public Settings Clone()
            {
                var copy = new Settings { sampling = sampling, spacing = spacing, budget = budget, processFields = processFields };
                var source = fields ?? new SurfacePointBaker.FieldSettings();
                copy.fields = new SurfacePointBaker.FieldSettings
                {
                    geometry = source.geometry, visibility = source.visibility, evaluation = source.evaluation,
                    geometryWeight = source.geometryWeight, visibilityWeight = source.visibilityWeight,
                    evaluationWeight = source.evaluationWeight, passes = source.passes,
                    evaluatorSamples = source.evaluatorSamples, evaluatorRays = source.evaluatorRays
                };
                return copy;
            }
        }

        public sealed class Result
        {
            public VGIPointLayout baseline, layout;
            public SurfacePointBaker.FieldSummary summary;
            public SurfaceEvaluator.Measurement[] baselineSamples, processedSamples;
        }

        internal static bool CanBake(Mesh source) => source && source.subMeshCount == 1 &&
            source.GetTopology(0) == MeshTopology.Triangles && source.HasVertexAttribute(VertexAttribute.Normal) &&
            source.GetIndexCount(0) > 0;

        public static VGIPointLayout BakeReceiver(Mesh source, string name, Settings settings, SurfaceLODBake.Settings lod)
        {
            if (!CanBake(source))
                throw new ArgumentException("Select a single-submesh triangle mesh with normals.");

            Mesh readable = null;
            Result result = null;
            try
            {
                if (!source.isReadable)
                {
                    readable = new Mesh { indexFormat = source.indexFormat };
                    CopyGeometry(source, readable);
                }
                result = Bake(readable ? readable : source, Vector3.one, name, settings, false);
                // The readable copy, when needed, only lives for this bake.
                result.layout.sourceMesh = source;
                return SurfaceLODBake.BakeFromLayout(result.layout, lod);
            }
            finally
            {
                if (result != null)
                {
                    if (result.baseline != result.layout) ReleaseTemporary(result.baseline);
                    ReleaseTemporary(result.layout);
                }
                if (readable) UnityEngine.Object.DestroyImmediate(readable);
            }
        }

        internal static void ReleaseTemporary(VGIPointLayout layout)
        {
            if (!layout || EditorUtility.IsPersistent(layout)) return;
            if (layout.mesh && !EditorUtility.IsPersistent(layout.mesh))
                UnityEngine.Object.DestroyImmediate(layout.mesh);
            UnityEngine.Object.DestroyImmediate(layout);
        }

        public static Result Bake(Mesh source, Vector3 scale, string name, Settings settings, bool measureBaseline = true)
        {
            if (!source) throw new ArgumentNullException(nameof(source));
            settings ??= new Settings();
            settings.fields ??= new SurfacePointBaker.FieldSettings();
            if (string.IsNullOrWhiteSpace(name)) name = source.name;

            VGIPointLayout baseLayout;
            if (settings.sampling == BaseSampling.Chord)
            {
                baseLayout = SurfacePointBaker.BakeChordLayout(source, scale, settings.spacing, name, settings.budget);
            }
            else
            {
                var mode = settings.sampling == BaseSampling.Direct ? SurfacePointBaker.Sampling.Direct
                    : settings.sampling == BaseSampling.Weighted ? SurfacePointBaker.Sampling.Weighted
                    : SurfacePointBaker.Sampling.Geodesic;
                if (settings.budget <= 0)
                    throw new ArgumentException(settings.sampling + " requires a positive point budget.");
                baseLayout = SurfacePointBaker.Bake(source, scale, settings.spacing, name, mode, settings.budget, out _);
            }

            var result = new Result { baseline = baseLayout, layout = baseLayout };
            try
            {
                if (settings.processFields)
                {
                    result.layout = SurfacePointBaker.ApplyFieldProcessing(source, scale, baseLayout, settings.fields, out var summary);
                    result.summary = summary;
                    result.baselineSamples = summary.baselineMeasurements;
                    result.processedSamples = summary.processedMeasurements;
                }
                else if (measureBaseline)
                {
                    var evaluator = new SurfaceEvaluator(baseLayout, settings.fields.evaluatorSamples, settings.fields.evaluatorRays);
                    result.baselineSamples = evaluator.Evaluate();
                    result.processedSamples = result.baselineSamples;
                }
                result.baseline.sourceMesh = source;
                result.layout.sourceMesh = source;
                return result;
            }
            catch
            {
                if (result.layout != baseLayout) ReleaseTemporary(result.layout);
                ReleaseTemporary(baseLayout);
                throw;
            }
        }

        public static SurfaceEvaluator.Measurement[] Evaluate(VGIPointLayout layout, int samples = 2048, int rays = 64) =>
            new SurfaceEvaluator(layout, samples, rays).Evaluate();

        internal static bool IsAssetPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !path.StartsWith("Assets/", StringComparison.Ordinal) ||
                !path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) || path.Contains('\\') ||
                Path.GetFileNameWithoutExtension(path).Length == 0) return false;
            foreach (string part in path.Split('/'))
                if (part == "." || part == ".." || string.IsNullOrWhiteSpace(part)) return false;
            return true;
        }

        // Save a standalone layout and its owned query mesh. Never replace a source Mesh or an asset bundle.
        public static string Save(VGIPointLayout layout, string assetPath, bool replaceExisting = false)
        {
            if (!layout || !layout.mesh || !EditorUtility.IsPersistent(layout.sourceMesh) || layout.mesh == layout.sourceMesh)
                throw new ArgumentException("A persistent source mesh and a separate query mesh are required.");
            if (!IsAssetPath(assetPath))
                throw new ArgumentException("Use an .asset path inside Assets.");
            var existing = AssetDatabase.LoadMainAssetAtPath(assetPath);
            if (existing == layout) return assetPath;
            if (!replaceExisting && existing)
            {
                assetPath = AssetDatabase.GenerateUniqueAssetPath(assetPath);
                existing = null;
            }
            if (existing && (!(existing is VGIPointLayout target) || !target.mesh ||
                target.mesh == target.sourceMesh || target.mesh == layout.sourceMesh ||
                AssetDatabase.GetAssetPath(target.mesh) != assetPath ||
                target.sourceMesh != layout.sourceMesh))
                throw new InvalidOperationException("The target is not a standalone layout for this mesh.");
            if (!existing && File.Exists(assetPath))
                throw new InvalidOperationException("The target file is already in use.");

            EnsureFolder(assetPath);
            if (existing is VGIPointLayout saved)
            {
                Mesh query = saved.mesh;
                EditorUtility.CopySerialized(layout.mesh, query);
                EditorUtility.CopySerialized(layout, saved);
                saved.mesh = query;
                query.MarkModified();
                EditorUtility.SetDirty(query);
                EditorUtility.SetDirty(saved);
                AssetDatabase.SaveAssetIfDirty(saved);
            }
            else
            {
                var copy = UnityEngine.Object.Instantiate(layout);
                copy.name = layout.name;
                copy.mesh = UnityEngine.Object.Instantiate(layout.mesh);
                copy.mesh.name = layout.mesh.name;
                try
                {
                    AssetDatabase.CreateAsset(copy, assetPath);
                    AssetDatabase.AddObjectToAsset(copy.mesh, copy);
                    EditorUtility.SetDirty(copy);
                    AssetDatabase.SaveAssetIfDirty(copy);
                }
                finally { ReleaseTemporary(copy); }
            }
            return assetPath;
        }

        public static void RefreshSceneManagers(VGIPointLayout layout = null)
        {
            foreach (var manager in UnityEngine.Object.FindObjectsByType<SSVGIManager>(FindObjectsInactive.Include))
            {
                if (!manager || (layout && (manager.pointLayouts == null || Array.IndexOf(manager.pointLayouts, layout) < 0))) continue;
                StaticReceiverBake.RefreshReceiverBindings(manager);
                manager.RefreshGeometry();
            }
        }

        static void CopyGeometry(Mesh source, Mesh copy)
        {
            using var data = MeshUtility.AcquireReadOnlyMeshData(source);
            var mesh = data[0];
            using var vertices = new NativeArray<Vector3>(mesh.vertexCount, Allocator.Temp);
            using var indices = new NativeArray<int>(mesh.GetSubMesh(0).indexCount, Allocator.Temp);
            mesh.GetVertices(vertices);
            copy.SetVertices(vertices);
            mesh.GetNormals(vertices);
            copy.SetNormals(vertices);
            mesh.GetIndices(indices, 0);
            copy.SetIndices(indices, MeshTopology.Triangles, 0);
        }

        static void EnsureFolder(string assetPath)
        {
            string dir = Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
            if (string.IsNullOrEmpty(dir) || AssetDatabase.IsValidFolder(dir)) return;
            var parts = dir.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(current, parts[i]);
                current = next;
            }
        }
    }
}
