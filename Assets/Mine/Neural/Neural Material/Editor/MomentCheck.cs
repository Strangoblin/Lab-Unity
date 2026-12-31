using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Lab.Neural
{
    /// <summary>Compare the frozen moment table with live inference and capture a shared GGX target.</summary>
    public static class MomentCheck
    {
        const string Root = NeuralMaterialCheck.Root;
        const string Folder = Root + "/Offline~/results/L5/gpu/";
        const string MaterialPath = Root + "/Runtime/MomentsL5.mat";
        static readonly string[] Labels = { "Probe", "ProbeCache", "SH2", "SH2Cache", "SH4", "SH4Cache" };

        [MenuItem("Tools/Neural Material/Bake L5 moments")]
        public static void Bake()
        {
            var bytes = File.ReadAllBytes(Folder + "moments.rgba16");
            var table = LayeredCheck.BakeTexture("PresetMoments", bytes, 64, 640, TextureFormat.RGBAHalf);
            if (AssetDatabase.LoadAssetAtPath<Material>(MaterialPath)) return;
            var sample = new Material(AssetDatabase.LoadAssetAtPath<Material>(Root + "/Runtime/JointL48.mat"));
            sample.SetTexture("_MomentTable", table);
            sample.SetFloat("_Integrator", 2);
            sample.SetFloat("_NormalizePeak", 1);
            sample.SetFloat("_DirectWeight", 1);
            StyleCheck.Style(sample, 0);
            Cache(sample, true);
            AssetDatabase.CreateAsset(sample, MaterialPath);
        }

        static void Cache(Material m, bool enabled)
        {
            m.SetFloat("_UseMoments", enabled ? 1 : 0);
            if (enabled) m.EnableKeyword("_LOBE_MOMENTS");
            else m.DisableKeyword("_LOBE_MOMENTS");
            if (m.IsKeywordEnabled("_LOBE_MOMENTS") != enabled)
                throw new InvalidOperationException("Moment keyword mismatch");
        }

        public static void BakeAndCheck()
        {
            Bake();
            Run();
        }

        [MenuItem("Tools/Neural Material/Check L5")]
        public static void Run() => Check(true);

        [MenuItem("Tools/Neural Material/Check L5 without timing")]
        public static void CheckPrototype() => Check(false);

        static void Check(bool measure)
        {
            var asset = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            var table = AssetDatabase.LoadAssetAtPath<Texture2D>(Root + "/Runtime/PresetMoments.asset");
            var urp = UniversalRenderPipeline.asset;
            var previous = RenderTexture.active;
            if (!asset || !table || asset.GetTexture("_MomentTable") != table ||
                !asset.IsKeywordEnabled("_LOBE_ENVIRONMENT") || !asset.IsKeywordEnabled("_LOBE_MOMENTS") ||
                table.width != 64 || table.height != 640 || table.format != TextureFormat.RGBAHalf ||
                table.filterMode != FilterMode.Bilinear || table.isDataSRGB || !asset.GetTexture("_LightTable"))
                throw new InvalidDataException("Bake and bind L5 moments first");
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(Folder + "bound.rgba16", table.GetRawTextureData());
            var timed = new Material[Labels.Length];
            var reference = new Material(Shader.Find("Hidden/Lab/Neural/MatchedGGX"));
            var toon = new Material(Shader.Find("Render/PBRToon"));
            var flat = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            var neural = new Material(asset);
            try
            {
                for (int i = 0; i < timed.Length; ++i)
                {
                    var m = timed[i] = new Material(asset);
                    Configure(m);
                    Cache(m, i % 2 == 1);
                    m.SetFloat("_Sky", i < 2 ? 0 : 7);
                    m.SetFloat("_DetailSH", i < 4 ? 0 : 1);
                    Compile(m);
                }
                Configure(neural);
                CheckMoments(neural);
                CheckWidth(neural);
                Configure(neural);
                // Exact tangent-space +Z avoids the stock bump texture's 8-bit bias.
                flat.SetPixel(0, 0, new Color(.5f, .5f, 1, 1));
                flat.Apply(false, false);
                Match(neural, toon, reference, flat);
                NeuralMaterialCheck.WithSphere(timed[0], (camera, sphere, lamp, target, pixels) =>
                {
                    Setup(camera, lamp);
                    camera.targetTexture = null;
                    lamp.transform.rotation = Quaternion.Euler(15, 60, 0);
                    var mesh = sphere.GetComponent<Renderer>();
                    using (var stream = File.Create(Folder + "views.bin"))
                    {
                        camera.targetTexture = target;
                        foreach (var m in timed)
                        {
                            mesh.sharedMaterial = m;
                            camera.Render();
                            Read(target, pixels, stream);
                        }
                        camera.targetTexture = null;
                    }
                    if (measure) ForwardComparison.Measure(camera, mesh, timed, Labels, Folder);
                }, 256);
                foreach (var m in new[] { neural, toon, reference }) NeuralMaterialCheck.CheckShader(m.shader);
            }
            finally
            {
                foreach (var m in timed) if (m) Object.DestroyImmediate(m);
                Object.DestroyImmediate(reference);
                Object.DestroyImmediate(neural);
                Object.DestroyImmediate(toon);
                Object.DestroyImmediate(flat);
            }
            if (previous != RenderTexture.active || urp != UniversalRenderPipeline.asset)
                throw new InvalidOperationException("L5 render state changed");
            string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
            File.WriteAllText(Folder + "device.txt", device + "\n" + FormattableString.Invariant(
                $"{urp.name} / ToonOutlineDemoRenderer / scale {urp.renderScale} / {QualitySettings.activeColorSpace}"));
            Debug.Log("L5 moment comparison complete on " + device);
        }

        static void Configure(Material m)
        {
            StyleCheck.Style(m, 0);
            m.SetFloat("_Sweep", 0);
            m.SetFloat("_Preset", 5);
            m.SetFloat("_BodyFraction", .55f);
            m.SetFloat("_BodySH", 1);
            m.SetFloat("_NormalizePeak", 1);
            m.SetFloat("_PeakSamples", 0);
            m.SetFloat("_Integrator", 2);
            m.SetFloat("_SkyIndex", 6);
            m.SetFloat("_DirectWeight", 1);
            m.SetFloat("_SkyWeight", 1);
            m.SetVector("_Gain", Vector4.one);
            m.SetColor("_Tint", Color.white);
        }

        static void Compile(Material m)
        {
            int pass = m.FindPass("Forward");
            if (pass < 0 || !m.shader.isSupported) throw new InvalidOperationException(m.shader.name);
            ShaderUtil.CompilePass(m, pass, true);
            NeuralMaterialCheck.CheckShader(m.shader);
        }

        static void Setup(Camera camera, Light key)
        {
            JointCheck.SelectRenderer(camera);
            camera.orthographic = false;
            camera.fieldOfView = 32;
            camera.aspect = 1;
            camera.allowDynamicResolution = false;
            key.color = Color.white;
            key.intensity = 1;
        }

        static void Read(RenderTexture rt, Texture2D pixels, Stream stream)
        {
            RenderTexture.active = rt;
            pixels.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
            var data = pixels.GetRawTextureData();
            stream.Write(data, 0, data.Length);
        }

        static void CheckMoments(Material m)
        {
            NeuralMaterialCheck.WithSphere(m, (camera, sphere, key, rt, pixels) =>
            {
                using var stream = File.Create(Folder + "scans.bin");
                m.SetFloat("_Sweep", 2);
                m.SetFloat("_DetailSH", 1);
                var table = m.GetTexture("_MomentTable");
                // Validate the full sphere of views, including rotated axes and bypasses.
                foreach (int test in new[] { 0, 1, 2, 3, 4, 5, 6 })
                {
                    m.SetFloat("_Preset", test);
                    foreach (int edit in new[] { 0, 4, 5, 6, 9, -1 })
                    {
                        StyleCheck.Style(m, edit);
                        m.SetTexture("_MomentTable", edit < 0 ? null : table);
                        foreach (int sky in new[] { 1, 3, 7 })
                        {
                            m.SetFloat("_Sky", sky);
                            foreach (bool enabled in new[] { false, true })
                            {
                                Cache(m, enabled);
                                NeuralMaterialCheck.BlitSweep(m, rt);
                                Read(rt, pixels, stream);
                            }
                        }
                    }
                }
                m.SetTexture("_MomentTable", table);
            }, 128);
        }

        // Single-component gains expose accidental coupling between width and other lobes.
        static void CheckWidth(Material m)
        {
            Configure(m);
            Cache(m, true);
            NeuralMaterialCheck.WithSphere(m, (camera, sphere, key, rt, pixels) =>
            {
                using var stream = File.Create(Folder + "width.bin");
                foreach (int sky in new[] { 0, 1, 7 })
                foreach (float width in new[] { .3f, 1, 1.6f, 2.5f })
                foreach (var gain in new[] { new Vector4(0, 1, 0, 0), new Vector4(1, 0, 1, 0) })
                foreach (int normalized in new[] { 0, 1 })
                {
                    m.SetFloat("_Sky", sky);
                    m.SetFloat("_Sweep", sky == 0 ? 1 : 2);
                    m.SetFloat("_PeakWidth", width);
                    m.SetVector("_Gain", gain);
                    m.SetFloat("_NormalizePeak", normalized);
                    NeuralMaterialCheck.BlitSweep(m, rt);
                    Read(rt, pixels, stream);
                }
            }, 128);
        }

        // Measured width sweeps are fit offline using only the first two lit poses.
        static void Match(Material neural, Material toon, Material reference, Texture2D flat)
        {
            Cache(neural, false);
            neural.DisableKeyword("_LOBE_ENVIRONMENT");
            neural.SetFloat("_Environment", 0);
            neural.SetFloat("_Preset", 1);
            neural.SetFloat("_NormalizePeak", 0);
            neural.SetVector("_Gain", new Vector4(0, 1, 0, 0));
            toon.DisableKeyword("ENABLE_CELTOON");
            toon.DisableKeyword("ENABLE_OUTLINE");
            toon.SetFloat("_EnableSSS", 0);
            toon.SetFloat("_RimIntensity", 0);
            toon.SetFloat("_Metallic", 1);
            toon.SetColor("_BaseColor", new Color(.45f, .45f, .45f, 1).gamma);
            foreach (var m in new[] { reference, toon, neural }) Compile(m);
            NeuralMaterialCheck.WithSphere(reference, (camera, sphere, lamp, rt, pixels) =>
            {
                Setup(camera, lamp);
                var mesh = sphere.GetComponent<Renderer>();
                using var original = File.Create(Folder + "match.bin");
                using var aligned = File.Create(Folder + "flat-toon.bin");
                var red = new byte[rt.width * rt.height * sizeof(float)];
                var angles = new[] { -1, 15, 45, 75, 110, 145 };
                var paths = new[] { reference, toon, neural, toon };
                for (int path = 0; path < paths.Length; ++path)
                {
                    var m = paths[path];
                    if (path == 3) m.SetTexture("_NormalTex", flat);
                    var stream = path == 3 ? aligned : original;
                    mesh.sharedMaterial = m;
                    for (int i = 0; i < (m == reference ? 1 : 33); ++i)
                    {
                        if (m == toon) m.SetFloat("_Roughness", .1f + .8f*i/32);
                        if (m == neural) m.SetFloat("_PeakWidth", .4f + 1.2f*i/32);
                        foreach (int yaw in angles)
                        {
                            lamp.enabled = yaw >= 0;
                            lamp.transform.rotation = Quaternion.Euler(15, yaw, 0);
                            camera.Render();
                            RenderTexture.active = rt;
                            pixels.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
                            var colors = pixels.GetRawTextureData<Color>();
                            for (int j = 0; j < colors.Length; ++j)
                                BitConverter.TryWriteBytes(red.AsSpan(4*j, 4), colors[j].r);
                            stream.Write(red, 0, red.Length);
                        }
                    }
                }
                // Keep the original fit in match.bin. Three RGB groups record
                // nine separate responses with identical widths and poses.
                mesh.sharedMaterial = reference;
                using var diagnostic = File.Create(Folder + "grazing.bin");
                for (int group = 1; group <= 3; ++group)
                {
                    reference.SetFloat("_Diagnostic", group);
                    for (int i = 0; i < 33; ++i)
                    {
                        reference.SetFloat("_PeakWidth", .4f + 1.2f*i/32);
                        foreach (int yaw in angles)
                        {
                            lamp.enabled = yaw >= 0;
                            lamp.transform.rotation = Quaternion.Euler(15, yaw, 0);
                            camera.Render();
                            Read(rt, pixels, diagnostic);
                        }
                    }
                }
            }, 256);
        }
    }
}
