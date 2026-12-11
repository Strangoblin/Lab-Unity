using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Mine
{
    internal sealed class WaterCausticsMap : IDisposable
    {
        private const int WaveHeightMip = 2;

        private static readonly int s_MapId = Shader.PropertyToID("_WaterCausticsMap");
        private static readonly int s_TexelSizeId = Shader.PropertyToID("_WaterCausticsMap_TexelSize");
        private static readonly int s_TileSizeId = Shader.PropertyToID("_WaterCausticsTileSize");
        private static readonly int s_WaveDisplacementId = Shader.PropertyToID("_CausticsWaveDisplacement");
        private static readonly int s_WaveParamsId = Shader.PropertyToID("_CausticsWaveParams");
        private static readonly int s_GeneratorResolutionId = Shader.PropertyToID("_CausticsGeneratorResolution");
        private static readonly int s_TraceParamsId = Shader.PropertyToID("_CausticsTraceParams");
        private static readonly int s_EnergyId = Shader.PropertyToID("_CausticsEnergy");
        private static readonly int s_ResolveParamsId = Shader.PropertyToID("_CausticsResolveParams");

        private readonly Material _material;
        private readonly Mesh _grid;
        private readonly RenderTexture _energy;
        private readonly RenderTexture _map;
        private readonly RenderTexture _multisampleTarget;
        private readonly int _resolution;
        private readonly int _gridCells;
        private readonly float _maxOffsetUV;
        private readonly MaterialPropertyBlock _properties = new MaterialPropertyBlock();
        private readonly CommandBuffer _commands = new CommandBuffer { name = "Water Caustics Map" };
        private int _accumulatePass = -1;
        private int _resolvePass = -1;
        private bool _ready;
        private float _tileSize;

        public static WaterCausticsMap Create(int resolution, int gridCells)
        {
            var shader = Resources.Load<Shader>("WaterCausticsGenerator");
            return shader != null && shader.isSupported ? new WaterCausticsMap(shader, resolution, gridCells) : null;
        }

        private WaterCausticsMap(Shader shader, int resolution, int gridCells)
        {
            _resolution = resolution;
            _gridCells = gridCells;
            _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            int supportedGridCells = SystemInfo.supports32bitsIndexBuffer ? gridCells : Mathf.Min(gridCells, 128);
            int borderCells = supportedGridCells / 8;
            _grid = CreateGrid(supportedGridCells, borderCells);
            _maxOffsetUV = (borderCells - 1f) / supportedGridCells;

            var format = GraphicsFormat.R16_SFloat;
            if (!SystemInfo.IsFormatSupported(format, GraphicsFormatUsage.Render)
                || !SystemInfo.IsFormatSupported(format, GraphicsFormatUsage.Blend))
                format = GraphicsFormat.R16G16B16A16_SFloat;

            var descriptor = new RenderTextureDescriptor(resolution, resolution, format, 0)
            {
                msaaSamples = 1,
                useMipMap = true,
                autoGenerateMips = false,
            };
            var colorDescriptor = descriptor;
            colorDescriptor.graphicsFormat = GraphicsFormat.R16G16B16A16_SFloat;
            _map = CreateTarget(colorDescriptor, "Water_CausticsMap");
            descriptor.mipCount = 3;
            _energy = CreateTarget(descriptor, "Water_CausticsEnergy");

            descriptor.useMipMap = false;
            descriptor.mipCount = 1;
            descriptor.msaaSamples = 4;
            descriptor.msaaSamples = SystemInfo.GetRenderTextureSupportedMSAASampleCount(descriptor);
            if (descriptor.msaaSamples > 1)
            {
                descriptor.bindMS = true;
                _multisampleTarget = CreateTarget(descriptor, "Water_CausticsMSAA");
            }

            _properties.SetFloat(s_GeneratorResolutionId, resolution);
            _properties.SetTexture(s_EnergyId, _energy);
        }

        public bool Matches(int resolution, int gridCells) => _resolution == resolution && _gridCells == gridCells;

        public void Render(RenderTexture waveDisplacement, float patchSize, float focusDepthInTiles,
                           bool cubicHeight, float filterMip, float dispersion)
        {
            if (_accumulatePass < 0 || _resolvePass < 0 || _resolvePass >= _material.passCount)
            {
                _accumulatePass = _material.FindPass("Accumulate");
                _resolvePass = _material.FindPass("ResolveRgb");
            }
            _ready = _accumulatePass >= 0 && _resolvePass >= 0
                && waveDisplacement != null && waveDisplacement.IsCreated()
                && waveDisplacement.useMipMap && patchSize > 0f
                && (_energy.IsCreated() || _energy.Create()) && (_map.IsCreated() || _map.Create());
            if (!_ready) return;

            bool useMSAA = _multisampleTarget != null
                && (_multisampleTarget.IsCreated() || _multisampleTarget.Create());
            var target = useMSAA ? _multisampleTarget : _energy;
            int mip = Mathf.Min(WaveHeightMip, waveDisplacement.mipmapCount - 1);
            float stepUV = (1 << mip) / (float)waveDisplacement.width;
            filterMip = Mathf.Clamp(filterMip, 0f, 2f);
            _properties.SetTexture(s_WaveDisplacementId, waveDisplacement);
            _properties.SetVector(s_WaveParamsId, new Vector4(patchSize, stepUV, mip, _maxOffsetUV));
            _properties.SetVector(s_TraceParamsId, new Vector4(Mathf.Clamp(focusDepthInTiles, 0.1f, 1.5f),
                                                              cubicHeight ? 1f : 0f, 0f, 0f));
            _properties.SetVector(s_ResolveParamsId, new Vector4(filterMip, Mathf.Clamp(dispersion, 0f, 2f), 0f, 0f));
            _commands.Clear();
            _commands.GenerateMips(waveDisplacement);
            _commands.SetRenderTarget(target, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
            _commands.ClearRenderTarget(false, true, Color.clear);
            _commands.DrawMesh(_grid, Matrix4x4.identity, _material, 0, _accumulatePass, _properties);
            if (useMSAA) _commands.ResolveAntiAliasedSurface(target, _energy);
            if (filterMip > 0f) _commands.GenerateMips(_energy);

            _commands.SetRenderTarget(_map, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
            _commands.DrawProcedural(Matrix4x4.identity, _material, _resolvePass, MeshTopology.Triangles, 3, 1, _properties);
            _commands.GenerateMips(_map);

            var previous = RenderTexture.active;
            try
            {
                Graphics.ExecuteCommandBuffer(_commands);
                _tileSize = patchSize;
            }
            finally
            {
                RenderTexture.active = previous;
            }
        }

        public void Publish()
        {
            if (!_ready)
            {
                ResetGlobals();
                return;
            }
            Shader.SetGlobalTexture(s_MapId, _map);
            Shader.SetGlobalVector(s_TexelSizeId, new Vector4(1f / _resolution, 1f / _resolution, _resolution, _resolution));
            Shader.SetGlobalFloat(s_TileSizeId, _tileSize);
        }

        public static void ResetGlobals()
        {
            Shader.SetGlobalTexture(s_MapId, Texture2D.blackTexture);
            Shader.SetGlobalVector(s_TexelSizeId, Vector4.one);
            Shader.SetGlobalFloat(s_TileSizeId, 0f);
        }

        public void Dispose()
        {
            _commands.Release();
            Release(_multisampleTarget);
            Release(_energy);
            Release(_map);
            Destroy(_grid);
            Destroy(_material);
        }

        private static RenderTexture CreateTarget(RenderTextureDescriptor descriptor, string name)
        {
            return new RenderTexture(descriptor)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Repeat,
            };
        }

        private static Mesh CreateGrid(int gridCells, int borderCells)
        {
            // A border of periodic cells lets beams enter this tile from its neighbours.
            int cells = gridCells + 2 * borderCells;
            int stride = cells + 1;
            var vertices = new Vector3[stride * stride];
            var indices = new int[cells * cells * 6];
            for (int y = 0; y <= cells; y++)
            for (int x = 0; x <= cells; x++)
                vertices[y * stride + x] = new Vector3(
                    (x - borderCells) / (float)gridCells, (y - borderCells) / (float)gridCells, 0f);

            int index = 0;
            for (int y = 0; y < cells; y++)
            for (int x = 0; x < cells; x++)
            {
                int corner = y * stride + x;
                indices[index++] = corner;
                indices[index++] = corner + stride;
                indices[index++] = corner + 1;
                indices[index++] = corner + 1;
                indices[index++] = corner + stride;
                indices[index++] = corner + stride + 1;
            }

            var mesh = new Mesh { name = "Water Caustics Grid", hideFlags = HideFlags.HideAndDontSave };
            if (vertices.Length > ushort.MaxValue) mesh.indexFormat = IndexFormat.UInt32;
            mesh.vertices = vertices;
            mesh.SetIndices(indices, MeshTopology.Triangles, 0);
            mesh.UploadMeshData(true);
            return mesh;
        }

        private static void Release(RenderTexture texture)
        {
            if (texture == null) return;
            texture.Release();
            Destroy(texture);
        }

        private static void Destroy(UnityEngine.Object resource)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(resource);
            else UnityEngine.Object.DestroyImmediate(resource);
        }
    }
}
