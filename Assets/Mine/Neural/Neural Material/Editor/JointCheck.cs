using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Lab.Neural
{
    /// <summary>Measure equal-budget source integration with independent style controls.</summary>
    public static class JointCheck
    {
        const string Root = NeuralMaterialCheck.Root;
        const string Folder = Root + "/Offline~/results/L48/gpu";
        static readonly int[] Modes = { 1, 4, 5, 2 };
        static readonly int[] Presets = { 0, 1, 2, 3, 5 };

        public static void Regression()
        {
            Run();
            StyleCheck.Regression();
        }

        [MenuItem("Tools/Neural Material/Check L4.8")]
        public static void Run()
        {
            var source = AssetDatabase.LoadAssetAtPath<Material>(Root + "/Runtime/JointL48.mat");
            var table = AssetDatabase.LoadAssetAtPath<Texture2D>(Root + "/Runtime/LightRouting.l46sky");
            if (!source || !source.shader.isSupported || !source.IsKeywordEnabled("_LOBE_ENVIRONMENT")
                || source.GetFloat("_DetailSH") != 1 || source.GetFloat("_BodySH") != 1 || source.GetFloat("_Integrator") != 5
                || !table || source.GetTexture("_LightTable") != table || table.height != 36)
                throw new InvalidOperationException("Missing L4.8 material or light table");
            var mat = new Material(source);
            try
            {
                foreach (string pass in new[] { "Forward", "DepthOnly", "DepthNormals", "ShadowCaster" })
                    ShaderUtil.CompilePass(mat, mat.FindPass(pass), true);
                NeuralMaterialCheck.CheckShader(mat.shader);
                Directory.CreateDirectory(Folder);
                mat.SetColor("_Tint", Color.white);
                mat.SetFloat("_BodyFraction", .55f);
                mat.SetFloat("_PeakSamples", 0);
                mat.SetFloat("_DirectWeight", 0);
                mat.SetFloat("_SkyWeight", 1);
                mat.SetFloat("_Sky", 7);
                mat.SetVector("_Gain", Vector4.one);
                NeuralMaterialCheck.WithSphere(mat, (camera, sphere, key, target, pixels) =>
                {
                    SelectRenderer(camera);
                    key.enabled = false;
                    using var low = File.Create(Folder + "/low.bin");
                    using var scans = File.Create(Folder + "/scans.bin");
                    using var views = File.Create(Folder + "/views.bin");
                    using var choices = File.Create(Folder + "/choices.bin");
                    using var isolation = File.Create(Folder + "/isolation.bin");
                    for (int sky = 0; sky < 9; ++sky)
                    {
                        mat.SetFloat("_SkyIndex", sky);
                        for (int test = 0; test < 11; ++test)
                        {
                            mat.SetFloat("_Preset", test == 10 ? 2 : Presets[test % 5]);
                            StyleCheck.Style(mat, test >= 5 && test < 10 ? 7 : 0);
                            if (test == 10)
                            {
                                mat.SetFloat("_PeakWidth", .65f);
                                mat.SetFloat("_PeakRotation", 45);
                            }
                            foreach (int mode in Modes)
                            {
                                mat.SetFloat("_Integrator", mode);
                                mat.SetFloat("_DetailSH", 0);
                                Sweep(mat, target, pixels, low, 2);
                                mat.SetFloat("_DetailSH", 1);
                                Sweep(mat, target, pixels, scans, 2);
                                Sweep(mat, target, pixels, scans, 3);
                                if (mode == 4 || mode == 5) Sweep(mat, target, pixels, choices, 4);
                                if (sky != 0 && sky != 5 && sky != 6 && sky != 8) continue;
                                mat.SetFloat("_Sweep", 0);
                                camera.Render();
                                Read(target, pixels, views, false);
                            }
                        }
                    }
                    mat.SetFloat("_Integrator", 5);
                    foreach (int sky in new[] { 0, 5, 6, 8 })
                    {
                        mat.SetFloat("_SkyIndex", sky);
                        foreach (int preset in new[] { 5, 3 })
                        {
                            mat.SetFloat("_Preset", preset);
                            for (int edit = 0; edit < 11; ++edit)
                            {
                                StyleCheck.Style(mat, edit);
                                foreach (var g in new[] { Vector4.one, new Vector4(1,0,0,0),
                                             new Vector4(0,1,0,0), new Vector4(0,0,1,0) })
                                {
                                    mat.SetVector("_Gain", g);
                                    Sweep(mat, target, pixels, isolation, 2, false);
                                }
                                Sweep(mat, target, pixels, isolation, 4, false);
                            }
                        }
                    }
                    Motion(mat, target, pixels);
                }, 128);
                NeuralMaterialCheck.CheckShader(mat.shader);
                string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
                File.WriteAllText(Folder + "/device.txt", device);
                Debug.Log("L4.8 joint integration complete on " + device);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mat);
            }
        }

        internal static void SelectRenderer(Camera camera)
        {
            var renderers = UniversalRenderPipeline.asset.rendererDataList;
            int index = -1;
            for (int i = 0; i < renderers.Length; ++i)
                if (renderers[i] && renderers[i].name == "ToonOutlineDemoRenderer") index = i;
            if (index < 0) throw new InvalidOperationException("Missing isolated Forward+ renderer");
            camera.GetUniversalAdditionalCameraData().SetRenderer(index);
            camera.farClipPlane = 5;
        }

        // Hold every query fixed while crossing source boundaries. Read only the
        // edited component's explicit sources so the common sky cannot hide jumps.
        static void Motion(Material mat, RenderTexture target, Texture2D pixels)
        {
            using var stream = File.Create(Folder + "/motion.bin");
            foreach (int sky in new[] { 0, 5, 6, 8 })
            foreach (bool body in new[] { true, false })
            {
                mat.SetFloat("_SkyIndex", sky);
                mat.SetFloat("_Preset", body ? 0 : 2);
                StyleCheck.Style(mat, 0);
                mat.SetVector("_Gain", body ? new Vector4(1,0,0,0) : new Vector4(0,1,0,0));
                mat.SetFloat("_FrontSharpness", body ? .8f : 0);
                mat.SetFloat("_BackSharpness", body ? .35f : 0);
                mat.SetFloat("_PeakWidth", body ? 1 : .65f);
                for (int step = -64; step <= 64; ++step)
                {
                    float t = step / 64f;
                    if (body) mat.SetVector("_BodyTilt", new Vector4(.5f*t, 0, 0, 0));
                    else mat.SetFloat("_PeakRotation", 90*t);
                    foreach (int mode in new[] { 4, 2, 5 })
                    {
                        mat.SetFloat("_Integrator", mode);
                        Sweep(mat, target, pixels, stream, 3);
                    }
                    Sweep(mat, target, pixels, stream, 4);
                }
            }
        }

        static void Sweep(Material mat, RenderTexture rt, Texture2D pixels, Stream stream, int test, bool sparse = true)
        {
            mat.SetFloat("_Sweep", test);
            NeuralMaterialCheck.BlitSweep(mat, rt);
            Read(rt, pixels, stream, sparse);
        }

        static void Read(RenderTexture target, Texture2D pixels, Stream stream, bool sparse)
        {
            RenderTexture.active = target;
            pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0, false);
            var data = pixels.GetRawTextureData();
            if (!sparse)
            {
                stream.Write(data, 0, data.Length);
                return;
            }
            // Retain the same 16 x 16 queries as the L4.6 full HDR reference.
            var subset = new byte[16 * 16 * 16];
            int offset = 0;
            for (int y = 4; y < 128; y += 8)
                for (int x = 4; x < 128; x += 8)
                {
                    Buffer.BlockCopy(data, (128*y+x)*16, subset, offset, 16);
                    offset += 16;
                }
            stream.Write(subset, 0, subset.Length);
        }
    }
}
