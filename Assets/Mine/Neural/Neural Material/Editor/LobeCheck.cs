using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Lab.Neural
{
    /// <summary>Compile and compare the shared parameter renderer without saving scenes.</summary>
    public static class LobeCheck
    {
        const string Root = NeuralMaterialCheck.Root;
        const string Folder = Root + "/Offline~/results/L4/gpu";

        [MenuItem("Tools/Neural Material/Check L4")]
        public static void Run()
        {
            var source = AssetDatabase.LoadAssetAtPath<Material>(Root + "/Runtime/SharedLobes.mat");
            if (!source || !source.shader.isSupported) throw new InvalidOperationException("Missing L4 material");
            var mat = new Material(source);
            try
            {
                foreach (string pass in new[] { "Forward", "DepthOnly", "DepthNormals", "ShadowCaster" })
                {
                    int index = mat.FindPass(pass);
                    if (index < 0) throw new InvalidOperationException(pass);
                    ShaderUtil.CompilePass(mat, index, true);
                }
                NeuralMaterialCheck.CheckShader(mat.shader);
                Directory.CreateDirectory(Folder);
                mat.SetVector("_Gain", Vector4.one);
                mat.SetColor("_Tint", Color.white);
                mat.SetFloat("_BodyFraction", .55f);
                mat.SetFloat("_BackSharpness", 0);
                NeuralMaterialCheck.WithSphere(mat, (camera, sphere, light, target, pixels) =>
                {
                    if (!sphere.GetComponent<MeshFilter>().sharedMesh.HasVertexAttribute(
                        UnityEngine.Rendering.VertexAttribute.Tangent)) throw new InvalidOperationException("Missing tangent");
                    camera.farClipPlane = 5;
                    camera.fieldOfView = 32;
                    light.transform.rotation = Quaternion.Euler(16, 46, 0);
                    var rig = new GameObject("L4 additional blue light");
                    SceneManager.MoveGameObjectToScene(rig, sphere.scene);
                    var fill = rig.AddComponent<Light>();
                    fill.type = LightType.Point;
                    fill.range = 3;
                    fill.color = Color.blue;
                    fill.intensity = 2;
                    fill.transform.position = new Vector3(.9f, .45f, -.9f);
                    using var scans = File.Create(Folder + "/scans.bin");
                    using var views = File.Create(Folder + "/views.bin");
                    for (int preset = 0; preset < 6; ++preset)
                    {
                        mat.SetFloat("_Preset", preset);
                        for (int mode = 0; mode < 5; ++mode)
                        {
                            mat.SetFloat("_PeakRotation", mode == 1 ? 60 : 0);
                            mat.SetFloat("_PeakWidth", mode == 2 ? 1.6f : 1);
                            mat.SetFloat("_SheenPower", mode == 3 ? 2.5f : 1);
                            mat.SetFloat("_FrontSharpness", mode == 4 ? .8f : 0);
                            mat.SetFloat("_Sweep", 1);
                            Graphics.Blit(Texture2D.whiteTexture, target, mat, 0);
                            Read(target, pixels, scans);
                            mat.SetFloat("_Sweep", 0);
                            camera.orthographic = true;
                            fill.enabled = false;
                            camera.Render();
                            Read(target, pixels, views);
                            if (mode != 0) continue;
                            fill.enabled = true;
                            camera.Render();
                            Read(target, pixels, views);
                            fill.enabled = false;
                            camera.orthographic = false;
                            camera.Render();
                            Read(target, pixels, views);
                        }
                    }
                }, 128);
                NeuralMaterialCheck.CheckShader(mat.shader);
                string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
                File.WriteAllText(Folder + "/device.txt", device);
                Debug.Log("Shared lobes L4 complete on " + device);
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
