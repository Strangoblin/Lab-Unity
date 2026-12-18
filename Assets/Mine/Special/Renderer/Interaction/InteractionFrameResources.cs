using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace Mine.Rendering
{
    /// <summary>Interaction capture textures valid for one camera's RenderGraph recording.
    /// Consumers declare them with <c>UseTexture</c>; invalid handles mean the capture channel is off.</summary>
    public sealed class InteractionFrameResources : ContextItem
    {
        public TextureHandle Depth { get; internal set; }
        public TextureHandle Normals { get; internal set; }

        public static InteractionFrameResources Get(ContextContainer frameData)
            => frameData.GetOrCreate<InteractionFrameResources>();

        public override void Reset()
        {
            Depth = TextureHandle.nullHandle;
            Normals = TextureHandle.nullHandle;
        }
    }
}
