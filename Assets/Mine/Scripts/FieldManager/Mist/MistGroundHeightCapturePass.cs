// ════════════════════════════════════════════════════════════
//  MistGroundHeightCapturePass — RenderGraph orthographic ground height capture
// ════════════════════════════════════════════════════════════
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Mine.Fields
{
    /// <summary>
    /// One orthographic cull, two opt-in material passes and independent depth buffers.
    /// A bridge writes obstacle height without replacing the terrain underneath.
    /// </summary>
    public sealed class MistGroundHeightCapturePass : ScriptableRenderPass
    {
        private static readonly int CaptureParamsId = Shader.PropertyToID("_MistCaptureParams");
        private static readonly ShaderTagId GroundTag = new ShaderTagId("GroundHeight");
        private static readonly ShaderTagId ObstacleTag = new ShaderTagId("ObstacleHeight");
        private RTHandle _obstacleTarget;

        private sealed class DepthPassData
        {
            public RendererListHandle rendererList;
        }

        private sealed class DecodePassData
        {
            public Material material;
            public TextureHandle depthTexture;
            public Vector4 captureParams;
        }

        private Material _decodeMaterial;
        private Vector4 _captureParams;

        public MistGroundHeightCapturePass(Material decodeMaterial)
        {
            _decodeMaterial = decodeMaterial;
            profilingSampler = new ProfilingSampler("Mist Ground Height Capture");
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
            requiresIntermediateTexture = false;
        }

        // ════════════════════════════════════════════════════════════
        //  Configure — update per-capture parameters before submission
        // ════════════════════════════════════════════════════════════
        public void Configure(Material decodeMaterial, RTHandle obstacleTarget, float cameraY, float nearClip, float farClip, float defaultGroundY)
        {
            _decodeMaterial = decodeMaterial;
            _obstacleTarget = obstacleTarget;
            _captureParams = new Vector4(cameraY, nearClip, farClip, defaultGroundY);
        }

        // ════════════════════════════════════════════════════════════
        //  RecordRenderGraph — height pass depth -> linear WorldY decode blit
        // ════════════════════════════════════════════════════════════
        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            if (_decodeMaterial == null)
                return;

            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            TextureHandle ground = resources.activeColorTexture;
            if (!ground.IsValid()) return;
            RecordHeight(graph, frameData, ground, GroundTag, "Mist Ground");
            if (_obstacleTarget != null)
                RecordHeight(graph, frameData, graph.ImportTexture(_obstacleTarget), ObstacleTag, "Mist Obstacle");
        }

        private void RecordHeight(RenderGraph graph, ContextContainer frameData, TextureHandle colorTarget,
            ShaderTagId tag, string label)
        {
            UniversalRenderingData renderingData = frameData.Get<UniversalRenderingData>();
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
            UniversalLightData lightData = frameData.Get<UniversalLightData>();

            RenderTextureDescriptor camDesc = cameraData.cameraTargetDescriptor;
            var depthDesc = new TextureDesc(camDesc.width, camDesc.height)
            {
                format = GraphicsFormat.D32_SFloat,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                clearBuffer = true,
                clearColor = Color.clear,
                msaaSamples = MSAASamples.None,
                name = label + " Capture Depth",
            };
            TextureHandle privateDepth = graph.CreateTexture(depthDesc);

            DrawingSettings drawSettings = RenderingUtils.CreateDrawingSettings(
                tag, renderingData, cameraData, lightData, SortingCriteria.CommonOpaque);
            drawSettings.perObjectData = PerObjectData.None;
            var filtering = new FilteringSettings(RenderQueueRange.all, -1);
            RendererListHandle list = graph.CreateRendererList(
                new RendererListParams(renderingData.cullResults, drawSettings, filtering));

            using (var builder = graph.AddRasterRenderPass<DepthPassData>(label + " Depth", out var data))
            {
                data.rendererList = list;
                builder.UseRendererList(list);
                builder.SetRenderAttachmentDepth(privateDepth, AccessFlags.Write);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (DepthPassData d, RasterGraphContext ctx) =>
                {
                    ctx.cmd.DrawRendererList(d.rendererList);
                });
            }

            using (var builder = graph.AddRasterRenderPass<DecodePassData>(label + " WorldY", out var data))
            {
                data.material = _decodeMaterial;
                data.depthTexture = privateDepth;
                data.captureParams = _captureParams;
                builder.UseTexture(privateDepth, AccessFlags.Read);
                builder.SetRenderAttachment(colorTarget, 0, AccessFlags.Write);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (DecodePassData d, RasterGraphContext ctx) =>
                {
                    d.material.SetVector(CaptureParamsId, d.captureParams);
                    Blitter.BlitTexture(ctx.cmd, d.depthTexture, new Vector4(1f, 1f, 0f, 0f), d.material, 0);
                });
            }
        }
    }
}
