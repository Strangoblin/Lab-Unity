// ════════════════════════════════════════════════════════════════
//  Transparent Feature — camera-space resources around transparency.
// ════════════════════════════════════════════════════════════════
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Mine.Rendering
{
    internal sealed class TransparentCameraPass : ScriptableRenderPass
    {
        private static readonly int ColorId = Shader.PropertyToID("_TransparentColorBeforeTexture");
        private static readonly int ColorReadyId = Shader.PropertyToID("_TransparentColorBeforeReady");
        private static readonly int OcclusionDepthId = Shader.PropertyToID("_TransparentOcclusionDepthTexture");
        private static readonly int DepthReadyId = Shader.PropertyToID("_TransparentDepthReady");
        private static readonly int OcclusionNormalId = Shader.PropertyToID("_TransparentOcclusionNormalTexture");
        private static readonly int NormalReadyId = Shader.PropertyToID("_TransparentNormalReady");
        private static readonly int ViewTransmissionId = Shader.PropertyToID("_TransparentViewTransmission");
        private static readonly ShaderTagId DepthTag = new("TransparentDepth");
        private static readonly ShaderTagId NormalTag = new("TransparentNormal");
        private static readonly ShaderTagId HDRColorTag = new("TransparentHDRColor");
        private static readonly RenderStateBlock NormalDepthState = new(RenderStateMask.Depth)
        {
            depthState = new DepthState(true, CompareFunction.LessEqual)
        };
        private static readonly Vector4 BlitScaleBias = new(1f, 1f, 0f, 0f);

        private bool _captureColor;
        private bool _captureView;

        private sealed class ColorData
        {
            public TextureHandle source;
        }

        private sealed class ViewData
        {
            public RendererListHandle glass;
        }

        private sealed class OcclusionDepthData
        {
            public RendererListHandle contributors;
        }

        private sealed class OcclusionNormalData
        {
            public RendererListHandle contributors;
        }

        public TransparentCameraPass()
        {
            // Publish before consumers at BeforeRenderingTransparents, independent of feature list order.
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents - 1;
            // The view capture uses depth before transparents.
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public void ConfigureCapture(bool captureColor, bool captureView)
        {
            _captureColor = captureColor;
            _captureView = captureView;
            requiresIntermediateTexture = captureColor;
        }

        public override void OnCameraCleanup(CommandBuffer cmd)
        {
            cmd.SetGlobalFloat(ColorReadyId, 0f);
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            var cameraResources = frameData.Get<UniversalResourceData>();
            var transparentResources = TransparentFrameResources.Get(frameData);

            if (_captureColor && !cameraResources.isActiveTargetBackBuffer && cameraResources.activeColorTexture.IsValid())
                transparentResources.ColorBeforeTransparents = RecordColor(graph, cameraResources.activeColorTexture);

            TextureHandle opaqueDepth = cameraResources.cameraDepthTexture;
            if (_captureView && opaqueDepth.IsValid())
                transparentResources.ViewTransmission = RecordView(graph, frameData, opaqueDepth);
        }

        private static RendererListHandle CreateDepthList(RenderGraph graph, ContextContainer frameData,
            FilteringSettings filtering)
        {
            var rendering = frameData.Get<UniversalRenderingData>();
            var camera = frameData.Get<UniversalCameraData>();
            var lights = frameData.Get<UniversalLightData>();
            var drawing = RenderingUtils.CreateDrawingSettings(DepthTag, rendering, camera, lights,
                camera.defaultOpaqueSortFlags);
            drawing.perObjectData = PerObjectData.None;
            return graph.CreateRendererList(new RendererListParams(rendering.cullResults, drawing, filtering));
        }

        private static RendererListHandle CreateNormalList(RenderGraph graph, ContextContainer frameData,
            FilteringSettings filtering)
        {
            var rendering = frameData.Get<UniversalRenderingData>();
            var camera = frameData.Get<UniversalCameraData>();
            var lights = frameData.Get<UniversalLightData>();
            var drawing = RenderingUtils.CreateDrawingSettings(NormalTag, rendering, camera, lights,
                camera.defaultOpaqueSortFlags);
            drawing.perObjectData = PerObjectData.None;
            var tagValues = new NativeArray<ShaderTagId>(new[] { ShaderTagId.none }, Allocator.Temp);
            var stateBlocks = new NativeArray<RenderStateBlock>(new[] { NormalDepthState }, Allocator.Temp);
            var parameters = new RendererListParams(rendering.cullResults, drawing, filtering)
            {
                tagValues = tagValues,
                stateBlocks = stateBlocks,
                isPassTagName = false
            };
            RendererListHandle list = graph.CreateRendererList(parameters);
            tagValues.Dispose();
            stateBlocks.Dispose();
            return list;
        }

        // Transparent surfaces only: depth is published after transparency so refraction does not sample it.
        internal sealed class SurfaceDepthPass : ScriptableRenderPass
        {
            public SurfaceDepthPass()
            {
                renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

            public override void OnCameraCleanup(CommandBuffer cmd)
            {
                cmd.SetGlobalFloat(DepthReadyId, 0f);
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var cameraResources = frameData.Get<UniversalResourceData>();
                TextureHandle depthReference = cameraResources.cameraDepthTexture;
                if (!depthReference.IsValid())
                    return;

                TextureDesc depth = graph.GetTextureDesc(depthReference);
                depth.name = "Transparent.Depth";
                depth.depthBufferBits = DepthBits.Depth32;
                depth.filterMode = FilterMode.Point;
                depth.wrapMode = TextureWrapMode.Clamp;
                depth.msaaSamples = MSAASamples.None;
                depth.bindTextureMS = false;
                depth.memoryless = RenderTextureMemoryless.None;
                depth.discardBuffer = false;
                depth.clearBuffer = true;
                TextureHandle occlusionDepth = graph.CreateTexture(depth);
                TransparentFrameResources.Get(frameData).OcclusionDepth = occlusionDepth;

                var filtering = new FilteringSettings(RenderQueueRange.transparent, -1);
                using var builder = graph.AddRasterRenderPass<OcclusionDepthData>(depth.name, out var data);
                data.contributors = CreateDepthList(graph, frameData, filtering);
                builder.UseRendererList(data.contributors);
                builder.SetRenderAttachmentDepth(occlusionDepth, AccessFlags.Write);
                builder.SetGlobalTextureAfterPass(occlusionDepth, OcclusionDepthId);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (OcclusionDepthData pass, RasterGraphContext context) =>
                {
                    context.cmd.DrawRendererList(pass.contributors);
                    context.cmd.SetGlobalFloat(DepthReadyId, 1f);
                });
            }
        }

        // Transparent surfaces only: normals are published after transparency with the nearest layer kept.
        internal sealed class SurfaceNormalPass : ScriptableRenderPass
        {
            public SurfaceNormalPass()
            {
                renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

            public override void OnCameraCleanup(CommandBuffer cmd)
            {
                cmd.SetGlobalFloat(NormalReadyId, 0f);
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var cameraResources = frameData.Get<UniversalResourceData>();
                TextureHandle depthReference = cameraResources.cameraDepthTexture;
                if (!depthReference.IsValid())
                    return;

                TextureDesc normal = graph.GetTextureDesc(depthReference);
                normal.name = "Transparent.Normal";
                normal.colorFormat = GraphicsFormat.R16G16B16A16_SFloat;
                normal.filterMode = FilterMode.Point;
                normal.wrapMode = TextureWrapMode.Clamp;
                normal.clearBuffer = true;
                normal.clearColor = Color.clear;
                normal.msaaSamples = MSAASamples.None;
                normal.bindTextureMS = false;
                normal.memoryless = RenderTextureMemoryless.None;
                normal.discardBuffer = false;
                TextureHandle normalTexture = graph.CreateTexture(normal);

                TextureDesc depth = graph.GetTextureDesc(depthReference);
                depth.name = "Transparent.NormalDepth";
                depth.depthBufferBits = DepthBits.Depth32;
                depth.filterMode = FilterMode.Point;
                depth.wrapMode = TextureWrapMode.Clamp;
                depth.msaaSamples = MSAASamples.None;
                depth.bindTextureMS = false;
                depth.memoryless = RenderTextureMemoryless.None;
                depth.discardBuffer = false;
                depth.clearBuffer = true;
                TextureHandle normalDepth = graph.CreateTexture(depth);

                TransparentFrameResources resources = TransparentFrameResources.Get(frameData);
                resources.OcclusionNormal = normalTexture;

                var filtering = new FilteringSettings(RenderQueueRange.transparent, -1);
                using var builder = graph.AddRasterRenderPass<OcclusionNormalData>(normal.name, out var data);
                data.contributors = CreateNormalList(graph, frameData, filtering);
                builder.UseRendererList(data.contributors);
                builder.SetRenderAttachment(normalTexture, 0, AccessFlags.Write);
                builder.SetRenderAttachmentDepth(normalDepth, AccessFlags.Write);
                builder.SetGlobalTextureAfterPass(normalTexture, OcclusionNormalId);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (OcclusionNormalData pass, RasterGraphContext context) =>
                {
                    context.cmd.DrawRendererList(pass.contributors);
                    context.cmd.SetGlobalFloat(NormalReadyId, 1f);
                });
            }
        }

        private static TextureHandle RecordColor(RenderGraph graph, TextureHandle source)
        {
            TextureDesc color = graph.GetTextureDesc(source);
            color.name = "Transparent.HDRColor";
            color.msaaSamples = MSAASamples.None;
            color.bindTextureMS = false;
            color.clearBuffer = false;
            TextureHandle snapshot = graph.CreateTexture(color);

            using var builder = graph.AddRasterRenderPass<ColorData>(color.name, out var data);
            data.source = source;
            builder.UseTexture(source, AccessFlags.Read);
            builder.SetRenderAttachment(snapshot, 0, AccessFlags.WriteAll);
            builder.SetGlobalTextureAfterPass(snapshot, ColorId);
            builder.AllowGlobalStateModification(true);
            builder.SetRenderFunc(static (ColorData pass, RasterGraphContext context) =>
            {
                Blitter.BlitTexture(context.cmd, pass.source, BlitScaleBias, 0f, false);
                context.cmd.SetGlobalFloat(ColorReadyId, 1f);
            });
            return snapshot;
        }

        private static TextureHandle RecordView(RenderGraph graph, ContextContainer frameData,
            TextureHandle opaqueDepth)
        {
            var rendering = frameData.Get<UniversalRenderingData>();
            var camera = frameData.Get<UniversalCameraData>();
            var lights = frameData.Get<UniversalLightData>();
            var drawing = RenderingUtils.CreateDrawingSettings(HDRColorTag, rendering, camera, lights,
                SortingCriteria.CommonOpaque);
            drawing.perObjectData = PerObjectData.None;
            var filtering = new FilteringSettings(RenderQueueRange.transparent, -1);
            var glass = graph.CreateRendererList(new RendererListParams(rendering.cullResults, drawing, filtering));

            TextureDesc color = graph.GetTextureDesc(opaqueDepth);
            color.name = "Transparent.HDRColor.GlassTransmission";
            color.colorFormat = GraphicsFormat.R16G16B16A16_SFloat;
            color.filterMode = FilterMode.Point;
            color.clearBuffer = true;
            color.clearColor = Color.clear;
            color.msaaSamples = MSAASamples.None;
            color.bindTextureMS = false;
            color.memoryless = RenderTextureMemoryless.None;
            color.discardBuffer = false;

            TextureDesc depth = color;
            depth.name = "Transparent.ViewDepthAttachment";
            depth.depthBufferBits = DepthBits.Depth32;
            TextureHandle privateDepth = graph.CreateTexture(depth);
            TextureHandle transmission = graph.CreateTexture(color);

            using var builder = graph.AddRasterRenderPass<ViewData>(color.name, out var data);
            data.glass = glass;
            builder.UseRendererList(glass);
            builder.UseTexture(opaqueDepth, AccessFlags.Read);
            builder.SetRenderAttachment(transmission, 0, AccessFlags.Write);
            builder.SetRenderAttachmentDepth(privateDepth, AccessFlags.ReadWrite);
            builder.SetGlobalTextureAfterPass(transmission, ViewTransmissionId);
            builder.SetRenderFunc(static (ViewData pass, RasterGraphContext context) =>
                context.cmd.DrawRendererList(pass.glass));
            return transmission;
        }
    }
}
