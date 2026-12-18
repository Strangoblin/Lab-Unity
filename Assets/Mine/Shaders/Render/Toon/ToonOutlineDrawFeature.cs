using Mine.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Mine.ToonOutline
{
    public sealed class ToonOutlineDrawFeature : ScriptableRendererFeature
    {
        private OutlinePass _pass;

        public override void Create() => _pass = new OutlinePass();

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (!UniversalRenderer.IsOffscreenDepthTexture(ref renderingData.cameraData))
                renderer.EnqueuePass(_pass);
        }

        private sealed class OutlinePass : ScriptableRenderPass
        {
            private static readonly ShaderTagId k_OutlineTag = new ShaderTagId("ToonOutline");

            private sealed class PassData
            {
                public RendererListHandle rendererList;
            }

            public OutlinePass() => renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                if (!resources.activeColorTexture.IsValid() || !resources.activeDepthTexture.IsValid() ||
                    !frameData.Contains<MotionFrameResources>())
                    return;

                var motion = frameData.Get<MotionFrameResources>().StableMotion;
                if (!motion.IsValid())
                    return;

                var cameraData = frameData.Get<UniversalCameraData>();
                var drawing = CreateDrawingSettings(k_OutlineTag, frameData.Get<UniversalRenderingData>(),
                    cameraData, frameData.Get<UniversalLightData>(), cameraData.defaultOpaqueSortFlags);
                var filtering = new FilteringSettings(RenderQueueRange.opaque);

                using var builder = renderGraph.AddRasterRenderPass<PassData>("Toon Outline", out var passData);
                passData.rendererList = renderGraph.CreateRendererList(
                    new RendererListParams(frameData.Get<UniversalRenderingData>().cullResults, drawing, filtering));
                builder.UseRendererList(passData.rendererList);
                builder.UseTexture(motion, AccessFlags.Read);
                builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.Write);
                builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
                builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                    context.cmd.DrawRendererList(data.rendererList));
            }
        }
    }
}
