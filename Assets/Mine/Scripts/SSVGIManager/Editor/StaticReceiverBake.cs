using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Mine.SSVGI.Editor
{
    /// <summary>Resolve the scene's Static receivers once in the editor. No asset search in the player.</summary>
    public static class StaticReceiverBake
    {
        public static string Apply(SSVGIManager manager)
        {
            var scene = manager.gameObject.scene;
            if (!scene.IsValid() || !scene.isLoaded || Application.isPlaying)
                throw new InvalidOperationException("Open a scene in Edit Mode.");

            var filters = new List<MeshFilter>();
            var meshes = new Dictionary<Mesh, VGIPointLayout>();
            var skipped = new List<string>();
            foreach (var root in scene.GetRootGameObjects())
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (!manager.IncludesReceiver(filter.gameObject) || !filter.TryGetComponent<MeshRenderer>(out var renderer)) continue;
                var mesh = filter.sharedMesh;
                if (!CanReceive(mesh, renderer))
                {
                    skipped.Add(filter.name);
                    continue;
                }
                filters.Add(filter);
                meshes.TryAdd(mesh, null);
            }

            // Do not silently discard a working pre-migration scene on an empty scan.
            if (filters.Count == 0 && !manager.UsesStaticReceivers)
                return "No eligible meshes. Existing bindings were kept. Check static flags and dynamic layers.";

            int created = 0;
            var sources = meshes.Keys.ToArray();
            try
            {
                for (int i = 0; i < sources.Length; i++)
                {
                    var mesh = sources[i];
                    if (EditorUtility.DisplayCancelableProgressBar("VGI Receivers", mesh.name, (float)i / sources.Length))
                        return "Canceled. Existing bindings were kept. New layouts can be reused.";
                    meshes[mesh] = Resolve(mesh, scene.path, ref created);
                }
            }
            finally { EditorUtility.ClearProgressBar(); }

            var layouts = meshes.Values.Distinct().ToArray();
            var indices = layouts.Select((layout, index) => (layout, index)).ToDictionary(item => item.layout, item => item.index);
            int[] bindings = filters.Select(filter => indices[meshes[filter.sharedMesh]]).ToArray();
            if (!manager.staticBake || !filters.SequenceEqual(manager.receivers) || !layouts.SequenceEqual(manager.pointLayouts)
                || !bindings.SequenceEqual(manager.receiverLayoutIndices))
            {
                Undo.RecordObject(manager, "Update VGI Receivers");
                manager.receivers = filters.ToArray();
                manager.pointLayouts = layouts;
                manager.receiverLayoutIndices = bindings;
                manager.staticBake = true;
                PrefabUtility.RecordPrefabInstancePropertyModifications(manager);
                EditorUtility.SetDirty(manager);
            }
            int restored = RefreshReceiverBindings(manager);
            manager.RefreshGeometry();
            int persistent = filters.Count(f => f.gameObject.isStatic);
            string message = $"Bound {persistent} static and {filters.Count - persistent} dynamic receivers using {layouts.Length} layouts ({created} new).";
            if (restored != 0) message += $" Restored {restored} mesh bindings.";
            if (skipped.Count != 0)
                message += $" Skipped {skipped.Count} unsupported meshes ({string.Join(", ", skipped.Take(4))}).";
            return message;
        }

        internal static bool CanReceive(Mesh mesh, MeshRenderer renderer) =>
            SurfaceBakePipeline.CanBake(mesh) && renderer.sharedMaterial &&
            renderer.sharedMaterial.renderQueue <= (int)RenderQueue.GeometryLast &&
            !renderer.additionalVertexStreams && !renderer.isPartOfStaticBatch;

        // A mesh update can leave an existing MeshRenderer with empty cached bounds.
        // Notify Unity first. If its binding is stale, reconnect the same mesh without
        // replacing the asset or overriding any user-specified renderer bounds.
        public static int RefreshReceiverBindings(SSVGIManager manager)
        {
            if (!manager || Application.isPlaying || manager.receivers == null) return 0;
            int restored = 0;
            foreach (var filter in manager.receivers)
            {
                if (!filter || filter.gameObject.scene != manager.gameObject.scene ||
                    !filter.TryGetComponent<MeshRenderer>(out var renderer) || renderer.isPartOfStaticBatch ||
                    renderer.localBounds.extents.sqrMagnitude != 0f) continue;
                var mesh = filter.sharedMesh;
                if (!mesh || mesh.vertexCount == 0 || !(mesh.bounds.extents.sqrMagnitude > 0f)) continue;
                mesh.MarkModified();
                if (renderer.localBounds.extents.sqrMagnitude == 0f)
                {
                    try { filter.sharedMesh = null; }
                    finally { filter.sharedMesh = mesh; }
                }
                if (renderer.localBounds.extents.sqrMagnitude > 0f) restored++;
            }
            if (restored > 0) SceneView.RepaintAll();
            return restored;
        }

        // The Baker and Update Receivers share a revision-specific path for each source mesh.
        internal static string LayoutPath(Mesh source, string scenePath)
        {
            string sourcePath = AssetDatabase.GetAssetPath(source);
            if (string.IsNullOrEmpty(scenePath) || !scenePath.StartsWith("Assets/", StringComparison.Ordinal))
                throw new InvalidOperationException("Save the scene under Assets before baking layouts.");
            if (string.IsNullOrEmpty(sourcePath) || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out string guid, out long id))
                throw new InvalidOperationException(source.name + " needs a persistent source mesh.");

            // Include the source revision so an edited model never reuses a stale query table.
            string folder = Path.ChangeExtension(scenePath, "SSVGI");
            string revision = AssetDatabase.GetAssetDependencyHash(sourcePath).ToString();
            return $"{folder}/{guid}_{id}_{revision}.asset";
        }

        internal static VGIPointLayout FindExisting(Mesh source, string scenePath, out string path)
        {
            var sourcePath = AssetDatabase.GetAssetPath(source);
            // An explicit scene bake takes precedence over a layout packaged with the mesh.
            path = null;
            if (!string.IsNullOrEmpty(scenePath) && scenePath.StartsWith("Assets/", StringComparison.Ordinal))
            {
                path = LayoutPath(source, scenePath);
                var existing = AssetDatabase.LoadAssetAtPath<VGIPointLayout>(path);
                if (existing && existing.sourceMesh == source && existing.mesh) return existing;
                if (AssetDatabase.LoadMainAssetAtPath(path) || File.Exists(path))
                    throw new InvalidOperationException("Layout path is already in use. Kept " + path);
            }
            if (sourcePath.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
            {
                var bundled = AssetDatabase.LoadAllAssetsAtPath(sourcePath).OfType<VGIPointLayout>()
                    .FirstOrDefault(item => item.mesh == source);
                if (bundled) return bundled;
            }
            return null;
        }

        internal static VGIPointLayout Resolve(Mesh source, string scenePath, ref int created)
        {
            var existing = FindExisting(source, scenePath, out string path);
            if (existing) return existing;
            if (path == null) throw new InvalidOperationException("Save the scene under Assets before baking layouts.");
            string folder = Path.GetDirectoryName(path).Replace('\\', '/');
            var layout = Build(source);
            try
            {
                if (!AssetDatabase.IsValidFolder(folder))
                    AssetDatabase.CreateFolder(Path.GetDirectoryName(scenePath).Replace('\\', '/'), Path.GetFileName(folder));
                AssetDatabase.CreateAsset(layout, path);
                AssetDatabase.AddObjectToAsset(layout.mesh, layout);
                EditorUtility.SetDirty(layout);
                AssetDatabase.SaveAssetIfDirty(layout);
                created++;
                return layout;
            }
            finally { SurfaceBakePipeline.ReleaseTemporary(layout); }
        }

        // Only the query draw uses the split TEXCOORD3 mesh. The object's own MeshFilter,
        // material, lightmap coordinates and vertex attributes remain intact.
        public static VGIPointLayout Build(Mesh source)
        {
            return SurfaceBakePipeline.BakeReceiver(source, source.name, new SurfaceBakePipeline.Settings
            {
                processFields = false
            }, new SurfaceLODBake.Settings());
        }
    }
}
