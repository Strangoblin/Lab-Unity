// ════════════════════════════════════════════════════════════════
//  Transparent Feature — camera-space resources before transparency.
// ════════════════════════════════════════════════════════════════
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
        private static readonly int ViewTransmissionId = Shader.PropertyToID("_TransparentViewTransmission");
        private static readonly ShaderTagId OcclusionDepthTag = new("TransparentOcclusionDepth");
        private static readonly ShaderTagId GlassTag = new("TransparentView");
        private static readonly Vector4 BlitScaleBias = new(1f, 1f, 0f, 0f);

        private bool _captureColor;
        private int _viewLayers;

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

        public TransparentCameraPass()
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
            // The view capture and RBR's coverage tests use depth before transparents.
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public void Setup(bool captureColor, int viewLayers)
        {
            _captureColor = captureColor;
            _viewLayers = viewLayers;
            requiresIntermediateTexture = captureColor;
        }

        public override void OnCameraCleanup(CommandBuffer cmd)
            => cmd.SetGlobalFloat(ColorReadyId, 0f);

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            var cameraResources = frameData.Get<UniversalResourceData>();
            var transparentResources = TransparentFrameResources.Get(frameData);
            if (_captureColor && !cameraResources.isActiveTargetBackBuffer && cameraResources.activeColorTexture.IsValid())
            {
                RecordOcclusionDepth(graph, frameData, cameraResources.activeColorTexture);
                transparentResources.ColorBeforeTransparents = RecordColor(graph, cameraResources.activeColorTexture);
            }

            var rendering = frameData.Get<UniversalRenderingData>();
            int visibleLayers = rendering.transparentLayerMask.value & _viewLayers;
            TextureHandle opaqueDepth = cameraResources.cameraDepthTexture;
            if (visibleLayers != 0 && opaqueDepth.IsValid())
                transparentResources.ViewTransmission = RecordView(graph, frameData, opaqueDepth, visibleLayers);
        }

        private static void RecordOcclusionDepth(RenderGraph graph, ContextContainer frameData, TextureHandle colorReference)
        {
            var rendering = frameData.Get<UniversalRenderingData>();
            var camera = frameData.Get<UniversalCameraData>();
            var lights = frameData.Get<UniversalLightData>();
            var drawing = RenderingUtils.CreateDrawingSettings(OcclusionDepthTag, rendering, camera, lights,
                camera.defaultOpaqueSortFlags);
            drawing.perObjectData = PerObjectData.None;
            var filtering = new FilteringSettings(RenderQueueRange.opaque, rendering.opaqueLayerMask);

            TextureDesc depth = graph.GetTextureDesc(colorReference);
            depth.name = "Transparent.OcclusionDepth";
            depth.depthBufferBits = DepthBits.Depth32;
            depth.filterMode = FilterMode.Point;
            depth.wrapMode = TextureWrapMode.Clamp;
            depth.msaaSamples = MSAASamples.None;
            depth.bindTextureMS = false;
            depth.memoryless = RenderTextureMemoryless.None;
            depth.discardBuffer = false;
            depth.clearBuffer = true;
            TextureHandle occlusionDepth = graph.CreateTexture(depth);

            using var builder = graph.AddRasterRenderPass<OcclusionDepthData>(depth.name, out var data);
            data.contributors = graph.CreateRendererList(new RendererListParams(rendering.cullResults, drawing, filtering));
            builder.UseRendererList(data.contributors);
            builder.SetRenderAttachmentDepth(occlusionDepth, AccessFlags.Write);
            builder.SetGlobalTextureAfterPass(occlusionDepth, OcclusionDepthId);
            // The paired color snapshot marks both resources ready even when this list is empty.
            builder.AllowPassCulling(false);
            builder.SetRenderFunc(static (OcclusionDepthData pass, RasterGraphContext context) =>
                context.cmd.DrawRendererList(pass.contributors));
        }

        private static TextureHandle RecordColor(RenderGraph graph, TextureHandle source)
        {
            TextureDesc color = graph.GetTextureDesc(source);
            color.name = "Transparent.BeforeTransparents";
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
            TextureHandle opaqueDepth, int visibleLayers)
        {
            var rendering = frameData.Get<UniversalRenderingData>();
            var camera = frameData.Get<UniversalCameraData>();
            var lights = frameData.Get<UniversalLightData>();
            var drawing = RenderingUtils.CreateDrawingSettings(GlassTag, rendering, camera, lights,
                SortingCriteria.CommonOpaque);
            drawing.perObjectData = PerObjectData.None;
            var filtering = new FilteringSettings(RenderQueueRange.transparent, visibleLayers);
            var glass = graph.CreateRendererList(new RendererListParams(rendering.cullResults, drawing, filtering));

            TextureDesc color = graph.GetTextureDesc(opaqueDepth);
            color.name = "Transparent.ViewTransmission";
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
