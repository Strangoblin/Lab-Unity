using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Mine.SSVGI
{
    internal sealed class SSGIVertexPass
    {
        readonly ComputeShader _gatherShader;
        readonly Material _display;
        readonly int _gatherKernel, _displayPass;

        public SSGIVertexPass(ComputeShader gatherShader, Material display)
        {
            _gatherShader = gatherShader;
            _display = display;
            _gatherKernel = gatherShader.FindKernel("Gather");
            _displayPass = display.FindPass("VertexGI");
        }

        public static bool SupportsCamera(RenderGraph graph, UniversalResourceData resources, UniversalCameraData camera)
        {
            var target = camera.cameraTargetDescriptor;
            if (target.dimension != TextureDimension.Tex2D || target.msaaSamples != 1 ||
                camera.camera.rect != new Rect(0, 0, 1, 1) || !resources.activeDepthTexture.IsValid())
                return false;

            var depth = graph.GetTextureDesc(resources.cameraDepthTexture);
            var normals = graph.GetTextureDesc(resources.cameraNormalsTexture);
            return depth.width == target.width && depth.height == target.height &&
                normals.width == target.width && normals.height == target.height;
        }

        public bool HasReceivers(SSVGIManager manager, Camera camera)
        {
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
            public Mesh[] meshes;
            public Matrix4x4[] transforms;
            public int[] offsets;
            public Vector4 display;
            public Color receiverAlbedo;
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

        public void RecordDisplay(RenderGraph graph, UniversalResourceData scene, SSVGIManager manager,
            SSVGIManager.CameraHistory cameraHistory, BufferHandle history, float intensity, Color receiverAlbedo)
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
                manager.staleFadeSeconds, intensity);
            data.receiverAlbedo = receiverAlbedo;
            builder.UseBuffer(history, AccessFlags.Read);
            builder.SetRenderAttachment(scene.activeColorTexture, 0, AccessFlags.ReadWrite);
            builder.SetRenderAttachmentDepth(scene.activeDepthTexture, AccessFlags.Read);
            builder.SetRenderFunc((DrawData pass, RasterGraphContext ctx) =>
            {
                var properties = new MaterialPropertyBlock();
                properties.SetBuffer("_SSVGIHistory", pass.history);
                properties.SetVector("_SSVGIDisplay", pass.display);
                properties.SetVector("_SSVGIReceiverAlbedo", pass.receiverAlbedo);
                for (int i = 0; i < pass.meshes.Length && pass.meshes[i]; i++)
                {
                    properties.SetInt("_SSVGIVertexBase", pass.offsets[i]);
                    ctx.cmd.DrawMesh(pass.meshes[i], pass.transforms[i], pass.material, 0, pass.pass, properties);
                }
            });
        }
    }
}
