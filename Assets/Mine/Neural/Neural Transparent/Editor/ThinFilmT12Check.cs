using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

namespace Lab.NeuralTransparent
{
    /// <summary>Verify T1.2 rough thin-film IBL, isolated complementary shadow scene, and 2048^2 sync timing.</summary>
    public static class ThinFilmT12Check
    {
        const string Root = ThinFilmT10Check.Root;
        const int SweepW = 256;
        const int SweepH = 128;
        const int SceneSize = 256;
        const int TimingSize = 2048;

        struct PresetSpec
        {
            public float n1, n2, sigma, absK, dRef, rough, var;
            public int cull;
        }

        static readonly PresetSpec[] Presets =
        {
            new PresetSpec { n1 = 1.33f, n2 = 1.00f, sigma = 8.0f,   absK = 0.00000f, dRef = 420.0f,  rough = 0.35f, var = 0.55f, cull = 0 },
            new PresetSpec { n1 = 1.50f, n2 = 1.33f, sigma = 32.0f,  absK = 0.00025f, dRef = 780.0f,  rough = 0.45f, var = 0.45f, cull = 2 },
            new PresetSpec { n1 = 2.05f, n2 = 1.52f, sigma = 6.0f,   absK = 0.00000f, dRef = 340.0f,  rough = 0.32f, var = 0.00f, cull = 0 },
            new PresetSpec { n1 = 1.55f, n2 = 1.33f, sigma = 55.0f,  absK = 0.00040f, dRef = 1450.0f, rough = 0.50f, var = 0.35f, cull = 2 },
            new PresetSpec { n1 = 1.68f, n2 = 1.46f, sigma = 125.0f, absK = 0.00015f, dRef = 1000.0f, rough = 0.55f, var = 0.00f, cull = 2 },
        };

        [MenuItem("Tools/Neural Transparent/Check T1.2")]
        public static void Run() => RunInternal(measureTiming: true);

        [MenuItem("Tools/Neural Transparent/Check T1.2 without timing")]
        public static void RunNoTiming() => RunInternal(measureTiming: false);

        static void RunInternal(bool measureTiming)
        {
            var bsdfShader = AssetDatabase.LoadAssetAtPath<Shader>($"{Root}/Runtime/ThinFilmBSDF.shader");
            var groundShader = AssetDatabase.LoadAssetAtPath<Shader>($"{Root}/Runtime/ThinFilmShadowGround.shader");
            if (!bsdfShader || !bsdfShader.isSupported || !groundShader || !groundShader.isSupported)
                throw new InvalidOperationException("T1.2 shaders unavailable");

            // Create / update T1.2 default material with _THINFILM_NEURAL_IBL enabled
            var matPath = $"{Root}/Runtime/ThinFilmIBL_T12.mat";
            var sample = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (!sample)
            {
                sample = new Material(bsdfShader);
                sample.SetFloat("_ThicknessNm", 780.0f);
                sample.SetFloat("_ThicknessVariation", 0.45f);
                sample.SetFloat("_FilmIOR", 1.50f);
                sample.SetFloat("_SubstrateIOR", 1.33f);
                sample.SetFloat("_CoherenceSigma", 32.0f);
                sample.SetFloat("_AbsorptionK", 0.00025f);
                sample.SetFloat("_Roughness", 0.35f);
                sample.SetFloat("_DirectWeight", 1.0f);
                sample.SetFloat("_BacklitWeight", 1.0f);
                sample.SetFloat("_EnvWeight", 1.0f);
                sample.SetFloat("_EnvSource", 0);
                sample.SetFloat("_UseNeuralIBL", 1);
                sample.EnableKeyword("_THINFILM_NEURAL_IBL");
                AssetDatabase.CreateAsset(sample, matPath);
                AssetDatabase.SaveAssets();
            }

            var mat = new Material(sample);
            var groundMat = new Material(groundShader);
            var previous = RenderTexture.active;
            var sweepRt = RenderTexture.GetTemporary(SweepW, SweepH, 0, RenderTextureFormat.ARGBFloat,
                RenderTextureReadWrite.Linear);
            var sweepPx = new Texture2D(SweepW, SweepH, TextureFormat.RGBAFloat, false, true);
            var folder = Directory.CreateDirectory($"{Root}/Offline~/results/T12/gpu");

            try
            {
                int passTrans = mat.FindPass("TransmissionMultiply");
                int passFwd = mat.FindPass("Forward");
                mat.EnableKeyword("_THINFILM_NEURAL_IBL");
                ShaderUtil.CompilePass(mat, passTrans, true);
                ShaderUtil.CompilePass(mat, passFwd, true);
                mat.DisableKeyword("_THINFILM_NEURAL_IBL");
                ShaderUtil.CompilePass(mat, passTrans, true);
                ShaderUtil.CompilePass(mat, passFwd, true);
                ShaderUtil.CompilePass(groundMat, 0, true);
                ThinFilmT10Check.CheckShader(bsdfShader);
                ThinFilmT10Check.CheckShader(groundShader);

                // 1. Rough IBL UV parameter sweep: X = thickness 0..2000 nm, Y = roughness 0.04..0.90
                // Tested at cosV = 0.25 (grazing-sensitive!) and cosV = 0.80
                mat.SetFloat("_Sweep", 1);
                mat.SetFloat("_Mode", 5); // EnvOnly sweep: rgb = envR, a = mean(envT)
                mat.SetFloat("_ThicknessVariation", 0);
                using (var stream = File.Create(Path.Combine(folder.FullName, "ibl_sweep.bin")))
                {
                    foreach (float cosV in new[] { 0.25f, 0.80f })
                    {
                        mat.SetFloat("_SweepViewCos", cosV);
                        foreach (var p in Presets)
                        {
                            ApplyPreset(mat, p, useVar: false);
                            // Mode A: Neural Rough IBL (T1.2)
                            mat.EnableKeyword("_THINFILM_NEURAL_IBL");
                            mat.SetFloat("_UseNeuralIBL", 1);
                            BlitRead(mat, passFwd, sweepRt, sweepPx, stream);
                            // Mode B: Smooth T1.0 (no roughness convolution)
                            mat.DisableKeyword("_THINFILM_NEURAL_IBL");
                            mat.SetFloat("_UseNeuralIBL", 0);
                            BlitRead(mat, passFwd, sweepRt, sweepPx, stream);
                        }
                    }
                }

                // 2. Rough IBL 3D sphere comparison (Gradient + BrightWindow) + Isolated Complementary Shadow Scene
                CaptureScenesAndShadow(mat, groundMat, folder.FullName);

                // 3. Synchronized 2048^2 wall-clock timing benchmark (L4.8 / L5 protocol)
                if (measureTiming)
                    MeasureTiming(bsdfShader, folder.FullName);

                ThinFilmT10Check.CheckShader(bsdfShader);
                ThinFilmT10Check.CheckShader(groundShader);

                string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
                var urp = UniversalRenderPipeline.asset;
                File.WriteAllText(Path.Combine(folder.FullName, "device.txt"),
                    $"{device}\n{urp.name} / ToonOutlineDemoRenderer / scale {urp.renderScale} / {QualitySettings.activeColorSpace}");
                Debug.Log($"T1.2 IBL + Shadow + Timing check complete on {device}");
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(sweepRt);
                UnityEngine.Object.DestroyImmediate(sweepPx);
                UnityEngine.Object.DestroyImmediate(mat);
                UnityEngine.Object.DestroyImmediate(groundMat);
            }
        }

        static void ApplyPreset(Material mat, PresetSpec p, bool useVar)
        {
            mat.SetFloat("_ThicknessNm", p.dRef);
            mat.SetFloat("_ThicknessVariation", useVar ? p.var : 0.0f);
            mat.SetFloat("_FilmIOR", p.n1);
            mat.SetFloat("_SubstrateIOR", p.n2);
            mat.SetFloat("_CoherenceSigma", p.sigma);
            mat.SetFloat("_AbsorptionK", p.absK);
            mat.SetFloat("_Roughness", p.rough);
            mat.SetFloat("_Cull", p.cull);
        }

        static void BlitRead(Material mat, int pass, RenderTexture rt, Texture2D px, Stream stream)
        {
            RenderTexture.active = rt;
            GL.Clear(true, true, Color.black);
            Graphics.Blit(Texture2D.whiteTexture, rt, mat, pass);
            RenderTexture.active = rt;
            px.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
            var data = px.GetRawTextureData();
            stream.Write(data, 0, data.Length);
        }

        static void CaptureScenesAndShadow(Material mat, Material groundMat, string folder)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var rt = RenderTexture.GetTemporary(SceneSize, SceneSize, 24, RenderTextureFormat.ARGBFloat,
                RenderTextureReadWrite.Linear);
            var px = new Texture2D(SceneSize, SceneSize, TextureFormat.RGBAFloat, false, true);
            var previous = RenderTexture.active;

            try
            {
                // Ground plane at y=0
                var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
                SceneManager.MoveGameObjectToScene(ground, scene);
                ground.transform.position = Vector3.zero;
                ground.transform.localScale = new Vector3(0.6f, 1.0f, 0.6f);
                ground.GetComponent<Renderer>().sharedMaterial = groundMat;

                // Floating thin-film sphere at (0, 0.68, 0), radius 0.5
                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                SceneManager.MoveGameObjectToScene(sphere, scene);
                sphere.transform.position = new Vector3(0.0f, 0.68f, 0.0f);
                sphere.GetComponent<Renderer>().sharedMaterial = mat;

                var camObj = new GameObject("T12 Camera");
                SceneManager.MoveGameObjectToScene(camObj, scene);
                var cam = camObj.AddComponent<Camera>();
                cam.enabled = false;
                cam.scene = scene;
                cam.transform.position = new Vector3(0.0f, 1.45f, -2.55f);
                cam.transform.LookAt(new Vector3(0.15f, 0.45f, 0.0f));
                cam.orthographic = false;
                cam.fieldOfView = 38.0f;
                cam.aspect = 1.0f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 15.0f;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.05f, 0.07f, 0.09f, 1.0f);
                cam.allowMSAA = false;
                cam.targetTexture = rt;
                var urp = cam.GetUniversalAdditionalCameraData();
                urp.renderPostProcessing = false;
                urp.volumeLayerMask = 0;
                urp.renderShadows = false;
                ThinFilmBSDFCheck.SelectIsolatedRenderer(cam);

                var lightObj = new GameObject("T12 Key Light");
                SceneManager.MoveGameObjectToScene(lightObj, scene);
                var key = lightObj.AddComponent<Light>();
                key.type = LightType.Directional;
                key.color = Color.white;
                key.intensity = 1.25f;
                key.shadows = LightShadows.None;
                key.transform.rotation = Quaternion.Euler(48.0f, -35.0f, 0.0f);

                mat.SetFloat("_Sweep", 0);
                mat.SetFloat("_DirectWeight", 1.0f);
                mat.SetFloat("_BacklitWeight", 1.0f);
                mat.SetFloat("_EnvWeight", 0.90f);
                mat.SetFloat("_EnvSource", 3); // BrightWindow

                // For each preset: 3 frames:
                // 0: Full T1.2 Neural Rough IBL + Isolated Complementary Shadow on Ground
                // 1: Smooth T1.0 IBL (no roughness IBL integration) + Ground
                // 2: 3-Wav Smooth Baseline + Ground
                using var stream = File.Create(Path.Combine(folder, "shadow_scene.bin"));
                foreach (var p in Presets)
                {
                    ApplyPreset(mat, p, useVar: true);
                    groundMat.SetVector("_SphereCenter", new Vector4(0.0f, 0.68f, 0.0f, 0.5f));
                    groundMat.SetFloat("_ThicknessNm", p.dRef);
                    groundMat.SetFloat("_ThicknessVariation", p.var);
                    groundMat.SetFloat("_FilmIOR", p.n1);
                    groundMat.SetFloat("_SubstrateIOR", p.n2);
                    groundMat.SetFloat("_CoherenceSigma", p.sigma);
                    groundMat.SetFloat("_AbsorptionK", p.absK);
                    groundMat.SetFloat("_Roughness", p.rough);
                    groundMat.SetFloat("_DoubleWall", p.cull == 0 ? 1.0f : 0.0f);

                    // Frame 0: T1.2 Neural Rough IBL
                    mat.EnableKeyword("_THINFILM_NEURAL_IBL");
                    mat.SetFloat("_UseNeuralIBL", 1);
                    mat.SetFloat("_Mode", 0);
                    RenderRead(cam, rt, px, stream);

                    // Frame 1: T1.0 Smooth Neural (no rough IBL)
                    mat.DisableKeyword("_THINFILM_NEURAL_IBL");
                    mat.SetFloat("_UseNeuralIBL", 0);
                    mat.SetFloat("_Mode", 0);
                    RenderRead(cam, rt, px, stream);

                    // Frame 2: 3-Wav Smooth Baseline
                    mat.DisableKeyword("_THINFILM_NEURAL_IBL");
                    mat.SetFloat("_UseNeuralIBL", 0);
                    mat.SetFloat("_Mode", 1);
                    RenderRead(cam, rt, px, stream);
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

        static void RenderRead(Camera cam, RenderTexture rt, Texture2D px, Stream stream)
        {
            cam.Render();
            RenderTexture.active = rt;
            px.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
            var data = px.GetRawTextureData();
            stream.Write(data, 0, data.Length);
        }

        static void MeasureTiming(Shader bsdfShader, string folder)
        {
            var labels = new[] { "ThreeWav_Smooth", "Neural_T11_SmoothIBL", "Neural_T12_RoughIBL" };
            var mats = new Material[3];
            var scene = EditorSceneManager.NewPreviewScene();
            var rt = RenderTexture.GetTemporary(TimingSize, TimingSize, 24, RenderTextureFormat.ARGBHalf,
                RenderTextureReadWrite.Linear);
            var px = new Texture2D(1, 1, TextureFormat.RGBAHalf, false, true);
            var previous = RenderTexture.active;

            try
            {
                for (int i = 0; i < 3; i++)
                {
                    var m = mats[i] = new Material(bsdfShader);
                    m.SetFloat("_ThicknessNm", 780.0f);
                    m.SetFloat("_ThicknessVariation", 0.45f);
                    m.SetFloat("_FilmIOR", 1.50f);
                    m.SetFloat("_SubstrateIOR", 1.33f);
                    m.SetFloat("_CoherenceSigma", 32.0f);
                    m.SetFloat("_AbsorptionK", 0.00025f);
                    m.SetFloat("_Roughness", 0.35f);
                    m.SetFloat("_DirectWeight", 1.0f);
                    m.SetFloat("_BacklitWeight", 1.0f);
                    m.SetFloat("_EnvWeight", 1.0f);
                    m.SetFloat("_EnvSource", 0); // URP Probe
                    m.SetFloat("_Cull", 0);
                    m.SetFloat("_Mode", i == 0 ? 1 : 0);
                    if (i == 2)
                    {
                        m.SetFloat("_UseNeuralIBL", 1);
                        m.EnableKeyword("_THINFILM_NEURAL_IBL");
                    }
                    else
                    {
                        m.SetFloat("_UseNeuralIBL", 0);
                        m.DisableKeyword("_THINFILM_NEURAL_IBL");
                    }
                }

                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                SceneManager.MoveGameObjectToScene(sphere, scene);
                var rend = sphere.GetComponent<Renderer>();

                var camObj = new GameObject("T12 Timing Camera");
                SceneManager.MoveGameObjectToScene(camObj, scene);
                var cam = camObj.AddComponent<Camera>();
                cam.enabled = false;
                cam.scene = scene;
                cam.transform.position = new Vector3(0, 0, -2.0f);
                cam.orthographic = false;
                cam.fieldOfView = 32.0f;
                cam.aspect = 1.0f;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.allowMSAA = false;
                cam.allowDynamicResolution = false;
                var urp = cam.GetUniversalAdditionalCameraData();
                urp.renderPostProcessing = false;
                urp.volumeLayerMask = 0;
                urp.renderShadows = false;
                ThinFilmBSDFCheck.SelectIsolatedRenderer(cam);

                var lightObj = new GameObject("T12 Timing Light");
                SceneManager.MoveGameObjectToScene(lightObj, scene);
                var key = lightObj.AddComponent<Light>();
                key.type = LightType.Directional;
                key.color = Color.white;
                key.intensity = 1.0f;
                key.shadows = LightShadows.None;
                key.transform.rotation = Quaternion.Euler(15, 60, 0);

                var req = new RenderPipeline.StandardRequest { destination = rt };
                Action renderSync = () =>
                {
                    RenderPipeline.SubmitRenderRequest(cam, req);
                    RenderTexture.active = rt;
                    px.ReadPixels(new Rect(TimingSize / 2, TimingSize / 2, 1, 1), 0, 0, false);
                };

                // Initial warmup 20 per variant
                for (int i = 0; i < 3; i++)
                {
                    rend.sharedMaterial = mats[i];
                    for (int w = 0; w < 20; w++) renderSync();
                }

                // 6 rotated & reversed rounds, warmup 8 + measure 12 per block
                int[][] orders =
                {
                    new[] { 0, 1, 2 }, new[] { 2, 1, 0 },
                    new[] { 1, 2, 0 }, new[] { 0, 2, 1 },
                    new[] { 2, 0, 1 }, new[] { 1, 0, 2 },
                };
                var lines = new List<string> { "round,variant,sample,ms" };
                var sw = new Stopwatch();
                for (int r = 0; r < orders.Length; r++)
                {
                    foreach (int v in orders[r])
                    {
                        rend.sharedMaterial = mats[v];
                        for (int w = 0; w < 8; w++) renderSync();
                        for (int s = 0; s < 12; s++)
                        {
                            sw.Restart();
                            renderSync();
                            sw.Stop();
                            double ms = sw.Elapsed.TotalMilliseconds;
                            lines.Add(FormattableString.Invariant($"{r},{labels[v]},{s},{ms:F4}"));
                        }
                    }
                }
                File.WriteAllLines(Path.Combine(folder, "timing.csv"), lines);
            }
            finally
            {
                RenderTexture.active = previous;
                EditorSceneManager.ClosePreviewScene(scene);
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(px);
                foreach (var m in mats) if (m) UnityEngine.Object.DestroyImmediate(m);
            }
        }
    }
}
