using UnityEngine;
using System;
using System.Collections.Generic;

namespace Mine.Surfaces
{
    /// <summary>每个采样点独立保存一份观测。只有接收位置查询时才插值邻近探针。</summary>
    public sealed class SurfaceProbeSet
    {
        public readonly struct Probe
        {
            public readonly Vector3 Position, Normal;
            public readonly int Instance, Sample, LastLevel;

            public Probe(Vector3 position, Vector3 normal, int instance, int sample, int lastLevel)
            {
                Position = position;
                Normal = normal.normalized;
                Instance = instance;
                Sample = sample;
                LastLevel = lastLevel;
            }
        }

        public const float NormalThreshold = 0.8f;
        private const float RadiusInCells = 1.5f;
        private const int Levels = SurfaceSampleLod.MaxLevel + 1;
        private readonly int[] _counts = new int[Levels];
        private readonly Dictionary<Vector3Int, int>[] _heads = new Dictionary<Vector3Int, int>[Levels];
        private readonly int[][] _next = new int[Levels][];
        private readonly float _spacing;

        public float PlaneTolerance { get; }
        public IReadOnlyList<Probe> Probes { get; }
        public int Count(int level) => _counts[level];
        public float Radius(int level) => RadiusInCells * _spacing * (1 << level);

        public static void AppendInstance(List<Probe> points, int instance, SurfaceMesh mesh,
            Matrix4x4 matrix, SurfaceSampleLod lod)
        {
            var normalMatrix = matrix.inverse.transpose;
            for (int j = 0; j < lod.Indices.Count; j++)
            {
                int id = lod.Indices[j];
                var point = lod.Sampling.Points[id];
                var position = matrix.MultiplyPoint3x4(mesh.Evaluate(point.Face, point.BC));
                int a = point.Face * 3;
                var origin = mesh.Positions[mesh.Corners[a].Point];
                var normal = Vector3.Cross(mesh.Positions[mesh.Corners[a+1].Point] - origin,
                    mesh.Positions[mesh.Corners[a+2].Point] - origin);
                normal = normalMatrix.MultiplyVector(normal);
                float length = normal.magnitude;
                if (!(length > 0))
                    throw new ArgumentException("Degenerate probe transform.", nameof(matrix));
                int last = 0;
                while (last < SurfaceSampleLod.MaxLevel && j < lod.Count(last + 1))
                    last++;
                points.Add(new Probe(position, normal / length, instance, id, last));
            }
        }

        // ════════════════════════════════════════════════════════════
        //  一点一探针 — 固定粗档前缀，位置、法线和源采样点身份原样保留
        // ════════════════════════════════════════════════════════════

        public SurfaceProbeSet(IReadOnlyList<Probe> source, float spacing)
        {
            if (!(spacing > 0) || !float.IsFinite(spacing))
                throw new ArgumentOutOfRangeException(nameof(spacing));
            _spacing = spacing;
            PlaneTolerance = Mathf.Min(0.04f, spacing * 0.2f);
            var probes = new Probe[source.Count];
            int index = 0;
            for (int level = SurfaceSampleLod.MaxLevel; level >= 0; level--)
            {
                for (int i = 0; i < source.Count; i++)
                {
                    var p = source[i];
                    if (p.LastLevel != level)
                        continue;
                    if (!float.IsFinite(p.Position.sqrMagnitude) || !(p.Normal.sqrMagnitude > 0.99f))
                        throw new ArgumentException("Invalid surface probe.", nameof(source));
                    probes[index++] = p;
                }
                _counts[level] = index;
            }
            if (index != source.Count)
                throw new ArgumentException("Invalid probe level.", nameof(source));
            Probes = Array.AsReadOnly(probes);
        }

        private void Index(int level, float radius)
        {
            var cells = new Dictionary<Vector3Int, int>();
            var next = new int[Count(level)];
            for (int i = 0; i < next.Length; i++)
            {
                var cell = Vector3Int.FloorToInt(Probes[i].Position / radius);
                next[i] = cells.TryGetValue(cell, out int prev) ? prev : -1;
                cells[cell] = i;
            }
            _heads[level] = cells;
            _next[level] = next;
        }

        // ════════════════════════════════════════════════════════════
        //  接收端 — 几何覆盖与颜色重建共用同一套距离、方向和双侧切平面筛选
        // ════════════════════════════════════════════════════════════

        public int Support(Vector3 position, Vector3 normal, int level)
        {
            Query(position, normal, level, null, out int count);
            return count;
        }

        /// <summary>按 Probes 顺序传入线性 RGB 和置信度。返回零置信度表示没有有效邻点。</summary>
        public Vector4 Interpolate(Vector3 position, Vector3 normal, int level, IReadOnlyList<Vector4> observations)
        {
            if (observations == null || observations.Count < Count(level))
                throw new ArgumentException("Missing active probe observations.", nameof(observations));
            return Query(position, normal, level, observations, out _);
        }

        private Vector4 Query(Vector3 position, Vector3 normal, int level, IReadOnlyList<Vector4> light, out int support)
        {
            float radius = Radius(level);
            if (_heads[level] == null)
                Index(level, radius);

            normal.Normalize();
            var key = Vector3Int.FloorToInt(position / radius);
            support = 0;
            float total = 0;
            Vector4 sum = default;
            for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
            for (int z = -1; z <= 1; z++)
            {
                if (!_heads[level].TryGetValue(key + new Vector3Int(x, y, z), out int first))
                    continue;
                for (int j = first; j >= 0; j = _next[level][j])
                {
                    var p = Probes[j];
                    var delta = p.Position - position;
                    float d2 = delta.sqrMagnitude / (radius * radius);
                    float alignment = Vector3.Dot(normal, p.Normal);
                    if (d2 >= 1 || alignment < NormalThreshold ||
                        Mathf.Abs(Vector3.Dot(normal, delta)) > PlaneTolerance ||
                        Mathf.Abs(Vector3.Dot(p.Normal, delta)) > PlaneTolerance)
                        continue;
                    support++;
                    if (light == null)
                        continue;

                    float shape = (1 - d2) * (1 - d2) * alignment / Mathf.Max(d2, 1e-6f);
                    var value = light[j];
                    if (!(value.w > 0) || !float.IsFinite(value.w) || !float.IsFinite(value.x) ||
                        !float.IsFinite(value.y) || !float.IsFinite(value.z))
                        continue;
                    total += shape;
                    float confidence = Mathf.Clamp01(value.w);
                    value.w = 1;
                    sum += value * (shape * confidence);
                }
            }
            if (sum.w <= 0)
                return Vector4.zero;
            float weight = sum.w;
            sum /= weight;
            sum.w = weight / total;
            return sum;
        }
    }
}
