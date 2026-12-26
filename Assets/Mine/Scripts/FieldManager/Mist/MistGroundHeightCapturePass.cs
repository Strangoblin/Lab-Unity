// ════════════════════════════════════════════════════════════
//  MistGroundHeightCapturePass — RenderGraph orthographic ground height capture
// ════════════════════════════════════════════════════════════
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Mine.Fields
{
    /// <summary>
    /// Captures world-space ground elevation from a top-down orthographic camera into the camera's
    /// RFloat target texture without modifying shared UniversalRendererData assets.
    /// </summary>
    /// <remarks>
    /// Pass 1 renders DepthOnly across all queues for the configured ground layer mask into a
    /// private D32_SFloat attachment (supporting Mesh terrains, rocks, bridges, Layer 6 surfaces
    /// and Unity Terrain). Pass 2 linearly decodes orthographic depth to world-space Y into
    /// activeColorTexture. Scheduled at BeforeRenderingPostProcessing so it runs cleanly after
    /// IA_Renderer's InteractionFeature pass.
    /// </remarks>
    public sealed class MistGroundHeightCapturePass : ScriptableRenderPass
    {
        private static readonly int CaptureParamsId = Shader.PropertyToID("_MistCaptureParams");
        private static readonly List<ShaderTagId> DepthOnlyTags = new List<ShaderTagId>
        {
            new ShaderTagId("DepthOnly")
        };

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
        private LayerMask _layerMask = ~0;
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
        public void Configure(Material decodeMaterial, LayerMask layerMask, float cameraY, float nearClip, float farClip, float defaultGroundY)
        {
            _decodeMaterial = decodeMaterial;
            _layerMask = layerMask;
            _captureParams = new Vector4(cameraY, nearClip, farClip, defaultGroundY);
        }

        // ════════════════════════════════════════════════════════════
        //  RecordRenderGraph — DepthOnly prepass -> linear WorldY decode blit
        // ════════════════════════════════════════════════════════════
        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            if (_decodeMaterial == null)
                return;

            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            UniversalRenderingData renderingData = frameData.Get<UniversalRenderingData>();
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
            UniversalLightData lightData = frameData.Get<UniversalLightData>();

            TextureHandle colorTarget = resources.activeColorTexture;
            if (!colorTarget.IsValid())
                return;

            RenderTextureDescriptor camDesc = cameraData.cameraTargetDescriptor;
            var depthDesc = new TextureDesc(camDesc.width, camDesc.height)
            {
                format = GraphicsFormat.D32_SFloat,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                clearBuffer = true,
                clearColor = Color.clear,
                msaaSamples = MSAASamples.None,
                name = "_MistGroundCaptureDepth",
            };
            TextureHandle privateDepth = graph.CreateTexture(depthDesc);

            DrawingSettings drawSettings = RenderingUtils.CreateDrawingSettings(
                DepthOnlyTags, renderingData, cameraData, lightData, SortingCriteria.CommonOpaque);
            drawSettings.perObjectData = PerObjectData.None;
            var filtering = new FilteringSettings(RenderQueueRange.all, _layerMask);
            RendererListHandle list = graph.CreateRendererList(
                new RendererListParams(renderingData.cullResults, drawSettings, filtering));

            using (var builder = graph.AddRasterRenderPass<DepthPassData>("Mist Ground Depth", out var data))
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

            using (var builder = graph.AddRasterRenderPass<DecodePassData>("Mist Ground WorldY", out var data))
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
