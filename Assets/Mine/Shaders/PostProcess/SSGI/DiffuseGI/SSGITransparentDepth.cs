using Mine.Rendering;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

internal static class SSGITransparentDepth
{
    static readonly ShaderTagId DepthTag = new("DepthOnly");

    sealed class PassData
    {
        public RendererListHandle occluders;
    }

    public static int GetLayers(RenderGraph graph, ContextContainer frameData, TextureHandle opaqueDepth,
        int layers)
    {
        var rendering = frameData.Get<UniversalRenderingData>();
        layers &= rendering.transparentLayerMask.value;
        if (layers == 0 || !opaqueDepth.IsValid())
            return 0;

        var camera = frameData.Get<UniversalCameraData>();
        var target = camera.cameraTargetDescriptor;
        var desc = graph.GetTextureDesc(opaqueDepth);
        if (desc.sizeMode != TextureSizeMode.Explicit || desc.width != target.width || desc.height != target.height ||
            desc.dimension != TextureDimension.Tex2D || desc.useDynamicScale || desc.useDynamicScaleExplicit ||
            target.useDynamicScale || camera.camera.rect != new Rect(0, 0, 1, 1))
            return 0;
        return layers;
    }

    public static TextureHandle Record(RenderGraph graph, ContextContainer frameData, TextureHandle opaqueDepth,
        int layers)
    {
        if (layers == 0)
            return TextureHandle.nullHandle;

        var transparent = TransparentFrameResources.Get(frameData);
        if (transparent.DiffuseOccluderDepth.IsValid())
            return transparent.DiffuseOccluderDepth;

        var rendering = frameData.Get<UniversalRenderingData>();
        var camera = frameData.Get<UniversalCameraData>();
        var desc = graph.GetTextureDesc(opaqueDepth);
        desc.name = "SSGI.TransparentOccluderDepth";
        desc.depthBufferBits = DepthBits.Depth32;
        desc.filterMode = FilterMode.Point;
        desc.wrapMode = TextureWrapMode.Clamp;
        desc.msaaSamples = MSAASamples.None;
        desc.bindTextureMS = false;
        desc.clearBuffer = true;
        desc.memoryless = RenderTextureMemoryless.None;
        var depth = graph.CreateTexture(desc);
        var lights = frameData.Get<UniversalLightData>();
        var drawing = RenderingUtils.CreateDrawingSettings(DepthTag, rendering, camera, lights,
            SortingCriteria.CommonOpaque);
        drawing.perObjectData = PerObjectData.None;
        var filtering = new FilteringSettings(RenderQueueRange.transparent, layers);
        using var builder = graph.AddRasterRenderPass<PassData>(desc.name, out var data);
        data.occluders = graph.CreateRendererList(new RendererListParams(rendering.cullResults, drawing, filtering));
        builder.UseRendererList(data.occluders);
        builder.SetRenderAttachmentDepth(depth, AccessFlags.Write);
        builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) => context.cmd.DrawRendererList(pass.occluders));
        transparent.DiffuseOccluderDepth = depth;
        return depth;
    }
}
