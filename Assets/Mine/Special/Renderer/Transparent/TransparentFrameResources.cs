using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace Mine.Rendering
{
    /// <summary>Transparent textures valid for one camera's RenderGraph recording.</summary>
    public sealed class TransparentFrameResources : ContextItem
    {
        public TextureHandle ColorBeforeTransparents { get; internal set; }
        public TextureHandle DiffuseOccluderDepth { get; internal set; }
        public TextureHandle ViewTransmission { get; internal set; }
        public TextureHandle ShadowColor { get; internal set; }
        public TextureHandle ShadowDepth { get; internal set; }

        public static TransparentFrameResources Get(ContextContainer frameData)
            => frameData.GetOrCreate<TransparentFrameResources>();

        public override void Reset()
        {
            ColorBeforeTransparents = TextureHandle.nullHandle;
            DiffuseOccluderDepth = TextureHandle.nullHandle;
            ViewTransmission = TextureHandle.nullHandle;
            ShadowColor = TextureHandle.nullHandle;
            ShadowDepth = TextureHandle.nullHandle;
        }
    }
}
