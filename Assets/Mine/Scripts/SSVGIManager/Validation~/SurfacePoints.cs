using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using Mine.SSVGI;
using Mode = Mine.SSVGI.SSVGIManager.DisplayMode;
using Kernel = Mine.SSVGI.SSVGIManager.PointKernel;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public static class Script
{
    const string Demo = "Assets/Mine/Scripts/SSVGIManager/Demo/";
    const int W = 1080, H = 720, Frames = 8;
    static readonly string Output = $"tmp/sessions/{DateTime.Now:yyyy-MM-dd}-ssvgi-{Guid.NewGuid():N}/output/";

    public static object Main()
    {
        Directory.CreateDirectory(Output);
        var preview = EditorSceneManager.OpenPreviewScene(Demo + "SSVGI.unity");
        var old = QualitySettings.renderPipeline;
        var active = RenderTexture.active;
        var target = new RenderTexture(W,H,24,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
        var readback = new Texture2D(W,H,TextureFormat.RGBAFloat,false,true);
        var report = new StringBuilder();
        try
        {
            QualitySettings.renderPipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(Demo + "SSVGI_Pipeline.asset");
            var objects = preview.GetRootGameObjects();
            var camera = objects.Select(o => o.GetComponent<Camera>()).Single(c => c);
            var manager = objects.Select(o => o.GetComponent<SSVGIManager>()).Single(m => m);
            var renderers = objects.SelectMany(o => o.GetComponentsInChildren<MeshRenderer>()).ToArray();
            if (renderers.Length!=10 || manager.receivers.Length!=10 || manager.pointLayouts.Length!=8 ||
                renderers.Any(r=>!r.sharedMaterial || !manager.receivers.Contains(r.GetComponent<MeshFilter>())))
                throw new Exception("Incomplete demo references");
            int slots = 0;
            foreach (var f in manager.receivers)
            {
                var layout = manager.pointLayouts.Single(l=>l.mesh==f.sharedMesh);
                if (!f.sharedMesh || layout.positions.Length!=layout.normals.Length || layout.radius<=0 ||
                    !f.sharedMesh.HasVertexAttribute(VertexAttribute.TexCoord3) || layout.table.Length<=layout.cells)
                    throw new Exception("Invalid layout for "+f.name);
                slots += layout.positions.Length;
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
            Save("screen",screen,3);
            var all = manager.receivers;
            var planes = all.Where(f=>f.name=="Plane A" || f.name=="Plane B").ToArray();
            manager.receivers = planes;
            var flatMask = Capture(Mode.PointCoverage);
            manager.receivers = all.Where(f=>planes.Contains(f) || f.name=="Fold" || f.name=="Wave").ToArray();
            if (planes.Length!=2 || manager.receivers.Length!=4) throw new Exception("Expected four test surfaces");
            var testMask = Capture(Mode.PointCoverage);
            manager.receivers = all;
            var coverage = Capture(Mode.PointCoverage);
            if (coverage.Count(c=>c.maxColorComponent>=.1f)<W*H/3) throw new Exception("Unexpected receiver coverage");
            Save("coverage",coverage);
            Save("dots",Capture(Mode.VertexDistribution));
            var layouts = planes.Select(f=>manager.pointLayouts.Single(l=>l.mesh==f.sharedMesh))
                .OrderBy(l=>l.mesh.name).ToArray();

            SSVGIManager.VertexHistory[] reference = null;
            Color[] Replay(Mode mode)
            {
                manager.ResetHistory();
                var result = Capture(mode,Frames);
                var history = manager.ReadHistoryForValidation(camera);
                if (history.Length != slots || history.Max(h=>h.count)!=Frames)
                    throw new Exception("Unexpected GI point history");
                if (reference == null)
                {
                    reference = history;
                    report.AppendLine($"{SystemInfo.graphicsDeviceType} {W}×{H} · {Frames} 帧 · {manager.SharedVertexCount} 个共享点 · {history.Count(h=>h.count>0)}/{slots} 个实例点有观测");
                }
                else if (!reference.SequenceEqual(history))
                    throw new Exception("Mismatched GI history for "+mode);
                return result;
            }

            foreach (var kernel in new[] { Kernel.WendlandC2, Kernel.Balanced })
            {
                manager.pointKernel = kernel;
                string prefix = kernel==Kernel.Balanced ? "" : "old-";
                var frag = Replay(Mode.FragOutput);
                var weights = Replay(Mode.PointWeights);
                var peaks = Replay(Mode.PeakWeight);
                report.AppendLine($"\n{kernel}");
                Save(prefix+"frag",frag,3);
                Save(prefix+"composite",Replay(Mode.VertexGI));
                Save(prefix+"peak",peaks);
                Save(prefix+"ramp",Ramp(layouts,report,kernel));
                MeasurePlanes(flatMask,screen,frag,report);
                var diff = new Color[W*H];
                var effective = new Color[W*H];
                var candidates = new Color[W*H];
                void Measure(string label, Color[] mask)
                {
                    int count=0, missing=0, low=0, dominant=0, holes=0;
                    double fetched=0, live=0, neff=0, peakSum=0, error=0, weakError=0, otherError=0;
                    for (int i=0;i<mask.Length;i++)
                    {
                        if (mask[i].maxColorComponent<.1f) continue;
                        if (mask[i].r>.85f && mask[i].g<.05f) holes++;
                        var w = weights[i];
                        float peak = peaks[i].r;
                        if (!float.IsFinite(w.b+peak) || w.r<1 || w.g>w.r || w.b>w.g+.01f ||
                            peak<0 || peak>1 || (w.g>0 && peak*w.b<.995f))
                            throw new Exception($"Invalid weight data at {i}: {w}, peak {peak}");
                        count++;
                        fetched += w.r;
                        live += w.g;
                        neff += w.b;
                        peakSum += peak;
                        double e = Math.Abs(screen[i].grayscale-frag[i].grayscale);
                        if (w.g<.5f) missing++;
                        else if (w.b<2) { low++; weakError+=e; }
                        else otherError+=e;
                        if (peak>.75f) dominant++;
                        error += e;
                        if (mask!=coverage) continue;
                        var d = screen[i]-frag[i];
                        diff[i] = new Color(Math.Abs(d.r),Math.Abs(d.g),Math.Abs(d.b));
                        effective[i] = w.g<.5f ? Color.red : w.b<2 ? new Color(1,.24f,.01f)
                            : w.b<4 ? new Color(.02f,.58f,.31f) : new Color(.04f,.31f,1);
                        candidates[i] = Color.Lerp(new Color(.01f,.04f,.10f),new Color(.11f,.88f,.78f),w.r/16);
                    }
                    int valid=count-missing;
                    if (valid<=0 || holes>0 || !double.IsFinite(error)) throw new Exception($"Coverage {holes}/{count} for {label}");
                    report.AppendLine($"{label} · 像素 {count} · 几何空洞 {holes} · 缺测 {missing} · 候选 {fetched/count:F2} · 有观测 {live/count:F2} · 有效 {neff/count:F2} · 线性灰度 MAE {error/count:F6}");
                    report.AppendLine($"  已观测像素中 · 有效不足 2 占 {low*100.0/valid:F1}% · 最大单点权重均值 {peakSum*100/valid:F1}% · 单点权重超过 75% 占 {dominant*100.0/valid:F1}%");
                    if (low>0 && valid>low)
                        report.AppendLine($"  有效不足 2 / 至少 2 的线性灰度 MAE {weakError/low:F6} / {otherError/(valid-low):F6}");
                }
                Measure("全场",coverage);
                Measure("四块测试面",testMask);
                Save(prefix+"error",diff,6);
                Save(prefix+"effective",effective);
                if (kernel==Kernel.Balanced) Save("candidates",candidates);
            }

            // In this isolated scene, remove one binding and ensure that raw vertices never replace it.
            var omitted = manager.pointLayouts.Single(l=>l.mesh.name=="Fold");
            manager.pointLayouts = manager.pointLayouts.Where(l=>l!=omitted).ToArray();
            Capture(Mode.VertexDistribution);
            if (manager.ActiveVertexCount != slots-omitted.positions.Length)
                throw new Exception("Unbound receiver fell back to render vertices");
            var html = new StringBuilder(@"<!doctype html><html lang='zh-CN'><meta charset='utf-8'>
<meta name='viewport' content='width=device-width,initial-scale=1'><title>SSVGI · 固定点位验证</title>
<style>body{margin:auto;width:94%;max-width:1440px;background:#101925;color:#effaff;font:16px/1.6 system-ui}
main{max-width:1080px;margin:auto}header{display:flex;align-items:center;gap:1em}input{flex:1;min-width:40px;accent-color:#74ecda}
#compare{position:relative;--cut:50%}#compare img+img{position:absolute;inset:0;clip-path:inset(0 0 0 var(--cut))}
#compare:after{content:'';position:absolute;inset:0 auto 0 var(--cut);border-left:1px solid #74ecda}
section{display:grid;gap:14px;grid-template-columns:1fr 1fr}figure{margin:0;background:#1d2d40;cursor:zoom-in}
figcaption{padding:.5em 1em}img{display:block;width:100%}figure:focus{grid-column:1/-1}pre{white-space:pre-wrap;color:#74ecda}
@media(max-width:800px){section{grid-template-columns:1fr}}</style><body><h1>SSVGI · 固定点位验证</h1>");
            html.Append(@"<main><p>拖动滑块对比第八帧的片元输出（显示增益 ×3）。下方各图可单击放大。</p>
<header>Wendland C2<input type='range' aria-label='片元输出分界' value='50'>Balanced</header><div id='compare'></div></main>");
            html.Append($"<pre>{report}</pre><p>亮度误差参考八帧屏幕输入均值。局部起伏衡量平滑程度，真实光照细节也会影响它。阶跃与渐变使用无噪声合成输入。</p><section>");
            void Image(string file,string title)
            {
                string data = Convert.ToBase64String(File.ReadAllBytes(Output+file+".png"));
                html.Append($"<figure tabindex='0'><figcaption>{title}</figcaption><img id='{file}' alt='{title}' src='data:image/png;base64,{data}'></figure>");
            }
            Image("base","基础光照");
            Image("screen","SSGI 输入 · 八帧平均 ×3");
            void Pair(string file,string title)
            {
                Image("old-"+file,"Wendland C2 · "+title);
                Image(file,"Balanced · "+title);
            }
            Pair("frag","片元输出 · 第八帧 ×3");
            Pair("composite","GI 合成");
            Pair("peak","最大单点权重 · 越亮越集中，黑色缺测或无接收面");
            Pair("effective","有效贡献点数 · 红色缺测，橙色低于 2，绿色 2 至 4，蓝色 4 以上");
            Pair("error","输入与输出的 RGB 绝对差 ×6");
            Pair("ramp","无噪声渐变 · 平面 A、B。红色偏高，蓝色偏低，满色为绝对偏差 ≥ 0.05");
            Image("dots","独立点位 · 青色有观测，橙色缺测");
            Image("candidates","查询候选数 · 深蓝到青色为 0 至 16");
            Image("coverage","半径内点数 · 红色为 0，橙色 1–2，绿色 3–6，蓝色 7–12，紫色 13 以上");
            html.Append(@"</section><script>
const compare = document.querySelector('#compare');
for (const id of ['old-frag','frag']) {
    const copy = document.getElementById(id).cloneNode();
    copy.removeAttribute('id');
    compare.append(copy);
}
document.querySelector('input').oninput = e => compare.style.setProperty('--cut',e.target.value+'%');
</script></body></html>");
            File.WriteAllText(Output+"index.html",html.ToString());
            File.WriteAllText(Output+"results.txt",report.ToString());
            return Output+"index.html\n"+report;
        }
        finally
        {
            RenderTexture.active = active;
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(readback);
            EditorSceneManager.ClosePreviewScene(preview);
            QualitySettings.renderPipeline = old;
        }
    }

    // A local second difference removes constant and linear lighting trends.
    static void MeasurePlanes(Color[] mask, Color[] screen, Color[] frag, StringBuilder report)
    {
        const int r = 6;
        bool Inside(int i) => mask[i].maxColorComponent>.1f;
        double sum=0, error=0;
        int count=0;
        for (int y=r; y<H-r; y++)
        for (int x=r; x<W-r; x++)
        {
            int i=y*W+x;
            if (!Inside(i) || !Inside(i-r) || !Inside(i+r) || !Inside(i-r*W) || !Inside(i+r*W)) continue;
            float mean=(frag[i-r].grayscale+frag[i+r].grayscale+frag[i-r*W].grayscale+frag[i+r*W].grayscale)*.25f;
            double d=frag[i].grayscale-mean;
            sum+=d*d;
            error+=Math.Abs(frag[i].grayscale-screen[i].grayscale);
            count++;
        }
        if (count==0 || !double.IsFinite(sum+error)) throw new Exception("Invalid plane measurements");
        report.AppendLine($"两平面内部 · {count} 像素 · {r} px 四邻域亮度起伏 RMS {Math.Sqrt(sum/count):F7} · 线性灰度 MAE {error/count:F6}");
    }

    // Evaluate the fixed point tables in object space. Assign exact linear samples
    // to every point, without projection, occlusion, temporal history or SSGI.
    static Color[] Ramp(VGIPointLayout[] planes, StringBuilder report, Kernel kernel)
    {
        var image = new Color[W*H];
        for (int k=0; k<planes.Length; k++)
        {
            var layout = planes[k];
            var box = layout.mesh.bounds;
            var vertices = layout.mesh.vertices;
            var uv = new List<Vector4>();
            layout.mesh.GetUVs(3,uv);
            if (vertices.Length!=6 || box.size.z>1e-5f) throw new Exception("Expected XY test plane");
            double mae=0, inner=0, stepError=0;
            int interior=0;
            for (int y=0;y<H;y++)
            for (int x=0;x<W/2;x++)
            {
                float s=(x+.5f)/(W/2), t=(y+.5f)/H;
                var p = box.min + Vector3.Scale(box.size,new Vector3(s,t,0));
                int list=-1;
                for (int i=0;i<6;i+=3)
                {
                    var a=vertices[i];
                    var u=vertices[i+1]-a;
                    var v=vertices[i+2]-a;
                    float det=Vector3.Cross(u,v).z;
                    float b=Vector3.Cross(p-a,v).z/det, c=Vector3.Cross(u,p-a).z/det;
                    if (b<0 || c<0 || b+c>1) continue;
                    int n=(int)uv[i].w, row=Math.Min(n-1,(int)(c*n)), col=Math.Min(n-1-row,(int)(b*n));
                    list=layout.table[(int)uv[i].z + row*(2*n+1-row)/2+col];
                    break;
                }
                if (list<0) throw new Exception("Outside both triangles");
                Vector3 sum=Vector3.zero, dx=Vector3.zero, dy=Vector3.zero;
                for (int j=1;j<=layout.table[list];j++)
                {
                    var point=layout.positions[layout.table[list+j]];
                    float q=Vector3.Distance(p,point)/layout.radius;
                    if (q>=1) continue;
                    float d=1-q, weight=kernel==Kernel.Balanced ? d*d*(2*q+1) : d*d*d*d*(4*q+1);
                    float value=(point.x-box.min.x)/box.size.x;
                    var contribution = weight*new Vector3(value,value>=.5f ? 1 : 0,1);
                    sum+=contribution;
                    dx+=contribution*((point.x-p.x)/layout.radius);
                    dy+=contribution*((point.y-p.y)/layout.radius);
                }
                if (sum.z<1e-7f) throw new Exception("Uncovered ramp");
                if (kernel==Kernel.Balanced)
                {
                    const float variance=5f/42;
                    var center=new Vector2(dx.z,dy.z)/sum.z;
                    var correction=center/Mathf.Sqrt(center.sqrMagnitude+variance*variance);
                    sum-=correction.x*dx+correction.y*dy;
                }
                if (!(sum.z>0) || sum.y<-.00001f || sum.y>sum.z+.00001f) throw new Exception("Invalid ramp weights");
                float delta=sum.x/sum.z-s;
                stepError+=Math.Abs(sum.y/sum.z-(s>=.5f ? 1 : 0));
                mae+=Math.Abs(delta);
                if (Mathf.Min(s,1-s)*box.size.x>layout.radius && Mathf.Min(t,1-t)*box.size.y>layout.radius)
                {
                    inner+=Math.Abs(delta);
                    interior++;
                }
                image[y*W+k*(W/2)+x]=Color.Lerp(new Color(.006f,.011f,.025f),
                    delta>0 ? new Color(1,.12f,.04f) : new Color(.03f,.35f,1),Mathf.Abs(delta)*20);
            }
            report.AppendLine($"{layout.mesh.name} · 0–1 线性渐变 MAE {mae/(W/2*H):F6} · 排除一圈支持半径后 {inner/interior:F6} · 中线阶跃 MAE {stepError/(W/2*H):F6}");
        }
        return image;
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
