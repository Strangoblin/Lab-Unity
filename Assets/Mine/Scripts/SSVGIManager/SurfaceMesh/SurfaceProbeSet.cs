using UnityEngine;
using System;
using System.Collections.Generic;

namespace Mine.Surfaces
{
    /// <summary>从静态世界空间锚点构建单方向漫反射探针。每个探针保留一个真实表面采集位置。</summary>
    public sealed class SurfaceProbeSet
    {
        public readonly struct Anchor
        {
            public readonly Vector3 Position, Normal;
            public readonly int Instance, Sample, LastLevel;

            public Anchor(Vector3 position, Vector3 normal, int instance, int sample, int lastLevel)
            {
                Position = position;
                Normal = normal.normalized;
                Instance = instance;
                Sample = sample;
                LastLevel = lastLevel;
            }
        }

        public readonly struct Probe
        {
            public readonly Vector3 Position, Normal;
            public readonly int AnchorIndex, Members;

            internal Probe(Vector3 position, Vector3 normal, int anchor, int members)
            {
                Position = position;
                Normal = normal;
                AnchorIndex = anchor;
                Members = members;
            }
        }

        public const float NormalThreshold = 0.8f;
        public float Radius { get; }
        public float PlaneTolerance { get; }
        public IReadOnlyList<Anchor> Anchors { get; }
        public IReadOnlyList<Probe> Probes { get; }
        public IReadOnlyList<int> Owners { get; }
        private readonly int[] _counts = new int[SurfaceSampleLod.MaxLevel + 1];
        private readonly Dictionary<Vector3Int, int>[] _heads = new Dictionary<Vector3Int, int>[SurfaceSampleLod.MaxLevel + 1];
        private readonly int[][] _next = new int[SurfaceSampleLod.MaxLevel + 1][];
        private readonly float _spacing;

        public int Count(int level) => _counts[level];

        // ════════════════════════════════════════════════════════════
        //  聚类 — 粗档锚点优先，后续细档只追加探针。同组所有成员必须两两兼容。
        // ════════════════════════════════════════════════════════════

        public SurfaceProbeSet(IReadOnlyList<Anchor> source, float spacing)
        {
            if (!(spacing > 0) || !float.IsFinite(spacing))
                throw new ArgumentOutOfRangeException(nameof(spacing));
            _spacing = spacing;
            Radius = 0.9f * spacing;
            PlaneTolerance = Mathf.Min(0.04f, spacing * 0.2f);
            var anchors = new Anchor[source.Count];
            var owners = new int[source.Count];
            var links = new int[source.Count];
            for (int i = 0; i < anchors.Length; i++)
            {
                var a = source[i];
                if (a.LastLevel < 0 || a.LastLevel > SurfaceSampleLod.MaxLevel ||
                    !float.IsFinite(a.Position.sqrMagnitude) || !(a.Normal.sqrMagnitude > 0.99f))
                    throw new ArgumentException("Invalid surface anchor.", nameof(source));
                anchors[i] = a;
            }

            var seeds = new List<int>();
            var heads = new Dictionary<Vector3Int, int>();
            var next = new int[anchors.Length];
            for (int level = SurfaceSampleLod.MaxLevel; level >= 0; level--)
            {
                for (int i = 0; i < anchors.Length; i++)
                {
                    var a = anchors[i];
                    if (a.LastLevel != level)
                        continue;
                    var key = Vector3Int.FloorToInt(a.Position / Radius);
                    int owner = -1;
                    float nearest = Radius * Radius;
                    for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                    {
                        if (!heads.TryGetValue(key + new Vector3Int(x, y, z), out int first))
                            continue;
                        for (int j = first; j >= 0; j = next[j])
                        {
                            int seed = seeds[j];
                            float distance = (a.Position - anchors[seed].Position).sqrMagnitude;
                            if (distance > nearest || !Accepts(seed, a))
                                continue;
                            nearest = distance;
                            owner = j;
                        }
                    }

                    if (owner < 0)
                    {
                        owner = seeds.Count;
                        seeds.Add(i);
                        next[owner] = heads.TryGetValue(key, out int prev) ? prev : -1;
                        heads[key] = owner;
                        links[i] = -1;
                    }
                    else
                    {
                        int seed = seeds[owner];
                        links[i] = links[seed];
                        links[seed] = i;
                    }
                    owners[i] = owner;
                }
                _counts[level] = seeds.Count;
            }

            var probes = new Probe[seeds.Count];
            for (int j = 0; j < probes.Length; j++)
            {
                Vector3 position = default, normal = default;
                int count = 0;
                for (int i = seeds[j]; i >= 0; i = links[i])
                {
                    position += anchors[i].Position;
                    normal += anchors[i].Normal;
                    count++;
                }
                probes[j] = new Probe(position / count, normal.normalized, seeds[j], count);
            }
            Anchors = Array.AsReadOnly(anchors);
            Owners = Array.AsReadOnly(owners);
            Probes = Array.AsReadOnly(probes);

            bool Accepts(int seed, Anchor a)
            {
                for (int i = seed; i >= 0; i = links[i])
                    if (!Compatible(a.Position, a.Normal, anchors[i].Position, anchors[i].Normal, Radius * Radius))
                        return false;
                return true;
            }
        }

        private bool Compatible(Vector3 p, Vector3 n, Vector3 q, Vector3 m, float radiusSquared)
        {
            var delta = q - p;
            return delta.sqrMagnitude <= radiusSquared && Vector3.Dot(n, m) >= NormalThreshold &&
                Mathf.Abs(Vector3.Dot(n, delta)) <= PlaneTolerance &&
                Mathf.Abs(Vector3.Dot(m, delta)) <= PlaneTolerance;
        }

        // ════════════════════════════════════════════════════════════
        //  接收 — 用当前档的空间索引查找同向近邻，同时检查中心和采集锚点
        // ════════════════════════════════════════════════════════════

        public int Find(Vector3 position, Vector3 normal, int level)
        {
            float radius = _spacing * (1 << level);
            if (_heads[level] == null)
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

            normal.Normalize();
            var key = Vector3Int.FloorToInt(position / radius);
            float nearest = radius * radius;
            int match = -1;
            for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
            for (int z = -1; z <= 1; z++)
            {
                if (!_heads[level].TryGetValue(key + new Vector3Int(x, y, z), out int first))
                    continue;
                for (int j = first; j >= 0; j = _next[level][j])
                {
                    var p = Probes[j];
                    var a = Anchors[p.AnchorIndex];
                    if (!Compatible(position, normal, p.Position, p.Normal, nearest) ||
                        !Compatible(position, normal, a.Position, a.Normal, radius * radius))
                        continue;
                    nearest = (position - p.Position).sqrMagnitude;
                    match = j;
                }
            }
            return match;
        }

        /// <summary>每个启用探针一份线性 RGB 和置信度。零置信度表示缺测，黑色可以是有效观测。</summary>
        public void Resolve(int level, IReadOnlyList<Vector4> observations, Vector4[] output)
        {
            int count = Count(level);
            if (observations.Count != Anchors.Count || output.Length < count || ReferenceEquals(observations, output))
                throw new ArgumentException("Expected separate anchor inputs and probe outputs.");
            Array.Clear(output, 0, output.Length);
            for (int i = 0; i < Anchors.Count; i++)
            {
                if (Anchors[i].LastLevel < level)
                    continue;
                var value = observations[i];
                if (!(value.w > 0) || !float.IsFinite(value.x) || !float.IsFinite(value.y) || !float.IsFinite(value.z))
                    continue;
                float weight = Mathf.Clamp01(value.w);
                value.w = 1;
                output[Owners[i]] += value * weight;
            }
            for (int j = 0; j < count; j++)
            {
                float sum = output[j].w;
                if (sum > 0)
                {
                    output[j] /= sum;
                    output[j].w = Mathf.Min(1, sum);
                }
            }
        }
    }
}
