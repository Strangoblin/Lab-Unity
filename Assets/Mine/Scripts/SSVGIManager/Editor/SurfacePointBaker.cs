using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Mine.SSVGI.Editor
{
    /// <summary>Build object-space GI points and a separate query mesh for surface reconstruction.</summary>
    public static partial class SurfacePointBaker
    {
        const float RadiusScale = 1.85f;
        const float GraphStep = .4f;
        static float StepSquared(float spacing) => spacing * spacing * (GraphStep * GraphStep);
        readonly struct Sample
        {
            public readonly Vector3 p, n;
            public Sample(Vector3 p, Vector3 n) { this.p = p; this.n = n; }
        }

        sealed class Face
        {
            public Sample a, b, c;
            public int patch, source;
            public Vector3 U => b.p - a.p;
            public Vector3 V => c.p - a.p;
            public float Size => Mathf.Max(U.magnitude, V.magnitude, (c.p - b.p).magnitude);
        }

        // Weld UV seams by edge position and matching endpoint normals. Never weld just a corner.
        static List<List<Face>> Patches(Mesh source, Vector3 scale)
        {
            var p = source.vertices;
            var n = source.normals;
            var t = source.triangles;
            var faces = new List<Face>();
            var roots = new List<int>();
            int Root(int i)
            {
                while (roots[i] != i) i = roots[i];
                return i;
            }
            var edges = new Dictionary<(int, int), (Face face, Vector3 a, Vector3 b)>();
            var ids = new Dictionary<Vector3Int, int>();
            int Id(Vector3 v)
            {
                var key = Vector3Int.RoundToInt(v * 100000);
                if (!ids.TryGetValue(key, out int id)) ids.Add(key, id = ids.Count);
                return id;
            }
            void Link(Face f, Sample a, Sample b)
            {
                int i = Id(a.p), j = Id(b.p);
                if (i > j) { (i, j) = (j, i); (a, b) = (b, a); }
                if (!edges.TryGetValue((i, j), out var other))
                    edges.Add((i, j), (f, a.n, b.n));
                else if (Vector3.Dot(a.n, other.a) > .999f && Vector3.Dot(b.n, other.b) > .999f)
                    roots[Root(f.patch)] = Root(other.face.patch);
            }
            var inv = new Vector3(1 / scale.x, 1 / scale.y, 1 / scale.z);
            Sample Corner(int i) => new(Vector3.Scale(p[t[i]], scale), Vector3.Scale(n[t[i]], inv).normalized);
            for (int i = 0; i < t.Length; i += 3)
            {
                var f = new Face { a = Corner(i), b = Corner(i + 1), c = Corner(i + 2), patch = faces.Count, source = i / 3 };
                if (Vector3.Cross(f.U, f.V).sqrMagnitude < 1e-16f) continue;
                roots.Add(f.patch);
                faces.Add(f);
                Link(f, f.a, f.b);
                Link(f, f.b, f.c);
                Link(f, f.c, f.a);
            }
            var groups = new Dictionary<int, List<Face>>();
            foreach (var f in faces)
            {
                int root = Root(f.patch);
                if (!groups.TryGetValue(root, out var group)) groups.Add(root, group = new List<Face>());
                group.Add(f);
            }
            return new List<List<Face>>(groups.Values);
        }

        // Dense barycentric lattice, inset from boundaries to avoid ambiguous screen observations.
        static void SamplePatch(List<Face> patch, float spacing, List<Vector3> points, List<Vector3> normals, int budget)
        {
            var pool = new List<Sample>();
            foreach (var f in patch)
            {
                int m = Mathf.CeilToInt(f.Size * 2.5f / spacing);
                for (int y = 0; y < m; y++)
                for (int x = 0; x < m - y; x++)
                {
                    float u = (x + .33f) / m, v = (y + .33f) / m;
                    var n = f.a.n * (1 - u - v) + f.b.n * u + f.c.n * v;
                    pool.Add(new Sample(f.a.p + f.U * u + f.V * v, n.normalized));
                }
            }
            var nearest = new float[pool.Count];
            Array.Fill(nearest, float.PositiveInfinity);
            int next = pool.Count / 2;
            while (true)
            {
                var anchor = pool[next];
                points.Add(anchor.p);
                normals.Add(anchor.n);
                float max = 0;
                for (int i = 0; i < pool.Count; i++)
                {
                    float d = (pool[i].p - anchor.p).sqrMagnitude;
                    if (d < nearest[i]) nearest[i] = d;
                    if (nearest[i] > max) { max = nearest[i]; next = i; }
                }
                if (budget > 0 ? points.Count >= budget : max <= spacing * spacing) break;
                if (max == 0) throw new ArgumentException("Budget exceeds distinct samples.");
            }
        }

        static Bounds CellBounds(Face f, int n, int x, int y)
        {
            var u = f.U / n;
            var v = f.V / n;
            Vector3 p = f.a.p + u * x + v * y;
            var bounds = new Bounds(p, Vector3.zero);
            bounds.Encapsulate(p + u);
            bounds.Encapsulate(p + v);
            if (x + y + 1 < n) bounds.Encapsulate(p + u + v);
            bounds.Expand(1e-4f);
            return bounds;
        }

        // Conservative cell bounds include shared edges. Fragment support is evaluated exactly.
        static int IndexFace(Face f, int first, float spacing, List<Vector3> points,
            List<Vector3> positions, List<Vector3> normals, List<Vector4> coords, List<int> table,
            Support reachable)
        {
            int n = Mathf.CeilToInt(f.Size / spacing);
            int start = table.Count;
            void Corner(Sample s, float x, float y)
            {
                positions.Add(s.p);
                normals.Add(s.n);
                coords.Add(new Vector4(x, y, start, n));
            }
            Corner(f.a, 0, 0);
            Corner(f.b, 1, 0);
            Corner(f.c, 0, 1);
            int cells = checked(n * (n + 1) / 2);
            table.AddRange(new int[cells]);
            float radius = spacing * RadiusScale;
            float r2 = radius * radius;
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n - y; x++)
            {
                var bounds = CellBounds(f,n,x,y);
                int list = table.Count;
                table[start++] = list;
                table.Add(0);
                for (int i = first; i < points.Count; i++)
                    if (bounds.SqrDistance(points[i]) <= r2 &&
                        (reachable == null || reachable.Intersects(i,bounds,StepSquared(spacing))))
                        table.Add(i);
                table[list] = table.Count - list - 1;
                if (table[list] == 0) throw new InvalidOperationException("Empty surface query cell");
            }
            return cells;
        }

        public static VGIPointLayout Bake(Mesh source, Vector3 scale, float spacing, string name)
            => Bake(source, scale, spacing, name, Sampling.Chord, 0, out _);

        public static VGIPointLayout Bake(Mesh source, Vector3 scale, float spacing, string name,
            Sampling mode, int budget, out Analysis analysis)
        {
            analysis = null;
            if (!source || !source.isReadable || source.subMeshCount != 1 ||
                source.GetTopology(0) != MeshTopology.Triangles || !source.HasVertexAttribute(VertexAttribute.Normal) ||
                scale.x <= 0 || scale.y <= 0 || scale.z <= 0 || !(spacing > 0))
                throw new ArgumentException("Expected readable triangle mesh with normals, positive scale and spacing.");

            var patches = Patches(source, scale);
            if (budget < 0 || (mode != Sampling.Chord && budget < (mode == Sampling.Direct ? 1 : 3)) ||
                (budget > 0 && patches.Count != 1))
                throw new ArgumentException("This sampler requires a valid point budget and one connected smooth patch.");
            int cells = 0;
            var points = new List<Vector3>();
            var directions = new List<Vector3>();
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var coords = new List<Vector4>();
            var table = new List<int>();
            foreach (var patch in patches)
            {
                int first = points.Count;
                Support[] reachable = null;
                if (mode == Sampling.Chord)
                    SamplePatch(patch, spacing, points, directions, budget);
                else if (mode == Sampling.Direct)
                    analysis = new DirectSampler(patch,spacing).Bake(budget,points,directions,out reachable);
                else
                    analysis = SampleGraph(patch, spacing, mode, budget, points, directions, out reachable);
                for (int i = 0; i < patch.Count; i++)
                    cells += IndexFace(patch[i], first, spacing, points, positions, normals, coords, table, reachable?[i]);
            }
            if (points.Count == 0 || table.Count >= 1 << 24)
                throw new InvalidOperationException("Invalid size for float32 query offsets.");
            var layout = ScriptableObject.CreateInstance<VGIPointLayout>();
            layout.name = name + " points";
            layout.radius = RadiusScale * spacing;
            layout.cells = cells;
            layout.patches = patches.Count;
            layout.positions = points.ToArray();
            layout.normals = directions.ToArray();
            layout.table = table.ToArray();

            // Keep exactly the source triangles. Per-corner addressing avoids a primitive ID dependency.
            var mesh = new Mesh { name = name, indexFormat = positions.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(positions);
            mesh.SetNormals(normals);
            mesh.SetUVs(3, coords);
            var indices = new int[positions.Count];
            for (int i = 0; i < indices.Length; i++) indices[i] = i;
            mesh.triangles = indices;
            layout.mesh = mesh;
            return layout;
        }
    }
}
