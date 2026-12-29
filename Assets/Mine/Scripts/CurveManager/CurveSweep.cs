using UnityEngine;
using UnityEngine.Rendering;
using System.Collections.Generic;

namespace Mine.Curves
{
    /// <summary>Sweep a rectangular section. Separate vertices keep each profile edge sharp.</summary>
    internal static class CurveSweep
    {
        private static readonly Vector3[] Corners =
        {
            new(-0.5f, -0.5f, 0), new(0.5f, -0.5f, 0), new(0.5f, 0.5f, 0), new(-0.5f, 0.5f, 0)
        };

        public static Mesh Build(CurvePath path, CurvePlacement layer, Mesh mesh)
        {
            int steps = Mathf.Max(1, Mathf.CeilToInt(path.Segments * (layer.End - layer.Start)));
            var vertices = new List<Vector3>((steps + 1) * 8 + 8);
            var indices = new List<int>(steps * 24 + 12);
            var uv = new List<Vector2>(vertices.Capacity);
            for (int i = 0; i <= steps; i++)
            {
                float t = layer.Fraction((float)i / steps);
                var sample = path.Sample(t);
                var matrix = layer.Matrix(sample);
                for (int side = 0; side < 4; side++)
                {
                    int a = vertices.Count;
                    vertices.Add(matrix.MultiplyPoint3x4(Corners[side]));
                    vertices.Add(matrix.MultiplyPoint3x4(Corners[(side + 1) % 4]));
                    uv.Add(new Vector2(0, t * path.Length));
                    uv.Add(new Vector2(1, t * path.Length));
                    if (i < steps) Quad(indices, a, a + 1, a + 9, a + 8);
                }
            }

            if (!path.Loop || layer.Start > 0 || layer.End < 1)
            {
                for (int end = 0; end <= 1; end++)
                {
                    int a = vertices.Count;
                    for (int j = 0; j < 4; j++)
                    {
                        vertices.Add(vertices[end * steps * 8 + j * 2]);
                        uv.Add((Vector2)Corners[j] + Vector2.one * 0.5f);
                    }
                    if (end == 0) Quad(indices, a + 3, a + 2, a + 1, a);
                    else Quad(indices, a, a + 1, a + 2, a + 3);
                }
            }

            if (mesh) mesh.Clear();
            else mesh = new Mesh { name = layer.Name, hideFlags = HideFlags.HideAndDontSave };
            if (vertices.Count > 65535) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        private static void Quad(List<int> indices, int a, int b, int c, int d)
        {
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
            indices.Add(a);
            indices.Add(c);
            indices.Add(d);
        }
    }
}
