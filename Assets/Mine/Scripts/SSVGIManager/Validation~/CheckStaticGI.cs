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

            float WaveLuma()
            {
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(730, H - 1 - 316, 1, 1), 0, 0, false);
                RenderTexture.active = active;
                return pixels.GetPixel(0, 0).grayscale;
            }

            var wave = manager.receivers.Single(f => f.name == "Wave");
            var left = manager.receivers.Single(f => f.name == "Left");
            var right = manager.receivers.Single(f => f.name == "Right");
            Check(left.sharedMesh == right.sharedMesh, "Expected shared mesh");
            left.gameObject.isStatic = false;
            manager.giMode = SSVGIManager.GIMode.Hybrid;
            manager.dynamicLayers = ~0;
            manager.updateStaticGI = true;
            string summary = StaticReceiverBake.Apply(manager);
            Check(manager.receivers.Contains(left) && manager.receivers.Length == 10, summary);
            Vector4[] Cache(MeshFilter f) => manager.ReadStaticForValidation(f);
            manager.staticConfidence = 1;
            Render(8);
            Check(Cache(wave).All(v => v.w == 0), "Rejected observations persisted");
            Check(WaveLuma() > .01f, "Unfilled static point did not fall back to camera GI");
            manager.staticConfidence = .015f;
            Render(64);
            int total = manager.ActiveVertexCount;
            var cached = Cache(wave);
            Check(cached.Length == 104 && cached.All(v => v.w > 0 && float.IsFinite(v.x)), "Wave static support");
            Check(Cache(left).Length == 0 && Cache(right).Any(v => v.w > 0), "Shared mesh leaked between instances");
            int Offset(MeshFilter f) => manager.receivers.TakeWhile(r => r != f)
                .Sum(r => manager.pointLayouts.Single(l => l.mesh == r.sharedMesh).positions.Length);
            int dynamicStart = Offset(left);
            int dynamicCount = manager.pointLayouts.Single(l => l.mesh == left.sharedMesh).positions.Length;
            var first = manager.ReadHistoryForValidation(camera);
            Check(first.Skip(dynamicStart).Take(dynamicCount).Any(h => h.count > 8), "Missing dynamic GI");
            manager.updateStaticGI = false;
            manager.staticWeight = 1f;
            Render(1);
            float warm = WaveLuma();
            var main = camera;
            var other = UnityEngine.Object.Instantiate(main, new InstantiateParameters { scene = preview });
            other.scene = preview;
            other.overrideSceneCullingMask = main.overrideSceneCullingMask;
            other.enabled = false;
            camera = other;
            Render(1);
            float shared = WaveLuma();
            Check(Mathf.Abs(warm - shared) < .001f && warm > .01f, "Camera did not resolve frozen static GI " + warm + "/" + shared);
            Check(manager.ReadHistoryForValidation(other).Max(h => h.count) == 1, "Camera histories shared");
            manager.giMode = SSVGIManager.GIMode.Dynamic;
            Render(1);
            float live = WaveLuma();
            Check(live < shared * .7f && Cache(wave).SequenceEqual(cached), "Dynamic comparison failed");
            manager.giMode = SSVGIManager.GIMode.Hybrid;
            float previousMass = manager.ReadLodEffectiveCount(other, wave);
            other.transform.rotation = Quaternion.Euler(0, 180, 0);
            manager.StepSecondsOverride = .1f;
            Render(32);
            Check(manager.ReadLodEffectiveCount(other, wave) == previousMass, "Behind-camera LOD changed");
            other.transform.rotation = main.transform.rotation;
            Render(1);
            Check(Cache(wave).SequenceEqual(cached) && Mathf.Abs(WaveLuma() - warm) < .001f, "Static offscreen: same cache=" + Cache(wave).SequenceEqual(cached) + ", Y=" + WaveLuma() + " warm=" + warm);
            other.transform.position += other.transform.right * .4f;
            manager.updateStaticGI = true;
            Render(8);
            Check(!Cache(wave).SequenceEqual(cached), "Second viewpoint did not contribute");
            manager.updateStaticGI = false;
            cached = Cache(wave);
            camera = main;
            left.transform.position += Vector3.up * .05f;
            Render(1);
            var moved = manager.ReadHistoryForValidation(main);
            Check(moved.Skip(dynamicStart).Take(dynamicCount).Max(h => h.count) == 1, "Moving receiver retained stale history");
            Check(moved.Max(h => h.count) > 64 && Cache(wave).SequenceEqual(cached), "Dynamic move reset static receivers");
            manager.dynamicLayers = 0;
            Render(1);
            Check(manager.ActiveVertexCount == total - dynamicCount, "Layer mask");
            manager.dynamicLayers = ~0;
            manager.giMode = SSVGIManager.GIMode.Static;
            Render(1);
            Check(manager.ActiveVertexCount == total - dynamicCount && Cache(wave).SequenceEqual(cached), "Static selection");
            manager.giMode = SSVGIManager.GIMode.Hybrid;
            Render(1);
            Check(manager.ActiveVertexCount == total, "Hybrid reentry");
            right.transform.position += Vector3.up * .05f;
            Render(1);
            Check(Cache(right).Length == 0 && Cache(wave).SequenceEqual(cached), "Static invalidation range");
            manager.ClearStaticGI();
            Render(1);
            Check(Cache(wave).Length == 0, "Clear failed");
            // A moving rigid receiver gets a single new observation each frame.
            // Check it against its own settled output under a constant signal.
            wave.gameObject.isStatic = false;
            manager.input = SSVGIManager.InputMode.KnownColors;
            manager.updateStaticGI = true;
            Render(8);
            float settled = WaveLuma();
            Check(settled > .01f, "Expected known signal");
            for (int i = 0; i < 4; i++)
            {
                wave.transform.position += Vector3.up * .001f;
                Render(1);
                Check(Mathf.Abs(settled - WaveLuma()) < .002f, "Dynamic movement darkened the signal");
            }
            Check(Cache(wave).Length == 0 && Cache(right).Length == 0, "Debug input persisted");
            return summary + $" Wave {cached.Count(v => v.w > 0)} points. Y warm={warm:F6} camera2={shared:F6} dynamic={live:F6}. " +
                "Confidence, fallback, freeze, offscreen return, multi-view, movement, layers and clear passed.";
        }
        finally
        {
            RenderTexture.active = active;
            QualitySettings.renderPipeline = oldPipe;
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(pixels);
            EditorSceneManager.ClosePreviewScene(preview);
        }
    }
}
