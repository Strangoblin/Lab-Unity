using System;
using System.Linq;
using Mine.SSVGI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Output = SSGIBranchControls.DiffuseColorOutput;
using View = Mine.SSVGI.SSVGIManager.DisplayMode;

public static class Script
{
    const string Demo = "Assets/Mine/Scripts/SSVGIManager/Demo/";
    const int Width = 1080, Height = 720;

    static void Check(bool passed, string label)
    {
        if (!passed) throw new InvalidOperationException(label);
    }

    public static object Main()
    {
        var renderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(Demo + "SSVGI_Renderer.asset");
        var feature = renderer.rendererFeatures.Single(f => f.isActive) as SSGIFeature;
        Check(feature && feature.settings.switches.diffuseColorOutput == Output.Vertex, "Expected SSGI Vertex");
        var settings = feature.settings;
        var switches = settings.switches;
        var intensity = settings.intensity;
        var temporal = settings.temporal;
        var oldPipe = QualitySettings.renderPipeline;
        var active = RenderTexture.active;
        var preview = EditorSceneManager.OpenPreviewScene(Demo + "SSVGI.unity");
        var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        var pixel = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
        try
        {
            QualitySettings.renderPipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(Demo + "SSVGI_Pipeline.asset");
            var roots = preview.GetRootGameObjects();
            var camera = roots.Select(o => o.GetComponent<Camera>()).Single(c => c);
            camera.scene = preview;
            camera.overrideSceneCullingMask = EditorSceneManager.GetSceneCullingMask(preview);
            camera.aspect = Width / (float)Height;
            camera.GetUniversalAdditionalCameraData().SetRenderer(0);
            var manager = roots.Select(o => o.GetComponent<SSVGIManager>()).Single(m => m);
            manager.StepSecondsOverride = 1f / 60;
            manager.giMode = SSVGIManager.GIMode.Static;
            manager.vertexUpdateRate = SSVGIManager.VertexUpdateRate.Every4Frames;
            manager.lodMode = SSVGIManager.PointLodMode.Stage;
            manager.lodOverride = 0;
            manager.display = View.VertexGI;
            manager.input = SSVGIManager.InputMode.DiffuseGI;
            manager.intensity = 1f;
            manager.staticWeight = 1f;
            manager.updateStaticGI = true;
            var wave = manager.receivers.Single(f => f.name == "Wave");
            manager.receivers = new[] { wave };
            settings.switches = new SSGIBranchControls {
                vertexGatherShader = switches.vertexGatherShader, vertexReceiverShader = switches.vertexReceiverShader
            };
            settings.intensity = new SSGIIntensityControls { ao = 0, diffuseGI = 1, specularGI = 0 };
            settings.temporal = new SSGITemporalControls { diffuseGI = 0 };
            target.Create();
            var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
            Check(RenderPipeline.SupportsRenderRequest(camera, request), "No camera request");

            void Render(Output mode, int frames = 1)
            {
                settings.switches.diffuseColorOutput = mode;
                for (int i = 0; i < frames; i++) RenderPipeline.SubmitRenderRequest(camera, request);
            }
            float Luma(int x)
            {
                RenderTexture.active = target;
                pixel.ReadPixels(new Rect(x, Height - 1 - 316, 1, 1), 0, 0, false);
                RenderTexture.active = active;
                float y = pixel.GetPixel(0, 0).grayscale;
                Check(float.IsFinite(y), "Invalid radiance");
                return y;
            }
            uint Count() => manager.ReadHistoryForValidation(camera).Max(h => h.count);
            manager.display = View.BaseOnly;
            Render(Output.Vertex);
            float scene = Luma(730), outside = Luma(360);
            manager.display = View.VertexGI;
            Render(Output.Vertex, 11);
            Check(Count() == 8, "Gather ran on a skipped frame");
            Render(Output.Vertex);
            Check(Count() == 9, "Missing observation at frame 12");
            Render(Output.Vertex, 36);
            Check(manager.ReadStaticForValidation(wave).Any(p => p.w >= 1), "No static contribution");
            manager.updateStaticGI = false;
            float vertex = Luma(730);
            Check(vertex > scene + .01f && Luma(360) == outside, "Vertex coverage");
            settings.intensity.diffuseGI = 2;
            Render(Output.Vertex);
            Check(Mathf.Abs(Luma(730) - scene - 2 * (vertex - scene)) < .002f, "Diffuse scale");
            settings.intensity.diffuseGI = 1;
            Render(Output.Hybrid, 12);
            float hybrid = Luma(730), fallback = Luma(360);
            Check(Mathf.Abs(vertex - hybrid) < .002f && fallback > outside + .001f,
                $"Hybrid coverage {vertex}/{hybrid} outside {outside}/{fallback}");
            uint observations = Count();
            Render(Output.Screen, 4);
            Check(Count() == observations && Luma(730) > scene, "Screen used vertex history");
            Render(Output.Vertex);
            Check(Count() > observations, "Vertex did not resume");
            settings.intensity.ao = settings.intensity.specularGI = 1;
            settings.temporal.diffuseGI = .85f;
            Render(Output.Hybrid, 12);
            Check(Luma(730) > scene && Count() > observations + 1, "AO / Specular / Hybrid");
            settings.intensity.ao = settings.intensity.specularGI = 0;
            manager.display = View.ScreenCurrent;
            Render(Output.Vertex);
            Check(Luma(730) > scene, "Screen Current preview");
            manager.display = View.ScreenTemporal;
            Render(Output.Vertex, 8);
            Check(Luma(730) > scene, "Screen Temporal preview");
            manager.display = View.VertexGI;
            manager.receivers = Array.Empty<MeshFilter>();
            Render(Output.Vertex);
            Check(Luma(730) == scene && manager.ActiveVertexCount == 0, "Empty Vertex");
            Render(Output.Hybrid, 8);
            Check(Luma(730) > scene, "Empty Hybrid");
            manager.receivers = new[] { wave };
            manager.staticBake = false;
            manager.pointLayouts = Array.Empty<VGIPointLayout>();
            Render(Output.Vertex, 8);
            Check(Count() == 8 && manager.ActiveVertexCount == wave.sharedMesh.vertexCount, "Legacy vertices");
            return $"Vertex {vertex:F5}, Hybrid {hybrid:F5}, outside {outside:F5} -> {fallback:F5}. " +
                "Coverage, scale, cadence, mode switches, AO, specular, previews, empty receivers and legacy geometry passed.";
        }
        finally
        {
            settings.switches = switches;
            settings.intensity = intensity;
            settings.temporal = temporal;
            RenderTexture.active = active;
            QualitySettings.renderPipeline = oldPipe;
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(pixel);
            EditorSceneManager.ClosePreviewScene(preview);
        }
    }
}
