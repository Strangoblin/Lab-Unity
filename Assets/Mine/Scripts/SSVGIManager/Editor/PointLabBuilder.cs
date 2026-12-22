using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Mine.SSVGI.Editor
{
    public static class PointLabBuilder
    {
        const string Demo = "Assets/Mine/Scripts/SSVGIManager/Demo/";

        [MenuItem("Tools/SSVGI/Create Point Lab")]
        public static void Create() => Debug.Log(Build(.18f));

        public static string Build(float spacing)
        {
            var previous = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            string scenePath = AssetDatabase.GenerateUniqueAssetPath(Demo + "PointLab.unity");
            string asset = AssetDatabase.GenerateUniqueAssetPath(Demo + "PointLab.asset");
            try
            {
                SceneManager.SetActiveScene(scene);
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(.15f, .16f, .19f);
                RenderSettings.skybox = null;
                var materials = AssetDatabase.LoadAllAssetsAtPath(Demo + "Block.asset")
                    .OfType<Material>().ToDictionary(m => m.name);
                var layouts = new Dictionary<(string, Vector3), VGIPointLayout>();
                var receivers = new List<MeshFilter>();
                void Add(string name, string shape, Vector3 size, Vector3 position, float yaw = 0, string mat = "Chalk")
                {
                    if (!layouts.TryGetValue((shape, size), out var layout))
                    {
                        var source = Resources.GetBuiltinResource<Mesh>(shape + ".fbx");
                        var bounds = source.bounds.size;
                        var scale = new Vector3(size.x / bounds.x, size.y / bounds.y, size.z / bounds.z);
                        layout = SurfacePointBaker.Bake(source, scale, spacing, name);
                        if (layouts.Count == 0) AssetDatabase.CreateAsset(layout, asset);
                        else AssetDatabase.AddObjectToAsset(layout, asset);
                        AssetDatabase.AddObjectToAsset(layout.mesh, asset);
                        layouts.Add((shape, size), layout);
                        EditorUtility.SetDirty(layout);
                    }
                    var obj = new GameObject(name);
                    obj.transform.SetPositionAndRotation(position, Quaternion.Euler(0, yaw, 0));
                    var filter = obj.AddComponent<MeshFilter>();
                    filter.sharedMesh = layout.mesh;
                    obj.AddComponent<MeshRenderer>().sharedMaterial = materials[mat];
                    receivers.Add(filter);
                }

                // Unit transforms keep the baked spacing in metres. Paired walls and lights share layouts.
                Add("Floor", "Cube", new(8.4f, .2f, 5.8f), new(0, -.1f, 0));
                Add("Back", "Cube", new(8.4f, 3.6f, .2f), new(0, 1.8f, 2.8f));
                Add("Left", "Cube", new(.2f, 3.6f, 5.6f), new(-4.1f, 1.8f, -.1f));
                Add("Right", "Cube", new(.2f, 3.6f, 5.6f), new(4.1f, 1.8f, -.1f));
                Add("Amber panel", "Cube", new(.72f, 2.8f, .18f), new(-3.22f, 1.68f, 2.59f), 0, "Amber");
                Add("Ice panel", "Cube", new(.72f, 2.8f, .18f), new(3.22f, 1.68f, 2.59f), 0, "Ice");
                Add("Box", "Cube", new(1.25f, 1.44f, 1.25f), new(-2.73f, .72f, -.62f), -24);
                Add("Sphere", "Sphere", Vector3.one * 1.8f, new(-1.04f, .9f, .45f));
                Add("Cylinder", "Cylinder", new(1.4f, 1.5f, 1.4f), new(.94f, .75f, -.48f));
                Add("Capsule", "Capsule", new(1.28f, 2.56f, 1.28f), new(2.66f, 1.28f, .45f));

                void Lamp(string name, float x, Color color)
                {
                    var l = new GameObject(name).AddComponent<Light>();
                    l.type = LightType.Point;
                    l.transform.position = new Vector3(x, 1.85f, 1.35f);
                    l.color = color;
                    l.intensity = 5;
                    l.range = 4.65f;
                }
                Lamp("Amber", -3.04f, new(1, .51f, .24f));
                Lamp("Ice", 3.04f, new(.22f, .72f, 1));
                var key = new GameObject("Key").AddComponent<Light>();
                key.type = LightType.Directional;
                key.shadows = LightShadows.Hard;
                key.intensity = .68f;
                key.transform.rotation = Quaternion.Euler(54, -25, 0);
                var camera = new GameObject("Main Camera").AddComponent<Camera>();
                camera.tag = "MainCamera";
                camera.transform.SetPositionAndRotation(new(0, 4.3f, -10.7f), Quaternion.Euler(16, 0, 0));
                camera.fieldOfView = 32;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.012f, .016f, .024f);
                var data = camera.GetUniversalAdditionalCameraData();
                data.SetRenderer(0);
                data.renderPostProcessing = false;
                var manager = new GameObject("VGI").AddComponent<SSVGIManager>();
                manager.receivers = receivers.ToArray();
                manager.pointLayouts = layouts.Values.ToArray();
                manager.intensity = 2.35f;
                manager.vertexRadius = 2;
                manager.display = SSVGIManager.DisplayMode.VertexDistribution;
                AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadMainAssetAtPath(asset));
                if (!EditorSceneManager.SaveScene(scene, scenePath))
                    throw new System.InvalidOperationException("Cannot save " + scenePath);
                return scenePath;
            }
            finally
            {
                SceneManager.SetActiveScene(previous);
                EditorSceneManager.CloseScene(scene, true);
            }
        }
    }
}
