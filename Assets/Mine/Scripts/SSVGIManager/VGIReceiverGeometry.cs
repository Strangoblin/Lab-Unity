using UnityEngine;
using System;
using System.Collections.Generic;

namespace Mine.SSVGI
{
    /// <summary>一份绑定对应一个接收实例。只在绑定或空间状态变化时重建顶点缓冲。</summary>
    internal sealed class VGIReceiverGeometry : IDisposable
    {
        internal readonly struct Receiver
        {
            public readonly MeshFilter filter;
            public readonly Mesh mesh;
            public readonly Matrix4x4 matrix;
            public readonly int layer;
            public readonly VGIProbeAsset layout;
            public readonly float spacing;
            public readonly bool available;
            readonly Hash128 _revision;
            readonly Bounds _bounds;

            internal Receiver(VGIProbeBinding binding, SSVGIManager owner)
            {
                this = default;
                filter = binding.filter;
                layout = binding.layout;
                if (!filter || !layout)
                    return;
                _revision = layout.Revision;
                mesh = filter.sharedMesh;
                if (!mesh || filter.gameObject.scene != owner.gameObject.scene ||
                    !filter.TryGetComponent<MeshRenderer>(out var renderer) ||
                    renderer.isPartOfStaticBatch || !renderer.enabled || renderer.forceRenderingOff ||
                    !renderer.gameObject.activeInHierarchy || mesh.subMeshCount != 1 ||
                    mesh.GetTopology(0) != MeshTopology.Triangles)
                    return;

                layer = filter.gameObject.layer;
                matrix = renderer.localToWorldMatrix;
                _bounds = mesh.bounds;
                available = layout.TryGetWorldSpacing(_bounds, matrix, out spacing);
            }

            internal bool Matches(in Receiver other) =>
                filter == other.filter && mesh == other.mesh && layout == other.layout &&
                _revision == other._revision && available == other.available && layer == other.layer &&
                matrix == other.matrix && _bounds == other._bounds;
        }

        Receiver[] _snapshot = Array.Empty<Receiver>();
        internal Receiver[] Entries { get; private set; } = Array.Empty<Receiver>();
        internal SSVGIProbeGeometry ProbeGeometry { get; private set; }
        internal uint Revision { get; private set; }

        internal bool Sync(SSVGIManager manager)
        {
            var bindings = manager.ProbeBindings;
            bool changed = bindings.Length != _snapshot.Length;
            if (changed)
                _snapshot = new Receiver[bindings.Length];
            for (int i = 0; i < bindings.Length; i++)
            {
                var current = new Receiver(bindings[i], manager);
                if (_snapshot[i].Matches(current))
                    continue;
                _snapshot[i] = current;
                changed = true;
            }
            if (!changed)
                return false;

            var unique = new HashSet<MeshFilter>();
            var duplicate = new HashSet<MeshFilter>();
            foreach (var entry in _snapshot)
                if (entry.filter && !unique.Add(entry.filter))
                    duplicate.Add(entry.filter);

            var entries = new List<Receiver>(_snapshot.Length);
            foreach (var entry in _snapshot)
                if (entry.available && !duplicate.Contains(entry.filter))
                    entries.Add(entry);

            Entries = entries.ToArray();
            ProbeGeometry?.Dispose();
            ProbeGeometry = Entries.Length > 0 ? new SSVGIProbeGeometry(Entries) : null;
            Revision++;
            return true;
        }

        public void Dispose()
        {
            ProbeGeometry?.Dispose();
            ProbeGeometry = null;
            Entries = _snapshot = Array.Empty<Receiver>();
        }
    }
}
