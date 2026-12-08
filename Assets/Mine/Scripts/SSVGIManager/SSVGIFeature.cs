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
        public SSGIQuality quality = SSGIQuality.Medium;
        [Range(0, 0.98f)] public float screenHistory = 0.85f;

        Material _trace, _display, _composite;
        PrototypePass _pass;

        public override void Create()
        {
            Dispose(true);
            if (!gatherShader || !surfaceShader || !diffuse.shader || !compositeShader || !temporalShader)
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
            if (_pass != null && camera.cameraType == CameraType.Game &&
                renderingData.cameraData.renderType == CameraRenderType.Base && SSVGIManager.Find(camera))
                renderer.EnqueuePass(_pass);
        }

        sealed class PrototypePass : ScriptableRenderPass
        {
            readonly SSVGIFeature _feature;
            readonly DiffuseGIFeature.DiffuseGIPass _diffuse;
            readonly SSGITemporalFilter _temporal;
            readonly Material _display, _composite;
            readonly int _gatherKernel, _displayPass;
            SSVGIManager.DisplayMode _previousMode;
            Camera _previousCamera;

            sealed class GatherData
            {
                public ComputeShader shader;
                public int kernel, count, frame, known;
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

            sealed class ScreenData
            {
                public Material material;
                public TextureHandle source, signal;
                public float intensity;
            }

            public PrototypePass(SSVGIFeature feature, Material trace, Material display, Material composite)
            {
                _feature = feature;
                _display = display;
                _composite = composite;
                _displayPass = display.FindPass("VertexGI");
                _gatherKernel = feature.gatherShader.FindKernel("Gather");
                _diffuse = new DiffuseGIFeature.DiffuseGIPass(trace, feature.diffuse, new SSGITraceControls());
                _temporal = new SSGITemporalFilter(feature.temporalShader);
                renderPassEvent = RenderPassEvent.AfterRenderingSkybox;
                requiresIntermediateTexture = true;
                ConfigureInput(ScriptableRenderPassInput.Color | ScriptableRenderPassInput.Depth |
                    ScriptableRenderPassInput.Normal | ScriptableRenderPassInput.Motion);
            }

            public void Release() => _temporal.Release();

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var cameraData = frameData.Get<UniversalCameraData>();
                var scene = frameData.Get<UniversalResourceData>();
                var camera = cameraData.camera;
                var manager = SSVGIManager.Find(camera);
                var target = cameraData.cameraTargetDescriptor;
                if (!manager || manager.display == SSVGIManager.DisplayMode.BaseOnly ||
                    target.dimension != TextureDimension.Tex2D || target.msaaSamples != 1 ||
                    camera.rect != new Rect(0, 0, 1, 1) || scene.isActiveTargetBackBuffer ||
                    !scene.activeColorTexture.IsValid() || !scene.activeDepthTexture.IsValid() ||
                    !scene.cameraDepthTexture.IsValid() || !scene.cameraNormalsTexture.IsValid())
                    return;

                var depth = graph.GetTextureDesc(scene.cameraDepthTexture);
                var normals = graph.GetTextureDesc(scene.cameraNormalsTexture);
                if (depth.width != target.width || depth.height != target.height ||
                    normals.width != target.width || normals.height != target.height)
                    return;

                float dt = manager.BeginObservation();
                bool temporal = manager.display == SSVGIManager.DisplayMode.ScreenTemporal;
                bool screen = temporal || manager.display == SSVGIManager.DisplayMode.ScreenCurrent;
                bool known = manager.input == SSVGIManager.InputMode.KnownColors;
                if (screen && known)
                    return;

                if (_previousCamera != camera || _previousMode != manager.display || manager.Frame == 1)
                    _temporal.InvalidateCamera(camera);
                _previousMode = manager.display;
                _previousCamera = camera;

                if (temporal)
                    _temporal.BeginFrame(frameData);
                TextureHandle signal = scene.activeColorTexture;
                if (!known)
                {
                    signal = _diffuse.RecordIntegrated(graph, frameData, scene.activeColorTexture, (int)manager.Frame,
                        _feature.quality, out var key);
                    if (temporal && signal.IsValid())
                        signal = _temporal.Resolve(graph, frameData, signal, SSGITemporalFilter.Signal.DiffuseGI,
                            _feature.screenHistory, key);
                }
                if (temporal)
                    _temporal.CompleteFrame(graph, frameData);
                if (!signal.IsValid())
                    return;

                if (screen)
                {
                    RecordScreen(graph, scene, signal, manager.intensity);
                    return;
                }

                if (manager.VertexCount == 0)
                    return;
                manager.RefreshReceivers();
                var history = graph.ImportBuffer(manager.History);
                RecordGather(graph, scene, cameraData, manager, history, signal, dt, known);
                RecordDisplay(graph, scene, manager, history);
            }

            void RecordGather(RenderGraph graph, UniversalResourceData scene, UniversalCameraData cameraData,
                SSVGIManager manager, BufferHandle history, TextureHandle signal, float dt, bool known)
            {
                using var builder = graph.AddComputePass<GatherData>("SSVGI.VertexReceive", out var data);
                var camera = cameraData.camera;
                var target = cameraData.cameraTargetDescriptor;
                Vector3 pos = camera.transform.position;
                Vector3 toEye = -camera.transform.forward;
                data.shader = _feature.gatherShader;
                data.kernel = _gatherKernel;
                data.count = manager.VertexCount;
                data.frame = (int)manager.Frame;
                data.known = known ? 1 : 0;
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
                data.timing = new Vector4(manager.SampleTime, dt, manager.timeConstant, manager.maxDepthError);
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
                    cmd.DispatchCompute(shader, k, (pass.count + 63) / 64, 1, 1);
                });
            }

            void RecordDisplay(RenderGraph graph, UniversalResourceData scene, SSVGIManager manager, BufferHandle history)
            {
                using var builder = graph.AddRasterRenderPass<DrawData>("SSVGI.DrawReceivers", out var data);
                var entries = manager.Entries;
                data.material = _display;
                data.pass = _displayPass;
                data.history = manager.History;
                data.meshes = new Mesh[entries.Count];
                data.transforms = new Matrix4x4[entries.Count];
                data.offsets = new int[entries.Count];
                int count = 0;
                foreach (var entry in entries)
                {
                    if (!entry.available)
                        continue;
                    data.meshes[count] = entry.mesh;
                    data.transforms[count] = entry.matrix;
                    data.offsets[count++] = entry.offset;
                }
                data.display = new Vector4(manager.SampleTime, manager.holdSeconds,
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

            void RecordScreen(RenderGraph graph, UniversalResourceData scene, TextureHandle signal, float intensity)
            {
                TextureDesc desc = graph.GetTextureDesc(scene.activeColorTexture);
                desc.name = "SSVGI.ScreenBaseline";
                var output = graph.CreateTexture(desc);
                using var builder = graph.AddRasterRenderPass<ScreenData>("SSVGI.ScreenBaseline", out var data);
                data.material = _composite;
                data.source = scene.activeColorTexture;
                data.signal = signal;
                data.intensity = intensity;
                builder.UseTexture(data.source, AccessFlags.Read);
                builder.UseTexture(data.signal, AccessFlags.Read);
                builder.UseTexture(scene.cameraDepthTexture, AccessFlags.Read);
                builder.SetRenderAttachment(output, 0);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc((ScreenData pass, RasterGraphContext ctx) =>
                {
                    pass.material.SetVector("_SSGIParams", new Vector4(0, pass.intensity, 0, 0));
                    pass.material.SetVector("_SSGIModuleFlags", new Vector4(0, 1, 0, 0));
                    pass.material.SetFloat("_SSGIDebugMode", 0);
                    ctx.cmd.SetGlobalTexture("_SSGIDiffuseTexture", pass.signal);
                    Blitter.BlitTexture(ctx.cmd, pass.source, new Vector4(1, 1, 0, 0), pass.material, 0);
                });
                scene.cameraColor = output;
            }
        }
    }
}
