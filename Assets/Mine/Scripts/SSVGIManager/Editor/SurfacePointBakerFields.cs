using System;
using System.Collections.Generic;
using UnityEngine;

namespace Mine.SSVGI.Editor
{
    public static partial class SurfacePointBaker
    {
        // ── 配置与诊断 ────────────────────────────────────────────────

        /// <summary>场处理后处理参数。默认保持 Balanced 核、固定预算和现有查询半径比例。</summary>
        [Serializable]
        public sealed class FieldSettings
        {
            public bool geometry = true, visibility = true, evaluation = true;
            public float geometryWeight = .35f, visibilityWeight = .25f, evaluationWeight = .4f;
            [Min(1)] public int passes = 1;
            [Min(8)] public int evaluatorSamples = 2048;
            [Min(1)] public int evaluatorRays = 64;
        }

        public sealed class FieldSummary
        {
            public int patches, candidates, points, emptyCells, passes;
            public int[] patchCounts;
            public float geometryMean, visibilityMean, evaluationMean;
            public SurfaceEvaluator.Measurement[] baselineMeasurements, processedMeasurements;

            public override string ToString() =>
                $"patches={patches} candidates={candidates} points={points} emptyCells={emptyCells} passes={passes}";
        }

        sealed class Candidate
        {
            public Sample sample;
            public int face;
            public float geometry, visibility, evaluation;
        }

        // ── 基础生成：适用于多平滑片的分区 FPS 与拓扑候选表 ─────────────

        /// <summary>按间距或固定预算生成 Chord/FPS 基础点，候选表按面片拓扑可达性过滤。</summary>
        public static VGIPointLayout BakeChordLayout(Mesh source, Vector3 scale, float spacing, string name, int budget)
        {
            ValidateSurface(source, scale, spacing);
            var patches = Patches(source, scale);
            var pools = new List<Candidate>[patches.Count];
            for (int i = 0; i < patches.Count; i++) pools[i] = CollectCandidates(patches[i], spacing);

            int[] counts = null;
            if (budget > 0) counts = AllocateBudget(patches, pools, budget);

            var selected = new List<Candidate>[patches.Count];
            for (int i = 0; i < patches.Count; i++)
            {
                var weights = new float[pools[i].Count];
                Array.Fill(weights, 1f);
                selected[i] = SelectCandidates(pools[i], counts == null ? 0 : counts[i], spacing, weights, weighted: false);
            }
            return BuildLayout(patches, selected, spacing, name, out _);
        }

        // ── 场处理：先有点，再用几何、自遮挡与评估器场重新布点 ─────────

        /// <summary>对已有点位执行场驱动重采样，保持点预算与每片片点数，输出可直接烘焙的布局。</summary>
        public static VGIPointLayout ApplyFieldProcessing(Mesh source, Vector3 scale, VGIPointLayout baseLayout,
            FieldSettings settings, out FieldSummary summary)
        {
            if (!baseLayout) throw new ArgumentNullException(nameof(baseLayout));
            ValidateSurface(source, scale, 1f);
            if (!(baseLayout.radius > 0) || baseLayout.positions == null || baseLayout.positions.Length == 0)
                throw new ArgumentException("Base layout has no points");
            settings ??= new FieldSettings();
            if (settings.passes < 1) settings.passes = 1;

            var patches = Patches(source, scale);
            float spacing = baseLayout.radius / RadiusScale;
            var pools = new List<Candidate>[patches.Count];
            for (int i = 0; i < patches.Count; i++) pools[i] = CollectCandidates(patches[i], spacing);

            int[] counts = AssignPatchCounts(patches, baseLayout.positions, pools);
            for (int i = 0; i < counts.Length; i++)
                if (counts[i] > pools[i].Count)
                    throw new InvalidOperationException("Patch " + i + " needs more points than its candidate pool");

            summary = new FieldSummary { patches = patches.Count, points = baseLayout.positions.Length, patchCounts = counts };
            for (int i = 0; i < pools.Length; i++) summary.candidates += pools[i].Count;

            if (settings.geometry) ComputeGeometryField(patches, pools, spacing);
            if (settings.visibility) ComputeVisibilityField(patches, pools, spacing);

            var current = baseLayout;
            for (int pass = 0; pass < settings.passes; pass++)
            {
                if (settings.evaluation)
                {
                    var measurements = ComputeEvaluationField(current, patches, pools, spacing, settings);
                    if (pass == 0) summary.baselineMeasurements = measurements;
                    summary.processedMeasurements = measurements;
                }

                var selected = new List<Candidate>[patches.Count];
                for (int i = 0; i < patches.Count; i++)
                {
                    if (counts[i] <= 0) { selected[i] = new List<Candidate>(); continue; }
                    var pool = pools[i];
                    var weights = new float[pool.Count];
                    for (int j = 0; j < pool.Count; j++)
                    {
                        var c = pool[j];
                        weights[j] = 1f + settings.geometryWeight * c.geometry
                            + settings.visibilityWeight * c.visibility
                            + settings.evaluationWeight * c.evaluation;
                    }
                    selected[i] = SelectCandidates(pool, counts[i], spacing, weights, weighted: true);
                }
                var next = BuildLayout(patches, selected, spacing, baseLayout.mesh ? baseLayout.mesh.name : "GI", out int empty);
                if (pass > 0)
                {
                    var oldMesh = current.mesh;
                    UnityEngine.Object.DestroyImmediate(current);
                    if (oldMesh) UnityEngine.Object.DestroyImmediate(oldMesh);
                }
                current = next;
                summary.emptyCells = empty;
            }

            if (settings.evaluation)
                summary.processedMeasurements = ComputeEvaluationField(current, patches, pools, spacing, settings);

            summary.geometryMean = MeanField(pools, c => c.geometry);
            summary.visibilityMean = MeanField(pools, c => c.visibility);
            summary.evaluationMean = MeanField(pools, c => c.evaluation);
            return current;
        }

        // ── 候选集与场统计 ───────────────────────────────────────────

        static void ValidateSurface(Mesh source, Vector3 scale, float spacing)
        {
            if (!source || !source.isReadable || source.subMeshCount != 1 ||
                source.GetTopology(0) != MeshTopology.Triangles || !source.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Normal) ||
                source.triangles.Length == 0 || scale.x <= 0 || scale.y <= 0 || scale.z <= 0 || !(spacing > 0))
                throw new ArgumentException("Expected readable single-submesh triangle mesh with normals, positive scale and spacing.");
        }

        static List<Candidate> CollectCandidates(List<Face> patch, float spacing)
        {
            var list = new List<Candidate>();
            for (int fi = 0; fi < patch.Count; fi++)
            {
                var f = patch[fi];
                int m = Mathf.Max(1, Mathf.CeilToInt(f.Size * 2.5f / spacing));
                for (int y = 0; y < m; y++)
                for (int x = 0; x < m - y; x++)
                {
                    float u = (x + .33f) / m;
                    float v = (y + .33f) / m;
                    list.Add(new Candidate { sample = At(f, u, v), face = fi });
                }
            }
            return list;
        }

        static int[] AllocateBudget(List<List<Face>> patches, List<Candidate>[] pools, int budget)
        {
            if (budget < patches.Count)
                throw new ArgumentException("Budget is smaller than the number of smooth patches.");
            var area = new double[patches.Count];
            double total = 0;
            for (int p = 0; p < patches.Count; p++)
            {
                double sum = 0;
                foreach (var f in patches[p]) sum += .5 * Vector3.Cross(f.U, f.V).magnitude;
                area[p] = sum;
                total += sum;
            }
            var counts = new int[patches.Count];
            var fractions = new double[patches.Count];
            int assigned = 0;
            for (int p = 0; p < patches.Count; p++)
            {
                double exact = total > 0 ? budget * area[p] / total : (double)budget / patches.Count;
                counts[p] = Mathf.Max(1, Mathf.Min(pools[p].Count, (int)Math.Floor(exact)));
                fractions[p] = exact - Math.Floor(exact);
                assigned += counts[p];
            }
            while (assigned > budget)
            {
                int largest = 0;
                for (int p = 1; p < counts.Length; p++) if (counts[p] > counts[largest]) largest = p;
                if (counts[largest] <= 1) throw new ArgumentException("Budget cannot cover every patch.");
                counts[largest]--;
                assigned--;
            }
            while (assigned < budget)
            {
                int best = -1;
                for (int p = 0; p < counts.Length; p++)
                {
                    if (counts[p] >= pools[p].Count) continue;
                    if (best < 0 || fractions[p] > fractions[best]) best = p;
                }
                if (best < 0) throw new ArgumentException("Budget exceeds candidate capacity.");
                counts[best]++;
                fractions[best] -= 1;
                assigned++;
            }
            return counts;
        }

        static int[] AssignPatchCounts(List<List<Face>> patches, Vector3[] points, List<Candidate>[] pools)
        {
            var counts = new int[patches.Count];
            foreach (var p in points)
            {
                float best = float.PositiveInfinity;
                int bestPatch = 0;
                for (int patch = 0; patch < patches.Count; patch++)
                foreach (var f in patches[patch])
                {
                    var d = ClosestOnTriangle(f, p);
                    float dist = (d - p).sqrMagnitude;
                    if (dist < best) { best = dist; bestPatch = patch; }
                }
                counts[bestPatch]++;
            }
            return counts;
        }

        static Vector3 ClosestOnTriangle(Face f, Vector3 p)
        {
            Vector3 a = f.a.p, u = f.U, v = f.V;
            Vector3 n = Vector3.Cross(u, v);
            float n2 = n.sqrMagnitude;
            if (n2 > 1e-12f)
            {
                float x = Vector3.Dot(Vector3.Cross(p - a, v), n) / n2;
                float y = Vector3.Dot(Vector3.Cross(u, p - a), n) / n2;
                if (x >= 0 && y >= 0 && x + y <= 1) return a + u * x + v * y;
            }
            Vector3 Edge(Vector3 o, Vector3 d) => o + d * Mathf.Clamp01(Vector3.Dot(p - o, d) / d.sqrMagnitude);
            Vector3 pa = Edge(a, u);
            Vector3 pb = Edge(a, v);
            Vector3 pc = Edge(f.b.p, v - u);
            Vector3 q = (pa - p).sqrMagnitude < (pb - p).sqrMagnitude ? pa : pb;
            return (q - p).sqrMagnitude < (pc - p).sqrMagnitude ? q : pc;
        }

        static void FaceAdjacency(List<Face> patch, out Vector3[] centers, out Vector3[] normals,
            out List<int>[] neighbors)
        {
            int n = patch.Count;
            centers = new Vector3[n];
            normals = new Vector3[n];
            neighbors = new List<int>[n];
            for (int i = 0; i < n; i++) neighbors[i] = new List<int>();
            var edges = new Dictionary<(Vector3Int, Vector3Int), List<int>>();
            for (int i = 0; i < n; i++)
            {
                var f = patch[i];
                centers[i] = (f.a.p + f.b.p + f.c.p) / 3f;
                var nrm = Vector3.Cross(f.U, f.V);
                normals[i] = nrm.sqrMagnitude > 1e-20f ? nrm.normalized : Vector3.up;
                var a = Key(f.a.p); var b = Key(f.b.p); var c = Key(f.c.p);
                Edge(a, b, i); Edge(b, c, i); Edge(c, a, i);
            }
            foreach (var list in edges.Values)
            for (int i = 0; i < list.Count; i++)
            for (int j = i + 1; j < list.Count; j++)
            {
                if (!neighbors[list[i]].Contains(list[j])) neighbors[list[i]].Add(list[j]);
                if (!neighbors[list[j]].Contains(list[i])) neighbors[list[j]].Add(list[i]);
            }
            void Edge(Vector3Int p, Vector3Int q, int face)
            {
                if (Compare(p, q) > 0) (p, q) = (q, p);
                var key = (p, q);
                if (!edges.TryGetValue(key, out var list)) edges[key] = list = new List<int>();
                if (!list.Contains(face)) list.Add(face);
            }
        }

        static Vector3Int Key(Vector3 p) => Vector3Int.RoundToInt(p * 100000f);

        static int Compare(Vector3Int a, Vector3Int b)
        {
            int c = a.x.CompareTo(b.x);
            if (c != 0) return c;
            c = a.y.CompareTo(b.y);
            return c != 0 ? c : a.z.CompareTo(b.z);
        }

        static void ComputeGeometryField(List<List<Face>> patches, List<Candidate>[] pools, float spacing)
        {
            for (int p = 0; p < patches.Count; p++)
            {
                var patch = patches[p];
                if (patch.Count == 0) continue;
                FaceAdjacency(patch, out var centers, out var normals, out var neighbors);
                var raw = new float[patch.Count];
                for (int i = 0; i < patch.Count; i++)
                foreach (int j in neighbors[i])
                {
                    float dot = Mathf.Clamp(Vector3.Dot(normals[i], normals[j]), -1f, 1f);
                    float angle = Mathf.Acos(dot);
                    float dist = Vector3.Distance(centers[i], centers[j]);
                    raw[i] = Mathf.Max(raw[i], angle * spacing / Mathf.Max(dist, 1e-5f));
                }
                foreach (var c in pools[p]) c.geometry = raw[c.face];
            }
            Normalize(pools, c => c.geometry, (c, v) => c.geometry = v);
        }

        static void ComputeVisibilityField(List<List<Face>> patches, List<Candidate>[] pools, float spacing)
        {
            for (int p = 0; p < patches.Count; p++)
            {
                var patch = patches[p];
                if (patch.Count == 0) continue;
                FaceAdjacency(patch, out var centers, out _, out var neighbors);
                var tracer = new SelfTransfer(patch);
                var transfers = new Transfer[patch.Count];
                for (int i = 0; i < patch.Count; i++)
                    transfers[i] = tracer.Estimate(patch[i], At(patch[i], 1f / 3f, 1f / 3f), out _);
                var raw = new float[patch.Count];
                for (int i = 0; i < patch.Count; i++)
                foreach (int j in neighbors[i])
                {
                    float dist = Vector3.Distance(centers[i], centers[j]);
                    raw[i] = Mathf.Max(raw[i], transfers[i].Error(transfers[j]) * spacing / Mathf.Max(dist, 1e-5f));
                }
                foreach (var c in pools[p]) c.visibility = raw[c.face];
            }
            Normalize(pools, c => c.visibility, (c, v) => c.visibility = v);
        }

        static void Normalize(List<Candidate>[] pools, Func<Candidate, float> get, Action<Candidate, float> set)
        {
            double sum = 0;
            int count = 0;
            foreach (var pool in pools)
            foreach (var c in pool) { sum += get(c); count++; }
            float mean = count > 0 ? (float)(sum / count) : 0;
            foreach (var pool in pools)
            foreach (var c in pool)
            {
                float v = mean > 1e-8f ? get(c) / mean : 0f;
                set(c, Mathf.Min(4f, v));
            }
        }

        static float MeanField(List<Candidate>[] pools, Func<Candidate, float> get)
        {
            double sum = 0;
            int count = 0;
            foreach (var pool in pools)
            foreach (var c in pool) { sum += get(c); count++; }
            return count > 0 ? (float)(sum / count) : 0;
        }

        // ── 评估器场：把每片片的重建与权重指标投影回候选点 ─────────────

        static SurfaceEvaluator.Measurement[] ComputeEvaluationField(VGIPointLayout layout,
            List<List<Face>> patches, List<Candidate>[] pools, float spacing, FieldSettings settings)
        {
            foreach (var pool in pools)
            foreach (var c in pool) c.evaluation = 0f;

            var evaluator = new SurfaceEvaluator(layout, settings.evaluatorSamples, settings.evaluatorRays);
            var measurements = evaluator.Evaluate();

            var faceBase = new int[patches.Count + 1];
            for (int p = 0; p < patches.Count; p++) faceBase[p + 1] = faceBase[p] + patches[p].Count;
            int faceCount = faceBase[patches.Count];
            var lookup = new Dictionary<(Vector3Int, Vector3Int, Vector3Int), int>();
            for (int p = 0; p < patches.Count; p++)
            for (int fi = 0; fi < patches[p].Count; fi++)
            {
                var f = patches[p][fi];
                lookup[TriangleKey(f.a.p, f.b.p, f.c.p)] = faceBase[p] + fi;
            }

            var mesh = layout.mesh;
            var vertices = mesh.vertices;
            var triangles = mesh.triangles;
            var layoutFace = new int[triangles.Length / 3];
            for (int t = 0; t < layoutFace.Length; t++)
            {
                var key = TriangleKey(vertices[triangles[t * 3]], vertices[triangles[t * 3 + 1]], vertices[triangles[t * 3 + 2]]);
                layoutFace[t] = lookup.TryGetValue(key, out int id) ? id : -1;
            }

            var counts = new int[faceCount];
            var errors = new double[faceCount];
            var offsets = new double[faceCount];
            var peaks = new double[faceCount];
            var deficits = new double[faceCount];
            foreach (var m in measurements)
            {
                if ((uint)m.triangle >= (uint)layoutFace.Length) continue;
                int id = layoutFace[m.triangle];
                if (id < 0) continue;
                counts[id]++;
                float error = (m.rampX + m.rampY + m.rampZ + m.quadratic + m.step + m.gaussian + m.low + m.high + m.sh) / 9f;
                if (m.live == 0)
                {
                    error = Mathf.Max(error, 1f);
                    offsets[id] += layout.radius;
                    peaks[id] += 1f;
                    deficits[id] += 1f / .05f;
                }
                else
                {
                    errors[id] += error;
                    offsets[id] += m.offset;
                    peaks[id] += m.peak;
                    deficits[id] += 1f / Mathf.Max(m.effective, .05f);
                }
            }

            var raw = new float[faceCount];
            double sumError = 0, sumOffset = 0, sumPeak = 0, sumDeficit = 0;
            int valid = 0;
            for (int id = 0; id < faceCount; id++)
            {
                if (counts[id] == 0) continue;
                float k = 1f / counts[id];
                sumError += errors[id] * k;
                sumOffset += offsets[id] * k;
                sumPeak += peaks[id] * k;
                sumDeficit += deficits[id] * k;
                valid++;
            }
            float meanError = valid > 0 ? (float)(sumError / valid) : 1f;
            float meanOffset = valid > 0 ? (float)(sumOffset / valid) : 1f;
            float meanPeak = valid > 0 ? (float)(sumPeak / valid) : 1f;
            float meanDeficit = valid > 0 ? (float)(sumDeficit / valid) : 1f;
            for (int id = 0; id < faceCount; id++)
            {
                if (counts[id] == 0) continue;
                float k = 1f / counts[id];
                float e = (float)errors[id] * k / Mathf.Max(meanError, 1e-6f);
                float o = (float)offsets[id] * k / Mathf.Max(meanOffset, 1e-6f);
                float pk = (float)peaks[id] * k / Mathf.Max(meanPeak, 1e-6f);
                float d = (float)deficits[id] * k / Mathf.Max(meanDeficit, 1e-6f);
                raw[id] = (e + o + pk + d) * .25f;
            }
            for (int p = 0; p < patches.Count; p++)
            {
                foreach (var c in pools[p])
                {
                    int id = faceBase[p] + c.face;
                    c.evaluation = counts[id] > 0 ? raw[id] : 1f;
                }
            }
            Normalize(pools, c => c.evaluation, (c, v) => c.evaluation = v);
            return measurements;
        }

        static (Vector3Int, Vector3Int, Vector3Int) TriangleKey(Vector3 a, Vector3 b, Vector3 c)
        {
            var ka = Key(a); var kb = Key(b); var kc = Key(c);
            if (Compare(kb, ka) < 0) (ka, kb) = (kb, ka);
            if (Compare(kc, kb) < 0) (kb, kc) = (kc, kb);
            if (Compare(kb, ka) < 0) (ka, kb) = (kb, ka);
            return (ka, kb, kc);
        }

        // ── 加权 FPS 与布局/候选表重建 ───────────────────────────────

        static List<Candidate> SelectCandidates(List<Candidate> pool, int target, float spacing,
            float[] weights, bool weighted)
        {
            if (pool.Count == 0) throw new InvalidOperationException("Empty candidate pool");
            if (target > pool.Count) throw new ArgumentException("Target exceeds candidate pool");
            int n = pool.Count;
            var nearest = new float[n];
            Array.Fill(nearest, float.PositiveInfinity);
            var chosen = new List<Candidate>();
            // Keep the same starting phase as uniform FPS so a constant field
            // reproduces the base layout instead of rotating the sampling grid.
            int pick = n / 2;
            while (true)
            {
                chosen.Add(pool[pick]);
                if (target > 0 && chosen.Count >= target) break;
                var anchor = pool[pick].sample.p;
                int next = -1;
                float bestScore = -1f;
                float maxNearest = 0;
                for (int i = 0; i < n; i++)
                {
                    float d = (pool[i].sample.p - anchor).sqrMagnitude;
                    if (d < nearest[i]) nearest[i] = d;
                    if (nearest[i] > maxNearest) maxNearest = nearest[i];
                    if (nearest[i] == 0f) continue;
                    float score = weights[i] * nearest[i];
                    if (score > bestScore) { bestScore = score; next = i; }
                }
                if (next < 0 || (target <= 0 && maxNearest <= spacing * spacing)) break;
                pick = next;
            }
            return chosen;
        }

        static VGIPointLayout BuildLayout(List<List<Face>> patches, List<Candidate>[] selected,
            float spacing, string name, out int emptyCells)
        {
            var points = new List<Vector3>();
            var directions = new List<Vector3>();
            var firsts = new int[patches.Count];
            var counts = new int[patches.Count];
            var localFaces = new List<int>[patches.Count];
            for (int p = 0; p < patches.Count; p++)
            {
                firsts[p] = points.Count;
                counts[p] = selected[p].Count;
                localFaces[p] = new List<int>(counts[p]);
                foreach (var c in selected[p])
                {
                    points.Add(c.sample.p);
                    directions.Add(c.sample.n);
                    localFaces[p].Add(c.face);
                }
            }
            if (points.Count == 0 || points.Count > 1 << 24)
                throw new InvalidOperationException("Invalid point count for layout");

            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var coords = new List<Vector4>();
            var table = new List<int>();
            int totalCells = 0;
            emptyCells = 0;
            float radius = RadiusScale * spacing;
            float r2 = radius * radius;
            for (int p = 0; p < patches.Count; p++)
            {
                var patch = patches[p];
                int first = firsts[p], count = counts[p];
                var support = Reachability(patch, first, points, localFaces[p], spacing);
                for (int fi = 0; fi < patch.Count; fi++)
                {
                    var f = patch[fi];
                    int n = Mathf.Max(1, Mathf.CeilToInt(f.Size / spacing));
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
                    totalCells += cells;
                    for (int y = 0; y < n; y++)
                    for (int x = 0; x < n - y; x++)
                    {
                        var bounds = CellBounds(f, n, x, y);
                        int list = table.Count;
                        table[start++] = list;
                        table.Add(0);
                        for (int i = first; i < first + count; i++)
                            if (bounds.SqrDistance(points[i]) <= r2 &&
                                support[fi].Intersects(i, bounds, StepSquared(spacing)))
                                table.Add(i);
                        int length = table.Count - list - 1;
                        table[list] = length;
                        if (length == 0) emptyCells++;
                    }
                }
            }

            var layout = ScriptableObject.CreateInstance<VGIPointLayout>();
            layout.name = name + " points";
            layout.radius = radius;
            layout.cells = totalCells;
            layout.patches = patches.Count;
            layout.positions = points.ToArray();
            layout.normals = directions.ToArray();
            layout.table = table.ToArray();

            var mesh = new Mesh
            {
                name = name,
                indexFormat = positions.Count > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16
            };
            mesh.SetVertices(positions);
            mesh.SetNormals(normals);
            mesh.SetUVs(3, coords);
            var indices = new int[positions.Count];
            for (int i = 0; i < indices.Length; i++) indices[i] = i;
            mesh.SetTriangles(indices, 0);
            layout.mesh = mesh;
            return layout;
        }

        // 任意点位沿网格边图的可达性，供候选表排除跨缝与跨薄层的点。
        static Support[] Reachability(List<Face> patch, int first, List<Vector3> points, List<int> pointFaces, float spacing)
        {
            var result = new Support[patch.Count];
            for (int i = 0; i < patch.Count; i++) result[i] = new Support();
            if (patch.Count == 0 || pointFaces.Count == 0) return result;

            var original = new Graph();
            var triangles = new int[patch.Count * 3];
            for (int i = 0; i < patch.Count; i++)
            {
                var f = patch[i];
                int a = triangles[3 * i] = original.Add(f.a, i);
                int b = triangles[3 * i + 1] = original.Add(f.b, i);
                int c = triangles[3 * i + 2] = original.Add(f.c, i);
                original.Triangle(a, b, c);
            }
            var refined = new Graph();
            for (int i = 0; i < original.Count; i++) refined.Add(original.vertices[i], -1);
            for (int i = 0; i < patch.Count; i++)
                refined.Refine(triangles[3 * i], triangles[3 * i + 1], triangles[3 * i + 2], i, StepSquared(spacing));

            float limit = spacing * (RadiusScale * 1.12f + GraphStep);
            var faceNodes = new List<int>[patch.Count];
            for (int i = 0; i < patch.Count; i++) faceNodes[i] = new List<int>();
            for (int n = 0; n < refined.Count; n++)
            foreach (int fi in refined.incident[n])
                if (fi >= 0) faceNodes[fi].Add(n);
            var dist = new float[refined.Count];
            var queue = new SortedSet<(float cost, int id)>();
            for (int k = 0; k < pointFaces.Count; k++)
            {
                int globalId = first + k;
                var p = points[globalId];
                int faceIndex = pointFaces[k];
                Array.Fill(dist, float.PositiveInfinity);
                queue.Clear();
                // Start from refined nodes belonging to the containing face. Starting
                // from original corners alone fails for large triangles whose corners
                // are farther than the support radius.
                foreach (int n in faceNodes[faceIndex])
                {
                    float cost = Vector3.Distance(p, refined.P(n));
                    if (cost > limit) continue;
                    dist[n] = cost;
                    queue.Add((cost, n));
                }
                while (queue.Count > 0)
                {
                    var entry = queue.Min;
                    queue.Remove(entry);
                    if (entry.cost > dist[entry.id] + 1e-6f || entry.cost > limit) continue;
                    foreach (int j in refined.edges[entry.id])
                    {
                        float cost = entry.cost + Vector3.Distance(refined.P(entry.id), refined.P(j));
                        if (cost <= limit && cost < dist[j] - 1e-6f)
                        {
                            dist[j] = cost;
                            queue.Add((cost, j));
                        }
                    }
                }
                for (int n = 0; n < refined.Count; n++)
                {
                    if (dist[n] > limit) continue;
                    float remaining = Mathf.Max(0f, limit - dist[n]);
                    foreach (int fi in refined.incident[n])
                        if (fi >= 0) result[fi].Route(globalId, refined.P(n), remaining);
                }
                result[faceIndex].Add(globalId, p);
            }
            return result;
        }
    }
}
