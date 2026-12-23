using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using Mine.SSVGI;
using Mine.SSVGI.Editor;
using Sampling = Mine.SSVGI.Editor.SurfacePointBaker.Sampling;
using Mode = Mine.SSVGI.SSVGIManager.DisplayMode;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public static class Script
{
    const string Demo = "Assets/Mine/Scripts/SSVGIManager/Demo/";
    const int W = 1080, H = 720, Frames = 8;
    static readonly string Root = $"tmp/sessions/{DateTime.Now:yyyy-MM-dd}-pointlab-{Guid.NewGuid():N}/output/";
    static string Output;
    static readonly StringBuilder Report = new();
    static Color[] matchedInput;
    static readonly Color[][] sideInputs = new Color[2][];
    static readonly StringBuilder SideSummary = new();
    static readonly StringBuilder Summary = new();
    static readonly List<float> TransferErrors = new();

    public static object Main() => Run(false);
    public static object Coarse() => Run(true);

    public static object Compare()
    {
        var fine = Run(false);
        var coarse = Run(true);
        if (!File.ReadAllBytes(Root + "18/screen.png").SequenceEqual(File.ReadAllBytes(Root + "32/screen.png")))
            throw new Exception("Screen inputs differ");
        var html = new StringBuilder(@"<!doctype html><html lang='zh-CN'><meta charset='utf-8'>
<meta name='viewport' content='width=device-width,initial-scale=1'><title>PointLab · 静态 GI</title>
<style>
body{background:#0e1219;color:#ecf2fa;margin:3vw auto;width:94%;max-width:1620px;font:16px/1.6 system-ui}
h1{margin:.4em 0}h2{margin:1.6em 0 .25em;font-weight:550}p,pre{color:#abc0d6}b{color:#44e1ca}
section{display:grid;grid-template-columns:1fr 1fr;gap:1em}
figure{margin:0;background:#171f2b;overflow:hidden;border-radius:10px}
figcaption,summary{padding:.7em 1em}img{display:block;width:100%;height:auto}
summary{cursor:pointer}pre{overflow:auto;font-size:13px}details{margin-top:1em;background:#171f2b;padding:0 .5em}
@media(max-width:720px){section{grid-template-columns:1fr}body{font-size:14px}}
</style><body><b>SSVGI　 /　 POINT LAB</b><h1>静态表面采样与片元重建</h1>
<p>Metal　·　1080 × 720　·　固定相机。输入取前 8 帧平均，输出使用相同序列的第 8 帧点历史。两档独立烘焙，输入 PNG 一致。点击图片可放大。</p>
<style>figure:focus{grid-column:1/-1;outline:2px solid #44e1ca}figure{cursor:zoom-in}</style>");
        void Image(string id, string caption)
        {
            string data = Convert.ToBase64String(File.ReadAllBytes(Root + id + ".png"));
            html.Append($"<figure tabindex='0'><figcaption>{caption}</figcaption><img width='1080' height='720' alt='{caption}' src='data:image/png;base64,{data}'></figure>");
        }
        html.Append("<h2>同一机位的输入和输出</h2><section>");
        Image("18/screen", "SSGI 输入 · 显示增益 3×");
        Image("18/frag", "18 cm 片元 GI · 显示增益 3×");
        html.Append("</section><h2>采样点分布</h2><p>青色表示有观测，橙色表示缺测或已过期。18 cm 与 32 cm 为候选集上的目标间距。</p>");
        void Pair(string id, string caption)
        {
            html.Append("<section>");
            Image("18/" + id, "18 cm　·　" + caption);
            Image("32/" + id, "32 cm　·　" + caption);
            html.Append("</section>");
        }
        Pair("dots", "GI 点");
        html.Append("<h2>插值对比</h2>");
        Pair("frag", "片元 GI ×3");
        Pair("error", "与输入的 RGB 绝对差 ×3");
        html.Append("<h2>查找与覆盖</h2><p>红 0　·　橙 1–2　·　绿 3–6　·　蓝 7–12　·　紫 13 以上。黑色是背景。</p>");
        Pair("queries", "每个片元查询的候选点");
        Pair("coverage", "半径内的点");
        Pair("observed", "半径内有观测的点");
        html.Append("<h2>合成效果</h2><section>");
        Image("18/base", "基础光照");
        Image("18/composite", "18 cm　·　叠加 GI，强度 2.35");
        html.Append($"</section><details><summary>线性灰度误差、各物体采样和查询统计</summary><pre>{fine}\n{coarse}</pre></details></body></html>");
        File.WriteAllText(Root + "index.html", html.ToString());
        return Root + "index.html";
    }

    public static object Topology()
    {
        matchedInput = null;
        Array.Clear(sideInputs,0,sideInputs.Length);
        SideSummary.Clear();
        Summary.Clear();
        var results = new StringBuilder();
        var html = new StringBuilder(@"<!doctype html><html lang='zh-CN'><meta charset='utf-8'>
<meta name='viewport' content='width=device-width,initial-scale=1'><title>TopologyLab · 从网格生成 GI 点</title>
<style>
body{margin:3vw auto;width:94%;max-width:1600px;background:#0b131f;color:#eaf4ff;font:16px/1.6 system-ui}
b{color:#43e6c7}p{color:#b9c9dc}h2{margin:1.5em 0 .25em}section{display:grid;gap:14px;grid-template-columns:1fr 1fr}
figure{margin:0;overflow:hidden;border-radius:9px;background:#142539;cursor:zoom-in}
figcaption,summary{padding:.6em 1em}img{display:block;width:100%;height:auto}
figure:focus{grid-column:1/-1;outline:2px solid #43e6c7}pre{overflow:auto;font-size:13px}
table{width:100%;border-collapse:collapse;font-variant-numeric:tabular-nums}th,td{text-align:right;padding:.55em;border-bottom:1px solid #25435a}td:first-child,th:first-child{text-align:left;color:#43e6c7}
@media(max-width:720px){section{grid-template-columns:1fr}}</style><body>
<b>SSVGI　 /　 TOPOLOGY LAB</b><h1>网格如何决定 GI 点的位置</h1>
<p>所有图使用同一组测试网格。四个接收面从左至右为平面 A、折面、波面、平面 B，点预算为 64、136、104、64。两端平面仅改变对角线。点击图片可放大。</p>");
        var strategies = new[] {Sampling.Chord, Sampling.Geodesic, Sampling.Weighted, Sampling.Direct};
        foreach (var strategy in strategies)
        {
            results.AppendLine(Run(false, strategy).ToString());
            if (!File.ReadAllBytes(Root+"Chord/screen.png").SequenceEqual(File.ReadAllBytes(Output+"screen.png")))
                throw new Exception("SSGI input changed");
        }
        File.WriteAllText(Root + "comparison.txt", results.ToString());
        void Figure(string title, byte[] bytes)
        {
            html.Append($"<figure tabindex='0'><figcaption>{title}</figcaption><img alt='{title}' src='data:image/png;base64,{Convert.ToBase64String(bytes)}'></figure>");
        }
        void Image(string name, string title) => Figure(title,File.ReadAllBytes(Root+name+".png"));
        html.Append("<h2>同预算重建误差</h2><p>前两列是物体空间独立表面位置的 SH9 向量误差，按面积求均方根。MAE 为屏幕输入与片元输出的线性灰度平均绝对差。两项越低越好，量纲不同。覆盖缺失分别统计几何空洞和无有效历史的像素。</p>");
        html.Append("<table><tr><th>方法</th><th>折面 SH9</th><th>波面 SH9</th><th>MAE</th><th>覆盖缺失</th></tr>").Append(Summary).Append("</table>");
        html.Append("<h2>同一份点位 · 左右斜视复测</h2><p>预览相机左右平移 2.4 m 后看向原目标。每次清空历史，再采集八帧。每列独立核对四组输入。</p>");
        html.Append("<table><tr><th>方法</th><th>左视 MAE</th><th>覆盖缺失</th><th>右视 MAE</th><th>覆盖缺失</th></tr>").Append(SideSummary).Append("</table>");
        html.Append("<h2>固定机位 · 屏幕输入与重建</h2><p>1080 × 720，Metal。四组输入的浮点回读逐像素一致。输入为前八帧均值，片元输出用第八帧历史。只显示四块接收面，增益均为 3 倍。</p><section>");
        Image("Direct/input","SSGI 输入");
        Image("Direct/frag","Direct · 直接生成");
        Image("Geodesic/frag","Geodesic · 细分");
        Image("Weighted/frag","Weighted · 加权细分");
        html.Append("</section><h2>折面 · 沿截面弧长展开</h2><p>中央为凹槽底部。A 青、B 橙、C 白。距离从暗到亮，权重从蓝到橙。区域图中的白点是最后选出的表面代表点。展开只用于读图。</p><section>");
        foreach (var mode in new[] {Sampling.Direct,Sampling.Geodesic,Sampling.Weighted})
        {
            var layout = TopologyLab.Generate(1,mode,out var trace);
            try
            {
                void Map(TopologyInspector.Layer layer, string label)
                {
                    var map = TopologyInspector.Plot(1,layer,trace,layout.positions);
                    try { Figure(label,map.EncodeToPNG()); }
                    finally { UnityEngine.Object.DestroyImmediate(map); }
                }
                if (mode == Sampling.Direct)
                {
                    Map(TopologyInspector.Layer.Importance,"Direct · SH9 初始权重，蓝至橙为 1 至 1.75");
                    Map(TopologyInspector.Layer.Confidence,"Direct · 两组射线的一致性，越亮越高");
                    Map(TopologyInspector.Layer.Order,"Direct · 生成顺序，由青到橙");
                    Map(TopologyInspector.Layer.Residual,"Direct · SH9 残差，红色为 0.35 以上");
                    Map(TopologyInspector.Layer.Points,"Direct · 136 点");
                    Map(TopologyInspector.Layer.Distance,"Direct · 到最近 GI 点的表面距离");
                }
                else if (mode == Sampling.Geodesic)
                {
                    Map(TopologyInspector.Layer.Mesh,"原始网格");
                    Map(TopologyInspector.Layer.Paths,"普通图距离 · 三条特征路径");
                    Map(TopologyInspector.Layer.FinalRegions,"普通图距离 · 最终分区");
                    Map(TopologyInspector.Layer.Points,"普通图距离 · 136 点");
                }
                else
                {
                    Map(TopologyInspector.Layer.Importance,"加权 · 法线变化与内凹权重");
                    Map(TopologyInspector.Layer.Paths,"加权 · 三条特征路径");
                    Map(TopologyInspector.Layer.Distance,"到三个初始特征点的最近加权距离");
                    Map(TopologyInspector.Layer.InitialRegions,"三个初始区域");
                    Map(TopologyInspector.Layer.Order,"区域细分顺序 · 由青到橙");
                    Map(TopologyInspector.Layer.FinalRegions,"加权 · 最终分区与 136 点");
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(layout.mesh); UnityEngine.Object.DestroyImmediate(layout); }
        }
        html.Append("</section><h2>相同预算 · 四种方法</h2><p>青色点有观测，橙色点缺测。绝对差显示增益 3 倍。覆盖数图中红为 0，橙为 1–2，绿为 3–6，蓝为 7–12，紫为 13 以上。</p>");
        foreach (var mode in strategies)
        {
            html.Append($"<h3>{mode}</h3><section>");
            Image(mode+"/dots","点位与可见性");
            Image(mode+"/error","与 SSGI 的 RGB 绝对差");
            Image(mode+"/coverage","几何覆盖数");
            Image(mode+"/observed","有观测的点数");
            Image(mode+"/left","左侧机位 · 片元输出");
            Image(mode+"/right","右侧机位 · 片元输出");
            html.Append("</section>");
        }
        html.Append($"<h2>原始统计</h2><pre>{results}</pre></body></html>");
        File.WriteAllText(Root+"index.html",html.ToString());
        return results.ToString();
    }

    static void PrepareTopology(SSVGIManager manager, Sampling strategy, List<VGIPointLayout> temporary)
    {
        var receivers = new List<MeshFilter>();
        TransferErrors.Clear();
        for (int i = 0; i < TopologyLab.Names.Length; i++)
        {
            var filter = manager.receivers.Single(f=>f.name == TopologyLab.Names[i]);
            var layout = TopologyLab.Generate(i, strategy, out var trace);
            temporary.Add(layout);
            if (layout.positions.Length != TopologyLab.Budget[i]) throw new Exception("Budget mismatch");
            if (strategy==Sampling.Direct)
            {
                int prefix = TopologyLab.Budget[i]/2;
                var lower = TopologyLab.Generate(i,strategy,prefix,out _);
                try
                {
                    if (!lower.positions.SequenceEqual(layout.positions.Take(prefix)) ||
                        !lower.normals.SequenceEqual(layout.normals.Take(prefix)))
                        throw new Exception("Unstable LOD prefix");
                    Report.AppendLine($"{filter.name} prefix {prefix} exact, integration sites {trace.nodes.Length}, avg confidence {trace.confidence.Average():F3}, peak density {trace.importance.Max():F2}, peak distance {trace.maxRadius:F3}");
                }
                finally { UnityEngine.Object.DestroyImmediate(lower.mesh); UnityEngine.Object.DestroyImmediate(lower); }
            }
            else if (trace != null)
            {
                if (trace.landmarks.Distinct().Count() != 3 || trace.owner.Distinct().Count() != layout.positions.Length)
                    throw new Exception("Invalid seed partition");
                Report.AppendLine($"{filter.name} ABC {string.Join(",",trace.landmarks)} AB cost {trace.diameter:F3}, refined {trace.nodes.Length}, peak density {trace.importance.Max():F2}");
            }
            float rms = SurfacePointBaker.TransferError(layout);
            if (!float.IsFinite(rms) || ((i==0 || i==3) && rms>.0001f)) throw new Exception("Bad SH9 reference");
            TransferErrors.Add(rms);
            Report.AppendLine($"{filter.name} held-out SH9 RMS {rms:F7}");
            if (strategy == Sampling.Weighted)
            {
                var saved = manager.pointLayouts.Single(a=>a.mesh == filter.sharedMesh);
                var oldCoords = new List<Vector4>();
                var newCoords = new List<Vector4>();
                saved.mesh.GetUVs(3,oldCoords);
                layout.mesh.GetUVs(3,newCoords);
                if (!saved.positions.SequenceEqual(layout.positions) || !saved.table.SequenceEqual(layout.table) ||
                    !oldCoords.SequenceEqual(newCoords))
                    throw new Exception("Baked asset and regenerated graph differ on " + filter.name);
            }
            else filter.sharedMesh = layout.mesh;
            receivers.Add(filter);
        }
        manager.receivers = receivers.ToArray();
        if (strategy != Sampling.Weighted) manager.pointLayouts = temporary.ToArray();
    }

    static object Run(bool coarse, Sampling? strategy = null)
    {
        Report.Clear();
        Output = Root + (strategy.HasValue ? strategy.Value + "/" : coarse ? "32/" : "18/");
        var temporary = new List<VGIPointLayout>();
        Directory.CreateDirectory(Output);
        var preview = EditorSceneManager.OpenPreviewScene(Demo + (strategy.HasValue ? "TopologyLab.unity" : "PointLab.unity"));
        var old = QualitySettings.renderPipeline;
        var active = RenderTexture.active;
        var target = new RenderTexture(W, H, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        var readback = new Texture2D(W, H, TextureFormat.RGBAFloat, false, true);
        try
        {
            QualitySettings.renderPipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(Demo + "SSVGI_Pipeline.asset");
            var objects = preview.GetRootGameObjects();
            var camera = objects.Select(o => o.GetComponent<Camera>()).Single(c => c);
            var manager = objects.Select(o => o.GetComponent<SSVGIManager>()).Single(m => m);
            if (strategy.HasValue) PrepareTopology(manager,strategy.Value,temporary);
            if (coarse)
            {
                foreach (var layout in manager.pointLayouts)
                {
                    var reduced = Mine.SSVGI.Editor.SurfacePointBaker.Bake(layout.mesh, Vector3.one, .32f, layout.mesh.name);
                    temporary.Add(reduced);
                    if (!layout.mesh.vertices.SequenceEqual(reduced.mesh.vertices))
                        throw new Exception("Receiver geometry changed in density comparison.");
                    // A second normalization of the source normals changes a few Metal trace samples.
                    reduced.mesh.normals = layout.mesh.normals;
                    foreach (var receiver in manager.receivers)
                        if (receiver.sharedMesh == layout.mesh) receiver.sharedMesh = reduced.mesh;
                }
                manager.pointLayouts = temporary.ToArray();
            }
            camera.scene = preview;
            camera.overrideSceneCullingMask = EditorSceneManager.GetSceneCullingMask(preview);
            camera.aspect = W / (float)H;
            camera.GetUniversalAdditionalCameraData().SetRenderer(0);
            manager.StepSecondsOverride = 1f / 60;
            manager.vertexUpdateRate = SSVGIManager.VertexUpdateRate.EveryFrame;
            manager.input = SSVGIManager.InputMode.DiffuseGI;
            target.Create();
            var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
            if (!RenderPipeline.SupportsRenderRequest(camera, request)) throw new Exception("No camera request");
            Report.AppendLine($"{Output} {SystemInfo.graphicsDeviceType} {W}x{H}, {Frames} frames, radius {manager.pointLayouts[0].radius:F3} m");
            foreach (var layout in strategy.HasValue ? temporary.ToArray() : manager.pointLayouts)
                Check(layout, strategy);

            Color[] Capture(Mode mode, int frames = 1, bool average = false)
            {
                manager.display = mode;
                var result = new Color[W * H];
                for (int frame = 0; frame < frames; frame++)
                {
                    RenderPipeline.SubmitRenderRequest(camera, request);
                    if (!average && frame < frames - 1) continue;
                    RenderTexture.active = target;
                    readback.ReadPixels(new Rect(0, 0, W, H), 0, 0, false);
                    RenderTexture.active = active;
                    var pixels = readback.GetPixels();
                    if (!average) return pixels;
                    for (int i = 0; i < pixels.Length; i++) result[i] += pixels[i] / frames;
                }
                return result;
            }

            Save("base", Capture(Mode.BaseOnly, 2));
            manager.ResetHistory();
            var screen = Capture(Mode.ScreenInput, Frames, true);
            if (strategy.HasValue)
            {
                if (matchedInput==null) matchedInput=screen;
                else if (!matchedInput.SequenceEqual(screen)) throw new Exception("Float SSGI input changed");
            }
            manager.ResetHistory();
            var frag = Capture(Mode.FragOutput, Frames);
            Save("screen", screen, 3);
            Save("frag", frag, 3);
            var history = manager.ReadHistoryForValidation(camera);
            int offset = 0;
            foreach (var receiver in manager.receivers)
            {
                var layout = manager.pointLayouts.Single(a => a.mesh == receiver.sharedMesh);
                int n = layout.positions.Length;
                int seen = history.Skip(offset).Take(n).Count(h => h.count > 0);
                Report.AppendLine($"{receiver.name} observed {seen}/{n}");
                if (seen == 0) throw new Exception("No samples on " + receiver.name);
                offset += n;
            }
            if (history.Length != offset || history.Max(h => h.count) != Frames)
                throw new Exception("Unexpected frame/point count");
            Report.AppendLine($"History {offset}, shared {manager.SharedVertexCount}, observed {history.Count(h=>h.count>0)}");
            Save("dots", Capture(Mode.VertexDistribution));
            Save("queries", Capture(Mode.CandidateCount));
            var coverage = Capture(Mode.PointCoverage);
            var observed = Capture(Mode.ObservedCoverage);
            Save("coverage", coverage);
            Save("observed", observed);
            Save("composite", Capture(Mode.VertexGI, 16));
            bool Red(Color c) => c.r > .85f && c.g < .05f;
            int visible = 0, holes = 0, missing = 0;
            double input = 0, output = 0, error = 0;
            var difference = new Color[W * H];
            for (int i = 0; i < coverage.Length; i++)
            {
                if (coverage[i].maxColorComponent < .1f) continue;
                visible++;
                if (Red(coverage[i])) holes++;
                if (Red(observed[i])) missing++;
                float a = screen[i].grayscale, b = frag[i].grayscale;
                input += a;
                output += b;
                error += Math.Abs(a - b);
                var d = screen[i] - frag[i];
                difference[i] = new Color(Math.Abs(d.r), Math.Abs(d.g), Math.Abs(d.b));
            }
            Save("error", difference, 3);
            Report.AppendLine($"Visible {visible}, geometric holes {holes}, no observation {missing}");
            Report.AppendLine($"Linear grayscale mean input {input/visible:F6}, output {output/visible:F6}, MAE {error/visible:F6}");
            if (strategy.HasValue)
            {
                Summary.Append($"<tr><td>{strategy}</td><td>{TransferErrors[1]:F5}</td><td>{TransferErrors[2]:F5}</td><td>{error/visible:F6}</td><td>{holes} / {missing}</td></tr>");
                Save("input",screen.Select((color,i)=>coverage[i].maxColorComponent > .1f ? color : Color.black).ToArray(),3);
                var all = manager.receivers;
                foreach (var receiver in all)
                {
                    manager.receivers = new[] { receiver };
                    var mask = Capture(Mode.PointCoverage);
                    double e = 0;
                    int count = 0;
                    for (int i = 0; i < mask.Length; i++)
                        if (mask[i].maxColorComponent > .1f)
                        {
                            count++;
                            e += Math.Abs(screen[i].grayscale - frag[i].grayscale);
                        }
                    if (count == 0) throw new Exception("Missing receiver mask");
                    Report.AppendLine($"{receiver.name} pixels {count}, MAE {e/count:F6}");
                }
                manager.receivers = all;
                // This is the isolated preview camera. Keep the same in-memory bake across poses.
                var origin = camera.transform.position;
                var aim = origin+camera.transform.forward*11.2f;
                SideSummary.Append($"<tr><td>{strategy}</td>");
                for (int side=0;side<2;side++)
                {
                    string label = side==0 ? "left" : "right";
                    camera.transform.position = origin+Vector3.right*(side==0 ? -2.4f : 2.4f);
                    camera.transform.LookAt(aim);
                    manager.ResetHistory();
                    var source = Capture(Mode.ScreenInput,Frames,true);
                    if (sideInputs[side]==null) sideInputs[side]=source;
                    else if (!sideInputs[side].SequenceEqual(source)) throw new Exception("SSGI mismatch at "+label);
                    manager.ResetHistory();
                    var result = Capture(Mode.FragOutput,Frames);
                    var mask = Capture(Mode.PointCoverage);
                    var seen = Capture(Mode.ObservedCoverage);
                    int count=0, empty=0, unseen=0;
                    double mae=0;
                    for (int i=0;i<mask.Length;i++)
                    {
                        if (mask[i].maxColorComponent<.1f) continue;
                        count++;
                        if (Red(mask[i])) empty++;
                        if (Red(seen[i])) unseen++;
                        mae+=Math.Abs(source[i].grayscale-result[i].grayscale);
                    }
                    if (count<W*H/12 || empty>0) throw new Exception($"Invalid {label} coverage {empty}/{count}");
                    Save(label,result,3);
                    Save(label+"-input",source,3);
                    Report.AppendLine($"{label} pixels {count}, geometric holes {empty}, no observation {unseen}, MAE {mae/count:F6}");
                    SideSummary.Append($"<td>{mae/count:F6}</td><td>{empty} / {unseen}</td>");
                }
                SideSummary.Append("</tr>");
            }
            File.WriteAllText(Output + "results.txt", Report.ToString());
            if (visible < W * H / (strategy.HasValue ? 12 : 3) || holes != 0 || !(input > 0 && output > 0))
                throw new Exception(Report.ToString());
            return Report.ToString();
        }
        finally
        {
            RenderTexture.active = active;
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(readback);
            EditorSceneManager.ClosePreviewScene(preview);
            foreach (var layout in temporary)
            {
                UnityEngine.Object.DestroyImmediate(layout.mesh);
                UnityEngine.Object.DestroyImmediate(layout);
            }
            QualitySettings.renderPipeline = old;
        }
    }

    // Independent samples include triangle vertices, both sides of seams and cell boundaries.
    static void Check(VGIPointLayout layout, Sampling? strategy)
    {
        var vertices = layout.mesh.vertices;
        var uv = new List<Vector4>();
        layout.mesh.GetUVs(3, uv);
        int tests = 0, total = 0, accepted = 0, max = 0, min = int.MaxValue;
        float worst = 0;
        int crossGap = 0, inside = 0;
        for (int k = 0; k < vertices.Length; k += 3)
        {
            int n = (int)uv[k].w, steps = 2 * n;
            for (int y = 0; y <= steps; y++)
            for (int x = 0; x <= steps - y; x++)
            {
                var p = vertices[k] + ((vertices[k+1] - vertices[k]) * x + (vertices[k+2] - vertices[k]) * y) / steps;
                int row = Math.Min(n-1, y/2), col = Math.Min(n-1-row, x/2);
                int start = layout.table[(int)uv[k].z + row * (2*n + 1-row)/2 + col];
                int count = layout.table[start];
                int used = 0;
                float nearest = float.PositiveInfinity;
                for (int j = 1; j <= count; j++)
                {
                    var sample = layout.positions[layout.table[start+j]];
                    float d = Vector3.Distance(p, sample);
                    // The two walls are 20 cm apart. At z <= 0, the only connecting bend is outside the ball.
                    if (layout.mesh.name == "Fold" && p.z <= 0 && Mathf.Abs(Mathf.Abs(p.x)-.1f)<.001f &&
                        sample.x * p.x < 0 && d < layout.radius) crossGap++;
                    nearest = Mathf.Min(nearest, d);
                    if (d < layout.radius) used++;
                }
                tests++;
                if (layout.mesh.name == "Fold" && p.z <= 0 && Mathf.Abs(Mathf.Abs(p.x)-.1f)<.001f) inside++;
                total += count;
                accepted += used;
                min = Math.Min(min, used);
                max = Math.Max(max, count);
                worst = Mathf.Max(worst, nearest);
            }
        }
        Report.AppendLine($"{layout.mesh.name}: {layout.patches} patches, {tests} tests, candidates avg {(float)total/tests:F2} max {max}, support avg {(float)accepted/tests:F2} min {min}, max nearest {worst:F3} m");
        if (layout.mesh.name == "Fold")
        {
            int bend = layout.positions.Count(p=>p.z > .26f);
            Report.AppendLine($"Fold gap tests {inside}, cross-gap contributions {crossGap}, bend points {bend}");
            if (inside == 0 || (strategy == Sampling.Chord ? crossGap == 0 : crossGap > 0))
                throw new Exception(Report.ToString());
        }
        if (min < 1) throw new Exception(Report.ToString());
    }

    static void Save(string name, Color[] pixels, float gain = 1)
    {
        var png = new Texture2D(W, H, TextureFormat.RGB24, false, true);
        try
        {
            png.SetPixels(pixels.Select(c => (c * gain).gamma).ToArray());
            png.Apply(false, false);
            File.WriteAllBytes(Output + name + ".png", png.EncodeToPNG());
        }
        finally { UnityEngine.Object.DestroyImmediate(png); }
    }
}
