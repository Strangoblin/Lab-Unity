// Run via unityctl in Edit Mode. The preview, pipeline, renderer and feature are temporary.
using System;
using System.Linq;
using System.Reflection;
using Mine.SSVGI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;
using Output = SSGIBranchControls.DiffuseColorOutput;
using Rate = SSGIPerformanceControls.UpdateRate;

public static class Script
{
    const string Demo = "Assets/Mine/Scripts/SSVGIManager/Demo/";

    public static object Main()
    {
        var originalPipeline = QualitySettings.renderPipeline;
        var scene = EditorSceneManager.OpenPreviewScene(Demo + "EmberfallCottage.unity");
        SSGIFeature feature = null;
        UniversalRendererData renderer = null;
        UniversalRenderPipelineAsset pipeline = null;
        RenderTexture target = null;
        try
        {
            var pc = AssetDatabase.LoadAssetAtPath<UniversalRendererData>("Assets/Settings/PC_Renderer.asset");
            feature = Object.Instantiate(pc.rendererFeatures.OfType<SSGIFeature>().Single());
            feature.SetActive(true);
            renderer = Object.Instantiate(pc);
            renderer.rendererFeatures.Clear();
            renderer.rendererFeatures.Add(feature);
            renderer.SetDirty();
            pipeline = Object.Instantiate(AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(
                Demo + "SSVGI_Pipeline.asset"));
            using (var serialized = new SerializedObject(pipeline))
            {
                var list = serialized.FindProperty("m_RendererDataList");
                list.arraySize = 1;
                list.GetArrayElementAtIndex(0).objectReferenceValue = renderer;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            QualitySettings.renderPipeline = pipeline;
            var roots = scene.GetRootGameObjects();
            var manager = roots.Select(o => o.GetComponent<SSVGIManager>()).Single(m => m);
            var camera = roots.Select(o => o.GetComponent<Camera>()).Single(c => c);
            camera.scene = scene;
            camera.overrideSceneCullingMask = EditorSceneManager.GetSceneCullingMask(scene);
            camera.GetUniversalAdditionalCameraData().SetRenderer(0);
            camera.aspect = 1.5f;
            manager.StepSecondsOverride = 1f / 60f;
            manager.vertexUpdateRate = SSVGIManager.VertexUpdateRate.Every4Frames;
            target = new RenderTexture(480, 320, 24, RenderTextureFormat.ARGBHalf);
            target.Create();
            var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
            if (!RenderPipeline.SupportsRenderRequest(camera, request))
                throw new InvalidOperationException("SingleCameraRequest unsupported");
            var settings = feature.settings;
            settings.intensity.ao = settings.intensity.diffuseGI = settings.intensity.specularGI = 1;
            settings.debug = SSGIFeature.DebugMode.Off;
            // Let URP create the renderer before grabbing its materials.
            RenderPipeline.SubmitRenderRequest(camera, request);
            var report = new System.Text.StringBuilder();
            foreach (var mode in new[] { Output.Screen, Output.Vertex })
            foreach (var rate in new[] { Rate.Auto, Rate.EveryFrame, Rate.Every2Frames, Rate.Every4Frames })
            {
                settings.switches.diffuseColorOutput = mode;
                settings.performance.diffuseUpdateRate = rate;
                settings.temporal.diffuseGI = rate == Rate.Every2Frames ? 0f : 0.9f;
                manager.ResetHistory();
                feature.Create();
                var pass = Field(feature, "_pass");
                var diffuse = (Material)Field(pass, "_diffuseMaterial");
                var ao = (Material)Field(pass, "_aoMaterial");
                var specular = (Material)Field(Field(pass, "_specularPass"), "_material");
                int interval = rate == Rate.Auto ? (mode == Output.Vertex ? 4 : 1) : (int)rate;
                int traces = 0;
                var previous = Array.Empty<SSVGIManager.VertexHistory>();
                for (int frame = 1; frame <= 16; frame++)
                {
                    // Each executed pass must overwrite its sentinel, even on editor requests
                    // that share Time.frameCount. A scheduled skip must leave Diffuse untouched.
                    diffuse.SetInt("_DiffuseGIFrameIndex", -99);
                    ao.SetInt("_AOFrameIndex", -99);
                    specular.SetFloat("_FrameIndex", -99);
                    RenderPipeline.SubmitRenderRequest(camera, request);
                    bool update = frame <= 8 || (frame - 8) % interval == 0;
                    int actual = diffuse.GetInt("_DiffuseGIFrameIndex");
                    if (actual != (update ? traces : -99) || ao.GetInt("_AOFrameIndex") != frame - 1 ||
                        specular.GetFloat("_FrameIndex") != frame - 1)
                        throw new InvalidOperationException($"{mode} {rate} frame {frame} unexpected trace sequence");
                    if (update)
                        traces++;
                    if (mode != Output.Vertex)
                        continue;
                    var history = manager.ReadHistoryForValidation(camera);
                    if (!history.Any(h => h.count == traces) || (!update && !previous.SequenceEqual(history)))
                        throw new InvalidOperationException($"{rate} frame {frame} vertex history mismatch");
                    previous = history;
                }
                report.AppendLine($"{mode} {rate} {traces}/16 diffuse traces");
            }
            return report.ToString();
        }
        finally
        {
            QualitySettings.renderPipeline = originalPipeline;
            EditorSceneManager.ClosePreviewScene(scene);
            if (target) target.Release();
            Object.DestroyImmediate(target);
            Object.DestroyImmediate(pipeline);
            Object.DestroyImmediate(renderer);
            Object.DestroyImmediate(feature);
        }
    }

    static object Field(object instance, string name) => instance.GetType()
        .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(instance);
}
