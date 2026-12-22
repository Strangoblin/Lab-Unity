using UnityEngine;
using System;
using System.Runtime.InteropServices;

namespace Mine.SSVGI
{
    /// <summary>资产顶点在世界空间中的 GPU 副本，所有相机共享几何及各档邻域索引。</summary>
    internal sealed class SSVGIProbeGeometry : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Vertex
        {
            public Vector4 positionLayer;
            public Vector4 normalSpacing;
        }

        const int Levels = VGIProbeAsset.MaxLevel + 1;
        readonly GraphicsBuffer[] _grids = new GraphicsBuffer[Levels];
        readonly int[] _counts = new int[Levels];
        readonly Vertex[] _vertices;
        readonly float _maxSpacing;
        internal GraphicsBuffer Anchors { get; }
        internal int Count(int level) => _counts[level];

        // ════════════════════════════════════════════════════════════
        //  粗档优先排列，各级共用一个连续前缀和稳定的历史地址
        // ════════════════════════════════════════════════════════════
        internal SSVGIProbeGeometry(VGIReceiverGeometry.Receiver[] entries)
        {
            int total = 0;
            foreach (var entry in entries)
            {
                total = checked(total + entry.layout.Count);
                _maxSpacing = Mathf.Max(_maxSpacing, entry.spacing);
            }

            _vertices = new Vertex[total];
            int index = 0;
            for (int level = Levels - 1; level >= 0; level--)
            {
                foreach (var entry in entries)
                {
                    var normalMatrix = entry.matrix.inverse.transpose;
                    for (int i = 0; i < entry.layout.Count; i++)
                    {
                        var vertex = entry.layout[i];
                        if (vertex.lastLevel != level)
                            continue;
                        ref var data = ref _vertices[index++];
                        data.positionLayer = entry.matrix.MultiplyPoint3x4(vertex.position);
                        data.positionLayer.w = entry.layer;
                        data.normalSpacing = normalMatrix.MultiplyVector(vertex.normal).normalized;
                        data.normalSpacing.w = entry.spacing;
                    }
                }
                _counts[level] = index;
            }

            Anchors = new GraphicsBuffer(GraphicsBuffer.Target.Structured, total, Marshal.SizeOf<Vertex>());
            Anchors.SetData(_vertices);
        }

        // ════════════════════════════════════════════════════════════
        //  空间索引 — 把 27 个相邻格展开到连续区间，像素只需访问一个桶
        // ════════════════════════════════════════════════════════════

        internal GraphicsBuffer Grid(int level, out Vector4 parameters)
        {
            int count = Count(level);
            int buckets = Mathf.NextPowerOfTwo(Mathf.Clamp(count * 4, 256, 1 << 23));
            float radiusScale = 1.5f * (1 << level);
            float inverseRadius = 1f / (_maxSpacing * radiusScale);
            parameters = new Vector4(inverseRadius, radiusScale, 0.8f, buckets - 1);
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
                    var cell = Vector3Int.FloorToInt((Vector3)_vertices[i].positionLayer * inverseRadius);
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
            Anchors.Dispose();
            foreach (var grid in _grids)
                grid?.Dispose();
        }
    }
}
