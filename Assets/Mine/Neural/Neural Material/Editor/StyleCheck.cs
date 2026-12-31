using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Lab.Neural
{
    /// <summary>Read each response independently so changes cannot cancel in a composite.</summary>
    public static class StyleCheck
    {
        const string Root = NeuralMaterialCheck.Root;
        const string Folder = Root + "/Offline~/results/L47/gpu";
        const int Styles = 11;
        static readonly Vector4[] Gains =
        {
            new(1,0,0,0), new(0,1,0,0), new(0,0,1,0), new(1,1,1,0)
        };

        public static void Regression()
        {
            Run();
            LightRoutingCheck.Regression();
        }

        [MenuItem("Tools/Neural Material/Check L4.7")]
        public static void Run()
        {
            var source = AssetDatabase.LoadAssetAtPath<Material>(Root + "/Runtime/StyleL47.mat");
            if (!source || !source.shader.isSupported || !source.IsKeywordEnabled("_LOBE_ENVIRONMENT")
                || source.GetFloat("_BodySH") != 1 || !source.GetTexture("_LightTable")) throw new InvalidOperationException("Missing L4.7 material");
            var mat = new Material(source);
            try
            {
                foreach (string name in new[] { "Forward", "DepthOnly", "DepthNormals", "ShadowCaster" })
                    ShaderUtil.CompilePass(mat, mat.FindPass(name), true);
                NeuralMaterialCheck.CheckShader(mat.shader);
                Directory.CreateDirectory(Folder);
                mat.SetColor("_Tint", Color.white);
                mat.SetFloat("_BodyFraction", .55f);
                mat.SetFloat("_PeakSamples", 0);
                mat.SetFloat("_Integrator", 2);
                NeuralMaterialCheck.WithSphere(mat, (camera, sphere, key, target, pixels) =>
                {
                    // Compare the material before the PC renderer's independent screen effects.
                    var renderers = UniversalRenderPipeline.asset.rendererDataList;
                    int index = -1;
                    for (int i = 0; i < renderers.Length; i++)
                        if (renderers[i] && renderers[i].name == "ToonOutlineDemoRenderer") index = i;
                    if (index < 0) throw new InvalidOperationException("Missing isolated Forward+ renderer");
                    var cameraData = camera.GetUniversalAdditionalCameraData();
                    camera.farClipPlane = 5;
                    camera.fieldOfView = 32;
                    key.transform.rotation = Quaternion.Euler(16, 46, 0);
                    var rig = new GameObject("L4.7 fill");
                    SceneManager.MoveGameObjectToScene(rig, sphere.scene);
                    var fill = rig.AddComponent<Light>();
                    fill.type = LightType.Point;
                    fill.range = 3;
                    fill.color = Color.blue;
                    fill.intensity = 2;
                    fill.transform.position = new Vector3(.9f, .45f, -.9f);

                    // Measure repeatability on the default renderer separately from isolation.
                    using (var repeat = File.Create(Folder + "/repeat.bin"))
                    {
                        mat.SetFloat("_Sweep", 0);
                        mat.SetFloat("_Preset", 5);
                        mat.SetFloat("_Sky", 7);
                        mat.SetFloat("_SkyIndex", 0);
                        mat.SetFloat("_SkyWeight", 1);
                        mat.SetFloat("_DirectWeight", 0);
                        mat.SetVector("_Gain", Gains[3]);
                        Style(mat, 0);
                        key.enabled = fill.enabled = false;
                        for (int i = 0; i < 10; ++i)
                        {
                            camera.Render();
                            Read(target, pixels, repeat);
                        }
                    }
                    cameraData.SetRenderer(index);
                    using var scans = File.Create(Folder + "/scans.bin");
                    using var lambert = File.Create(Folder + "/lambert.bin");
                    using var views = File.Create(Folder + "/views.bin");
                    using var geometry = File.Create(Folder + "/geometry.bin");
                    mat.SetFloat("_Sky", 7);
                    foreach (int preset in new[] { 0, 1, 2, 3, 5 })
                    {
                        mat.SetFloat("_Preset", preset);
                        for (int edit = 0; edit < Styles; ++edit)
                        {
                            Style(mat, edit);
                            mat.SetVector("_Gain", Gains[3]);
                            mat.SetFloat("_Sweep", 1);
                            NeuralMaterialCheck.BlitSweep(mat, target);
                            Read(target, pixels, scans);
                            mat.SetFloat("_Sweep", 2);
                            // Sky 2 is pure SH. Sky 0 includes both SH and explicit sources.
                            foreach (int sky in new[] { 2, 0 })
                            {
                                mat.SetFloat("_SkyIndex", sky);
                                for (int part = 0; part < 3; ++part)
                                {
                                    mat.SetVector("_Gain", Gains[part]);
                                    NeuralMaterialCheck.BlitSweep(mat, target);
                                    Read(target, pixels, scans);
                                }
                                // Keep the old cosine convolution as a paired reference.
                                mat.SetFloat("_BodySH", 0);
                                mat.SetVector("_Gain", Gains[0]);
                                NeuralMaterialCheck.BlitSweep(mat, target);
                                Read(target, pixels, lambert);
                                mat.SetFloat("_BodySH", 1);
                            }
                        }
                    }
                    mat.SetFloat("_Sweep", 0);
                    mat.SetFloat("_SkyIndex", 0);
                    foreach (int preset in new[] { 5, 3 })
                    {
                        mat.SetFloat("_Preset", preset);
                        for (int lighting = 0; lighting < 4; ++lighting)
                        {
                            camera.orthographic = lighting != 3;
                            key.enabled = lighting == 0 || lighting == 3;
                            fill.enabled = lighting == 3;
                            mat.SetFloat("_Sky", lighting == 2 ? 0 : 7);
                            mat.SetFloat("_DirectWeight", key.enabled ? 1 : 0);
                            mat.SetFloat("_SkyWeight", lighting == 0 ? 0 : lighting == 3 ? .4f : 1);
                            for (int edit = 0; edit < Styles; ++edit)
                            {
                                Style(mat, edit);
                                foreach (var gain in Gains)
                                {
                                    mat.SetVector("_Gain", gain);
                                    camera.Render();
                                    Read(target, pixels, views);
                                }
                                if (preset == 5 && (lighting == 0 || lighting == 3))
                                    Geometry(camera, sphere, target, pixels, mat, geometry);
                            }
                        }
                    }
                }, 128);
                NeuralMaterialCheck.CheckShader(mat.shader);
                string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
                File.WriteAllText(Folder + "/device.txt", device);
                Debug.Log("L4.7 style complete on " + device);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mat);
            }
        }

        internal static void Style(Material m, int edit)
        {
            // State 8 repeats neutral. States 9 and 10 isolate the combined edits
            // of a single lobe for comparison against state 7 (all edits).
            bool all = edit == 7;
            bool body = all || edit == 9;
            bool peak = all || edit == 10;
            m.SetFloat("_FrontSharpness", body || edit == 1 ? .9f : 0);
            m.SetFloat("_BackSharpness", body || edit == 2 ? .85f : 0);
            m.SetVector("_BodyTilt", body || edit == 3 ? new Vector4(.45f, -.25f, 0, 0) : Vector4.zero);
            m.SetFloat("_PeakRotation", peak || edit == 4 ? 60 : 0);
            m.SetFloat("_PeakWidth", peak || edit == 5 ? 1.6f : 1);
            m.SetFloat("_SheenPower", all || edit == 6 ? 2.5f : 1);
        }

        static void Geometry(Camera camera, GameObject sphere, RenderTexture rt, Texture2D pixels,
            Material mat, Stream stream)
        {
            using var cmd = new CommandBuffer { name = "L4.7 geometry check" };
            var mesh = sphere.GetComponent<MeshFilter>().sharedMesh;
            foreach (string pass in new[] { "DepthOnly", "DepthNormals" })
            {
                cmd.Clear();
                cmd.SetRenderTarget(rt);
                cmd.ClearRenderTarget(true, true, Color.clear);
                cmd.SetViewProjectionMatrices(camera.worldToCameraMatrix,
                    GL.GetGPUProjectionMatrix(camera.projectionMatrix, true));
                cmd.DrawMesh(mesh, sphere.transform.localToWorldMatrix, mat, 0, mat.FindPass(pass));
                Graphics.ExecuteCommandBuffer(cmd);
                Read(rt, pixels, stream);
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
