using UnityEngine;
using System;
using System.Collections.Generic;

namespace Mine.Surfaces
{
    /// <summary>静态表面上的均布点，按实例变换的世界尺度构建，位置以原面和重心权重保存。</summary>
    public sealed class SurfaceSampling
    {
        public readonly struct Sample
        {
            public readonly int Face;
            public readonly Vector2 BC;
            public readonly int Patch;
            internal readonly int X, Y;
            internal readonly bool SingleRow;

            internal Sample(int face, Vector2 bc, int patch, int x, int y, bool singleRow)
            {
                Face = face;
                BC = bc;
                Patch = patch;
                X = x;
                Y = y;
                SingleRow = singleRow;
            }
        }

        public IReadOnlyList<Sample> Points { get; }
        public IReadOnlyList<int> PatchByFace { get; }
        public int PatchCount { get; }
        public float Area { get; }
        public float Spacing { get; }

        private SurfaceSampling(List<Sample> points, int[] patchByFace, int patches, float area, float spacing)
        {
            Points = points.AsReadOnly();
            PatchByFace = Array.AsReadOnly(patchByFace);
            PatchCount = patches;
            Area = area;
            Spacing = spacing;
        }

        // ════════════════════════════════════════════════════════════
        //  面片 — 从连通且共面的三角形生成局部二维坐标系
        // ════════════════════════════════════════════════════════════

        public static SurfaceSampling Build(SurfaceMesh surface, Matrix4x4 localToWorld, float spacing)
        {
            if (!float.IsFinite(spacing) || spacing <= 0)
                throw new ArgumentOutOfRangeException(nameof(spacing));

            var vertices = new Vector3[surface.Positions.Count];
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = localToWorld.MultiplyVector(surface.Positions[i]);

            var normals = new Vector3[surface.Faces.Count];
            double area = 0;
            int largest = -1;
            float largestArea = 0;
            Vector3 Vertex(int i) => vertices[surface.Corners[i].Point];
            for (int f = 0; f < normals.Length; f++)
            {
                int i = 3 * f;
                var cross = Vector3.Cross(Vertex(i + 1) - Vertex(i), Vertex(i + 2) - Vertex(i));
                float magnitude = cross.magnitude;
                if (!(magnitude > 0) || !float.IsFinite(magnitude))
                    continue;
                normals[f] = cross / magnitude;
                area += magnitude * 0.5;
                if (magnitude > largestArea)
                {
                    largestArea = magnitude;
                    largest = f;
                }
            }

            if (area / ((double)spacing * spacing) > 2000000)
                throw new ArgumentOutOfRangeException(nameof(spacing), "More than two million samples on one instance.");
            var samples = new List<Sample>();
            var patchByFace = new int[normals.Length];
            Array.Fill(patchByFace, -1);
            var patch = new List<int>();
            var occupied = new HashSet<Vector2Int>();
            int patches = 0, largestPatch = 0;
            for (int seed = 0; seed < normals.Length; seed++)
            {
                if (patchByFace[seed] >= 0 || normals[seed] == Vector3.zero)
                    continue;
                patch.Clear();
                occupied.Clear();
                patch.Add(seed);
                patchByFace[seed] = patches;
                var normal = normals[seed];
                Vector3 tangent = default;
                for (int cursor = 0; cursor < patch.Count; cursor++)
                {
                    int first = patch[cursor] * 3;
                    if (patch[cursor] == largest)
                        largestPatch = patches;
                    for (int i = first; i < first + 3; i++)
                    {
                        int other = surface.Corners[i].Opposite;
                        if (other >= 0 && Vector3.Dot(normal, normals[other / 3]) >= 0.999999f)
                        {
                            if (patchByFace[other / 3] < 0)
                            {
                                patchByFace[other / 3] = patches;
                                patch.Add(other / 3);
                            }
                            continue;
                        }
                        var edge = Vertex(SurfaceMesh.Next(i)) - Vertex(i);
                        if (edge.sqrMagnitude > tangent.sqrMagnitude)
                            tangent = edge;
                    }
                }

                if (tangent.sqrMagnitude == 0)
                    tangent = Vertex(seed * 3 + 1) - Vertex(seed * 3);
                int axis = Mathf.Abs(tangent.x) > Mathf.Abs(tangent.y) ? 0 : 1;
                if (Mathf.Abs(tangent.z) > Mathf.Abs(tangent[axis]))
                    axis = 2;
                if (tangent[axis] < 0)
                    tangent = -tangent;
                var v = Vector3.Cross(normal, tangent);
                v /= v.magnitude;
                var u = Vector3.Cross(v, normal);
                FillPatch(surface, vertices, patch, patches, u, v, spacing, occupied, samples);
                patches++;
            }

            if (samples.Count == 0 && largest >= 0)
                samples.Add(new Sample(largest, Vector2.one / 3, largestPatch, 0, 0, true));
            return new SurfaceSampling(samples, patchByFace, patches, (float)area, spacing);
        }

        // ════════════════════════════════════════════════════════════
        //  均布 — 同一面片共用格点，相邻三角形通过重心坐标争用同一格时只登记一次
        // ════════════════════════════════════════════════════════════

        private static void FillPatch(SurfaceMesh surface, Vector3[] vertices, List<int> faces,
            int patch, Vector3 u, Vector3 v, float spacing, HashSet<Vector2Int> occupied, List<Sample> samples)
        {
            Vector2 Project(int corner)
            {
                var p = vertices[surface.Corners[corner].Point];
                return new Vector2(Vector3.Dot(p, u), Vector3.Dot(p, v));
            }

            var min = Project(faces[0] * 3);
            var max = min;
            foreach (int face in faces)
            {
                for (int i = 3 * face; i < 3 * face + 3; i++)
                {
                    var p = Project(i);
                    min = Vector2.Min(min, p);
                    max = Vector2.Max(max, p);
                }
            }

            // 窄条只布一行，沿长轴拉大间距，保持每点约占 spacing²。
            float height = max.y - min.y;
            if (height <= 0)
                return;
            bool singleRow = height < spacing;
            float stepY = Mathf.Min(spacing, height);
            float stepX = spacing * spacing / stepY;
            // 两个无理数的低差异序列错开碎片的格点相位，避免每片强制保底。
            float phaseX = (float)((patch * 0.7548776662466927 + 0.5) % 1.0);
            float phaseY = (float)((patch * 0.5698402909980532 + 0.5) % 1.0);
            if (patch == 0)
            {
                phaseX = Mathf.Repeat((max.x - min.x) * 0.5f / stepX, 1);
                phaseY = Mathf.Repeat(height * 0.5f / stepY, 1);
            }
            var origin = min + new Vector2(stepX * phaseX, stepY * phaseY);

            foreach (int face in faces)
            {
                var a = Project(3 * face);
                var b = Project(3 * face + 1);
                var c = Project(3 * face + 2);
                var ab = b - a;
                var ac = c - a;
                float det = Cross(ab, ac);
                if (det == 0)
                    continue;
                var lo = Vector2.Min(a, Vector2.Min(b, c)) - origin;
                var hi = Vector2.Max(a, Vector2.Max(b, c)) - origin;
                const float tolerance = 0.00001f;
                int x0 = Mathf.Max(0, Mathf.CeilToInt(lo.x / stepX - tolerance));
                int y0 = Mathf.Max(0, Mathf.CeilToInt(lo.y / stepY - tolerance));
                int x1 = Mathf.FloorToInt(hi.x / stepX + tolerance);
                int y1 = singleRow ? 0 : Mathf.FloorToInt(hi.y / stepY + tolerance);
                for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    var ap = origin + new Vector2(x * stepX, y * stepY) - a;
                    float wb = Cross(ap, ac) / det;
                    float wc = Cross(ab, ap) / det;
                    if (wb < -tolerance || wc < -tolerance || wb + wc > 1 + tolerance ||
                        !occupied.Add(new Vector2Int(x, y)))
                        continue;
                    wb = Mathf.Clamp01(wb);
                    wc = Mathf.Clamp(wc, 0, 1 - wb);
                    samples.Add(new Sample(face, new Vector2(wb, wc), patch, x, y, singleRow));
                }
            }
        }

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
    }
}
