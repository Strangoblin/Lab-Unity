using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Mine.SSVGI
{
    /// <summary>单个静态接收网格的只读快照。索引与 sharedMesh 完全一致。</summary>
    internal sealed class VGIReceiverGeometry : IDisposable
    {
        struct Vertex
        {
            public Vector4 positionWS;
            public Vector4 normalWS;
        }

        MeshFilter _filter;
        uint _indexCount;
        public Mesh Mesh { get; private set; }
        public Matrix4x4 Matrix { get; private set; }
        public GraphicsBuffer Vertices { get; private set; }

        internal bool Sync(SSVGIManager owner)
        {
            var filter = owner.receiver;
            var mesh = filter ? filter.sharedMesh : null;
            if (!mesh || !mesh.isReadable || mesh.vertexCount == 0 || mesh.subMeshCount != 1 ||
                mesh.GetTopology(0) != MeshTopology.Triangles || mesh.GetBaseVertex(0) != 0 ||
                mesh.GetIndexCount(0) == 0 || !mesh.HasVertexAttribute(VertexAttribute.Normal) ||
                filter.gameObject.scene != owner.gameObject.scene || !filter.gameObject.activeInHierarchy ||
                !filter.TryGetComponent<MeshRenderer>(out var renderer) || !renderer.enabled ||
                renderer.forceRenderingOff || renderer.isPartOfStaticBatch || renderer.additionalVertexStreams ||
                !renderer.sharedMaterial || renderer.sharedMaterial.renderQueue > (int)RenderQueue.GeometryLast)
                return Clear();

            var matrix = renderer.localToWorldMatrix;
            if (Mathf.Approximately(matrix.determinant, 0))
                return Clear();
            if (_filter == filter && Mesh == mesh && Matrix.Equals(matrix) &&
                Vertices.count == mesh.vertexCount && _indexCount == mesh.GetIndexCount(0))
                return false;

            var positions = mesh.vertices;
            var normals = mesh.normals;
            var normalMatrix = matrix.inverse.transpose;
            var data = new Vertex[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                data[i].positionWS = matrix.MultiplyPoint3x4(positions[i]);
                data[i].normalWS = normalMatrix.MultiplyVector(normals[i]).normalized;
            }

            Dispose();
            Vertices = new GraphicsBuffer(GraphicsBuffer.Target.Structured, data.Length, 8 * sizeof(float));
            Vertices.SetData(data);
            _filter = filter;
            Mesh = mesh;
            Matrix = matrix;
            _indexCount = mesh.GetIndexCount(0);
            return true;
        }

        bool Clear()
        {
            if (Vertices == null)
                return false;
            Dispose();
            return true;
        }

        public void Dispose()
        {
            Vertices?.Dispose();
            Vertices = null;
            Mesh = null;
            _filter = null;
        }
    }
}
