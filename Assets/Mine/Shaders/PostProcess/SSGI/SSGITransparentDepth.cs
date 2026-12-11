// Read the camera-space occlusion depth produced by TransparentFeature.
using Mine.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

internal static class SSGITransparentDepth
{
    static readonly int DepthID = Shader.PropertyToID("_SSGITransparentDepth");

    public static TextureHandle Get(RenderGraph graph, ContextContainer frameData, TextureHandle opaqueDepth)
    {
        TextureHandle depth = TransparentFrameResources.Get(frameData).OcclusionDepth;
        if (!depth.IsValid() || !opaqueDepth.IsValid())
            return TextureHandle.nullHandle;

        var camera = frameData.Get<UniversalCameraData>();
        var target = camera.cameraTargetDescriptor;
        if (camera.camera.rect != new Rect(0f, 0f, 1f, 1f) || target.useDynamicScale)
            return TextureHandle.nullHandle;

        return MatchesTarget(graph.GetTextureDesc(opaqueDepth), target) &&
            MatchesTarget(graph.GetTextureDesc(depth), target)
            ? depth : TextureHandle.nullHandle;
    }

    static bool MatchesTarget(TextureDesc desc, RenderTextureDescriptor target) =>
        desc.sizeMode == TextureSizeMode.Explicit && desc.width == target.width && desc.height == target.height &&
        desc.dimension == TextureDimension.Tex2D && !desc.useDynamicScale && !desc.useDynamicScaleExplicit;

    public static void DeclareRead(IBaseRenderGraphBuilder builder, TextureHandle depth)
    {
        if (!depth.IsValid())
            return;
        builder.UseTexture(depth, AccessFlags.Read);
        builder.AllowGlobalStateModification(true);
    }

    public static void Bind(IBaseCommandBuffer cmd, TextureHandle depth)
    {
        if (depth.IsValid())
            cmd.SetGlobalTexture(DepthID, depth, RenderTextureSubElement.Depth);
    }
}
