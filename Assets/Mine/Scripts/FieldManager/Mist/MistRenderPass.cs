// ════════════════════════════════════════════════════════════
//  MistRenderPass — Unity 6 RenderGraph HDR volumetric mist pass
// ════════════════════════════════════════════════════════════
using Mine.Rendering;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Mine.Fields
{
    /// <summary>
    /// Shared RenderGraph pass used by both MistFeature (RendererFeature) and
    /// MistRenderController (scene-level injector). Runs in HDR stage before PostProcessing:
    ///   Pass 0: Half/Quarter-res Mesh or AABB raymarch + analytic outer fog -> _MistBufferTex (RGBA16F)
    ///   Pass 1: Depth-aware bilateral upsample & HDR composite (or MistDebug view)
    /// </summary>
    public sealed class MistRenderPass : ScriptableRenderPass
    {
        public static readonly int MistBufferGlobalId = Shader.PropertyToID("_MistBufferTex");

        private sealed class RayMarchPassData
        {
            public Material material;
            public TextureHandle depth;
            public int passIndex;
        }

        private sealed class CompositePassData
        {
            public Material material;
            public TextureHandle source;
            public TextureHandle depth;
            public int passIndex;
        }

        // Both injection paths can enqueue on the same camera. Record at most once per graph.
        private sealed class MistFrame : ContextItem
        {
            public MistFrame() { }
            public override void Reset() { }
        }

        private MistFieldProvider _provider;
        private Mesh _shell;
        private Vector2Int _segments;
        private int _globalPassIndex;
        private int _shellPassIndex;
        private Material _material;
        private MistRenderSettings _settings;
        private int _rayMarchPassIndex = -1;
        private int _compositePassIndex = -1;
        private int _debugPassIndex = -1;

        public MistRenderPass()
        {
            profilingSampler = new ProfilingSampler("Mist Volumetric");
            requiresIntermediateTexture = true;
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public void Release()
        {
            ReleaseMesh();
            CoreUtils.Destroy(_material);
            _material = null;
            _provider = null;
            _settings = null;
        }

        private void ReleaseMesh()
        {
            var mesh = _shell;
            _shell = null;
            if (mesh == null) return;
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                UnityEditor.EditorApplication.delayCall += () =>
                {
                    if (mesh != null) Object.DestroyImmediate(mesh);
                };
                return;
            }
#endif
            Object.Destroy(mesh);
        }

        public bool Prepare(Camera camera)
        {
            if (!camera || camera.orthographic ||
                (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView))
                return false;

            _provider = FieldManager.GetProvider(MistFieldBindings.Key) as MistFieldProvider;
            if (!_provider) return false;
            var settings = _provider.RenderSettings;
            if (settings == null || (camera.cameraType == CameraType.SceneView && !settings.showInSceneView))
                return false;

            if (!settings.localEnabled || settings.volumeMode != MistVolumeMode.Mesh) ReleaseMesh();
            if (!settings.globalEnabled && !_provider.LocalReady) return false;

            Shader shader = settings.mistShader ? settings.mistShader : Shader.Find("Mist/Mist");
            if (!shader || !shader.isSupported) return false;
            if (!_material || _material.shader != shader)
            {
                CoreUtils.Destroy(_material);
                _material = CoreUtils.CreateEngineMaterial(shader);
                _rayMarchPassIndex = _material.FindPass("MistRayMarch");
                _compositePassIndex = _material.FindPass("MistComposite");
                _debugPassIndex = _material.FindPass("MistDebug");
                _shellPassIndex = _material.FindPass("MistShellBounds");
                _globalPassIndex = _material.FindPass("MistGlobal");
            }

            if (_rayMarchPassIndex < 0 || _compositePassIndex < 0 || _debugPassIndex < 0 || _globalPassIndex < 0)
                return false;

            _settings = settings;
            // Enforce HDR stage: never allow AfterRenderingPostProcessing.
            renderPassEvent = settings.passEvent >= RenderPassEvent.AfterRenderingPostProcessing
                ? RenderPassEvent.BeforeRenderingPostProcessing
                : settings.passEvent;
            return true;
        }

        // ════════════════════════════════════════════════════════════
        //  RecordRenderGraph — RayMarch -> Bilateral HDR Composite / Debug
        // ════════════════════════════════════════════════════════════
        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            if (_material == null || _settings == null)
                return;

            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();

            TextureHandle source = resources.activeColorTexture;
            TextureHandle depth = resources.cameraDepthTexture;
            if (resources.isActiveTargetBackBuffer || !source.IsValid() || !depth.IsValid())
                return;

            bool local = _provider && _provider.LocalReady;
            if (!local && !_settings.globalEnabled) return;
            if (frameData.Contains<MistFrame>()) return;
            frameData.Create<MistFrame>();

            MistQualityTier tier = MistRenderSettings.GetTier(_settings.quality);
            RenderTextureDescriptor camDesc = cameraData.cameraTargetDescriptor;

            int lowW = Mathf.Max(1, camDesc.width >> tier.downsample);
            int lowH = Mathf.Max(1, camDesc.height >> tier.downsample);
            Vector4 bufferSize = new Vector4(lowW, lowH, 1f / lowW, 1f / lowH);

            RenderTextureDescriptor mistDesc = camDesc;
            mistDesc.width = lowW;
            mistDesc.height = lowH;
            mistDesc.depthBufferBits = 0;
            mistDesc.msaaSamples = 1;
            mistDesc.bindMS = false;
            mistDesc.useMipMap = false;
            mistDesc.autoGenerateMips = false;
            mistDesc.graphicsFormat = GraphicsFormat.R16G16B16A16_SFloat;

            MistDebugMode debugMode = local ? _settings.debugMode : MistDebugMode.Off;
            bool needRayMarch = local && (debugMode == MistDebugMode.Off || debugMode == MistDebugMode.MistBuffer
                || debugMode == MistDebugMode.StepCount);
            bool mesh = needRayMarch && CanDrawShell();
            ConfigureGlobal();
            if (local) ConfigureMaterial(bufferSize, tier, mesh);
            TextureHandle mistRT = TextureHandle.nullHandle;
            if (needRayMarch)
            {
                mistRT = UniversalRenderer.CreateRenderGraphTexture(
                    graph, mistDesc, "_MistBufferRT", false, FilterMode.Bilinear);
                CoreUtils.SetKeyword(_material, "MIST_MESH", mesh);
                if (mesh) RecordShell(graph, mistDesc);
                else if (_shell != null) ReleaseMesh();

                string marchName = mesh ? "Mist Mesh Ray March" : "Mist AABB Ray March";
                using (var builder = graph.AddRasterRenderPass<RayMarchPassData>(marchName, out var data))
                {
                    data.material = _material;
                    data.depth = depth;
                    data.passIndex = _rayMarchPassIndex;

                    if (mesh) builder.UseGlobalTexture(ShellBoundsId, AccessFlags.Read);
                    builder.UseTexture(depth, AccessFlags.Read);
                    builder.SetRenderAttachment(mistRT, 0, AccessFlags.Write);
                    builder.SetGlobalTextureAfterPass(mistRT, MistBufferGlobalId);
                    builder.AllowGlobalStateModification(true);
                    builder.AllowPassCulling(false);

                    builder.SetRenderFunc(static (RayMarchPassData d, RasterGraphContext ctx) =>
                    {
                        Blitter.BlitTexture(ctx.cmd, d.depth, new Vector4(1f, 1f, 0f, 0f), d.material, d.passIndex);
                    });
                }
            }

            TextureDesc outDesc = graph.GetTextureDesc(source);
            outDesc.name = debugMode == MistDebugMode.Off ? "Mist.Composite" : "Mist.Debug";
            outDesc.depthBufferBits = DepthBits.None;
            outDesc.msaaSamples = MSAASamples.None;
            outDesc.bindTextureMS = false;
            outDesc.clearBuffer = false;
            outDesc.useMipMap = false;
            outDesc.autoGenerateMips = false;
            TextureHandle output = graph.CreateTexture(outDesc);

            int finalPassIndex = !local ? _globalPassIndex : debugMode == MistDebugMode.Off ? _compositePassIndex : _debugPassIndex;
            string passName = !local ? "Mist Global Analytic" : debugMode == MistDebugMode.Off ? "Mist HDR Composite" : "Mist Debug View";

            using (var builder = graph.AddRasterRenderPass<CompositePassData>(passName, out var data))
            {
                data.material = _material;
                data.source = source;
                data.depth = depth;
                data.passIndex = finalPassIndex;

                builder.UseTexture(source, AccessFlags.Read);
                builder.UseTexture(depth, AccessFlags.Read);
                if (needRayMarch)
                    builder.UseGlobalTexture(MistBufferGlobalId, AccessFlags.Read);
                builder.SetRenderAttachment(output, 0, AccessFlags.Write);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);

                builder.SetRenderFunc(static (CompositePassData d, RasterGraphContext ctx) =>
                {
                    RTHandle handle = d.source;
                    Vector4 scale = handle.useScaling ? handle.rtHandleProperties.rtHandleScale : Vector4.one;
                    Vector4 scaleBias = new Vector4(scale.x, scale.y, 0f, 0f);
                    Blitter.BlitTexture(ctx.cmd, d.source, scaleBias, d.material, d.passIndex);
                });
            }

            resources.cameraColor = output;
        }

        private static readonly int ShellHeightsId = Shader.PropertyToID("_MistShellHeights");
        private static readonly int ShellBoundsId = Shader.PropertyToID("_MistShellBounds");
        private static readonly int ShellGridId = Shader.PropertyToID("_ShellGrid");
        private static readonly int ShellHeightId = Shader.PropertyToID("_ShellMaxHeight");
        private static readonly int GridOffsetId = Shader.PropertyToID("_MistGridOffset");

        private sealed class HeightPassData
        {
            public ComputeShader compute;
            public int kernel, groupsX, groupsZ;
            public RenderTexture ground, state;
            public TextureHandle heights;
            public Vector4 grid;
            public float maxHeight;
        }

        private sealed class ShellPassData
        {
            public Material material;
            public Mesh mesh;
            public int passIndex;
        }

        private bool CanDrawShell()
        {
            return _settings.volumeMode == MistVolumeMode.Mesh
                && _provider && _provider.IsReady && _provider.GroundCaptureCount > 0
                && _provider.GroundHeightRT && _provider.StateRT
                && _shellPassIndex >= 0 && SystemInfo.supportsComputeShaders
                && _settings.shellHeightCompute && _settings.shellHeightCompute.HasKernel("CalculateHeights")
                && SystemInfo.IsFormatSupported(GraphicsFormat.R32G32_SFloat, GraphicsFormatUsage.LoadStore)
                && SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormatUsage.Blend);
        }

        // ════════════════════════════════════════════════════════════
        //  RecordShell — per-vertex height range, then a single two-sided Max blend
        // ════════════════════════════════════════════════════════════
        private void RecordShell(RenderGraph graph, RenderTextureDescriptor desc)
        {
            int resolution = _provider.GroundHeightRT.width;
            int longest = Mathf.Clamp(_settings.meshSegments, 16, Mathf.Min(resolution, 512));
            Vector3 size = _provider.Size;
            float cellsPerMeter = longest / Mathf.Max(size.x, size.z);
            Vector2Int n = new Vector2Int(Mathf.Max(1, Mathf.RoundToInt(size.x * cellsPerMeter)),
                Mathf.Max(1, Mathf.RoundToInt(size.z * cellsPerMeter)));
            if (!_shell || _segments != n)
            {
                ReleaseMesh();
                _shell = MeshVolumeShell.Create(n.x, 1, n.y);
                _segments = n;
            }

            var heights = graph.CreateTexture(new TextureDesc(n.x + 1, n.y + 1)
            {
                name = "_MistShellHeights",
                colorFormat = GraphicsFormat.R32G32_SFloat,
                enableRandomWrite = true,
                filterMode = FilterMode.Point
            });

            // Provider-owned RTs are external to URP, just like the field inputs to MistIntegration.
            using (var builder = graph.AddUnsafePass<HeightPassData>("Mist Shell Heights", out var data))
            {
                data.compute = _settings.shellHeightCompute;
                data.kernel = data.compute.FindKernel("CalculateHeights");
                data.groupsX = (n.x + 8) / 8;
                data.groupsZ = (n.y + 8) / 8;
                data.ground = _provider.GroundHeightRT;
                data.state = _provider.StateRT;
                data.heights = heights;
                float thickness = _provider.BaseThickness;
                float padding = Mathf.Min(0.25f * thickness, 0.25f / cellsPerMeter);
                data.grid = new Vector4(n.x, n.y, resolution, padding);
                data.maxHeight = thickness * (1.9f + 0.5f * BillowStrength);
                builder.UseTexture(heights, AccessFlags.Write);
                builder.SetGlobalTextureAfterPass(heights, ShellHeightsId);
                builder.SetRenderFunc(static (HeightPassData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    var cs = d.compute;
                    cmd.SetComputeTextureParam(cs, d.kernel, MistFieldBindings.GroundHeightTexId, d.ground);
                    cmd.SetComputeTextureParam(cs, d.kernel, MistFieldBindings.StateTexId, d.state);
                    cmd.SetComputeTextureParam(cs, d.kernel, ShellHeightsId, d.heights);
                    cmd.SetComputeVectorParam(cs, ShellGridId, d.grid);
                    cmd.SetComputeFloatParam(cs, ShellHeightId, d.maxHeight);
                    cmd.DispatchCompute(cs, d.kernel, d.groupsX, d.groupsZ, 1);
                });
            }

            var bounds = UniversalRenderer.CreateRenderGraphTexture(graph, desc, "_MistShellBounds", true, FilterMode.Point);
            using (var builder = graph.AddRasterRenderPass<ShellPassData>("Mist Shell Bounds", out var data))
            {
                data.material = _material;
                data.mesh = _shell;
                data.passIndex = _shellPassIndex;
                builder.UseGlobalTexture(ShellHeightsId, AccessFlags.Read);
                builder.SetRenderAttachment(bounds, 0, AccessFlags.Write);
                builder.SetGlobalTextureAfterPass(bounds, ShellBoundsId);
                builder.SetRenderFunc(static (ShellPassData d, RasterGraphContext ctx) =>
                {
                    ctx.cmd.DrawMesh(d.mesh, Matrix4x4.identity, d.material, 0, d.passIndex);
                });
            }
        }

        // ════════════════════════════════════════════════════════════
        //  ConfigureGlobal — analytic layer does not need local camera or field data
        // ════════════════════════════════════════════════════════════
        private void ConfigureGlobal()
        {
            Vector3 center = _settings.globalCenter;
            Vector3 size = Vector3.Max(Vector3.one * 0.1f, _settings.globalSize);
            float extinction = _settings.globalEnabled ? 1f / Mathf.Max(0.001f, _settings.globalSoftness) : 0f;
            _material.SetVector(MistRenderSettings.GlobalCenterId, new Vector4(center.x, center.y, center.z, extinction));
            _material.SetVector(MistRenderSettings.GlobalSizeId, new Vector4(size.x, size.y, size.z,
                Mathf.Max(0f, _settings.globalHeightFade) / size.y));
            _material.SetColor(MistRenderSettings.MistGlobalColorId, _settings.globalFogColor);
        }

        private float BillowStrength => _settings.densityTexture ? 0.85f : 0f;

        // ════════════════════════════════════════════════════════════
        //  ConfigureMaterial — use the actual path, including fallback to AABB.
        // ════════════════════════════════════════════════════════════
        private void ConfigureMaterial(Vector4 bufferSize, MistQualityTier tier, bool mesh)
        {
            int steps = _settings.stepCount > 0 ? _settings.stepCount : (mesh ? 0 : tier.steps);
            var flow = _provider.DisplacementRT;
            _material.SetTexture("_MistDisplacement", flow ? (Texture)flow : Texture2D.blackTexture);
            var body = _provider.InteractionRT;
            _material.SetTexture("_MistBodyDebug", body ? (Texture)body : Texture2D.blackTexture);
            _material.SetFloat("_MistBodyActive", body ? 1f : 0f);
            _material.SetInteger(MistRenderSettings.StepCountId, steps);
            _material.SetInteger(MistRenderSettings.TextureTapsId, Mathf.Clamp(_settings.textureTaps, 1, 5));
            _material.SetVector(MistRenderSettings.MeshBudgetId,
                new Vector4(tier.meshSteps, tier.meshExtraSteps, tier.meshMaxSteps, 0f));

            double time = Application.isPlaying ? Time.timeAsDouble : Time.realtimeSinceStartupAsDouble;

            _material.SetVector(MistRenderSettings.MistBufferSizeId, bufferSize);
            _material.SetFloat(MistRenderSettings.ObstacleId, _provider.ObstacleStrength);
            _material.SetVector(MistRenderSettings.MistDensityParamsId, new Vector4(
                Mathf.Max(0.001f, _settings.softness), flow && _settings.flowEnabled ? 1f : 0f,
                _settings.quality == MistQuality.Low ? 20f : 28f,
                Mathf.Max(0f, _settings.secondaryScattering)));
            var texture = _settings.densityTexture;
            float frequency = Mathf.Max(0f, _settings.scale) / 256f;
            _material.SetTexture(MistRenderSettings.DensityTextureId, texture ? texture : Texture2D.whiteTexture);
            _material.SetVector(MistRenderSettings.MistNoiseParamsId, new Vector4(
                frequency, Mathf.Clamp01(_settings.threshold), Mathf.Clamp01(_settings.edgeFade),
                BillowStrength));
            var offset = _provider.GridOffset;
            float weight = mesh && flow && _settings.flowEnabled ? _settings.slopeWeight : 0f;
            _material.SetVector(GridOffsetId, new Vector4(offset.x, offset.y,
                _provider.SlopeTime / MistFieldProvider.SlopePeriod, weight * MistFieldProvider.SlopePeriod));
            VolumeScroll.Compute(time, -_settings.speed, _settings.rotation, frequency,
                out var a, out var b, out var c, _settings.directionOffset, _settings.speedOffset, _settings.densityOffset);
            _material.SetVector(MistRenderSettings.ScrollAId, a);
            _material.SetVector(MistRenderSettings.ScrollBId, b);
            _material.SetVector(MistRenderSettings.ScrollCId, c);
            _material.SetColor(MistRenderSettings.MistBaseColorAId, _settings.baseColorA);
            _material.SetColor(MistRenderSettings.MistBaseColorBId, _settings.baseColorB);
            _material.SetVector(MistRenderSettings.MistLightParamsId, new Vector4(
                _settings.phaseG,
                1f,
                Mathf.Max(0f, _settings.ambientIntensity),
                Mathf.Max(0f, _settings.lightDistance)));
            _material.SetVector(MistRenderSettings.MistDebugParamsId, new Vector4(
                (float)_settings.debugMode,
                _provider.PublishedCenter.y - _provider.Size.y * 0.5f,
                _provider.PublishedCenter.y + _provider.Size.y * 0.5f,
                _settings.volumeMode == MistVolumeMode.Mesh ? 1f : 0f));
        }
    }
}
