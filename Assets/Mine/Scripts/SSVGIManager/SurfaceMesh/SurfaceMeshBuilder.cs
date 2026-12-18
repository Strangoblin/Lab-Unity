using UnityEngine;
using System;
using System.Collections.Generic;
using static Mine.Surfaces.SurfaceMesh;

namespace Mine.Surfaces
{
    /// <summary>从可读三角网格构建表面。仅沿唯一、反向、两端法线连续的边连接角点。</summary>
    public static class SurfaceMeshBuilder
    {
        private const float NormalAgreement = 0.9999f;

        public static SurfaceMesh Build(Mesh mesh)
        {
            if (!mesh || !mesh.isReadable)
                throw new ArgumentException("A readable mesh is required.", nameof(mesh));

            var vertices = mesh.vertices;
            var normals = mesh.normals;
            var faces = new List<Face>();
            var source = new List<int>();
            var directions = new List<Vector3>();
            int skippedFaces = 0, skippedSubmeshes = 0;

            for (int part = 0; part < mesh.subMeshCount; part++)
            {
                if (mesh.GetTopology(part) != MeshTopology.Triangles)
                {
                    skippedSubmeshes++;
                    continue;
                }

                int[] indices = mesh.GetIndices(part, true);
                for (int i = 0; i < indices.Length; i += 3)
                {
                    var a = vertices[indices[i]];
                    var cross = Vector3.Cross(vertices[indices[i + 1]] - a, vertices[indices[i + 2]] - a);
                    float area = cross.magnitude;
                    if (!(area > 0f) || !float.IsFinite(area))
                    {
                        skippedFaces++;
                        continue;
                    }

                    faces.Add(new Face(part, i / 3));
                    for (int k = i; k < i + 3; k++)
                    {
                        int id = indices[k];
                        var n = normals.Length == vertices.Length ? normals[id].normalized : Vector3.zero;
                        source.Add(id);
                        directions.Add(n.sqrMagnitude > 0f ? n : cross / area);
                    }
                }
            }

            var opposite = new int[source.Count];
            var kinds = new EdgeKind[source.Count];
            var parent = new int[source.Count];
            for (int i = 0; i < parent.Length; i++)
                parent[i] = i;
            ConnectEdges(vertices, source, directions, faces, opposite, kinds, parent);

            // 首次出现的角点决定稳定点序，字典遍历顺序不参与编号。
            var points = new List<Vector3>();
            var pointNormals = new List<Vector3>();
            var corners = new Corner[source.Count];
            var ids = new int[source.Count];
            Array.Fill(ids, -1);
            for (int i = 0; i < source.Count; i++)
            {
                int root = Find(parent, i);
                if (ids[root] < 0)
                {
                    ids[root] = points.Count;
                    points.Add(vertices[source[i]]);
                    pointNormals.Add(directions[i]);
                }
                corners[i] = new Corner(source[i], ids[root], opposite[i], kinds[i]);
            }
            return new SurfaceMesh(faces.ToArray(), corners, points.ToArray(), pointNormals.ToArray(),
                skippedFaces, skippedSubmeshes);
        }

        // ════════════════════════════════════════════════════════════
        //  邻接 — 先统计完整边的出现次数，再判定是否可以连接
        // ════════════════════════════════════════════════════════════

        private static void ConnectEdges(Vector3[] vertices, List<int> source, List<Vector3> normals,
            List<Face> faces, int[] opposite, EdgeKind[] kinds, int[] parent)
        {
            var locations = new Dictionary<Vector3, int>();
            var position = new int[source.Count];
            for (int i = 0; i < source.Count; i++)
            {
                var p = vertices[source[i]];
                if (!locations.TryGetValue(p, out int id))
                {
                    id = locations.Count;
                    locations.Add(p, id);
                }
                position[i] = id;
            }

            var edges = new Dictionary<(int, int), (int first, int count)>();
            Array.Fill(opposite, -1);
            for (int i = 0; i < source.Count; i++)
            {
                int a = position[i], b = position[Next(i)];
                var key = a < b ? (a, b) : (b, a);
                if (!edges.TryGetValue(key, out var pair))
                {
                    edges.Add(key, (i, 1));
                    kinds[i] = EdgeKind.Open;
                    continue;
                }

                int j = pair.first;
                edges[key] = (j, pair.count + 1);
                if (pair.count == 1)
                {
                    opposite[i] = j;
                    opposite[j] = i;
                    continue;
                }

                if (pair.count == 2)
                {
                    int second = opposite[j];
                    kinds[j] = kinds[second] = EdgeKind.Ambiguous;
                    opposite[j] = opposite[second] = -1;
                }
                kinds[i] = EdgeKind.Ambiguous;
            }

            for (int i = 0; i < source.Count; i++)
            {
                int j = opposite[i];
                if (j < i)
                    continue;
                int a = Next(i), b = Next(j);
                EdgeKind kind;
                // 同向边或第三点也重合的双面三角形没有可靠的跨面邻接。
                if (position[i] == position[j] || position[Next(a)] == position[Next(b)])
                    kind = EdgeKind.Ambiguous;
                else if (faces[i / 3].Submesh != faces[j / 3].Submesh)
                    kind = EdgeKind.Submesh;
                else if (Vector3.Dot(normals[i], normals[b]) < NormalAgreement ||
                         Vector3.Dot(normals[a], normals[j]) < NormalAgreement)
                    kind = EdgeKind.Hard;
                else
                {
                    kind = source[i] == source[b] && source[a] == source[j]
                        ? EdgeKind.Interior : EdgeKind.Rejoined;
                    parent[Find(parent, i)] = Find(parent, b);
                    parent[Find(parent, a)] = Find(parent, j);
                }
                kinds[i] = kinds[j] = kind;
                if (kind != EdgeKind.Interior && kind != EdgeKind.Rejoined)
                    opposite[i] = opposite[j] = -1;
            }
        }

        private static int Find(int[] parent, int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]];
                i = parent[i];
            }
            return i;
        }
    }
}
