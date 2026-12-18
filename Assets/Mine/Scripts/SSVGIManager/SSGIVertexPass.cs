using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Mine.SSVGI
{
    internal sealed partial class SSGIVertexPass
    {
        readonly ComputeShader _gatherShader;
        readonly Material _display;
        readonly int _gatherKernel, _displayPass, _diffusePass;
        readonly int _probePass, _probeDiffusePass;

        public SSGIVertexPass(ComputeShader gatherShader, Material display)
        {
            _gatherShader = gatherShader;
            _display = display;
            _gatherKernel = gatherShader.FindKernel("Gather");
            _displayPass = display.FindPass("VertexGI");
            _diffusePass = display.FindPass("VertexDiffuse");
            _probePass = display.FindPass("ProbeGI");
            _probeDiffusePass = display.FindPass("ProbeDiffuse");
        }

        public bool SupportsDiffuse => _diffusePass >= 0;

        public static bool SupportsTarget(Camera camera, RenderTextureDescriptor target) =>
            target.dimension == TextureDimension.Tex2D && target.msaaSamples == 1 &&
            camera.rect == new Rect(0, 0, 1, 1) && !target.useDynamicScale;

        public static bool SupportsCamera(RenderGraph graph, UniversalResourceData resources, UniversalCameraData camera)
        {
            var target = camera.cameraTargetDescriptor;
            if (!SupportsTarget(camera.camera, target) ||
                !resources.activeDepthTexture.IsValid() || !resources.cameraDepthTexture.IsValid() ||
                !resources.cameraNormalsTexture.IsValid())
                return false;

            var depth = graph.GetTextureDesc(resources.cameraDepthTexture);
            var normals = graph.GetTextureDesc(resources.cameraNormalsTexture);
            var activeDepth = graph.GetTextureDesc(resources.activeDepthTexture);
            return MatchesCamera(depth, target) && MatchesCamera(normals, target) && MatchesCamera(activeDepth, target);
        }

        static bool MatchesCamera(TextureDesc desc, RenderTextureDescriptor target) =>
            desc.sizeMode == TextureSizeMode.Explicit && desc.width == target.width && desc.height == target.height &&
            desc.dimension == TextureDimension.Tex2D && !desc.useDynamicScale && !desc.useDynamicScaleExplicit &&
            desc.msaaSamples == MSAASamples.None;

        public static bool HasReceivers(SSVGIManager manager, Camera camera)
        {
            if (manager.StaticRegistry != null)
                return manager.StaticRegistry.Visible(camera);
            if (manager.VertexCount == 0)
                return false;
            foreach (var entry in manager.Entries)
                if (entry.available && (camera.cullingMask & (1 << entry.layer)) != 0)
                    return true;
            return false;
        }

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
            public GraphicsBuffer anchors, grid;
            public Vector4 probeParams;
            public int cullingMask;
            public Mesh[] meshes;
            public Matrix4x4[] transforms;
            public int[] offsets;
            public Vector4 display;
        }

        public void RecordGather(RenderGraph graph, UniversalResourceData scene, UniversalCameraData cameraData,
            SSVGIManager manager, SSVGIManager.CameraHistory cameraHistory, BufferHandle history,
            TextureHandle signal, float dt, bool known)
        {
            using var builder = graph.AddComputePass<GatherData>("SSVGI.VertexReceive", out var data);
            var camera = cameraData.camera;
            var target = cameraData.cameraTargetDescriptor;
            Vector3 pos = camera.transform.position;
            Vector3 toEye = -camera.transform.forward;
            data.shader = _gatherShader;
            data.kernel = _gatherKernel;
            data.count = manager.ProbeGeometry?.Set.Count(cameraHistory.probeLevel) ?? manager.VertexCount;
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

        public TextureHandle RecordDiffuse(RenderGraph graph, UniversalResourceData scene, SSVGIManager manager,
            SSVGIManager.CameraHistory cameraHistory, BufferHandle history)
        {
            if (manager.ProbeGeometry != null && _probeDiffusePass < 0)
                return TextureHandle.nullHandle;
            var desc = graph.GetTextureDesc(scene.activeColorTexture);
            desc.name = "DiffuseGI.Vertex";
            desc.colorFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat;
            desc.depthBufferBits = DepthBits.None;
            desc.clearBuffer = true;
            desc.clearColor = Color.clear;
            var target = graph.CreateTexture(desc);
            RecordDisplay(graph, scene, manager, cameraHistory, history, 1f, target);
            return target;
        }

        public void RecordDisplay(RenderGraph graph, UniversalResourceData scene, SSVGIManager manager,
            SSVGIManager.CameraHistory cameraHistory, BufferHandle history, float intensity,
            TextureHandle target = default)
        {
            bool diffuse = target.IsValid();
            var probes = manager.ProbeGeometry;
            int passIndex = probes == null ? (diffuse ? _diffusePass : _displayPass)
                : (diffuse ? _probeDiffusePass : _probePass);
            if (passIndex < 0)
                return;
            using var builder = graph.AddRasterRenderPass<DrawData>(
                probes != null ? "DiffuseGI.ProbeResolve" :
                    diffuse ? "DiffuseGI.VertexResolve" : "SSVGI.DrawReceivers", out var data);
            var entries = manager.Entries;
            data.material = _display;
            data.pass = passIndex;
            data.grid = null;
            if (probes != null)
            {
                data.grid = probes.Grid(cameraHistory.probeLevel, out data.probeParams);
                data.anchors = manager.Anchors;
                data.cullingMask = cameraHistory.camera.cullingMask;
                builder.UseBuffer(graph.ImportBuffer(data.grid), AccessFlags.Read);
                builder.UseBuffer(graph.ImportBuffer(data.anchors), AccessFlags.Read);
            }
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
                manager.staleFadeSeconds, intensity);
            builder.UseBuffer(history, AccessFlags.Read);
            builder.SetRenderAttachment(diffuse ? target : scene.activeColorTexture, 0,
                diffuse ? AccessFlags.Write : AccessFlags.ReadWrite);
            builder.SetRenderAttachmentDepth(scene.activeDepthTexture, AccessFlags.Read);
            builder.SetRenderFunc((DrawData pass, RasterGraphContext ctx) =>
            {
                var properties = new MaterialPropertyBlock();
                properties.SetBuffer("_SSVGIHistory", pass.history);
                properties.SetVector("_SSVGIDisplay", pass.display);
                if (pass.grid != null)
                {
                    properties.SetBuffer("_SSVGIProbeGrid", pass.grid);
                    properties.SetBuffer("_SSVGIAnchors", pass.anchors);
                    properties.SetVector("_SSVGIProbeParams", pass.probeParams);
                    properties.SetInteger("_SSVGIProbeMask", pass.cullingMask);
                }
                for (int i = 0; i < pass.meshes.Length && pass.meshes[i]; i++)
                {
                    properties.SetInt("_SSVGIVertexBase", pass.offsets[i]);
                    ctx.cmd.DrawMesh(pass.meshes[i], pass.transforms[i], pass.material, 0, pass.pass, properties);
                }
            });
        }
    }
}
