using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.RenderGraphModule;

namespace Mine.SSVGI
{
    // Per-instance lifetime is independent of camera history offsets, LOD and visibility.
    internal sealed class StaticGICache : IDisposable
    {
        sealed class Entry
        {
            public VGIPointLayout layout;
            public Matrix4x4 matrix;
            public GraphicsBuffer buffer;
        }

        readonly Dictionary<MeshFilter, Entry> _entries = new();
        readonly List<MeshFilter> _removed = new();
        GraphicsBuffer _empty;

        static GraphicsBuffer Allocate(int count)
        {
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, sizeof(float) * 4);
            buffer.SetData(new Vector4[count]);
            return buffer;
        }

        // Imported once so RenderGraph orders gather writes before the receiver draw.
        internal sealed class Frame
        {
            public BufferHandle empty;
            public BufferHandle[] buffers;
            public float confidence, targetWeight;
            public bool capture;
        }

        public Frame Prepare(RenderGraph graph, SSVGIManager manager)
        {
            _empty ??= Allocate(1);
            var frame = new Frame { empty = graph.ImportBuffer(_empty) };
            _removed.Clear();
            foreach (var pair in _entries)
            {
                var filter = pair.Key;
                if (!filter || !filter.gameObject.isStatic || !pair.Value.layout ||
                    !filter.transform.localToWorldMatrix.Equals(pair.Value.matrix))
                    _removed.Add(filter);
            }
            foreach (var filter in _removed)
            {
                _entries[filter].buffer.Dispose();
                _entries.Remove(filter);
            }

            if (manager.giMode == SSVGIManager.GIMode.Dynamic || manager.input != SSVGIManager.InputMode.DiffuseGI)
                return frame;

            var batches = manager.Geometry.Batches;
            frame.buffers = new BufferHandle[batches.Count];
            frame.confidence = Mathf.Clamp01(manager.staticConfidence);
            frame.targetWeight = Mathf.Max(1f, manager.staticWeight);
            for (int i = 0; i < batches.Count; i++)
            {
                var batch = batches[i];
                if (!batch.layout || !batch.filter.gameObject.isStatic) continue;
                if (_entries.TryGetValue(batch.filter, out var entry) &&
                    (entry.layout != batch.layout || entry.buffer.count != batch.stride))
                {
                    entry.buffer.Dispose();
                    _entries.Remove(batch.filter);
                    entry = null;
                }
                if (entry == null)
                {
                    if (!manager.updateStaticGI) continue;
                    entry = new Entry { layout = batch.layout, matrix = batch.filter.transform.localToWorldMatrix,
                        buffer = Allocate(batch.stride) };
                    _entries.Add(batch.filter, entry);
                }
                frame.buffers[i] = graph.ImportBuffer(entry.buffer);
                frame.capture |= manager.updateStaticGI;
            }
            return frame;
        }

        public Vector4[] Read(MeshFilter filter)
        {
            if (!filter || !_entries.TryGetValue(filter, out var entry)) return Array.Empty<Vector4>();
            var values = new Vector4[entry.buffer.count];
            entry.buffer.GetData(values);
            return values;
        }

        public void Dispose()
        {
            foreach (var entry in _entries.Values) entry.buffer.Dispose();
            _entries.Clear();
            _empty?.Dispose();
            _empty = null;
        }
    }
}
