using System;
using System.IO;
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
            var bindings = manager.ProbeBindings;
            if (bindings.Length != 5 || bindings.Any(b => !b.filter || !b.layout))
                throw new Exception("Missing cottage vertex asset.");
            var registered = bindings.Select(b => b.filter).ToArray();
            manager.intensity = 1;
            manager.vertexUpdateRate = SSVGIManager.VertexUpdateRate.EveryFrame;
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
            int[] counts = { 1596, 432, 108 };
            for (int i = 0; i < counts.Length; i++)
            {
                manager.probeLod = (SSVGIManager.ProbeDetail)i;
                double error = Compare("lod" + i);
                var h = History();
                if (h.Length != counts[0] || manager.ActiveVertexCount != counts[i] ||
                    h.Skip(counts[i]).Any(v => v.count != 0) || (i == 0 && !(error < .01)))
                    throw new Exception($"Unexpected asset LOD {i}: " + report);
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
            Render(1);
            var first = History();
            manager.probeLod = SSVGIManager.ProbeDetail.LOD0;
            var other = UnityEngine.Object.Instantiate(camera, manager.transform, true);
            try
            {
                other.scene = preview;
                other.overrideSceneCullingMask = camera.overrideSceneCullingMask;
                RenderPipeline.SubmitRenderRequest(other, request);
                var near = manager.ReadHistoryForValidation(other);
                if (near.Length != counts[0] || near.Max(v => v.count) != 1 || !first.SequenceEqual(History()))
                    throw new Exception("Camera histories overlapped");
            }
            finally { UnityEngine.Object.DestroyImmediate(other.gameObject); }
            report.AppendLine("Asset LOD, skip and per-camera history isolation passed");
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
            manager.input = SSVGIManager.InputMode.KnownColors;
            var slabs = bindings.Where(b => b.filter.sharedMesh.vertexCount == 36).ToArray();
            manager.ProbeBindings = slabs;
            Render(3);
            var observed = History();
            if (observed.Length != 18 || !observed.Any(p => p.count == 3 && p.mean.x > .79f) ||
                !observed.Any(p => p.count == 3 && p.mean.z > .79f))
                throw new Exception("Shared layout did not produce independent observations.");
            manager.ProbeBindings = Array.Empty<VGIProbeBinding>();
            Render(1);
            if (History().Length != 0 || manager.ActiveVertexCount != 0)
                throw new Exception("Unbound layouts retained stale GI.");
            manager.ProbeBindings = slabs;
            Render(1);
            if (History().Length != 18 || History().Max(v => v.count) != 1)
                throw new Exception("Rebinding failed to reset history.");
            CheckLayouts();
            report.AppendLine("Shared instances, one-vertex replacement, invalid files, empty/duplicate bindings, scale, bounds and non-readable mesh passed");
            File.WriteAllText(Output + "results.txt", report.ToString());
            File.Copy("Assets/Mine/Scripts/SSVGIManager/Validation~/SurfaceProbeGI.html", Output + "index.html");
            return report.ToString();

            void CheckLayouts()
            {
                string json = File.ReadAllText(Demo + "Terrace.vgi");
                var parsed = VGIProbeImporter.Parse(json);
                try
                {
                    if (parsed.Count != 525 || parsed[0].normal != Vector3.up)
                        throw new Exception("Explicit asset vertices or handedness mismatch.");
                }
                finally { UnityEngine.Object.DestroyImmediate(parsed); }

                Reject(json.Replace("\"version\": 1", "\"version\": 2"));
                Reject("{\"version\":1,\"spacing\":0.2,\"samples\":[]}");
                string slab = File.ReadAllText(Demo + "Slab.vgi");
                Reject(slab.Replace("\"lastLevel\":2", "\"lastLevel\":3"));
                Reject(slab.Replace("\"lastLevel\":2", "\"lastLevel\":1"));
                Reject(slab.Replace("\"y\":1", "\"y\":0"));
                Reject(slab.Replace("\"x\":-0.2", "\"x\":0.2"));

                var filter = slabs[0].filter;
                var mesh = filter.sharedMesh;
                var scale = filter.transform.localScale;
                var copy = UnityEngine.Object.Instantiate(mesh);
                try
                {
                    var binding = slabs[0];
                    manager.ProbeBindings = new[] { binding, binding };
                    Expect(0);
                    manager.ProbeBindings = new[] { binding };
                    filter.transform.localScale = new Vector3(1, 1, 2);
                    Expect(0);
                    filter.transform.localScale = scale;
                    Expect(9);
                    var single = VGIProbeImporter.Parse(
                        "{\"version\":1,\"spacing\":0.2,\"samples\":[" +
                        "{\"position\":{\"x\":0,\"y\":0,\"z\":0},\"normal\":{\"x\":0,\"y\":1,\"z\":0},\"lastLevel\":2}]}");
                    try
                    {
                        manager.ProbeBindings[0].layout = single;
                        Expect(1);
                    }
                    finally { UnityEngine.Object.DestroyImmediate(single); }
                    manager.ProbeBindings[0].layout = null;
                    Expect(0);
                    manager.ProbeBindings[0].layout = bindings.Single(b => b.filter.sharedMesh.vertexCount == 4).layout;
                    Expect(0);
                    copy.UploadMeshData(true);
                    if (copy.isReadable) throw new Exception("Expected a GPU-only mesh.");
                    filter.sharedMesh = copy;
                    manager.ProbeBindings[0] = binding;
                    Expect(9);
                }
                finally
                {
                    filter.sharedMesh = mesh;
                    filter.transform.localScale = scale;
                    manager.ProbeBindings = bindings;
                    UnityEngine.Object.DestroyImmediate(copy);
                }

                void Expect(int count)
                {
                    Render(1);
                    var h = History();
                    if (h.Length != count || (count > 0 && h.Max(p => p.count) != 1))
                        throw new Exception($"Expected {count} fresh slots, got {h.Length}.");
                }

                void Reject(string data)
                {
                    try { UnityEngine.Object.DestroyImmediate(VGIProbeImporter.Parse(data)); }
                    catch (InvalidDataException) { return; }
                    throw new Exception("Invalid VGI layout accepted.");
                }
            }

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

            double Compare(string label)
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
                report.AppendLine($"{label} observed {h.Count(v => v.count > 0)}/{manager.ActiveVertexCount} " +
                    $"RGB RMSE A/B/C {Error(dense):F6}/{Error(floor):F6}/{Error(wall):F6}");
                return Error(floor);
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
