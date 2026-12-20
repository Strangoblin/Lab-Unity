// ════════════════════════════════════════════════════════════════
//  SpecularGI Feature — SSSR trace with cubemap fallback.
// ════════════════════════════════════════════════════════════════
using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

public class SpecularGIFeature : ScriptableRendererFeature
{
    [Serializable]
    public class Settings
    {
        public enum DebugMode
        {
            Off = 0, ScreenSource = 1, SkySource = 3,
            Trace = 4, Spatial = 5, Temporal = 6
        }

        [Header("Resources")]
        public Shader shader;
        [HideInInspector] public ComputeShader depthPyramidShader;

        [Header("Parameters")]
        [Range(1f, 2000f)] public float maxDistance = 50f;
        [Range(0.001f, 0.5f)] public float thickness = 0.05f;
        [Range(0f, 0.2f)] public float normalBias = 0.03f;
        [HideInInspector] public SSGITraceBackend traceBackend = SSGITraceBackend.DDA;
        [HideInInspector] public bool experimentalHiZ;


        [Header("Material")]
        [Range(0f, 1f)] public float roughness = 0.1f;
        public bool useMaterialSmoothness;

        [Header("Environment")]
        public bool screenSkyReflection = true;
        public bool screenCloudReflection = true;

        internal static readonly int TraceParamsID = Shader.PropertyToID("_TraceParams");
        internal static readonly int RoughnessID = Shader.PropertyToID("_Roughness");
        internal static readonly int IntensityID = Shader.PropertyToID("_Intensity");
        internal static readonly int SpatialRadiusID = Shader.PropertyToID("_SpatialRadius");
        internal static readonly int FrameIndexID = Shader.PropertyToID("_FrameIndex");
        internal static readonly int DebugModeID = Shader.PropertyToID("_DebugMode");
        internal static readonly int SpecularTextureID = Shader.PropertyToID("_SpecularGITexture");
        internal static readonly int PyramidID = Shader.PropertyToID("_ScreenTraceDepthPyramid");
        internal static readonly int PyramidMipCountID = Shader.PropertyToID("_SSGIPyramidMipCount");
        internal static readonly int PyramidSizeID = Shader.PropertyToID("_SSGIPyramidSize");
        internal static readonly int CloudCenterMiddleID = Shader.PropertyToID("_SSGICloudCenterMiddle");
        internal static readonly int CloudSizeID = Shader.PropertyToID("_SSGICloudSize");
        internal static readonly int CloudTexSizeID = Shader.PropertyToID("_SSGICloudTexSize");
        internal static readonly int EnvFlagsID = Shader.PropertyToID("_SSGIEnvFlags");
    }

    [Serializable]
    public sealed class Controls : SSGIStandaloneControls
    {
        [Header("Artistic")]
        [Range(0f, 10f)] public float intensity = 1f;

        [Header("Debug")]
        public Settings.DebugMode debug = Settings.DebugMode.Off;

        public Controls() { temporalBlend = 0.95f; }
    }

    internal sealed class SpecularGIPass : ScriptableRenderPass
    {
        sealed class TraceData
        {
            public Material material;
            public TextureHandle source;
            public Vector4 traceParams;
            public float roughness;
            public float frameIndex;
            public SSGITraceBackend backend;
            public TextureHandle pyramid;
            public int pyramidMipCount;
            public Vector4 pyramidSize;
            public TextureHandle transparentDepth;
            public TextureHandle transparentNormal;
            public Vector4 envFlags;
            public Vector4 cloudCenterMiddle;
            public Vector4 cloudSize;
            public Vector4 cloudTexSize;
        }

        sealed class FilterPassData
        {
            public Material material;
            public TextureHandle source;
            public float roughness;
            public float spatialRadius;
            public Vector4 envFlags;
            public int shaderPass;
            public TextureHandle transparentDepth;
            public TextureHandle transparentNormal;
        }

        sealed class CompositeData
        {
            public Material material;
            public TextureHandle source;
            public TextureHandle trace;
            public TextureHandle spatial;
            public TextureHandle temporal;
            public TextureHandle target;
            public float intensity;
            public float roughness;
            public Settings.DebugMode debug;
        }

        readonly Settings _settings;
        readonly Controls _controls;
        readonly SSGITraceControls _trace;
        readonly Material _material;
        readonly SSGITemporalFilter _temporal;
        bool _warnedHiZUnavailable;

        public SpecularGIPass(Shader shader, Settings settings, SSGITraceControls trace, Controls controls = null)
        {
            _settings = settings;
            _controls = controls;
            _trace = trace;
            _material = CoreUtils.CreateEngineMaterial(shader);
            _temporal = controls != null ? new SSGITemporalFilter(controls.temporalShader) : null;
            renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            _temporal.BeginFrame(frameData);
            TextureHandle spatial = RecordSpatial(graph, frameData,
                TextureHandle.nullHandle, _temporal.FrameIndex,
                _controls.performance, _settings.roughness, out TextureHandle trace, out var historyKey);
            if (!spatial.IsValid())
            {
                _temporal.CompleteFrame(graph, frameData);
                return;
            }

            TextureHandle temporal = _temporal.Resolve(graph, frameData, spatial,
                SSGITemporalFilter.Signal.SpecularGI, _controls.temporalBlend, historyKey);
            _temporal.CompleteFrame(graph, frameData);
            RecordComposite(graph, frameData, trace, spatial, temporal,
                _controls.intensity, _settings.roughness, _controls.debug);
        }

        public TextureHandle RecordIntegrated(RenderGraph graph, ContextContainer frameData,
            TextureHandle source, int frameIndex, SSGIQuality performance, float roughness,
            out SSGITemporalFilter.HistoryKey historyKey, TextureHandle transparentDepth = default,
            TextureHandle transparentNormal = default, bool sourceHasClouds = false)
        {
            return RecordSpatial(graph, frameData, source, frameIndex,
                performance, roughness, out _, out historyKey, transparentDepth, transparentNormal,
                sourceHasClouds);
        }

        TextureHandle RecordSpatial(RenderGraph graph, ContextContainer frameData,
            TextureHandle inputSource, int frameIndex, SSGIQuality performance,
            float roughness, out TextureHandle traceOutput, out SSGITemporalFilter.HistoryKey historyKey,
            TextureHandle transparentDepth = default, TextureHandle transparentNormal = default,
            bool inputSourceHasClouds = false)
        {
            traceOutput = TextureHandle.nullHandle;
            historyKey = default;
            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            UniversalCameraData camera = frameData.Get<UniversalCameraData>();
            TextureHandle source = inputSource.IsValid() ? inputSource : resources.activeColorTexture;
            if (!source.IsValid() || _material == null || camera.camera == null)
                return TextureHandle.nullHandle;

            SSGITraceBackend backend = _trace.mode == SSGITraceMode.Ray
                ? SSGITraceBackend.Ray : SSGITraceBackend.DDA;
            TextureHandle pyramid = TextureHandle.nullHandle;
            int pyramidMipCount = 0;
            if (_trace.mode == SSGITraceMode.HiZ)
            {
                int stage = inputSource.IsValid() ? SSGIDepthPyramid.OpaqueStage : SSGIDepthPyramid.AfterTransparentsStage;
                SSGIDepthPyramid.TryGet(graph, frameData, resources, camera, _trace.depthPyramidShader,
                    stage, out pyramid, out pyramidMipCount);
                if (!pyramid.IsValid() && !_warnedHiZUnavailable)
                {
                    Debug.LogWarning("SpecularGI HiZ unavailable for this camera; using DDA. Check the compute shader, depth layout and platform support.");
                    _warnedHiZUnavailable = true;
                }
                else if (pyramid.IsValid())
                    _warnedHiZUnavailable = false;
            }
            else
                _warnedHiZUnavailable = false;
            GetQuality(performance, out int downsample,
                out int stepCount, out float spatialRadius);
            RenderTextureDescriptor descriptor = camera.cameraTargetDescriptor;
            descriptor.depthBufferBits = 0;
            descriptor.msaaSamples = 1;
            descriptor.colorFormat = RenderTextureFormat.ARGBHalf;
            RenderTextureDescriptor traceDescriptor = descriptor;
            int divisor = 1 << downsample;
            traceDescriptor.width = Mathf.Max((descriptor.width + divisor - 1) / divisor, 1);
            traceDescriptor.height = Mathf.Max((descriptor.height + divisor - 1) / divisor, 1);
            float clampedRoughness = Mathf.Clamp01(roughness);
            bool useMaterialSmoothness = _settings.useMaterialSmoothness;
            bool runSpatial = useMaterialSmoothness || clampedRoughness > 0.02f;
            Vector4 traceParams = new Vector4(
                Mathf.Max(_settings.maxDistance, 0.001f),
                Mathf.Max(_settings.thickness, 0.0001f),
                Mathf.Max(_settings.normalBias, 0f), stepCount);
            bool cloudsBakedInSource = inputSource.IsValid()
                ? inputSourceHasClouds : SSCFeature.CloudComposited;
            Vector4 cloudSize = SSCFeature.CloudSize;
            bool useScreenSky = _settings.screenSkyReflection;
            bool useScreenClouds = _settings.screenCloudReflection
                && SSCFeature.CloudOcclusionReady
                && !SSCFeature.CloudDebugActive
                && !cloudsBakedInSource
                && cloudSize.x > 0f && cloudSize.y > 0f && cloudSize.z > 0f;
            Texture environment = ReflectionProbe.defaultTexture;
            int environmentFlags = (useScreenSky ? 1 : 0)
                | (useScreenClouds ? 2 : 0)
                | (useMaterialSmoothness ? 4 : 0);
            historyKey = new SSGITemporalFilter.HistoryKey(backend, traceParams,
                new Vector4(clampedRoughness, pyramid.IsValid() ? 1f : 0f, spatialRadius, downsample),
                ReflectionProbe.defaultTextureHDRDecodeValues, _material.shader.GetEntityId(),
                environment != null ? environment.GetEntityId() : EntityId.None,
                environment != null ? environment.updateCount : 0u, transparentDepth.IsValid(),
                transparentNormal.IsValid(), environmentFlags);

            TextureHandle trace = UniversalRenderer.CreateRenderGraphTexture(
                graph, traceDescriptor, "SpecularGI.Trace", false);
            traceOutput = trace;

            Vector4 envFlags = new Vector4(
                useScreenSky ? 1f : 0f,
                useScreenClouds ? 1f : 0f,
                useMaterialSmoothness ? 1f : 0f,
                0f);
            using (var builder = graph.AddRasterRenderPass<TraceData>("SpecularGI.Trace", out var data))
            {
                data.material = _material;
                data.source = source;
                data.traceParams = traceParams;
                data.roughness = clampedRoughness;
                data.frameIndex = frameIndex;
                data.backend = backend;
                data.pyramid = pyramid;
                data.transparentDepth = transparentDepth;
                data.transparentNormal = transparentNormal;
                data.pyramidMipCount = pyramidMipCount;
                data.pyramidSize = new Vector4(camera.cameraTargetDescriptor.width, camera.cameraTargetDescriptor.height, 0f, 0f);
                data.envFlags = envFlags;
                data.cloudCenterMiddle = SSCFeature.CloudCenterAndMiddle;
                data.cloudSize = cloudSize;
                data.cloudTexSize = SSCFeature.CloudTextureSize;

                builder.UseTexture(source, AccessFlags.Read);
                builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                builder.UseTexture(resources.cameraNormalsTexture, AccessFlags.Read);
                if (pyramid.IsValid())
                {
                    builder.UseTexture(pyramid, AccessFlags.Read);
                    builder.AllowGlobalStateModification(true);
                }
                if (useScreenClouds)
                    builder.UseGlobalTexture(SSCFeature.CloudTextureID, AccessFlags.Read);
                SSGITransparentDepth.DeclareRead(builder, transparentDepth, transparentNormal);
                builder.SetRenderAttachment(trace, 0, AccessFlags.Write);
                builder.SetRenderFunc((TraceData pass, RasterGraphContext context) =>
                {
                    CoreUtils.SetKeyword(pass.material, "SSGI_TRACE_RAY", pass.backend == SSGITraceBackend.Ray);
                    CoreUtils.SetKeyword(pass.material, "SSGI_TRACE_HIZ", pass.pyramid.IsValid());
                    CoreUtils.SetKeyword(pass.material, "SSGI_TRANSPARENT_DEPTH", pass.transparentDepth.IsValid());
                    CoreUtils.SetKeyword(pass.material, "SSGI_TRANSPARENT_NORMAL", pass.transparentNormal.IsValid());
                    pass.material.SetVector(Settings.TraceParamsID, pass.traceParams);
                    pass.material.SetFloat(Settings.RoughnessID, pass.roughness);
                    pass.material.SetFloat(Settings.FrameIndexID, pass.frameIndex);
                    pass.material.SetInt(Settings.PyramidMipCountID, pass.pyramidMipCount);
                    pass.material.SetVector(Settings.PyramidSizeID, pass.pyramidSize);
                    pass.material.SetVector(Settings.EnvFlagsID, pass.envFlags);
                    if (pass.envFlags.y > 0.5f)
                    {
                        pass.material.SetVector(Settings.CloudCenterMiddleID, pass.cloudCenterMiddle);
                        pass.material.SetVector(Settings.CloudSizeID, pass.cloudSize);
                        pass.material.SetVector(Settings.CloudTexSizeID, pass.cloudTexSize);
                    }
                    SSGITransparentDepth.Bind(context.cmd, pass.transparentDepth, pass.transparentNormal);
                    if (pass.pyramid.IsValid())
                        context.cmd.SetGlobalTexture(Settings.PyramidID, pass.pyramid);
                    Blitter.BlitTexture(context.cmd, pass.source, new Vector4(1f, 1f, 0f, 0f), pass.material, 0);
                });
            }

            TextureHandle upsampleInput = trace;
            if (runSpatial)
            {
                TextureHandle filtered = UniversalRenderer.CreateRenderGraphTexture(
                    graph, traceDescriptor, "SpecularGI.Filtered", false);
                RecordFilterPass(graph, resources, "SpecularGI.Spatial", trace, filtered, 1,
                    clampedRoughness, spatialRadius, envFlags, transparentDepth, transparentNormal);
                upsampleInput = filtered;
            }

            TextureHandle spatial = UniversalRenderer.CreateRenderGraphTexture(
                graph, descriptor, "SpecularGI.Spatial", false);
            RecordFilterPass(graph, resources, "SpecularGI.Upsample", upsampleInput, spatial, 2,
                clampedRoughness, spatialRadius, envFlags, transparentDepth, transparentNormal);
            return spatial;
        }

        void RecordFilterPass(RenderGraph graph, UniversalResourceData resources, string name,
            TextureHandle source, TextureHandle target, int shaderPass,
            float roughness, float spatialRadius, Vector4 envFlags,
            TextureHandle transparentDepth, TextureHandle transparentNormal)
        {
            using (var builder = graph.AddRasterRenderPass<FilterPassData>(name, out var data))
            {
                data.material = _material;
                data.source = source;
                data.roughness = roughness;
                data.spatialRadius = spatialRadius;
                data.envFlags = envFlags;
                data.shaderPass = shaderPass;
                data.transparentDepth = transparentDepth;
                data.transparentNormal = transparentNormal;

                builder.UseTexture(source, AccessFlags.Read);
                builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                builder.UseTexture(resources.cameraNormalsTexture, AccessFlags.Read);
                SSGITransparentDepth.DeclareRead(builder, transparentDepth, transparentNormal);
                builder.SetRenderAttachment(target, 0, AccessFlags.Write);
                builder.SetRenderFunc((FilterPassData pass, RasterGraphContext context) =>
                {
                    CoreUtils.SetKeyword(pass.material, "SSGI_TRANSPARENT_DEPTH", pass.transparentDepth.IsValid());
                    CoreUtils.SetKeyword(pass.material, "SSGI_TRANSPARENT_NORMAL", pass.transparentNormal.IsValid());
                    pass.material.SetFloat(Settings.RoughnessID, pass.roughness);
                    pass.material.SetFloat(Settings.SpatialRadiusID, pass.spatialRadius);
                    pass.material.SetVector(Settings.EnvFlagsID, pass.envFlags);
                    SSGITransparentDepth.Bind(context.cmd, pass.transparentDepth, pass.transparentNormal);
                    Blitter.BlitTexture(context.cmd, pass.source, new Vector4(1f, 1f, 0f, 0f), pass.material, pass.shaderPass);
                });
            }
        }

        void RecordComposite(RenderGraph graph, ContextContainer frameData,
            TextureHandle trace, TextureHandle spatial, TextureHandle temporal,
            float intensity, float roughness, Settings.DebugMode debug)
        {
            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            TextureHandle source = resources.activeColorTexture;
            RenderTextureDescriptor descriptor = frameData.Get<UniversalCameraData>().cameraTargetDescriptor;
            descriptor.depthBufferBits = 0;
            descriptor.msaaSamples = 1;
            TextureHandle target = UniversalRenderer.CreateRenderGraphTexture(
                graph, descriptor, "SpecularGI.Composite", false);

            using (var builder = graph.AddUnsafePass<CompositeData>("SpecularGI.Composite", out var data))
            {
                data.material = _material;
                data.source = source;
                data.trace = trace;
                data.spatial = spatial;
                data.temporal = temporal;
                data.target = target;
                data.intensity = Mathf.Clamp(intensity, 0f, 10f);
                data.roughness = Mathf.Clamp01(roughness);
                data.debug = debug;

                builder.UseTexture(source, AccessFlags.ReadWrite);
                builder.UseTexture(trace, AccessFlags.Read);
                builder.UseTexture(spatial, AccessFlags.Read);
                builder.UseTexture(temporal, AccessFlags.Read);
                builder.UseTexture(target, AccessFlags.ReadWrite);
                builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                builder.UseTexture(resources.cameraNormalsTexture, AccessFlags.Read);
                builder.UseAllGlobalTextures(true);
                builder.SetRenderFunc((CompositeData pass, UnsafeGraphContext context) =>
                {
                    CommandBuffer commandBuffer = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                    pass.material.SetFloat(Settings.IntensityID, pass.intensity);
                    pass.material.SetFloat(Settings.RoughnessID, pass.roughness);
                    if (pass.debug == Settings.DebugMode.Off)
                    {
                        commandBuffer.SetGlobalTexture(Settings.SpecularTextureID, pass.temporal);
                        Blitter.BlitCameraTexture(commandBuffer,
                            pass.source, pass.target, pass.material, 3);
                    }
                    else
                    {
                        SetDebugMode(pass.material, pass.debug);
                        TextureHandle selected = pass.debug switch
                        {
                            Settings.DebugMode.ScreenSource => pass.trace,
                            Settings.DebugMode.SkySource => pass.trace,
                            Settings.DebugMode.Trace => pass.trace,
                            Settings.DebugMode.Spatial => pass.spatial,
                            _ => pass.temporal
                        };
                        Blitter.BlitCameraTexture(commandBuffer,
                            selected, pass.target, pass.material, 4);
                    }
                    Blitter.BlitCameraTexture(commandBuffer, pass.target, pass.source);
                });
            }
        }

        public void Release()
        {
            _temporal?.Release();
            CoreUtils.Destroy(_material);
        }

        static void GetQuality(SSGIQuality quality,
            out int downsample, out int stepCount, out float spatialRadius)
        {
            switch (quality)
            {
                case SSGIQuality.Low:
                    downsample = 3;
                    stepCount = 32;
                    spatialRadius = 2f;
                    break;
                case SSGIQuality.High:
                    downsample = 1;
                    stepCount = 96;
                    spatialRadius = 1f;
                    break;
                default:
                    downsample = 2;
                    stepCount = 64;
                    spatialRadius = 2f;
                    break;
            }
        }

        static void SetDebugMode(Material material, Settings.DebugMode debug)
        {
            float mode = debug switch
            {
                Settings.DebugMode.ScreenSource => 1f,
                Settings.DebugMode.SkySource => 2f,
                _ => 0f
            };
            material.SetFloat(Settings.DebugModeID, mode);
        }
    }

    [Header("Trace")]
    public SSGITraceControls trace = new();
    public Settings settings = new();
    public Controls controls = new();
    SpecularGIPass _pass;
    SSGIFeature.SmoothnessKeywordPass _enableSmoothnessPass;
    SSGIFeature.SmoothnessKeywordPass _disableSmoothnessPass;

    public override void Create()
    {
        _pass?.Release();
        trace ??= new SSGITraceControls();
        trace.Initialize(settings.traceBackend, settings.experimentalHiZ, settings.depthPyramidShader);
        _pass = settings.shader != null
            ? new SpecularGIPass(settings.shader, settings, trace, controls) : null;
        _enableSmoothnessPass = _pass != null ? new SSGIFeature.SmoothnessKeywordPass(RenderPassEvent.BeforeRenderingPrePasses, true) : null;
        _disableSmoothnessPass = _pass != null ? new SSGIFeature.SmoothnessKeywordPass(RenderPassEvent.AfterRenderingPrePasses, false) : null;
    }

    protected override void Dispose(bool disposing)
    {
        _pass?.Release();
        _pass = null;
        _enableSmoothnessPass = null;
        _disableSmoothnessPass = null;
    }

    public override void AddRenderPasses(
        ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        if (_pass == null || (controls.intensity <= 0f && controls.debug == Settings.DebugMode.Off))
            return;
        _pass.ConfigureInput(SSGITemporalFilter.Inputs(controls.temporalShader && controls.temporalBlend > 0f));
        if (settings.useMaterialSmoothness)
        {
            renderer.EnqueuePass(_enableSmoothnessPass);
            renderer.EnqueuePass(_disableSmoothnessPass);
        }
        renderer.EnqueuePass(_pass);
    }
}
