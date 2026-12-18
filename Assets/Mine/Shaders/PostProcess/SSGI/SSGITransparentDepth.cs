// Read the camera-space occlusion surface produced by TransparentFeature.
using Mine.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

internal static class SSGITransparentDepth
{
    static readonly int DepthID = Shader.PropertyToID("_SSGITransparentDepth");
    static readonly int NormalID = Shader.PropertyToID("_SSGITransparentNormal");

    public static TextureHandle Get(RenderGraph graph, ContextContainer frameData, TextureHandle opaqueDepth)
        => GetValidated(graph, frameData, opaqueDepth,
            TransparentFrameResources.Get(frameData).OcclusionDepth);

    public static TextureHandle GetNormal(RenderGraph graph, ContextContainer frameData, TextureHandle opaqueDepth)
        => GetValidated(graph, frameData, opaqueDepth,
            TransparentFrameResources.Get(frameData).OcclusionNormal);

    static TextureHandle GetValidated(RenderGraph graph, ContextContainer frameData,
        TextureHandle opaqueDepth, TextureHandle surface)
    {
        if (!surface.IsValid() || !opaqueDepth.IsValid())
            return TextureHandle.nullHandle;

        var camera = frameData.Get<UniversalCameraData>();
        var target = camera.cameraTargetDescriptor;
        if (camera.camera.rect != new Rect(0f, 0f, 1f, 1f) || target.useDynamicScale)
            return TextureHandle.nullHandle;

        return MatchesTarget(graph.GetTextureDesc(opaqueDepth), target) &&
            MatchesTarget(graph.GetTextureDesc(surface), target)
            ? surface : TextureHandle.nullHandle;
    }

    static bool MatchesTarget(TextureDesc desc, RenderTextureDescriptor target) =>
        desc.sizeMode == TextureSizeMode.Explicit && desc.width == target.width && desc.height == target.height &&
        desc.dimension == TextureDimension.Tex2D && !desc.useDynamicScale && !desc.useDynamicScaleExplicit;

    public static void DeclareRead(IBaseRenderGraphBuilder builder, TextureHandle depth, TextureHandle normal)
    {
        if (depth.IsValid())
            builder.UseTexture(depth, AccessFlags.Read);
        if (normal.IsValid())
            builder.UseTexture(normal, AccessFlags.Read);
        if (depth.IsValid() || normal.IsValid())
            builder.AllowGlobalStateModification(true);
    }

    public static void Bind(IBaseCommandBuffer cmd, TextureHandle depth, TextureHandle normal)
    {
        if (depth.IsValid())
            cmd.SetGlobalTexture(DepthID, depth, RenderTextureSubElement.Depth);
        if (normal.IsValid())
            cmd.SetGlobalTexture(NormalID, normal);
    }
}
