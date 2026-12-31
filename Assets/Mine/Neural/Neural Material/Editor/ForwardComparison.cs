using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Stopwatch = System.Diagnostics.Stopwatch;
using Object = UnityEngine.Object;

namespace Lab.Neural
{
    /// <summary>Matched preview inputs and synchronized request timings on material copies.</summary>
    public static class ForwardComparison
    {
        const string Root = NeuralMaterialCheck.Root;
        const string Folder = Root + "/Offline~/results/L48/gpu/";
        static readonly string[] Cases = {
            "PBRToon", "SlabL3", "Direct", "Probe", "AdaptiveL2", "JointL2",
            "CentersL4", "LightL4", "JointL4", "AdaptiveL4", "PBRToonSSS"
        };

        [MenuItem("Tools/Neural Material/Compare L4.8 Forward")]
        public static void Run()
        {
            CaptureAligned();
            Benchmark();
        }

        static void Benchmark()
        {
            Directory.CreateDirectory(Folder);
            var previous = RenderTexture.active;
            var pipeline = UniversalRenderPipeline.asset;
            var source = AssetDatabase.LoadAssetAtPath<Material>(Root + "/Runtime/JointL48.mat");
            var slab = AssetDatabase.LoadAssetAtPath<Material>(Root + "/Runtime/SingleSlab.mat");
            var toon = Shader.Find("Render/PBRToon");
            if (!toon || !source || !slab || !source.GetTexture("_LightTable"))
                throw new InvalidOperationException("Missing Forward comparison inputs");
            var materials = new Material[Cases.Length];
            try
            {
                for (int i = 0; i < materials.Length; ++i)
                {
                    var m = materials[i] = i == 0 || i == 10 ? new Material(toon) : new Material(i == 1 ? slab : source);
                    Configure(m, i);
                    int pass = m.FindPass("Forward");
                    if (!m.shader.isSupported || pass < 0) throw new InvalidOperationException(Cases[i]);
                    ShaderUtil.CompilePass(m, pass, true);
                    NeuralMaterialCheck.CheckShader(m.shader);
                }
                NeuralMaterialCheck.WithSphere(materials[0], (camera, sphere, key, target, pixels) =>
                {
                    JointCheck.SelectRenderer(camera);
                    camera.targetTexture = null;
                    camera.orthographic = false;
                    camera.fieldOfView = 32;
                    camera.aspect = 1;
                    camera.allowDynamicResolution = false;
                    key.color = Color.white;
                    key.intensity = 1;
                    var mesh = sphere.GetComponent<Renderer>();
                    key.transform.rotation = Quaternion.Euler(15, 60, 0);
                    Measure(camera, mesh, materials, Cases, Folder);
                }, 384);
                foreach (var m in materials) NeuralMaterialCheck.CheckShader(m.shader);
            }
            finally
            {
                foreach (var m in materials) if (m) Object.DestroyImmediate(m);
            }
            if (RenderTexture.active != previous || pipeline != UniversalRenderPipeline.asset)
                throw new InvalidOperationException("Render state changed");
            string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
            File.WriteAllText(Folder + "forward.txt", device + "\n" + FormattableString.Invariant(
                $"{pipeline.name} / ToonOutlineDemoRenderer / scale {pipeline.renderScale} / {QualitySettings.activeColorSpace}"));
            Debug.Log("L4.8 Forward comparison complete on " + device);
        }

        static void Configure(Material m, int index)
        {
            if (index == 0 || index == 10)
            {
                m.EnableKeyword("ENABLE_CELTOON");
                m.SetFloat("_EnableCelToon", 1);
                m.SetFloat("_EnableSSS", index == 10 ? 1 : 0);
                if (index == 10)
                {
                    var lut = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Textures/SSS_LUT.asset");
                    if (!lut || lut.width <= 2) throw new InvalidOperationException("Missing PBRToon SSS LUT");
                    m.SetTexture("_SSSLut", lut);
                    m.SetFloat("_SSSWeight", .5f);
                    m.SetFloat("_SSSScatter", .3f);
                    m.SetFloat("_Anisotropy", .8f);
                }
                m.SetFloat("_EnableOutline", 0);
                m.DisableKeyword("ENABLE_OUTLINE");
                m.SetFloat("_RimIntensity", 0);
                m.SetFloat("_ToonSharpnessFront", .8f);
                m.SetFloat("_ToonSharpnessBack", .35f);
                if (!m.IsKeywordEnabled("ENABLE_CELTOON")) throw new InvalidOperationException(Cases[index]);
                return;
            }
            m.SetFloat("_Sweep", 0);
            if (index == 1) return;
            m.SetFloat("_Environment", index == 2 ? 0 : 1);
            if (index == 2) m.DisableKeyword("_LOBE_ENVIRONMENT");
            else m.EnableKeyword("_LOBE_ENVIRONMENT");
            m.SetFloat("_DirectWeight", 1);
            m.SetFloat("_SkyWeight", 1);
            m.SetFloat("_Sky", index == 3 ? 0 : 7);
            m.SetFloat("_SkyIndex", 6);
            m.SetFloat("_Integrator", index switch { 5 or 8 => 5, 6 => 1, 7 => 4, _ => 2 });
            m.SetFloat("_DetailSH", index >= 6 ? 1 : 0);
            if (m.IsKeywordEnabled("_LOBE_ENVIRONMENT") != (index != 2) ||
                m.GetFloat("_Preset") != 5 || m.GetFloat("_BodySH") != 1)
                throw new InvalidOperationException(Cases[index]);
        }

        static UniversalRenderPipeline.SingleCameraRequest Request(Camera camera, RenderTexture rt)
        {
            var request = new UniversalRenderPipeline.SingleCameraRequest { destination = rt };
            if (!RenderPipeline.SupportsRenderRequest(camera, request))
                throw new InvalidOperationException("Single camera requests unavailable");
            return request;
        }

        // Keep the front-only ablation and the full direct reflection test on the same geometry.
        [MenuItem("Tools/Neural Material/Compare L4.8 aligned scatter")]
        public static void CaptureAligned()
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(Root + "/Editor/AlignedScatter.shader");
            var lut = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Textures/SSS_LUT.asset");
            if (!shader || !shader.isSupported || !lut || lut.width != 128 || lut.height != 128 ||
                lut.format != TextureFormat.RGBAHalf || lut.isDataSRGB || !lut.isReadable)
                throw new InvalidDataException("Invalid aligned scatter inputs");
            Directory.CreateDirectory(Folder);
            var previous = RenderTexture.active;
            var toon = Shader.Find("Render/PBRToon");
            if (!toon) throw new InvalidOperationException("Missing PBRToon");
            string[] variants = { "_RGB_LUT", "_RGB_NETWORK", "_RGB_INTEGRAL", "Production" };
            var materials = new Material[6 + 2 * variants.Length];
            try
            {
                for (int i = 0; i < materials.Length; ++i)
                {
                    bool rgb = i >= 6;
                    bool styled = i == 3 || i == 4 || i >= 6 + variants.Length;
                    string variant = rgb ? variants[(i - 6) % variants.Length] : null;
                    bool production = variant == "Production";
                    var m = materials[i] = new Material(production ? toon : shader);
                    if (production) Configure(m, 10);
                    if (i < 5 || variant == "_RGB_LUT") m.SetTexture("_SSSLut", lut);
                    m.SetTexture("_AOTex", Texture2D.whiteTexture);
                    m.SetFloat("_EnableSSS", 1);
                    m.SetFloat("_SSSWeight", rgb ? .5f : 1);
                    m.SetFloat("_SSSScatter", .3f);
                    m.SetFloat("_ToonSharpnessFront", styled ? .8f : 0);
                    m.SetFloat("_ToonSharpnessBack", rgb && styled ? .35f : 0);
                    if (i == 0) m.EnableKeyword("_SCATTER_FRAME");
                    if (i == 2 || i == 4) m.EnableKeyword("_SCATTER_NEURAL");
                    if (i == 5) m.EnableKeyword("_RGB_SPREAD");
                    if (rgb && !production) m.EnableKeyword(variant);
                    if (styled) m.EnableKeyword("ENABLE_CELTOON");
                    else m.DisableKeyword("ENABLE_CELTOON");
                    ShaderUtil.CompilePass(m, m.FindPass("Forward"), true);
                }
                NeuralMaterialCheck.CheckShader(shader);
                NeuralMaterialCheck.WithSphere(materials[0], (camera, sphere, key, target, pixels) =>
                {
                    JointCheck.SelectRenderer(camera);
                    camera.targetTexture = null;
                    camera.orthographic = false;
                    camera.fieldOfView = 32;
                    camera.aspect = 1;
                    camera.allowDynamicResolution = false;
                    key.color = Color.white;
                    var request = Request(camera, target);
                    var mesh = sphere.GetComponent<Renderer>();
                    using var stream = File.Create(Folder + "aligned.bin");
                    using var reflection = File.Create(Folder + "reflection.bin");
                    foreach (int yaw in new[] { -1, 15, 60, 110, 155 })
                    {
                        key.enabled = yaw >= 0;
                        key.intensity = 1;
                        key.transform.rotation = Quaternion.Euler(15, yaw, 0);
                        for (int i = 0; i < materials.Length; ++i)
                        {
                            mesh.sharedMaterial = materials[i];
                            RenderPipeline.SubmitRenderRequest(camera, request);
                            RenderTexture.active = target;
                            pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0, false);
                            byte[] data = pixels.GetRawTextureData();
                            (i < 5 ? stream : reflection).Write(data, 0, data.Length);
                        }
                    }
                }, 384);
                NeuralMaterialCheck.CheckShader(shader);
                NeuralMaterialCheck.CheckShader(toon);
                File.WriteAllBytes(Folder + "aligned-lut.bin", lut.GetRawTextureData());
            }
            finally
            {
                foreach (var m in materials) if (m) Object.DestroyImmediate(m);
            }
            if (previous != RenderTexture.active) throw new InvalidOperationException("Render state changed");
            string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
            File.WriteAllText(Folder + "aligned.txt", device);
            Debug.Log("L4.8 aligned scatter complete on " + device);
        }

        // L1 synchronization boundary. Rotate and reverse whole blocks in pairs.
        internal static void Measure(Camera camera, Renderer mesh, Material[] materials, string[] labels, string folder)
        {
            const int size = 2048;
            var target = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGBHalf,
                RenderTextureReadWrite.Linear);
            var sample = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            var previous = RenderTexture.active;
            var rows = new StringBuilder("round,block,mode,index,submit_ms,wall_ms,center_green\n");
            try
            {
                var request = Request(camera, target);
                var clock = new Stopwatch();
                int count = materials.Length;
                for (int round = -1; round < 6; ++round)
                for (int block = 0; block < count; ++block)
                {
                    int i = round < 0 ? block : ((round % 2 == 0 ? block : count-1-block) + 3*(round/2)) % count;
                    mesh.sharedMaterial = materials[i];
                    for (int j = -8; j < 12; ++j)
                    {
                        clock.Restart();
                        RenderPipeline.SubmitRenderRequest(camera, request);
                        double submit = clock.Elapsed.TotalMilliseconds;
                        RenderTexture.active = target;
                        sample.ReadPixels(new Rect(size/2, size/2, 1, 1), 0, 0, false);
                        clock.Stop();
                        double wall = clock.Elapsed.TotalMilliseconds;
                        float green = sample.GetPixel(0, 0).g;
                        if (!(green > 0 && green < 65504)) throw new InvalidDataException(labels[i]);
                        if (round >= 0 && j >= 0) rows.AppendLine(FormattableString.Invariant(
                            $"{round},{block},{labels[i]},{j},{submit:F6},{wall:F6},{green:F8}"));
                    }
                }
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(sample);
            }
            File.WriteAllText(folder + "timing.csv", rows.ToString());
        }
    }
}
