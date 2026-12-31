using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Lab.Neural
{
    public static class VariableSheetCheck
    {
        const string Root = NeuralMaterialCheck.Root;
        const string Output = Root + "/Offline~/results/L15";
        const int Width = 128, Height = 64;
        static readonly string[] Inputs = { "_OpticalDepth", "_Pigment", "_FrontSkin", "_BackSkin",
            "_Absorption", "_Scattering", "_Anisotropy", "_Roughness", "_Ior" };

        [MenuItem("Tools/Neural Material/Bake L1.5 core LUT")]
        public static void Bake() => LayeredCheck.BakeTransport("L15", "CoreFlux", "VariableSheet",
            "core.rg16", 16, 16, TextureFormat.RGHalf);

        public static void Regression()
        {
            Bake();
            Run();
            NeuralMaterialCheck.Regression();
        }

        [MenuItem("Tools/Neural Material/Check L1.5")]
        public static void Run()
        {
            var sample = AssetDatabase.LoadAssetAtPath<Material>(Root + "/Runtime/ThinLayerL15.mat");
            if (!sample || !sample.shader.isSupported || !sample.GetTexture("_Transport"))
                throw new InvalidOperationException("L1.5 material or LUT missing");
            var folder = Directory.CreateDirectory(Output + "/gpu");
            var mat = new Material(sample);
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(Width, Height, 0, RenderTextureFormat.ARGBFloat,
                RenderTextureReadWrite.Linear);
            var pixels = new Texture2D(Width, Height, TextureFormat.RGBAFloat, false, true);
            try
            {
                for (int mode = 0; mode < 3; mode++)
                {
                    NeuralMaterialCheck.SelectMode(mat, mode);
                    ShaderUtil.CompilePass(mat, 0, true);
                }
                NeuralMaterialCheck.CheckShader(mat.shader);
                using var controls = new BinaryReader(File.OpenRead(Output + "/controls.f32"));
                using var output = File.Create(Path.Combine(folder.FullName, "sweep.bin"));
                mat.SetFloat("_Sweep", 1);
                mat.SetFloat("_Azimuth", 2.6f);
                while (controls.BaseStream.Position < controls.BaseStream.Length)
                {
                    foreach (string key in Inputs) mat.SetFloat(key, controls.ReadSingle());
                    for (int reverse = 0; reverse < 2; reverse++)
                    for (int body = 0; body < 2; body++)
                    for (int mode = 0; mode < 3; mode++)
                    {
                        mat.SetFloat("_Reverse", reverse);
                        mat.SetFloat("_BodyOnly", body);
                        NeuralMaterialCheck.SelectMode(mat, mode);
                        Graphics.Blit(Texture2D.whiteTexture, target, mat, 0);
                        RenderTexture.active = target;
                        pixels.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
                        var data = pixels.GetRawTextureData();
                        output.Write(data, 0, data.Length);
                    }
                }
                controls.BaseStream.Position = 0;
                foreach (string key in Inputs) mat.SetFloat(key, controls.ReadSingle());
                mat.SetFloat("_Reverse", 0);
                mat.SetFloat("_BodyOnly", 0);
                NeuralMaterialCheck.CaptureSphere(mat, folder.FullName, true, false);
                NeuralMaterialCheck.CheckShader(mat.shader);
                string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
                File.WriteAllText(Path.Combine(folder.FullName, "device.txt"), device);
                Debug.Log($"L1.5 variable sweep complete on {device}, {output.Length} bytes");
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.DestroyImmediate(pixels);
                UnityEngine.Object.DestroyImmediate(mat);
            }
        }
    }
}
