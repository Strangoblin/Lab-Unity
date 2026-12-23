using System;
using System.Collections.Generic;
using UnityEngine;

namespace Mine.SSVGI.Editor
{
    public static partial class SurfacePointBaker
    {
        // Real orthonormal SH, bands 0..2. Only used during editor analysis.
        readonly struct Transfer
        {
            readonly Vector4 low, high;
            readonly float last;
            Transfer(Vector4 l, Vector4 h, float z) { low = l; high = h; last = z; }
            public static Transfer Basis(Vector3 d)
            {
                float x = d.x, y = d.y, z = d.z;
                return new Transfer(new Vector4(.282095f,.488603f*y,.488603f*z,.488603f*x),
                    new Vector4(1.092548f*x*y,1.092548f*y*z,.315392f*(3*z*z-1),1.092548f*x*z),
                    .546274f*(x*x-y*y));
            }
            public static Transfer operator +(Transfer a, Transfer b) =>
                new(a.low+b.low,a.high+b.high,a.last+b.last);
            public static Transfer operator *(Transfer a, float f) => new(a.low*f,a.high*f,a.last*f);
            public float Error(Transfer b) => Mathf.Sqrt((low-b.low).sqrMagnitude +
                (high-b.high).sqrMagnitude + (last-b.last)*(last-b.last));
        }

        // Two-sided, object-only visibility. No Physics scene, camera, renderer or world transform.
        sealed class SelfTransfer
        {
            sealed class Node
            {
                public Bounds bounds;
                public Node left, right;
                public int start, end;
            }

            readonly Face[] faces;
            readonly Node root;
            readonly float epsilon;

            public SelfTransfer(List<Face> patch)
            {
                faces = patch.ToArray();
                root = Build(0,faces.Length);
                epsilon = Mathf.Max(1e-7f,root.bounds.size.magnitude * 1e-6f);
            }

            Node Build(int start, int end)
            {
                var box = new Bounds(faces[start].a.p,Vector3.zero);
                for (int i=start; i<end; i++)
                {
                    box.Encapsulate(faces[i].a.p);
                    box.Encapsulate(faces[i].b.p);
                    box.Encapsulate(faces[i].c.p);
                }
                var node = new Node {bounds=box,start=start,end=end};
                if (end-start <= 6) return node;
                var s = box.size;
                int axis = s.x > s.y ? 0 : 1;
                if (s.z > s[axis]) axis = 2;
                float Key(Face f) => f.a.p[axis]+f.b.p[axis]+f.c.p[axis];
                Array.Sort(faces,start,end-start,Comparer<Face>.Create((a,b)=>Key(a).CompareTo(Key(b))));
                int mid = (start+end)/2;
                node.left = Build(start,mid);
                node.right = Build(mid,end);
                return node;
            }

            bool Blocked(Node node, in Ray ray, Face source)
            {
                if (!node.bounds.IntersectRay(ray)) return false;
                if (node.left != null) return Blocked(node.left,ray,source) || Blocked(node.right,ray,source);
                for (int i=node.start; i<node.end; i++)
                {
                    var f = faces[i];
                    if (f == source) continue;
                    var u = f.U;
                    var v = f.V;
                    var h = Vector3.Cross(ray.direction,v);
                    float det = Vector3.Dot(u,h);
                    if (Mathf.Abs(det)<1e-12f) continue;
                    var t = ray.origin-f.a.p;
                    float a = Vector3.Dot(t,h)/det;
                    if (a<0 || a>1) continue;
                    var q = Vector3.Cross(t,u);
                    float b = Vector3.Dot(ray.direction,q)/det;
                    if (b>=0 && a+b<=1 && Vector3.Dot(v,q)/det>epsilon) return true;
                }
                return false;
            }

            // Cosine-weighted hemisphere. Project directions in a common object-space basis.
            public Transfer Integrate(Face f, Sample s, int count, float phase)
            {
                Vector3 x = Vector3.Cross(Mathf.Abs(s.n.z)<.9f ? Vector3.forward : Vector3.up,s.n).normalized;
                Vector3 y = Vector3.Cross(s.n,x);
                Transfer sum = default;
                for (int i=0; i<count; i++)
                {
                    float r2 = (i+.5f)/count, angle = phase+i*2.39996323f;
                    Vector3 dir = s.n*Mathf.Sqrt(1-r2) +
                        (x*Mathf.Cos(angle)+y*Mathf.Sin(angle))*Mathf.Sqrt(r2);
                    if (!Blocked(root,new Ray(s.p,dir),f)) sum += Transfer.Basis(dir);
                }
                return sum*(Mathf.PI/count);
            }

            public Transfer Estimate(Face f, Sample s, out float confidence)
            {
                var a = Integrate(f,s,64,0);
                var b = Integrate(f,s,64,2.12f);
                if (a.Error(b) > .09f)
                {
                    a = Integrate(f,s,256,.42f);
                    b = Integrate(f,s,256,3.67f);
                }
                // Agreement is a noise heuristic, not a rigorous confidence interval.
                confidence = Mathf.Clamp01(1-a.Error(b)/.16f);
                return (a+b)*.5f;
            }
        }

        static float Kernel(float q)
        {
            if (q >= 1) return 0;
            float s = 1-q;
            return s*s*s*s*(4*q+1);
        }

        static Sample At(Face f, float u, float v) => new(f.a.p+f.U*u+f.V*v,
            (f.a.n*(1-u-v)+f.b.n*u+f.c.n*v).normalized);

        // Area integral on held-out surface locations. Re-read the serialized fragment lists.
        public static float TransferError(VGIPointLayout layout)
        {
            var faces = Patches(layout.mesh,Vector3.one);
            if (faces.Count != 1) throw new ArgumentException("Expected one smooth patch");
            var patch = faces[0];
            var tracer = new SelfTransfer(patch);
            var uv = new List<Vector4>();
            layout.mesh.GetUVs(3,uv);
            var values = new Transfer[layout.positions.Length];
            for (int i=0; i<values.Length; i++)
            {
                var s = new Sample(layout.positions[i],layout.normals[i]);
                values[i] = tracer.Integrate(null,s,512,1.354f);
            }
            double sum = 0, area = 0;
            var random = new System.Random(35719);
            for (int k=0; k<patch.Count; k++)
            {
                var f = patch[k];
                float a = .5f*Vector3.Cross(f.U,f.V).magnitude;
                int count = Mathf.Max(3,Mathf.CeilToInt(a*160));
                int n = (int)uv[k*3].w;
                for (int j=0; j<count; j++)
                {
                    float u = (float)random.NextDouble(), v = (float)random.NextDouble();
                    if (u+v>1) { u=1-u; v=1-v; }
                    var s = At(f,u,v);
                    int y = Mathf.Min(n-1,(int)(v*n)), x = Mathf.Min(n-1-y,(int)(u*n));
                    int start = layout.table[(int)uv[k*3].z + y*(2*n+1-y)/2+x];
                    Transfer estimate = default;
                    float mass = 0;
                    for (int t=1; t<=layout.table[start]; t++)
                    {
                        int id = layout.table[start+t];
                        float w = Kernel(Vector3.Distance(layout.positions[id],s.p)/layout.radius);
                        estimate += values[id]*w;
                        mass += w;
                    }
                    if (mass < 1e-7f) throw new InvalidOperationException("Uncovered SH test location");
                    float e = tracer.Integrate(f,s,512,1.354f).Error(estimate*(1/mass));
                    sum += e*e*a/count;
                    area += a/count;
                }
            }
            return (float)Math.Sqrt(sum/area);
        }
    }
}
