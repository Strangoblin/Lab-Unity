// ════════════════════════════════════════════════════════════════
//  Transparent View — nearest visible glass transmission and eye depth.
// ════════════════════════════════════════════════════════════════
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Mine.Rendering
{
    /// <summary>Captures the nearest glass surface without writing into camera depth.</summary>
    public sealed class TransparentViewPass : ScriptableRenderPass
    {
        private static readonly ShaderTagId GlassTag = new("TransparentView");
        private static readonly int TransmissionId = Shader.PropertyToID("_TransparentViewTransmission");

        private sealed class FrameView : ContextItem
        {
            public TextureHandle transmission;
            public FrameView() { }
            public override void Reset() => transmission = TextureHandle.nullHandle;
        }

        private sealed class PassData
        {
            public RendererListHandle glass;
        }

        public LayerMask layerMask;

        public TransparentViewPass()
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public static TextureHandle GetTransmission(ContextContainer frameData)
            => frameData.GetOrCreate<FrameView>().transmission;

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            var resources = frameData.Get<UniversalResourceData>();
            var rendering = frameData.Get<UniversalRenderingData>();
            var camera = frameData.Get<UniversalCameraData>();
            var lights = frameData.Get<UniversalLightData>();
            TextureHandle opaqueDepth = resources.cameraDepthTexture;
            int visibleLayers = rendering.transparentLayerMask.value & layerMask.value;
            if (visibleLayers == 0 || !opaqueDepth.IsValid()) return;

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
            frameData.GetOrCreate<FrameView>().transmission = transmission;

            using var builder = graph.AddRasterRenderPass<PassData>(color.name, out var data);
            data.glass = glass;
            builder.UseRendererList(glass);
            builder.UseTexture(opaqueDepth, AccessFlags.Read);
            builder.SetRenderAttachment(transmission, 0, AccessFlags.Write);
            builder.SetRenderAttachmentDepth(privateDepth, AccessFlags.ReadWrite);
            builder.SetGlobalTextureAfterPass(transmission, TransmissionId);
            builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) =>
                context.cmd.DrawRendererList(pass.glass));
        }
    }
}
