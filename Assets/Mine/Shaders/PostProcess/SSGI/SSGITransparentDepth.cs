// Frame-local depth and material data for transparent ray hits.
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

internal static class SSGITransparentDepth
{
    static readonly ShaderTagId DepthTag = new("DepthOnly");
    static readonly ShaderTagId SurfaceTag = new("SSGITransparentSurface");

    static readonly int DepthID = Shader.PropertyToID("_SSGITransparentDepth");
    static readonly int SurfaceDepthID = Shader.PropertyToID("_SSGITransparentSurfaceDepth");
    static readonly int SurfaceNormalsID = Shader.PropertyToID("_SSGITransparentNormals");
    static readonly int SurfaceRadianceID = Shader.PropertyToID("_SSGITransparentRadiance");
    static readonly int HasSurfaceID = Shader.PropertyToID("_SSGIHasTransparentSurface");

    internal readonly struct Input
    {
        public readonly TextureHandle occluders, surfaceDepth, normals, radiance;
        public readonly int layers;

        public Input(TextureHandle occluders, TextureHandle surfaceDepth, TextureHandle normals, TextureHandle radiance,
            int layers)
        {
            this.occluders = occluders;
            this.surfaceDepth = surfaceDepth;
            this.normals = normals;
            this.radiance = radiance;
            this.layers = layers;
        }
        public bool IsValid => occluders.IsValid();

        public void DeclareReads(IBaseRenderGraphBuilder builder, bool sampleRadiance)
        {
            if (!IsValid)
                return;

            builder.UseTexture(occluders);
            if (surfaceDepth.IsValid())
            {
                builder.UseTexture(surfaceDepth);
                if (sampleRadiance)
                {
                    builder.UseTexture(normals);
                    builder.UseTexture(radiance);
                }
            }
            builder.AllowGlobalStateModification(true);
        }

        public void Bind(IBaseCommandBuffer cmd, bool sampleRadiance)
        {
            if (!IsValid)
                return;

            bool hasSurface = surfaceDepth.IsValid();
            cmd.SetGlobalInt(HasSurfaceID, hasSurface ? 1 : 0);
            cmd.SetGlobalTexture(DepthID, occluders, RenderTextureSubElement.Depth);
            cmd.SetGlobalTexture(SurfaceDepthID, hasSurface ? surfaceDepth : occluders, RenderTextureSubElement.Depth);
            if (hasSurface && sampleRadiance)
            {
                cmd.SetGlobalTexture(SurfaceNormalsID, normals);
                cmd.SetGlobalTexture(SurfaceRadianceID, radiance);
            }
        }
    }

    sealed class PassData
    {
        public RendererListHandle renderers;
    }

    public static Input Record(RenderGraph graph, ContextContainer frameData, TextureHandle opaqueDepth,
        int layers)
    {
        var rendering = frameData.Get<UniversalRenderingData>();
        layers &= rendering.transparentLayerMask.value;
        if (layers == 0 || !opaqueDepth.IsValid())
            return default;

        var camera = frameData.Get<UniversalCameraData>();
        var target = camera.cameraTargetDescriptor;
        var depth = graph.GetTextureDesc(opaqueDepth);
        if (depth.sizeMode != TextureSizeMode.Explicit || depth.width != target.width || depth.height != target.height ||
            depth.dimension != TextureDimension.Tex2D || depth.useDynamicScale || depth.useDynamicScaleExplicit ||
            target.useDynamicScale || camera.camera.rect != new Rect(0, 0, 1, 1))
            return default;

        depth.depthBufferBits = DepthBits.Depth32;
        depth.filterMode = FilterMode.Point;
        depth.wrapMode = TextureWrapMode.Clamp;
        depth.msaaSamples = MSAASamples.None;
        depth.bindTextureMS = false;
        depth.clearBuffer = true;
        depth.memoryless = RenderTextureMemoryless.None;
        depth.name = "SSGI.TransparentOccluderDepth";
        var occluders = graph.CreateTexture(depth);
        RecordLayer(graph, frameData, DepthTag, layers, depth.name, occluders);

        if (SystemInfo.supportedRenderTargetCount < 2)
            return new Input(occluders, default, default, default, layers);

        depth.name = "SSGI.TransparentSurfaceDepth";
        var surfaceDepth = graph.CreateTexture(depth);
        var color = new TextureDesc(depth.width, depth.height)
        {
            colorFormat = GraphicsFormat.R16G16B16A16_SFloat,
            filterMode = FilterMode.Point,
            clearBuffer = true,
            clearColor = Color.clear,
            name = "SSGI.TransparentNormals"
        };
        var normals = graph.CreateTexture(color);
        color.name = "SSGI.TransparentRadiance";
        var radiance = graph.CreateTexture(color);
        RecordLayer(graph, frameData, SurfaceTag, layers, "SSGI.TransparentSurface", surfaceDepth, normals, radiance);
        return new Input(occluders, surfaceDepth, normals, radiance, layers);
    }

    static void RecordLayer(RenderGraph graph, ContextContainer frameData, ShaderTagId tag, int layers,
        string name, TextureHandle depth, TextureHandle normals = default, TextureHandle radiance = default)
    {
        var rendering = frameData.Get<UniversalRenderingData>();
        var camera = frameData.Get<UniversalCameraData>();
        var lights = frameData.Get<UniversalLightData>();
        var drawing = RenderingUtils.CreateDrawingSettings(tag, rendering, camera, lights, SortingCriteria.CommonOpaque);
        drawing.perObjectData = PerObjectData.None;
        var filtering = new FilteringSettings(RenderQueueRange.transparent, layers);
        using var builder = graph.AddRasterRenderPass<PassData>(name, out var data);
        data.renderers = graph.CreateRendererList(new RendererListParams(rendering.cullResults, drawing, filtering));
        builder.UseRendererList(data.renderers);
        builder.SetRenderAttachmentDepth(depth, AccessFlags.Write);
        if (normals.IsValid())
        {
            builder.SetRenderAttachment(normals, 0, AccessFlags.Write);
            builder.SetRenderAttachment(radiance, 1, AccessFlags.Write);
        }
        builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) => context.cmd.DrawRendererList(pass.renderers));
    }
}
