using UnityEngine;
using System;
using System.Collections.Generic;

namespace Mine.Surfaces.Editor
{
    /// <summary>小屋的跨实例探针预览。整屋共享，隔离查看时只使用所选实例。</summary>
    public sealed class CottageProbes : IDisposable
    {
        public sealed class Layer
        {
            public int Samples, Shared, CrossInstance, EmptyTriangles, MatchedTriangles;
            public double EmptyArea, MatchedArea;
            internal GraphicsBuffer Markers, Coverage;
        }

        public SurfaceProbeSet Set { get; }
        public int Selection { get; }
        private readonly CottagePreview _preview;
        private readonly Layer[] _layers = new Layer[SurfaceSampleLod.MaxLevel + 1];

        internal CottageProbes(CottagePreview preview, int selection)
        {
            _preview = preview;
            Selection = selection;
            var anchors = new List<SurfaceProbeSet.Anchor>();
            for (int i = 0; i < preview.Instances.Count; i++)
            {
                if (selection >= 0 && selection != i)
                    continue;
                var item = preview.Instances[i];
                var lod = preview.GetSamples(i);
                for (int j = 0; j < lod.Indices.Count; j++)
                {
                    int id = lod.Indices[j];
                    var point = lod.Sampling.Points[id];
                    var position = item.Matrix.MultiplyPoint3x4(item.Surface.Evaluate(point.Face, point.BC));
                    int last = 0;
                    while (last < SurfaceSampleLod.MaxLevel && j < lod.Count(last + 1))
                        last++;
                    anchors.Add(new SurfaceProbeSet.Anchor(position, FaceCross(item, point.Face).normalized, i, id, last));
                }
            }
            Set = new SurfaceProbeSet(anchors, preview.Spacing);
        }

        private static Vector3 FaceCross(CottagePreview.Instance item, int face)
        {
            var mesh = item.Surface;
            int a = face * 3;
            var p = mesh.Positions[mesh.Corners[a].Point];
            var ab = mesh.Positions[mesh.Corners[a + 1].Point] - p;
            var ac = mesh.Positions[mesh.Corners[a + 2].Point] - p;
            return Vector3.Cross(item.Matrix.MultiplyVector(ab), item.Matrix.MultiplyVector(ac));
        }

        public Layer GetLayer(int level)
        {
            if (_layers[level] != null)
                return _layers[level];

            var layer = new Layer();
            var members = new int[Set.Count(level)];
            var crossInstance = new bool[members.Length];
            for (int i = 0; i < Set.Anchors.Count; i++)
            {
                var a = Set.Anchors[i];
                if (a.LastLevel < level)
                    continue;
                int owner = Set.Owners[i];
                members[owner]++;
                layer.Samples++;
                if (a.Instance != Set.Anchors[Set.Probes[owner].AnchorIndex].Instance)
                    crossInstance[owner] = true;
            }

            var markers = new List<Vector4>(members.Length * 2);
            for (int i = 0; i < members.Length; i++)
            {
                var a = Set.Anchors[Set.Probes[i].AnchorIndex];
                if (members[i] > 1) layer.Shared++;
                if (crossInstance[i]) layer.CrossInstance++;
                AddMarker(markers, a.Position, a.Normal, members[i] > 1 ? 1 : 0);
            }

            var coverage = new List<Vector4>();
            for (int i = 0; i < _preview.Instances.Count; i++)
                if (Selection < 0 || Selection == i)
                    CheckEmptyPatches(i, level, layer, coverage);

            _layers[level] = layer;
            layer.Markers = Upload(markers);
            layer.Coverage = Upload(coverage);
            return layer;
        }

        // ════════════════════════════════════════════════════════════
        //  无点面片 — 每个三角形重心查询一次，按三角形面积估计候选覆盖
        // ════════════════════════════════════════════════════════════

        private void CheckEmptyPatches(int index, int level, Layer layer, List<Vector4> markers)
        {
            var item = _preview.Instances[index];
            var lod = _preview.GetSamples(index);
            var grid = lod.Sampling;
            var occupied = new bool[grid.PatchCount];
            for (int j = 0; j < lod.Count(level); j++)
                occupied[grid.Points[lod.Indices[j]].Patch] = true;
            for (int face = 0; face < grid.PatchByFace.Count; face++)
            {
                int patch = grid.PatchByFace[face];
                if (patch < 0 || occupied[patch])
                    continue;
                var p = item.Matrix.MultiplyPoint3x4(item.Surface.Evaluate(face, Vector2.one / 3));
                var cross = FaceCross(item, face);
                double area = 0.5 * cross.magnitude;
                var normal = cross.normalized;
                bool found = Set.Find(p, normal, level) >= 0;
                layer.EmptyTriangles++;
                layer.EmptyArea += area;
                if (found)
                {
                    layer.MatchedTriangles++;
                    layer.MatchedArea += area;
                }
                AddMarker(markers, p, normal, found ? 2 : 3);
            }
        }

        private static void AddMarker(List<Vector4> data, Vector3 p, Vector3 n, int kind)
        {
            data.Add(new Vector4(p.x, p.y, p.z, kind));
            data.Add(n);
        }

        private static GraphicsBuffer Upload(List<Vector4> data)
        {
            if (data.Count == 0)
                return null;
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, data.Count, 16);
            buffer.SetData(data);
            return buffer;
        }

        public void Dispose()
        {
            foreach (var layer in _layers)
            {
                layer?.Markers?.Dispose();
                layer?.Coverage?.Dispose();
            }
        }
    }
}
