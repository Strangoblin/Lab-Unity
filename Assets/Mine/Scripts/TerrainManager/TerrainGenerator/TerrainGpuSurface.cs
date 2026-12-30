// ════════════════════════════════════════════════════════════
//  TerrainGpuSurface — 持有持续显示的网格和单通道地貌图
// ════════════════════════════════════════════════════════════
using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace Mine.Terrain
{
    internal sealed class TerrainGpuSurface : IDisposable
    {
        public Mesh Mesh { get; private set; }
        public RenderTexture Map { get; private set; }

        private TerrainGpuSurface() { }

        internal static TerrainGpuSurface Generate(TerrainGrid grid, TerrainSettings settings)
        {
            if (!SystemInfo.supportsComputeShaders)
                throw new NotSupportedException("Terrain generation requires compute shader support.");

            var surface = new TerrainGpuSurface();
            try
            {
                surface.Build(grid, settings);
                return surface;
            }
            catch
            {
                surface.Dispose();
                throw;
            }
        }

        private void Build(TerrainGrid grid, TerrainSettings settings)
        {
            bool dunes = settings.Provider == TerrainProviderKind.Desert;
            int ratio = settings.TexelsPerCell;
            int width = grid.WidthCells * ratio + 1;
            int depth = grid.HeightCells * ratio + 1;
            var format = SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm, GraphicsFormatUsage.LoadStore)
                ? GraphicsFormat.R8_UNorm : GraphicsFormat.R16_SFloat;
            Map = new RenderTexture(width, depth, 0, format)
            {
                name = dunes ? "Sand ripples" : "Snow coverage",
                hideFlags = HideFlags.DontSave,
                enableRandomWrite = true,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                useMipMap = true,
                autoGenerateMips = false
            };
            if (!Map.Create()) throw new InvalidOperationException("Cannot allocate landform map.");

            // 精细采样与顶点共用同一函数，只有与网格重合的位置输出高度和覆盖值。
            using var samples = new GraphicsBuffer(GraphicsBuffer.Target.Structured, grid.VertexCount, 8);
            var shader = settings.LandformCompute;
            int kernel = shader.FindKernel(dunes ? "Desert" : "SnowMountain");
            shader.SetInts("_Cells", grid.WidthCells, grid.HeightCells);
            shader.SetInt("_Ratio", ratio);
            shader.SetInt("_TerrainSeed", settings.Seed);
            shader.SetVector("_Shape", new Vector4(grid.CellSize, settings.HeightScale,
                settings.RidgeSpacing, settings.RippleSpacing));
            shader.SetVector("_Snow", new Vector4(settings.SnowLine, settings.Erosion, 0, 0));
            shader.SetTexture(kernel, "_Map", Map);
            shader.SetBuffer(kernel, "_Samples", samples);
            shader.Dispatch(kernel, (width + 7) / 8, (depth + 7) / 8, 1);
            Map.GenerateMips();

            // Generate 的同步契约要求发布时 CPU 草采样已经就绪。只读回顶点，不读回整张图。
            var values = new Vector2[grid.VertexCount];
            samples.GetData(values);
            PopulateGrid(grid, values, dunes);
            WriteMesh(shader, samples, grid);
        }

        private static void PopulateGrid(TerrainGrid grid, Vector2[] values, bool dunes)
        {
            int stride = grid.WidthCells + 1;
            for (int z = 0; z <= grid.HeightCells; z++)
            for (int x = 0; x <= grid.WidthCells; x++)
            {
                int i = z * stride + x;
                grid.SetHeight(x, z, values[i].x);
                if (x == grid.WidthCells || z == grid.HeightCells) continue;
                float cover = values[i].y + values[i + 1].y +
                              values[i + stride].y + values[i + stride + 1].y;
                grid.SetLayer(x, z, dunes ? TerrainSurfaceLayer.Sand :
                    cover >= 2 ? TerrainSurfaceLayer.Snow : TerrainSurfaceLayer.Rock);
            }
            grid.RecalculateHeightRange();
        }

        private void WriteMesh(ComputeShader shader, GraphicsBuffer samples, TerrainGrid grid)
        {
            Mesh = new Mesh
            {
                name = "Terrain GPU Surface",
                hideFlags = HideFlags.DontSave,
                indexFormat = grid.VertexCount > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
                vertexBufferTarget = GraphicsBuffer.Target.Vertex | GraphicsBuffer.Target.Raw
            };
            Mesh.SetVertexBufferParams(grid.VertexCount,
                new VertexAttributeDescriptor(VertexAttribute.Position),
                new VertexAttributeDescriptor(VertexAttribute.Normal),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0, dimension: 2));
            Mesh.SetTriangles(TerrainMeshBuilder.BuildIndices(grid), 0, false);
            Mesh.bounds = new Bounds(grid.Bounds.center - grid.Origin, grid.Bounds.size);
            Mesh.UploadMeshData(true);
            using var vertices = Mesh.GetVertexBuffer(0);
            int kernel = shader.FindKernel("WriteGeometry");
            shader.SetBuffer(kernel, "_Samples", samples);
            shader.SetBuffer(kernel, "_Vertices", vertices);
            shader.Dispatch(kernel, (grid.WidthCells + 8) / 8, (grid.HeightCells + 8) / 8, 1);
        }

        public void Dispose()
        {
            if (Map != null) Map.Release();
            if (Application.isPlaying)
            {
                Object.Destroy(Map);
                Object.Destroy(Mesh);
            }
            else
            {
                Object.DestroyImmediate(Map);
                Object.DestroyImmediate(Mesh);
            }
            Map = null;
            Mesh = null;
        }
    }
}
