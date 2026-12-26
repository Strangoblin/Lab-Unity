using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Mine.SSVGI
{
    /// <summary>每份 Mesh 只上传一次局部顶点。相邻同网格、同层实例共用一个绘制批次。</summary>
    internal sealed class VGIReceiverGeometry : IDisposable
    {
        struct Vertex
        {
            public Vector4 positionOS, normalOS;
        }

        struct TransformData
        {
            public Matrix4x4 toWorld, normalToWorld;
        }

        public sealed class Batch
        {
            public Mesh mesh;
            public GraphicsBuffer query;
            public float radius;
            public int layer, firstInstance, firstVertex, firstHistory, stride;
            public Matrix4x4[] matrices;
            public bool Visible(int mask) => (mask & (1 << layer)) != 0;
        }

        readonly struct Instance
        {
            public readonly MeshFilter filter;
            public readonly Mesh mesh;
            public readonly VGIPointLayout layout;
            public readonly int count, layer;
            public readonly uint indices;
            public readonly Matrix4x4 matrix;

            public Instance(MeshFilter filter, Mesh mesh, Matrix4x4 matrix, VGIPointLayout layout)
            {
                this.filter = filter;
                this.mesh = mesh;
                this.matrix = matrix;
                this.layout = layout;
                count = layout ? layout.positions.Length : mesh.vertexCount;
                indices = mesh.GetIndexCount(0);
                layer = filter.gameObject.layer;
            }

            public bool SameLayout(in Instance other) => filter == other.filter && mesh == other.mesh &&
                layout == other.layout && count == other.count && indices == other.indices && layer == other.layer;
        }

        readonly HashSet<MeshFilter> _seen = new();
        readonly List<Instance> _current = new();
        readonly List<Instance> _next = new();
        readonly List<Batch> _batches = new();
        readonly Dictionary<Mesh, GraphicsBuffer> _queries = new();
        public IEnumerable<GraphicsBuffer> Queries => _queries.Values;
        public bool HasPoints => _queries.Count != 0;
        TransformData[] _transforms;
        public IReadOnlyList<Batch> Batches => _batches;
        public GraphicsBuffer Vertices { get; private set; }
        public GraphicsBuffer Transforms { get; private set; }
        public int HistoryCount { get; private set; }

        internal void Sync(SSVGIManager owner, bool pointsOnly = false)
        {
            _next.Clear();
            _seen.Clear();
            foreach (var filter in owner.receivers ?? Array.Empty<MeshFilter>())
            {
                if (!filter || !_seen.Add(filter) || filter.gameObject.scene != owner.gameObject.scene ||
                    !filter.gameObject.activeInHierarchy || !filter.TryGetComponent<MeshRenderer>(out var renderer) ||
                    !renderer.enabled || renderer.forceRenderingOff || renderer.isPartOfStaticBatch ||
                    renderer.additionalVertexStreams || !renderer.sharedMaterial ||
                    renderer.sharedMaterial.renderQueue > (int)RenderQueue.GeometryLast)
                    continue;
                var mesh = filter.sharedMesh;
                if (!mesh || !mesh.isReadable || mesh.vertexCount == 0 || mesh.subMeshCount != 1 ||
                    mesh.GetTopology(0) != MeshTopology.Triangles || mesh.GetBaseVertex(0) != 0 ||
                    mesh.GetIndexCount(0) == 0 || !mesh.HasVertexAttribute(VertexAttribute.Normal))
                    continue;
                var layout = owner.LayoutFor(mesh);
                // The separate SSGI Vertex/Hybrid renderer still consumes raw mesh vertices.
                if (pointsOnly && (!layout || layout.positions == null || layout.positions.Length == 0 ||
                    layout.normals == null || layout.normals.Length != layout.positions.Length ||
                    layout.table == null || layout.table.Length <= layout.cells || layout.cells < 1 ||
                    !(layout.radius > 0) || !mesh.HasVertexAttribute(VertexAttribute.TexCoord3) ||
                    mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord3) != 4))
                    continue;
                var matrix = renderer.localToWorldMatrix;
                if (!Mathf.Approximately(matrix.determinant, 0))
                    _next.Add(new Instance(filter, mesh, matrix, layout));
            }

            bool rebuild = _next.Count != _current.Count;
            for (int i = 0; !rebuild && i < _next.Count; i++)
                rebuild = !_next[i].SameLayout(_current[i]);
            if (rebuild)
            {
                owner.ResetHistory();
                Rebuild();
            }

            bool upload = rebuild;
            foreach (var batch in _batches)
            for (int j = 0; j < batch.matrices.Length; j++)
            {
                int i = batch.firstInstance + j;
                var matrix = _next[i].matrix;
                if (!rebuild && _current[i].matrix.Equals(matrix))
                    continue;
                if (!rebuild)
                    owner.InvalidateRange(batch.firstHistory + j * batch.stride, batch.stride);
                _current[i] = _next[i];
                batch.matrices[j] = matrix;
                _transforms[i] = new TransformData { toWorld = matrix, normalToWorld = matrix.inverse.transpose };
                upload = true;
            }
            if (upload && Transforms != null)
                Transforms.SetData(_transforms);
        }

        void Rebuild()
        {
            ReleaseBuffers();
            _current.Clear();
            _current.AddRange(_next);
            if (_current.Count == 0)
                return;

            var offsets = new Dictionary<Mesh, int>();
            var vertices = new List<Vertex>();
            for (int start = 0; start < _current.Count;)
            {
                var first = _current[start];
                var mesh = first.mesh;
                if (!offsets.TryGetValue(mesh, out int offset))
                {
                    offsets.Add(mesh, offset = vertices.Count);
                    var positions = first.layout ? first.layout.positions : mesh.vertices;
                    var normals = first.layout ? first.layout.normals : mesh.normals;
                    if (first.layout)
                    {
                        var table = first.layout.table;
                        var query = new GraphicsBuffer(GraphicsBuffer.Target.Structured, table.Length, sizeof(int));
                        _queries.Add(mesh, query);
                        query.SetData(table);
                    }
                    for (int i = 0; i < first.count; i++)
                        vertices.Add(new Vertex { positionOS = positions[i], normalOS = normals[i] });
                }
                int end = start + 1;
                while (end < _current.Count && end - start < 250 &&
                    _current[end].mesh == mesh && _current[end].layer == first.layer)
                    end++;
                _batches.Add(new Batch
                {
                    mesh = mesh, layer = first.layer, firstInstance = start, firstVertex = offset,
                    query = first.layout ? _queries[mesh] : null, radius = first.layout ? first.layout.radius : 0,
                    firstHistory = HistoryCount, stride = first.count, matrices = new Matrix4x4[end - start]
                });
                HistoryCount = checked(HistoryCount + (end - start) * first.count);
                start = end;
            }
            Vertices = new GraphicsBuffer(GraphicsBuffer.Target.Structured, vertices.Count, 8 * sizeof(float));
            Vertices.SetData(vertices);
            _transforms = new TransformData[_current.Count];
            Transforms = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _current.Count, 32 * sizeof(float));
        }

        void ReleaseBuffers()
        {
            foreach (var query in _queries.Values)
                query.Dispose();
            _queries.Clear();
            Vertices?.Dispose();
            Transforms?.Dispose();
            Vertices = Transforms = null;
            _transforms = null;
            _batches.Clear();
            HistoryCount = 0;
        }

        public void Dispose()
        {
            ReleaseBuffers();
            _current.Clear();
            _next.Clear();
            _seen.Clear();
        }
    }
}
