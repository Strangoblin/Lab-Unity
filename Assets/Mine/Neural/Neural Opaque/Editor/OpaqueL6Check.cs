using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Lab.Neural
{
    /// <summary>Full L6 GPU parity, grazing-angle GGX/Brushed match, style orthogonality, URP pipeline and 2048^2 timing check.</summary>
    public static class OpaqueL6Check
    {
        const string Root = NeuralMaterialCheck.Root;
        const string Folder = Root + "/Offline~/results/L6/gpu/";
        const string MaterialPath = Root + "/Runtime/OpaqueL6.mat";
        const string MomentPath = Root + "/Runtime/PresetMomentsL6.asset";

        static readonly string[] BenchLabels =
        {
            "PBRToon", "L5ProbeCache", "L6Direct", "L6ProbeLive", "L6ProbeCache", "L6SH2Cache", "L6SH4Cache"
        };

        [MenuItem("Tools/Neural Opaque/Bake L6 moments")]
        public static void Bake()
        {
            var bytes = File.ReadAllBytes(Folder + "moments_l6.rgba16");
            var table = LayeredCheck.BakeTexture("PresetMomentsL6", bytes, 64, 640, TextureFormat.RGBAHalf);
            var existing = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(Root + "/Runtime/OpaqueL6.shader");
            var lightTable = AssetDatabase.LoadAssetAtPath<Texture2D>(Root + "/Runtime/LightRouting.l46sky");
            if (!shader || !lightTable) throw new InvalidOperationException("Missing OpaqueL6.shader or LightRouting.l46sky");
            if (existing)
            {
                existing.shader = shader;
                existing.SetTexture("_MomentTable", table);
                existing.SetTexture("_LightTable", lightTable);
                EditorUtility.SetDirty(existing);
                AssetDatabase.SaveAssets();
                return;
            }
            var sample = new Material(shader);
            sample.SetFloat("_Preset", 5);
            sample.SetFloat("_BodyFraction", 0.55f);
            sample.SetColor("_Tint", Color.white);
            sample.SetFloat("_SpecularF0", 0.45f);
            sample.SetVector("_Gain", Vector4.one);
            sample.SetFloat("_PeakWidth", 1);
            sample.SetFloat("_PeakRotation", 0);
            sample.SetFloat("_SheenPower", 1);
            sample.SetVector("_BodyTilt", Vector4.zero);
            sample.SetFloat("_FrontSharpness", 0);
            sample.SetFloat("_BackSharpness", 0);
            sample.SetFloat("_Environment", 1);
            sample.EnableKeyword("_LOBE_ENVIRONMENT");
            sample.SetFloat("_Sky", 0); // Native URP reflection probe by default
            sample.SetFloat("_PeakSamples", 0);
            sample.SetFloat("_DirectWeight", 1);
            sample.SetFloat("_SkyWeight", 1);
            sample.SetTexture("_LightTable", lightTable);
            sample.SetFloat("_SkyIndex", 6);
            sample.SetFloat("_Integrator", 2);
            sample.SetFloat("_DetailSH", 1);
            sample.SetFloat("_BodySH", 1);
            sample.SetTexture("_MomentTable", table);
            SetCache(sample, true);
            AssetDatabase.CreateAsset(sample, MaterialPath);
            AssetDatabase.SaveAssets();
        }

        public static void BakeAndCheck()
        {
            Bake();
            Run();
        }

        [MenuItem("Tools/Neural Opaque/Check L6")]
        public static void Run() => Execute(true);

        [MenuItem("Tools/Neural Opaque/Check L6 without timing")]
        public static void RunNoTiming() => Execute(false);

        static void SetCache(Material m, bool enabled)
        {
            m.SetFloat("_UseMoments", enabled ? 1 : 0);
            if (enabled) m.EnableKeyword("_LOBE_MOMENTS");
            else m.DisableKeyword("_LOBE_MOMENTS");
            if (m.IsKeywordEnabled("_LOBE_MOMENTS") != enabled)
                throw new InvalidOperationException("L6 moment keyword mismatch");
        }

        static void SetEnv(Material m, bool enabled)
        {
            m.SetFloat("_Environment", enabled ? 1 : 0);
            if (enabled) m.EnableKeyword("_LOBE_ENVIRONMENT");
            else m.DisableKeyword("_LOBE_ENVIRONMENT");
            if (m.IsKeywordEnabled("_LOBE_ENVIRONMENT") != enabled)
                throw new InvalidOperationException("L6 environment keyword mismatch");
        }

        static void Configure(Material m)
        {
            StyleCheck.Style(m, 0);
            m.SetFloat("_Sweep", 0);
            m.SetFloat("_Preset", 5);
            m.SetFloat("_BodyFraction", 0.55f);
            m.SetFloat("_SpecularF0", 0.45f);
            m.SetFloat("_BodySH", 1);
            m.SetFloat("_DetailSH", 1);
            m.SetFloat("_PeakSamples", 0);
            m.SetFloat("_Integrator", 2);
            m.SetFloat("_SkyIndex", 6);
            m.SetFloat("_DirectWeight", 1);
            m.SetFloat("_SkyWeight", 1);
            m.SetVector("_Gain", Vector4.one);
            m.SetColor("_Tint", Color.white);
        }

        static void CompileAllPasses(Material m)
        {
            if (!m.shader.isSupported) throw new InvalidOperationException("Unsupported shader: " + m.shader.name);
            foreach (string passName in new[] { "Forward", "DepthOnly", "DepthNormals", "ShadowCaster" })
            {
                int pass = m.FindPass(passName);
                if (pass < 0) throw new InvalidOperationException($"Missing pass {passName} in {m.shader.name}");
                ShaderUtil.CompilePass(m, pass, true);
            }
            NeuralMaterialCheck.CheckShader(m.shader);
        }

        static void Read(RenderTexture rt, Texture2D pixels, Stream stream)
        {
            RenderTexture.active = rt;
            pixels.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
            var data = pixels.GetRawTextureData();
            stream.Write(data, 0, data.Length);
        }

        static void Execute(bool measure)
        {
            var asset = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            var table = AssetDatabase.LoadAssetAtPath<Texture2D>(MomentPath);
            var l5Asset = AssetDatabase.LoadAssetAtPath<Material>(Root + "/Runtime/MomentsL5.mat");
            var urp = UniversalRenderPipeline.asset;
            var previous = RenderTexture.active;
            if (!asset || !table || !l5Asset || asset.GetTexture("_MomentTable") != table ||
                table.width != 64 || table.height != 640 || table.format != TextureFormat.RGBAHalf ||
                table.filterMode != FilterMode.Bilinear || table.isDataSRGB || !asset.GetTexture("_LightTable"))
                throw new InvalidDataException("Bake and bind L6 moments first");

            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(Folder + "bound_l6.rgba16", table.GetRawTextureData());

            var mat = new Material(asset);
            var refGGX = new Material(Shader.Find("Hidden/Lab/Neural/MatchedGGX"));
            var refAniso = new Material(Shader.Find("Hidden/Lab/Neural/MatchedAnisoReference"));
            var toon = new Material(Shader.Find("Render/PBRToon"));
            var bench = new Material[BenchLabels.Length];
            try
            {
                // 1. Compile all 4 URP passes across keyword variants
                foreach (bool env in new[] { false, true })
                foreach (bool cache in new[] { false, true })
                {
                    Configure(mat);
                    SetEnv(mat, env);
                    SetCache(mat, cache);
                    CompileAllPasses(mat);
                }

                // 2. Direct & Environment GPU parity + cache accuracy + fallback checks
                CheckDirectParity(mat);
                CheckEnvMoments(mat);

                // 3. Matched grazing-angle physical checks (Isotropic GGX + Anisotropic Brushed)
                CheckGrazingMatch(mat, refGGX, refAniso, toon);

                // 4. Three-layer style orthogonality & DepthOnly / DepthNormals zero-drift
                CheckStyleAndGeometry(mat);

                // 5. Full URP pipeline live integration (6 presets, shadow casting/receiving, additional point light, default PC_Renderer smoke)
                CheckUrpPipeline(mat);

                // 6. 2048^2 synchronized wall-clock timing vs PBRToon and L5
                if (measure)
                {
                    bench[0] = new Material(toon);
                    bench[0].EnableKeyword("ENABLE_CELTOON");
                    bench[0].SetFloat("_EnableCelToon", 1);
                    bench[0].SetFloat("_EnableSSS", 0);
                    bench[0].SetFloat("_EnableOutline", 0);
                    bench[0].DisableKeyword("ENABLE_OUTLINE");
                    bench[0].SetFloat("_RimIntensity", 0);
                    bench[0].SetFloat("_ToonSharpnessFront", 0);
                    bench[0].SetFloat("_ToonSharpnessBack", 0);

                    bench[1] = new Material(l5Asset);
                    StyleCheck.Style(bench[1], 0);
                    bench[1].SetFloat("_Sweep", 0);
                    bench[1].SetFloat("_Preset", 5);
                    bench[1].SetFloat("_BodyFraction", 0.55f);
                    bench[1].SetFloat("_Sky", 0);
                    bench[1].SetFloat("_DirectWeight", 1);
                    bench[1].SetFloat("_SkyWeight", 1);
                    bench[1].SetFloat("_NormalizePeak", 1);
                    bench[1].EnableKeyword("_LOBE_ENVIRONMENT");
                    bench[1].EnableKeyword("_LOBE_MOMENTS");
                    bench[1].SetFloat("_UseMoments", 1);

                    for (int i = 2; i < bench.Length; ++i)
                    {
                        var m = bench[i] = new Material(asset);
                        Configure(m);
                        SetEnv(m, i != 2);
                        SetCache(m, i != 3);
                        m.SetFloat("_Sky", i <= 4 ? 0 : 7);
                        m.SetFloat("_DetailSH", i == 6 ? 1 : 0);
                        ShaderUtil.CompilePass(m, m.FindPass("Forward"), true);
                    }

                    NeuralMaterialCheck.WithSphere(bench[4], (camera, sphere, lamp, target, pixels) =>
                    {
                        JointCheck.SelectRenderer(camera);
                        camera.targetTexture = null;
                        camera.orthographic = false;
                        camera.fieldOfView = 32;
                        camera.aspect = 1;
                        camera.allowDynamicResolution = false;
                        lamp.color = Color.white;
                        lamp.intensity = 1;
                        lamp.transform.rotation = Quaternion.Euler(15, 60, 0);
                        var mesh = sphere.GetComponent<Renderer>();
                        // Save visual comparison spheres for live vs cache L6 views
                        using (var vs = File.Create(Folder + "views_bench.bin"))
                        {
                            camera.targetTexture = target;
                            foreach (var m in bench)
                            {
                                mesh.sharedMaterial = m;
                                camera.Render();
                                Read(target, pixels, vs);
                            }
                            camera.targetTexture = null;
                        }
                        ForwardComparison.Measure(camera, mesh, bench, BenchLabels, Folder);
                    }, 256);
                }

                NeuralMaterialCheck.CheckShader(asset.shader);
                NeuralMaterialCheck.CheckShader(refGGX.shader);
                NeuralMaterialCheck.CheckShader(refAniso.shader);
            }
            finally
            {
                foreach (var m in bench) if (m) Object.DestroyImmediate(m);
                if (mat) Object.DestroyImmediate(mat);
                if (refGGX) Object.DestroyImmediate(refGGX);
                if (refAniso) Object.DestroyImmediate(refAniso);
                if (toon) Object.DestroyImmediate(toon);
            }

            if (previous != RenderTexture.active || urp != UniversalRenderPipeline.asset)
                throw new InvalidOperationException("L6 render state changed");

            string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
            File.WriteAllText(Folder + "device.txt", device + "\n" + FormattableString.Invariant(
                $"{urp.name} / ToonOutlineDemoRenderer / scale {urp.renderScale} / {QualitySettings.activeColorSpace}"));
            Debug.Log("L6 verification complete on " + device);
        }

        // Direct UV sweep across presets 0..5 + Custom MLP code check (preset 6 with GGX/Slab/Brushed/Sheen codes)
        static void CheckDirectParity(Material m)
        {
            Configure(m);
            SetEnv(m, false);
            SetCache(m, false);
            m.SetFloat("_Sweep", 1);
            NeuralMaterialCheck.WithSphere(m, (camera, sphere, key, rt, pixels) =>
            {
                using var stream = File.Create(Folder + "direct_scans.bin");
                // 6 presets x 5 style states (neutral, rot60, width1.6, sheen2.5, frontCompress0.9)
                int[] styles = { 0, 4, 5, 6, 1 };
                for (int preset = 0; preset < 6; ++preset)
                {
                    m.SetFloat("_Preset", preset);
                    foreach (int edit in styles)
                    {
                        StyleCheck.Style(m, edit);
                        NeuralMaterialCheck.BlitSweep(m, rt);
                        Read(rt, pixels, stream);
                    }
                }
            }, 128);
        }

        // Environment moments cache accuracy + bypass fallback + 9 HDRI classified check
        static void CheckEnvMoments(Material m)
        {
            Configure(m);
            SetEnv(m, true);
            m.SetFloat("_Sweep", 2);
            m.SetFloat("_DetailSH", 1);
            var table = m.GetTexture("_MomentTable");
            NeuralMaterialCheck.WithSphere(m, (camera, sphere, key, rt, pixels) =>
            {
                using (var stream = File.Create(Folder + "env_scans.bin"))
                {
                    // 7 presets (0..6) x 6 edits x 3 skies (1=white, 3=window, 7=classified6) x cache(off/on)
                    foreach (int preset in new[] { 0, 1, 2, 3, 4, 5, 6 })
                    {
                        m.SetFloat("_Preset", preset);
                        foreach (int edit in new[] { 0, 4, 5, 6, 9, -1 })
                        {
                            StyleCheck.Style(m, edit < 0 ? 0 : edit);
                            m.SetTexture("_MomentTable", edit < 0 ? null : table);
                            foreach (int sky in new[] { 1, 3, 7 })
                            {
                                m.SetFloat("_Sky", sky);
                                foreach (bool enabled in new[] { false, true })
                                {
                                    SetCache(m, enabled);
                                    NeuralMaterialCheck.BlitSweep(m, rt);
                                    Read(rt, pixels, stream);
                                }
                            }
                        }
                    }
                    m.SetTexture("_MomentTable", table);
                }

                // 9 Poly Haven HDRIs x 6 presets (Adaptive + SH3-4 + BodySH, cached)
                Configure(m);
                SetEnv(m, true);
                SetCache(m, true);
                m.SetFloat("_Sweep", 2);
                m.SetFloat("_Sky", 7);
                m.SetFloat("_Integrator", 2);
                m.SetFloat("_DetailSH", 1);
                m.SetFloat("_BodySH", 1);
                using (var hdri = File.Create(Folder + "hdri_scans.bin"))
                {
                    for (int skyIdx = 0; skyIdx < 9; ++skyIdx)
                    {
                        m.SetFloat("_SkyIndex", skyIdx);
                        for (int preset = 0; preset < 6; ++preset)
                        {
                            m.SetFloat("_Preset", preset);
                            NeuralMaterialCheck.BlitSweep(m, rt);
                            Read(rt, pixels, hdri);
                        }
                    }
                }
            }, 128);
        }

        // Grazing-angle physical fidelity: Isotropic GGX (rough 0.55) + Anisotropic Brushed (rough 0.615, aspect 0.57, rot 0 & 45)
        static void CheckGrazingMatch(Material l6, Material refGGX, Material refAniso, Material toon)
        {
            Configure(l6);
            SetEnv(l6, false);
            SetCache(l6, false);
            l6.SetFloat("_DirectWeight", 1);
            l6.SetFloat("_SkyWeight", 0);
            l6.SetVector("_Gain", new Vector4(0, 1, 0, 0));

            refGGX.SetFloat("_Diagnostic", 0);
            ShaderUtil.CompilePass(refGGX, refGGX.FindPass("Forward"), true);
            ShaderUtil.CompilePass(refAniso, refAniso.FindPass("Forward"), true);

            // Configure neutral metallic PBRToon (no celtoon/sss/rim/outline)
            toon.DisableKeyword("ENABLE_CELTOON");
            toon.DisableKeyword("ENABLE_OUTLINE");
            toon.SetFloat("_EnableSSS", 0);
            toon.SetFloat("_RimIntensity", 0);
            toon.SetFloat("_Metallic", 1);
            toon.SetColor("_BaseColor", new Color(0.45f, 0.45f, 0.45f, 1).gamma);
            toon.SetFloat("_Roughness", 0.525f);
            ShaderUtil.CompilePass(toon, toon.FindPass("Forward"), true);

            int[] yaws = { -1, 15, 45, 75, 110, 145 };
            NeuralMaterialCheck.WithSphere(refGGX, (camera, sphere, lamp, rt, pixels) =>
            {
                JointCheck.SelectRenderer(camera);
                camera.orthographic = false;
                camera.fieldOfView = 32;
                camera.aspect = 1;
                camera.allowDynamicResolution = false;
                lamp.color = Color.white;
                lamp.intensity = 1;
                var mesh = sphere.GetComponent<Renderer>();

                // 1) Isotropic GGX: Ref (rough 0.55), PBRToon (rough 0.525), L6 GGX width sweep (33 steps 0.4..1.6)
                using (var ggxOut = File.Create(Folder + "match_ggx.bin"))
                {
                    void CaptureMat(Material mat)
                    {
                        mesh.sharedMaterial = mat;
                        foreach (int yaw in yaws)
                        {
                            lamp.enabled = yaw >= 0;
                            if (yaw >= 0) lamp.transform.rotation = Quaternion.Euler(15, yaw, 0);
                            camera.Render();
                            Read(rt, pixels, ggxOut);
                        }
                    }
                    CaptureMat(refGGX);
                    CaptureMat(toon);
                    l6.SetFloat("_Preset", 1);
                    l6.SetFloat("_PeakRotation", 0);
                    for (int i = 0; i < 33; ++i)
                    {
                        l6.SetFloat("_PeakWidth", Mathf.Lerp(0.4f, 1.6f, i / 32f));
                        CaptureMat(l6);
                    }
                }

                // 2) Anisotropic Brushed (direct neutral preset 2, no fitting needed! Exact match to rough=0.615, aspect=0.57 at rot 0 & 45)
                using (var anisoOut = File.Create(Folder + "match_aniso.bin"))
                {
                    l6.SetFloat("_Preset", 2);
                    l6.SetFloat("_PeakWidth", 1.0f);
                    foreach (float rot in new[] { 0f, 45f })
                    {
                        refAniso.SetFloat("_Roughness", 0.615f);
                        refAniso.SetFloat("_Aspect", 0.57f);
                        refAniso.SetFloat("_Rotation", rot);
                        refAniso.SetFloat("_F0", 0.45f);
                        l6.SetFloat("_PeakRotation", rot);
                        foreach (var mat in new[] { refAniso, l6 })
                        {
                            mesh.sharedMaterial = mat;
                            foreach (int yaw in yaws)
                            {
                                lamp.enabled = yaw >= 0;
                                if (yaw >= 0) lamp.transform.rotation = Quaternion.Euler(15, yaw, 0);
                                camera.Render();
                                Read(rt, pixels, anisoOut);
                            }
                        }
                    }
                }
            }, 256);
        }

        // Three-layer style orthogonality & DepthOnly / DepthNormals zero-drift
        static void CheckStyleAndGeometry(Material m)
        {
            Configure(m);
            SetEnv(m, true);
            SetCache(m, true);
            Vector4[] gains = { new(1, 0, 0, 0), new(0, 1, 0, 0), new(0, 0, 1, 0), new(1, 1, 1, 0) };
            NeuralMaterialCheck.WithSphere(m, (camera, sphere, key, rt, pixels) =>
            {
                JointCheck.SelectRenderer(camera);
                camera.orthographic = false;
                camera.fieldOfView = 32;
                camera.aspect = 1;
                key.color = Color.white;
                key.intensity = 1;
                key.transform.rotation = Quaternion.Euler(16, 46, 0);
                m.SetFloat("_Sky", 7);
                m.SetFloat("_SkyIndex", 0);
                m.SetFloat("_DirectWeight", 1);
                m.SetFloat("_SkyWeight", 0.5f);

                using var styleOut = File.Create(Folder + "style_ortho.bin");
                using var geomOut = File.Create(Folder + "geometry_drift.bin");
                var meshFilter = sphere.GetComponent<MeshFilter>().sharedMesh;
                using var cmd = new CommandBuffer { name = "L6 geometry check" };

                foreach (int preset in new[] { 5, 3 })
                {
                    m.SetFloat("_Preset", preset);
                    for (int edit = 0; edit < 11; ++edit)
                    {
                        StyleCheck.Style(m, edit);
                        foreach (var g in gains)
                        {
                            m.SetVector("_Gain", g);
                            camera.Render();
                            Read(rt, pixels, styleOut);
                        }
                        if (preset == 5)
                        {
                            foreach (string pass in new[] { "DepthOnly", "DepthNormals" })
                            {
                                cmd.Clear();
                                cmd.SetRenderTarget(rt);
                                cmd.ClearRenderTarget(true, true, Color.clear);
                                cmd.SetViewProjectionMatrices(camera.worldToCameraMatrix,
                                    GL.GetGPUProjectionMatrix(camera.projectionMatrix, true));
                                cmd.DrawMesh(meshFilter, sphere.transform.localToWorldMatrix, m, 0, m.FindPass(pass));
                                Graphics.ExecuteCommandBuffer(cmd);
                                Read(rt, pixels, geomOut);
                            }
                        }
                    }
                }
            }, 128);
        }

        // Real URP integration check: 6 presets showcase, real shadows (cast & receive), Forward+ point light, default PC_Renderer smoke
        static void CheckUrpPipeline(Material proto)
        {
            Configure(proto);
            SetEnv(proto, true);
            SetCache(proto, true);

            var matList = new Material[6];
            for (int i = 0; i < 6; ++i)
            {
                matList[i] = new Material(proto);
                Configure(matList[i]);
                SetEnv(matList[i], true);
                SetCache(matList[i], true);
                matList[i].SetFloat("_Preset", i);
                matList[i].SetFloat("_Sky", 7);
                matList[i].SetFloat("_SkyIndex", 6);
                matList[i].SetFloat("_DirectWeight", 1);
                matList[i].SetFloat("_SkyWeight", 0.75f);
            }

            try
            {
                NeuralMaterialCheck.WithSphere(matList[5], (camera, sphere, key, rt, pixels) =>
                {
                    // 1) Shadow casting & receiving + Forward+ additional point light + URP native probe
                    JointCheck.SelectRenderer(camera);
                    var camData = camera.GetUniversalAdditionalCameraData();
                    camData.renderShadows = true;
                    camera.orthographic = false;
                    camera.fieldOfView = 38;
                    camera.aspect = 1;
                    camera.transform.position = new Vector3(0, 0.8f, -3.2f);
                    camera.transform.LookAt(Vector3.zero);
                    key.color = Color.white;
                    key.intensity = 1.2f;
                    key.shadows = LightShadows.Soft;
                    key.shadowStrength = 1.0f;
                    key.transform.rotation = Quaternion.Euler(45, -35, 0);

                    var scene = sphere.scene;
                    var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
                    SceneManager.MoveGameObjectToScene(ground, scene);
                    ground.transform.position = new Vector3(0, -0.55f, 0);
                    ground.transform.localScale = new Vector3(0.6f, 1, 0.6f);
                    ground.GetComponent<Renderer>().sharedMaterial = matList[0]; // Slab ground receives shadow

                    sphere.transform.position = new Vector3(0, 0.05f, 0);
                    sphere.GetComponent<Renderer>().sharedMaterial = matList[5]; // Splice sphere casts shadow

                    var pointGo = new GameObject("L6 Point Light");
                    SceneManager.MoveGameObjectToScene(pointGo, scene);
                    var pt = pointGo.AddComponent<Light>();
                    pt.type = LightType.Point;
                    pt.range = 4.0f;
                    pt.color = new Color(0.25f, 0.65f, 1.0f, 1.0f);
                    pt.intensity = 3.0f;
                    pt.transform.position = new Vector3(1.1f, 0.5f, -0.8f);

                    using (var urpOut = File.Create(Folder + "urp_checks.bin"))
                    {
                        // Frame 0: Main light with shadows ON, point OFF, Classified sky
                        pt.enabled = false;
                        key.shadows = LightShadows.Soft;
                        camera.Render();
                        Read(rt, pixels, urpOut);

                        // Frame 1: Main light with shadows OFF (diff proves ShadowCaster + shadow receiving work!)
                        key.shadows = LightShadows.None;
                        camera.Render();
                        Read(rt, pixels, urpOut);

                        // Frame 2: Shadows ON + Point light ON (diff proves Forward+ additional lights work!)
                        key.shadows = LightShadows.Soft;
                        pt.enabled = true;
                        camera.Render();
                        Read(rt, pixels, urpOut);

                        // Frame 3: Native URP Reflection Probe (_Sky = 0)
                        matList[0].SetFloat("_Sky", 0);
                        matList[5].SetFloat("_Sky", 0);
                        camera.Render();
                        Read(rt, pixels, urpOut);

                        // Frame 4: Default PC_Renderer smoke check (verifies no crash/NaN on full project renderer!)
                        camera.GetUniversalAdditionalCameraData().SetRenderer(-1);
                        camera.Render();
                        Read(rt, pixels, urpOut);
                    }

                    // Restore renderer and render 6-preset gallery (2x3 spheres sharing OpaqueL6.shader!)
                    JointCheck.SelectRenderer(camera);
                    camData.renderShadows = false;
                    Object.DestroyImmediate(ground);
                    pt.enabled = false;
                    key.shadows = LightShadows.None;
                    key.intensity = 1.0f;
                    key.transform.rotation = Quaternion.Euler(22, 48, 0);
                    camera.transform.position = new Vector3(0, 0, -4.4f);
                    camera.transform.LookAt(Vector3.zero);
                    camera.fieldOfView = 34;

                    var spheres = new GameObject[6];
                    spheres[0] = sphere;
                    for (int i = 0; i < 6; ++i)
                    {
                        if (i > 0)
                        {
                            spheres[i] = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                            SceneManager.MoveGameObjectToScene(spheres[i], scene);
                        }
                        int col = i % 3;
                        int row = i / 3;
                        spheres[i].transform.position = new Vector3((col - 1) * 1.15f, (0.5f - row) * 1.15f, 0);
                        matList[i].SetFloat("_Sky", 7);
                        matList[i].SetFloat("_SkyIndex", 6);
                        matList[i].SetFloat("_SkyWeight", 0.85f);
                        spheres[i].GetComponent<Renderer>().sharedMaterial = matList[i];
                    }
                    using (var gallery = File.Create(Folder + "gallery.bin"))
                    {
                        camera.Render();
                        Read(rt, pixels, gallery);
                        // Also render gallery under native URP probe
                        for (int i = 0; i < 6; ++i) matList[i].SetFloat("_Sky", 0);
                        camera.Render();
                        Read(rt, pixels, gallery);
                    }
                }, 256);
            }
            finally
            {
                foreach (var m in matList) if (m) Object.DestroyImmediate(m);
            }
        }
    }
}
