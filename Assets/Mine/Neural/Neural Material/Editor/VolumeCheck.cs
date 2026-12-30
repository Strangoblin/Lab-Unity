using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Lab.Neural
{
    public static class VolumeCheck
    {
        const string Runtime = VolumeReference.Root + "/Runtime/";
        const string Cache = VolumeReference.Cache;

        [MenuItem("Tools/Neural Material/Check L2")]
        public static void Run()
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(Runtime + "VolumeL2.shader");
            if (!shader || !shader.isSupported) throw new InvalidOperationException("L2 shader unavailable");
            var sample = AssetDatabase.LoadAssetAtPath<Material>(Runtime + "VolumeL2.mat");
            if (!sample)
            {
                sample = new Material(shader);
                AssetDatabase.CreateAsset(sample, Runtime + "VolumeL2.mat");
            }
            if (sample.shader != shader) throw new InvalidOperationException("L2 shader mismatch");
            var material = new Material(sample);
            var previous = RenderTexture.active;
            try
            {
                material.SetFloat("_Radius", 1);
                material.DisableKeyword("_RAW_MESH");
                material.EnableKeyword("_L2_VALIDATION");
                CaptureQueries(material);
                material.DisableKeyword("_L2_VALIDATION");
                CaptureMeshes(material);
                NeuralMaterialCheck.CheckShader(shader);
                Debug.Log("L2 query and mesh readback complete");
            }
            finally
            {
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(material);
            }
        }

        static void SelectWidth(Material material, int width)
        {
            if (width == 16) material.EnableKeyword("_SMALL_ON");
            else material.DisableKeyword("_SMALL_ON");
            ShaderUtil.CompilePass(material, 0, true);
            NeuralMaterialCheck.CheckShader(material.shader);
        }

        static void CaptureQueries(Material mat)
        {
            const int size = 512;
            var raw = File.ReadAllBytes(Cache + "test.f32");
            int count = raw.Length/48;
            if (count*48 != raw.Length || count > size*size) throw new InvalidDataException("L2 query count");
            using var queries = new ComputeBuffer(count, 48);
            var values = new float[count*12];
            Buffer.BlockCopy(raw, 0, values, 0, raw.Length);
            queries.SetData(values);
            mat.SetBuffer("_Queries", queries);
            mat.SetInt("_Count", count);
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGBFloat,
                RenderTextureReadWrite.Linear);
            var pixels = new Texture2D(size, size, TextureFormat.RGBAFloat, false, true);
            try
            {
                using var file = File.Create(Cache + "inference.bin");
                foreach (int width in new[] { 16, 32 })
                {
                    SelectWidth(mat, width);
                    Graphics.Blit(Texture2D.whiteTexture, target, mat, 0);
                    RenderTexture.active = target;
                    pixels.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
                    file.Write(pixels.GetRawTextureData(), 0, count*16);
                }
            }
            finally
            {
                mat.SetBuffer("_Queries", (ComputeBuffer)null);
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.DestroyImmediate(pixels);
            }
        }

        static void CaptureMeshes(Material mat)
        {
            const int size = 192;
            using var poses = new BinaryReader(File.OpenRead(Cache + "poses.f32"));
            using var file = File.Create(Cache + "meshes.bin");
            NeuralMaterialCheck.WithSphere(mat, (camera, sphere, light, target, pixels) =>
            {
                camera.aspect = 1;
                while (poses.BaseStream.Position < poses.BaseStream.Length)
                {
                    Vector3 axes = new Vector3(poses.ReadSingle(), poses.ReadSingle(), poses.ReadSingle());
                    float angle = poses.ReadSingle()*Mathf.Deg2Rad;
                    Quaternion yaw = Quaternion.Euler(0, poses.ReadSingle(), 0);
                    Vector3 view = yaw*Vector3.forward;
                    Vector3 sun = Mathf.Cos(angle)*view + Mathf.Sin(angle)*(yaw*new Vector3(-0.8f, 0.6f, 0));
                    camera.transform.SetPositionAndRotation(view*3, Quaternion.LookRotation(-view));
                    camera.orthographicSize = 0.535f*Mathf.Max(axes.x, axes.y, axes.z);
                    sphere.transform.localScale = axes;
                    light.transform.rotation = Quaternion.LookRotation(-sun);
                    for (int raw = 0; raw <= 1; raw++)
                    foreach (int width in new[] { 16, 32 })
                    {
                        if (raw == 1) mat.EnableKeyword("_RAW_MESH");
                        else mat.DisableKeyword("_RAW_MESH");
                        SelectWidth(mat, width);
                        camera.Render();
                        RenderTexture.active = target;
                        pixels.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
                        var data = pixels.GetRawTextureData();
                        file.Write(data, 0, data.Length);
                    }
                }
            }, size);
        }
    }
}
