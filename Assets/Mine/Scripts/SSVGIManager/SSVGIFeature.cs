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
        public AOFeature.Settings ambientOcclusion = new();
        public SpecularGIFeature.Settings specular = new();
        [Header("Performance")]
        public SSGIQuality quality = SSGIQuality.Medium;
        public SSGIQuality aoQuality = SSGIQuality.Medium;
        public SSGIQuality specularQuality = SSGIQuality.Medium;
        [Header("Screen History")]
        [Range(0, 0.98f)] public float screenHistory = 0.85f;
        [Range(0, 0.98f)] public float aoHistory = 0.85f;
        [Range(0, 0.98f)] public float specularHistory = 0.5f;

        Material _trace, _display, _composite, _aoMaterial;
        PrototypePass _pass;

        public override void Create()
        {
            Dispose(true);
            if (!gatherShader || !surfaceShader || diffuse?.shader == null || !compositeShader || !temporalShader)
                return;
            _trace = CoreUtils.CreateEngineMaterial(diffuse.shader);
            _display = CoreUtils.CreateEngineMaterial(surfaceShader);
            _composite = CoreUtils.CreateEngineMaterial(compositeShader);
            if (ambientOcclusion?.shader != null)
                _aoMaterial = CoreUtils.CreateEngineMaterial(ambientOcclusion.shader);
            _pass = new PrototypePass(this, _trace, _display, _composite, _aoMaterial);
        }

        protected override void Dispose(bool disposing)
        {
            _pass?.Release();
            _pass = null;
            CoreUtils.Destroy(_trace);
            CoreUtils.Destroy(_display);
            CoreUtils.Destroy(_composite);
            CoreUtils.Destroy(_aoMaterial);
            _aoMaterial = null;
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var camera = renderingData.cameraData.camera;
            if (_pass != null && (camera.cameraType == CameraType.Game || camera.cameraType == CameraType.SceneView) &&
                renderingData.cameraData.renderType == CameraRenderType.Base && SSVGIManager.Find(camera))
                renderer.EnqueuePass(_pass);
        }

        sealed class PrototypePass : ScriptableRenderPass
        {
            static readonly int CompositeParamsID = Shader.PropertyToID("_SSGIParams");
            static readonly int ModuleFlagsID = Shader.PropertyToID("_SSGIModuleFlags");
            static readonly int DebugModeID = Shader.PropertyToID("_SSGIDebugMode");
            static readonly int RoughnessID = Shader.PropertyToID("_SSGIRoughness");
            static readonly int AOTextureID = Shader.PropertyToID("_SSGIAOTexture");
            static readonly int DiffuseTextureID = Shader.PropertyToID("_SSGIDiffuseTexture");
            static readonly int SpecularTextureID = Shader.PropertyToID("_SSGISpecularTexture");

            readonly SSVGIFeature _feature;
            readonly DiffuseGIFeature.DiffuseGIPass _diffuse;
            readonly AOFeature.AOPass _ao;
            readonly SpecularGIFeature.SpecularGIPass _specular;
            readonly SSGITemporalFilter _temporal;
            readonly Material _display, _composite;
            readonly int _gatherKernel, _displayPass;
            sealed class GatherData
            {
                public ComputeShader shader;
                public int kernel, count, frame, known, cullingMask;
                public BufferHandle anchors, history;
                public TextureHandle depth, normals, signal;
                public Matrix4x4 view, projection, inverse;
                public Vector4 camera, toEye, viewport, timing;
            }

            sealed class DrawData
            {
                public Material material;
                public int pass;
                public GraphicsBuffer history;
                public Mesh[] meshes;
                public Matrix4x4[] transforms;
                public int[] offsets;
                public Vector4 display;
            }

            sealed class CompositeData
            {
                public Material material;
                public TextureHandle source, ao, diffuse, specular;
                public Vector4 intensities, flags;
                public float roughness;
            }

            public PrototypePass(SSVGIFeature feature, Material trace, Material display, Material composite,
                Material aoMaterial)
            {
                _feature = feature;
                _display = display;
                _composite = composite;
                _displayPass = display.FindPass("VertexGI");
                _gatherKernel = feature.gatherShader.FindKernel("Gather");
                var traceControls = new SSGITraceControls();
                _diffuse = new DiffuseGIFeature.DiffuseGIPass(trace, feature.diffuse, traceControls);
                if (aoMaterial)
                    _ao = new AOFeature.AOPass(aoMaterial, feature.ambientOcclusion);
                if (feature.specular?.shader != null)
                    _specular = new SpecularGIFeature.SpecularGIPass(feature.specular.shader, feature.specular, traceControls);
                _temporal = new SSGITemporalFilter(feature.temporalShader);
                renderPassEvent = RenderPassEvent.AfterRenderingSkybox;
                requiresIntermediateTexture = true;
                ConfigureInput(ScriptableRenderPassInput.Color | ScriptableRenderPassInput.Depth |
                    ScriptableRenderPassInput.Normal | ScriptableRenderPassInput.Motion);
            }

            public void Release()
            {
                _diffuse.Release();
                _ao?.Release();
                _specular?.Release();
                _temporal.Release();
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var cameraData = frameData.Get<UniversalCameraData>();
                var scene = frameData.Get<UniversalResourceData>();
                var camera = cameraData.camera;
                var manager = SSVGIManager.Find(camera);
                var target = cameraData.cameraTargetDescriptor;
                if (!manager || target.dimension != TextureDimension.Tex2D || target.msaaSamples != 1 ||
                    camera.rect != new Rect(0, 0, 1, 1) || scene.isActiveTargetBackBuffer ||
                    !scene.activeColorTexture.IsValid() || !scene.activeDepthTexture.IsValid() ||
                    !scene.cameraDepthTexture.IsValid() || !scene.cameraNormalsTexture.IsValid())
                    return;

                var depth = graph.GetTextureDesc(scene.cameraDepthTexture);
                var normals = graph.GetTextureDesc(scene.cameraNormalsTexture);
                if (depth.width != target.width || depth.height != target.height ||
                    normals.width != target.width || normals.height != target.height)
                    return;

                if (manager.display == SSVGIManager.DisplayMode.BaseOnly)
                {
                    manager.PauseVertexUpdates(camera);
                    _temporal.InvalidateCamera(camera);
                    return;
                }

                float dt = manager.BeginObservation(camera, out var cameraHistory);
                bool screenTemporal = manager.display == SSVGIManager.DisplayMode.ScreenTemporal;
                bool screen = screenTemporal || manager.display == SSVGIManager.DisplayMode.ScreenCurrent;
                bool known = manager.input == SSVGIManager.InputMode.KnownColors;
                if (screen && known)
                    return;
                bool diagnostics = known || manager.display == SSVGIManager.DisplayMode.Samples ||
                    manager.display == SSVGIManager.DisplayMode.Age;
                bool useAO = !diagnostics && manager.aoIntensity > 0 && _ao != null;
                bool useSpecular = !diagnostics && manager.specularIntensity > 0 && _specular != null;
                bool useTemporal = screenTemporal || useAO || useSpecular;

                if (cameraHistory.previousDisplay != manager.display || cameraHistory.frame == 1)
                    _temporal.InvalidateCamera(camera);
                cameraHistory.previousDisplay = manager.display;

                bool useDiffuse = diagnostics || manager.intensity > 0;
                bool showVertex = useDiffuse && !screen && manager.VertexCount > 0;
                if (showVertex)
                    manager.RefreshReceivers();
                else
                    cameraHistory.PauseVertexUpdates();
                uint interval = known ? 1u : (uint)Mathf.Clamp((int)manager.vertexUpdateRate, 1, 4);
                bool updateVertex = showVertex && cameraHistory.NeedsVertexUpdate(interval, manager.ReceiverRevision);

                // All traces read the opaque source before any receiver writes its history to camera color.
                var source = scene.activeColorTexture;
                if (useTemporal)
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
                    if (screenTemporal && diffuse.IsValid())
                        diffuse = _temporal.Resolve(graph, frameData, diffuse, SSGITemporalFilter.Signal.DiffuseGI,
                            _feature.screenHistory, key);
                }

                TextureHandle ao = TextureHandle.nullHandle;
                if (useAO)
                {
                    ao = _ao.RecordIntegrated(graph, frameData, source, frameIndex, _feature.aoQuality);
                    if (ao.IsValid())
                        ao = _temporal.Resolve(graph, frameData, ao, SSGITemporalFilter.Signal.AO,
                            _feature.aoHistory, _ao.HistoryKey(_feature.aoQuality, 0f));
                }

                TextureHandle specular = TextureHandle.nullHandle;
                if (useSpecular)
                {
                    specular = _specular.RecordIntegrated(graph, frameData, source, frameIndex,
                        _feature.specularQuality, _feature.specular.roughness, out var key);
                    if (specular.IsValid())
                        specular = _temporal.Resolve(graph, frameData, specular, SSGITemporalFilter.Signal.SpecularGI,
                            _feature.specularHistory, key);
                }

                if (useTemporal)
                    _temporal.CompleteFrame(graph, frameData);

                if (updateVertex && diffuse.IsValid())
                    cameraHistory.EnsureBuffer(manager.VertexCount);

                if (showVertex && cameraHistory.vertices != null)
                {
                    var history = graph.ImportBuffer(cameraHistory.vertices);
                    if (updateVertex && diffuse.IsValid())
                    {
                        float observationStep = cameraHistory.RecordVertexObservation(interval, manager.ReceiverRevision, dt);
                        RecordGather(graph, scene, cameraData, manager, cameraHistory, history, diffuse, observationStep, known);
                    }
                    if (cameraHistory.observedReceiverRevision == manager.ReceiverRevision)
                        RecordDisplay(graph, scene, manager, cameraHistory, history);
                }

                var screenDiffuse = screen ? diffuse : TextureHandle.nullHandle;
                if (screenDiffuse.IsValid() || ao.IsValid() || specular.IsValid())
                    RecordComposite(graph, scene, manager, screenDiffuse, ao, specular);
            }

            void RecordGather(RenderGraph graph, UniversalResourceData scene, UniversalCameraData cameraData,
                SSVGIManager manager, SSVGIManager.CameraHistory cameraHistory, BufferHandle history,
                TextureHandle signal, float dt, bool known)
            {
                using var builder = graph.AddComputePass<GatherData>("SSVGI.VertexReceive", out var data);
                var camera = cameraData.camera;
                var target = cameraData.cameraTargetDescriptor;
                Vector3 pos = camera.transform.position;
                Vector3 toEye = -camera.transform.forward;
                data.shader = _feature.gatherShader;
                data.kernel = _gatherKernel;
                data.count = manager.VertexCount;
                data.frame = (int)cameraHistory.frame;
                data.known = known ? 1 : 0;
                data.cullingMask = camera.cullingMask;
                data.anchors = graph.ImportBuffer(manager.Anchors);
                data.history = history;
                data.depth = scene.cameraDepthTexture;
                data.normals = scene.cameraNormalsTexture;
                data.signal = signal;
                data.view = cameraData.GetViewMatrix();
                // The prototype always records against an intermediate render texture.
                data.projection = GL.GetGPUProjectionMatrix(cameraData.GetProjectionMatrix(), true) * data.view;
                data.inverse = data.projection.inverse;
                data.camera = new Vector4(pos.x, pos.y, pos.z, camera.orthographic ? 1 : 0);
                data.toEye = new Vector4(toEye.x, toEye.y, toEye.z, 0);
                data.viewport = new Vector4(target.width, target.height, camera.nearClipPlane, camera.farClipPlane);
                data.timing = new Vector4(cameraHistory.sampleTime, dt, manager.timeConstant, manager.maxDepthError);
                builder.UseBuffer(data.anchors, AccessFlags.Read);
                builder.UseBuffer(data.history, AccessFlags.ReadWrite);
                builder.UseTexture(data.depth, AccessFlags.Read);
                builder.UseTexture(data.normals, AccessFlags.Read);
                builder.UseTexture(signal, AccessFlags.Read);
                builder.SetRenderFunc((GatherData pass, ComputeGraphContext ctx) =>
                {
                    var cmd = ctx.cmd;
                    var shader = pass.shader;
                    int k = pass.kernel;
                    cmd.SetComputeBufferParam(shader, k, "_SSVGIAnchors", pass.anchors);
                    cmd.SetComputeBufferParam(shader, k, "_SSVGIHistory", pass.history);
                    cmd.SetComputeTextureParam(shader, k, "_SSVGIDepth", pass.depth);
                    cmd.SetComputeTextureParam(shader, k, "_SSVGINormals", pass.normals);
                    cmd.SetComputeTextureParam(shader, k, "_SSVGISignal", pass.signal);
                    cmd.SetComputeMatrixParam(shader, "_SSVGIView", pass.view);
                    cmd.SetComputeMatrixParam(shader, "_SSVGIViewProjection", pass.projection);
                    cmd.SetComputeMatrixParam(shader, "_SSVGIInverseViewProjection", pass.inverse);
                    cmd.SetComputeVectorParam(shader, "_SSVGICameraPosition", pass.camera);
                    cmd.SetComputeVectorParam(shader, "_SSVGICameraToEye", pass.toEye);
                    cmd.SetComputeVectorParam(shader, "_SSVGIViewport", pass.viewport);
                    cmd.SetComputeVectorParam(shader, "_SSVGITiming", pass.timing);
                    cmd.SetComputeIntParam(shader, "_SSVGIFrame", pass.frame);
                    cmd.SetComputeIntParam(shader, "_SSVGIVertexCount", pass.count);
                    cmd.SetComputeIntParam(shader, "_SSVGIKnownColors", pass.known);
                    cmd.SetComputeIntParam(shader, "_SSVGICullingMask", pass.cullingMask);
                    cmd.DispatchCompute(shader, k, (pass.count + 63) / 64, 1, 1);
                });
            }

            void RecordDisplay(RenderGraph graph, UniversalResourceData scene, SSVGIManager manager,
                SSVGIManager.CameraHistory cameraHistory, BufferHandle history)
            {
                using var builder = graph.AddRasterRenderPass<DrawData>("SSVGI.DrawReceivers", out var data);
                var entries = manager.Entries;
                data.material = _display;
                data.pass = _displayPass;
                data.history = cameraHistory.vertices;
                data.meshes = new Mesh[entries.Count];
                data.transforms = new Matrix4x4[entries.Count];
                data.offsets = new int[entries.Count];
                int count = 0;
                foreach (var entry in entries)
                {
                    if (!entry.available || (cameraHistory.camera.cullingMask & (1 << entry.layer)) == 0)
                        continue;
                    data.meshes[count] = entry.mesh;
                    data.transforms[count] = entry.matrix;
                    data.offsets[count++] = entry.offset;
                }
                data.display = new Vector4(cameraHistory.sampleTime, manager.holdSeconds,
                    manager.staleFadeSeconds, manager.display == SSVGIManager.DisplayMode.Samples ? -1 :
                    manager.display == SSVGIManager.DisplayMode.Age ? -2 : manager.intensity);
                builder.UseBuffer(history, AccessFlags.Read);
                builder.SetRenderAttachment(scene.activeColorTexture, 0, AccessFlags.ReadWrite);
                builder.SetRenderAttachmentDepth(scene.activeDepthTexture, AccessFlags.Read);
                builder.SetRenderFunc((DrawData pass, RasterGraphContext ctx) =>
                {
                    var properties = new MaterialPropertyBlock();
                    properties.SetBuffer("_SSVGIHistory", pass.history);
                    properties.SetVector("_SSVGIDisplay", pass.display);
                    for (int i = 0; i < pass.meshes.Length && pass.meshes[i]; i++)
                    {
                        properties.SetInt("_SSVGIVertexBase", pass.offsets[i]);
                        ctx.cmd.DrawMesh(pass.meshes[i], pass.transforms[i], pass.material, 0, pass.pass, properties);
                    }
                });
            }

            void RecordComposite(RenderGraph graph, UniversalResourceData scene, SSVGIManager manager,
                TextureHandle diffuse, TextureHandle ao, TextureHandle specular)
            {
                TextureDesc desc = graph.GetTextureDesc(scene.activeColorTexture);
                desc.name = "SSVGI.Composite";
                desc.clearBuffer = false;
                var output = graph.CreateTexture(desc);
                using var builder = graph.AddRasterRenderPass<CompositeData>("SSVGI.Composite", out var data);
                data.material = _composite;
                data.source = scene.activeColorTexture;
                data.ao = ao;
                data.diffuse = diffuse;
                data.specular = specular;
                data.intensities = new Vector4(manager.aoIntensity, manager.intensity, manager.specularIntensity, 0);
                data.flags = new Vector4(ao.IsValid() ? 1 : 0, diffuse.IsValid() ? 1 : 0, specular.IsValid() ? 1 : 0, 0);
                data.roughness = specular.IsValid() ? _feature.specular.roughness : 0;
                builder.UseTexture(data.source, AccessFlags.Read);
                builder.UseTexture(scene.cameraDepthTexture, AccessFlags.Read);
                if (ao.IsValid())
                    builder.UseTexture(ao, AccessFlags.Read);
                if (diffuse.IsValid())
                    builder.UseTexture(diffuse, AccessFlags.Read);
                if (specular.IsValid())
                {
                    builder.UseTexture(specular, AccessFlags.Read);
                    builder.UseTexture(scene.cameraNormalsTexture, AccessFlags.Read);
                }
                builder.SetRenderAttachment(output, 0);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc((CompositeData pass, RasterGraphContext ctx) =>
                {
                    pass.material.SetVector(CompositeParamsID, pass.intensities);
                    pass.material.SetVector(ModuleFlagsID, pass.flags);
                    pass.material.SetFloat(DebugModeID, 0);
                    pass.material.SetFloat(RoughnessID, pass.roughness);
                    if (pass.ao.IsValid())
                        ctx.cmd.SetGlobalTexture(AOTextureID, pass.ao);
                    if (pass.diffuse.IsValid())
                        ctx.cmd.SetGlobalTexture(DiffuseTextureID, pass.diffuse);
                    if (pass.specular.IsValid())
                        ctx.cmd.SetGlobalTexture(SpecularTextureID, pass.specular);
                    Blitter.BlitTexture(ctx.cmd, pass.source, new Vector4(1, 1, 0, 0), pass.material, 0);
                });
                scene.cameraColor = output;
            }
        }
    }
}
