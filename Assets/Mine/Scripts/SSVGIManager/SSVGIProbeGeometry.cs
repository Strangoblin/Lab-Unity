using UnityEngine;
using System;
using System.Collections.Generic;
using Mine.Surfaces;

namespace Mine.SSVGI
{
    /// <summary>静态接收器的世界空间探针及按 LOD 延迟创建的 GPU 邻域索引。</summary>
    internal sealed class SSVGIProbeGeometry : IDisposable
    {
        internal readonly SurfaceProbeSet Set;
        private readonly GraphicsBuffer[] _grids = new GraphicsBuffer[SurfaceSampleLod.MaxLevel + 1];

        internal SSVGIProbeGeometry(IReadOnlyList<VGIReceiverGeometry.Receiver> entries, float spacing)
        {
            var templates = new Dictionary<Mesh, SurfaceMesh>();
            var points = new List<SurfaceProbeSet.Probe>();
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (!entry.available || entry.matrix.determinant == 0)
                    continue;
                if (entry.layout)
                {
                    entry.layout.AppendInstance(points, i, entry.matrix);
                    continue;
                }
                if (!templates.TryGetValue(entry.mesh, out var surface))
                {
                    surface = SurfaceMeshBuilder.Build(entry.mesh);
                    templates.Add(entry.mesh, surface);
                }
                var lod = new SurfaceSampleLod(SurfaceSampling.Build(surface, entry.matrix, spacing));
                SurfaceProbeSet.AppendInstance(points, i, surface, entry.matrix, lod);
            }
            Set = new SurfaceProbeSet(points, spacing);
        }

        internal void Upload(GraphicsBuffer anchors, IReadOnlyList<VGIReceiverGeometry.Receiver> entries)
        {
            var data = new VGIReceiverGeometry.AnchorPair[Set.Count(0)];
            for (int i = 0; i < data.Length; i++)
            {
                var p = Set.Probes[i];
                data[i].positionA = p.Position;
                data[i].positionA.w = entries[p.Instance].layer + 1;
                data[i].normalA = p.Normal;
                data[i].normalA.w = 1;
            }
            anchors.SetData(data);
        }

        // ════════════════════════════════════════════════════════════
        //  空间索引 — 把 27 个相邻格展开到连续区间，像素只需访问一个桶
        // ════════════════════════════════════════════════════════════

        internal GraphicsBuffer Grid(int level, out Vector4 parameters)
        {
            int count = Set.Count(level);
            int buckets = Mathf.NextPowerOfTwo(Mathf.Clamp(count * 4, 256, 1 << 23));
            float inverseRadius = 1f / Set.Radius(level);
            parameters = new Vector4(inverseRadius, Set.PlaneTolerance, SurfaceProbeSet.NormalThreshold, buckets - 1);
            if (_grids[level] != null)
                return _grids[level];

            int header = buckets + 1;
            var packed = new int[checked(header + 27 * count)];
            Fill(false);
            int end = header;
            for (int i = 0; i < buckets; i++)
            {
                end += packed[i];
                packed[i] = end;
            }
            packed[buckets] = end;
            Fill(true);

            _grids[level] = new GraphicsBuffer(GraphicsBuffer.Target.Structured, packed.Length, sizeof(int));
            _grids[level].SetData(packed);
            return _grids[level];

            void Fill(bool write)
            {
                for (int i = 0; i < count; i++)
                {
                    var cell = Vector3Int.FloorToInt(Set.Probes[i].Position * inverseRadius);
                    for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                    {
                        // 27 个偏移在低 8 位各不相同。其他格的哈希冲突由片元距离检查剔除。
                        int bucket = unchecked((cell.x+x)*73856093 + (cell.y+y)*19349663 +
                            (cell.z+z)*83492791) & (buckets - 1);
                        if (write)
                            packed[--packed[bucket]] = i;
                        else
                            packed[bucket]++;
                    }
                }
            }
        }

        public void Dispose()
        {
            foreach (var grid in _grids)
                grid?.Dispose();
        }
    }
}
