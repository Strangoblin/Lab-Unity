using UnityEngine;
using System;
using System.Collections.Generic;

namespace Mine.Surfaces
{
    /// <summary>局部空间的静态表面。每三个连续角点对应一个面，边由当前角点指向下一角点。</summary>
    public sealed class SurfaceMesh
    {
        public enum EdgeKind { Interior, Rejoined, Open, Hard, Submesh, Ambiguous }

        public readonly struct Face
        {
            public readonly int Submesh, Triangle;
            public Face(int submesh, int triangle) => (Submesh, Triangle) = (submesh, triangle);
        }

        public readonly struct Corner
        {
            public readonly int SourceVertex, Point, Opposite;
            public readonly EdgeKind Edge;
            public Corner(int sourceVertex, int point, int opposite, EdgeKind edge) =>
                (SourceVertex, Point, Opposite, Edge) = (sourceVertex, point, opposite, edge);
        }

        public IReadOnlyList<Face> Faces { get; }
        public IReadOnlyList<Corner> Corners { get; }
        public IReadOnlyList<Vector3> Positions { get; }
        public IReadOnlyList<Vector3> Normals { get; }
        public int SkippedFaces { get; }
        public int SkippedSubmeshes { get; }

        internal SurfaceMesh(Face[] faces, Corner[] corners, Vector3[] positions, Vector3[] normals,
            int skippedFaces, int skippedSubmeshes)
        {
            Faces = Array.AsReadOnly(faces);
            Corners = Array.AsReadOnly(corners);
            Positions = Array.AsReadOnly(positions);
            Normals = Array.AsReadOnly(normals);
            SkippedFaces = skippedFaces;
            SkippedSubmeshes = skippedSubmeshes;
        }

        public static int Next(int corner) => corner % 3 == 2 ? corner - 2 : corner + 1;

        public Vector3 Evaluate(int face, Vector2 barycentricBC)
        {
            int a = 3 * face;
            return Positions[Corners[a].Point] * (1f - barycentricBC.x - barycentricBC.y)
                 + Positions[Corners[a + 1].Point] * barycentricBC.x
                 + Positions[Corners[a + 2].Point] * barycentricBC.y;
        }
    }
}
