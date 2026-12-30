using System.Collections.Generic;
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
        readonly int _gatherKernel, _staticKernel, _diffusePass, _dimPass, _dotPass, _pointPass, _pointDiffusePass;

        public SSGIVertexPass(ComputeShader gatherShader, Material display)
        {
            _gatherShader = gatherShader;
            _display = display;
            _display.enableInstancing = SystemInfo.supportsInstancing;
            _gatherKernel = gatherShader.FindKernel("Gather");
            _staticKernel = gatherShader.HasKernel("GatherStatic") ? gatherShader.FindKernel("GatherStatic") : -1;
            _dimPass = display.FindPass("DimScene");
            _dotPass = display.FindPass("VertexDistribution");
            _diffusePass = display.FindPass("VertexDiffuse");
            _pointPass = display.FindPass("PointGI");
            _pointDiffusePass = display.FindPass("PointDiffuse");
        }

        public bool SupportsDiffuse(SSVGIManager manager) =>
            manager.UsesPointLayouts ? _pointDiffusePass >= 0 : _diffusePass >= 0;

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

        public static bool HasReceiver(SSVGIManager manager, Camera camera)
        {
            var batches = manager.Geometry.Batches;
            for (int i = 0; i < batches.Count; i++)
                if (batches[i].Visible(camera.cullingMask))
                    return true;
            return false;
        }

        sealed class GatherData
        {
            public ComputeShader shader;
            public int kernel, mask, known;
            public StaticGICache.Frame capture;
            public VGIReceiverGeometry geometry;
            public int[] activeCounts;
            public BufferHandle vertices, transforms, history;
            public TextureHandle depth, normals, signal;
            public Matrix4x4 view, projection, inverse;
            public Vector4 camera, toEye, viewport, timing;
        }

        struct ReceiverDraw
        {
            public VGIReceiverGeometry.Batch batch;
            public GraphicsBuffer query;
            public BufferHandle cached;
            public bool dynamicReceiver;
            public int active, solid;
            public float radius, blend;

            public ReceiverDraw(VGIReceiverGeometry.Batch batch)
            {
                this.batch = batch;
                cached = default;
                dynamicReceiver = batch.layout && !batch.filter.gameObject.isStatic;
                query = batch.query;
                active = solid = batch.stride;
                radius = batch.radius;
                blend = 1f;
            }
        }

        sealed class DrawData
        {
            public Material material;
            public int pass, dimPass;
            public int diagnostic;
            public bool points;
            public float radius;
            public GraphicsBuffer history;
            public VGIReceiverGeometry geometry;
            public GraphicsBuffer phases;
            public StaticGICache.Frame cache;
            public List<ReceiverDraw> draws;
            public Vector4 display;
        }

        public void RecordGather(RenderGraph graph, UniversalResourceData scene, UniversalCameraData cameraData,
            SSVGIManager manager, SSVGIManager.CameraHistory cameraHistory, BufferHandle history,
            TextureHandle signal, float dt, bool known, StaticGICache.Frame cache)
        {
            using var builder = graph.AddComputePass<GatherData>("DiffuseGI.VertexGather", out var data);
            var camera = cameraData.camera;
            var target = cameraData.cameraTargetDescriptor;
            Vector3 pos = camera.transform.position;
            Vector3 toEye = -camera.transform.forward;
            data.shader = _gatherShader;
            data.capture = cache != null && cache.capture && _staticKernel >= 0 ? cache : null;
            data.kernel = data.capture != null ? _staticKernel : _gatherKernel;
            if (data.capture != null)
            {
                builder.UseBuffer(cache.empty, AccessFlags.ReadWrite);
                foreach (var buffer in cache.buffers)
                    if (buffer.IsValid()) builder.UseBuffer(buffer, AccessFlags.ReadWrite);
            }
            data.geometry = manager.Geometry;
            data.mask = camera.cullingMask;
            data.transforms = graph.ImportBuffer(manager.Geometry.Transforms);
            data.known = known ? 1 : 0;
            data.vertices = graph.ImportBuffer(manager.Geometry.Vertices);
            data.history = history;
            data.depth = scene.cameraDepthTexture;
            data.normals = scene.cameraNormalsTexture;
            data.signal = signal;
            data.view = cameraData.GetViewMatrix();
            // SSGI always records against an intermediate render texture.
            data.projection = GL.GetGPUProjectionMatrix(cameraData.GetProjectionMatrix(), true) * data.view;
            data.inverse = data.projection.inverse;
            data.camera = new Vector4(pos.x, pos.y, pos.z, camera.orthographic ? 1 : 0);
            data.toEye = new Vector4(toEye.x, toEye.y, toEye.z, 0);
            data.viewport = new Vector4(target.width, target.height, camera.nearClipPlane, camera.farClipPlane);
            data.timing = new Vector4(cameraHistory.sampleTime, dt, manager.timeConstant, manager.maxDepthError);
            var batches = manager.Geometry.Batches;
            data.activeCounts = new int[batches.Count];
            for (int i = 0; i < batches.Count; i++)
            {
                var batch = batches[i];
                // Keep gathering retiring Stage points until they have faded out.
                data.activeCounts[i] = batch.lodCounts != null && cameraHistory.lod.TryGetValue(batch.filter, out var lod)
                    && !lod.progressive ? lod.active : batch.stride;
            }
            builder.UseBuffer(data.transforms, AccessFlags.Read);
            builder.UseBuffer(data.vertices, AccessFlags.Read);
            builder.UseBuffer(data.history, AccessFlags.ReadWrite);
            builder.UseTexture(data.depth, AccessFlags.Read);
            builder.UseTexture(data.normals, AccessFlags.Read);
            builder.UseTexture(signal, AccessFlags.Read);
            builder.SetRenderFunc((GatherData pass, ComputeGraphContext ctx) =>
            {
                var cmd = ctx.cmd;
                var shader = pass.shader;
                int k = pass.kernel;
                cmd.SetComputeBufferParam(shader, k, "_SSVGITransforms", pass.transforms);
                cmd.SetComputeBufferParam(shader, k, "_SSVGIVertices", pass.vertices);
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
                cmd.SetComputeIntParam(shader, "_SSVGIKnownColors", pass.known);
                var batches = pass.geometry.Batches;
                for (int i = 0; i < batches.Count; i++)
                {
                    var batch = batches[i];
                    if (!batch.Visible(pass.mask))
                        continue;
                    if (pass.capture != null)
                    {
                        var buffer = pass.capture.buffers[i];
                        cmd.SetComputeBufferParam(shader, k, "_SSVGIStaticWrite", buffer.IsValid() ? buffer : pass.capture.empty);
                        cmd.SetComputeVectorParam(shader, "_SSVGIStaticSettings",
                            new Vector4(buffer.IsValid() ? 1 : 0, pass.capture.confidence, pass.capture.targetWeight, 0));
                    }
                    cmd.SetComputeIntParam(shader, "_SSVGIInstanceBase", batch.firstInstance);
                    cmd.SetComputeIntParam(shader, "_SSVGIMeshBase", batch.firstVertex);
                    cmd.SetComputeIntParam(shader, "_SSVGIHistoryBase", batch.firstHistory);
                    int active = pass.activeCounts != null && i < pass.activeCounts.Length
                        ? pass.activeCounts[i] : batch.stride;
                    if (active <= 0) continue;
                    cmd.SetComputeIntParam(shader, "_SSVGIVertexCount", batch.stride);
                    cmd.SetComputeIntParam(shader, "_SSVGIActiveCount", active);
                    cmd.SetComputeIntParam(shader, "_SSVGIInstanceCount", batch.matrices.Length);
                    cmd.DispatchCompute(shader, k, (active + 63) / 64, batch.matrices.Length, 1);
                }
            });
        }

        public TextureHandle RecordDiffuse(RenderGraph graph, UniversalResourceData scene, SSVGIManager manager,
            SSVGIManager.CameraHistory cameraHistory, BufferHandle history, StaticGICache.Frame cache)
        {
            var desc = graph.GetTextureDesc(scene.activeColorTexture);
            desc.name = "DiffuseGI.Vertex";
            desc.colorFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat;
            desc.depthBufferBits = DepthBits.None;
            desc.clearBuffer = true;
            desc.clearColor = Color.clear;
            var target = graph.CreateTexture(desc);
            RecordDisplay(graph, scene, manager, cameraHistory, history, cache != null ? manager.intensity : 1f, cache, target);
            return target;
        }

        public void RecordDisplay(RenderGraph graph, UniversalResourceData scene, SSVGIManager manager,
            SSVGIManager.CameraHistory cameraHistory, BufferHandle history, float intensity,
            StaticGICache.Frame cache, TextureHandle target = default)
        {
            bool offscreen = target.IsValid();
            bool points = cache != null;
            bool dots = !offscreen && manager.display == SSVGIManager.DisplayMode.VertexDistribution;
            int passIndex = !points ? _diffusePass : offscreen ? _pointDiffusePass : dots ? _dotPass : _pointPass;
            if (passIndex < 0)
                return;
            using var builder = graph.AddRasterRenderPass<DrawData>(
                offscreen ? "DiffuseGI.VertexResolve" : "DiffuseGI.VertexDebug", out var data);
            data.material = _display;
            data.pass = passIndex;
            data.points = points;
            data.diagnostic = !offscreen && manager.display >= SSVGIManager.DisplayMode.FragOutput
                ? 1 + (int)manager.display - (int)SSVGIManager.DisplayMode.FragOutput : 0;
            data.dimPass = dots ? _dimPass : -1;
            data.radius = manager.vertexRadius;
            if (points)
                builder.UseBuffer(graph.ImportBuffer(manager.Geometry.Vertices), AccessFlags.Read);
            if (dots)
                builder.UseBuffer(graph.ImportBuffer(manager.Geometry.Transforms), AccessFlags.Read);
            else
                foreach (var query in manager.Geometry.Queries)
                    builder.UseBuffer(graph.ImportBuffer(query), AccessFlags.Read);
            data.history = cameraHistory.vertices;
            data.geometry = manager.Geometry;
            data.cache = cache;
            if (points)
            {
                data.phases = cameraHistory.pointPhases;
                builder.UseBuffer(graph.ImportBuffer(data.phases), AccessFlags.Read);
                builder.UseBuffer(cache.empty, AccessFlags.Read);
                if (cache.buffers != null)
                    foreach (var buffer in cache.buffers)
                        if (buffer.IsValid()) builder.UseBuffer(buffer, AccessFlags.Read);
            }
            data.draws = new List<ReceiverDraw>(manager.Geometry.Batches.Count);
            var batches = manager.Geometry.Batches;
            for (int i = 0; i < batches.Count; i++)
            {
                var batch = batches[i];
                if (!batch.Visible(cameraHistory.camera.cullingMask)) continue;
                if (points != (batch.query != null)) continue;
                var draw = new ReceiverDraw(batch);
                if (cache?.buffers != null) draw.cached = cache.buffers[i];
                if (points && cameraHistory.lod.TryGetValue(batch.filter, out var lod))
                {
                    draw.active = lod.active;
                    draw.solid = lod.solid;
                    if (lod.progressive)
                    {
                        draw.query = batch.progressiveQuery;
                        draw.radius = batch.lodRadii[0] * Mathf.Sqrt(batch.stride / lod.mass);
                    }
                    else if (!dots)
                    {
                        // Nested prefixes: the last point of each level gives its cumulative
                        // activation. Adjacent differences sum to one even on multi-level reversals.
                        float previous = 0f;
                        for (int k = 0; k < batch.lodCounts.Length; k++)
                        {
                            int count = batch.lodCounts[k];
                            float weight = SSVGIManager.PointLod.Weight(cameraHistory.phases[batch.firstHistory + count - 1]);
                            draw.blend = weight - previous;
                            previous = weight;
                            if (draw.blend <= 0f) continue;
                            draw.query = batch.lodQueries[k];
                            draw.radius = batch.lodRadii[k];
                            draw.active = draw.solid = count;
                            data.draws.Add(draw);
                            if (weight == 1f) break;
                        }
                        continue;
                    }
                }
                data.draws.Add(draw);
            }
            data.display = new Vector4(cameraHistory.sampleTime, manager.holdSeconds,
                manager.staleFadeSeconds, data.diagnostic == 1 ? 1 : intensity);
            builder.UseBuffer(history, AccessFlags.Read);
            builder.SetRenderAttachment(offscreen ? target : scene.activeColorTexture, 0,
                offscreen ? AccessFlags.Write : AccessFlags.ReadWrite);
            builder.SetRenderAttachmentDepth(scene.activeDepthTexture, AccessFlags.Read);
            builder.SetRenderFunc((DrawData pass, RasterGraphContext ctx) =>
            {
                var properties = new MaterialPropertyBlock();
                properties.SetBuffer("_SSVGIHistory", pass.history);
                properties.SetVector("_SSVGIDisplay", pass.display);
                if (pass.diagnostic > 0)
                    ctx.cmd.ClearRenderTarget(RTClearFlags.Color, Color.black, 1f, 0);
                if (pass.dimPass >= 0)
                {
                    ctx.cmd.DrawProcedural(Matrix4x4.identity, pass.material, pass.dimPass,
                        MeshTopology.Triangles, 3, 1);
                    properties.SetBuffer("_SSVGIVertices", pass.geometry.Vertices);
                    properties.SetBuffer("_SSVGITransforms", pass.geometry.Transforms);
                    properties.SetFloat("_SSVGIRadius", pass.radius);
                }
                if (pass.points)
                    properties.SetBuffer("_PointPhases", pass.phases);
                foreach (var draw in pass.draws)
                {
                    var batch = draw.batch;
                    if (pass.points)
                    {
                        properties.SetInteger("_PointSolidCount", draw.solid);
                        properties.SetInteger("_PointDynamicReceiver", draw.dynamicReceiver ? 1 : 0);
                        bool cached = draw.cached.IsValid();
                        GraphicsBuffer buffer = cached ? draw.cached : pass.cache.empty;
                        properties.SetBuffer("_PointStaticGI", buffer);
                        properties.SetFloat("_PointStaticInvWeight", cached ? 1f / pass.cache.targetWeight : 0f);
                    }
                    properties.SetInteger("_SSVGIVertexCount", batch.stride);
                    if (pass.dimPass >= 0)
                    {
                        properties.SetInteger("_SSVGIMeshBase", batch.firstVertex);
                        properties.SetInteger("_SSVGIInstanceBase", batch.firstInstance);
                        properties.SetInteger("_SSVGIHistoryBase", batch.firstHistory);
                        int slots = batch.lodCounts != null ? draw.active : batch.stride * batch.matrices.Length;
                        properties.SetInteger("_SSVGIActiveCount", slots);
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, pass.material, pass.pass,
                            MeshTopology.Triangles, slots * 6, 1, properties);
                    }
                    else if (pass.points)
                    {
                        properties.SetBuffer("_SSVGIVertices", pass.geometry.Vertices);
                        properties.SetInteger("_SSVGIMeshBase", batch.firstVertex);
                        properties.SetBuffer("_PointTable", draw.query);
                        properties.SetFloat("_PointLodBlend", draw.blend);
                        properties.SetFloat("_PointInvRadius", 1f / draw.radius);
                        properties.SetInteger("_PointActiveCount", draw.active);
                        properties.SetInteger("_PointDiagnostic", pass.diagnostic);
                        for (int j = 0; j < batch.matrices.Length; j++)
                        {
                            properties.SetInteger("_SSVGIHistoryBase", batch.firstHistory + j * batch.stride);
                            ctx.cmd.DrawMesh(batch.mesh, batch.matrices[j], pass.material, 0, pass.pass, properties);
                        }
                    }
                    else if (pass.material.enableInstancing && batch.matrices.Length > 1)
                    {
                        properties.SetInteger("_SSVGIHistoryBase", batch.firstHistory);
                        ctx.cmd.DrawMeshInstanced(batch.mesh, 0, pass.material, pass.pass,
                            batch.matrices, batch.matrices.Length, properties);
                    }
                    else
                    {
                        for (int j = 0; j < batch.matrices.Length; j++)
                        {
                            properties.SetInteger("_SSVGIHistoryBase", batch.firstHistory + j * batch.stride);
                            ctx.cmd.DrawMesh(batch.mesh, batch.matrices[j], pass.material, 0, pass.pass, properties);
                        }
                    }
                }
            });
        }
    }
}
