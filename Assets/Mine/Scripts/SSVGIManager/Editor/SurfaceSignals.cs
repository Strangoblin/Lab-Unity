using System;
using System.Collections.Generic;
using UnityEngine;

namespace Mine.SSVGI.Editor
{
    public sealed partial class SurfaceEvaluator
    {
        // Fixed object-space fields. Frequencies must not change when comparing support radii.
        static readonly Vector3[] Directions =
        {
            Vector3.right, Vector3.up, Vector3.forward,
            new Vector3(1,1,0).normalized, new Vector3(1,0,1).normalized, new Vector3(0,1,1).normalized
        };

        const int SignalCount = 6 + 2 * 6;
        struct Signals
        {
            public float[] values;
            public Transfer transfer;
        }

        Signals SampleSignals(Vector3 p, Vector3 normal, Face face = null)
        {
            var v = new float[SignalCount];
            var size = bounds.size;
            var local = p - bounds.min;
            for (int axis=0; axis<3; axis++)
                v[axis] = size[axis]>0 ? local[axis]/size[axis] : .5f;
            v[3] = (v[0]*v[0]+v[1]*v[1]+v[2]*v[2])/3;
            v[4] = v[0]>=.5f ? 1 : 0;
            float nearest = float.PositiveInfinity;
            foreach (var center in centers) nearest = Mathf.Min(nearest,(center-p).sqrMagnitude);
            v[5] = Mathf.Exp(-nearest/(2*Sigma*Sigma));
            for (int i=0; i<Directions.Length; i++)
            {
                float phase = 2*Mathf.PI*Vector3.Dot(local,Directions[i]);
                v[6+i] = .5f+.5f*Mathf.Sin(phase/LongPeriod);
                v[12+i] = .5f+.5f*Mathf.Sin(phase/ShortPeriod);
            }
            return new Signals { values=v, transfer=tracer.Integrate(p,normal,face) };
        }

        // Object-space SH integration adapted from the original SelfTransfer experiment.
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
            readonly Vector4[] hemisphere;

            public SelfTransfer(Face[] surface, int rays)
            {
                faces = (Face[])surface.Clone();
                root = Build(0,faces.Length);
                epsilon = Mathf.Max(1e-7f,root.bounds.size.magnitude * 1e-6f);
                hemisphere = new Vector4[rays];
                for (int i=0; i<rays; i++)
                {
                    float r2=(i+.5f)/rays, angle=1.354f+i*2.39996323f;
                    hemisphere[i]=new Vector4(Mathf.Cos(angle),Mathf.Sin(angle),Mathf.Sqrt(1-r2),Mathf.Sqrt(r2));
                }
            }

            Node Build(int start, int end)
            {
                var box = new Bounds(faces[start].a,Vector3.zero);
                for (int i=start; i<end; i++)
                {
                    box.Encapsulate(faces[i].a);
                    box.Encapsulate(faces[i].b);
                    box.Encapsulate(faces[i].c);
                }
                var node = new Node {bounds=box,start=start,end=end};
                if (end-start <= 6) return node;
                var s = box.size;
                int axis = s.x > s.y ? 0 : 1;
                if (s.z > s[axis]) axis = 2;
                float Key(Face f) => f.a[axis]+f.b[axis]+f.c[axis];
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
                    var t = ray.origin-f.a;
                    float a = Vector3.Dot(t,h)/det;
                    if (a<0 || a>1) continue;
                    var q = Vector3.Cross(t,u);
                    float b = Vector3.Dot(ray.direction,q)/det;
                    if (b>=0 && a+b<=1 && Vector3.Dot(v,q)/det>epsilon) return true;
                }
                return false;
            }

            // Cosine-weighted hemisphere. Project directions in a common object-space basis.
            public Transfer Integrate(Vector3 p, Vector3 normal, Face source)
            {
                Vector3 x = Vector3.Cross(Mathf.Abs(normal.z)<.9f ? Vector3.forward : Vector3.up,normal).normalized;
                Vector3 y = Vector3.Cross(normal,x);
                Transfer sum = default;
                foreach (var h in hemisphere)
                {
                    Vector3 dir=normal*h.z+(x*h.x+y*h.y)*h.w;
                    if (!Blocked(root,new Ray(p,dir),source)) sum += Transfer.Basis(dir);
                }
                return sum*(Mathf.PI/hemisphere.Length);
            }
        }
    }
}
