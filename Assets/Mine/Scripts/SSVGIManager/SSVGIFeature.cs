using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Mine.SSVGI
{
    public sealed class SSVGIFeature : ScriptableRendererFeature
    {
        public ComputeShader gatherShader;
        public Shader surfaceShader;
        public Shader compositeShader;
        public Shader temporalShader;
        public DiffuseGIFeature.Settings diffuse = new();
        [Header("Performance")]
        public SSGIQuality quality = SSGIQuality.Medium;
        [Header("Screen History")]
        [Range(0, 0.98f)] public float screenHistory = 0.85f;

        Material _trace, _display, _composite;
        PrototypePass _pass;

        public override void Create()
        {
            Dispose(true);
            if (!gatherShader || !surfaceShader || diffuse?.shader == null || !compositeShader || !temporalShader)
                return;
            _trace = CoreUtils.CreateEngineMaterial(diffuse.shader);
            _display = CoreUtils.CreateEngineMaterial(surfaceShader);
            _composite = CoreUtils.CreateEngineMaterial(compositeShader);
            _pass = new PrototypePass(this, _trace, _display, _composite);
        }

        protected override void Dispose(bool disposing)
        {
            _pass?.Release();
            _pass = null;
            CoreUtils.Destroy(_trace);
            CoreUtils.Destroy(_display);
            CoreUtils.Destroy(_composite);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var camera = renderingData.cameraData.camera;
            if (_pass == null || renderingData.cameraData.renderType != CameraRenderType.Base ||
                (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView))
                return;
            var manager = SSVGIManager.Find(camera);
            if (!manager)
                return;

            var inputs = ScriptableRenderPassInput.Color | ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal;
            if (manager.display == SSVGIManager.DisplayMode.ScreenTemporal &&
                manager.input == SSVGIManager.InputMode.DiffuseGI && manager.intensity > 0 && screenHistory > 0)
                inputs |= ScriptableRenderPassInput.Motion;
            _pass.ConfigureInput(inputs);
            renderer.EnqueuePass(_pass);
        }

        sealed class PrototypePass : ScriptableRenderPass
        {
            static readonly int CompositeParamsID = Shader.PropertyToID("_SSGIParams");
            static readonly int ModuleFlagsID = Shader.PropertyToID("_SSGIModuleFlags");
            static readonly int DebugModeID = Shader.PropertyToID("_SSGIDebugMode");
            static readonly int DiffuseTextureID = Shader.PropertyToID("_SSGIDiffuseTexture");

            readonly SSVGIFeature _feature;
            readonly DiffuseGIFeature.DiffuseGIPass _diffuse;
            readonly SSGITemporalFilter _temporal;
            readonly Material _composite;
            readonly SSGIVertexPass _vertex;
            sealed class CompositeData
            {
                public Material material;
                public TextureHandle source, diffuse;
                public float intensity;
                public bool raw;
            }

            public PrototypePass(SSVGIFeature feature, Material trace, Material display, Material composite)
            {
                _feature = feature;
                _composite = composite;
                _vertex = new SSGIVertexPass(feature.gatherShader, display);
                var traceControls = new SSGITraceControls();
                _diffuse = new DiffuseGIFeature.DiffuseGIPass(trace, feature.diffuse, traceControls);
                _temporal = new SSGITemporalFilter(feature.temporalShader);
                renderPassEvent = RenderPassEvent.AfterRenderingSkybox;
                requiresIntermediateTexture = true;
            }

            public void Release()
            {
                _diffuse.Release();
                _temporal.Release();
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var cameraData = frameData.Get<UniversalCameraData>();
                var scene = frameData.Get<UniversalResourceData>();
                var camera = cameraData.camera;
                var manager = SSVGIManager.Find(camera);
                if (!manager || scene.isActiveTargetBackBuffer || !scene.activeColorTexture.IsValid() ||
                    !SSGIVertexPass.SupportsCamera(graph, scene, cameraData))
                    return;

                if (manager.display == SSVGIManager.DisplayMode.BaseOnly)
                {
                    manager.PauseVertexUpdates(camera);
                    _temporal.InvalidateCamera(camera);
                    return;
                }

                float dt = manager.BeginObservation(camera, out var cameraHistory, pointsOnly: true);
                bool screenTemporal = manager.display == SSVGIManager.DisplayMode.ScreenTemporal;
                bool raw = manager.display == SSVGIManager.DisplayMode.ScreenInput;
                bool screen = raw || screenTemporal || manager.display == SSVGIManager.DisplayMode.ScreenCurrent;
                bool known = manager.input == SSVGIManager.InputMode.KnownColors;
                if (screen && known)
                    return;
                bool diagnostics = known || manager.display >= SSVGIManager.DisplayMode.VertexDistribution || manager.display == SSVGIManager.DisplayMode.Samples ||
                    manager.display == SSVGIManager.DisplayMode.Age;

                if (cameraHistory.previousDisplay != manager.display || cameraHistory.frame == 1)
                    _temporal.InvalidateCamera(camera);
                cameraHistory.previousDisplay = manager.display;

                bool useDiffuse = diagnostics || manager.intensity > 0;
                bool showVertex = useDiffuse && !screen && SSGIVertexPass.HasReceiver(manager, camera);
                if (!showVertex)
                    cameraHistory.PauseVertexUpdates();
                uint interval = known ? 1u : (uint)Mathf.Clamp((int)manager.vertexUpdateRate, 1, 4);
                bool updateVertex = showVertex && cameraHistory.NeedsVertexUpdate(interval);

                // Trace only the opaque source, before the vertex contribution is drawn.
                var source = scene.activeColorTexture;
                if (screenTemporal)
                    _temporal.BeginFrame(frameData);
                int frameIndex = (int)cameraHistory.frame;
                TextureHandle diffuse = TextureHandle.nullHandle;
                if (known && updateVertex)
                {
                    diffuse = source;
                }
                else if (updateVertex || (screen && useDiffuse))
                {
                    int diffuseFrame = screen ? frameIndex : (int)(cameraHistory.vertexObservations + 1);
                    diffuse = _diffuse.RecordIntegrated(graph, frameData, source, diffuseFrame,
                        _feature.quality, out var key);
                    if (updateVertex && diffuse.IsValid())
                        cameraHistory.SetTraceKey(key);
                    if (screenTemporal && diffuse.IsValid())
                        diffuse = _temporal.Resolve(graph, frameData, diffuse, SSGITemporalFilter.Signal.DiffuseGI,
                            _feature.screenHistory, key);
                }

                if (screenTemporal)
                    _temporal.CompleteFrame(graph, frameData);

                if (updateVertex && diffuse.IsValid())
                    cameraHistory.EnsureBuffer(manager.ActiveVertexCount);

                if (showVertex && cameraHistory.vertices != null)
                {
                    var history = graph.ImportBuffer(cameraHistory.vertices);
                    if (updateVertex && diffuse.IsValid())
                    {
                        float observationStep = cameraHistory.RecordVertexObservation(interval, dt);
                        _vertex.RecordGather(graph, scene, cameraData, manager, cameraHistory, history, diffuse, observationStep, known);
                    }
                    float intensity = manager.display == SSVGIManager.DisplayMode.Samples ? -1 :
                        manager.display == SSVGIManager.DisplayMode.Age ? -2 : manager.intensity;
                    _vertex.RecordDisplay(graph, scene, manager, cameraHistory, history, intensity);
                }

                if (screen && diffuse.IsValid())
                    RecordScreenComposite(graph, scene, diffuse, manager.intensity, raw);
            }

            void RecordScreenComposite(RenderGraph graph, UniversalResourceData scene, TextureHandle diffuse, float intensity, bool raw)
            {
                TextureDesc desc = graph.GetTextureDesc(scene.activeColorTexture);
                desc.name = "SSVGI.Composite";
                desc.clearBuffer = false;
                var output = graph.CreateTexture(desc);
                using var builder = graph.AddRasterRenderPass<CompositeData>("SSVGI.Composite", out var data);
                data.material = _composite;
                data.source = scene.activeColorTexture;
                data.diffuse = diffuse;
                data.intensity = intensity;
                data.raw = raw;
                builder.UseTexture(data.source, AccessFlags.Read);
                builder.UseTexture(scene.cameraDepthTexture, AccessFlags.Read);
                builder.UseTexture(diffuse, AccessFlags.Read);
                builder.SetRenderAttachment(output, 0);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc((CompositeData pass, RasterGraphContext ctx) =>
                {
                    if (pass.raw)
                    {
                        Blitter.BlitTexture(ctx.cmd, pass.diffuse, new Vector4(1, 1, 0, 0), 0, false);
                        return;
                    }
                    pass.material.SetVector(CompositeParamsID, new Vector4(0, pass.intensity, 0, 0));
                    pass.material.SetVector(ModuleFlagsID, new Vector4(0, 1, 0, 0));
                    pass.material.SetFloat(DebugModeID, 0);
                    ctx.cmd.SetGlobalTexture(DiffuseTextureID, pass.diffuse);
                    Blitter.BlitTexture(ctx.cmd, pass.source, new Vector4(1, 1, 0, 0), pass.material, 0);
                });
                scene.cameraColor = output;
            }
        }
    }
}
