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
    static readonly string Output = $"tmp/sessions/{DateTime.Now:yyyy-MM-dd}-static-vgi-{Guid.NewGuid().ToString("N").Substring(0,8)}/output/";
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


            manager.sampling = SSVGIManager.ReceiverSampling.StaticVGI;
            manager.vertexUpdateRate = SSVGIManager.VertexUpdateRate.EveryFrame;
            manager.display = SSVGIManager.DisplayMode.VertexGI;
            manager.input = SSVGIManager.InputMode.DiffuseGI;
            manager.discoverStatic = true;
            manager.intensity = 1;
            manager.probePixels = 8;
            manager.probeBudget = manager.updatesPerObservation = 16384;
            var report = new System.Text.StringBuilder(Output + "\n");
            var position = camera.transform.position;
            var forward = camera.transform.forward;
            var size = camera.orthographicSize;
            var facade = manager.receivers.Single(f => f.sharedMesh.vertexCount == 665);
            var focus = facade.GetComponent<MeshRenderer>().bounds.center;
            Render(2);

            var normal = Capture("normal");
            camera.orthographicSize = size * 4;
            var distant = Capture("distant");
            camera.orthographicSize = size * 32;
            var far = Capture("far");
            manager.probePixels = 4;
            int fine = Capture("fine");
            Require(fine > far && fine < distant, "Far density");
            manager.probePixels = 8;
            camera.orthographicSize = .48f;
            var crystal = roots.SelectMany(r => r.GetComponentsInChildren<MeshRenderer>())
                .Single(r => r.name == "Aether crystal").bounds.center;
            camera.transform.position = crystal - forward * 20;
            var close = Capture("close");
            manager.probeBudget = 1024;
            var limited = Capture("limited");
            Require(limited <= 1024 && far < distant && distant < normal && normal < close, "Demand scaling");
            manager.probeBudget = 16384;
            camera.orthographic = false;
            camera.fieldOfView = 45;
            camera.farClipPlane = 600;
            camera.transform.position = focus - forward * 320;
            int perspectiveFar = Capture("perspective-far");
            camera.transform.position = crystal - forward * 1.6f;
            int perspectiveNear = Capture("perspective-near");
            Require(perspectiveNear > perspectiveFar && perspectiveFar > 0, "Perspective");
            camera.orthographic = true;
            camera.farClipPlane = 68;
            camera.orthographicSize = size;
            camera.transform.position = position;
            manager.display = SSVGIManager.DisplayMode.VertexGI;
            manager.ResetHistory();
            Render(12);
            var before = Active();
            var world = before.ToDictionary(p => (p.position, p.owner));
            camera.transform.position += camera.transform.right * .18f;
            Render(1);
            var shifted = Active();
            int kept = shifted.Count(p => world.ContainsKey((p.position,p.owner)) && p.history.count == 13);
            report.AppendLine($"Pan: {kept}/{before.Length} world points retained");
            Require(kept > before.Length * .8f, "History retention");
            facade.GetComponent<MeshRenderer>().enabled = false;
            Render(1);
            var remaining = Active();
            int stable = remaining.Count(p => p.history.count == 14);
            report.AppendLine($"Disable facade: {stable} unaffected histories, {remaining.Count(p => p.history.count == 1)} new");
            Require(stable > before.Length * .5f && stable < kept, "Independent release");
            facade.GetComponent<MeshRenderer>().enabled = true;
            Render(1);
            Require(Active().Any(p => p.history.count == 1), "Re-enable");
            manager.vertexUpdateRate = SSVGIManager.VertexUpdateRate.Every4Frames;
            Render(1);
            var prior = Active();
            Render(1);
            Require(prior.SequenceEqual(Active()), "Skipped frame changed stable points");
            manager.vertexUpdateRate = SSVGIManager.VertexUpdateRate.EveryFrame;
            manager.updatesPerObservation = 512;
            manager.ResetHistory();
            int maximum = 0;
            for (int i = 0; i < 20; i++)
            {
                Render(1);
                maximum = Math.Max(maximum, Active().Count(p => p.history.lastFrame == manager.Frame));
            }
            report.AppendLine($"Round-robin peak {maximum}/512, pending {Active().Count(p => p.history.count == 0)}");
            Require(maximum > 0 && maximum <= 512 && Active().All(p => p.history.count > 0), "Update budget");
            manager.updatesPerObservation = 16384;
            camera.orthographicSize = size * 32;
            Render(2);
            int tiny = manager.ReadStaticProbesForValidation(camera).Length;
            int survived = Active().Count(p => p.history.count >= 3);
            camera.orthographicSize = size;
            Render(2);
            report.AppendLine($"Zoom out: {tiny} cells, {survived} retained, zoom in: {Active().Length} occupied");
            Require(tiny < 100 && survived > 0 && Active().Length > 1000, "Resize");
            var first = Active();
            var other = UnityEngine.Object.Instantiate(camera, manager.transform, true);
            try
            {
                other.scene = preview;
                other.overrideSceneCullingMask = camera.overrideSceneCullingMask;
                other.orthographicSize = size * 32;
                RenderPipeline.SubmitRenderRequest(other, request);
                int count = manager.ReadStaticProbesForValidation(other).Length;
                Require(count > 0 && count < 100 && first.SequenceEqual(Active()), "Camera isolation");
            }
            finally { UnityEngine.Object.DestroyImmediate(other.gameObject); }
            manager.discoverStatic = false;
            manager.receivers = new[] { facade };
            Render(2);
            Require(Active().Length > 0 && Active().Select(p => p.owner).Distinct().Count() == 1, "Manual list");
            facade.transform.position += Vector3.right;
            Render(1);
            Require(Active().Length == 0, "Moving receiver");
            manager.discoverStatic = true;
            Render(1);
            Require(Active().Length > 0, "Discovery");
            camera.transform.position += camera.transform.right * 200f;
            Render(1);
            Require(manager.ReadStaticProbesForValidation(camera).Length == 0, "Empty view retained pool");
            report.AppendLine("Skip, receiver isolation, movement exclusion, empty view release passed");
            File.WriteAllText(Output + "results.txt", report.ToString());
            string page = File.ReadAllText("Assets/Mine/Scripts/SSVGIManager/Validation~/StaticVGI.html");
            File.WriteAllText(Output + "index.html", page.Replace("RESULTS", report.ToString()));
            return report.ToString();

            void Require(bool ok, string label)
            {
                if (!ok) throw new Exception(label + "\n" + report);
            }

            int Capture(string label)
            {
                manager.display = SSVGIManager.DisplayMode.BaseOnly;
                Render(1);
                var basis = Read();
                manager.display = SSVGIManager.DisplayMode.VertexGI;
                manager.ResetHistory();
                Render(12);
                var result = Read();
                var points = Active();
                int slots = manager.ReadStaticProbesForValidation(camera).Length;
                manager.showStaticProbes = true;
                Render(1);
                var dots = Read();
                manager.showStaticProbes = false;
                Save(label + "-points", dots);
                Save(label, result);
                Save(label + "-gi", result.Select((c,i) => (c-basis[i])*6).ToArray());
                manager.display = SSVGIManager.DisplayMode.ScreenCurrent;
                manager.ResetHistory();
                Render(12);
                var reference = new Color[basis.Length];
                for (int k = 0; k < 16; k++)
                {
                    Render(1);
                    var sample = Read();
                    for (int i = 0; i < basis.Length; i++)
                        reference[i] += sample[i] / 16f;
                }
                Save(label + "-reference", reference.Select((c,i) => (c-basis[i])*6).ToArray());
                var lit = Enumerable.Range(0, basis.Length).Where(i => Peak(reference[i] - basis[i]) > .005f).ToArray();
                int covered = lit.Count(i => Peak(result[i]-basis[i]) > .002f);
                var rmse = lit.Length == 0 ? 0 : Math.Sqrt(lit.Average(i =>
                {
                    var d = result[i]-reference[i];
                    return (d.r*d.r + d.g*d.g + d.b*d.b)/3.0;
                }));
                int markers = Enumerable.Range(0, dots.Length).Count(i => dots[i].g - result[i].g > .5f);
                report.AppendLine($"{label} active={points.Length} slots={slots} budget={manager.probeBudget} " +
                    $"owners={points.Select(p=>p.owner).Distinct().Count()} lit={covered}/{lit.Length} " +
                    $"RMSE={rmse:F6} markers={markers}");
                Require(points.Length > 0 && slots <= manager.probeBudget && markers > 0 &&
                    points.All(p => p.history.count == 12 && float.IsFinite(p.position.sqrMagnitude)) &&
                    result.All(c => float.IsFinite(c.r+c.b+c.g)), label);
                return points.Length;
            }

            float Peak(Color c) => Mathf.Max(c.r, Mathf.Max(c.g,c.b));

            SSVGIManager.StaticProbe[] Active() => manager.ReadStaticProbesForValidation(camera)
                .Where(p => p.owner != 0).ToArray();

            void Render(int frames)
            {
                for (int i = 0; i < frames; i++)
                    RenderPipeline.SubmitRenderRequest(camera, request);
            }

            void Save(string name, Color[] colors)
            {
                var png = new Texture2D(Width, Height, TextureFormat.RGB24, false, true);
                try
                {
                    png.SetPixels(colors.Select(c => c.gamma).ToArray());
                    png.Apply(false, false);
                    File.WriteAllBytes(Output + name + ".png", png.EncodeToPNG());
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
