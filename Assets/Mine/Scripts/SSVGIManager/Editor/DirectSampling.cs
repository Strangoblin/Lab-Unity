using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Mine.SSVGI.Editor
{
    public static partial class SurfacePointBaker
    {
        // A shared-edge crossing graph approximates surface distances. Its nodes never
        // become GI candidates. Paths inside each original triangle are straight segments.
        sealed class DirectSampler
        {
            sealed class Crossing
            {
                public int id;
                public Vector3 p;
                public int a, b;
                public float nearest = float.PositiveInfinity, local;
                public int stamp = -1;
            }

            sealed class Integral
            {
                public int face, owner;
                public Sample sample;
                public Bounds cell;
                public Transfer reference, sum;
                public float area, confidence, importance, mass, error;
                public float nearest = float.PositiveInfinity;
                public float Score => nearest * (importance + confidence*Mathf.Min(.55f,1.6f*error));
            }

            sealed class Triangle
            {
                public Face face;
                public readonly List<Crossing> edges = new();
                public readonly List<Integral> samples = new();
                public readonly List<Vector3> sources = new();
                public readonly Support support = new();

                public float Distance(Vector3 p)
                {
                    float d = float.PositiveInfinity;
                    foreach (var source in sources) d = Mathf.Min(d,Vector3.Distance(p,source));
                    foreach (var e in edges) d = Mathf.Min(d,e.nearest+Vector3.Distance(p,e.p));
                    return d;
                }

                // Closest point in the closed triangle, with barycentric shading normal.
                public Sample Project(Vector3 p)
                {
                    var f = face;
                    var a = f.a.p;
                    var u = f.U;
                    var v = f.V;
                    var n = Vector3.Cross(u,v);
                    float x = Vector3.Dot(Vector3.Cross(p-a,v),n)/n.sqrMagnitude;
                    float y = Vector3.Dot(Vector3.Cross(u,p-a),n)/n.sqrMagnitude;
                    if (x>=0 && y>=0 && x+y<=1) return At(f,x,y);
                    float Edge(Vector3 o, Vector3 d) => Mathf.Clamp01(Vector3.Dot(p-o,d)/d.sqrMagnitude);
                    var pa = At(f,Edge(a,u),0);
                    var pb = At(f,0,Edge(a,v));
                    float t = Edge(f.b.p,v-u);
                    var pc = At(f,1-t,t);
                    var q = (pa.p-p).sqrMagnitude < (pb.p-p).sqrMagnitude ? pa : pb;
                    return (q.p-p).sqrMagnitude < (pc.p-p).sqrMagnitude ? q : pc;
                }
            }

            readonly Triangle[] surface;
            readonly List<Crossing> crossings = new();
            readonly List<Integral> integrals = new();
            readonly SelfTransfer tracer;
            readonly float spacing, radius, limit;
            readonly Analysis trace = new();

            public DirectSampler(List<Face> patch, float spacing)
            {
                this.spacing = spacing;
                radius = spacing * RadiusScale;
                limit = radius + spacing*.3f;
                tracer = new SelfTransfer(patch);
                surface = patch.ConvertAll(f=>new Triangle { face=f }).ToArray();
                var original = new Graph();
                var triangles = new List<int>();
                var shared = new Dictionary<(int,int),int>();
                void Link(int i, int a, int b)
                {
                    if (a>b) (a,b) = (b,a);
                    if (!shared.TryGetValue((a,b),out int other)) { shared.Add((a,b),i); return; }
                    var p = original.P(a);
                    var q = original.P(b);
                    int steps = Mathf.Max(1,Mathf.CeilToInt(Vector3.Distance(p,q)/(.45f*spacing)));
                    for (int k=0; k<=steps; k++)
                    {
                        var edge = new Crossing { id=crossings.Count,p=Vector3.Lerp(p,q,k/(float)steps),a=i,b=other };
                        crossings.Add(edge);
                        surface[i].edges.Add(edge);
                        surface[other].edges.Add(edge);
                    }
                }
                for (int i=0; i<patch.Count; i++)
                {
                    var f = patch[i];
                    int a = original.Add(f.a,i), b = original.Add(f.b,i), c = original.Add(f.c,i);
                    triangles.Add(a); triangles.Add(b); triangles.Add(c);
                    Link(i,a,b); Link(i,b,c); Link(i,c,a);
                    Integrate(i,f);
                }
                trace.original = original.vertices.ConvertAll(s=>s.p).ToArray();
                trace.triangles = triangles.ToArray();
                foreach (var q in integrals) Measure(q);
            }

            void Integrate(int i, Face f)
            {
                // Fixed quadrature independent of the point budget, including for LOD prefixes.
                float area = .5f*Vector3.Cross(f.U,f.V).magnitude;
                int count = Mathf.Max(4,Mathf.CeilToInt(area/(spacing*spacing*.16f)));
                int n = Mathf.CeilToInt(f.Size/spacing);
                for (int j=0; j<count; j++)
                {
                    float r = Mathf.Sqrt((j+.5f)/count), t = Mathf.Repeat((j+1)*.61803399f,1);
                    float u = r*(1-t), v = r*t;
                    int y = Mathf.Min(n-1,(int)(v*n)), x = Mathf.Min(n-1-y,(int)(u*n));
                    var q = new Integral {face=i,area=area/count,sample=At(f,u,v),cell=CellBounds(f,n,x,y)};
                    q.reference = tracer.Estimate(f,q.sample,out q.confidence);
                    surface[i].samples.Add(q);
                    integrals.Add(q);
                }
            }

            // Leave-one-out local SH prediction as an initial prior. Stay within the
            // face and its edge neighbours so the opposite bank cannot affect density.
            void Measure(Integral q)
            {
                Transfer sum = default;
                float mass = 0;
                var neighbours = new HashSet<int> {q.face};
                foreach (var e in surface[q.face].edges) { neighbours.Add(e.a); neighbours.Add(e.b); }
                foreach (int i in neighbours)
                foreach (var other in surface[i].samples)
                {
                    if (q==other) continue;
                    float w = Kernel(Vector3.Distance(q.sample.p,other.sample.p)/radius)*other.area;
                    mass += w;
                    sum += other.reference*w;
                }
                float error = mass>0 ? q.reference.Error(sum*(1/mass)) : 0;
                q.importance = 1 + q.confidence*Mathf.Min(.75f,1.75f*error);
            }

            // Propagate once per insertion. A losing route can still contribute to
            // interpolation within the support radius, so prune only beyond both bounds.
            void Insert(int id, int face, Sample point)
            {
                var value = tracer.Estimate(surface[face].face,point,out _);
                var queue = new SortedSet<(float cost,int index)>();
                var touched = new HashSet<int>();
                void Visit(int i, Vector3 p, float cost)
                {
                    var t = surface[i];
                    touched.Add(i);
                    if (cost<=limit) t.support.Route(id,p,limit-cost);
                    foreach (var edge in t.edges)
                    {
                        float d = cost+Vector3.Distance(p,edge.p);
                        if (d>=edge.nearest && d>limit) continue;
                        if (edge.stamp==id && d>=edge.local) continue;
                        edge.stamp=id;
                        edge.local=d;
                        queue.Add((d,edge.id));
                    }
                }

                surface[face].sources.Add(point.p);
                Visit(face,point.p,0);
                while (queue.Count>0)
                {
                    var entry = queue.Min;
                    queue.Remove(entry);
                    var edge = crossings[entry.index];
                    if (edge.local<entry.cost) continue;
                    edge.nearest = Mathf.Min(edge.nearest,entry.cost);
                    Visit(edge.a,edge.p,entry.cost);
                    Visit(edge.b,edge.p,entry.cost);
                }
                foreach (int i in touched)
                {
                    var t = surface[i];
                    foreach (var q in t.samples)
                    {
                        float chord = Vector3.Distance(point.p,q.sample.p);
                        float path = i==face ? chord : float.PositiveInfinity;
                        foreach (var e in t.edges)
                            if (e.stamp==id) path = Mathf.Min(path,e.local+Vector3.Distance(q.sample.p,e.p));
                        if (path<q.nearest) { q.nearest=path; q.owner=id; }
                        if (chord>=radius || !t.support.Intersects(id,q.cell,0)) continue;
                        float w = Kernel(chord/radius);
                        q.mass += w;
                        q.sum += value*w;
                        q.error = q.reference.Error(q.sum*(1/Mathf.Max(1e-7f,q.mass)));
                    }
                }
            }

            // Local search on the original face. The peak is refined continuously
            // with the local weight held constant, including along the boundary.
            Sample Peak(Integral q)
            {
                var t = surface[q.face];
                var p = q.sample;
                float d = q.nearest;
                var u = t.face.U.normalized;
                var v = Vector3.Cross(Vector3.Cross(u,t.face.V),u).normalized;
                for (float step=spacing*.42f; step>spacing*.005f; step*=.5f)
                {
                    var origin = p.p;
                    for (int i=0; i<8; i++)
                    {
                        float a = Mathf.PI*i*.25f;
                        var trial = t.Project(origin+step*(u*Mathf.Cos(a)+v*Mathf.Sin(a)));
                        float next = t.Distance(trial.p);
                        if (next>d) { d=next; p=trial; }
                    }
                }
                return p;
            }

            (int face, Sample point) Select(bool first)
            {
                var best = integrals[0];
                var far = best;
                foreach (var q in integrals)
                {
                    if (q.Score>best.Score) best=q;
                    if (q.nearest>far.nearest) far=q;
                }
                if (far.nearest>radius*.8f) best=far;
                var peak = first ? default : Peak(best);
                float reach = first ? 0 : Mathf.Min(radius*.85f,best.nearest*.8f);
                var region = new HashSet<int>();
                var pending = new Queue<int>();
                region.Add(best.face);
                pending.Enqueue(best.face);
                while (pending.Count>0)
                {
                    int i = pending.Dequeue();
                    foreach (var e in surface[i].edges)
                    {
                        int j = e.a==i ? e.b : e.a;
                        if (!first && (e.p-peak.p).sqrMagnitude>reach*reach) continue;
                        if (region.Add(j)) pending.Enqueue(j);
                    }
                }

                Vector3 center = Vector3.zero;
                float mass = 0;
                foreach (int i in region)
                foreach (var q in surface[i].samples)
                {
                    float score = first ? q.importance : q.Score;
                    float d = first ? 0 : Vector3.Distance(peak.p,q.sample.p)/reach;
                    if (d>=1) continue;
                    float w = q.area*score*score*(1-d*d);
                    center += q.sample.p*w;
                    mass += w;
                }
                if (mass<=0) return (best.face,peak);
                center /= mass;
                float min = float.PositiveInfinity;
                int face = best.face;
                Sample point = peak;
                foreach (int i in region)
                {
                    var s = surface[i].Project(center);
                    float d = (s.p-center).sqrMagnitude;
                    if (d<min) { min=d; point=s; face=i; }
                }
                if (!first && surface[face].Distance(point.p)<best.nearest*.6f) return (best.face,peak);
                return (face,point);
            }

            public Analysis Bake(int budget, List<Vector3> points, List<Vector3> normals, out Support[] support)
            {
                for (int i=0; i<budget; i++)
                {
                    var (face,point) = Select(i==0);
                    if (i>0 && surface[face].Distance(point.p)<spacing*.15f)
                        throw new InvalidOperationException("Direct budget exceeds resolution at this spacing");
                    points.Add(point.p);
                    normals.Add(point.n);
                    Insert(i,face,point);
                    if (i==0 && integrals.Any(q=>float.IsInfinity(q.nearest)))
                        throw new InvalidOperationException("Disconnected triangle graph");
                }
                support = surface.Select(t=>t.support).ToArray();
                trace.nodes = integrals.Select(q=>q.sample.p).ToArray();
                trace.owner = integrals.Select(q=>q.owner).ToArray();
                trace.importance = integrals.Select(q=>q.importance).ToArray();
                trace.distance = integrals.Select(q=>q.nearest).ToArray();
                trace.maxRadius = trace.distance.Max();
                trace.confidence = integrals.Select(q=>q.confidence).ToArray();
                trace.residual = integrals.Select(q=>q.error).ToArray();
                return trace;
            }
        }
    }
}
