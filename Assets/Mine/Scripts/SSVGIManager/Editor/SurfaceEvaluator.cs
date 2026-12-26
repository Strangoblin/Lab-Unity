using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using Kernel = Mine.SSVGI.SSVGIManager.PointKernel;

namespace Mine.SSVGI.Editor
{
    /// <summary>离线评估一个固定点布局。所有核和观测掩码共享表面位置及参考信号。</summary>
    public sealed partial class SurfaceEvaluator
    {
        public const float LongPeriod = 1.2f, ShortPeriod = .45f, Sigma = .22f;
        public readonly int Rays;
        public readonly double Area;

        public struct Measurement
        {
            public Vector3 position;
            public int triangle, candidates, covered, live;
            public float effective, peak, offset, constant, rampX, rampY, rampZ;
            public float quadratic, step, gaussian, low, high, sh;
        }

        sealed class Face
        {
            public Vector3 a,b,c,na,nb,nc;
            public Vector4 ua,ub,uc;
            public Vector3 U => b-a;
            public Vector3 V => c-a;
        }

        struct Location
        {
            public int triangle, list;
            public Vector3 p, normal;
            public Signals truth;
        }

        readonly Bounds bounds;
        readonly Vector3[] points;
        readonly int[] table;
        readonly float invRadius;
        readonly Location[] samples;
        readonly Signals[] probes;
        readonly Vector3[] centers = new Vector3[8];
        readonly SelfTransfer tracer;
        readonly int maxList;

        public SurfaceEvaluator(VGIPointLayout layout, int sampleCount = 8192, int rays = 256)
        {
            if (sampleCount<8 || rays<1) throw new ArgumentOutOfRangeException("Need at least 8 samples and 1 ray");
            if (!layout || !layout.mesh || !layout.mesh.isReadable || layout.positions==null ||
                layout.positions.Length==0 || layout.normals?.Length!=layout.positions.Length ||
                !(layout.radius>0) || !float.IsFinite(layout.radius) || layout.table==null)
                throw new ArgumentException("Invalid GI layout or unreadable mesh");
            Rays = rays;
            invRadius = 1f/layout.radius;
            points = (Vector3[])layout.positions.Clone();
            table = (int[])layout.table.Clone();
            var faces = ReadFaces(layout.mesh);
            bounds = layout.mesh.bounds;
            double area = 0;
            var ends = new double[faces.Length];
            for (int i=0; i<faces.Length; i++)
            {
                var f = faces[i];
                area += .5*Vector3.Cross(f.U,f.V).magnitude;
                ends[i] = area;
            }
            if (!(area>0) || !double.IsFinite(area)) throw new ArgumentException("Invalid mesh area");
            Area = area;
            maxList = ValidateLists(faces);
            samples = new Location[sampleCount];
            for (int i=0; i<sampleCount; i++)
                samples[i] = Locate(faces,ends,(i+.5)/sampleCount,Halton(i+1,2),Halton(i+1,3));
            // Keep the test signal fixed even when the evaluation density changes.
            var random = new System.Random(7351);
            for (int i=0; i<centers.Length; i++)
                centers[i] = Locate(faces,ends,random.NextDouble(),(float)random.NextDouble(),(float)random.NextDouble()).p;

            tracer = new SelfTransfer(faces,rays);
            probes = new Signals[points.Length];
            for (int i=0; i<points.Length; i++)
                probes[i] = SampleSignals(points[i],Unit(layout.normals[i]));
            // Only managed snapshots and read-only geometry are used by the workers.
            Parallel.For(0,samples.Length,i=>
            {
                ref var s = ref samples[i];
                s.truth = SampleSignals(s.p,s.normal,faces[s.triangle]);
            });
        }

        // ── 按实际索引和 TEXCOORD3 查询，不要求三角形按顶点顺序存储 ──
        static Vector3 Unit(Vector3 n)
        {
            if (!(n.sqrMagnitude>1e-10f) || !float.IsFinite(n.sqrMagnitude))
                throw new ArgumentException("Invalid surface normal");
            return n.normalized;
        }

        static Face[] ReadFaces(Mesh mesh)
        {
            var v = mesh.vertices;
            var normals = mesh.normals;
            var uv = new List<Vector4>();
            mesh.GetUVs(3,uv);
            if (mesh.subMeshCount!=1 || mesh.GetTopology(0)!=MeshTopology.Triangles ||
                normals.Length!=v.Length || uv.Count!=v.Length)
                throw new ArgumentException("Expected one triangle submesh with normals and TEXCOORD3");
            var indices = mesh.triangles;
            var faces = new Face[indices.Length/3];
            for (int i=0; i<faces.Length; i++)
            {
                int a=indices[i*3], b=indices[i*3+1], c=indices[i*3+2];
                faces[i] = new Face { a=v[a], b=v[b], c=v[c], na=normals[a], nb=normals[b], nc=normals[c],
                    ua=uv[a], ub=uv[b], uc=uv[c] };
            }
            return faces;
        }

        int ValidateLists(Face[] faces)
        {
            int longest=0;
            var seen = new HashSet<int>();
            var ids = new HashSet<int>();
            foreach (var f in faces)
            {
                int start=(int)f.ua.z, n=(int)f.ua.w;
                if (start<0 || n<=0 || start!=f.ua.z || n!=f.ua.w ||
                    f.ub.z!=start || f.uc.z!=start || f.ub.w!=n || f.uc.w!=n ||
                    start+(long)n*(n+1L)/2>table.Length)
                    throw new ArgumentException("Invalid triangle query range");
                int end=start+(int)((long)n*(n+1L)/2);
                for (int i=start; i<end; i++)
                {
                    int at=table[i];
                    if (!seen.Add(at)) continue;
                    if ((uint)at>=table.Length || table[at]<0 || table[at]>=table.Length-at)
                        throw new ArgumentException("Invalid candidate list");
                    longest=Math.Max(longest,table[at]);
                    ids.Clear();
                    for (int j=1; j<=table[at]; j++)
                    {
                        int id=table[at+j];
                        if ((uint)id>=points.Length || !ids.Add(id))
                            throw new ArgumentException("Invalid or repeated probe index");
                    }
                }
            }
            return longest;
        }

        static float Halton(int i, int radix)
        {
            float value=0, factor=1;
            while (i>0)
            {
                factor/=radix;
                value+=factor*(i%radix);
                i/=radix;
            }
            return value;
        }

        Location Locate(Face[] faces, double[] ends, double areaFraction, float u, float v)
        {
            int index = Array.BinarySearch(ends,areaFraction*Area);
            if (index<0) index=~index;
            var f=faces[index];
            if (u+v>1) { u=1-u; v=1-v; }
            var uv=f.ua*(1-u-v)+f.ub*u+f.uc*v;
            int n=(int)f.ua.w;
            int y=Mathf.Clamp(Mathf.FloorToInt(uv.y*n),0,n-1);
            int x=Mathf.Clamp(Mathf.FloorToInt(uv.x*n),0,n-1-y);
            return new Location {
                triangle=index, p=f.a+f.U*u+f.V*v, normal=Unit(f.na*(1-u-v)+f.nb*u+f.nc*v),
                list=table[(int)f.ua.z+y*(2*n+1-y)/2+x]
            };
        }

        // ── 显式计算每个点的最终权重，独立核对片元的一阶矩实现 ──
        public Measurement[] Evaluate(Kernel kernel, bool[] missing = null)
        {
            if (missing!=null && missing.Length!=points.Length) throw new ArgumentException("Mask size mismatch");
            if (kernel!=Kernel.WendlandC2 && kernel!=Kernel.Balanced) throw new ArgumentOutOfRangeException(nameof(kernel));
            var result=new Measurement[samples.Length];
            var weights=new float[maxList];
            var signals=new float[SignalCount];
            for (int i=0; i<samples.Length; i++)
            {
                var s=samples[i];
                var m=new Measurement { position=s.p, triangle=s.triangle, candidates=table[s.list] };
                float total=0;
                Vector3 center=default;
                for (int j=0; j<m.candidates; j++)
                {
                    weights[j]=0;
                    int id=table[s.list+1+j];
                    Vector3 delta=points[id]-s.p;
                    float q=delta.magnitude*invRadius;
                    if (q>=1) continue;
                    m.covered++;
                    if (missing!=null && missing[id]) continue;
                    m.live++;
                    float d=1-q;
                    float w=kernel==Kernel.Balanced ? d*d*(1+2*q) : d*d*d*d*(1+4*q);
                    weights[j]=w;
                    total+=w;
                    center+=delta*(invRadius*w);
                }

                Vector3 correction=default;
                if (kernel==Kernel.Balanced)
                {
                    const float variance=5f/42;
                    center/=Mathf.Max(total,1e-20f);
                    correction=center/Mathf.Sqrt(center.sqrMagnitude+variance*variance);
                }
                Array.Clear(signals,0,signals.Length);
                Vector3 moment=default;
                Transfer sh=default;
                double square=0;
                total=0;
                for (int j=0; j<m.candidates; j++)
                {
                    if (weights[j]==0) continue;
                    int id=table[s.list+1+j];
                    var delta=points[id]-s.p;
                    float w=weights[j]*(1-Vector3.Dot(delta*invRadius,correction));
                    if (!(w>0)) throw new InvalidOperationException("Invalid corrected weight");
                    total+=w;
                    square+=(double)w*w;
                    m.peak=Mathf.Max(m.peak,w);
                    moment+=delta*w;
                    sh+=probes[id].transfer*w;
                    for (int t=0; t<signals.Length; t++) signals[t]+=w*probes[id].values[t];
                }
                if (m.live>0)
                {
                    m.effective=(float)((double)total*total/square);
                    m.peak/=total;
                    m.offset=moment.magnitude/total;
                }
                // No support returns black, including in the error metrics.
                float scale=1/Mathf.Max(total,1e-7f);
                m.constant=Mathf.Abs(1-total*scale);
                m.sh=s.truth.transfer.Error(sh*scale);
                for (int t=0; t<signals.Length; t++) signals[t]=Mathf.Abs(signals[t]*scale-s.truth.values[t]);
                m.rampX=signals[0]; m.rampY=signals[1]; m.rampZ=signals[2];
                m.quadratic=signals[3]; m.step=signals[4]; m.gaussian=signals[5];
                for (int t=0; t<Directions.Length; t++)
                {
                    m.low+=signals[6+t]/Directions.Length;
                    m.high+=signals[12+t]/Directions.Length;
                }
                result[i]=m;
            }
            return result;
        }
    }
}
