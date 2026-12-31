using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Lab.Neural
{
    /// <summary>Compare environment-only, light-only and summed Forward shading on a temporary sphere.</summary>
    public static class EnvironmentCheck
    {
        const string Root = NeuralMaterialCheck.Root;
        const string Folder = Root + "/Offline~/results/L45/gpu";

        [MenuItem("Tools/Neural Material/Check L4.5")]
        public static void Run()
        {
            var source = AssetDatabase.LoadAssetAtPath<Material>(Root + "/Runtime/EnvironmentL45.mat");
            if (!source || !source.shader.isSupported || !source.IsKeywordEnabled("_LOBE_ENVIRONMENT"))
                throw new InvalidOperationException("Missing L4.5 environment variant");
            var mat = new Material(source);
            try
            {
                ShaderUtil.CompilePass(mat, mat.FindPass("Forward"), true);
                NeuralMaterialCheck.CheckShader(mat.shader);
                Directory.CreateDirectory(Folder);
                mat.SetVector("_Gain", Vector4.one);
                mat.SetColor("_Tint", Color.white);
                mat.SetFloat("_BodyFraction", .55f);
                mat.SetFloat("_BackSharpness", 0);
                NeuralMaterialCheck.WithSphere(mat, (camera, sphere, light, target, pixels) =>
                {
                    camera.farClipPlane = 5;
                    camera.fieldOfView = 32;
                    light.transform.rotation = Quaternion.Euler(16, 46, 0);
                    using var scans = File.Create(Folder + "/scans.bin");
                    using var views = File.Create(Folder + "/views.bin");
                    foreach (int preset in new[] { 0, 1, 2, 3, 5 })
                    {
                        mat.SetFloat("_Preset", preset);
                        mat.SetFloat("_Sweep", 2);
                        for (int test = 0; test < 9; ++test)
                        {
                            mat.SetFloat("_Sky", test < 6 ? Mathf.Min(test + 1, 3) : test - 2);
                            mat.SetFloat("_PeakSamples", test == 2 ? 1 : 3);
                            mat.SetFloat("_PeakRotation", test == 4 ? 90 : 0);
                            mat.SetFloat("_PeakWidth", test == 5 ? 1.6f : 1);
                            mat.SetFloat("_FrontSharpness", test == 5 ? .8f : 0);
                            mat.SetFloat("_SheenPower", test == 5 ? 2.5f : 1);
                            Graphics.Blit(Texture2D.whiteTexture, target, mat, 0);
                            Read(target, pixels, scans);
                        }
                        mat.SetFloat("_Sweep", 0);
                        mat.SetFloat("_PeakWidth", 1);
                        mat.SetFloat("_FrontSharpness", 0);
                        mat.SetFloat("_SheenPower", 1);
                        // Dark, direct, window, sum, single tap, rotated, gradient, white, URP, perspective, ring, hybrid, auto probe.
                        for (int test = 0; test < 13; ++test)
                        {
                            camera.orthographic = test != 9;
                            light.enabled = test == 1 || test == 3;
                            mat.SetFloat("_DirectWeight", light.enabled ? 1 : 0);
                            mat.SetFloat("_SkyWeight", test < 2 ? 0 : 1);
                            int sky = test == 6 ? 2 : test == 7 ? 1 : test == 8 || test == 12 ? 0 : 3;
                            mat.SetFloat("_Sky", test == 10 ? 5 : test == 11 ? 6 : sky);
                            mat.SetFloat("_PeakRotation", test == 5 ? 90 : 0);
                            mat.SetFloat("_PeakSamples", test == 4 ? 1 : test == 12 ? 0 : 3);
                            camera.Render();
                            Read(target, pixels, views);
                        }
                    }
                }, 128);
                NeuralMaterialCheck.CheckShader(mat.shader);
                string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
                File.WriteAllText(Folder + "/device.txt", device);
                Debug.Log("L4.5 environment complete on " + device);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mat);
            }
        }

        static void Read(RenderTexture rt, Texture2D pixels, Stream stream)
        {
            RenderTexture.active = rt;
            pixels.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
            var data = pixels.GetRawTextureData();
            stream.Write(data, 0, data.Length);
        }
    }
}
