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
    /// <summary>Bake T2 preset moment cache, verify GPU parity, render 6-material single-pass showcase and measure 2048^2 timing.</summary>
    public static class UnifiedTransparentT2Check
    {
        const string Root = ThinFilmT10Check.Root;
        const string Folder = Root + "/Offline~/results/T2/gpu";
        const string MomentAssetPath = Root + "/Runtime/T2PresetMoments.asset";
        const string MatAssetPath = Root + "/Runtime/UnifiedTransparentT2.mat";
        const int SweepW = 128;
        const int SweepH = 64;
        const int ShowcaseW = 768;
        const int ShowcaseH = 512;
        const int SphereSize = 256;
        const int TimingSize = 2048;

        struct PresetSpec
        {
            public int index;
            public float rough, n2, disp, d, n1, sigma, scatter, tir, var;
            public Vector3 abs;
        }

        static readonly PresetSpec[] Presets =
        {
            new PresetSpec { index = 0, rough = 0.10f, n2 = 1.00f, disp = 0.000f, d = 420.0f, n1 = 1.33f, sigma = 8.0f,  abs = new Vector3(0.00f, 0.00f, 0.00f), scatter = 0.00f, tir = 0.00f, var = 0.55f },
            new PresetSpec { index = 1, rough = 0.28f, n2 = 1.33f, disp = 0.000f, d = 780.0f, n1 = 1.50f, sigma = 32.0f, abs = new Vector3(0.18f, 0.20f, 0.22f), scatter = 0.00f, tir = 0.00f, var = 0.45f },
            new PresetSpec { index = 2, rough = 0.46f, n2 = 1.52f, disp = 0.008f, d = 0.0f,   n1 = 1.52f, sigma = 0.0f,  abs = new Vector3(0.09f, 0.03f, 0.04f), scatter = 0.00f, tir = 0.15f, var = 0.00f },
            new PresetSpec { index = 3, rough = 0.12f, n2 = 1.78f, disp = 0.055f, d = 0.0f,   n1 = 1.78f, sigma = 0.0f,  abs = new Vector3(0.42f, 1.55f, 0.20f), scatter = 0.06f, tir = 0.82f, var = 0.00f },
            new PresetSpec { index = 4, rough = 0.34f, n2 = 1.31f, disp = 0.012f, d = 0.0f,   n1 = 1.31f, sigma = 0.0f,  abs = new Vector3(0.38f, 0.11f, 0.04f), scatter = 1.65f, tir = 0.25f, var = 0.00f },
            new PresetSpec { index = 5, rough = 0.16f, n2 = 1.85f, disp = 0.060f, d = 340.0f, n1 = 2.12f, sigma = 6.0f,  abs = new Vector3(0.16f, 0.42f, 0.12f), scatter = 0.10f, tir = 0.78f, var = 0.25f },
        };

        [MenuItem("Tools/Neural Transparent/Bake T2 moments")]
        public static void BakeMoments()
        {
            // Reorder interleaved (p*32 + s)*3 + r into 3 contiguous 64x192 blocks: [r * 192 + p * 32 + s]
            // so hardware 2D bilinear sampling interpolates (cosV, thicknessMult) in 3 fetches total.
            var raw = File.ReadAllBytes(Path.Combine(Folder, "moments.rgba16"));
            const int W = 64, S = 32, P = 6, R = 3, Bpp = 8; // RGBAHalf = 8 bytes
            int rowBytes = W * Bpp;
            if (raw.Length != P * S * R * rowBytes)
                throw new InvalidDataException($"Unexpected moments.rgba16 size: {raw.Length}");

            var packed = new byte[raw.Length];
            for (int p = 0; p < P; p++)
            for (int s = 0; s < S; s++)
            for (int r = 0; r < R; r++)
            {
                int srcRow = (p * S + s) * R + r;
                int dstRow = r * (P * S) + p * S + s;
                Buffer.BlockCopy(raw, srcRow * rowBytes, packed, dstRow * rowBytes, rowBytes);
            }

            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(MomentAssetPath);
            if (!tex || tex.width != W || tex.height != P * S * R || tex.format != TextureFormat.RGBAHalf)
            {
                tex = new Texture2D(W, P * S * R, TextureFormat.RGBAHalf, false, true);
                tex.name = "T2PresetMoments";
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;
                tex.LoadRawTextureData(packed);
                tex.Apply(false, false);
                AssetDatabase.CreateAsset(tex, MomentAssetPath);
            }
            else
            {
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;
                tex.LoadRawTextureData(packed);
                tex.Apply(false, false);
                EditorUtility.SetDirty(tex);
            }

            var shader = AssetDatabase.LoadAssetAtPath<Shader>($"{Root}/Runtime/UnifiedTransparentT2.shader");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(MatAssetPath);
            if (!mat && shader)
            {
                mat = new Material(shader);
                ApplyPreset(mat, Presets[3], useVar: false);
                mat.SetTexture("_MomentTable", tex);
                mat.SetFloat("_UseMomentCache", 1);
                mat.EnableKeyword("_T2_MOMENT_CACHE");
                AssetDatabase.CreateAsset(mat, MatAssetPath);
            }
            else if (mat)
            {
                mat.SetTexture("_MomentTable", tex);
                EditorUtility.SetDirty(mat);
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"Baked T2PresetMoments.asset ({packed.Length / 1024} KiB)");
        }

        public static void BakeAndCheck()
        {
            BakeMoments();
            Run();
        }

        [MenuItem("Tools/Neural Transparent/Check T2")]
        public static void Run() => RunInternal(measureTiming: true);

        static void RunInternal(bool measureTiming)
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>($"{Root}/Runtime/UnifiedTransparentT2.shader");
            var t1Shader = AssetDatabase.LoadAssetAtPath<Shader>($"{Root}/Runtime/ThinFilmBSDF.shader");
            var momentTex = AssetDatabase.LoadAssetAtPath<Texture2D>(MomentAssetPath);
            if (!shader || !shader.isSupported || !momentTex)
                throw new InvalidOperationException("Bake T2 moments first; shader or moment texture missing");

            var mat = new Material(shader);
            mat.SetTexture("_MomentTable", momentTex);
            var previous = RenderTexture.active;
            var sweepRt = RenderTexture.GetTemporary(SweepW, SweepH, 0, RenderTextureFormat.ARGBFloat,
                RenderTextureReadWrite.Linear);
            var sweepPx = new Texture2D(SweepW, SweepH, TextureFormat.RGBAFloat, false, true);
            Directory.CreateDirectory(Folder);

            try
            {
                mat.EnableKeyword("_T2_MOMENT_CACHE");
                ShaderUtil.CompilePass(mat, 0, true);
                mat.DisableKeyword("_T2_MOMENT_CACHE");
                ShaderUtil.CompilePass(mat, 0, true);
                ThinFilmT10Check.CheckShader(shader);

                // 1. Live vs Cached sweep readback: 6 presets x {Live, Cached} x 3 blocks (EnvR, EnvT, EnvInt)
                mat.SetFloat("_Sweep", 1);
                using (var stream = File.Create(Path.Combine(Folder, "scans.bin")))
                {
                    foreach (var p in Presets)
                    {
                        ApplyPreset(mat, p, useVar: false);
                        foreach (bool cached in new[] { false, true })
                        {
                            SetCache(mat, cached);
                            foreach (int mode in new[] { 1, 2, 3 })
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
                }

                // 2. Single-Pass 6-Material Showcase (all 6 transparent archetypes rendered by ONE shader over ONE isolated background snapshot!)
                CaptureShowcaseAndSpheres(shader, momentTex);

                // 3. 2048^2 Synchronized Wall-Clock Timing: 3-Wav vs T2 Live vs T2 Cached
                if (measureTiming && t1Shader)
                    MeasureTiming(t1Shader, shader, momentTex);

                ThinFilmT10Check.CheckShader(shader);
                string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
                var urp = UniversalRenderPipeline.asset;
                File.WriteAllText(Path.Combine(Folder, "device.txt"),
                    $"{device}\n{urp.name} / ToonOutlineDemoRenderer / scale {urp.renderScale} / {QualitySettings.activeColorSpace}");
                Debug.Log($"T2 Unified Transparent check complete on {device}");
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(sweepRt);
                UnityEngine.Object.DestroyImmediate(sweepPx);
                UnityEngine.Object.DestroyImmediate(mat);
            }
        }

        static void SetCache(Material m, bool enabled)
        {
            m.SetFloat("_UseMomentCache", enabled ? 1 : 0);
            if (enabled) m.EnableKeyword("_T2_MOMENT_CACHE");
            else m.DisableKeyword("_T2_MOMENT_CACHE");
        }

        static void ApplyPreset(Material m, PresetSpec p, bool useVar)
        {
            m.SetFloat("_Preset", p.index);
            m.SetFloat("_Roughness", p.rough);
            m.SetFloat("_BulkIOR", p.n2);
            m.SetFloat("_Dispersion", p.disp);
            m.SetFloat("_FilmThicknessNm", p.d);
            m.SetFloat("_ThicknessVariation", useVar ? p.var : 0.0f);
            m.SetFloat("_FilmIOR", p.n1);
            m.SetFloat("_FilmSigmaNm", p.sigma);
            m.SetVector("_BodyAbsorption", new Vector4(p.abs.x, p.abs.y, p.abs.z, 0));
            m.SetFloat("_ScatterTau", p.scatter);
            m.SetFloat("_TirFactor", p.tir);
        }

        static Texture2D BuildStudioBackdrop(int size = 256)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, false);
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Bilinear;
            var px = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float v = y / (float)size;
                for (int x = 0; x < size; x++)
                {
                    int gx = x / 16, gy = y / 16;
                    bool odd = (gx + gy) % 2 == 1;
                    // High-contrast studio checker with subtle warm-cool horizontal gradient so refraction & dispersion pop clearly
                    float baseL = odd ? 0.86f : 0.14f;
                    // Add crisp thin accent stripes every 4th cell to highlight chromatic dispersion edges
                    bool stripe = (x % 64) < 3 || (y % 64) < 3;
                    Color c = stripe
                        ? new Color(0.95f, 0.92f, 0.85f, 1.0f)
                        : new Color(baseL * (0.94f + 0.10f * v), baseL * 0.98f, baseL * (1.06f - 0.10f * v), 1.0f);
                    px[y * size + x] = c;
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }

        static void CaptureShowcaseAndSpheres(Shader shader, Texture2D momentTex)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var bgTex = BuildStudioBackdrop(256);
            var bgMat = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            bgMat.SetTexture("_BaseMap", bgTex);
            bgMat.SetColor("_BaseColor", Color.white);

            // Isolated background snapshot RT with mipmaps enabled (for rough frosted glass blur!)
            var bgSnapShow = new RenderTexture(ShowcaseW, ShowcaseH, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                useMipMap = true,
                autoGenerateMips = true,
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            bgSnapShow.Create();

            var showRt = RenderTexture.GetTemporary(ShowcaseW, ShowcaseH, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var showPx = new Texture2D(ShowcaseW, ShowcaseH, TextureFormat.RGBAFloat, false, true);

            var bgSnapSph = new RenderTexture(SphereSize, SphereSize, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                useMipMap = true,
                autoGenerateMips = true,
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            bgSnapSph.Create();

            var sphRt = RenderTexture.GetTemporary(SphereSize, SphereSize, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var sphPx = new Texture2D(SphereSize, SphereSize, TextureFormat.RGBAFloat, false, true);

            var mats = new Material[Presets.Length];
            var spheres = new GameObject[Presets.Length];
            var previous = RenderTexture.active;

            try
            {
                var backdrop = GameObject.CreatePrimitive(PrimitiveType.Quad);
                SceneManager.MoveGameObjectToScene(backdrop, scene);
                backdrop.transform.position = new Vector3(0, 0, 2.0f);
                backdrop.transform.localScale = new Vector3(7.5f, 5.2f, 1.0f);
                backdrop.GetComponent<Renderer>().sharedMaterial = bgMat;

                var camObj = new GameObject("T2 Camera");
                SceneManager.MoveGameObjectToScene(camObj, scene);
                var cam = camObj.AddComponent<Camera>();
                cam.enabled = false;
                cam.scene = scene;
                cam.transform.position = new Vector3(0, 0, -4.4f);
                cam.orthographic = false;
                cam.fieldOfView = 34.0f;
                cam.aspect = (float)ShowcaseW / ShowcaseH;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 15.0f;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.allowMSAA = false;
                var urp = cam.GetUniversalAdditionalCameraData();
                urp.renderPostProcessing = false;
                urp.volumeLayerMask = 0;
                urp.renderShadows = false;
                ThinFilmBSDFCheck.SelectIsolatedRenderer(cam);

                var lightObj = new GameObject("T2 Key Light");
                SceneManager.MoveGameObjectToScene(lightObj, scene);
                var key = lightObj.AddComponent<Light>();
                key.type = LightType.Directional;
                key.color = Color.white;
                key.intensity = 1.15f;
                key.shadows = LightShadows.None;
                key.transform.rotation = Quaternion.Euler(22.0f, 42.0f, 0.0f);

                // Create 6 spheres in a 3x2 grid — ALL sharing ONE shader!
                for (int i = 0; i < Presets.Length; i++)
                {
                    var m = mats[i] = new Material(shader);
                    ApplyPreset(m, Presets[i], useVar: true);
                    m.SetTexture("_MomentTable", momentTex);
                    m.SetFloat("_Sweep", 0);
                    m.SetFloat("_Mode", 0);
                    m.SetFloat("_DirectWeight", 1.0f);
                    m.SetFloat("_EnvWeight", 0.90f);
                    m.SetFloat("_EnvSource", 3); // BrightWindow
                    m.SetFloat("_BackgroundMaxMip", 5.0f);
                    m.SetFloat("_RefractionStrength", 0.095f);
                    m.SetFloat("_DispersionStrength", 0.34f);

                    var sp = spheres[i] = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    SceneManager.MoveGameObjectToScene(sp, scene);
                    int col = i % 3;
                    int row = i / 3;
                    sp.transform.position = new Vector3((col - 1) * 1.28f, (0.5f - row) * 1.26f, 0.0f);
                    sp.GetComponent<Renderer>().sharedMaterial = m;
                }

                // Step A: Render opaque backdrop ONLY into bgSnapShow (with mips)
                foreach (var sp in spheres) sp.SetActive(false);
                cam.targetTexture = bgSnapShow;
                cam.Render();
                foreach (var sp in spheres) sp.SetActive(true);

                // Step B: Render 6-material showcase in Live and Cached modes
                using (var stream = File.Create(Path.Combine(Folder, "showcase.bin")))
                {
                    cam.targetTexture = showRt;
                    foreach (bool cached in new[] { false, true })
                    {
                        foreach (var m in mats)
                        {
                            SetCache(m, cached);
                            m.SetTexture("_BackgroundTex", bgSnapShow);
                            m.SetFloat("_HasBackgroundTex", 1.0f);
                        }
                        cam.Render();
                        RenderTexture.active = showRt;
                        showPx.ReadPixels(new Rect(0, 0, ShowcaseW, ShowcaseH), 0, 0, false);
                        var data = showPx.GetRawTextureData();
                        stream.Write(data, 0, data.Length);
                    }
                }

                // Step C: Close-up 256^2 sphere per preset (Live vs Cached + Component breakdown: Full, EnvR, EnvT, EnvInt)
                foreach (var sp in spheres) sp.SetActive(false);
                var hero = spheres[0];
                hero.transform.position = Vector3.zero;
                cam.transform.position = new Vector3(0, 0, -2.0f);
                cam.aspect = 1.0f;
                cam.fieldOfView = 34.0f;
                backdrop.transform.position = new Vector3(0, 0, 1.3f);
                backdrop.transform.localScale = new Vector3(3.4f, 3.4f, 1.0f);

                // Capture clean backdrop for close-up spheres
                cam.targetTexture = bgSnapSph;
                cam.Render();
                hero.SetActive(true);

                using (var stream = File.Create(Path.Combine(Folder, "spheres.bin")))
                {
                    cam.targetTexture = sphRt;
                    for (int i = 0; i < Presets.Length; i++)
                    {
                        var m = mats[i];
                        hero.GetComponent<Renderer>().sharedMaterial = m;
                        m.SetTexture("_BackgroundTex", bgSnapSph);
                        m.SetFloat("_HasBackgroundTex", 1.0f);

                        // 0: Full Live, 1: Full Cached, 2: EnvR, 3: EnvT, 4: EnvInt
                        SetCache(m, false); m.SetFloat("_Mode", 0); RenderRead(cam, sphRt, sphPx, stream);
                        SetCache(m, true);  m.SetFloat("_Mode", 0); RenderRead(cam, sphRt, sphPx, stream);
                        SetCache(m, false); m.SetFloat("_Mode", 1); RenderRead(cam, sphRt, sphPx, stream);
                        SetCache(m, false); m.SetFloat("_Mode", 2); RenderRead(cam, sphRt, sphPx, stream);
                        SetCache(m, false); m.SetFloat("_Mode", 3); RenderRead(cam, sphRt, sphPx, stream);
                    }
                }
                cam.targetTexture = null;
            }
            finally
            {
                RenderTexture.active = previous;
                EditorSceneManager.ClosePreviewScene(scene);
                bgSnapShow.Release(); UnityEngine.Object.DestroyImmediate(bgSnapShow);
                bgSnapSph.Release(); UnityEngine.Object.DestroyImmediate(bgSnapSph);
                RenderTexture.ReleaseTemporary(showRt);
                RenderTexture.ReleaseTemporary(sphRt);
                UnityEngine.Object.DestroyImmediate(showPx);
                UnityEngine.Object.DestroyImmediate(sphPx);
                UnityEngine.Object.DestroyImmediate(bgTex);
                UnityEngine.Object.DestroyImmediate(bgMat);
                foreach (var m in mats) if (m) UnityEngine.Object.DestroyImmediate(m);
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

        static void MeasureTiming(Shader t1Shader, Shader t2Shader, Texture2D momentTex)
        {
            var labels = new[] { "T1_ThreeWav_TwoPass", "T2_Unified_SinglePass_Live", "T2_Unified_SinglePass_Cached" };
            var mats = new Material[3];
            var scene = EditorSceneManager.NewPreviewScene();
            var bgTex = BuildStudioBackdrop(256);
            var rt = RenderTexture.GetTemporary(TimingSize, TimingSize, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var px = new Texture2D(1, 1, TextureFormat.RGBAHalf, false, true);
            var previous = RenderTexture.active;

            try
            {
                // 0: T1 3-Wav Two-Pass baseline
                mats[0] = new Material(t1Shader);
                mats[0].SetFloat("_ThicknessNm", 780.0f);
                mats[0].SetFloat("_ThicknessVariation", 0.45f);
                mats[0].SetFloat("_FilmIOR", 1.50f);
                mats[0].SetFloat("_SubstrateIOR", 1.33f);
                mats[0].SetFloat("_Roughness", 0.28f);
                mats[0].SetFloat("_DirectWeight", 1.0f);
                mats[0].SetFloat("_BacklitWeight", 1.0f);
                mats[0].SetFloat("_EnvWeight", 1.0f);
                mats[0].SetFloat("_EnvSource", 0);
                mats[0].SetFloat("_Cull", 2);
                mats[0].SetFloat("_Mode", 1);

                // 1: T2 Unified Single-Pass Live (Coated Crystal: full thin-film + dispersion + TIR!)
                // 2: T2 Unified Single-Pass Cached
                for (int i = 1; i <= 2; i++)
                {
                    var m = mats[i] = new Material(t2Shader);
                    ApplyPreset(m, Presets[5], useVar: true);
                    m.SetTexture("_MomentTable", momentTex);
                    m.SetTexture("_BackgroundTex", bgTex);
                    m.SetFloat("_HasBackgroundTex", 1.0f);
                    m.SetFloat("_BackgroundMaxMip", 5.0f);
                    m.SetFloat("_RefractionStrength", 0.095f);
                    m.SetFloat("_DispersionStrength", 0.34f);
                    m.SetFloat("_DirectWeight", 1.0f);
                    m.SetFloat("_EnvWeight", 1.0f);
                    m.SetFloat("_EnvSource", 0);
                    m.SetFloat("_Mode", 0);
                    SetCache(m, i == 2);
                }

                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                SceneManager.MoveGameObjectToScene(sphere, scene);
                var rend = sphere.GetComponent<Renderer>();

                var camObj = new GameObject("T2 Timing Camera");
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

                var lightObj = new GameObject("T2 Timing Light");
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

                for (int i = 0; i < 3; i++)
                {
                    rend.sharedMaterial = mats[i];
                    for (int w = 0; w < 20; w++) renderSync();
                }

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
                            lines.Add(FormattableString.Invariant($"{r},{labels[v]},{s},{sw.Elapsed.TotalMilliseconds:F4}"));
                        }
                    }
                }
                File.WriteAllLines(Path.Combine(Folder, "timing.csv"), lines);
            }
            finally
            {
                RenderTexture.active = previous;
                EditorSceneManager.ClosePreviewScene(scene);
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(px);
                UnityEngine.Object.DestroyImmediate(bgTex);
                foreach (var m in mats) if (m) UnityEngine.Object.DestroyImmediate(m);
            }
        }
    }
}
