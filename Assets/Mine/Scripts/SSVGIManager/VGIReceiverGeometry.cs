using UnityEngine;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ReceiverSampling = Mine.SSVGI.SSVGIManager.ReceiverSampling;

namespace Mine.SSVGI
{
    /// <summary>共享接收几何。持有实例登记、顶点锚点和探针索引，不持有相机观测。</summary>
    internal sealed class VGIReceiverGeometry : IDisposable
    {
        internal StaticReceiverRegistry StaticRegistry { get; private set; }
        internal int VertexCount { get; private set; }
        internal uint ReceiverRevision { get; private set; }
        internal GraphicsBuffer Anchors { get; private set; }
        internal SSVGIProbeGeometry ProbeGeometry { get; private set; }
        float _builtSpacing;
        ReceiverSampling _sampling;
        VGIProbeBinding[] _bindings = Array.Empty<VGIProbeBinding>();
        Hash128[] _revisions = Array.Empty<Hash128>();
        internal IReadOnlyList<Receiver> Entries => _entries;

        [StructLayout(LayoutKind.Sequential)]
        internal struct AnchorPair
        {
            public Vector4 positionA, normalA, positionB, normalB;
        }

        internal sealed class Receiver
        {
            public MeshFilter filter;
            public MeshRenderer renderer;
            public Mesh mesh;
            public int offset;
            public int sourceCount;
            public AnchorPair[] localAnchors;
            public Matrix4x4 matrix;
            public uint generation;
            public uint uploadedGeneration;
            public int layer;
            public bool available;
            public bool compatible;
            public VGIProbeAsset layout;
            public Bounds bounds;
        }

        readonly List<Receiver> _entries = new();
        (MeshFilter filter, Mesh mesh)[] _registered = Array.Empty<(MeshFilter, Mesh)>();
        readonly HashSet<MeshFilter> _unsupported = new();
        bool _ready;

        // ════════════════════════════════════════════════════════════
        //  同步登记 — 只有重新分配槽位时才要求所有相机丢弃旧缓冲
        // ════════════════════════════════════════════════════════════
        internal bool Sync(SSVGIManager manager)
        {
            if (manager.sampling == ReceiverSampling.StaticVGI)
            {
                bool switched = StaticRegistry == null;
                if (switched)
                {
                    Dispose();
                    StaticRegistry = new StaticReceiverRegistry();
                }
                if (StaticRegistry.Sync(manager))
                    ReceiverRevision++;
                return switched;
            }

            var receivers = manager.receivers;
            bool authored = manager.sampling == ReceiverSampling.AuthoredProbes;
            bool probes = authored || manager.sampling == ReceiverSampling.SurfaceProbes;
            bool rebuild = !_ready || receivers.Length != _registered.Length || manager.sampling != _sampling ||
                (probes && _builtSpacing != manager.Spacing) || (authored && BindingsChanged(manager.ProbeBindings));
            for (int i = 0; !rebuild && i < receivers.Length; i++)
            {
                var filter = receivers[i];
                rebuild = filter != _registered[i].filter || (filter && filter.sharedMesh != _registered[i].mesh);
            }
            foreach (var entry in _entries)
            {
                if (rebuild)
                    break;
                rebuild = !entry.filter || !entry.renderer || entry.filter.sharedMesh != entry.mesh ||
                    !entry.mesh || entry.mesh.vertexCount != entry.sourceCount ||
                    (probes && (entry.matrix != entry.renderer.localToWorldMatrix ||
                        entry.available != (entry.compatible && IsAvailable(entry.renderer)) ||
                        entry.layer != entry.renderer.gameObject.layer || (authored && entry.mesh.bounds != entry.bounds)));
            }
            if (!rebuild)
                return false;
            Rebuild(manager, probes);
            ReceiverRevision++;
            return true;
        }

        internal void InvalidateAnchors()
        {
            foreach (var entry in _entries)
                entry.generation++;
        }

        internal void RefreshReceivers()
        {
            if (StaticRegistry != null || ProbeGeometry != null)
                return;
            bool changed = false;
            foreach (var entry in _entries)
            {
                var current = entry.renderer.localToWorldMatrix;
                bool available = IsAvailable(entry.renderer);
                int layer = entry.renderer.gameObject.layer;
                if (entry.matrix == current && entry.generation == entry.uploadedGeneration &&
                    entry.available == available && entry.layer == layer)
                    continue;
                if (entry.matrix != current)
                {
                    entry.matrix = current;
                    entry.generation++;
                }
                entry.available = available;
                entry.layer = layer;
                Upload(entry);
                changed = true;
            }
            if (changed)
                ReceiverRevision++;
        }

        static bool IsAvailable(MeshRenderer renderer) => renderer.enabled && !renderer.forceRenderingOff &&
            renderer.gameObject.activeInHierarchy;

        bool BindingsChanged(VGIProbeBinding[] bindings)
        {
            if (_bindings.Length != bindings.Length)
                return true;
            for (int i = 0; i < bindings.Length; i++)
            {
                var layout = bindings[i].layout;
                if (_bindings[i].mesh != bindings[i].mesh || _bindings[i].layout != layout ||
                    _revisions[i] != (layout ? layout.Revision : default))
                    return true;
            }
            return false;
        }

        Dictionary<Mesh, VGIProbeAsset> IndexBindings(VGIProbeBinding[] bindings)
        {
            _bindings = (VGIProbeBinding[])bindings.Clone();
            _revisions = new Hash128[bindings.Length];
            var layouts = new Dictionary<Mesh, VGIProbeAsset>();
            for (int i = 0; i < bindings.Length; i++)
            {
                var binding = bindings[i];
                _revisions[i] = binding.layout ? binding.layout.Revision : default;
                if (binding.mesh && !layouts.TryAdd(binding.mesh, binding.layout))
                    layouts[binding.mesh] = null;
            }
            return layouts;
        }

        // ════════════════════════════════════════════════════════════
        //  资产只提供局部点位，实例仍按接收列表登记和绘制
        // ════════════════════════════════════════════════════════════
        void Rebuild(SSVGIManager manager, bool probes)
        {
            Dispose();
            _sampling = manager.sampling;
            bool authored = _sampling == ReceiverSampling.AuthoredProbes;
            var layouts = authored ? IndexBindings(manager.ProbeBindings) : null;
            _registered = new (MeshFilter, Mesh)[manager.receivers.Length];
            var seen = new HashSet<MeshFilter>();
            for (int i = 0; i < manager.receivers.Length; i++)
            {
                var filter = manager.receivers[i];
                _registered[i] = (filter, filter ? filter.sharedMesh : null);
                if (!filter || !seen.Add(filter))
                    continue;
                var mesh = filter.sharedMesh;
                if (!filter.TryGetComponent<MeshRenderer>(out var renderer) || !mesh || (!authored && !mesh.isReadable) ||
                    mesh.subMeshCount != 1 || mesh.vertexCount == 0 || mesh.GetTopology(0) != MeshTopology.Triangles ||
                    mesh.GetBaseVertex(0) != 0 || renderer.isPartOfStaticBatch || filter.gameObject.scene != manager.gameObject.scene)
                {
                    if (_unsupported.Add(filter))
                        Debug.LogWarning("VGI requires a local, unbatched, single triangle submesh with base vertex zero. Runtime sampling also requires Read/Write.", filter);
                    continue;
                }

                var entry = new Receiver
                {
                    filter = filter, renderer = renderer, mesh = mesh, offset = VertexCount,
                    matrix = renderer.localToWorldMatrix, generation = 1, sourceCount = mesh.vertexCount,
                    localAnchors = probes ? null : BuildAnchors(mesh),
                    compatible = true, layer = renderer.gameObject.layer
                };
                if (authored)
                {
                    entry.bounds = mesh.bounds;
                    entry.compatible = layouts.TryGetValue(mesh, out entry.layout) && entry.layout &&
                        entry.layout.Fits(entry.bounds, entry.matrix, manager.Spacing);
                    if (!entry.compatible && _unsupported.Add(filter))
                        Debug.LogWarning($"VGI skipped {filter.name}. Check unique layout binding, bounds and uniform scale × spacing.", filter);
                }
                entry.available = entry.compatible && IsAvailable(renderer);
                VertexCount += mesh.vertexCount;
                _entries.Add(entry);
            }

            if (probes)
            {
                _builtSpacing = manager.Spacing;
                ProbeGeometry = new SSVGIProbeGeometry(_entries, _builtSpacing);
                VertexCount = ProbeGeometry.Set.Count(0);
            }
            _ready = true;
            if (VertexCount == 0)
                return;
            Anchors = new GraphicsBuffer(GraphicsBuffer.Target.Structured, VertexCount, Marshal.SizeOf<AnchorPair>());
            if (probes)
            {
                ProbeGeometry.Upload(Anchors, _entries);
                return;
            }
            foreach (var entry in _entries)
                Upload(entry);
        }

        // ════════════════════════════════════════════════════════════
        //  原顶点路径 — 局部候选点按实例变换，代次变化只重传该区间
        // ════════════════════════════════════════════════════════════
        static AnchorPair[] BuildAnchors(Mesh mesh)
        {
            var positions = mesh.vertices;
            var normals = mesh.normals;
            var indices = mesh.GetIndices(0);
            var anchors = new AnchorPair[positions.Length];
            for (int i = 0; i < indices.Length; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                var faceNormal = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                if (faceNormal.sqrMagnitude < 1e-12f)
                    continue;
                faceNormal.Normalize();
                AddAnchor(a, b, c, faceNormal);
                AddAnchor(b, c, a, faceNormal);
                AddAnchor(c, a, b, faceNormal);
            }
            return anchors;

            void AddAnchor(int i, int j, int k, Vector3 faceNormal)
            {
                var offset = ((positions[j] - positions[i]) + (positions[k] - positions[i])) * 0.08f;
                var position = positions[i] + Vector3.ClampMagnitude(offset, 0.16f);
                var normal = normals.Length == positions.Length ? normals[i] : faceNormal;
                if (Vector3.Dot(normal, faceNormal) < 0.35f)
                    return;
                ref var pair = ref anchors[i];
                var p = new Vector4(position.x, position.y, position.z, 1);
                var n = new Vector4(normal.x, normal.y, normal.z, 0);
                if (pair.positionA.w == 0)
                    (pair.positionA, pair.normalA) = (p, n);
                else if (pair.positionB.w == 0)
                    (pair.positionB, pair.normalB) = (p, n);
            }
        }

        void Upload(Receiver entry)
        {
            var normalMatrix = entry.matrix.inverse.transpose;
            var world = new AnchorPair[entry.localAnchors.Length];
            for (int i = 0; i < world.Length; i++)
            {
                var source = entry.localAnchors[i];
                world[i] = new AnchorPair
                {
                    positionA = TransformPoint(source.positionA),
                    normalA = TransformNormal(source.normalA),
                    positionB = TransformPoint(source.positionB),
                    normalB = TransformNormal(source.normalB)
                };
            }
            entry.uploadedGeneration = entry.generation;
            Anchors.SetData(world, 0, entry.offset, world.Length);

            Vector4 TransformPoint(Vector4 value)
            {
                Vector3 position = entry.matrix.MultiplyPoint3x4(value);
                // Zero marks a missing anchor. Otherwise w stores layer + 1 for camera-specific filtering.
                float layer = entry.available && value.w != 0 ? entry.layer + 1 : 0;
                return new Vector4(position.x, position.y, position.z, layer);
            }
            Vector4 TransformNormal(Vector4 value)
            {
                Vector3 normal = normalMatrix.MultiplyVector(value).normalized;
                return new Vector4(normal.x, normal.y, normal.z, entry.generation);
            }
        }

        public void Dispose()
        {
            StaticRegistry = null;
            ProbeGeometry?.Dispose();
            ProbeGeometry = null;
            Anchors?.Dispose();
            Anchors = null;
            VertexCount = 0;
            _entries.Clear();
            _registered = Array.Empty<(MeshFilter, Mesh)>();
            _bindings = Array.Empty<VGIProbeBinding>();
            _revisions = Array.Empty<Hash128>();
            _ready = false;
        }
    }
}
