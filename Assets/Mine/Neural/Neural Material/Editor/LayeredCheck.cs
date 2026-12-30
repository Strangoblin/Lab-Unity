using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Lab.Neural
{
    public static class LayeredCheck
    {
        const string Root = NeuralMaterialCheck.Root;
        const string Runtime = Root + "/Runtime/";

        [MenuItem("Tools/Neural Material/Bake L1 transport LUT")]
        public static void Bake()
        {
            const string path = Runtime + "LayerFlux.asset";
            var raw = File.ReadAllBytes(Root + "/Offline~/results/L1/transport.rgba16");
            if (raw.Length != 768) throw new InvalidDataException("Expected 8x12 RGBAHalf");
            var atlas = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            bool create = !atlas;
            if (create) atlas = new Texture2D(8, 12, TextureFormat.RGBAHalf, false, true);
            else if (atlas.width != 8 || atlas.height != 12)
                atlas.Reinitialize(8, 12, TextureFormat.RGBAHalf, false);
            atlas.name = "LayerFlux";
            atlas.filterMode = FilterMode.Bilinear;
            atlas.wrapMode = TextureWrapMode.Clamp;
            atlas.LoadRawTextureData(raw);
            atlas.Apply(false, false);
            if (create) AssetDatabase.CreateAsset(atlas, path);
            EditorUtility.SetDirty(atlas);
            AssetDatabase.SaveAssetIfDirty(atlas);

            const string materialPath = Runtime + "ThinLayerL1.mat";
            if (!AssetDatabase.LoadAssetAtPath<Material>(materialPath))
            {
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(Runtime + "LayeredSheet.shader");
                var sample = new Material(shader);
                sample.SetTexture("_Transport", atlas);
                NeuralMaterialCheck.SelectMode(sample, 1);
                AssetDatabase.CreateAsset(sample, materialPath);
            }
        }

        public static void BakeAndCheck()
        {
            Bake();
            NeuralMaterialCheck.Regression();
        }

        // ════════════════════════════════════════════════════════════
        //  Interleaved camera requests, synchronized by reading the center pixel.
        // ════════════════════════════════════════════════════════════
        internal static void Measure(Camera camera, Material material, string folder)
        {
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(1920, 1080, 24, RenderTextureFormat.ARGBHalf,
                RenderTextureReadWrite.Linear);
            var sample = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            var rows = new StringBuilder("round,block,mode,index,submit_ms,wall_ms,center_green\n");
            try
            {
                camera.orthographicSize = 0.665f;
                camera.aspect = 1920f / 1080f;
                var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
                if (!RenderPipeline.SupportsRenderRequest(camera, request))
                    throw new InvalidOperationException("Single camera requests unavailable");
                int[,] order = { { 0, 1, 2 }, { 2, 0, 1 }, { 1, 2, 0 },
                                 { 0, 2, 1 }, { 1, 0, 2 }, { 2, 1, 0 } };
                var clock = new Stopwatch();
                // Prime the full-size camera and all variants before the six measured rounds.
                for (int round = -1; round < order.GetLength(0); round++)
                for (int block = 0; block < 3; block++)
                {
                    int mode = round < 0 ? block : order[round, block];
                    NeuralMaterialCheck.SelectMode(material, mode);
                    for (int i = -8; i < 12; i++)
                    {
                        clock.Restart();
                        RenderPipeline.SubmitRenderRequest(camera, request);
                        double submit = clock.Elapsed.TotalMilliseconds;
                        RenderTexture.active = target;
                        sample.ReadPixels(new Rect(960, 540, 1, 1), 0, 0, false);
                        clock.Stop();
                        double wall = clock.Elapsed.TotalMilliseconds;
                        float green = sample.GetPixel(0, 0).g;
                        if (!(green > 0 && green < 1)) throw new InvalidDataException("Invalid center pixel");
                        if (round >= 0 && i >= 0) rows.AppendLine(FormattableString.Invariant(
                            $"{round},{block},{mode},{i},{submit:F6},{wall:F6},{green:F8}"));
                    }
                }
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.DestroyImmediate(sample);
            }
            if (RenderTexture.active != previous) throw new InvalidOperationException("Active RT changed");
            File.WriteAllText(Path.Combine(folder, "timing.csv"), rows.ToString());
            var urp = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
            File.WriteAllText(Path.Combine(folder, "pipeline.txt"), FormattableString.Invariant(
                $"{urp.name} / {camera.GetUniversalAdditionalCameraData().scriptableRenderer.GetType().Name} / scale {urp.renderScale}"));
        }
    }
}
