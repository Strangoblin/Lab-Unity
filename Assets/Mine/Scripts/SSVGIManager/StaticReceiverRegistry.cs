using System;
using System.Collections.Generic;
using UnityEngine;

namespace Mine.SSVGI
{
    // Registry IDs survive enumeration order changes. Never reuse an ID after movement or removal.
    internal sealed class StaticReceiverRegistry
    {
        internal sealed class Entry
        {
            public MeshFilter filter;
            public MeshRenderer renderer;
            public Mesh mesh;
            public Matrix4x4 matrix;
            public int id;
            public bool active;
            public double resume;
        }

        readonly Dictionary<MeshFilter, Entry> _entries = new();
        readonly HashSet<MeshFilter> _seen = new();
        readonly List<MeshFilter> _removed = new();
        readonly List<GameObject> _roots = new();
        readonly List<MeshFilter> _filters = new();
        readonly List<Material> _materials = new();
        readonly Plane[] _planes = new Plane[6];
        double _nextScan;
        bool _automatic;
        int _serial;

        public void Invalidate() => _nextScan = 0;

        public bool Sync(SSVGIManager manager)
        {
            var now = Time.realtimeSinceStartupAsDouble;
            bool changed = false;
            if (!manager.discoverStatic || !_automatic || now >= _nextScan)
            {
                _automatic = manager.discoverStatic;
                _nextScan = now + 1;
                _seen.Clear();
                if (_automatic)
                {
                    manager.gameObject.scene.GetRootGameObjects(_roots);
                    foreach (var root in _roots)
                    {
                        root.GetComponentsInChildren(true, _filters);
                        foreach (var filter in _filters)
                            Register(filter);
                    }
                }
                else
                    foreach (var filter in manager.receivers)
                        Register(filter);

                _removed.Clear();
                foreach (var pair in _entries)
                    if (!_seen.Contains(pair.Key))
                        _removed.Add(pair.Key);
                foreach (var key in _removed)
                    _entries.Remove(key);
                changed = _removed.Count > 0;
            }

            foreach (var entry in _entries.Values)
            {
                var renderer = entry.renderer;
                bool active = renderer && entry.filter && renderer.enabled && !renderer.forceRenderingOff &&
                    renderer.gameObject.activeInHierarchy &&
                    (manager.staticLayers.value & (1 << renderer.gameObject.layer)) != 0;
                if (active)
                {
                    var matrix = renderer.localToWorldMatrix;
                    if (entry.matrix != matrix || entry.mesh != entry.filter.sharedMesh)
                    {
                        entry.matrix = matrix;
                        entry.mesh = entry.filter.sharedMesh;
                        entry.resume = now + 0.5;
                    }
                    active = now >= entry.resume && entry.mesh && matrix.determinant != 0;
                }
                if (active == entry.active)
                    continue;
                entry.active = active;
                entry.id = ++_serial;
                changed = true;
            }
            return changed;

            void Register(MeshFilter filter)
            {
                if (!filter || filter.gameObject.scene != manager.gameObject.scene ||
                    !filter.TryGetComponent<MeshRenderer>(out var renderer) || renderer.isPartOfStaticBatch ||
                    !filter.sharedMesh || filter.GetComponentInParent<Rigidbody>() ||
                    filter.GetComponentInParent<Animator>() || filter.GetComponentInParent<Animation>())
                    return;
                renderer.GetSharedMaterials(_materials);
                if (_materials.Count == 0 || _materials.Count != filter.sharedMesh.subMeshCount)
                    return;
                for (int i = 0; i < _materials.Count; i++)
                    if (!_materials[i] || _materials[i].renderQueue > 2500 ||
                        filter.sharedMesh.GetTopology(i) != MeshTopology.Triangles)
                        return;
                if (!_seen.Add(filter))
                    return;
                if (_entries.TryGetValue(filter, out var old) && old.renderer == renderer)
                    return;
                _entries[filter] = new Entry { filter = filter, renderer = renderer, mesh = filter.sharedMesh,
                    matrix = renderer.localToWorldMatrix };
            }
        }

        internal bool Visible(Camera camera, List<Entry> result = null)
        {
            GeometryUtility.CalculateFrustumPlanes(camera, _planes);
            foreach (var entry in _entries.Values)
            {
                if (!entry.active || (camera.cullingMask & (1 << entry.renderer.gameObject.layer)) == 0 ||
                    !GeometryUtility.TestPlanesAABB(_planes, entry.renderer.bounds))
                    continue;
                if (result == null)
                    return true;
                result.Add(entry);
            }
            return result != null && result.Count > 0;
        }
    }
}
