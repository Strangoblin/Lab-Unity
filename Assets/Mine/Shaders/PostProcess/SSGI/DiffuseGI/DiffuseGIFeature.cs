// ════════════════════════════════════════════════════════════
//  DiffuseGIFeature — 屏幕空间间接漫反射与保边重建
// ════════════════════════════════════════════════════════════
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.RenderGraphModule;
using Mine.SSVGI;

[DisallowMultipleRendererFeature("SSGI (Diffuse GI)")]
public class DiffuseGIFeature : ScriptableRendererFeature
{
    public enum DebugMode { Off, Trace, Indirect, Confidence }
    public enum DepthInput { Opaque, IncludeTransparentDepth }
    public enum OutputMode { Screen, Vertex }

    [System.Serializable]
    public class Settings
    {
        [Header("Technical · Resources")]
        public Shader shader;
        [HideInInspector] public ComputeShader depthPyramidShader;

        [Header("Technical · Geometry")]
        [HideInInspector] public SSGITraceBackend traceBackend = SSGITraceBackend.DDA;
        [HideInInspector] public bool experimentalHiZ;
        [Range(0.1f, 50f)] public float maxDistance = 5f;
        [Range(0.001f, 1f)] public float thickness = 0.15f;
        [Range(0.001f, 0.5f)] public float normalBias = 0.03f;
        [Range(0.01f, 2f)] public float depthSigma = 0.15f;

        internal static readonly int TraceParamsID = Shader.PropertyToID("_GITraceParams");
        internal static readonly int FilterParamsID = Shader.PropertyToID("_GIFilterParams");
        internal static readonly int SourceSizeID = Shader.PropertyToID("_GISourceSize");
        internal static readonly int IntensityID = Shader.PropertyToID("_GIIntensity");
        internal static readonly int ReceiverAlbedoID = Shader.PropertyToID("_GIReceiverAlbedo");
        internal static readonly int RayCountID = Shader.PropertyToID("_GIRayCount");
        internal static readonly int StepCountID = Shader.PropertyToID("_GIStepCount");
        internal static readonly int FrameIndexID = Shader.PropertyToID("_DiffuseGIFrameIndex");
        internal static readonly int DebugModeID = Shader.PropertyToID("_GIDebugMode");
        internal static readonly int TextureID = Shader.PropertyToID("_GITexture");
        internal static readonly int TraceTextureID = Shader.PropertyToID("_GITraceTexture");
        internal static readonly int PyramidID = Shader.PropertyToID("_ScreenTraceDepthPyramid");
        internal static readonly int PyramidMipCountID = Shader.PropertyToID("_SSGIPyramidMipCount");
        internal static readonly int PyramidSizeID = Shader.PropertyToID("_SSGIPyramidSize");
        internal static readonly int TransparentDepthID = Shader.PropertyToID("_GITransparentDepthTexture");
    }

    [System.Serializable]
    public sealed class Controls : SSGIStandaloneControls
    {
        [Header("Input and Output")]
        public DepthInput depthInput;
        [Tooltip("Transparent-queue objects on these layers with a DepthOnly pass can block traced light.")]
        public LayerMask transparentOccluderLayers;
        public OutputMode output;
        public ComputeShader vertexGatherShader;
        public Shader vertexSurfaceShader;

        [Header("Artistic")]
        [Range(0f, 10f)] public float intensity = 1f;
        [Range(0f, 4f)] public float distanceFalloff;
        [ColorUsage(false, false)]
        public Color receiverAlbedo = new(0.8f, 0.8f, 0.8f, 1f);

        [Header("Debug")]
        public DebugMode debug = DebugMode.Off;
    }

    // ════════════════════════════════════════════════════════════
    //  性能档位 — 分辨率、射线和步进预算同源展开
    // ════════════════════════════════════════════════════════════
    internal static Vector3Int GetTier(SSGIQuality performance)
    {
        Vector3Int tier;
        switch (performance)
        {
            case SSGIQuality.Low: tier = new Vector3Int(8, 4, 24); break;
            case SSGIQuality.High: tier = new Vector3Int(3, 8, 64); break;
            default: tier = new Vector3Int(4, 6, 48); break;
        }
        return tier;
    }

    internal class DiffuseGIPass : ScriptableRenderPass
    {
        private readonly Material _material;
        private readonly Settings _settings;
        private readonly Controls _controls;
        private readonly SSGITraceControls _trace;
        private readonly SSGITemporalFilter _temporal;
        private readonly SSGIVertexPass _vertex;
        private bool _warnedHiZUnavailable;

        class PassData
        {
            public Material material;
            public TextureHandle source;
            public int shaderPass;
            public Vector4 traceParams;
            public Vector4 filterParams;
            public Vector4 sourceSize;
            public Color receiverAlbedo;
            public float intensity;
            public int rayCount;
            public int stepCount;
            public int debugMode;
            public int frameIndex;
            public TextureHandle signal;
            public TextureHandle transparentDepth;
            public SSGITraceBackend backend;
            public TextureHandle pyramid;
            public int pyramidMipCount;
            public bool useHiZ;
            public Vector4 pyramidSize;
        }

        public DiffuseGIPass(Material material, Settings settings, SSGITraceControls trace, Controls controls = null,
            SSGIVertexPass vertex = null)
        {
            _material = material;
            _settings = settings;
            _controls = controls;
            _vertex = vertex;
            _trace = trace;
            _temporal = controls != null ? new SSGITemporalFilter(controls.temporalShader) : null;
            // 事件选择：采集输入只允许"不透明 + 天空盒"，且合成必须落在 URP 拷贝
            // _CameraOpaqueTexture（AfterRenderingSkybox 处的颜色拷贝）之前。
            // 同事件下自定义 Feature 先于 URP 内置 Pass 执行（URP 17 RenderGraph：
            // RecordCustomRenderGraphPasses(AfterRenderingSkybox) 在 CopyColorPass 之前），
            // 因此 AfterRenderingSkybox 同时满足"天空盒已绘制"与"早于颜色拷贝"。
            // 旧值 BeforeRenderingTransparents 会让透明物体（水/雨）用未叠加 GI 的旧拷贝
            // 做折射与混合，从而把 GI 结果覆盖掉。
            renderPassEvent = RenderPassEvent.AfterRenderingSkybox;
            requiresIntermediateTexture = true;
            ConfigureInput(ScriptableRenderPassInput.Color | ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal);
        }

        // ════════════════════════════════════════════════════════════
        //  RenderGraph — Trace → SpatialFine → SpatialCoarse → Resolve → Composite
        // ════════════════════════════════════════════════════════════
        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resources = frameData.Get<UniversalResourceData>();
            if (!HasInputs(resources))
                return;

            var camera = frameData.Get<UniversalCameraData>();
            int layers = _controls.depthInput == DepthInput.IncludeTransparentDepth
                ? SSGITransparentDepth.GetLayers(renderGraph, frameData, resources.cameraDepthTexture,
                    _controls.transparentOccluderLayers.value) : 0;
            if (_controls.output == OutputMode.Vertex && _controls.debug == DebugMode.Off && _vertex != null &&
                SSGIVertexPass.SupportsCamera(renderGraph, resources, camera) &&
                RecordVertexOutput(renderGraph, frameData, resources, camera, layers))
            {
                _temporal.InvalidateCamera(camera.camera);
                return;
            }

            SSVGIManager.Find(camera.camera)?.PauseVertexUpdates(camera.camera);
            var transparentDepth = SSGITransparentDepth.Record(renderGraph, frameData, resources.cameraDepthTexture, layers);
            _temporal.BeginFrame(frameData);
            Record(renderGraph, frameData, TextureHandle.nullHandle, false, _temporal.FrameIndex,
                _controls.performance, _controls.intensity, _controls.distanceFalloff,
                _controls.receiverAlbedo, _controls.debug, out _, transparentDepth, layers);
            _temporal.CompleteFrame(renderGraph, frameData);
        }

        bool RecordVertexOutput(RenderGraph graph, ContextContainer frameData, UniversalResourceData resources,
            UniversalCameraData camera, int layers)
        {
            var manager = SSVGIManager.Find(camera.camera);
            if (!manager)
                return false;

            float frameStep = manager.BeginObservation(camera.camera, out var state);
            if (manager.VertexCount == 0)
                return false;
            manager.RefreshReceivers();
            if (!_vertex.HasReceivers(manager, camera.camera))
                return false;
            state.SetOccluderLayers(layers);

            uint interval = (uint)Mathf.Clamp((int)manager.vertexUpdateRate, 1, 4);
            bool update = state.NeedsVertexUpdate(interval, manager.ReceiverRevision);
            TextureHandle signal = TextureHandle.nullHandle;
            if (update)
            {
                var transparentDepth = SSGITransparentDepth.Record(graph, frameData, resources.cameraDepthTexture, layers);
                signal = Record(graph, frameData, resources.activeColorTexture, true, (int)state.vertexObservations + 1,
                    _controls.performance, 1f, _controls.distanceFalloff, Color.white, DebugMode.Off,
                    out _, transparentDepth, layers);
                if (signal.IsValid())
                    state.EnsureBuffer(manager.VertexCount);
            }

            if (state.vertices == null)
                return false;
            var history = graph.ImportBuffer(state.vertices);
            if (signal.IsValid())
            {
                float elapsed = state.RecordVertexObservation(interval, manager.ReceiverRevision, frameStep);
                _vertex.RecordGather(graph, resources, camera, manager, state, history, signal, elapsed, false);
            }
            if (state.observedReceiverRevision == manager.ReceiverRevision)
                _vertex.RecordDisplay(graph, resources, manager, state, history, Mathf.Clamp(_controls.intensity, 0, 10),
                    LinearAlbedo(_controls.receiverAlbedo));
            return true;
        }

        static bool HasInputs(UniversalResourceData resources) => !resources.isActiveTargetBackBuffer &&
            resources.activeColorTexture.IsValid() && resources.cameraDepthTexture.IsValid() &&
            resources.cameraNormalsTexture.IsValid();

        static Color LinearAlbedo(Color color)
        {
            color = color.linear;
            return new Color(Mathf.Clamp01(color.r), Mathf.Clamp01(color.g), Mathf.Clamp01(color.b), 1f);
        }

        public TextureHandle RecordIntegrated(RenderGraph renderGraph, ContextContainer frameData,
            TextureHandle source, int frameIndex, SSGIQuality performance,
            out SSGITemporalFilter.HistoryKey historyKey)
        {
            return Record(renderGraph, frameData, source, true, frameIndex, performance,
                1f, 0f, Color.white, DebugMode.Off, out historyKey);
        }

        private TextureHandle Record(RenderGraph renderGraph, ContextContainer frameData,
            TextureHandle inputSource, bool integrated, int frameIndex, SSGIQuality performance,
            float intensity, float distanceFalloff, Color receiverAlbedo, DebugMode debug,
            out SSGITemporalFilter.HistoryKey historyKey, TextureHandle transparentDepth = default,
            int transparentLayers = 0)
        {
            historyKey = default;
            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            UniversalCameraData camera = frameData.Get<UniversalCameraData>();
            if (!HasInputs(resources))
                return TextureHandle.nullHandle;

            SSGITraceBackend backend = _trace.mode == SSGITraceMode.Ray
                ? SSGITraceBackend.Ray : SSGITraceBackend.DDA;
            TextureHandle pyramid = TextureHandle.nullHandle;
            int pyramidMipCount = 0;
            if (_trace.mode == SSGITraceMode.HiZ)
            {
                SSGIDepthPyramid.TryGet(renderGraph, frameData, resources, camera, _trace.depthPyramidShader,
                    SSGIDepthPyramid.OpaqueStage, out pyramid, out pyramidMipCount);
                if (!pyramid.IsValid() && !_warnedHiZUnavailable)
                {
                    Debug.LogWarning("DiffuseGI HiZ unavailable for this camera; using DDA. Check the compute shader, depth layout and platform support.");
                    _warnedHiZUnavailable = true;
                }
                else if (pyramid.IsValid())
                    _warnedHiZUnavailable = false;
            }
            else
                _warnedHiZUnavailable = false;
            Vector3Int tier = GetTier(performance);
            RenderTextureDescriptor fullDesc = camera.cameraTargetDescriptor;
            fullDesc.depthBufferBits = 0;
            fullDesc.msaaSamples = 1;
            fullDesc.bindMS = false;
            fullDesc.useMipMap = false;
            fullDesc.autoGenerateMips = false;
            fullDesc.enableRandomWrite = false;

            RenderTextureDescriptor giDesc = fullDesc;
            giDesc.graphicsFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat;
            TextureHandle resolved = UniversalRenderer.CreateRenderGraphTexture(renderGraph, giDesc, "DiffuseGI.Resolved", false);
            giDesc.width = Mathf.Max(1, (fullDesc.width + tier.x - 1) / tier.x);
            giDesc.height = Mathf.Max(1, (fullDesc.height + tier.x - 1) / tier.x);
            TextureHandle trace = UniversalRenderer.CreateRenderGraphTexture(renderGraph, giDesc, "DiffuseGI.Trace", false);
            TextureHandle fine = UniversalRenderer.CreateRenderGraphTexture(renderGraph, giDesc, "DiffuseGI.SpatialFine", false);
            TextureHandle filtered = UniversalRenderer.CreateRenderGraphTexture(renderGraph, giDesc, "DiffuseGI.Filtered", false);
            Vector4 size = new Vector4(1f / giDesc.width, 1f / giDesc.height, giDesc.width, giDesc.height);
            TextureHandle source = integrated ? inputSource : resources.activeColorTexture;

            PassData traceData = AddPass(renderGraph, resources, "DiffuseGI.Trace", source, trace, 0, tier, size, frameIndex, TextureHandle.nullHandle,
                intensity, distanceFalloff, receiverAlbedo, debug, backend, 1f, pyramid, pyramidMipCount,
                transparentDepth: transparentDepth);
            Vector4 historyFilter = traceData.filterParams;
            historyFilter.w = pyramid.IsValid() ? 1f : 0f;
            historyKey = new SSGITemporalFilter.HistoryKey(backend, traceData.traceParams,
                historyFilter, new Vector4(tier.x, tier.y, tier.z, 3f), _material.shader.GetInstanceID(),
                environmentId: transparentLayers);
            AddPass(renderGraph, resources, "DiffuseGI.SpatialResolve.Fine", trace, fine, 1, tier, size, frameIndex, TextureHandle.nullHandle,
                intensity, distanceFalloff, receiverAlbedo, debug, backend, useHiZ: pyramid.IsValid(), pyramidMipCount: pyramidMipCount);
            AddPass(renderGraph, resources, "DiffuseGI.SpatialResolve.Coarse", fine, filtered, 1, tier, size, frameIndex, TextureHandle.nullHandle,
                intensity, distanceFalloff, receiverAlbedo, debug, backend, 2f, useHiZ: pyramid.IsValid(), pyramidMipCount: pyramidMipCount);
            AddPass(renderGraph, resources, "DiffuseGI.Resolve", filtered, resolved, 2, tier, size, frameIndex, TextureHandle.nullHandle,
                intensity, distanceFalloff, receiverAlbedo, debug, backend, useHiZ: pyramid.IsValid(), pyramidMipCount: pyramidMipCount);
            if (integrated)
                return resolved;

            TextureHandle temporal = _temporal.Resolve(renderGraph, frameData,
                resolved, SSGITemporalFilter.Signal.DiffuseGI, _controls.temporalBlend, historyKey);
            var compositeDesc = renderGraph.GetTextureDesc(resources.activeColorTexture);
            compositeDesc.name = "DiffuseGI.Composite";
            compositeDesc.clearBuffer = false;
            TextureHandle composite = renderGraph.CreateTexture(compositeDesc);
            AddPass(renderGraph, resources, "DiffuseGI.Composite", resources.activeColorTexture, composite, 3,
                tier, size, frameIndex, temporal, intensity, distanceFalloff, receiverAlbedo, debug, backend,
                useHiZ: pyramid.IsValid(), pyramidMipCount: pyramidMipCount);
            resources.cameraColor = composite;
            return TextureHandle.nullHandle;
        }

        // ════════════════════════════════════════════════════════════
        //  单阶段记录 — 显式资源依赖与相机独立参数快照
        // ════════════════════════════════════════════════════════════
        private PassData AddPass(RenderGraph graph, UniversalResourceData resources, string name,
            TextureHandle source, TextureHandle target, int shaderPass, Vector3Int tier, Vector4 size,
            int frameIndex, TextureHandle signal, float intensity, float distanceFalloff,
            Color receiverAlbedo, DebugMode debug, SSGITraceBackend backend, float spatialStride = 1f,
            TextureHandle pyramid = default, int pyramidMipCount = 0, bool useHiZ = false,
            TextureHandle transparentDepth = default)
        {
            using (var builder = graph.AddRasterRenderPass<PassData>(name, out var data))
            {
                data.material = _material;
                data.source = source;
                data.shaderPass = shaderPass;
                data.traceParams = new Vector4(Mathf.Clamp(_settings.maxDistance, 0.1f, 50f),
                    Mathf.Clamp(_settings.thickness, 0.001f, 1f), Mathf.Clamp(_settings.normalBias, 0.001f, 0.5f),
                    Mathf.Clamp(distanceFalloff, 0f, 4f));
                data.filterParams = new Vector4(Mathf.Clamp(_settings.depthSigma, 0.01f, 2f), 32f,
                    spatialStride, 0f);
                data.sourceSize = size;
                data.receiverAlbedo = LinearAlbedo(receiverAlbedo);
                data.intensity = Mathf.Clamp(intensity, 0f, 10f);
                data.rayCount = tier.y;
                data.stepCount = tier.z;
                data.debugMode = (int)debug;
                data.frameIndex = frameIndex;
                data.signal = signal;
                data.transparentDepth = transparentDepth;
                data.backend = backend;
                data.pyramid = pyramid;
                data.pyramidMipCount = pyramidMipCount;
                data.useHiZ = useHiZ || pyramid.IsValid();
                data.pyramidSize = new Vector4(resources.cameraDepthTexture.IsValid() ? graph.GetTextureDesc(resources.cameraDepthTexture).width : 0,
                    resources.cameraDepthTexture.IsValid() ? graph.GetTextureDesc(resources.cameraDepthTexture).height : 0, 0f, 0f);

                builder.UseTexture(source, AccessFlags.Read);
                builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                builder.UseTexture(resources.cameraNormalsTexture, AccessFlags.Read);
                if (pyramid.IsValid())
                {
                    builder.UseTexture(pyramid, AccessFlags.Read);
                    builder.AllowGlobalStateModification(true);
                }
                if (transparentDepth.IsValid())
                {
                    builder.UseTexture(transparentDepth, AccessFlags.Read);
                    builder.AllowGlobalStateModification(true);
                }
                builder.SetRenderAttachment(target, 0, AccessFlags.Write);
                if (shaderPass == 0)
                    builder.SetGlobalTextureAfterPass(target, Settings.TraceTextureID);
                if (shaderPass == 2)
                    builder.SetGlobalTextureAfterPass(target, Settings.TextureID);
                if (shaderPass == 3)
                {
                    builder.UseTexture(signal, AccessFlags.Read);
                    builder.UseGlobalTexture(Settings.TraceTextureID, AccessFlags.Read);
                    builder.AllowGlobalStateModification(true);
                }
                builder.SetRenderFunc((PassData pass, RasterGraphContext context) =>
                {
                    CoreUtils.SetKeyword(pass.material, "DIFFUSE_GI_LOW", pass.rayCount == 4);
                    CoreUtils.SetKeyword(pass.material, "DIFFUSE_GI_MEDIUM", pass.rayCount == 6);
                    CoreUtils.SetKeyword(pass.material, "DIFFUSE_GI_HIGH", pass.rayCount == 8);
                    CoreUtils.SetKeyword(pass.material, "SSGI_TRACE_RAY", pass.backend == SSGITraceBackend.Ray);
                    CoreUtils.SetKeyword(pass.material, "SSGI_TRACE_HIZ", pass.useHiZ);
                    if (pass.shaderPass == 0)
                        CoreUtils.SetKeyword(pass.material, "DIFFUSE_GI_TRANSPARENT_DEPTH", pass.transparentDepth.IsValid());
                    pass.material.SetVector(Settings.TraceParamsID, pass.traceParams);
                    pass.material.SetVector(Settings.FilterParamsID, pass.filterParams);
                    pass.material.SetVector(Settings.SourceSizeID, pass.sourceSize);
                    pass.material.SetColor(Settings.ReceiverAlbedoID, pass.receiverAlbedo);
                    pass.material.SetFloat(Settings.IntensityID, pass.intensity);
                    pass.material.SetInt(Settings.RayCountID, pass.rayCount);
                    pass.material.SetInt(Settings.StepCountID, pass.stepCount);
                    pass.material.SetInt(Settings.DebugModeID, pass.debugMode);
                    pass.material.SetInt(Settings.FrameIndexID, pass.frameIndex);
                    pass.material.SetInt(Settings.PyramidMipCountID, pass.pyramidMipCount);
                    pass.material.SetVector(Settings.PyramidSizeID, pass.pyramidSize);
                    if (pass.pyramid.IsValid())
                        context.cmd.SetGlobalTexture(Settings.PyramidID, pass.pyramid);
                    if (pass.transparentDepth.IsValid())
                        context.cmd.SetGlobalTexture(Settings.TransparentDepthID, pass.transparentDepth);
                    if (pass.signal.IsValid())
                        context.cmd.SetGlobalTexture(Settings.TextureID, pass.signal);
                    Blitter.BlitTexture(context.cmd, pass.source, new Vector4(1f, 1f, 0f, 0f), pass.material, pass.shaderPass);
                });
                return data;
            }
        }

        public void Release() => _temporal?.Release();

    }

    [Header("Trace")]
    public SSGITraceControls trace = new();
    public Settings settings = new Settings();
    public Controls controls = new Controls();
    private Material _material;
    private Material _vertexMaterial;
    private DiffuseGIPass _pass;

    // ════════════════════════════════════════════════════════════
    //  生命周期 — 显式 Shader 引用、相机筛选与材质释放
    // ════════════════════════════════════════════════════════════
    public override void Create()
    {
        _pass?.Release();
        CoreUtils.Destroy(_material);
        CoreUtils.Destroy(_vertexMaterial);
        _material = null;
        _vertexMaterial = null;
        _pass = null;
        if (settings.shader == null) return;
        trace ??= new SSGITraceControls();
        trace.Initialize(settings.traceBackend, settings.experimentalHiZ, settings.depthPyramidShader);
        _material = CoreUtils.CreateEngineMaterial(settings.shader);
        SSGIVertexPass vertex = null;
        if (controls.vertexGatherShader && controls.vertexSurfaceShader && controls.vertexGatherShader.HasKernel("Gather"))
        {
            _vertexMaterial = CoreUtils.CreateEngineMaterial(controls.vertexSurfaceShader);
            if (_vertexMaterial.FindPass("VertexGI") >= 0)
                vertex = new SSGIVertexPass(controls.vertexGatherShader, _vertexMaterial);
        }
        _pass = new DiffuseGIPass(_material, settings, trace, controls, vertex);
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        CameraData camera = renderingData.cameraData;
        if (_pass == null || camera.renderType == CameraRenderType.Overlay
            || (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView)) return;
        if (controls.intensity <= 0f && controls.debug == DebugMode.Off) return;
        var inputs = ScriptableRenderPassInput.Color | ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal;
        if (controls.temporalBlend > 0 && controls.temporalShader != null)
            inputs |= ScriptableRenderPassInput.Motion;
        _pass.ConfigureInput(inputs);
        renderer.EnqueuePass(_pass);
    }

    protected override void Dispose(bool disposing)
    {
        _pass?.Release();
        CoreUtils.Destroy(_material);
        CoreUtils.Destroy(_vertexMaterial);
        _material = null;
        _vertexMaterial = null;
        _pass = null;
    }
}
