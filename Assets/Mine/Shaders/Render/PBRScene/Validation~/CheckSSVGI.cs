using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mine.SSVGI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using View = Mine.SSVGI.SSVGIManager.DisplayMode;

// 在 SSVGI 的预览副本上测量线性 HDR。PNG 仅用于相同曝光下的显示对照。
public static class Script
{
    const string Demo = "Assets/Mine/Scripts/SSVGIManager/Demo/";
    const string Palette = "Assets/Mine/Shaders/Render/PBRScene/Demo/CottagePalette.mat";
    const int Width = 900, Height = 600;

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static void WritePreview(string path, Color[] pixels)
    {
        var image = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
        try
        {
            var display = new Color32[pixels.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                var c = pixels[i];
                Check(float.IsFinite(c.r) && float.IsFinite(c.g) && float.IsFinite(c.b), "Non-finite color");
                c.a = 1;
                display[i] = c.gamma;
            }
            image.SetPixels32(display);
            image.Apply();
            File.WriteAllBytes(path, image.EncodeToPNG());
        }
        finally { UnityEngine.Object.DestroyImmediate(image); }
    }

    public static object Main()
    {
        var shader = Shader.Find("Render/PBRScene");
        Check(shader && shader.isSupported && !ShaderUtil.ShaderHasError(shader), "PBRScene unavailable");
        var renderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(Demo + "SSVGI_Renderer.asset");
        var feature = renderer.rendererFeatures.OfType<SSGIFeature>().Single(f => f.isActive);
        var intensity = feature.settings.intensity;
        Check(feature.settings.switches.diffuseColorOutput == SSGIBranchControls.DiffuseColorOutput.Vertex &&
            intensity.diffuseGI > 0 && intensity.ao == 0 && intensity.specularGI == 0 &&
            feature.settings.debug == SSGIFeature.DebugMode.Off, "Expected Vertex diffuse alone");
        var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(Demo + "SSVGI_Pipeline.asset");
        var trim = AssetDatabase.LoadAllAssetsAtPath(Palette).OfType<Material>().Single(m => m.name == "Sandalwood trim");
        Check(trim.shader == shader && trim.IsKeywordEnabled("_BIPLANAR") &&
            trim.IsKeywordEnabled("_NORMALMAP") && trim.IsKeywordEnabled("_PARALLAXMAP"), "Missing mapped material");
        string folder = $"tmp/sessions/{DateTime.Now:yyyy-MM-dd}-pbrscene-{Guid.NewGuid():N}/output";
        Directory.CreateDirectory(folder);
        var oldPipe = QualitySettings.renderPipeline;
        var oldActive = RenderTexture.active;
        var materials = new Dictionary<Material, Material>();
        var preview = EditorSceneManager.OpenPreviewScene(Demo + "SSVGI.unity");
        RenderTexture target = null;
        Texture2D readback = null;
        try
        {
            target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            readback = new Texture2D(Width, Height, TextureFormat.RGBAFloat, false, true);
            QualitySettings.renderPipeline = pipeline;
            var roots = preview.GetRootGameObjects();
            var camera = roots.Select(o => o.GetComponent<Camera>()).Single(c => c);
            camera.scene = preview;
            camera.overrideSceneCullingMask = EditorSceneManager.GetSceneCullingMask(preview);
            camera.aspect = Width / (float)Height;
            camera.GetUniversalAdditionalCameraData().SetRenderer(0);
            var manager = roots.Select(o => o.GetComponent<SSVGIManager>()).Single(m => m);
            manager.StepSecondsOverride = 1f / 60;
            Check(manager.receivers.Length == 10 && manager.input == SSVGIManager.InputMode.DiffuseGI,
                "Expected all ten demo receivers and live diffuse input");
            foreach (var filter in manager.receivers)
            {
                var mesh = filter.GetComponent<MeshRenderer>();
                var source = mesh.sharedMaterial;
                if (!materials.TryGetValue(source, out var material))
                {
                    material = new Material(shader);
                    materials.Add(source, material);
                    material.SetColor("_BaseColor", source.GetColor("_BaseColor"));
                    material.SetColor("_EmissionColor", source.GetColor("_EmissionColor"));
                    material.SetFloat("_Metallic", source.GetFloat("_Metallic"));
                    material.SetFloat("_Roughness", 1f - source.GetFloat("_Smoothness"));
                }
                mesh.sharedMaterial = filter.name == "Fold" ? trim : material;
            }

            Check(target.Create(), "Cannot create HDR target");
            var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
            Check(RenderPipeline.SupportsRenderRequest(camera, request), "Unsupported camera request");
            Color[] Capture(View view, int frames, string name)
            {
                manager.display = view;
                for (int i = 0; i < frames; i++)
                    RenderPipeline.SubmitRenderRequest(camera, request);
                RenderTexture.active = target;
                readback.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
                RenderTexture.active = oldActive;
                var pixels = readback.GetPixels();
                WritePreview(Path.Combine(folder, name + ".png"), pixels);
                return pixels;
            }

            var baseline = Capture(View.BaseOnly, 2, "base");
            var composite = Capture(View.VertexGI, 40, "composite");
            var history = manager.ReadHistoryForValidation(camera);
            int observed = history.Count(h => h.count > 0);
            int cached = manager.receivers.Count(f => manager.ReadStaticForValidation(f).Any(p => p.w > 0));
            var gi = Capture(View.FragOutput, 1, "gi");
            int brighter = 0, covered = 0;
            // GI Only 是下一帧的未缩放信号。允许点历史更新和半精度量化造成小幅偏差。
            double gain = 0, residual = 0;
            float scale = manager.intensity * intensity.diffuseGI;
            for (int i = 0; i < baseline.Length; i++)
            {
                float delta = composite[i].grayscale - baseline[i].grayscale;
                if (delta > .001f) brighter++;
                if (gi[i].grayscale > .001f) covered++;
                gain += delta;
                residual += Math.Abs(delta - gi[i].grayscale * scale);
            }
            string result = $"receivers={manager.receivers.Length}, cached={cached}, observed={observed}/{history.Length}, " +
                $"brighter={brighter}/{baseline.Length}, meanGain={gain / baseline.Length:F5}, GI pixels={covered}, " +
                $"scale={scale:F2}, relativeError={residual / Math.Max(gain, 1e-6):P2}, {folder}";
            Check(observed > 0 && cached == manager.receivers.Length && brighter > baseline.Length / 10 &&
                covered > baseline.Length / 10 && gain > 0 && residual < .05 * gain &&
                !ShaderUtil.ShaderHasError(shader), result);
            return result;
        }
        finally
        {
            RenderTexture.active = oldActive;
            QualitySettings.renderPipeline = oldPipe;
            EditorSceneManager.ClosePreviewScene(preview);
            foreach (var material in materials.Values) UnityEngine.Object.DestroyImmediate(material);
            if (target) target.Release();
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(readback);
        }
    }
}
