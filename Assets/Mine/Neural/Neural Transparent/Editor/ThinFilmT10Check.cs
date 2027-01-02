using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Lab.NeuralTransparent
{
    /// <summary>Verify T1.0 spectral thin-film kernel on GPU without modifying open scenes.</summary>
    public static class ThinFilmT10Check
    {
        internal const string Root = "Assets/Mine/Neural/Neural Transparent";
        const int SweepW = 256;
        const int SweepH = 128;
        const int SphereSize = 256;

        struct PresetSpec
        {
            public float n1, n2, sigma, absK, dRef;
        }

        static readonly PresetSpec[] Presets =
        {
            new PresetSpec { n1 = 1.33f, n2 = 1.00f, sigma = 8.0f,   absK = 0.00000f, dRef = 420.0f },
            new PresetSpec { n1 = 1.50f, n2 = 1.33f, sigma = 32.0f,  absK = 0.00025f, dRef = 780.0f },
            new PresetSpec { n1 = 2.05f, n2 = 1.52f, sigma = 6.0f,   absK = 0.00000f, dRef = 340.0f },
            new PresetSpec { n1 = 1.55f, n2 = 1.33f, sigma = 55.0f,  absK = 0.00040f, dRef = 1450.0f },
            new PresetSpec { n1 = 1.68f, n2 = 1.46f, sigma = 125.0f, absK = 0.00015f, dRef = 1000.0f },
        };

        [MenuItem("Tools/Neural Transparent/Check T1.0")]
        public static void Run()
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>($"{Root}/Runtime/ThinFilmT10.shader");
            if (!shader || !shader.isSupported)
                throw new InvalidOperationException("ThinFilmT10 shader unavailable");

            var matPath = $"{Root}/Runtime/ThinFilmT10.mat";
            var sample = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (!sample)
            {
                sample = new Material(shader);
                sample.SetFloat("_ThicknessNm", 780.0f);
                sample.SetFloat("_FilmIOR", 1.50f);
                sample.SetFloat("_SubstrateIOR", 1.33f);
                sample.SetFloat("_CoherenceSigma", 32.0f);
                sample.SetFloat("_AbsorptionK", 0.00025f);
                AssetDatabase.CreateAsset(sample, matPath);
                AssetDatabase.SaveAssets();
            }

            var mat = new Material(sample);
            var previous = RenderTexture.active;
            var sweepRt = RenderTexture.GetTemporary(SweepW, SweepH, 0, RenderTextureFormat.ARGBFloat,
                RenderTextureReadWrite.Linear);
            var sweepPx = new Texture2D(SweepW, SweepH, TextureFormat.RGBAFloat, false, true);
            var folder = Directory.CreateDirectory($"{Root}/Offline~/results/T10/gpu");

            try
            {
                ShaderUtil.CompilePass(mat, 0, true);
                CheckShader(shader);

                mat.SetFloat("_Sweep", 1);
                using (var stream = File.Create(Path.Combine(folder.FullName, "sweep.bin")))
                {
                    foreach (var p in Presets)
                    {
                        ApplyPreset(mat, p);
                        for (int mode = 0; mode < 4; mode++)
                        {
                            mat.SetFloat("_Mode", mode);
                            RenderTexture.active = sweepRt;
                            GL.Clear(true, true, Color.clear);
                            Graphics.Blit(Texture2D.whiteTexture, sweepRt, mat, 0);
                            RenderTexture.active = sweepRt;
                            sweepPx.ReadPixels(new Rect(0, 0, SweepW, SweepH), 0, 0, false);
                            var data = sweepPx.GetRawTextureData();
                            stream.Write(data, 0, data.Length);
                        }
                    }
                }

                CaptureSpheres(mat, folder.FullName);
                CheckShader(shader);

                string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
                File.WriteAllText(Path.Combine(folder.FullName, "device.txt"), device);
                Debug.Log($"T1.0 GPU check complete on {device}");
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(sweepRt);
                UnityEngine.Object.DestroyImmediate(sweepPx);
                UnityEngine.Object.DestroyImmediate(mat);
            }
        }

        static void ApplyPreset(Material mat, PresetSpec p)
        {
            mat.SetFloat("_ThicknessNm", p.dRef);
            mat.SetFloat("_FilmIOR", p.n1);
            mat.SetFloat("_SubstrateIOR", p.n2);
            mat.SetFloat("_CoherenceSigma", p.sigma);
            mat.SetFloat("_AbsorptionK", p.absK);
        }

        static void CaptureSpheres(Material mat, string folder)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var rt = RenderTexture.GetTemporary(SphereSize, SphereSize, 24, RenderTextureFormat.ARGBFloat,
                RenderTextureReadWrite.Linear);
            var px = new Texture2D(SphereSize, SphereSize, TextureFormat.RGBAFloat, false, true);
            var previous = RenderTexture.active;
            try
            {
                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                SceneManager.MoveGameObjectToScene(sphere, scene);
                sphere.GetComponent<Renderer>().sharedMaterial = mat;

                var camObj = new GameObject("T10 Camera");
                SceneManager.MoveGameObjectToScene(camObj, scene);
                var cam = camObj.AddComponent<Camera>();
                cam.enabled = false;
                cam.scene = scene;
                cam.transform.position = new Vector3(0, 0, -2.0f);
                cam.orthographic = true;
                cam.orthographicSize = 0.56f;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.allowMSAA = false;
                cam.targetTexture = rt;
                var urp = cam.GetUniversalAdditionalCameraData();
                urp.renderPostProcessing = false;
                urp.volumeLayerMask = 0;
                urp.renderShadows = false;

                mat.SetFloat("_Sweep", 0);
                using var stream = File.Create(Path.Combine(folder, "sphere.bin"));
                foreach (var p in Presets)
                {
                    ApplyPreset(mat, p);
                    for (int mode = 0; mode < 4; mode++)
                    {
                        mat.SetFloat("_Mode", mode);
                        cam.Render();
                        RenderTexture.active = rt;
                        px.ReadPixels(new Rect(0, 0, SphereSize, SphereSize), 0, 0, false);
                        var data = px.GetRawTextureData();
                        stream.Write(data, 0, data.Length);
                    }
                }
                cam.targetTexture = null;
            }
            finally
            {
                RenderTexture.active = previous;
                EditorSceneManager.ClosePreviewScene(scene);
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(px);
            }
        }

        internal static void CheckShader(Shader shader)
        {
            foreach (var msg in ShaderUtil.GetShaderMessages(shader))
                Debug.LogWarning($"{shader.name} {msg.severity} at {msg.line}: {msg.message}");
            if (ShaderUtil.ShaderHasError(shader))
                throw new InvalidOperationException(shader.name + " compile failed");
        }
    }
}
