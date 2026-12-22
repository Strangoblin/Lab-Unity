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
        private float _builtSpacing;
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
        }

        readonly List<Receiver> _entries = new();
        MeshFilter[] _registered = Array.Empty<MeshFilter>();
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
            bool probes = manager.sampling == ReceiverSampling.SurfaceProbes;
            bool rebuild = !_ready || receivers.Length != _registered.Length ||
                probes != (ProbeGeometry != null) || (probes && _builtSpacing != manager.Spacing);
            for (int i = 0; !rebuild && i < receivers.Length; i++)
                rebuild = receivers[i] != _registered[i];
            foreach (var entry in _entries)
            {
                if (rebuild)
                    break;
                rebuild = !entry.filter || !entry.renderer || entry.filter.sharedMesh != entry.mesh ||
                    !entry.mesh || entry.mesh.vertexCount != entry.sourceCount ||
                    (probes && (entry.matrix != entry.renderer.localToWorldMatrix ||
                        entry.available != IsAvailable(entry.renderer) || entry.layer != entry.renderer.gameObject.layer));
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

        void Rebuild(SSVGIManager manager, bool probes)
        {
            Dispose();
            _registered = (MeshFilter[])manager.receivers.Clone();
            var seen = new HashSet<MeshFilter>();
            foreach (var filter in _registered)
            {
                if (!filter || !seen.Add(filter))
                    continue;
                var mesh = filter.sharedMesh;
                if (!filter.TryGetComponent<MeshRenderer>(out var renderer) || !mesh || !mesh.isReadable ||
                    mesh.subMeshCount != 1 || mesh.vertexCount == 0 || mesh.GetTopology(0) != MeshTopology.Triangles ||
                    mesh.GetBaseVertex(0) != 0 || renderer.isPartOfStaticBatch || filter.gameObject.scene != manager.gameObject.scene)
                {
                    if (_unsupported.Add(filter))
                        Debug.LogWarning("SSVGI requires a readable, single-submesh triangle mesh with base vertex zero and no static batching.", filter);
                    continue;
                }

                var entry = new Receiver
                {
                    filter = filter, renderer = renderer, mesh = mesh, offset = VertexCount,
                    matrix = renderer.localToWorldMatrix, generation = 1, sourceCount = mesh.vertexCount,
                    localAnchors = probes ? null : BuildAnchors(mesh),
                    available = IsAvailable(renderer), layer = renderer.gameObject.layer
                };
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
            _registered = Array.Empty<MeshFilter>();
            _ready = false;
        }
    }
}
