using System;
using System.IO;
using System.Linq;
using Mine.SSVGI;
using System.Collections.Generic;
using Object = UnityEngine.Object;
using Mode = Mine.SSVGI.SSVGIManager.DisplayMode;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public static class Script
{
    const string Demo = "Assets/Mine/Scripts/SSVGIManager/Demo/";
    static readonly string Output = $"tmp/sessions/{DateTime.Now:yyyy-MM-dd}-meshgi-{Guid.NewGuid().ToString("N").Substring(0,8)}/output/";
    const int Width = 960, Height = 640;

    public static object Main() => Run(false);
    public static object Blocks() => Run(true);

    static object Run(bool blocks)
    {
        Directory.CreateDirectory(Output);
        var preview = EditorSceneManager.OpenPreviewScene(Demo + (blocks ? "BlockLab.unity" : "EmberfallCottage.unity"));
        var oldPipeline = QualitySettings.renderPipeline;
        var oldActive = RenderTexture.active;
        var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        var image = new Texture2D(Width, Height, TextureFormat.RGBAFloat, false, true);
        var temporary = new List<Object>();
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
            Color[] baseline = null;
            float sceneIntensity = manager.intensity;
            if (blocks)
            {
                CheckBlocks();
                File.WriteAllText(Output + "results.txt", report.ToString());
                WritePreview(Output, true);
                return report.ToString();
            }
            var receiver = manager.receivers.Single();
            var renderer = receiver.GetComponent<MeshRenderer>();
            var original = receiver.sharedMesh;
            if (original != AssetDatabase.LoadAssetAtPath<Mesh>(Demo+"Courtyard.asset") ||
                !original.isReadable || original.subMeshCount != 1 || original.GetBaseVertex(0) != 0)
                throw new Exception("Scene binding or mesh contract changed");
            var positions = original.vertices;
            var normals = original.normals;
            var uvs = original.uv;
            var groups = Enumerable.Range(0,positions.Length).GroupBy(i=>positions[i]).ToArray();
            var seams = groups.Where(g=>g.Count()>1 && g.Select(i=>normals[i]).Distinct().Count()==1 &&
                g.Select(i=>uvs[i]).Distinct().Count()>1).ToArray();
            var hardEdges = groups.Where(g=>g.Select(i=>normals[i]).Distinct().Count()>1).ToArray();
            if (seams.Length == 0 || hardEdges.Length == 0) throw new Exception("Missing split vertices");
            var material = renderer.sharedMaterial;
            var marker = new Material(material);
            temporary.Add(marker);
            marker.SetColor("_EmissionColor", Color.white);
            report.AppendLine($"{Output} {SystemInfo.graphicsDeviceType} {Width}x{Height}");
            Render(48);
            var sceneImage = Read();
            manager.intensity = 1;
            manager.input = SSVGIManager.InputMode.DiffuseGI;
            manager.vertexUpdateRate = SSVGIManager.VertexUpdateRate.EveryFrame;
            manager.display = Mode.BaseOnly;
            Render(2);
            baseline = Read();
            Save("courtyard", sceneImage);
            renderer.sharedMaterial = marker;
            Render(1);
            var marked = Read();
            renderer.sharedMaterial = material;
            var mask = Enumerable.Range(0, marked.Length).Where(i => marked[i].r - baseline[i].r > .5f).ToArray();
            // Separate flat paving and shadowed recesses by projecting the measured pixels onto the floor.
            Vector3 Floor(int i)
            {
                var ray = camera.ViewportPointToRay(new Vector3((i%Width+.5f)/Width,(i/Width+.5f)/Height,0));
                return ray.GetPoint((.01f-ray.origin.y)/ray.direction.y);
            }
            var flat = mask.Where(i => Mathf.Abs(Floor(i).x) < 2.9f).ToArray();
            var corners = mask.Where(i => Mathf.Abs(Floor(i).x) > 3.15f && Mathf.Abs(Floor(i).x) < 4.45f &&
                Floor(i).z > -2.65f && Floor(i).z < -1.15f).ToArray();
            report.AppendLine($"Visible receiver pixels {mask.Length}, paving {flat.Length}, recess ROI {corners.Length}");

            manager.display = Mode.ScreenCurrent;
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
            manager.display = Mode.ScreenTemporal;
            // Match the vertex exponential decay to the renderer's configured screen blend.
            var feature = AssetDatabase.LoadAllAssetsAtPath(Demo+"SSVGI_Renderer.asset").OfType<SSVGIFeature>().Single();
            manager.timeConstant = -manager.StepSecondsOverride / Mathf.Log(feature.screenHistory);
            report.AppendLine($"Blend {feature.screenHistory:F3}, matched tau {manager.timeConstant:F4}s");
            Compare("temporal");
            manager.display = Mode.VertexGI;
            // Finish on the serialized mesh so follow-up tests use the actual scene topology.
            foreach (var spacing in new[] { .15f, .50f, .30f })
            {
                var mesh = spacing == .30f ? original : Courtyard(spacing);
                if (mesh != original) temporary.Add(mesh);
                receiver.sharedMesh = mesh;
                Compare("mesh" + Mathf.RoundToInt(spacing*100));
            }

            var first = History();
            int shared = seams.Count(g=>first[g.First()].count > 0 && g.All(i=>first[g.First()].Equals(first[i])));
            int split = hardEdges.Count(g=>g.Any(i=>first[i].count>0) && g.Any(i=>first[i].count==0));
            if (shared == 0 || split == 0) throw new Exception("Seam or hard-edge history mismatch");
            report.AppendLine($"Observed coincident seam pairs {shared}, hard-edge groups with distinct visibility {split}");
            var other = Object.Instantiate(camera, manager.transform, true);
            other.scene = preview;
            other.overrideSceneCullingMask = camera.overrideSceneCullingMask;
            RenderPipeline.SubmitRenderRequest(other, request);
            var near = manager.ReadHistoryForValidation(other);
            if (near.Length != original.vertexCount || near.Max(v => v.count) != 1 || !first.SequenceEqual(History()))
                throw new Exception("Camera histories overlapped");
            Object.DestroyImmediate(other.gameObject);
            var position = camera.transform.position;
            camera.transform.position += Vector3.right * 100;
            Render(6);
            if (!first.SequenceEqual(History())) throw new Exception("Offscreen write");
            camera.transform.position = position;
            Render(1);
            if (History().Max(v=>v.count) != first.Max(v=>v.count)+1) throw new Exception("Return lost history");

            var lights = roots.SelectMany(r=>r.GetComponentsInChildren<MeshRenderer>())
                .Where(r=>r.sharedMaterial.GetColor("_EmissionColor").maxColorComponent > 0).ToArray();
            var before = History();
            foreach (var light in lights)
            {
                var dark = new Material(light.sharedMaterial);
                temporary.Add(dark);
                dark.SetColor("_EmissionColor",Color.clear);
                light.sharedMaterial = dark;
            }
            Render(36);
            var after = History();
            var top = Enumerable.Range(0,before.Length).OrderByDescending(i=>before[i].mean.sqrMagnitude).Take(25).ToArray();
            float Brightness(SSVGIManager.VertexHistory[] h) => top.Average(i=>h[i].mean.magnitude);
            report.AppendLine($"Emission off ({lights.Length} materials), top 25 RGB magnitude {Brightness(before):F5} -> {Brightness(after):F5} in 36 frames");
            if (Brightness(after) >= Brightness(before)) throw new Exception("No light response");
            renderer.enabled = false;
            Render(1);
            if (History().Length != 0) throw new Exception("Disabled receiver retained");
            renderer.enabled = true;
            Render(2);
            receiver.transform.position += Vector3.right;
            Render(1);
            if (History().Max(v=>v.count)!=1) throw new Exception("Stale geometry");
            report.AppendLine("Camera isolation, offscreen hold/return, disable and transform reset passed");
            CheckQuad();
            File.WriteAllText(Output + "results.txt", report.ToString());
            WritePreview(Output);
            return report.ToString();

            void Compare(string label)
            {
                manager.ResetHistory();
                Render(12);
                var result = Read();
                var h = History();
                if (manager.display == Mode.VertexGI &&
                    (h.Length != receiver.sharedMesh.vertexCount || !h.Any(v => v.count == 12 && v.mean.sqrMagnitude > 0)))
                    throw new Exception("Invalid GI " + label);
                if (result.Any(c => !float.IsFinite(c.r+c.g+c.b))) throw new Exception("NaN");
                Save(label, result);
                double Error(int[] roi) => Math.Sqrt(roi.Average(i =>
                {
                    var d = result[i] - reference[i];
                    return (d.r*d.r+d.g*d.g+d.b*d.b)/3.0;
                }));
                var dark = corners.Where(i => (reference[i]-baseline[i]).grayscale < .01f).ToArray();
                double excess = dark.Average(i => Mathf.Max(0,(result[i]-reference[i]).grayscale));
                double noise = 0;
                var prev = result;
                for (int frame = 0; frame < 8; frame++)
                {
                    Render(1);
                    var next = Read();
                    noise += mask.Average(i=>Math.Pow((next[i]-prev[i]).grayscale,2))/8;
                    prev = next;
                }
                string coverage = h.Length > 0 ? $" observed {h.Count(v=>v.count>0)}/{h.Length}" : "";
                report.AppendLine($"{label}{coverage}, RGB RMSE all/flat/recess " +
                    $"{Error(mask):F6}/{Error(flat):F6}/{Error(corners):F6}, dark excess {excess:F6}, temporal RMS {Math.Sqrt(noise):F6}");
            }

            void CheckBlocks()
            {
                var filters = manager.receivers;
                var all = roots.SelectMany(o => o.GetComponentsInChildren<MeshFilter>()).ToArray();
                if (!SystemInfo.supportsInstancing || filters.Length != all.Length || !all.All(filters.Contains)
                    || filters.Select(f => f.sharedMesh).Distinct().Count() != 1)
                    throw new Exception("Expected every visible block to instance the same mesh.");
                int n = filters[0].sharedMesh.vertexCount;
                int Index(string name) => Array.FindIndex(filters, f => f.name == name);
                var west = Index("West");
                var east = Index("East");
                var amber = filters[Index("Amber panel")].GetComponent<MeshRenderer>();
                var ice = filters[Index("Ice panel")].GetComponent<MeshRenderer>();
                var lights = roots.SelectMany(o => o.GetComponentsInChildren<Light>()).Where(l => l.type == LightType.Point).ToArray();
                if (lights.Length != 2 || !amber.sharedMaterial.IsKeywordEnabled("_EMISSION") ||
                    !ice.sharedMaterial.IsKeywordEnabled("_EMISSION"))
                    throw new Exception("Missing emitter or point light");
                report.AppendLine($"{Output} {SystemInfo.graphicsDeviceType} {Width}x{Height}");
                Vector3[] Capture(string label, bool log = false)
                {
                    manager.display = Mode.BaseOnly;
                    Render(2);
                    baseline = Read();
                    manager.display = Mode.VertexGI;
                    manager.ResetHistory();
                    Render(48);
                    Save(label, Read());
                    var history = History();
                    if (manager.BatchCount != 1 || manager.SharedVertexCount != n || history.Length != n * filters.Length)
                        throw new Exception("Instanced geometry or slot count mismatch");
                    var means = new Vector3[filters.Length];
                    for (int i = 0; i < filters.Length; i++)
                    {
                        var hits = history.Skip(i*n).Take(n).Where(v => v.count > 0).ToArray();
                        if (hits.Length == 0) throw new Exception("No observations on " + filters[i].name);
                        means[i] = hits.Aggregate(Vector3.zero, (sum,v) => sum + v.mean) / hits.Length;
                        if (log) report.AppendLine($"{filters[i].name} {hits.Length}/{n} RGB {means[i].ToString("F4")}");
                    }
                    return means;
                }

                var initial = Capture("vertex", true);
                if (initial[west].x <= initial[west].z || initial[east].z <= initial[east].x)
                    throw new Exception("Unexpected warm/cool GI");
                manager.display = Mode.VertexDistribution;
                manager.vertexRadius = .8f;
                Render(1);
                var dots = Read();
                if (dots.Count(c => c.g > .65f && c.b > .55f && c.r < .2f) < 1000)
                    throw new Exception("Missing vertex overlay");
                Save("dots", dots);
                manager.display = Mode.ScreenTemporal;
                Render(48);
                Save("screen", Read());

                // Known colors let us compare a single instance against the same pixels in a batch.
                manager.display = Mode.VertexGI;
                manager.input = SSVGIManager.InputMode.KnownColors;
                manager.intensity = 1;
                Render(8);
                var known = Read();
                Save("known", known);
                var before = History();
                filters[west].transform.position += Vector3.right * .1f;
                Render(1);
                var moved = History();
                if (moved.Skip(west*n).Take(n).Max(v=>v.count) != 1 ||
                    moved.Skip(east*n).Take(n).Max(v=>v.count) != 9 ||
                    !before.Skip(west*n).Take(n).Any(v=>v.mean.x > .79f) ||
                    !before.Skip(east*n).Take(n).Any(v=>v.mean.z > .79f))
                    throw new Exception("Instances share a history range or reset each other");
                filters[west].transform.position -= Vector3.right * .1f;
                foreach (int index in new[] { west, east })
                {
                    manager.receivers = new[] { filters[index] };
                    Render(8);
                    var single = Read();
                    var pixels = Enumerable.Range(0, single.Length).Where(i =>
                        (single[i]-baseline[i]).grayscale > .15f).ToArray();
                    int matches = pixels.Count(i => Mathf.Abs((known[i]-single[i]).grayscale) < .002f);
                    if (pixels.Length < 500 || matches < pixels.Length * .99f)
                        throw new Exception($"Batch and single disagree on {filters[index].name} {matches}/{pixels.Length}");
                    report.AppendLine($"{filters[index].name} instanced vs single {matches}/{pixels.Length} pixels");
                }
                manager.receivers = filters;
                manager.input = SSVGIManager.InputMode.DiffuseGI;
                manager.intensity = sceneIntensity;
                (amber.sharedMaterial, ice.sharedMaterial) = (ice.sharedMaterial, amber.sharedMaterial);
                (lights[0].color, lights[1].color) = (lights[1].color, lights[0].color);
                var swapped = Capture("swapped");
                if (swapped[west].z <= swapped[west].x || swapped[east].x <= swapped[east].z)
                    throw new Exception("Swapping emitters failed to reverse colors");
                foreach (var l in lights) l.enabled = false;
                foreach (var panel in new[] { amber, ice })
                {
                    var dark = new Material(panel.sharedMaterial);
                    temporary.Add(dark);
                    dark.DisableKeyword("_EMISSION");
                    panel.sharedMaterial = dark;
                }
                var off = Capture("off");
                report.AppendLine($"Swapped West/East {swapped[west].ToString("F4")} / {swapped[east].ToString("F4")}");
                report.AppendLine($"Lights off West/East {off[west].ToString("F4")} / {off[east].ToString("F4")}");
                if (off[west].magnitude >= initial[west].magnitude || off[east].magnitude >= initial[east].magnitude)
                    throw new Exception("Missing light-off response");
                report.AppendLine($"One batch, {n} shared vertices, {filters.Length*n} slots. Motion reset isolated.");
            }

            void CheckQuad()
            {
                const float r = 1.005f;
                var quad = new Mesh
                {
                    vertices = new[] { new Vector3(-r,0,-r), new Vector3(-r,0,r), new Vector3(r,0,r), new Vector3(r,0,-r) },
                    normals = Enumerable.Repeat(Vector3.up,4).ToArray(),
                    triangles = new[] { 0,1,2, 0,2,3 }
                };
                temporary.Add(quad);
                receiver.sharedMesh = quad;
                receiver.transform.position = new Vector3(0,12,0);
                camera.transform.SetPositionAndRotation(new Vector3(0,16,0),Quaternion.Euler(90,0,0));
                camera.orthographicSize = 2;
                manager.display = Mode.BaseOnly;
                Render(1);
                var baseImage = Read();
                manager.input = SSVGIManager.InputMode.KnownColors;
                manager.display = Mode.VertexGI;
                Render(8);
                var values = History();
                if (values.Length != 4 || values.Any(h=>h.count!=8) ||
                    values[0].mean.x < .79f || values[3].mean.z < .79f)
                    throw new Exception("Quad counts " + string.Join(",", values.Select(h=>h.count)));
                var rgb = Read();
                float error = 0;
                for (int y = 180; y < 460; y+=9)
                for (int x = 340; x < 620; x+=9)
                {
                    int i = y*Width+x;
                    var c = rgb[i]-baseImage[i];
                    float t = .5f+(x+.5f-Width*.5f)/(320*r);
                    var expected = Vector3.Lerp(values[0].mean,values[3].mean,t);
                    error = Mathf.Max(error,(new Vector3(c.r,c.g,c.b)-expected).magnitude);
                }
                if (error > .004f) throw new Exception($"Quad gradient mismatch {error:F6}");

                var blocker = roots.SelectMany(o=>o.GetComponentsInChildren<MeshRenderer>(true))
                    .Single(o=>o.name.StartsWith("Movable occluder")).gameObject;
                blocker.transform.position = new Vector3(-r,13,r);
                blocker.transform.localScale = Vector3.one * .5f;
                blocker.SetActive(true);
                manager.holdSeconds = .02f;
                manager.staleFadeSeconds = .03f;
                Render(5);
                var held = History();
                if (!values[1].Equals(held[1]) || held[0].count != 13 || held[2].count != 13)
                    throw new Exception("Occlusion did not preserve only the hidden corner");
                // In the upper left triangle the stale corner carries ~75% of the area weight here.
                int test = 440*Width + 360;
                var faded = Read()[test]-baseImage[test];
                float ratio = faded.grayscale / (rgb[test]-baseImage[test]).grayscale;
                if (ratio < .1f || ratio > .4f) throw new Exception($"Fade not applied {ratio}");
                blocker.SetActive(false);
                Render(1);
                if (History()[1].count != 9) throw new Exception("History lost after occlusion");
                manager.input = SSVGIManager.InputMode.DiffuseGI;
                camera.farClipPlane = 6;
                Render(2);
                if (History().Any(v=>v.count!=2 || v.mean.sqrMagnitude > .000001f))
                    throw new Exception("Unlit quad did not accumulate black");
                int maskBefore = camera.cullingMask;
                var black = History();
                camera.cullingMask &= ~(1 << receiver.gameObject.layer);
                Render(1);
                if (!black.SequenceEqual(History())) throw new Exception("Layer exclusion wrote history");
                camera.cullingMask = maskBefore;
                quad.normals = Array.Empty<Vector3>();
                Render(1);
                if (History().Length != 0) throw new Exception("Mesh without normals accepted");
                quad.normals = Enumerable.Repeat(Vector3.up,4).ToArray();
                Render(1);
                if (History().Length != 4 || History().Max(v=>v.count)!=1)
                    throw new Exception("History not reset on mesh recovery");
                manager.receivers = Array.Empty<MeshFilter>();
                Render(1);
                if (History().Length != 0 || manager.ActiveVertexCount != 0) throw new Exception("Unbind failed");
                report.AppendLine($"Quad 4 slots, two triangles, max RGB vector error {error:F6}, occlusion hold, fade ratio {ratio:F3}, return, black samples, layer filter, missing normals and unbind passed");
            }

            SSVGIManager.VertexHistory[] History() => manager.ReadHistoryForValidation(camera);

            void Render(int count)
            {
                for (int i = 0; i < count; i++)
                    RenderPipeline.SubmitRenderRequest(camera, request);
            }

            void Save(string label, Color[] result)
            {
                var png = new Texture2D(Width, Height, TextureFormat.RGB24, false, true);
                try
                {
                    png.SetPixels(result.Select(c => c.gamma).ToArray());
                    png.Apply(false, false);
                    File.WriteAllBytes(Output + label + ".png", png.EncodeToPNG());
                    if (label != "dots")
                        png.SetPixels(result.Select((c,i) => ((c - baseline[i]) * (blocks ? 2 : 6)).gamma).ToArray());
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
            foreach (var item in temporary) Object.DestroyImmediate(item);
            QualitySettings.renderPipeline = oldPipeline;
        }
    }

    // ════════════════════════════════════════════════════════════
    //  单文件对照页 — 预览器可能只提供 HTML，所有图片和数值随页交付
    // ════════════════════════════════════════════════════════════
    static void WritePreview(string directory, bool blocks = false)
    {
        const string template = "Assets/Mine/Scripts/SSVGIManager/Validation~/MeshVertexGI.html";
        string[] names = blocks ? new[] { "vertex", "dots", "screen", "swapped", "off", "known" }
            : new[] { "screen", "mesh30", "mesh15", "mesh50", "temporal", "courtyard" };
        string[] labels = blocks ? new[] { "顶点 GI", "顶点分布", "屏幕时域", "冷暖互换", "关闭彩灯", "已知颜色" }
            : new[] { "屏幕参考", "顶点 · 0.30 米", "顶点 · 0.15 米", "顶点 · 0.50 米", "屏幕时域", "场景默认效果" };
        var images = new System.Text.StringBuilder();
        foreach (var suffix in new[] { "", "-gi" })
        for (int i = 0; i < names.Length; i++)
        {
            string name = names[i] + suffix;
            byte[] png = File.ReadAllBytes(Path.Combine(directory, name + ".png"));
            if (png.Length < 24 || png[0] != 137 || png[1] != 80 || png[2] != 78 || png[3] != 71)
                throw new InvalidDataException("Invalid preview frame " + name);
            string side = suffix.Length != 0 ? "" : i == 0 ? "left" : i == 1 ? "right" : "";
            images.AppendLine($"<img class='{side}' data-frame='{name}' alt='{labels[i]}' src='data:image/png;base64,{Convert.ToBase64String(png)}'>");
        }
        string results = File.ReadAllText(Path.Combine(directory, "results.txt"));
        var html = File.ReadAllText(template)
            .Replace("{{title}}", blocks ? "方块实验室 · 实例化 VGI" : "静态小屋 · 漫反射 GI 对照")
            .Replace("{{scale}}", blocks ? "2" : "6")
            .Replace("{{description}}", blocks
                ? "青色表示已观测，橙色表示缺测或过期。顶点分布始终保留底图。冷暖互换同时交换点光源与灯板，关闭彩灯保留主光。光照对照取第 48 帧。"
                : "屏幕参考为第 13 至 44 帧均值。场景默认效果取第 48 帧，强度 2.65。其余对照取第 12 帧，强度 1。仅石庭接收顶点 GI。")
            .Replace("{{results}}", System.Net.WebUtility.HtmlEncode(results))
            .Replace("{{images}}", images.ToString());
        File.WriteAllText(Path.Combine(directory, "index.html"), html);
    }

    // Offline fixture only. The two stone seats are cut into the floor topology.
    static Mesh Courtyard(float spacing)
    {
        const float y0 = .01f, y1 = .53f;
        float[] xs = { -4.96f, -4.48f, -4.06f, -3.02f, 0, 3.02f, 4.06f, 4.48f, 4.96f };
        float[] zs = { -4.55f, -3.03f, -2.62f, -1.22f, -.81f, -.45f };
        var points = new List<Vector3>();
        var normals = new List<Vector3>();
        var uv = new List<Vector2>();
        var indices = new List<int>();
        var lookup = new Dictionary<(Vector3,Vector3,int),int>();

        bool Raised(int i, int j) => j >= 1 && j <= 3 &&
            (i == 1 || i == 6 || ((i == 2 || i == 5) && j != 2));
        int Steps(float length) => Mathf.CeilToInt(length / spacing);

        // Bow the inside and outside of each seat back. Keep the same silhouette for all tests.
        Vector3 Point(float x, float y, float z, out float slope)
        {
            float t = Mathf.Clamp01((z - zs[2]) / (zs[3] - zs[2]));
            float a = -Mathf.Sign(x) * .23f * Mathf.Clamp01((Mathf.Abs(x) - xs[5]) / (xs[6] - xs[5]))
                * Mathf.Clamp01((xs[8] - Mathf.Abs(x)) / (xs[8] - xs[7]));
            slope = a * Mathf.PI * Mathf.Sin(2 * Mathf.PI * t) / (zs[3] - zs[2]);
            return new Vector3(x + a * Mathf.Pow(Mathf.Sin(Mathf.PI * t), 2), y, z);
        }

        int Vertex(float x, float y, float z, Vector3 normal, int island)
        {
            Vector3 p = Point(x, y, z, out float slope);
            if (normal.x != 0)
                normal = new Vector3(normal.x, 0, -normal.x * slope).normalized;
            var key = (p, normal, island);
            if (lookup.TryGetValue(key, out int id)) return id;
            id = points.Count;
            lookup.Add(key, id);
            points.Add(p);
            normals.Add(normal);
            uv.Add(normal.y > 0 ? new Vector2((p.x + (island == 0 ? 4.96f : 0)) / 4.96f, (z + 4.55f) / 4.1f)
                : new Vector2(normal.x != 0 ? z : x, y));
            return id;
        }

        void Patch(Vector3 origin, Vector3 u, Vector3 v, int nu, int nv, Vector3 n, int island)
        {
            var row = new int[nu+1];
            bool reverse = Vector3.Dot(Vector3.Cross(u,v),n) < 0;
            for (int j = 0; j <= nv; j++)
            {
                int left = 0, diagonal = 0;
                for (int i = 0; i <= nu; i++)
                {
                    Vector3 p = origin + u * (i/(float)nu) + v * (j/(float)nv);
                    // Canonicalize patch boundaries before welding continuous surfaces.
                    float Snap(float f) => Mathf.Round(f * 100000) / 100000;
                    int id = Vertex(Snap(p.x),Snap(p.y),Snap(p.z),n,island);
                    int above = row[i];
                    if (i > 0 && j > 0)
                    {
                        int b = reverse ? left : above, d = reverse ? above : left;
                        indices.Add(diagonal); indices.Add(b); indices.Add(id);
                        indices.Add(diagonal); indices.Add(id); indices.Add(d);
                    }
                    diagonal = above;
                    row[i] = left = id;
                }
            }
        }

        for (int i = 0; i < xs.Length - 1; i++)
        for (int j = 0; j < zs.Length - 1; j++)
        {
            bool raised = Raised(i,j);
            var origin = new Vector3(xs[i],y0,zs[j]);
            var x = Vector3.right * (xs[i+1] - xs[i]);
            var z = Vector3.forward * (zs[j+1] - zs[j]);
            var y = Vector3.up * (y1 - y0);
            int nx = Steps(x.magnitude), nz = j == 2 ? 12 : Steps(z.magnitude), ny = Steps(y.magnitude);
            int island = i < 4 ? 0 : 1;
            Patch(raised ? origin + y : origin,x,z,nx,nz,Vector3.up,island);
            if (!raised) continue;
            if (!Raised(i-1,j)) Patch(origin,z,y,nz,ny,Vector3.left,island);
            if (!Raised(i+1,j)) Patch(origin+x,z,y,nz,ny,Vector3.right,island);
            if (!Raised(i,j-1)) Patch(origin,x,y,nx,ny,Vector3.back,island);
            if (!Raised(i,j+1)) Patch(origin+z,x,y,nx,ny,Vector3.forward,island);
        }

        var mesh = new Mesh { name = "Courtyard" };
        mesh.SetVertices(points);
        mesh.SetNormals(normals);
        mesh.SetUVs(0,uv);
        mesh.SetTriangles(indices,0);
        return mesh;
    }
}
