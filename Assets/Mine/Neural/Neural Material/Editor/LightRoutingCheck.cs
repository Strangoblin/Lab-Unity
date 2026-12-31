using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Lab.Neural
{
    /// <summary>Capture all routing policies for the nine baked skies in the same Forward pass.</summary>
    public static class LightRoutingCheck
    {
        const string Root = NeuralMaterialCheck.Root;
        const string Folder = Root + "/Offline~/results/L46/gpu";

        public static void Regression()
        {
            Run();
            EnvironmentCheck.Run();
            LobeCheck.Run();
        }

        [MenuItem("Tools/Neural Material/Check L4.6")]
        public static void Run()
        {
            var source = AssetDatabase.LoadAssetAtPath<Material>(Root + "/Runtime/LightRoutingL46.mat");
            var table = AssetDatabase.LoadAssetAtPath<Texture2D>(Root + "/Runtime/LightRouting.l46sky");
            if (!table || table.height != 36 || table.width != 41 || !source || !source.shader.isSupported)
                throw new InvalidOperationException("Missing routing data");
            if (source.GetTexture("_LightTable") != table || !source.IsKeywordEnabled("_LOBE_ENVIRONMENT")
                || source.GetFloat("_Sky") != 7 || source.GetFloat("_Integrator") != 2)
                throw new InvalidOperationException("Invalid L4.6 material binding");
            var mat = new Material(source);
            try
            {
                mat.SetFloat("_DirectWeight", 0);
                mat.SetFloat("_SkyWeight", 1);
                mat.SetFloat("_PeakSamples", 0);
                ShaderUtil.CompilePass(mat, mat.FindPass("Forward"), true);
                NeuralMaterialCheck.CheckShader(mat.shader);
                Directory.CreateDirectory(Folder);
                NeuralMaterialCheck.WithSphere(mat, (camera, sphere, light, target, pixels) =>
                {
                    light.enabled = false;
                    camera.farClipPlane = 5;
                    using var scans = File.Create(Folder + "/scans.bin");
                    using var views = File.Create(Folder + "/views.bin");
                    for (int sky = 0; sky < table.height / 4; ++sky)
                    {
                        mat.SetFloat("_SkyIndex", sky);
                        foreach (int preset in new[] { 0, 1, 2, 3, 5 })
                        {
                            mat.SetFloat("_Preset", preset);
                            for (int mode = 0; mode < 4; ++mode)
                            {
                                mat.SetFloat("_Integrator", mode);
                                mat.SetFloat("_Sweep", 2);
                                NeuralMaterialCheck.BlitSweep(mat, target);
                                Read(target, pixels, scans);
                                mat.SetFloat("_Sweep", 0);
                                camera.Render();
                                Read(target, pixels, views);
                            }
                        }
                    }
                }, 128);
                NeuralMaterialCheck.CheckShader(mat.shader);
                string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
                File.WriteAllText(Folder + "/device.txt", device);
                Debug.Log("L4.6 routing complete on " + device);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mat);
            }
        }

        static void Read(RenderTexture target, Texture2D pixels, Stream stream)
        {
            RenderTexture.active = target;
            pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0, false);
            var data = pixels.GetRawTextureData();
            stream.Write(data, 0, data.Length);
        }
    }
}
