using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using System;
using System.Collections.Generic;
using System.Linq;
using Object = UnityEngine.Object;

namespace Mine.SSVGI.Editor
{
    /// <summary>Project layouts, scene receiver discovery and safe removal of standalone bakes.</summary>
    internal static class VGILayoutLibrary
    {
        internal static VGIPointLayout[] LayoutsAt(string path) =>
            AssetDatabase.LoadAllAssetsAtPath(path).OfType<VGIPointLayout>().ToArray();

        internal static VGIPointLayout[] Scan() =>
            AssetDatabase.FindAssets("t:VGIPointLayout", new[] { "Assets" })
                .Select(AssetDatabase.GUIDToAssetPath).Distinct().OrderBy(path => path)
                .SelectMany(LayoutsAt).ToArray();

        internal static bool Standalone(VGIPointLayout layout)
        {
            if (!layout || !AssetDatabase.IsMainAsset(layout) || !layout.mesh || !layout.sourceMesh ||
                layout.mesh == layout.sourceMesh) return false;
            string path = AssetDatabase.GetAssetPath(layout);
            return SurfaceBakePipeline.IsAssetPath(path) && AssetDatabase.GetAssetPath(layout.mesh) == path &&
                AssetDatabase.LoadAllAssetsAtPath(path).All(item => item == layout || item == layout.mesh);
        }

        internal static Mesh Source(VGIPointLayout layout) => layout.sourceMesh ? layout.sourceMesh : layout.mesh;

        // ════════════════════════════════════════════════════════════
        //  Discovery — keep only persistent assets when closing a preview scene
        // ════════════════════════════════════════════════════════════

        internal static SSVGIManager[] Managers(Scene scene) => scene.IsValid() && scene.isLoaded
            ? scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<SSVGIManager>(true)).ToArray()
            : Array.Empty<SSVGIManager>();

        internal static IEnumerable<Mesh> ModelMeshes(Object item)
        {
            if (item is Mesh mesh) yield return mesh;
            if (item is GameObject model)
                foreach (var filter in model.GetComponentsInChildren<MeshFilter>(true))
                    yield return filter.sharedMesh;
        }

        internal static Mesh[] SceneMeshes(string path)
        {
            var scene = SceneManager.GetSceneByPath(path);
            bool preview = !scene.isLoaded;
            if (preview) scene = EditorSceneManager.OpenPreviewScene(path);
            try
            {
                if (!scene.IsValid() || !scene.isLoaded) throw new InvalidOperationException("Could not read " + path);
                var managers = Managers(scene);
                return scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<MeshFilter>(true))
                    .Where(filter => (managers.Length == 0 || managers.Any(m => m.IncludesReceiver(filter.gameObject))) &&
                        filter.TryGetComponent<MeshRenderer>(out var renderer) && StaticReceiverBake.CanReceive(filter.sharedMesh, renderer))
                    .Select(filter => filter.sharedMesh).Where(EditorUtility.IsPersistent).Distinct().ToArray();
            }
            finally
            {
                if (preview && scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        // ════════════════════════════════════════════════════════════
        //  Unbind — keep the other receiver indices aligned, including shared meshes
        // ════════════════════════════════════════════════════════════

        internal static bool Uses(SSVGIManager manager, VGIPointLayout layout) =>
            manager.pointLayouts != null && Array.IndexOf(manager.pointLayouts, layout) >= 0;

        internal static void Unbind(SSVGIManager manager, VGIPointLayout layout)
        {
            if (!Uses(manager, layout)) return;
            if (!manager.staticBake || manager.receiverLayoutIndices == null || manager.receivers == null ||
                manager.receiverLayoutIndices.Length != manager.receivers.Length)
                throw new InvalidOperationException("Update legacy receiver bindings first.");
            var keep = new List<MeshFilter>();
            var indices = new List<int>();
            int[] remap = new int[manager.pointLayouts.Length];
            int next = 0;
            for (int i = 0; i < remap.Length; i++)
                remap[i] = manager.pointLayouts[i] == layout ? -1 : next++;
            for (int i = 0; i < manager.receivers.Length; i++)
            {
                int index = manager.receiverLayoutIndices[i];
                if ((uint)index >= remap.Length) throw new InvalidOperationException("Invalid receiver index. Update receivers first.");
                if (remap[index] < 0) continue;
                keep.Add(manager.receivers[i]);
                indices.Add(remap[index]);
            }

            Undo.RecordObject(manager, "Unbind VGI layout");
            manager.receivers = keep.ToArray();
            manager.receiverLayoutIndices = indices.ToArray();
            manager.pointLayouts = manager.pointLayouts.Where(entry => entry != layout).ToArray();
            PrefabUtility.RecordPrefabInstancePropertyModifications(manager);
            EditorUtility.SetDirty(manager);
            EditorSceneManager.MarkSceneDirty(manager.gameObject.scene);
            manager.RefreshGeometry();
            SceneView.RepaintAll();
        }

        // ════════════════════════════════════════════════════════════
        //  Removal — never trash a shared container or a referenced bake
        // ════════════════════════════════════════════════════════════

        internal static void CheckRemoval(VGIPointLayout layout)
        {
            if (!Standalone(layout)) throw new InvalidOperationException("Only standalone layouts can be moved to Trash.");
            string path = AssetDatabase.GetAssetPath(layout);
            if (!AssetDatabase.IsOpenForEdit(layout)) throw new InvalidOperationException("Read-only layout: " + path);
            foreach (var manager in Resources.FindObjectsOfTypeAll<SSVGIManager>())
                if (Uses(manager, layout))
                    throw new InvalidOperationException($"Used by {manager.name}. Unbind it and save the scene first.");

            foreach (string candidate in AssetDatabase.GetAllAssetPaths())
            {
                if (candidate == path || !candidate.StartsWith("Assets/", StringComparison.Ordinal)) continue;
                if (!candidate.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) &&
                    !candidate.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) &&
                    !candidate.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)) continue;
                if (AssetDatabase.GetDependencies(candidate, false).Contains(path))
                    throw new InvalidOperationException("Still referenced by " + candidate + ". Remove the reference and save first.");
            }
        }

        internal static int Trash(VGIPointLayout[] layouts)
        {
            var paths = layouts.Distinct().Select(layout =>
            {
                CheckRemoval(layout);
                return AssetDatabase.GetAssetPath(layout);
            }).ToArray();
            if (paths.Length == 0 || !EditorUtility.DisplayDialog("Move VGI layouts to Trash?",
                "These layouts and their query meshes will be removed. Source models are kept.\n\n" +
                string.Join("\n", paths), "Move to Trash", "Cancel")) return 0;
            int count = 0;
            foreach (string path in paths)
            {
                if (!AssetDatabase.MoveAssetToTrash(path))
                    throw new InvalidOperationException($"Moved {count} layouts. Could not trash {path}");
                count++;
            }
            return count;
        }
    }
}
