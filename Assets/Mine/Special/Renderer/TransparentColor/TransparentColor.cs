// ════════════════════════════════════════════════════════════════
//  Transparent Color — camera color before transparents and transparent coverage lists.
// ════════════════════════════════════════════════════════════════
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Mine.Rendering
{
    public static class TransparentColor
    {
        private static readonly int BeforeTextureID = Shader.PropertyToID("_TransparentColorBeforeTexture");
        private static readonly Vector4 BlitScaleBias = new(1f, 1f, 0f, 0f);

        private sealed class FrameColor : ContextItem
        {
            public TextureHandle beforeTransparents;

            public FrameColor() { }

            public override void Reset() => beforeTransparents = TextureHandle.nullHandle;
        }

        // ════════════════════════════════════════════════════════════
        //  HDR snapshot — consumers enqueue only when they need the color.
        // ════════════════════════════════════════════════════════════
        public static ScriptableRenderPass CreateBeforeTransparentsPass() => new BeforeTransparentsPass();

        public static TextureHandle GetBeforeTransparentsColor(ContextContainer frameData)
            => frameData.GetOrCreate<FrameColor>().beforeTransparents;

        private sealed class BeforeTransparentsPass : ScriptableRenderPass
        {
            private sealed class CopyData
            {
                public TextureHandle source;
            }

            public BeforeTransparentsPass()
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
                requiresIntermediateTexture = true;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var frame = frameData.GetOrCreate<FrameColor>();
                var resources = frameData.Get<UniversalResourceData>();
                TextureHandle source = resources.activeColorTexture;
                if (frame.beforeTransparents.IsValid() || resources.isActiveTargetBackBuffer || !source.IsValid())
                    return;

                TextureDesc descriptor = graph.GetTextureDesc(source);
                descriptor.name = "TransparentColor.BeforeTransparents";
                descriptor.msaaSamples = MSAASamples.None;
                descriptor.bindTextureMS = false;
                descriptor.clearBuffer = false;
                frame.beforeTransparents = graph.CreateTexture(descriptor);

                using var builder = graph.AddRasterRenderPass<CopyData>(descriptor.name, out var data);
                data.source = source;
                builder.UseTexture(source, AccessFlags.Read);
                builder.SetRenderAttachment(frame.beforeTransparents, 0, AccessFlags.WriteAll);
                builder.SetGlobalTextureAfterPass(frame.beforeTransparents, BeforeTextureID);
                builder.SetRenderFunc(static (CopyData pass, RasterGraphContext context) =>
                    Blitter.BlitTexture(context.cmd, pass.source, BlitScaleBias, 0f, false));
            }
        }

        // ════════════════════════════════════════════════════════════
        //  Coverage — the caller supplies the material pass and depth test.
        // ════════════════════════════════════════════════════════════
        public static RendererListHandle CreateCoverageRendererList(RenderGraph graph,
            UniversalRenderingData rendering, DrawingSettings drawing, int layerMask, int overridePassIndex)
        {
            int visibleLayers = rendering.transparentLayerMask.value & layerMask;
            if (overridePassIndex < 0 || visibleLayers == 0)
                return default;

            SortingSettings sorting = drawing.sortingSettings;
            sorting.criteria = SortingCriteria.CommonTransparent;
            drawing.sortingSettings = sorting;
            drawing.overrideMaterialPassIndex = overridePassIndex;

            var filtering = new FilteringSettings(RenderQueueRange.transparent, visibleLayers);
            return graph.CreateRendererList(new RendererListParams(rendering.cullResults, drawing, filtering));
        }
    }
}
