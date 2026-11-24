using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Mine.ToonOutline
{
    public sealed class ToonOutlineFeature : ScriptableRendererFeature
    {
        private ToonOutlinePass _pass;

        public override void Create()
        {
            _pass = new ToonOutlinePass();
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (!UniversalRenderer.IsOffscreenDepthTexture(ref renderingData.cameraData))
                renderer.EnqueuePass(_pass);
        }

        private sealed class ToonOutlinePass : ScriptableRenderPass
        {
            private static readonly ShaderTagId k_OutlineTag = new ShaderTagId("ToonOutline");
            private static readonly int k_MotionVectorTextureId = Shader.PropertyToID("_MotionVectorTexture");

            private sealed class PassData
            {
                public RendererListHandle rendererList;
            }

            public ToonOutlinePass()
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;

                // URP schedules motion vectors alongside the depth copy. Request depth here to
                // bring both passes forward when the renderer usually copies depth after transparents.
                ConfigureInput(ScriptableRenderPassInput.Motion | ScriptableRenderPassInput.Depth);
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                if (!resources.motionVectorColor.IsValid() || !resources.activeDepthTexture.IsValid())
                    return;

                var renderingData = frameData.Get<UniversalRenderingData>();
                var cameraData = frameData.Get<UniversalCameraData>();
                var lightData = frameData.Get<UniversalLightData>();

                var drawing = CreateDrawingSettings(k_OutlineTag, renderingData, cameraData, lightData,
                    cameraData.defaultOpaqueSortFlags);
                var filtering = new FilteringSettings(RenderQueueRange.opaque);

                using var builder = renderGraph.AddRasterRenderPass<PassData>("Toon Outline", out var passData);
                passData.rendererList = renderGraph.CreateRendererList(
                    new RendererListParams(renderingData.cullResults, drawing, filtering));
                builder.UseRendererList(passData.rendererList);
                // URP publishes resources.motionVectorColor under this global name.
                builder.UseGlobalTexture(k_MotionVectorTextureId, AccessFlags.Read);
                builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.Write);
                builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
                builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                    context.cmd.DrawRendererList(data.rendererList));
            }
        }
    }
}
