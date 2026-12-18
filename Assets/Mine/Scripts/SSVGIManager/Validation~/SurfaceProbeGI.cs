using System;
using System.IO;
using System.Linq;
using Mine.SSVGI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public static class Script
{
    const string Demo = "Assets/Mine/Scripts/SSVGIManager/Demo/";
    static readonly string Output = $"tmp/sessions/{DateTime.Now:yyyy-MM-dd}-probegi-{Guid.NewGuid().ToString("N").Substring(0,8)}/output/";
    const int Width = 960, Height = 640;

    public static object Main()
    {
        Directory.CreateDirectory(Output);
        var preview = EditorSceneManager.OpenPreviewScene(Demo + "EmberfallCottage.unity");
        var oldPipeline = QualitySettings.renderPipeline;
        var oldActive = RenderTexture.active;
        var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        var image = new Texture2D(Width, Height, TextureFormat.RGBAFloat, false, true);
        try
        {
            QualitySettings.renderPipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(Demo + "SSVGI_Pipeline.asset");
            var roots = preview.GetRootGameObjects();
            var manager = roots.Select(o => o.GetComponent<SSVGIManager>()).Single(m => m);
            var camera = roots.Select(o => o.GetComponent<Camera>()).Single(c => c);
            camera.scene = preview;
            camera.overrideSceneCullingMask = EditorSceneManager.GetSceneCullingMask(preview);
            camera.aspect = Width / (float)Height;
            manager.StepSecondsOverride = 1f / 60f;
            camera.GetUniversalAdditionalCameraData().SetRenderer(0);
            target.Create();
            var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
            if (!RenderPipeline.SupportsRenderRequest(camera, request))
                throw new InvalidOperationException("SingleCameraRequest unsupported.");

            var report = new System.Text.StringBuilder();
            var registered = manager.receivers;
            manager.intensity = 1;
            manager.vertexUpdateRate = SSVGIManager.VertexUpdateRate.EveryFrame;
            manager.probeSpacing = .2f;
            manager.sampling = SSVGIManager.ReceiverSampling.MeshVertices;
            manager.input = SSVGIManager.InputMode.DiffuseGI;
            manager.display = SSVGIManager.DisplayMode.BaseOnly;
            Render(2);
            var baseline = Read();
            var floor = Mask(4);
            var dense = Mask(675);
            var wall = Mask(665);
            report.AppendLine($"{Output} {SystemInfo.graphicsDeviceType} {Width}x{Height} pixels A/B/C {dense.Length}/{floor.Length}/{wall.Length}");
            manager.display = SSVGIManager.DisplayMode.ScreenCurrent;
            manager.ResetHistory();
            Render(12);
            var reference = new Color[Width * Height];
            for (int i = 0; i < 32; i++)
            {
                Render(1);
                var frame = Read();
                for (int j = 0; j < frame.Length; j++)
                    reference[j] += frame[j] / 32f;
            }
            Save("screen", reference);
            manager.display = SSVGIManager.DisplayMode.VertexGI;
            double vertex = Compare("vertices");
            manager.sampling = SSVGIManager.ReceiverSampling.SurfaceProbes;
            manager.probeLod = SSVGIManager.ProbeDetail.LOD0;
            double probes = Compare("probes");
            if (!(probes < vertex))
                throw new Exception("No improvement on B. " + report);
            manager.input = SSVGIManager.InputMode.KnownColors;
            manager.receivers = registered.Where(f => f.sharedMesh.vertexCount == 665).ToArray();
            Render(8);
            var isolated = Read();
            manager.receivers = registered;
            Render(8);
            var together = Read();
            int changed = wall.Count(i => Delta(isolated[i], together[i]) > .002f);
            report.AppendLine($"Known colors, wall alone vs with floors and slabs: {changed} changed on C");
            if (changed != 0 || wall.Count(i => Delta(isolated[i], baseline[i]) > .002f) < wall.Length / 2)
                throw new Exception("Missing or contaminated wall signal");
            manager.receivers = registered.Where(f => f.sharedMesh.vertexCount == 4).ToArray();
            Render(8);
            var isolatedFloor = Read();
            int shared = floor.Count(i => Delta(isolatedFloor[i], together[i]) > .002f);
            report.AppendLine($"Known colors, B alone vs with neighbours: {shared} changed on B");
            manager.receivers = registered;
            manager.input = SSVGIManager.InputMode.DiffuseGI;
            manager.probeSpacing = .1f;
            Compare("fine");
            manager.probeSpacing = .4f;
            Compare("sparse");
            manager.probeSpacing = .2f;
            manager.receivers = roots.SelectMany(o => o.GetComponentsInChildren<MeshFilter>())
                .Where(f => f.TryGetComponent<MeshRenderer>(out var r) && r.enabled).ToArray();
            int[] counts = { 19015, 4818, 1245 };
            int[] lit = Enumerable.Range(0, baseline.Length)
                .Where(i => Delta(baseline[i], reference[i]) > .005f).ToArray();
            for (int i = 0; i < counts.Length; i++)
            {
                manager.probeLod = (SSVGIManager.ProbeDetail)i;
                Compare("house" + i, lit);
                var h = History();
                if (h.Length != counts[0] || h.Count(v => v.generation != 0) != counts[i])
                    throw new Exception("Incorrect active range " + report);
            }
            manager.vertexUpdateRate = SSVGIManager.VertexUpdateRate.Every4Frames;
            manager.ResetHistory();
            Render(8);
            var coarse = History();
            Render(1);
            if (!coarse.SequenceEqual(History())) throw new Exception("History changed on skip");
            manager.probeLod = SSVGIManager.ProbeDetail.LOD0;
            Render(1);
            var full = History();
            if (!full.Take(counts[2]).Any(v => v.count == 9) || !full.Skip(counts[2]).Any(v => v.count == 1))
                throw new Exception("LOD promotion missing old/new observations");
            manager.probeLod = SSVGIManager.ProbeDetail.LOD2;
            Render(1);
            if (!full.Skip(counts[2]).SequenceEqual(History().Skip(counts[2])))
                throw new Exception("Inactive history changed");
            manager.probeSpacing = .4f;
            Render(1);
            var sparse = History();
            if (sparse.Length >= counts[0] || sparse.Max(v => v.count) != 1)
                throw new Exception("Spacing failed to invalidate history");
            report.AppendLine($"LOD, skip and spacing passed, {sparse.Length} slots at 0.4");
            manager.probeSpacing = .2f;
            manager.probeLod = SSVGIManager.ProbeDetail.Auto;
            var size = camera.orthographicSize;
            camera.orthographicSize = Height * .2f / (2 * 2f);
            Render(1);
            var far = History();
            if (far.Count(v => v.generation != 0) != counts[2])
                throw new Exception("Auto failed at 2 pixels");
            camera.orthographicSize = size;
            var other = UnityEngine.Object.Instantiate(camera, manager.transform, true);
            try
            {
                other.scene = preview;
                other.overrideSceneCullingMask = camera.overrideSceneCullingMask;
                RenderPipeline.SubmitRenderRequest(other, request);
                var near = manager.ReadHistoryForValidation(other);
                if (near.Count(v => v.generation != 0) != counts[0] || !far.SequenceEqual(History()))
                    throw new Exception($"Camera {other.gameObject.scene.name}, LOD slots {near.Count(v => v.generation != 0)}, first camera stable {far.SequenceEqual(History())}");
            }
            finally { UnityEngine.Object.DestroyImmediate(other.gameObject); }
            report.AppendLine("Auto LOD and per-camera history isolation passed");
            var terrace = registered.Single(f => f.sharedMesh.vertexCount == 4);
            terrace.GetComponent<MeshRenderer>().enabled = false;
            Render(1);
            if (History().Length != counts[0] - 525) throw new Exception("Disabled receiver still present");
            terrace.GetComponent<MeshRenderer>().enabled = true;
            Render(1);
            if (History().Length != counts[0]) throw new Exception("Enabled receiver still missing");
            terrace.transform.position += Vector3.right;
            Render(1);
            if (History().Max(v => v.count) != 1) throw new Exception("Old world-space samples survived a move");
            report.AppendLine("Receiver disable, re-enable and motion reset passed");
            File.WriteAllText(Output + "results.txt", report.ToString());
            File.Copy("Assets/Mine/Scripts/SSVGIManager/Validation~/SurfaceProbeGI.html", Output + "index.html");
            return report.ToString();

            SSVGIManager.VertexHistory[] History() => manager.ReadHistoryForValidation(camera);

            void Render(int count)
            {
                for (int i = 0; i < count; i++)
                    RenderPipeline.SubmitRenderRequest(camera, request);
            }

            int[] Mask(int vertices)
            {
                var receiver = registered.Single(f => f.sharedMesh.vertexCount == vertices);
                var renderer = receiver.GetComponent<MeshRenderer>();
                var original = renderer.sharedMaterial;
                var white = UnityEngine.Object.Instantiate(original);
                try
                {
                    white.SetColor("_EmissionColor", Color.white);
                    renderer.sharedMaterial = white;
                    Render(1);
                    var mask = Read();
                    return Enumerable.Range(0, mask.Length).Where(i => mask[i].r - baseline[i].r > .5f).ToArray();
                }
                finally
                {
                    renderer.sharedMaterial = original;
                    UnityEngine.Object.DestroyImmediate(white);
                }
            }

            double Compare(string label, int[] region = null)
            {
                manager.ResetHistory();
                Render(12);
                var result = Read();
                var h = History();
                if (!h.Any(v => v.count == 12 && v.mean.sqrMagnitude > 0) ||
                    result.Any(c => !float.IsFinite(c.r + c.g + c.b)))
                    throw new Exception("Invalid GI " + label);
                Save(label, result);
                double Error(int[] mask) => Math.Sqrt(mask.Average(i =>
                {
                    var d = result[i] - reference[i];
                    return (d.r*d.r + d.g*d.g + d.b*d.b) / 3.0;
                }));
                report.AppendLine($"{label} observed {h.Count(v => v.count > 0)}/{h.Length} " +
                    $"RGB RMSE A/B/C {Error(dense):F6}/{Error(floor):F6}/{Error(wall):F6}");
                if (region != null)
                {
                    int covered = region.Count(i => Delta(result[i], baseline[i]) > .002f);
                    report.AppendLine($"Lit pixels {covered}/{region.Length}, RGB RMSE {Error(region):F6}");
                }
                return Error(floor);
            }

            float Delta(Color a, Color b)
            {
                var d = a - b;
                return Mathf.Max(Mathf.Abs(d.r), Mathf.Abs(d.g), Mathf.Abs(d.b));
            }

            void Save(string label, Color[] result)
            {
                var png = new Texture2D(Width, Height, TextureFormat.RGB24, false, true);
                try
                {
                    png.SetPixels(result.Select(c => c.gamma).ToArray());
                    png.Apply(false, false);
                    File.WriteAllBytes(Output + label + ".png", png.EncodeToPNG());
                    png.SetPixels(result.Select((c,i) => ((c - baseline[i]) * 6).gamma).ToArray());
                    png.Apply(false, false);
                    File.WriteAllBytes(Output + label + "-gi.png", png.EncodeToPNG());
                }
                finally { UnityEngine.Object.DestroyImmediate(png); }
            }

            Color[] Read()
            {
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
                RenderTexture.active = oldActive;
                return image.GetPixels();
            }
        }
        finally
        {
            RenderTexture.active = oldActive;
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(image);
            EditorSceneManager.ClosePreviewScene(preview);
            QualitySettings.renderPipeline = oldPipeline;
        }
    }

}
