using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using System.Collections.Generic;

namespace Mine.SSVGI
{
    internal sealed partial class SSGIVertexPass
    {
        sealed class OwnersData
        {
            public Material material;
            public int pass;
            public readonly List<StaticReceiverRegistry.Entry> entries = new();
        }

        sealed class StaticData
        {
            public ComputeShader shader;
            public BufferHandle before, after, winners;
            public TextureHandle owners, depth, normals, signal;
            public Matrix4x4 projection, inverse;
            public Vector4 grid, region, viewport, timing;
            public int phase, frame, known;
        }

        sealed class ResolveData
        {
            public Material material;
            public int pass;
            public GraphicsBuffer probes;
            public TextureHandle owners, depth, normals;
            public Matrix4x4 inverse;
            public Vector4 grid, region, viewport, display;
            public bool markers, hybrid;
        }

        TextureHandle RecordOwners(RenderGraph graph, UniversalResourceData scene,
            StaticReceiverRegistry registry, Camera camera, out Bounds bounds)
        {
            var desc = graph.GetTextureDesc(scene.activeColorTexture);
            desc.name = "StaticVGI.Owners";
            desc.colorFormat = GraphicsFormat.R32_UInt;
            desc.depthBufferBits = DepthBits.None;
            desc.clearBuffer = true;
            desc.clearColor = Color.clear;
            var owners = graph.CreateTexture(desc);
            using var builder = graph.AddRasterRenderPass<OwnersData>("StaticVGI.Visibility", out var data);
            data.material = _display;
            data.pass = _display.FindPass("StaticOwner");
            data.entries.Clear();
            registry.Visible(camera, data.entries);
            bounds = data.entries[0].renderer.bounds;
            foreach (var entry in data.entries)
                bounds.Encapsulate(entry.renderer.bounds);
            builder.SetRenderAttachment(owners, 0, AccessFlags.Write);
            builder.SetRenderAttachmentDepth(scene.activeDepthTexture, AccessFlags.Read);
            builder.SetRenderFunc((OwnersData pass, RasterGraphContext ctx) =>
            {
                var block = new MaterialPropertyBlock();
                foreach (var entry in pass.entries)
                {
                    block.SetInteger("_StaticOwner", entry.id);
                    for (int i = 0; i < entry.mesh.subMeshCount; i++)
                        ctx.cmd.DrawMesh(entry.mesh, entry.matrix, pass.material, i, pass.pass, block);
                }
            });
            return owners;
        }

        public TextureHandle RecordStatic(RenderGraph graph, UniversalResourceData scene, UniversalCameraData camera,
            SSVGIManager manager, SSVGIManager.CameraHistory history, TextureHandle signal, uint interval,
            float dt, bool known, bool integrated, bool hybrid = false)
        {
            bool update = signal.IsValid() && history.NeedsVertexUpdate(interval, manager.ReceiverRevision);
            float step = update ? history.RecordVertexObservation(interval, manager.ReceiverRevision, dt) : 0;
            var cache = history.staticCache ??= new StaticProbeCache();
            var target = camera.cameraTargetDescriptor;
            var owners = RecordOwners(graph, scene, manager.StaticRegistry, camera.camera, out var bounds);
            var projection = GL.GetGPUProjectionMatrix(camera.GetProjectionMatrix(), true) * camera.GetViewMatrix();
            cache.Prepare(target.width, target.height, manager, update, bounds, projection);
            var inverse = projection.inverse;
            var viewport = new Vector4(target.width, target.height, 1f / target.width, 1f / target.height);
            var current = graph.ImportBuffer(cache.Current);
            using (var builder = graph.AddComputePass<StaticData>("StaticVGI.ReprojectAndGather", out var data))
            {
                data.shader = _gatherShader;
                data.before = graph.ImportBuffer(cache.Previous);
                data.after = current;
                data.winners = builder.CreateTransientBuffer(new BufferDesc(cache.Current.count, sizeof(uint))
                    { name = "StaticVGI.Winners" });
                data.owners = owners;
                data.depth = scene.cameraDepthTexture;
                data.normals = scene.cameraNormalsTexture;
                data.signal = update ? signal : data.normals;
                data.projection = projection;
                data.inverse = inverse;
                data.viewport = viewport;
                data.grid = cache.Grid;
                data.region = cache.Region;
                data.phase = update ? cache.Phase : -1;
                data.frame = (int)history.frame;
                data.known = known ? 1 : 0;
                data.timing = new Vector4(history.sampleTime, step, manager.timeConstant, manager.maxDepthError);
                builder.UseBuffer(data.before, AccessFlags.Read);
                builder.UseBuffer(current, AccessFlags.Write);
                builder.UseTexture(owners, AccessFlags.Read);
                builder.UseTexture(data.depth, AccessFlags.Read);
                builder.UseTexture(data.normals, AccessFlags.Read);
                if (update)
                    builder.UseTexture(signal, AccessFlags.Read);
                builder.SetRenderFunc((StaticData pass, ComputeGraphContext ctx) =>
                {
                    var cmd = ctx.cmd;
                    var shader = pass.shader;
                    int clear = shader.FindKernel("StaticClear");
                    int reproject = shader.FindKernel("StaticReproject");
                    int gather = shader.FindKernel("StaticGather");
                    int groups = ((int)(pass.grid.x * pass.grid.y) + 63) / 64;
                    cmd.SetComputeVectorParam(shader, "_StaticGrid", pass.grid);
                    cmd.SetComputeVectorParam(shader, "_StaticRegion", pass.region);
                    cmd.SetComputeVectorParam(shader, "_StaticViewport", pass.viewport);
                    cmd.SetComputeMatrixParam(shader, "_SSVGIViewProjection", pass.projection);
                    cmd.SetComputeMatrixParam(shader, "_SSVGIInverseViewProjection", pass.inverse);
                    cmd.SetComputeVectorParam(shader, "_SSVGITiming", pass.timing);
                    cmd.SetComputeIntParam(shader, "_StaticPhase", pass.phase);
                    cmd.SetComputeIntParam(shader, "_SSVGIFrame", pass.frame);
                    cmd.SetComputeIntParam(shader, "_SSVGIKnownColors", pass.known);
                    cmd.SetComputeBufferParam(shader, clear, "_StaticWinners", pass.winners);
                    cmd.DispatchCompute(shader, clear, groups, 1, 1);
                    if (pass.region.z > 0)
                    {
                        Bind(reproject);
                        cmd.DispatchCompute(shader, reproject, ((int)pass.region.z + 63) / 64, 1, 1);
                    }
                    Bind(gather);
                    cmd.SetComputeBufferParam(shader, gather, "_StaticAfter", pass.after);
                    cmd.SetComputeTextureParam(shader, gather, "_SSVGISignal", pass.signal);
                    cmd.DispatchCompute(shader, gather, groups, 1, 1);

                    void Bind(int kernel)
                    {
                        cmd.SetComputeBufferParam(shader, kernel, "_StaticBefore", pass.before);
                        cmd.SetComputeBufferParam(shader, kernel, "_StaticWinners", pass.winners);
                        cmd.SetComputeTextureParam(shader, kernel, "_StaticOwners", pass.owners);
                        cmd.SetComputeTextureParam(shader, kernel, "_SSVGIDepth", pass.depth);
                        cmd.SetComputeTextureParam(shader, kernel, "_SSVGINormals", pass.normals);
                    }
                });
            }

            var output = scene.activeColorTexture;
            if (integrated)
            {
                var desc = graph.GetTextureDesc(output);
                desc.name = "DiffuseGI.StaticVGI";
                desc.colorFormat = GraphicsFormat.R16G16B16A16_SFloat;
                desc.depthBufferBits = DepthBits.None;
                output = graph.CreateTexture(desc);
            }
            using (var builder = graph.AddRasterRenderPass<ResolveData>("StaticVGI.Resolve", out var data))
            {
                data.material = _display;
                data.pass = _display.FindPass("StaticResolve");
                data.probes = cache.Current;
                data.owners = owners;
                data.depth = scene.cameraDepthTexture;
                data.normals = scene.cameraNormalsTexture;
                data.inverse = inverse;
                data.viewport = viewport;
                data.grid = cache.Grid;
                data.region = cache.Region;
                data.markers = !integrated && manager.showStaticProbes;
                data.hybrid = hybrid;
                float intensity = integrated ? 1 : manager.display == SSVGIManager.DisplayMode.Samples ? -1 :
                    manager.display == SSVGIManager.DisplayMode.Age ? -2 : manager.intensity;
                data.display = new Vector4(history.sampleTime, manager.holdSeconds, manager.staleFadeSeconds, intensity);
                builder.UseBuffer(current, AccessFlags.Read);
                builder.UseTexture(owners, AccessFlags.Read);
                builder.UseTexture(data.depth, AccessFlags.Read);
                builder.UseTexture(data.normals, AccessFlags.Read);
                builder.SetRenderAttachment(output, 0, integrated ? AccessFlags.Write : AccessFlags.ReadWrite);
                builder.SetRenderFunc((ResolveData pass, RasterGraphContext ctx) =>
                {
                    var block = new MaterialPropertyBlock();
                    block.SetBuffer("_StaticPoints", pass.probes);
                    block.SetVector("_StaticGrid", pass.grid);
                    block.SetVector("_StaticRegion", pass.region);
                    block.SetVector("_StaticViewport", pass.viewport);
                    block.SetVector("_SSVGIDisplay", pass.display);
                    block.SetMatrix("_SSVGIInverseViewProjection", pass.inverse);
                    block.SetInteger("_StaticMarkers", pass.markers ? 1 : 0);
                    block.SetInteger("_StaticHybrid", pass.hybrid ? 1 : 0);
                    block.SetTexture("_StaticOwners", (Texture)pass.owners);
                    block.SetTexture("_SSVGIDepth", (Texture)pass.depth);
                    block.SetTexture("_SSVGINormals", (Texture)pass.normals);
                    ctx.cmd.DrawProcedural(Matrix4x4.identity, pass.material, pass.pass,
                        MeshTopology.Triangles, 3, 1, block);
                });
            }
            return output;
        }
    }
}
