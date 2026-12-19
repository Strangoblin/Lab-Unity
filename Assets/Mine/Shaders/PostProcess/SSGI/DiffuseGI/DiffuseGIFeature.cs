// ════════════════════════════════════════════════════════════
//  DiffuseGIFeature — 屏幕空间间接漫反射与保边重建
// ════════════════════════════════════════════════════════════
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.RenderGraphModule;

public class DiffuseGIFeature : ScriptableRendererFeature
{
    public enum DebugMode { Off, Trace, Indirect, Confidence }

    [System.Serializable]
    public class Settings
    {
        [Header("Resources")]
        public Shader shader;
        [HideInInspector] public ComputeShader depthPyramidShader;

        [Header("Parameters")]
        [Range(0.1f, 50f)] public float maxDistance = 5f;
        [Range(0.001f, 1f)] public float thickness = 0.15f;
        [Range(0.001f, 0.5f)] public float normalBias = 0.03f;
        [Range(0.01f, 2f)] public float depthSigma = 0.15f;
        [HideInInspector] public SSGITraceBackend traceBackend = SSGITraceBackend.DDA;
        [HideInInspector] public bool experimentalHiZ;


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
    }

    [System.Serializable]
    public sealed class Controls : SSGIStandaloneControls
    {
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

    internal static Vector2Int GetTraceResolution(int fullWidth, int fullHeight, SSGIQuality performance)
    {
        Vector3Int tier = GetTier(performance);
        return new Vector2Int(
            Mathf.Max(1, (fullWidth + tier.x - 1) / tier.x),
            Mathf.Max(1, (fullHeight + tier.x - 1) / tier.x));
    }

    internal class DiffuseGIPass : ScriptableRenderPass
    {
        private readonly Material _material;
        private readonly Material _coarseMaterial;
        private readonly Settings _settings;
        private readonly Controls _controls;
        private readonly SSGITraceControls _trace;
        private readonly SSGITemporalFilter _temporal;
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
            public SSGITraceBackend backend;
            public TextureHandle pyramid;
            public int pyramidMipCount;
            public bool useHiZ;
            public Vector4 pyramidSize;
            public TextureHandle transparentDepth;
            public TextureHandle transparentNormal;
        }

        public DiffuseGIPass(Material material, Settings settings, SSGITraceControls trace, Controls controls = null)
        {
            _material = material;
            _coarseMaterial = material != null ? CoreUtils.CreateEngineMaterial(material.shader) : null;
            _settings = settings;
            _controls = controls;
            _trace = trace;
            _temporal = controls != null ? new SSGITemporalFilter(controls.temporalShader) : null;
            renderPassEvent = RenderPassEvent.AfterRenderingSkybox;
            requiresIntermediateTexture = true;
        }

        // ════════════════════════════════════════════════════════════
        //  RenderGraph — Trace → SpatialFine → SpatialCoarse → (LowRes Temporal) → Resolve → Composite
        // ════════════════════════════════════════════════════════════
        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            _temporal.BeginFrame(frameData);
            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            TextureHandle filtered = RecordLowRes(renderGraph, frameData, TextureHandle.nullHandle,
                _temporal.FrameIndex, _controls.performance, _controls.intensity, _controls.distanceFalloff,
                _controls.receiverAlbedo, _controls.debug, out var historyKey, out var tier, out var size,
                out var backend);
            if (!filtered.IsValid())
            {
                _temporal.CompleteFrame(renderGraph, frameData);
                return;
            }

            TextureHandle temporal = _temporal.Resolve(renderGraph, frameData,
                filtered, SSGITemporalFilter.Signal.DiffuseGI, _controls.temporalBlend, historyKey);
            _temporal.CompleteFrame(renderGraph, frameData);

            TextureHandle resolved = RecordResolveInternal(renderGraph, frameData, temporal, tier, size,
                _temporal.FrameIndex, _controls.intensity, _controls.distanceFalloff,
                _controls.receiverAlbedo, _controls.debug, backend);
            if (!resolved.IsValid())
                return;

            TextureHandle source = resources.activeColorTexture;
            var compositeDesc = renderGraph.GetTextureDesc(source);
            compositeDesc.name = "DiffuseGI.Composite";
            compositeDesc.clearBuffer = false;
            TextureHandle composite = renderGraph.CreateTexture(compositeDesc);
            AddPass(renderGraph, resources, "DiffuseGI.Composite", _material, source, composite, 3,
                tier, size, _temporal.FrameIndex, resolved, _controls.intensity, _controls.distanceFalloff,
                _controls.receiverAlbedo, _controls.debug, backend);
            resources.cameraColor = composite;
        }

        public TextureHandle RecordIntegratedLowRes(RenderGraph renderGraph, ContextContainer frameData,
            TextureHandle source, int frameIndex, SSGIQuality performance,
            out SSGITemporalFilter.HistoryKey historyKey, TextureHandle transparentDepth = default,
            TextureHandle transparentNormal = default)
        {
            return RecordLowRes(renderGraph, frameData, source, frameIndex, performance,
                1f, 0f, Color.white, DebugMode.Off, out historyKey, out _, out _, out _,
                transparentDepth, transparentNormal);
        }

        public TextureHandle RecordResolve(RenderGraph renderGraph, ContextContainer frameData,
            TextureHandle lowResSignal, SSGIQuality performance, TextureHandle transparentDepth = default,
            TextureHandle transparentNormal = default)
        {
            if (!lowResSignal.IsValid())
                return TextureHandle.nullHandle;
            UniversalCameraData camera = frameData.Get<UniversalCameraData>();
            Vector3Int tier = GetTier(performance);
            Vector2Int traceRes = GetTraceResolution(
                camera.cameraTargetDescriptor.width, camera.cameraTargetDescriptor.height, performance);
            Vector4 size = new Vector4(1f / traceRes.x, 1f / traceRes.y, traceRes.x, traceRes.y);
            SSGITraceBackend backend = _trace.mode == SSGITraceMode.Ray
                ? SSGITraceBackend.Ray : SSGITraceBackend.DDA;
            return RecordResolveInternal(renderGraph, frameData, lowResSignal, tier, size, 0,
                1f, 0f, Color.white, DebugMode.Off, backend, transparentDepth, transparentNormal);
        }

        public TextureHandle RecordIntegrated(RenderGraph renderGraph, ContextContainer frameData,
            TextureHandle source, int frameIndex, SSGIQuality performance,
            out SSGITemporalFilter.HistoryKey historyKey, TextureHandle transparentDepth = default,
            TextureHandle transparentNormal = default)
        {
            TextureHandle filtered = RecordLowRes(renderGraph, frameData, source, frameIndex, performance,
                1f, 0f, Color.white, DebugMode.Off, out historyKey, out var tier, out var size, out var backend,
                transparentDepth, transparentNormal);
            if (!filtered.IsValid())
                return TextureHandle.nullHandle;
            return RecordResolveInternal(renderGraph, frameData, filtered, tier, size, frameIndex,
                1f, 0f, Color.white, DebugMode.Off, backend, transparentDepth, transparentNormal);
        }

        private TextureHandle RecordLowRes(RenderGraph renderGraph, ContextContainer frameData,
            TextureHandle inputSource, int frameIndex, SSGIQuality performance,
            float intensity, float distanceFalloff, Color receiverAlbedo, DebugMode debug,
            out SSGITemporalFilter.HistoryKey historyKey, out Vector3Int tier, out Vector4 size,
            out SSGITraceBackend backend, TextureHandle transparentDepth = default,
            TextureHandle transparentNormal = default)
        {
            historyKey = default;
            tier = default;
            size = default;
            backend = SSGITraceBackend.DDA;
            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            UniversalCameraData camera = frameData.Get<UniversalCameraData>();
            if (resources.isActiveTargetBackBuffer || !resources.activeColorTexture.IsValid()
                || !resources.cameraDepthTexture.IsValid() || !resources.cameraNormalsTexture.IsValid())
                return TextureHandle.nullHandle;

            backend = _trace.mode == SSGITraceMode.Ray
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
            tier = GetTier(performance);
            RenderTextureDescriptor giDesc = camera.cameraTargetDescriptor;
            giDesc.depthBufferBits = 0;
            giDesc.msaaSamples = 1;
            giDesc.bindMS = false;
            giDesc.useMipMap = false;
            giDesc.autoGenerateMips = false;
            giDesc.enableRandomWrite = false;
            giDesc.graphicsFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat;
            Vector2Int traceRes = GetTraceResolution(giDesc.width, giDesc.height, performance);
            giDesc.width = traceRes.x;
            giDesc.height = traceRes.y;
            TextureHandle trace = UniversalRenderer.CreateRenderGraphTexture(renderGraph, giDesc, "DiffuseGI.Trace", false);
            TextureHandle fine = UniversalRenderer.CreateRenderGraphTexture(renderGraph, giDesc, "DiffuseGI.SpatialFine", false);
            TextureHandle filtered = UniversalRenderer.CreateRenderGraphTexture(renderGraph, giDesc, "DiffuseGI.Filtered", false);
            size = new Vector4(1f / giDesc.width, 1f / giDesc.height, giDesc.width, giDesc.height);
            TextureHandle source = inputSource.IsValid() ? inputSource : resources.activeColorTexture;

            PassData traceData = AddPass(renderGraph, resources, "DiffuseGI.Trace", _material, source, trace, 0, tier, size, frameIndex, TextureHandle.nullHandle,
                intensity, distanceFalloff, receiverAlbedo, debug, backend, 1f, pyramid, pyramidMipCount,
                transparentDepth: transparentDepth, transparentNormal: transparentNormal);
            Vector4 historyFilter = traceData.filterParams;
            historyFilter.w = pyramid.IsValid() ? 1f : 0f;
            historyKey = new SSGITemporalFilter.HistoryKey(backend, traceData.traceParams,
                historyFilter, new Vector4(tier.x, tier.y, tier.z, 4f), _material.shader.GetEntityId(),
                usesTransparentDepth: transparentDepth.IsValid(),
                usesTransparentNormal: transparentNormal.IsValid());
            AddPass(renderGraph, resources, "DiffuseGI.SpatialResolve.Fine", _material, trace, fine, 1, tier, size, frameIndex, TextureHandle.nullHandle,
                intensity, distanceFalloff, receiverAlbedo, debug, backend, 1f,
                transparentDepth: transparentDepth, transparentNormal: transparentNormal);
            AddPass(renderGraph, resources, "DiffuseGI.SpatialResolve.Coarse", _coarseMaterial, fine, filtered, 1, tier, size, frameIndex, TextureHandle.nullHandle,
                intensity, distanceFalloff, receiverAlbedo, debug, backend, 2f,
                transparentDepth: transparentDepth, transparentNormal: transparentNormal);
            return filtered;
        }

        private TextureHandle RecordResolveInternal(RenderGraph renderGraph, ContextContainer frameData,
            TextureHandle filtered, Vector3Int tier, Vector4 size, int frameIndex,
            float intensity, float distanceFalloff, Color receiverAlbedo, DebugMode debug,
            SSGITraceBackend backend, TextureHandle transparentDepth = default,
            TextureHandle transparentNormal = default)
        {
            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            UniversalCameraData camera = frameData.Get<UniversalCameraData>();
            if (resources.isActiveTargetBackBuffer || !resources.activeColorTexture.IsValid()
                || !resources.cameraDepthTexture.IsValid() || !resources.cameraNormalsTexture.IsValid())
                return TextureHandle.nullHandle;

            RenderTextureDescriptor resolvedDesc = camera.cameraTargetDescriptor;
            resolvedDesc.depthBufferBits = 0;
            resolvedDesc.msaaSamples = 1;
            resolvedDesc.bindMS = false;
            resolvedDesc.useMipMap = false;
            resolvedDesc.autoGenerateMips = false;
            resolvedDesc.enableRandomWrite = false;
            resolvedDesc.graphicsFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat;
            TextureHandle resolved = UniversalRenderer.CreateRenderGraphTexture(renderGraph, resolvedDesc, "DiffuseGI.Resolved", false);
            AddPass(renderGraph, resources, "DiffuseGI.Resolve", _material, filtered, resolved, 2, tier, size, frameIndex, TextureHandle.nullHandle,
                intensity, distanceFalloff, receiverAlbedo, debug, backend,
                transparentDepth: transparentDepth, transparentNormal: transparentNormal);
            return resolved;
        }

        // ════════════════════════════════════════════════════════════
        //  单阶段记录 — 显式资源依赖与相机独立参数快照
        // ════════════════════════════════════════════════════════════
        private PassData AddPass(RenderGraph graph, UniversalResourceData resources, string name,
            Material material, TextureHandle source, TextureHandle target, int shaderPass, Vector3Int tier, Vector4 size,
            int frameIndex, TextureHandle signal, float intensity, float distanceFalloff,
            Color receiverAlbedo, DebugMode debug, SSGITraceBackend backend, float spatialStride = 1f,
            TextureHandle pyramid = default, int pyramidMipCount = 0, bool useHiZ = false,
            TextureHandle transparentDepth = default, TextureHandle transparentNormal = default)
        {
            using (var builder = graph.AddRasterRenderPass<PassData>(name, out var data))
            {
                data.material = material;
                data.source = source;
                data.shaderPass = shaderPass;
                data.traceParams = new Vector4(Mathf.Clamp(_settings.maxDistance, 0.1f, 50f),
                    Mathf.Clamp(_settings.thickness, 0.001f, 1f), Mathf.Clamp(_settings.normalBias, 0.001f, 0.5f),
                    Mathf.Clamp(distanceFalloff, 0f, 4f));
                data.filterParams = new Vector4(Mathf.Clamp(_settings.depthSigma, 0.01f, 2f), 32f,
                    spatialStride, 0f);
                data.sourceSize = size;
                Color albedo = receiverAlbedo.linear;
                data.receiverAlbedo = new Color(Mathf.Clamp01(albedo.r), Mathf.Clamp01(albedo.g), Mathf.Clamp01(albedo.b), 1f);
                data.intensity = Mathf.Clamp(intensity, 0f, 10f);
                data.rayCount = tier.y;
                data.stepCount = tier.z;
                data.debugMode = (int)debug;
                data.frameIndex = frameIndex;
                data.signal = signal;
                data.backend = backend;
                data.pyramid = shaderPass == 0 ? pyramid : TextureHandle.nullHandle;
                data.transparentDepth = transparentDepth;
                data.transparentNormal = transparentNormal;
                data.pyramidMipCount = shaderPass == 0 ? pyramidMipCount : 0;
                data.useHiZ = shaderPass == 0 && (useHiZ || pyramid.IsValid());
                if (shaderPass == 0 && resources.cameraDepthTexture.IsValid())
                {
                    TextureDesc depthDesc = graph.GetTextureDesc(resources.cameraDepthTexture);
                    data.pyramidSize = new Vector4(depthDesc.width, depthDesc.height, 0f, 0f);
                }
                else
                {
                    data.pyramidSize = Vector4.zero;
                }

                builder.UseTexture(source, AccessFlags.Read);
                builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                builder.UseTexture(resources.cameraNormalsTexture, AccessFlags.Read);
                if (data.pyramid.IsValid())
                {
                    builder.UseTexture(data.pyramid, AccessFlags.Read);
                    builder.AllowGlobalStateModification(true);
                }
                SSGITransparentDepth.DeclareRead(builder, transparentDepth, transparentNormal);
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
                    if (pass.shaderPass == 0)
                    {
                        CoreUtils.SetKeyword(pass.material, "DIFFUSE_GI_LOW", pass.rayCount == 4);
                        CoreUtils.SetKeyword(pass.material, "DIFFUSE_GI_MEDIUM", pass.rayCount == 6);
                        CoreUtils.SetKeyword(pass.material, "DIFFUSE_GI_HIGH", pass.rayCount == 8);
                        CoreUtils.SetKeyword(pass.material, "SSGI_TRACE_RAY", pass.backend == SSGITraceBackend.Ray);
                        CoreUtils.SetKeyword(pass.material, "SSGI_TRACE_HIZ", pass.useHiZ);
                        pass.material.SetInt(Settings.PyramidMipCountID, pass.pyramidMipCount);
                        pass.material.SetVector(Settings.PyramidSizeID, pass.pyramidSize);
                        pass.material.SetInt(Settings.FrameIndexID, pass.frameIndex);
                        if (pass.pyramid.IsValid())
                            context.cmd.SetGlobalTexture(Settings.PyramidID, pass.pyramid);
                    }
                    pass.material.SetVector(Settings.TraceParamsID, pass.traceParams);
                    pass.material.SetVector(Settings.FilterParamsID, pass.filterParams);
                    pass.material.SetVector(Settings.SourceSizeID, pass.sourceSize);
                    pass.material.SetColor(Settings.ReceiverAlbedoID, pass.receiverAlbedo);
                    pass.material.SetFloat(Settings.IntensityID, pass.intensity);
                    pass.material.SetInt(Settings.RayCountID, pass.rayCount);
                    pass.material.SetInt(Settings.StepCountID, pass.stepCount);
                    pass.material.SetInt(Settings.DebugModeID, pass.debugMode);
                    CoreUtils.SetKeyword(pass.material, "SSGI_TRANSPARENT_DEPTH", pass.transparentDepth.IsValid());
                    CoreUtils.SetKeyword(pass.material, "SSGI_TRANSPARENT_NORMAL", pass.transparentNormal.IsValid());
                    SSGITransparentDepth.Bind(context.cmd, pass.transparentDepth, pass.transparentNormal);
                    if (pass.signal.IsValid())
                        context.cmd.SetGlobalTexture(Settings.TextureID, pass.signal);
                    Blitter.BlitTexture(context.cmd, pass.source, new Vector4(1f, 1f, 0f, 0f), pass.material, pass.shaderPass);
                });
                return data;
            }
        }

        public void Release()
        {
            _temporal?.Release();
            CoreUtils.Destroy(_coarseMaterial);
        }

    }

    [Header("Trace")]
    public SSGITraceControls trace = new();
    public Settings settings = new Settings();
    public Controls controls = new Controls();
    private Material _material;
    private DiffuseGIPass _pass;

    // ════════════════════════════════════════════════════════════
    //  生命周期 — 显式 Shader 引用、相机筛选与材质释放
    // ════════════════════════════════════════════════════════════
    public override void Create()
    {
        _pass?.Release();
        CoreUtils.Destroy(_material);
        _material = null;
        _pass = null;
        if (settings.shader == null) return;
        trace ??= new SSGITraceControls();
        trace.Initialize(settings.traceBackend, settings.experimentalHiZ, settings.depthPyramidShader);
        _material = CoreUtils.CreateEngineMaterial(settings.shader);
        _pass = new DiffuseGIPass(_material, settings, trace, controls);
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        CameraData camera = renderingData.cameraData;
        if (_pass == null || camera.renderType == CameraRenderType.Overlay
            || (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView)) return;
        if (controls.intensity <= 0f && controls.debug == DebugMode.Off) return;
        _pass.ConfigureInput(SSGITemporalFilter.Inputs(controls.temporalShader && controls.temporalBlend > 0f));
        renderer.EnqueuePass(_pass);
    }

    protected override void Dispose(bool disposing)
    {
        _pass?.Release();
        CoreUtils.Destroy(_material);
        _material = null;
        _pass = null;
    }
}
