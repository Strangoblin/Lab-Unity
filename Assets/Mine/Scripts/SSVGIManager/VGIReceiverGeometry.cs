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
            public VGIPointLayout layout;
            public MeshFilter filter;
            public GraphicsBuffer[] lodQueries;
            public int[] lodCounts;
            public float[] lodRadii;
            public GraphicsBuffer progressiveQuery;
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
        readonly Dictionary<Mesh, GraphicsBuffer[]> _queries = new();
        readonly Dictionary<Mesh, GraphicsBuffer> _progressiveQueries = new();
        public IEnumerable<GraphicsBuffer> Queries
        {
            get
            {
                foreach (var buffers in _queries.Values)
                foreach (var buffer in buffers)
                    if (buffer != null) yield return buffer;
                foreach (var buffer in _progressiveQueries.Values)
                    if (buffer != null) yield return buffer;
            }
        }
        TransformData[] _transforms;
        public IReadOnlyList<Batch> Batches => _batches;
        public GraphicsBuffer Vertices { get; private set; }
        public GraphicsBuffer Transforms { get; private set; }
        public int HistoryCount { get; private set; }

        internal void Sync(SSVGIManager owner)
        {
            bool pointsOnly = owner.UsesPointLayouts;
            _next.Clear();
            _seen.Clear();
            var receivers = owner.receivers ?? Array.Empty<MeshFilter>();
            for (int index = 0; index < receivers.Length; index++)
            {
                var filter = receivers[index];
                if (!filter || !_seen.Add(filter) || filter.gameObject.scene != owner.gameObject.scene ||
                    (pointsOnly && owner.UsesStaticReceivers && !owner.IncludesReceiver(filter.gameObject)) ||
                    !filter.gameObject.activeInHierarchy || !filter.TryGetComponent<MeshRenderer>(out var renderer) ||
                    !renderer.enabled || renderer.forceRenderingOff || (!pointsOnly && renderer.isPartOfStaticBatch) ||
                    renderer.additionalVertexStreams || !renderer.sharedMaterial ||
                    renderer.sharedMaterial.renderQueue > (int)RenderQueue.GeometryLast)
                    continue;
                var source = filter.sharedMesh;
                if (!source) continue;
                var layout = pointsOnly ? owner.LayoutFor(index, source, renderer.isPartOfStaticBatch) : null;
                var mesh = pointsOnly && layout ? layout.mesh : source;
                if (!mesh || !mesh.isReadable || mesh.vertexCount == 0 || mesh.subMeshCount != 1 ||
                    mesh.GetTopology(0) != MeshTopology.Triangles || mesh.GetBaseVertex(0) != 0 ||
                    mesh.GetIndexCount(0) == 0 || !mesh.HasVertexAttribute(VertexAttribute.Normal))
                    continue;
                // Only legacy scenes without baked layouts use raw mesh vertices.
                if (pointsOnly && (!layout || layout.positions == null || layout.positions.Length == 0 ||
                    layout.normals == null || layout.normals.Length != layout.positions.Length ||
                    layout.table == null || layout.table.Length <= layout.cells || layout.cells < 1 ||
                    !(layout.radius > 0) || !mesh.HasVertexAttribute(VertexAttribute.TexCoord3) ||
                    mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord3) != 4))
                    continue;
                if (pointsOnly && layout.HasLod &&
                    (layout.levelRadii == null || layout.levelTables == null || layout.levelTableOffsets == null ||
                     layout.levelCounts.Length != layout.levelRadii.Length ||
                     layout.levelTableOffsets.Length != layout.levelCounts.Length + 1))
                    continue;
                var matrix = renderer.isPartOfStaticBatch ? filter.transform.localToWorldMatrix : renderer.localToWorldMatrix;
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
                        GraphicsBuffer[] buffers;
                        if (first.layout.HasLod)
                        {
                            int levels = first.layout.levelCounts.Length;
                            buffers = new GraphicsBuffer[levels];
                            for (int k = 0; k < levels; k++)
                            {
                                int begin = first.layout.levelTableOffsets[k];
                                int length = first.layout.levelTableOffsets[k + 1] - begin;
                                var slice = new int[length];
                                Array.Copy(first.layout.levelTables, begin, slice, 0, length);
                                buffers[k] = new GraphicsBuffer(GraphicsBuffer.Target.Structured, length, sizeof(int));
                                buffers[k].SetData(slice);
                            }
                        }
                        else
                        {
                            var table = first.layout.table;
                            var query = new GraphicsBuffer(GraphicsBuffer.Target.Structured, table.Length, sizeof(int));
                            query.SetData(table);
                            buffers = new[] { query };
                        }
                        _queries.Add(mesh, buffers);
                        if (first.layout.progressiveTable != null && first.layout.progressiveTable.Length > 0)
                        {
                            var progressive = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                                first.layout.progressiveTable.Length, sizeof(int));
                            progressive.SetData(first.layout.progressiveTable);
                            _progressiveQueries.Add(mesh, progressive);
                        }
                    }
                    for (int i = 0; i < first.count; i++)
                        vertices.Add(new Vertex { positionOS = positions[i], normalOS = normals[i] });
                }
                if (first.layout && first.layout.HasLod)
                {
                    var buffers = _queries[mesh];
                    _batches.Add(new Batch
                    {
                        mesh = mesh, layer = first.layer, firstInstance = start, firstVertex = offset,
                        query = buffers[0], radius = first.layout.levelRadii[0],
                        firstHistory = HistoryCount, stride = first.count, matrices = new Matrix4x4[1],
                        layout = first.layout, filter = first.filter,
                        lodQueries = buffers, lodCounts = first.layout.levelCounts, lodRadii = first.layout.levelRadii,
                        progressiveQuery = _progressiveQueries.TryGetValue(mesh, out var pq) ? pq : null
                    });
                    HistoryCount = checked(HistoryCount + first.count);
                    start++;
                    continue;
                }
                int end = start + 1;
                while (!first.layout && end < _current.Count && end - start < 250 &&
                    _current[end].mesh == mesh && _current[end].layer == first.layer &&
                    !(_current[end].layout && _current[end].layout.HasLod))
                    end++;
                _batches.Add(new Batch
                {
                    mesh = mesh, layer = first.layer, firstInstance = start, firstVertex = offset,
                    query = first.layout ? _queries[mesh][0] : null, radius = first.layout ? first.layout.radius : 0,
                    firstHistory = HistoryCount, stride = first.count, matrices = new Matrix4x4[end - start],
                    filter = first.filter, layout = first.layout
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
            foreach (var buffers in _queries.Values)
            foreach (var query in buffers)
                query?.Dispose();
            _queries.Clear();
            foreach (var query in _progressiveQueries.Values)
                query?.Dispose();
            _progressiveQueries.Clear();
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
