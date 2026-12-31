using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Lab.Neural
{
    /// <summary>Isolated linear readbacks for the compact slab model.</summary>
    public static class SingleSlabCheck
    {
        const string Root = NeuralMaterialCheck.Root;
        const string Folder = Root + "/Offline~/results/L3/gpu";
        static readonly Vector4[] Media = {
            new(.94f, .65f, .22f, .85f), new(.42f, .93f, .68f, 1.9f),
            new(.965f, .95f, .91f, 3.2f), new(.21f, .58f, .92f, .28f)
        };

        [MenuItem("Tools/Neural Material/Check L3")]
        public static void Run()
        {
            var source = AssetDatabase.LoadAssetAtPath<Material>(Root + "/Runtime/SingleSlab.mat");
            if (!source || !source.shader.isSupported) throw new InvalidOperationException("L3 unavailable");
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
                NeuralMaterialCheck.WithSphere(mat, (camera, sphere, light, target, pixels) =>
                {
                    if (!sphere.GetComponent<MeshFilter>().sharedMesh.HasVertexAttribute(
                        UnityEngine.Rendering.VertexAttribute.Normal)) throw new InvalidOperationException("Missing normals");
                    using var sweep = File.Create(Folder + "/sweep.bin");
                    using var views = File.Create(Folder + "/views.bin");
                    camera.farClipPlane = 5;
                    mat.SetFloat("_SpecularWeight", 0);
                    foreach (var medium in Media)
                    {
                        mat.SetVector("_AlbedoRGB", medium);
                        mat.SetFloat("_OpticalDepth", medium.w);
                        for (int mode = 0; mode < 3; ++mode)
                        {
                            mat.SetFloat("_ToonSharpnessFront", mode == 1 ? .8f : 0);
                            mat.SetFloat("_ToonSharpnessBack", mode == 2 ? .8f : 0);
                            mat.SetFloat("_Sweep", 1);
                            Graphics.Blit(Texture2D.whiteTexture, target, mat, 0);
                            Read(target, pixels, sweep);
                            mat.SetFloat("_Sweep", 0);
                            for (int projection = 0; projection < 2; ++projection)
                            {
                                camera.orthographic = projection == 0;
                                camera.fieldOfView = 32;
                                camera.Render();
                                Read(target, pixels, views);
                            }
                        }
                    }
                    CheckVisibility(camera, sphere, mat, target, pixels);
                }, 128);
                NeuralMaterialCheck.CheckShader(mat.shader);
                string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
                File.WriteAllText(Folder + "/device.txt", device);
                Debug.Log("SingleSlab L3 complete on " + device);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mat);
            }
        }

        // Orthographic translation and depth ordering of two opaque slabs.
        static void CheckVisibility(Camera camera, GameObject sphere, Material mat,
            RenderTexture target, Texture2D pixels)
        {
            using var stream = File.Create(Folder + "/visibility.bin");
            camera.orthographic = true;
            mat.SetFloat("_ToonSharpnessBack", 0);
            mat.SetVector("_AlbedoRGB", Media[1]);
            mat.SetFloat("_OpticalDepth", Media[1].w);
            void Capture()
            {
                camera.Render();
                Read(target, pixels, stream);
            }
            Capture();
            camera.transform.position = new Vector3(0, 0, -4);
            Capture();
            camera.transform.position = new Vector3(0, 0, -2);
            var dark = new Material(mat);
            try
            {
                dark.SetVector("_AlbedoRGB", Vector4.zero);
                var occluder = (GameObject)UnityEngine.Object.Instantiate(sphere, sphere.scene);
                occluder.GetComponent<Renderer>().sharedMaterial = dark;
                occluder.transform.localScale = Vector3.one * .45f;
                occluder.transform.position = Vector3.forward;
                Capture();
                occluder.transform.position = Vector3.back;
                Capture();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(dark);
            }
        }

        static void Read(RenderTexture rt, Texture2D pixels, Stream stream)
        {
            RenderTexture.active = rt;
            pixels.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
            var bytes = pixels.GetRawTextureData();
            stream.Write(bytes, 0, bytes.Length);
        }
    }
}
