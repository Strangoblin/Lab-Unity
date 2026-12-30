// ════════════════════════════════════════════════════════════
//  LandformChecks — 在 LandformLab 用 unityctl script execute -f 执行
// ════════════════════════════════════════════════════════════
using System;
using Mine.Terrain;
using UnityEngine;
using UnityEngine.Rendering;

public static class Script
{
    public static void Main()
    {
        var sand = GameObject.Find("Desert").GetComponent<TerrainManager>();
        var snow = GameObject.Find("SnowMountain").GetComponent<TerrainManager>();
        Verify(sand, true);
        Verify(snow, false);
        var g = sand.CurrentGrid;
        for (int i = 0; i <= g.WidthCells; ++i)
        {
            Vector3 p = g.GetVertexPosition(i, g.HeightCells);
            if (!snow.TrySample(p.x, p.z, out TerrainSample hit) || Mathf.Abs(hit.Position.y - p.y) > .0001f)
                throw new Exception("Join mismatch at " + i);
        }
        Debug.Log("Landform checks passed. Seam samples: " + (g.WidthCells + 1));
    }

    static byte[] ReadMap(TerrainManager m)
    {
        var request = AsyncGPUReadback.Request(m.LandformMap, 0, TextureFormat.R8);
        request.WaitForCompletion();
        if (request.hasError) throw new Exception("Landform readback failed");
        return request.GetData<byte>().ToArray();
    }

    static void Verify(TerrainManager m, bool sand)
    {
        var s = m.Settings;
        var grid = m.CurrentGrid;
        var mesh = m.GeneratedRoot.GetComponent<MeshFilter>().sharedMesh;
        if (grid == null || grid.MaxHeight - grid.MinHeight < .01f || mesh.vertexCount != grid.VertexCount)
            throw new Exception("Empty geometry");
        using (var buffer = mesh.GetVertexBuffer(0))
        {
            var request = AsyncGPUReadback.Request(buffer);
            request.WaitForCompletion();
            if (request.hasError) throw new Exception("Vertex readback failed");
            var vertices = request.GetData<float>();
            for (int z = 0; z <= grid.HeightCells; ++z)
            for (int x = 0; x <= grid.WidthCells; ++x)
            {
                int index = (z * (grid.WidthCells + 1) + x) * 8;
                var p = new Vector3(vertices[index], vertices[index+1], vertices[index+2]);
                var expected = grid.GetVertexPosition(x,z);
                if (!((p + grid.Origin - expected).sqrMagnitude < 1e-8f))
                    throw new Exception("Position mismatch at " + index);
                if (!(Mathf.Abs(vertices[index+6] - (float)x/grid.WidthCells) < 1e-6f &&
                      Mathf.Abs(vertices[index+7] - (float)z/grid.HeightCells) < 1e-6f))
                    throw new Exception("UV mismatch at " + index);
            }
        }

        byte[] original = ReadMap(m);
        float saved = sand ? s.RippleSpacing : s.SnowLine;
        int changed = 0;
        try
        {
            if (sand) s.RippleSpacing *= 1.7f;
            else s.SnowLine = .78f;
            m.Generate();
            byte[] modified = ReadMap(m);
            for (int i = 0; i < original.Length; i++)
                if (Math.Abs(original[i] - modified[i]) > 4) ++changed;
            if (changed < original.Length / 100) throw new Exception("Unresponsive landform map");
            for (int z = 0; z <= grid.HeightCells; ++z)
            for (int x = 0; x <= grid.WidthCells; ++x)
                if (grid.GetHeight(x,z) != m.CurrentGrid.GetHeight(x,z))
                    throw new Exception("Detail changed geometry");
        }
        finally
        {
            if (sand) s.RippleSpacing = saved;
            else s.SnowLine = saved;
            m.Generate();
        }
        byte[] restored = ReadMap(m);
        for (int i = 0; i < original.Length; i++)
            if (original[i] != restored[i]) throw new Exception("Non-deterministic generation");
        Debug.Log(m.name + " matched vertices=" + grid.VertexCount + " height=" + grid.MinHeight +
            ".." + grid.MaxHeight + ", changed texels=" + changed + "/" + original.Length);
    }

}
