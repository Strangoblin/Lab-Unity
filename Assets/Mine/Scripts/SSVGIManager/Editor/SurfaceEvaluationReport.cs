using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Kernel = Mine.SSVGI.SSVGIManager.PointKernel;
using Sample = Mine.SSVGI.Editor.SurfaceEvaluator.Measurement;

namespace Mine.SSVGI.Editor
{
    /// <summary>在 Editor 内只读评估布局，生成自包含的表面误差图和 CSV。</summary>
    public static class SurfaceEvaluationReport
    {
        const string Root = "Assets/Mine/Scripts/SSVGIManager/";
        public const string Demo = Root+"Demo/SSVGI.asset";
        const int Seed = 35719;
        static readonly int[] Loss = { 0, 25, 50 };
        static readonly Kernel[] Kernels = { Kernel.WendlandC2, Kernel.Balanced };

        // The same columns drive the CSV and the interactive maps.
        [Serializable] sealed class Metric
        {
            public string key, label;
            public float limit;
            public bool liveOnly;
            [NonSerialized] public Func<Sample,float> read;
            public Metric(string key, string label, float limit, Func<Sample,float> read, bool liveOnly=false)
            {
                this.key=key; this.label=label; this.limit=limit; this.read=read; this.liveOnly=liveOnly;
            }
        }

        static readonly Metric[] Fields =
        {
            new("offset","加权中心偏移 · m",.10f,m=>m.offset,true),
            new("peak","最大单点占比",1,m=>m.peak,true),
            new("effective","有效贡献点数",5,m=>m.effective,true),
            new("candidates","查询候选数",16,m=>m.candidates),
            new("covered","半径内点数",10,m=>m.covered),
            new("live","可用点数",10,m=>m.live),
            new("constant","常数误差",1,m=>m.constant),
            new("rampX","X 渐变误差",.04f,m=>m.rampX),
            new("rampY","Y 渐变误差",.04f,m=>m.rampY),
            new("rampZ","Z 渐变误差",.04f,m=>m.rampZ),
            new("quadratic","二次场误差",.04f,m=>m.quadratic),
            new("step","X 阶跃误差",.5f,m=>m.step),
            new("gaussian","高斯亮区误差",.16f,m=>m.gaussian),
            new("low","长波误差",.12f,m=>m.low),
            new("high","短波误差",.3f,m=>m.high),
            new("sh","SH9 向量误差",.4f,m=>m.sh)
        };

        [Serializable] sealed class Run
        {
            public string kernel, values;
            public int loss, holes, missing, removed, dominant;
            public float[] mean, p95, rms;
        }

        [Serializable] sealed class Surface
        {
            public string name, locations, probes;
            public int count, points;
            public double area;
            public float radius;
            public Run[] runs;
        }

        [Serializable] sealed class Report
        {
            public Metric[] fields=Fields;
            public int seed=Seed, rays;
            public float longPeriod=SurfaceEvaluator.LongPeriod, shortPeriod=SurfaceEvaluator.ShortPeriod, sigma=SurfaceEvaluator.Sigma;
            public Surface[] surfaces;
        }

        [MenuItem("Tools/SSVGI/Evaluate Demo Surfaces")]
        static void EvaluateDemo()
        {
            string file=Generate();
            Debug.Log("SSVGI offline evaluation · "+file);
            EditorUtility.RevealInFinder(Path.GetFullPath(file));
        }

        public static string Generate(string assetPath=Demo, int sampleCount=8192, int rays=256)
        {
            var layouts=AssetDatabase.LoadAllAssetsAtPath(assetPath).OfType<VGIPointLayout>()
                .OrderBy(l=>l.mesh.name,StringComparer.Ordinal).ToArray();
            if (layouts.Length==0) throw new ArgumentException("No VGIPointLayout assets in "+assetPath);
            var report=new Report { rays=rays, surfaces=new Surface[layouts.Length] };
            var csv=new StringBuilder("mesh,points,radius,area,samples,kernel,loss_percent,removed,holes,no_live,dominant,metric,denominator,mean,rms,p95\n");
            for (int i=0; i<layouts.Length; i++)
                report.surfaces[i]=Measure(layouts[i],sampleCount,rays,csv);

            string path=$"tmp/sessions/{DateTime.Now:yyyy-MM-dd}-ssvgi-offline-{Guid.NewGuid():N}/output/";
            Directory.CreateDirectory(path);
            File.WriteAllText(path+"summary.csv",csv.ToString());
            var template=File.ReadAllText(Root+"Validation~/SurfaceReport.html");
            string json=JsonUtility.ToJson(report).Replace("<","\\u003c");
            File.WriteAllText(path+"index.html",template.Replace("__SURFACE_DATA__",json));
            return path+"index.html";
        }

        static string Pack(float[] values)
        {
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Little-endian float export");
            var bytes=new byte[values.Length*sizeof(float)];
            Buffer.BlockCopy(values,0,bytes,0,bytes.Length);
            return Convert.ToBase64String(bytes);
        }

        static Surface Measure(VGIPointLayout layout, int count, int rays, StringBuilder csv)
        {
            var evaluator=new SurfaceEvaluator(layout,count,rays);
            int n=layout.positions.Length;
            var order=Enumerable.Range(0,n).ToArray();
            var random=new System.Random(Seed);
            for (int i=n-1; i>0; i--)
            {
                int j=random.Next(i+1);
                (order[i],order[j])=(order[j],order[i]);
            }
            // Store each probe's removal rank so all loss levels are nested.
            var probes=new float[n*4];
            for (int rank=0; rank<n; rank++)
            {
                int id=order[rank];
                for (int k=0; k<3; k++) probes[id*4+k]=layout.positions[id][k];
                probes[id*4+3]=rank;
            }
            var surface=new Surface { name=layout.mesh.name, count=count, points=n, radius=layout.radius,
                area=evaluator.Area, probes=Pack(probes), runs=new Run[Loss.Length*Kernels.Length] };
            int index=0;
            foreach (int loss in Loss)
            {
                int removed=n*loss/100;
                var mask=new bool[n];
                for (int j=0; j<removed; j++) mask[order[j]]=true;
                foreach (var kernel in Kernels)
                {
                    var data=evaluator.Evaluate(kernel,mask);
                    if (surface.locations==null)
                    {
                        var xyz=new float[4*count];
                        for (int j=0; j<count; j++)
                        {
                            for (int k=0; k<3; k++) xyz[j*4+k]=data[j].position[k];
                            xyz[j*4+3]=data[j].triangle;
                        }
                        surface.locations=Pack(xyz);
                    }
                    var run=new Run {kernel=kernel.ToString(),loss=loss,removed=removed};
                    surface.runs[index++]=run;
                    Summarize(surface,run,data,csv);
                }
            }
            return surface;
        }

        static void Summarize(Surface surface, Run run, Sample[] data, StringBuilder csv)
        {
            run.holes=data.Count(m=>m.covered==0);
            run.missing=data.Count(m=>m.live==0);
            run.dominant=data.Count(m=>m.peak>.75f);
            int n=Fields.Length;
            run.mean=new float[n];
            run.p95=new float[n];
            run.rms=new float[n];
            var map=new float[data.Length*n];
            var ordered=new float[data.Length];
            string name="\""+surface.name.Replace("\"","\"\"")+"\"";
            for (int k=0; k<n; k++)
            {
                var field=Fields[k];
                double sum=0, squares=0;
                int valid=0;
                for (int i=0; i<data.Length; i++)
                {
                    if (field.liveOnly && data[i].live==0) { map[i*n+k]=-1; continue; }
                    float v=field.read(data[i]);
                    if (!float.IsFinite(v) || v<0) throw new InvalidDataException(surface.name+" "+field.key);
                    map[i*n+k]=ordered[valid++]=v;
                    sum+=v;
                    squares+=(double)v*v;
                }
                Array.Sort(ordered,0,valid);
                run.mean[k]=valid>0 ? (float)(sum/valid) : -1;
                run.rms[k]=valid>0 ? (float)Math.Sqrt(squares/valid) : -1;
                run.p95[k]=valid>0 ? ordered[(int)Math.Ceiling(valid*.95)-1] : -1;
                csv.AppendLine(FormattableString.Invariant($"{name},{surface.points},{surface.radius:R},{surface.area:R},{surface.count},{run.kernel},{run.loss},{run.removed},{run.holes},{run.missing},{run.dominant},{field.key},{valid},{run.mean[k]:R},{run.rms[k]:R},{run.p95[k]:R}"));
            }
            run.values=Pack(map);
        }
    }
}
