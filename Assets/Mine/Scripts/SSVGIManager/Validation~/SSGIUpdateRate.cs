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

    public static object Main() => Run("EmberfallCottage.unity");
    public static object Blocks() => Run("BlockLab.unity");

    static object Run(string sceneName)
    {
        var originalPipeline = QualitySettings.renderPipeline;
        var scene = EditorSceneManager.OpenPreviewScene(Demo + sceneName);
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
            foreach (var mode in new[] { Output.Screen, Output.Vertex, Output.Hybrid })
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
                int interval = rate == Rate.Auto ? (mode == Output.Screen ? 1 : 4) : (int)rate;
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
                    if (mode == Output.Screen)
                        continue;
                    var history = manager.ReadHistoryForValidation(camera);
                    if (history.Length != manager.receivers.Sum(f => f.sharedMesh.vertexCount) ||
                        !history.Any(h => h.count == traces) || (!update && !previous.SequenceEqual(history)))
                        throw new InvalidOperationException($"{rate} frame {frame} vertex history mismatch");
                    previous = history;
                }
                report.AppendLine($"{mode} {rate} {traces}/16 diffuse traces");
            }
            report.AppendLine(CheckVertexComposite(feature, manager, camera, request));
            CheckInputs(feature, manager, camera, request);
            report.AppendLine("Mesh VGI motion requests, skipped frames and composite inputs passed");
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

    static string CheckVertexComposite(SSGIFeature feature, SSVGIManager manager, Camera camera,
        UniversalRenderPipeline.SingleCameraRequest request)
    {
        var settings = feature.settings;
        settings.intensity.ao = settings.intensity.specularGI = 0;
        settings.temporal.diffuseGI = 0;
        settings.performance.diffuseUpdateRate = Rate.EveryFrame;
        var old = RenderTexture.active;
        var target = request.destination;
        var image = new Texture2D(target.width, target.height, TextureFormat.RGBAFloat, false, true);
        try
        {
            var baseline = Capture(Output.Vertex, false);
            var screen = Capture(Output.Screen);
            var vertex = Capture(Output.Vertex);
            var hybrid = Capture(Output.Hybrid);
            // In a fully bound scene there may be no fallback pixels at all.
            // Omit the floor in the preview only to exercise a known fallback region.
            var receivers = manager.receivers;
            var partial = receivers.Where(f => f.name != "Floor").ToArray();
            manager.receivers = partial;
            var partialVertex = partial.Length == receivers.Length ? vertex : Capture(Output.Vertex);
            var partialHybrid = partial.Length == receivers.Length ? hybrid : Capture(Output.Hybrid);
            manager.receivers = receivers;
            int lit = 0, fallback = 0;
            for (int i = 0; i < vertex.Length; i++)
            {
                if (Delta(vertex[i], screen[i]) >= .005f && Delta(vertex[i], baseline[i]) > .005f && Delta(hybrid[i], vertex[i]) < .001f)
                    lit++;
                if (Delta(partialVertex[i], screen[i]) >= .005f && Delta(partialVertex[i], baseline[i]) < .001f &&
                    Delta(partialHybrid[i], screen[i]) < .001f)
                    fallback++;
            }
            if (lit < 500 || fallback < 500)
                throw new Exception($"Unexpected Hybrid output: lit {lit}, fallback {fallback}");
            return $"Hybrid matched Vertex on {lit} lit pixels and Screen on {fallback} fallback pixels ({receivers.Length - partial.Length} deliberately omitted)";
        }
        finally
        {
            RenderTexture.active = old;
            Object.DestroyImmediate(image);
        }

        Color[] Capture(Output mode, bool enabled = true)
        {
            settings.intensity.diffuseGI = enabled ? 1 : 0;
            settings.switches.diffuseColorOutput = mode;
            manager.ResetHistory();
            feature.Create();
            for (int i = 0; i < 12; i++)
                RenderPipeline.SubmitRenderRequest(camera, request);
            RenderTexture.active = target;
            image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0, false);
            RenderTexture.active = old;
            return image.GetPixels();
        }

        float Delta(Color a, Color b)
        {
            var d = a - b;
            return Mathf.Max(Mathf.Abs(d.r), Mathf.Abs(d.g), Mathf.Abs(d.b));
        }
    }

    static void CheckInputs(SSGIFeature feature, SSVGIManager manager, Camera camera,
        UniversalRenderPipeline.SingleCameraRequest request)
    {
        var settings = feature.settings;
        if ((Output)1 != Output.Hybrid || (Output)0 != Output.Screen)
            throw new InvalidOperationException("Existing renderer asset changed output");
        settings.intensity.ao = settings.intensity.specularGI = 0;
        settings.temporal.ao = settings.temporal.specularGI = 0;
        settings.temporal.diffuseGI = 0.9f;
        settings.performance.diffuseUpdateRate = Rate.Every4Frames;
        manager.ResetHistory();
        feature.Create();
        var pass = (ScriptableRenderPass)Field(feature, "_pass");
        var composite = (Material)Field(pass, "_compositeMaterial");
        var trace = (Material)Field(pass, "_diffuseMaterial");

        void Check(Output mode, bool motion, bool screen, bool vertex, bool? traced = null)
        {
            settings.switches.diffuseColorOutput = mode;
            composite.SetVector("_SSGIModuleFlags", Vector4.zero);
            trace.SetInt("_DiffuseGIFrameIndex", -99);
            RenderPipeline.SubmitRenderRequest(camera, request);
            var flags = composite.GetVector("_SSGIModuleFlags");
            if (pass.input.HasFlag(ScriptableRenderPassInput.Motion) != motion ||
                (flags.y > 0) != screen || (flags.w > 0) != vertex ||
                (traced.HasValue && (trace.GetInt("_DiffuseGIFrameIndex") >= 0) != traced.Value))
                throw new InvalidOperationException($"{mode} expected motion={motion}, screen={screen}, vertex={vertex}, trace={traced}, got {pass.input}, {flags}");
        }

        for (int i = 0; i < 12; i++)
            Check(Output.Vertex, false, false, true, i < 8 || i == 11);
        settings.temporal.ao = settings.temporal.specularGI = 0.85f;
        Check(Output.Vertex, false, false, true);
        settings.intensity.ao = 1;
        Check(Output.Vertex, true, false, true);
        settings.intensity.ao = 0;
        settings.intensity.specularGI = 1;
        Check(Output.Vertex, true, false, true);
        settings.temporal.specularGI = 0;
        Check(Output.Vertex, false, false, true);
        settings.intensity.specularGI = 0;
        settings.performance.diffuseUpdateRate = Rate.EveryFrame;
        Check(Output.Screen, true, true, false);
        Check(Output.Hybrid, true, true, true);
        settings.temporal.diffuseGI = 0;
        Check(Output.Screen, false, true, false);
        Check(Output.Hybrid, false, true, true);
        settings.performance.diffuseUpdateRate = Rate.Every2Frames;
        Check(Output.Screen, true, true, false);
        Check(Output.Hybrid, true, true, true);
        settings.performance.diffuseUpdateRate = Rate.Auto;
        Check(Output.Screen, false, true, false);
        Check(Output.Hybrid, true, true, true);
        manager.vertexUpdateRate = SSVGIManager.VertexUpdateRate.EveryFrame;
        Check(Output.Hybrid, false, true, true);
        manager.vertexUpdateRate = SSVGIManager.VertexUpdateRate.Every4Frames;
        manager.receivers = Array.Empty<MeshFilter>();
        Check(Output.Hybrid, false, true, false);
        Check(Output.Vertex, false, false, false, false);
        manager.enabled = false;
        settings.temporal.diffuseGI = 0.9f;
        Check(Output.Hybrid, true, true, false);
        Check(Output.Vertex, false, false, false, false);
    }

    static object Field(object instance, string name) => instance.GetType()
        .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(instance);
}
