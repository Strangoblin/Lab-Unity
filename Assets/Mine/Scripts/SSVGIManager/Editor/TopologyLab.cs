using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Sampling = Mine.SSVGI.Editor.SurfacePointBaker.Sampling;
using Object = UnityEngine.Object;

namespace Mine.SSVGI.Editor
{
    /// <summary>Four static test strips. The first and last differ only in the direction of their diagonal.</summary>
    public static class TopologyLab
    {
        const string Demo = "Assets/Mine/Scripts/SSVGIManager/Demo/";
        public const float Spacing = .18f;
        public static readonly string[] Names = { "Plane A", "Fold", "Wave", "Plane B" };
        public static readonly int[] Budget = { 64, 136, 104, 64 };

        // The coordinates below are the source geometry only. Sampling has no knowledge of the profiles.
        internal static Vector2[] Profile(int id)
        {
            if (id == 1)
                return new Vector2[] {
                    new(-.81f,-.4f), new(-.23f,-.4f), new(-.14f,-.37f), new(-.1f,-.29f),
                    new(-.1f,.38f), new(-.07f,.45f), new(0,.48f), new(.07f,.45f), new(.1f,.38f),
                    new(.1f,-.29f), new(.14f,-.37f), new(.23f,-.4f), new(.81f,-.4f) };
            if (id == 2)
                return Enumerable.Range(0,33).Select(i => {
                    float x = i / 32f;
                    return new Vector2(1.62f*(x-.5f), .34f*Mathf.Sin(2*Mathf.PI*(x*x+.5f*x)));
                }).ToArray();
            return new Vector2[] { new(-.81f,0), new(.81f,0) };
        }

        static Mesh Strip(int id)
        {
            var profile = Profile(id);
            int rows = id == 1 || id == 2 ? 8 : 1;
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var triangles = new List<int>();
            for (int i = 0; i < profile.Length; i++)
            {
                Vector2 tangent = (profile[i]-profile[Math.Max(0,i-1)]).normalized +
                    (profile[Math.Min(profile.Length-1,i+1)]-profile[i]).normalized;
                var normal = new Vector3(tangent.y,0,-tangent.x).normalized;
                for (int j = 0; j <= rows; j++)
                {
                    int a = vertices.Count;
                    vertices.Add(new Vector3(profile[i].x, j * 2f / rows, profile[i].y));
                    normals.Add(normal);
                    if (i+1 == profile.Length || j == rows) continue;
                    int b = a + rows + 1;
                    triangles.AddRange(id == 3 ? new[] { a,a+1,b, b,a+1,b+1 }
                        : new[] { a,a+1,b+1, a,b+1,b });
                }
            }
            var mesh = new Mesh {name = Names[id]};
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTriangles(triangles,0);
            return mesh;
        }

        public static VGIPointLayout Generate(int id, Sampling mode, out SurfacePointBaker.Analysis trace)
            => Generate(id,mode,Budget[id],out trace);

        public static VGIPointLayout Generate(int id, Sampling mode, int budget, out SurfacePointBaker.Analysis trace)
        {
            var source = Strip(id);
            try { return SurfacePointBaker.Bake(source, Vector3.one, Spacing, Names[id], mode, budget, out trace); }
            finally { Object.DestroyImmediate(source); }
        }

        [MenuItem("Tools/SSVGI/Create Topology Lab")]
        public static void Create() => Debug.Log(Build());

        [MenuItem("Tools/SSVGI/Create Direct Topology Lab")]
        public static void CreateDirect() => Debug.Log(Build(Sampling.Direct));

        public static string Build() => Build(Sampling.Weighted);

        static string Build(Sampling mode)
        {
            string stem = mode==Sampling.Direct ? "DirectTopologyLab" : "TopologyLab";
            string path = AssetDatabase.GenerateUniqueAssetPath(Demo + stem + ".unity");
            string asset = AssetDatabase.GenerateUniqueAssetPath(Demo + stem + ".asset");
            if (!AssetDatabase.CopyAsset(Demo + "PointLab.unity", path))
                throw new InvalidOperationException("Cannot copy PointLab.");
            var previous = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            try
            {
                var manager = scene.GetRootGameObjects().Select(o => o.GetComponent<SSVGIManager>()).Single(m => m);
                var layouts = manager.pointLayouts.ToList();
                string[] old = { "Box", "Sphere", "Cylinder", "Capsule" };
                for (int i = 0; i < Names.Length; i++)
                {
                    var layout = Generate(i, mode, out _);
                    if (i == 0) AssetDatabase.CreateAsset(layout, asset);
                    else AssetDatabase.AddObjectToAsset(layout, asset);
                    AssetDatabase.AddObjectToAsset(layout.mesh, asset);
                    EditorUtility.SetDirty(layout);
                    var receiver = manager.receivers.Single(f => f.name == old[i]);
                    layouts.RemoveAll(l => l.mesh == receiver.sharedMesh);
                    layouts.Add(layout);
                    receiver.sharedMesh = layout.mesh;
                    receiver.gameObject.name = Names[i];
                    receiver.transform.SetPositionAndRotation(new Vector3((i-1.5f)*1.93f,0,0),Quaternion.identity);
                }
                manager.pointLayouts = layouts.ToArray();
                AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadMainAssetAtPath(asset));
                if (!EditorSceneManager.SaveScene(scene,path)) throw new InvalidOperationException(path);
                return path;
            }
            finally
            {
                SceneManager.SetActiveScene(previous);
                EditorSceneManager.CloseScene(scene,true);
            }
        }
    }
}
