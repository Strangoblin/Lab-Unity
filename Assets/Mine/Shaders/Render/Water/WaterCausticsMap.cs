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

        private static readonly int s_LocalMapId = Shader.PropertyToID("_WaterLocalCausticsMap");
        private static readonly int s_LocalParamsId = Shader.PropertyToID("_WaterLocalCausticsParams");
        private static readonly int s_DomainId = Shader.PropertyToID("_CausticsDomain");
        private static readonly int s_InteractionId = Shader.PropertyToID("_CausticsInteractionHeight");
        private static readonly int s_InteractionParamsId = Shader.PropertyToID("_CausticsInteractionParams");

        internal struct Settings
        {
            public int resolution, grid, localResolution, localGrid;
            public float period, focusDepth, filter, dispersion, strength;
            public bool cubic;
        }

        // One set of draw state, two independently sized receiver planes.
        private readonly Material _material;
        private readonly MaterialPropertyBlock _properties = new MaterialPropertyBlock();
        private readonly CommandBuffer _commands = new CommandBuffer { name = "Water Caustics" };
        private int _accumulatePass = -1, _resolvePass = -1;
        private Tile _global, _local;

        public static WaterCausticsMap Create()
        {
            var shader = Resources.Load<Shader>("WaterCausticsGenerator");
            return shader != null && shader.isSupported ? new WaterCausticsMap(shader) : null;
        }

        private WaterCausticsMap(Shader shader)
        {
            _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }

        public void Render(in Settings settings, RenderTexture wave, RenderTexture interaction,
                           Vector2 center, float areaSize, bool updateWave)
        {
            if (_accumulatePass < 0 || _resolvePass < 0 || _resolvePass >= _material.passCount)
            {
                _accumulatePass = _material.FindPass("Accumulate");
                _resolvePass = _material.FindPass("ResolveRgb");
            }
            if (_accumulatePass < 0 || _resolvePass < 0)
            {
                ResetGlobals();
                return;
            }

            bool hasWave = wave != null && wave.IsCreated() && wave.useMipMap;
            bool hasLocal = interaction != null && interaction.IsCreated() && areaSize > 0f && settings.strength > 0f;
            _commands.Clear();
            if (!hasWave) ReleaseTile(ref _global);
            if (!hasLocal) ReleaseTile(ref _local);

            bool drawGlobal = hasWave && (updateWave || _global == null || !_global.Map.IsCreated());
            if (drawGlobal)
            {
                _commands.GenerateMips(wave);
                EnsureTile(ref _global, settings.resolution, settings.grid, false);
                Draw(_global, settings, wave, null, Vector2.zero, settings.period, 1f, Vector2.zero);
            }

            float density = 1f;
            if (hasLocal)
            {
                // Convert settings in global texels to local texels without changing the optical depth.
                density = settings.localResolution * settings.period / (settings.resolution * areaSize);
                EnsureTile(ref _local, settings.localResolution, settings.localGrid, true);
                // Anchor the coarsest prefilter mip to world space, not the moving capture window.
                int lastMip = Mathf.CeilToInt(FilterMip(settings.filter, density));
                float step = (1 << lastMip) * areaSize / settings.localResolution;
                var captureCenter = center;
                center = new Vector2(Mathf.Round(center.x / step), Mathf.Round(center.y / step)) * step;
                var captureOffset = (center - captureCenter) / areaSize;
                Draw(_local, settings, hasWave ? wave : null, interaction, center, areaSize, density, captureOffset);
            }

            if (drawGlobal || hasLocal)
            {
                var previous = RenderTexture.active;
                try { Graphics.ExecuteCommandBuffer(_commands); }
                finally { RenderTexture.active = previous; }
            }

            bool globalReady = _global != null && _global.Ready;
            bool localReady = _local != null && _local.Ready;
            float size = settings.resolution;
            Shader.SetGlobalTexture(s_MapId, globalReady ? (Texture)_global.Map : Texture2D.blackTexture);
            Shader.SetGlobalVector(s_TexelSizeId, new Vector4(1f / size, 1f / size, size, size));
            Shader.SetGlobalFloat(s_TileSizeId, globalReady ? settings.period : 0f);
            Shader.SetGlobalTexture(s_LocalMapId, localReady ? (Texture)_local.Map : Texture2D.blackTexture);
            Shader.SetGlobalVector(s_LocalParamsId, localReady
                ? new Vector4(center.x, center.y, 1f / areaSize, settings.localResolution)
                : Vector4.zero);
        }

        private static float FilterMip(float filter, float density) => Mathf.Clamp(filter + Mathf.Log(density, 2f), 0f, 2f);

        private void Draw(Tile tile, in Settings settings, RenderTexture wave, RenderTexture interaction,
                          Vector2 center, float areaSize, float density, Vector2 captureOffset)
        {
            if (!tile.Prepare()) return;
            bool hasWave = wave != null;
            int mip = hasWave ? Mathf.Min(WaveHeightMip, wave.mipmapCount - 1) : 0;
            float stepUV = hasWave ? (1 << mip) / (float)wave.width : 1f;
            float filter = FilterMip(settings.filter, density);
            float strength = interaction != null ? settings.strength : 0f;
            _properties.SetTexture(s_WaveDisplacementId, hasWave ? (Texture)wave : Texture2D.blackTexture);
            _properties.SetTexture(s_InteractionId, interaction != null ? (Texture)interaction : Texture2D.blackTexture);
            _properties.SetVector(s_InteractionParamsId, new Vector4(captureOffset.x, captureOffset.y,
                                                                     interaction != null ? 1f / interaction.width : 1f, 0f));
            _properties.SetFloat(s_GeneratorResolutionId, tile.Map.width);
            _properties.SetVector(s_WaveParamsId, new Vector4(settings.period, stepUV, mip, tile.MaxOffset));
            _properties.SetVector(s_TraceParamsId, new Vector4(settings.focusDepth, settings.cubic ? 1f : 0f,
                                                              strength, hasWave ? 1f : 0f));
            _properties.SetVector(s_DomainId, new Vector4(center.x, center.y, areaSize, tile.Cells));
            _properties.SetVector(s_ResolveParamsId, new Vector4(filter, settings.dispersion * density, 0f, 0f));
            _properties.SetTexture(s_EnergyId, tile.Energy);

            var target = tile.Target;
            _commands.SetRenderTarget(target, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
            _commands.ClearRenderTarget(false, true, Color.clear);
            _commands.DrawMesh(tile.Grid, Matrix4x4.identity, _material, 0, _accumulatePass, _properties);
            if (target != tile.Energy) _commands.ResolveAntiAliasedSurface(target, tile.Energy);
            if (filter > 0f) _commands.GenerateMips(tile.Energy);
            _commands.SetRenderTarget(tile.Map, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
            _commands.DrawProcedural(Matrix4x4.identity, _material, _resolvePass, MeshTopology.Triangles, 3, 1, _properties);
            _commands.GenerateMips(tile.Map);
        }

        public static void ResetGlobals()
        {
            Shader.SetGlobalTexture(s_MapId, Texture2D.blackTexture);
            Shader.SetGlobalVector(s_TexelSizeId, Vector4.one);
            Shader.SetGlobalFloat(s_TileSizeId, 0f);
            Shader.SetGlobalTexture(s_LocalMapId, Texture2D.blackTexture);
            Shader.SetGlobalVector(s_LocalParamsId, Vector4.zero);
        }

        public void Dispose()
        {
            _commands.Release();
            ReleaseTile(ref _local);
            ReleaseTile(ref _global);
            Destroy(_material);
        }

        private void ReleaseTile(ref Tile tile)
        {
            if (tile == null) return;
            Release(tile.Msaa);
            Release(tile.Energy);
            Release(tile.Map);
            var other = tile == _global ? _local : _global;
            if (other == null || other.Grid != tile.Grid) Destroy(tile.Grid);
            tile = null;
        }

        private void EnsureTile(ref Tile tile, int resolution, int cells, bool local)
        {
            if (!SystemInfo.supports32bitsIndexBuffer) cells = Mathf.Min(cells, 128);
            if (tile != null && tile.Cells == cells && tile.Map.width == resolution) return;
            ReleaseTile(ref tile);
            var other = local ? _global : _local;
            var shared = other != null && other.Cells == cells ? other.Grid : null;
            tile = new Tile(resolution, cells, local, shared);
        }

        private sealed class Tile
        {
            public readonly Mesh Grid;
            public readonly int Cells;
            public readonly float MaxOffset;
            public readonly RenderTexture Energy, Map, Msaa;
            public RenderTexture Target { get; private set; }
            public bool Ready { get; private set; }

            public Tile(int resolution, int cells, bool local, Mesh shared)
            {
                Cells = cells;
                int border = cells / 8;
                Grid = shared != null ? shared : CreateGrid(cells, border);
                MaxOffset = (border - 1f) / cells;
                var descriptor = new RenderTextureDescriptor(resolution, resolution, GraphicsFormat.R16G16B16A16_SFloat, 0)
                {
                    msaaSamples = 1, useMipMap = true, autoGenerateMips = false,
                };
                RenderTexture CreateTarget(string suffix) => new RenderTexture(descriptor)
                {
                    name = (local ? "Water_LocalCaustics" : "Water_Caustics") + suffix,
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Trilinear,
                    wrapMode = local ? TextureWrapMode.Clamp : TextureWrapMode.Repeat,
                };

                Map = CreateTarget("Map");
                const GraphicsFormat scalar = GraphicsFormat.R16_SFloat;
                if (SystemInfo.IsFormatSupported(scalar, GraphicsFormatUsage.Render)
                    && SystemInfo.IsFormatSupported(scalar, GraphicsFormatUsage.Blend))
                    descriptor.graphicsFormat = scalar;
                descriptor.mipCount = 3;
                Energy = CreateTarget("Energy");
                descriptor.useMipMap = false;
                descriptor.mipCount = 1;
                descriptor.msaaSamples = 4;
                descriptor.msaaSamples = SystemInfo.GetRenderTextureSupportedMSAASampleCount(descriptor);
                if (descriptor.msaaSamples > 1)
                {
                    descriptor.bindMS = true;
                    Msaa = CreateTarget("MSAA");
                }
            }

            public bool Prepare()
            {
                Ready = (Energy.IsCreated() || Energy.Create()) && (Map.IsCreated() || Map.Create());
                Target = Msaa != null && (Msaa.IsCreated() || Msaa.Create()) ? Msaa : Energy;
                return Ready;
            }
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
