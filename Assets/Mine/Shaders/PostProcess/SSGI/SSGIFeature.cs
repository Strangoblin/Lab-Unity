// ════════════════════════════════════════════════════════════════
//  SSGI Feature — shared opaque input and one lighting composite.
// ════════════════════════════════════════════════════════════════
using System;
using Mine.Rendering;
using Mine.SSVGI;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;
using UnityEngine.Serialization;
using View = Mine.SSVGI.SSVGIManager.DisplayMode;
using DiffuseOutput = SSGIBranchControls.DiffuseColorOutput;

public class SSGIFeature : ScriptableRendererFeature
{
    public enum DebugMode { Off, AO, DiffuseGI, SpecularGI }

    [Serializable]
    public class Settings : ISerializationCallbackReceiver
    {
        [Header("Resources")]
        public Shader compositeShader;
        public Shader temporalShader;

        [Header("Technical")]
        public SSGITraceControls trace = new();
        public AOFeature.Settings ao = new();
        public DiffuseGIFeature.Settings diffuseGI = new();
        public SpecularGIFeature.Settings specularGI = new();

        [Header("Performance")]
        public SSGIPerformanceControls performance = new();
        
        [Header("Artistic")]
        public SSGIIntensityControls intensity = new();
        public SSGITemporalControls temporal = new();
        public SSGIBranchControls switches = new();

        [Header("Event")]
        public RenderPassEvent passEvent = RenderPassEvent.BeforeRenderingPostProcessing;

        [Header("Debug")]
        public DebugMode debug = DebugMode.Off;

        // These fields read Renderer assets saved before the switches were grouped.
        const int Unset = -1;
        [SerializeField, HideInInspector, FormerlySerializedAs("diffuseDepthInput")]
        int _legacyDiffuseDepthInput = Unset;
        [SerializeField, HideInInspector, FormerlySerializedAs("specularDepthInput")]
        int _legacySpecularDepthInput = Unset;
        [SerializeField, HideInInspector, FormerlySerializedAs("diffuseColorOutput")]
        int _legacyDiffuseColorOutput = Unset;
        [SerializeField, HideInInspector, FormerlySerializedAs("vertexGatherShader")]
        ComputeShader _legacyVertexGatherShader;
        [SerializeField, HideInInspector, FormerlySerializedAs("vertexReceiverShader")]
        Shader _legacyVertexReceiverShader;

        public void OnBeforeSerialize() { }

        public void OnAfterDeserialize()
        {
            switches ??= new SSGIBranchControls();
            if (_legacyDiffuseDepthInput == Unset && _legacySpecularDepthInput == Unset &&
                _legacyDiffuseColorOutput == Unset)
                return;

            if (_legacyDiffuseDepthInput != Unset)
                switches.diffuseDepthInput = (SSGIBranchControls.DepthInput)_legacyDiffuseDepthInput;
            if (_legacySpecularDepthInput != Unset)
                switches.specularDepthInput = (SSGIBranchControls.DepthInput)_legacySpecularDepthInput;
            if (_legacyDiffuseColorOutput != Unset)
                switches.diffuseColorOutput = (SSGIBranchControls.DiffuseColorOutput)_legacyDiffuseColorOutput;
            if (!ReferenceEquals(_legacyVertexGatherShader, null))
                switches.vertexGatherShader = _legacyVertexGatherShader;
            if (!ReferenceEquals(_legacyVertexReceiverShader, null))
                switches.vertexReceiverShader = _legacyVertexReceiverShader;

            _legacyDiffuseDepthInput = _legacySpecularDepthInput = _legacyDiffuseColorOutput = Unset;
            _legacyVertexGatherShader = null;
            _legacyVertexReceiverShader = null;
        }
    }

    sealed class FrameInputs : ContextItem
    {
        public TextureHandle opaqueColor;
        public bool opaqueColorHasClouds;

        public override void Reset()
        {
            opaqueColor = TextureHandle.nullHandle;
            opaqueColorHasClouds = false;
        }
    }

    internal sealed class SmoothnessKeywordPass : ScriptableRenderPass
    {
        static readonly GlobalKeyword WriteSmoothnessKeyword = GlobalKeyword.Create("_WRITE_SMOOTHNESS");
        readonly bool _enable;

        sealed class PassData { public bool enable; }

        public SmoothnessKeywordPass(RenderPassEvent passEvent, bool enable)
        {
            renderPassEvent = passEvent;
            _enable = enable;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            using var builder = graph.AddUnsafePass<PassData>(
                _enable ? "SSGI.EnableWriteSmoothness" : "SSGI.DisableWriteSmoothness", out var data);
            data.enable = _enable;
            builder.AllowGlobalStateModification(true);
            builder.AllowPassCulling(false);
            builder.SetRenderFunc((PassData pass, UnsafeGraphContext context) =>
            {
                context.cmd.SetKeyword(WriteSmoothnessKeyword, pass.enable);
            });
        }
    }

    sealed class OpaqueColorPass : ScriptableRenderPass
    {
        public OpaqueColorPass()
        {
            // Run at BeforeRenderingTransparents (after TransparentCameraPass at -1) so we can
            // reuse TransparentFeature's pre-transparent HDR snapshot instead of copying twice.
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
            requiresIntermediateTexture = true;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            var inputs = frameData.GetOrCreate<FrameInputs>();
            TextureHandle sharedOpaque = TransparentFrameResources.Get(frameData).ColorBeforeTransparents;
            if (sharedOpaque.IsValid())
            {
                inputs.opaqueColor = sharedOpaque;
                inputs.opaqueColorHasClouds = SSCFeature.CloudComposited;
                return;
            }

            var resources = frameData.Get<UniversalResourceData>();
            var source = resources.activeColorTexture;
            if (resources.isActiveTargetBackBuffer || !source.IsValid())
                return;

            var desc = graph.GetTextureDesc(source);
            desc.name = "SSGI.OpaqueColor";
            desc.msaaSamples = MSAASamples.None;
            desc.bindTextureMS = false;
            desc.clearBuffer = false;
            var snapshot = graph.CreateTexture(desc);
            graph.AddBlitPass(source, snapshot, Vector2.one, Vector2.zero, passName: desc.name);
            inputs.opaqueColor = snapshot;
            inputs.opaqueColorHasClouds = SSCFeature.CloudComposited;
        }
    }

    sealed class SSGIPass : ScriptableRenderPass
    {
        sealed class CompositeData
        {
            public Material material;
            public TextureHandle scene;
            public TextureHandle ao;
            public TextureHandle diffuse;
            public TextureHandle vertexDiffuse;
            public TextureHandle specular;
            public Vector4 parameters;
            public Vector4 flags;
            public float roughness;
            public float debug;
            public TextureHandle transparentDepth;
            public TextureHandle transparentNormal;
        }

        static readonly int AOTextureID = Shader.PropertyToID("_SSGIAOTexture");
        static readonly int DiffuseTextureID = Shader.PropertyToID("_SSGIDiffuseTexture");
        static readonly int VertexDiffuseTextureID = Shader.PropertyToID("_SSGIVertexDiffuseTexture");
        static readonly int SpecularTextureID = Shader.PropertyToID("_SSGISpecularTexture");
        static readonly int ParamsID = Shader.PropertyToID("_SSGIParams");
        static readonly int ModuleFlagsID = Shader.PropertyToID("_SSGIModuleFlags");
        static readonly int RoughnessID = Shader.PropertyToID("_SSGIRoughness");
        static readonly int DebugID = Shader.PropertyToID("_SSGIDebugMode");

        readonly Settings _settings;
        readonly Material _compositeMaterial;
        readonly Material _aoMaterial;
        readonly Material _diffuseMaterial;
        readonly Material _vertexMaterial;
        readonly SSGIVertexPass _vertexPass;
        readonly AOFeature.AOPass _aoPass;
        readonly DiffuseGIFeature.DiffuseGIPass _diffusePass;
        readonly SpecularGIFeature.SpecularGIPass _specularPass;
        readonly SSGITemporalFilter _temporal;

        public SSGIPass(Settings settings)
        {
            _settings = settings;
            _compositeMaterial = CoreUtils.CreateEngineMaterial(settings.compositeShader);
            _temporal = new SSGITemporalFilter(settings.temporalShader);
            if (settings.ao.shader != null)
            {
                _aoMaterial = CoreUtils.CreateEngineMaterial(settings.ao.shader);
                _aoPass = new AOFeature.AOPass(_aoMaterial, settings.ao);
            }
            if (settings.diffuseGI.shader != null)
            {
                _diffuseMaterial = CoreUtils.CreateEngineMaterial(settings.diffuseGI.shader);
                _diffusePass = new DiffuseGIFeature.DiffuseGIPass(_diffuseMaterial, settings.diffuseGI, settings.trace);
                var switches = settings.switches;
                if (switches.vertexGatherShader && switches.vertexReceiverShader &&
                    switches.vertexGatherShader.HasKernel("Gather"))
                {
                    _vertexMaterial = CoreUtils.CreateEngineMaterial(switches.vertexReceiverShader);
                    _vertexPass = new SSGIVertexPass(switches.vertexGatherShader, _vertexMaterial);
                }
            }
            if (settings.specularGI.shader != null)
                _specularPass = new SpecularGIFeature.SpecularGIPass(settings.specularGI.shader, settings.specularGI, settings.trace);

            renderPassEvent = settings.passEvent;
            requiresIntermediateTexture = true;
        }

        public void ConfigureCameraInputs(CameraData camera)
        {
            bool motion = _settings.temporalShader && (
                (AOEnabled && _settings.temporal.ao > 0f) ||
                (SpecularEnabled && _settings.temporal.specularGI > 0f) ||
                (DiffuseEnabled && DiffuseNeedsMotion(camera)));
            ConfigureInput(SSGITemporalFilter.Inputs(motion));
        }

        bool DiffuseNeedsMotion(CameraData camera)
        {
            var output = _settings.switches.diffuseColorOutput;
            var manager = output == DiffuseOutput.Screen ? null : SSVGIManager.Find(camera.camera);
            if (manager && manager.UsesPointLayouts && manager.display != View.VertexGI &&
                _vertexPass != null && _vertexPass.SupportsDiffuse(manager) &&
                SSGIVertexPass.SupportsTarget(camera.camera, camera.cameraTargetDescriptor))
                return manager.display == View.ScreenTemporal && _settings.temporal.diffuseGI > 0f;
            if (output == DiffuseOutput.Vertex)
                return false;
            if (_settings.temporal.diffuseGI > 0f || DiffuseInterval(null) > 1)
                return true;

            // Auto Hybrid needs reprojection only when the manager can actually decimate.
            if (output != DiffuseOutput.Hybrid ||
                _settings.performance.diffuseUpdateRate != SSGIPerformanceControls.UpdateRate.Auto ||
                !manager || _vertexPass == null || !_vertexPass.SupportsDiffuse(manager) ||
                !SSGIVertexPass.SupportsTarget(camera.camera, camera.cameraTargetDescriptor))
                return false;
            if (DiffuseInterval(manager) == 1)
                return false;
            manager.EnsureGeometry();
            return SSGIVertexPass.HasReceiver(manager, camera.camera);
        }

        int DiffuseInterval(SSVGIManager manager)
        {
            int rate = (int)_settings.performance.diffuseUpdateRate;
            if (rate == 0 && manager)
                rate = (int)manager.vertexUpdateRate;
            return rate == 2 || rate == 4 ? rate : 1;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            if (resources.isActiveTargetBackBuffer || !resources.activeColorTexture.IsValid()
                || !resources.cameraDepthTexture.IsValid() || !resources.cameraNormalsTexture.IsValid())
                return;

            TextureHandle scene = resources.activeColorTexture;
            FrameInputs frameInputs = frameData.GetOrCreate<FrameInputs>();
            TextureHandle opaqueColor = frameInputs.opaqueColor;
            bool opaqueHasClouds = opaqueColor.IsValid()
                ? frameInputs.opaqueColorHasClouds : SSCFeature.CloudComposited;
            if (!opaqueColor.IsValid())
                opaqueColor = scene;

            var switches = _settings.switches;
            bool diffuseUsesTransparents = DiffuseEnabled &&
                switches.diffuseDepthInput == SSGIBranchControls.DepthInput.OpaqueAndTransparent;
            bool specularUsesTransparents = SpecularEnabled &&
                switches.specularDepthInput == SSGIBranchControls.DepthInput.OpaqueAndTransparent;
            TextureHandle transparentDepth = default;
            TextureHandle transparentNormal = default;
            if (diffuseUsesTransparents || specularUsesTransparents)
            {
                transparentDepth = SSGITransparentDepth.Get(graph, frameData, resources.cameraDepthTexture);
                transparentNormal = SSGITransparentDepth.GetNormal(graph, frameData, resources.cameraDepthTexture);
            }

            _temporal.BeginFrame(frameData);
            int frameIndex = _temporal.FrameIndex;
            SSGITemporalFilter.HistoryKey specularHistoryKey = default;
            TextureHandle diffuse = RecordDiffuse(graph, frameData, resources, opaqueColor,
                diffuseUsesTransparents ? transparentDepth : default,
                diffuseUsesTransparents ? transparentNormal : default, out var receiver);
            if (receiver.bypassComposite)
            {
                _temporal.CompleteFrame(graph, frameData);
                return;
            }
            var vertexDiffuse = receiver.texture;
            TextureHandle ao = AOEnabled
                ? _aoPass.RecordIntegrated(graph, frameData, scene, frameIndex,
                    _settings.performance.ao) : TextureHandle.nullHandle;
            TextureHandle specular = SpecularEnabled
                ? _specularPass.RecordIntegrated(graph, frameData, opaqueColor, frameIndex,
                    _settings.performance.specularGI, _settings.specularGI.roughness,
                    out specularHistoryKey,
                    specularUsesTransparents ? transparentDepth : default,
                    specularUsesTransparents ? transparentNormal : default,
                    opaqueHasClouds) : TextureHandle.nullHandle;

            if (ao.IsValid())
                ao = _temporal.Resolve(graph, frameData, ao,
                    SSGITemporalFilter.Signal.AO, _settings.temporal.ao,
                    _aoPass.HistoryKey(_settings.performance.ao, 0f));
            if (specular.IsValid())
                specular = _temporal.Resolve(graph, frameData, specular,
                    SSGITemporalFilter.Signal.SpecularGI, _settings.temporal.specularGI, specularHistoryKey);
            _temporal.CompleteFrame(graph, frameData);

            if (!ao.IsValid() && !diffuse.IsValid() && !vertexDiffuse.IsValid() && !specular.IsValid())
                return;

            TextureDesc descriptor = graph.GetTextureDesc(scene);
            descriptor.name = "SSGI.Composite";
            descriptor.clearBuffer = false;
            TextureHandle output = graph.CreateTexture(descriptor);

            using (var builder = graph.AddRasterRenderPass<CompositeData>("SSGI.Composite", out var data))
            {
                data.material = _compositeMaterial;
                data.scene = scene;
                data.ao = ao;
                data.diffuse = diffuse;
                data.vertexDiffuse = vertexDiffuse;
                data.specular = specular;
                data.parameters = new Vector4(
                    Mathf.Clamp(_settings.intensity.ao, 0f, 10f),
                    Mathf.Clamp(_settings.intensity.diffuseGI, 0f, 10f) * receiver.screenScale,
                    Mathf.Clamp(_settings.intensity.specularGI, 0f, 10f),
                    _settings.specularGI.useMaterialSmoothness ? 1f : 0f);
                data.flags = new Vector4(ao.IsValid() ? 1f : 0f, diffuse.IsValid() ? 1f : 0f,
                    specular.IsValid() ? 1f : 0f, vertexDiffuse.IsValid() ? 1f : 0f);
                data.roughness = Mathf.Clamp01(_settings.specularGI.roughness);
                data.debug = (float)_settings.debug;
                data.transparentDepth = transparentDepth;
                data.transparentNormal = transparentNormal;

                builder.UseTexture(scene, AccessFlags.Read);
                SSGITransparentDepth.DeclareRead(builder, transparentDepth, transparentNormal);
                builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                builder.UseTexture(resources.cameraNormalsTexture, AccessFlags.Read);
                if (ao.IsValid())
                    builder.UseTexture(ao, AccessFlags.Read);
                if (diffuse.IsValid())
                    builder.UseTexture(diffuse, AccessFlags.Read);
                if (vertexDiffuse.IsValid())
                    builder.UseTexture(vertexDiffuse, AccessFlags.Read);
                if (specular.IsValid())
                    builder.UseTexture(specular, AccessFlags.Read);
                builder.SetRenderAttachment(output, 0, AccessFlags.Write);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc((CompositeData pass, RasterGraphContext context) =>
                {
                    pass.material.SetVector(ParamsID, pass.parameters);
                    pass.material.SetVector(ModuleFlagsID, pass.flags);
                    pass.material.SetFloat(RoughnessID, pass.roughness);
                    pass.material.SetFloat(DebugID, pass.debug);
                    if (pass.ao.IsValid())
                        context.cmd.SetGlobalTexture(AOTextureID, pass.ao);
                    if (pass.diffuse.IsValid())
                        context.cmd.SetGlobalTexture(DiffuseTextureID, pass.diffuse);
                    if (pass.vertexDiffuse.IsValid())
                        context.cmd.SetGlobalTexture(VertexDiffuseTextureID, pass.vertexDiffuse);
                    if (pass.specular.IsValid())
                        context.cmd.SetGlobalTexture(SpecularTextureID, pass.specular);
                    CoreUtils.SetKeyword(pass.material, "SSGI_TRANSPARENT_DEPTH", pass.transparentDepth.IsValid());
                    CoreUtils.SetKeyword(pass.material, "SSGI_TRANSPARENT_NORMAL", pass.transparentNormal.IsValid());
                    SSGITransparentDepth.Bind(context.cmd, pass.transparentDepth, pass.transparentNormal);
                    Blitter.BlitTexture(context.cmd, pass.scene, new Vector4(1f, 1f, 0f, 0f), pass.material, 0);
                });
            }

            resources.cameraColor = output;
        }

        struct ReceiverOutput
        {
            public TextureHandle texture;
            public bool bypassComposite;
            public float screenScale;
        }

        TextureHandle RecordDiffuse(RenderGraph graph, ContextContainer frameData, UniversalResourceData resources,
            TextureHandle source, TextureHandle transparentDepth, TextureHandle transparentNormal,
            out ReceiverOutput receiver)
        {
            receiver = new ReceiverOutput { screenScale = 1f };
            var camera = frameData.Get<UniversalCameraData>();
            var manager = SSVGIManager.Find(camera.camera);
            var output = _settings.switches.diffuseColorOutput;
            bool vertexOnly = output == DiffuseOutput.Vertex;
            bool points = manager && manager.UsesPointLayouts;
            bool canReceive = DiffuseEnabled && manager && output != DiffuseOutput.Screen &&
                _vertexPass != null && _vertexPass.SupportsDiffuse(manager) &&
                SSGIVertexPass.SupportsCamera(graph, resources, camera);
            var view = canReceive && points ? manager.display : View.VertexGI;
            bool known = canReceive && points && manager.input == SSVGIManager.InputMode.KnownColors;
            bool screenPreview = view == View.ScreenInput || view == View.ScreenCurrent || view == View.ScreenTemporal;
            bool diagnostics = known || (view != View.VertexGI && !screenPreview);
            receiver.bypassComposite = diagnostics;
            if (!DiffuseEnabled || diagnostics || (vertexOnly && view != View.ScreenTemporal))
                _temporal.ScheduleDiffuse(graph, resources, 0, 0, false, out _);
            if (!DiffuseEnabled || view == View.BaseOnly || (known && screenPreview))
            {
                manager?.PauseVertexUpdates(camera.camera);
                return TextureHandle.nullHandle;
            }

            SSVGIManager.CameraHistory history = null;
            float dt = 0f;
            if (canReceive)
            {
                dt = manager.BeginObservation(camera.camera, out history);
                if (history.previousDisplay != view || history.frame == 1)
                    _temporal.ScheduleDiffuse(graph, resources, 0, 0, false, out _);
                history.previousDisplay = view;
                if (screenPreview)
                {
                    history.PauseVertexUpdates();
                    receiver.screenScale = manager.intensity;
                    receiver.bypassComposite = view == View.ScreenInput;
                    return RecordScreenPreview(graph, frameData, resources, source, transparentDepth,
                        transparentNormal, view, (int)history.frame);
                }
                if (!SSGIVertexPass.HasReceiver(manager, camera.camera) ||
                    (points && !diagnostics && manager.intensity <= 0))
                    history = null;
            }
            vertexOnly |= diagnostics;
            if (history == null)
            {
                manager?.PauseVertexUpdates(camera.camera);
                if (vertexOnly)
                    return TextureHandle.nullHandle;
            }

            int interval = known ? 1 : DiffuseInterval(history != null ? manager : null);
            int settings = interval > 1
                ? DiffuseScheduleKey(history != null, transparentDepth.IsValid(), transparentNormal.IsValid()) : 0;
            if (history != null)
            {
                int? requested = vertexOnly ? settings : (int?)null;
                if (history.vertexOnlySettings != requested)
                    history.PauseVertexUpdates();
                history.vertexOnlySettings = requested;
            }
            // Pure Screen diffuse runs Temporal at trace resolution before bilateral upsample,
            // cutting history VRAM and temporal shading cost by up to 16x without touching VGI.
            if (history == null)
            {
                Vector2Int traceRes = DiffuseGIFeature.GetTraceResolution(
                    camera.cameraTargetDescriptor.width, camera.cameraTargetDescriptor.height,
                    _settings.performance.diffuseGI);
                bool screenTrace = _temporal.ScheduleDiffuse(graph, resources, interval, settings, false,
                    out int screenSample, traceRes.x, traceRes.y);
                SSGITemporalFilter.HistoryKey screenKey = default;
                TextureHandle lowRes = screenTrace
                    ? _diffusePass.RecordIntegratedLowRes(graph, frameData, source, screenSample,
                        _settings.performance.diffuseGI, out screenKey, transparentDepth, transparentNormal)
                    : TextureHandle.nullHandle;
                TextureHandle lowResTemporal = _temporal.Resolve(graph, frameData, lowRes,
                    SSGITemporalFilter.Signal.DiffuseGI, _settings.temporal.diffuseGI, screenKey);
                return lowResTemporal.IsValid()
                    ? _diffusePass.RecordResolve(graph, frameData, lowResTemporal,
                        _settings.performance.diffuseGI, transparentDepth, transparentNormal)
                    : TextureHandle.nullHandle;
            }

            // Advance spatial fades even on frames that reuse the observation.
            bool adding = points && manager.UpdatePointLod(history, camera.cameraTargetDescriptor.height);
            bool due = adding || history.NeedsVertexUpdate((uint)interval);
            // Pure Vertex has no screen history to reproject. Its observation clock is
            // independent of motion vectors and the shared screen ping-pong buffers.
            int sample = vertexOnly ? (int)history.vertexObservations + (points ? 1 : 0) : 0;
            bool trace = vertexOnly ? due : _temporal.ScheduleDiffuse(graph, resources, interval, settings, due, out sample);
            SSGITemporalFilter.HistoryKey key = default;
            TextureHandle diffuse = known ? source : trace
                ? _diffusePass.RecordIntegrated(graph, frameData, source, sample,
                    _settings.performance.diffuseGI, out key, transparentDepth, transparentNormal)
                : TextureHandle.nullHandle;

            receiver.texture = RecordVertexDiffuse(graph, resources, camera, manager, history,
                diffuse, key, (uint)interval, dt, adding, known, diagnostics);
            return vertexOnly ? TextureHandle.nullHandle :
                _temporal.Resolve(graph, frameData, diffuse, SSGITemporalFilter.Signal.DiffuseGI,
                    _settings.temporal.diffuseGI, key);
        }

        TextureHandle RecordScreenPreview(RenderGraph graph, ContextContainer frameData,
            UniversalResourceData resources, TextureHandle source, TextureHandle depth,
            TextureHandle normal, View view, int sample)
        {
            bool temporal = view == View.ScreenTemporal;
            _temporal.ScheduleDiffuse(graph, resources, temporal ? 1 : 0, 0, false, out _);
            var signal = _diffusePass.RecordIntegrated(graph, frameData, source, sample,
                _settings.performance.diffuseGI, out var key, depth, normal);
            if (view == View.ScreenInput && signal.IsValid())
            {
                graph.AddBlitPass(signal, resources.activeColorTexture, Vector2.one, Vector2.zero,
                    passName: "SSGI.ScreenInput");
                return TextureHandle.nullHandle;
            }
            return temporal ? _temporal.Resolve(graph, frameData, signal,
                SSGITemporalFilter.Signal.DiffuseGI, _settings.temporal.diffuseGI, key) : signal;
        }

        TextureHandle RecordVertexDiffuse(RenderGraph graph, UniversalResourceData resources,
            UniversalCameraData camera, SSVGIManager manager, SSVGIManager.CameraHistory history,
            TextureHandle diffuse, SSGITemporalFilter.HistoryKey key, uint interval, float dt,
            bool adding, bool known, bool diagnostics)
        {
            // A camera cut or missing motion can force a Screen refresh between vertex observations.
            if (diffuse.IsValid())
            {
                history.SetTraceKey(key);
                history.EnsureBuffer(manager.ActiveVertexCount);
            }
            if (history.vertices == null)
                return TextureHandle.nullHandle;

            var vertices = graph.ImportBuffer(history.vertices);
            var cache = manager.UsesPointLayouts ? manager.StaticGI.Prepare(graph, manager) : null;
            if (diffuse.IsValid() && (adding || history.NeedsVertexUpdate(interval)))
            {
                float step = history.RecordVertexObservation(interval, dt);
                _vertexPass.RecordGather(graph, resources, camera, manager, history, vertices, diffuse, step, known, cache);
            }
            if (diagnostics)
            {
                float intensity = manager.display == View.Samples ? -1 : manager.display == View.Age ? -2 : manager.intensity;
                _vertexPass.RecordDisplay(graph, resources, manager, history, vertices, intensity, cache: cache);
                return TextureHandle.nullHandle;
            }
            return _vertexPass.RecordDiffuse(graph, resources, manager, history, vertices, cache);
        }

        // The effective trace key (including Hi-Z availability) only exists after recording.
        // Check requested inputs first so a change cannot wait for the next scheduled trace.
        int DiffuseScheduleKey(bool vertex, bool depth, bool normal)
        {
            var gi = _settings.diffuseGI;
            int geometry = HashCode.Combine(gi.maxDistance, gi.thickness, gi.normalBias, gi.depthSigma);
            return HashCode.Combine(geometry, _settings.trace.mode, _settings.trace.depthPyramidShader,
                _settings.performance.diffuseGI, _settings.temporal.diffuseGI > 0f, vertex, depth, normal);
        }

        bool AOEnabled => _aoPass != null && _settings.intensity.ao > 0f;
        bool DiffuseEnabled => _diffusePass != null && _settings.intensity.diffuseGI > 0f;
        bool SpecularEnabled => _specularPass != null && _settings.intensity.specularGI > 0f;
        public bool HasLightingTrace => DiffuseEnabled || SpecularEnabled;
        public bool HasEnabledModule => AOEnabled || HasLightingTrace;

        public void InvalidateCamera(Camera camera)
        {
            _temporal.InvalidateCamera(camera);
            SSVGIManager.Find(camera)?.PauseVertexUpdates(camera);
        }

        public void Release()
        {
            _aoPass?.Release();
            _diffusePass?.Release();
            _specularPass?.Release();
            _temporal.Release();
            CoreUtils.Destroy(_aoMaterial);
            CoreUtils.Destroy(_diffuseMaterial);
            CoreUtils.Destroy(_vertexMaterial);
            CoreUtils.Destroy(_compositeMaterial);
        }
    }

    public Settings settings = new();
    SSGIPass _pass;
    OpaqueColorPass _opaqueColorPass;
    SmoothnessKeywordPass _enableSmoothnessPass;
    SmoothnessKeywordPass _disableSmoothnessPass;

    public override void Create()
    {
        _pass?.Release();
        settings.switches ??= new SSGIBranchControls();
        settings.trace ??= new SSGITraceControls();
        settings.trace.Initialize(settings.diffuseGI.traceBackend, settings.diffuseGI.experimentalHiZ,
            settings.diffuseGI.depthPyramidShader);
        _pass = settings.compositeShader != null ? new SSGIPass(settings) : null;
        _opaqueColorPass = _pass != null ? new OpaqueColorPass() : null;
        _enableSmoothnessPass = _pass != null ? new SmoothnessKeywordPass(RenderPassEvent.BeforeRenderingPrePasses, true) : null;
        _disableSmoothnessPass = _pass != null ? new SmoothnessKeywordPass(RenderPassEvent.AfterRenderingPrePasses, false) : null;
    }

    protected override void Dispose(bool disposing)
    {
        _pass?.Release();
        _pass = null;
        _opaqueColorPass = null;
        _enableSmoothnessPass = null;
        _disableSmoothnessPass = null;
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        CameraData camera = renderingData.cameraData;
        if (_pass == null || camera.renderType == CameraRenderType.Overlay
            || (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView))
            return;
        if (!_pass.HasEnabledModule)
        {
            _pass.InvalidateCamera(camera.camera);
            return;
        }
        _pass.renderPassEvent = settings.passEvent;
        _pass.ConfigureCameraInputs(camera);
        if (settings.specularGI.useMaterialSmoothness && settings.intensity.specularGI > 0f)
        {
            renderer.EnqueuePass(_enableSmoothnessPass);
            renderer.EnqueuePass(_disableSmoothnessPass);
        }
        if (_pass.HasLightingTrace && settings.passEvent > RenderPassEvent.AfterRenderingSkybox)
            renderer.EnqueuePass(_opaqueColorPass);
        renderer.EnqueuePass(_pass);
    }
}
