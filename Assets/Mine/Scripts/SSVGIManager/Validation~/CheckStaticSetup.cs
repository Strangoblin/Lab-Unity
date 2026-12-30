using System;
using System.Linq;
using Mine.SSVGI;
using Mine.SSVGI.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public static class Script
{
    const string Demo = "Assets/Mine/Scripts/SSVGIManager/Demo/";
    const int W = 1080, H = 720;

    static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    public static object Main()
    {
        var preview = EditorSceneManager.OpenPreviewScene(Demo + "SSVGI.unity");
        var oldPipe = QualitySettings.renderPipeline;
        var target = new RenderTexture(W, H, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        var active = RenderTexture.active;
        var pixels = new Texture2D(W, H, TextureFormat.RGBAHalf, false, true);
        Mesh source = null;
        VGIPointLayout generated = null;
        try
        {
            QualitySettings.renderPipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(Demo + "SSVGI_Pipeline.asset");
            var objects = preview.GetRootGameObjects();
            var camera = objects.Select(o => o.GetComponent<Camera>()).Single(c => c);
            var manager = objects.Select(o => o.GetComponent<SSVGIManager>()).Single(m => m);
            camera.scene = preview;
            camera.overrideSceneCullingMask = EditorSceneManager.GetSceneCullingMask(preview);
            camera.aspect = W / (float)H;
            camera.GetUniversalAdditionalCameraData().SetRenderer(0);
            manager.giMode = SSVGIManager.GIMode.Static;
            manager.StepSecondsOverride = 1f / 60f;
            manager.vertexUpdateRate = SSVGIManager.VertexUpdateRate.EveryFrame;
            manager.input = SSVGIManager.InputMode.DiffuseGI;
            manager.display = SSVGIManager.DisplayMode.FragOutput;
            manager.enablePointLod = true;
            manager.lodMode = SSVGIManager.PointLodMode.Progressive;
            target.Create();
            var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
            Check(RenderPipeline.SupportsRenderRequest(camera, request), "No camera request");

            void Render(int frames)
            {
                for (int i = 0; i < frames; i++)
                    RenderPipeline.SubmitRenderRequest(camera, request);
            }

            byte[] Capture()
            {
                manager.ResetHistory();
                Render(8);
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, W, H), 0, 0, false);
                RenderTexture.active = active;
                return pixels.GetRawTextureData();
            }

            var original = manager.receivers.ToArray();
            var reference = Capture();
            int slots = manager.ActiveVertexCount;
            Check(slots > 0, "No reference points");
            manager.receivers = Array.Empty<MeshFilter>();
            manager.pointLayouts = Array.Empty<VGIPointLayout>();
            foreach (var filter in original)
                GameObjectUtility.SetStaticEditorFlags(filter.gameObject, StaticEditorFlags.ContributeGI);
            var summary = StaticReceiverBake.Apply(manager);
            Check(manager.staticBake && manager.receivers.Length == 10 && manager.pointLayouts.Length == 8, summary);
            Check(reference.SequenceEqual(Capture()), "Auto bindings changed GI pixels");

            var wave = original.Single(f => f.name == "Wave");
            int waveCount = manager.pointLayouts.Single(l => l.mesh == wave.sharedMesh).positions.Length;
            wave.gameObject.isStatic = false;
            Render(1);
            Check(manager.ActiveVertexCount == slots - waveCount, "Dynamic receiver still active");
            StaticReceiverBake.Apply(manager);
            Check(!manager.receivers.Contains(wave) && manager.pointLayouts.Length == 7, "Stale receiver");

            // A normal mesh without query UVs must keep its original attributes and material.
            var plane = original.Single(f => f.name == "Plane A");
            source = UnityEngine.Object.Instantiate(plane.sharedMesh);
            source.uv4 = null;
            var material = plane.GetComponent<MeshRenderer>().sharedMaterial;
            plane.sharedMesh = source;
            var renderer = plane.GetComponent<MeshRenderer>();
            source.bounds = new Bounds();
            source.RecalculateBounds(MeshUpdateFlags.DontNotifyMeshUsers);
            Check(source.bounds.extents.sqrMagnitude > 0 && renderer.localBounds.extents.sqrMagnitude == 0,
                "Expected a stale renderer binding on the isolated mesh");
            Check(StaticReceiverBake.RefreshReceiverBindings(manager) == 1 &&
                renderer.localBounds.Equals(source.bounds) && plane.sharedMesh == source, "Renderer bounds recovery");
            Check(StaticReceiverBake.RefreshReceiverBindings(manager) == 0, "Healthy receiver unnecessarily rebound");
            var custom = new Bounds(Vector3.up, Vector3.one * 3f);
            renderer.localBounds = custom;
            Check(StaticReceiverBake.RefreshReceiverBindings(manager) == 0 && renderer.localBounds.Equals(custom),
                "Custom culling bounds changed");
            renderer.ResetLocalBounds();
            generated = StaticReceiverBake.Build(source);
            Check(generated.sourceMesh == source && generated.mesh != source &&
                generated.HasLod && generated.progressiveTable.Length > 0, "Proxy layout");
            manager.receivers = new[] { plane };
            manager.pointLayouts = new[] { generated };
            manager.RefreshGeometry();
            Capture();
            Check(manager.ActiveVertexCount == generated.positions.Length &&
                manager.ReadHistoryForValidation(camera).Any(h => h.count > 0), "Proxy history");
            Check(pixels.GetPixels().Any(c => c.grayscale > .001f), "Proxy draw");
            Check(plane.sharedMesh == source && !source.HasVertexAttribute(VertexAttribute.TexCoord3) &&
                plane.GetComponent<MeshRenderer>().sharedMaterial == material, "Original mesh changed");
            return summary + " 8-frame GI identical, bounds repaired, dynamic excluded, proxy rendered " + generated.positions.Length + " points.";
        }
        finally
        {
            RenderTexture.active = active;
            QualitySettings.renderPipeline = oldPipe;
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(pixels);
            EditorSceneManager.ClosePreviewScene(preview);
            if (generated)
            {
                UnityEngine.Object.DestroyImmediate(generated.mesh);
                UnityEngine.Object.DestroyImmediate(generated);
            }
            if (source) UnityEngine.Object.DestroyImmediate(source);
        }
    }
}
