using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Lab.Neural
{
    /// <summary>Read the Forward pass in linear float without modifying any open scene.</summary>
    public static class NeuralMaterialCheck
    {
        internal const string Root = "Assets/Mine/Neural/Neural Material";
        const int Width = 256;
        const int Height = 128;

        [MenuItem("Tools/Neural Material/Check L0")]
        public static void Run() => Capture(false);

        [MenuItem("Tools/Neural Material/Check L1")]
        public static void RunL1() => Capture(true);

        public static void Regression()
        {
            Run();
            RunL1();
        }

        static void Capture(bool layered)
        {
            var level = layered ? "L1" : "L0";
            var file = layered ? "LayeredSheet" : "NeuralThinLayer";
            var shader = AssetDatabase.LoadAssetAtPath<Shader>($"{Root}/Runtime/{file}.shader");
            if (!shader || !shader.isSupported) throw new InvalidOperationException($"{level} shader unavailable");
            var sample = AssetDatabase.LoadAssetAtPath<Material>($"{Root}/Runtime/ThinLayer{level}.mat");
            if (!sample || sample.shader != shader) throw new InvalidOperationException($"Invalid {level} material");
            var material = new Material(sample);
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(Width, Height, 0, RenderTextureFormat.ARGBFloat,
                RenderTextureReadWrite.Linear);
            var pixels = new Texture2D(Width, Height, TextureFormat.RGBAFloat, false, true);
            try
            {
                int modes = layered ? 3 : 2;
                for (int mode = 0; mode < modes; mode++)
                {
                    SelectMode(material, mode, layered);
                    ShaderUtil.CompilePass(material, 0, true);
                }
                CheckShader(shader);
                material.SetFloat("_Sweep", 1);
                var folder = Directory.CreateDirectory(Root + "/Offline~/results/" + (layered ? "L1/gpu" : "gpu"));
                using var stream = File.Create(Path.Combine(folder.FullName, "sweep.bin"));
                foreach (var slice in new[] { new Vector3(0.75f, 1, 0.7f), new Vector3(0.1f, 3, 1),
                                              new Vector3(1, 0, 0) })
                {
                    material.SetFloat("_ViewCos", slice.x);
                    material.SetFloat("_Azimuth", slice.y);
                    material.SetFloat("_Pigment", slice.z);
                    for (int mode = 0; mode < modes; mode++)
                    {
                        SelectMode(material, mode, layered);
                        Graphics.Blit(Texture2D.whiteTexture, target, material, 0);
                        RenderTexture.active = target;
                        pixels.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
                        var data = pixels.GetRawTextureData();
                        stream.Write(data, 0, data.Length);
                    }
                }
                CaptureSphere(material, folder.FullName, layered);
                CheckShader(shader);
                string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
                File.WriteAllText(Path.Combine(folder.FullName, "device.txt"), device);
                Debug.Log($"{level} Forward sweep complete on {device}, {stream.Length} bytes");
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.DestroyImmediate(pixels);
                UnityEngine.Object.DestroyImmediate(material);
            }
        }

        // ════════════════════════════════════════════════════════════
        //  Exercise real mesh normals, view direction and the URP main light.
        // ════════════════════════════════════════════════════════════
        internal static void CaptureSphere(Material material, string folder, bool layered, bool measure = true)
        {
            WithSphere(material, (camera, sphere, light, target, pixels) =>
            {
                material.SetFloat("_Sweep", 0);
                material.SetFloat("_Pigment", 0.7f);
                material.SetFloat("_OpticalDepth", 1);
                using var stream = File.Create(Path.Combine(folder, "sphere.bin"));
                for (int mode = 0; mode < (layered ? 3 : 2); mode++)
                {
                    SelectMode(material, mode, layered);
                    camera.Render();
                    RenderTexture.active = target;
                    pixels.ReadPixels(new Rect(0, 0, Width, Width), 0, 0, false);
                    var data = pixels.GetRawTextureData();
                    stream.Write(data, 0, data.Length);
                }
                camera.targetTexture = null;
                if (layered && measure) LayeredCheck.Measure(camera, material, folder);
            });
        }

        // Forward sweeps use ZTest LEqual. A pooled camera target can retain depth
        // from a previous preview when multiple checks run in one Editor process.
        internal static void BlitSweep(Material material, RenderTexture target)
        {
            RenderTexture.active = target;
            GL.Clear(true, true, Color.clear);
            Graphics.Blit(Texture2D.whiteTexture, target, material, 0);
        }

        internal static void WithSphere(Material material,
            Action<Camera, GameObject, Light, RenderTexture, Texture2D> capture, int size = Width)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var target = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGBFloat,
                RenderTextureReadWrite.Linear);
            var pixels = new Texture2D(size, size, TextureFormat.RGBAFloat, false, true);
            var previous = RenderTexture.active;
            try
            {
                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                SceneManager.MoveGameObjectToScene(sphere, scene);
                sphere.GetComponent<Renderer>().sharedMaterial = material;
                var rig = new GameObject("L0 camera");
                SceneManager.MoveGameObjectToScene(rig, scene);
                var camera = rig.AddComponent<Camera>();
                camera.enabled = false;
                camera.scene = scene;
                camera.transform.position = new Vector3(0, 0, -2);
                camera.orthographic = true;
                camera.orthographicSize = 0.56f;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.allowMSAA = false;
                camera.targetTexture = target;
                var settings = camera.GetUniversalAdditionalCameraData();
                settings.renderPostProcessing = false;
                settings.volumeLayerMask = 0;
                settings.renderShadows = false;
                var source = new GameObject("L0 key light");
                SceneManager.MoveGameObjectToScene(source, scene);
                var light = source.AddComponent<Light>();
                light.type = LightType.Directional;
                light.shadows = LightShadows.None;
                light.transform.rotation = Quaternion.Euler(25, 70, 0);
                capture(camera, sphere, light, target, pixels);
                camera.targetTexture = null;
            }
            finally
            {
                RenderTexture.active = previous;
                EditorSceneManager.ClosePreviewScene(scene);
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.DestroyImmediate(pixels);
            }
        }

        static readonly string[] Keywords = { "_MODE_REFERENCE", "_MODE_NEURAL", "_MODE_LUT" };

        internal static void SelectMode(Material material, int mode, bool layered = true)
        {
            material.SetFloat("_Mode", mode);
            if (!layered) return;
            foreach (string keyword in Keywords) material.DisableKeyword(keyword);
            material.EnableKeyword(Keywords[mode]);
            if (!material.IsKeywordEnabled(Keywords[mode])) throw new InvalidOperationException(Keywords[mode]);
        }

        internal static void CheckShader(Shader shader)
        {
            foreach (var message in ShaderUtil.GetShaderMessages(shader))
                Debug.LogWarning($"{shader.name} {message.severity} at {message.line}: {message.message}");
            if (ShaderUtil.ShaderHasError(shader)) throw new InvalidOperationException(shader.name + " compile failed");
        }
    }
}
