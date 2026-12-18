// ════════════════════════════════════════════════════════════════
//  Interaction Feature — orthographic interaction-camera capture.
// ════════════════════════════════════════════════════════════════
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.Universal.Internal;

namespace Mine.Rendering
{
    /// <summary>
    /// Interaction pipeline: captures the orthographic interaction camera's colour (and optional
    /// depth / normals) restricted to configured layers. Colour carries the penetration depth
    /// written by <c>Interaction</c> passes.
    /// </summary>
    /// <remarks>
    /// Attach this feature to a dedicated <see cref="UniversalRendererData"/> whose own layer masks are
    /// all empty: URP then draws no opaques, transparents or prepasses of its own, and this feature owns
    /// the camera target. Depth is published as <c>_InteractionDepthTexture</c>, normals as
    /// <c>_CameraNormalTexture</c>, and both handles are also exposed on
    /// <see cref="InteractionFrameResources"/> for RenderGraph consumers. The colour pass
    /// clears the camera target to transparent black before drawing its own layer set.
    /// </remarks>
    public sealed class InteractionFeature : ScriptableRendererFeature
    {
        [System.Serializable]
        public sealed class Settings
        {
            [Header("Outputs")]
            [Tooltip("Capture objects declaring DepthOnly into _InteractionDepthTexture.")]
            public bool copyDepth = true;

            [Tooltip("Capture objects declaring Interaction into the camera colour target.")]
            public bool copyColor = true;

            [Tooltip("Capture objects declaring DepthNormals into _CameraNormalTexture.")]
            public bool copyNormal = false;

            [Header("Queue")]
            [Tooltip("Draw every queue and move the capture behind transparency instead of capturing opaque only.")]
            public bool transparentMode = false;
        }

        public Settings settings = new Settings();

        DepthCapturePass _depthPass;
        ColorCapturePass _colorPass;

        public override void Create()
        {
            _depthPass = new DepthCapturePass(settings);
            _colorPass = new ColorCapturePass(settings);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (_depthPass == null || _colorPass == null)
                return;

            CameraData camera = renderingData.cameraData;
            // Overlay cameras share the base camera's target; clearing it here would erase the frame.
            if (camera.renderType == CameraRenderType.Overlay)
                return;

            if (!settings.copyDepth && !settings.copyColor && !settings.copyNormal)
                return;

            if (settings.copyDepth || settings.copyNormal)
            {
                _depthPass.renderPassEvent = settings.transparentMode
                    ? RenderPassEvent.AfterRenderingTransparents
                    : RenderPassEvent.BeforeRenderingPrePasses;
                renderer.EnqueuePass(_depthPass);
            }

            if (settings.copyColor)
            {
                // 非 transparentMode 时颜色捕获要排在透明深度合并之后：那一步才把水面
                // （透明队列）的深度并进 _CameraDepthTexture，捕获 Pass 要拿它当参照面。
                _colorPass.renderPassEvent = settings.transparentMode
                    ? RenderPassEvent.BeforeRenderingTransparents
                    : RenderPassEvent.AfterRenderingTransparents;
                renderer.EnqueuePass(_colorPass);
            }
        }

        protected override void Dispose(bool disposing)
        {
            _depthPass = null;
            _colorPass = null;
        }

        // ════════════════════════════════════════════════════════════
        //  Shared helpers
        // ════════════════════════════════════════════════════════════

        static RendererListHandle CreateList(RenderGraph graph, UniversalRenderingData renderingData,
            UniversalCameraData cameraData, UniversalLightData lightData, List<ShaderTagId> tags,
            RenderQueueRange queue, SortingCriteria sorting)
        {
            DrawingSettings drawSettings = RenderingUtils.CreateDrawingSettings(tags, renderingData,
                cameraData, lightData, sorting);
            drawSettings.perObjectData = PerObjectData.None;

            var filtering = new FilteringSettings(queue, -1);
            var parameters = new RendererListParams(renderingData.cullResults, drawSettings, filtering);
            return graph.CreateRendererList(parameters);
        }

        static TextureDesc CreateDepthDesc(UniversalCameraData cameraData, string name)
        {
            RenderTextureDescriptor cameraDesc = cameraData.cameraTargetDescriptor;
            return new TextureDesc(cameraDesc.width, cameraDesc.height)
            {
                format = GraphicsFormat.D32_SFloat_S8_UInt,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                clearBuffer = true,
                clearColor = Color.black,
                msaaSamples = MSAASamples.None,
                name = name,
            };
        }

        // ════════════════════════════════════════════════════════════
        //  Depth / normal capture — the legacy depth and depth-normal prepasses.
        // ════════════════════════════════════════════════════════════
        sealed class DepthCapturePass : ScriptableRenderPass
        {
            internal static readonly int InteractionDepthId = Shader.PropertyToID("_InteractionDepthTexture");
            static readonly int CameraNormalId = Shader.PropertyToID("_CameraNormalTexture");

            static readonly List<ShaderTagId> DepthOnlyTags = new() { new ShaderTagId("DepthOnly") };
            static readonly List<ShaderTagId> DepthNormalTags = new()
            {
                new ShaderTagId("DepthNormals"), new ShaderTagId("DepthNormalsOnly")
            };

            readonly Settings _settings;

            sealed class PassData
            {
                public RendererListHandle list;
            }

            public DepthCapturePass(Settings settings)
            {
                _settings = settings;
                profilingSampler = new ProfilingSampler("Interaction Depth");
                // Only private textures are written; the camera colour target is untouched.
                requiresIntermediateTexture = false;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                UniversalRenderingData renderingData = frameData.Get<UniversalRenderingData>();
                UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
                UniversalLightData lightData = frameData.Get<UniversalLightData>();

                RenderQueueRange queue = _settings.transparentMode
                    ? RenderQueueRange.all
                    : RenderQueueRange.opaque;

                InteractionFrameResources output = InteractionFrameResources.Get(frameData);
                output.Depth = _settings.copyDepth
                    ? RecordDepth(graph, renderingData, cameraData, lightData, queue)
                    : TextureHandle.nullHandle;
                output.Normals = _settings.copyNormal
                    ? RecordNormals(graph, renderingData, cameraData, lightData, queue)
                    : TextureHandle.nullHandle;
            }

            TextureHandle RecordDepth(RenderGraph graph, UniversalRenderingData renderingData,
                UniversalCameraData cameraData, UniversalLightData lightData, RenderQueueRange queue)
            {
                TextureHandle depth = graph.CreateTexture(CreateDepthDesc(cameraData, "_InteractionDepthTexture"));
                RendererListHandle list = CreateList(graph, renderingData, cameraData, lightData, DepthOnlyTags,
                    queue, cameraData.defaultOpaqueSortFlags);

                using var builder = graph.AddRasterRenderPass<PassData>("Interaction Depth",
                    out PassData passData, profilingSampler);
                passData.list = list;
                builder.UseRendererList(list);

                builder.SetRenderAttachmentDepth(depth, AccessFlags.Write);
                builder.SetGlobalTextureAfterPass(depth, InteractionDepthId);

                // The global is consumed outside this graph, so an empty or colour-only capture
                // must still produce a cleared texture.
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc((PassData data, RasterGraphContext context) =>
                    context.cmd.DrawRendererList(data.list));
                return depth;
            }

            TextureHandle RecordNormals(RenderGraph graph, UniversalRenderingData renderingData,
                UniversalCameraData cameraData, UniversalLightData lightData, RenderQueueRange queue)
            {
                RenderTextureDescriptor cameraDesc = cameraData.cameraTargetDescriptor;
                var desc = new TextureDesc(cameraDesc.width, cameraDesc.height)
                {
                    format = DepthNormalOnlyPass.GetGraphicsFormat(),
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    clearBuffer = true,
                    clearColor = Color.black,
                    msaaSamples = MSAASamples.None,
                    name = "_CameraNormalTexture",
                };
                TextureHandle normals = graph.CreateTexture(desc);
                // Private depth: the normal layer set must not overwrite the published depth capture.
                TextureHandle depth = graph.CreateTexture(CreateDepthDesc(cameraData, "_CameraNormalDepth"));

                RendererListHandle list = CreateList(graph, renderingData, cameraData, lightData, DepthNormalTags,
                    queue, cameraData.defaultOpaqueSortFlags);

                using var builder = graph.AddRasterRenderPass<PassData>("Interaction Normals",
                    out PassData passData, profilingSampler);
                passData.list = list;
                builder.UseRendererList(list);

                builder.SetRenderAttachment(normals, 0, AccessFlags.Write);
                builder.SetRenderAttachmentDepth(depth, AccessFlags.Write);
                builder.SetGlobalTextureAfterPass(normals, CameraNormalId);

                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc((PassData data, RasterGraphContext context) =>
                    context.cmd.DrawRendererList(data.list));
                return normals;
            }
        }

        // ════════════════════════════════════════════════════════════
        //  Colour capture — clears the camera target, draws the colour layer set.
        // ════════════════════════════════════════════════════════════
        sealed class ColorCapturePass : ScriptableRenderPass
        {
            static readonly int CameraDepthTextureId = Shader.PropertyToID("_CameraDepthTexture");

            static readonly List<ShaderTagId> ForwardTags = new()
            {
                new ShaderTagId("Interaction"),
            };

            readonly Settings _settings;

            sealed class PassData
            {
                public RendererListHandle list;
                public TextureHandle cameraDepth;
            }

            public ColorCapturePass(Settings settings)
            {
                _settings = settings;
                profilingSampler = new ProfilingSampler("Interaction Color");
                requiresIntermediateTexture = false;
                // The capture material samples _CameraDepthTexture, so this pass must request
                // depth itself instead of relying on another feature or the renderer asset.
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                UniversalRenderingData renderingData = frameData.Get<UniversalRenderingData>();
                UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
                UniversalLightData lightData = frameData.Get<UniversalLightData>();

                if (!resources.activeColorTexture.IsValid())
                    return;

                TextureHandle cameraDepth = resources.cameraDepthTexture;
                RenderQueueRange queue = _settings.transparentMode
                    ? RenderQueueRange.transparent
                    : RenderQueueRange.opaque;
                SortingCriteria sorting = _settings.transparentMode
                    ? SortingCriteria.CommonTransparent
                    : cameraData.defaultOpaqueSortFlags;

                RendererListHandle list = CreateList(graph, renderingData, cameraData, lightData, ForwardTags,
                    queue, sorting);

                using var builder = graph.AddRasterRenderPass<PassData>("Interaction Color",
                    out PassData passData, profilingSampler);
                passData.list = list;
                passData.cameraDepth = cameraDepth;
                builder.UseRendererList(list);

                builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.Write);
                // 参照面深度来自 URP 的 _CameraDepthTexture 句柄：TransparentDepthMergeFeature
                // 会先把透明表面（水面）合并进去。直接 UseTexture 这个句柄建立唯一依赖，
                // 不再依赖之前某个 Pass 是否注册了同名全局。copyDepth 关掉时这个句柄是相机
                // 自己的深度纹理（Renderer 用 CopyDepthMode.ForcePrepass），此时**不能**再
                // 把 activeDepthTexture 挂成本 Pass 的深度附件——同一个资源不能既当附件又
                // 当纹理采样。深度附件原本只为交互物的 stencil 服务，本管线里没有 stencil 读者。
                if (_settings.copyDepth && resources.activeDepthTexture.IsValid())
                    builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.ReadWrite);
                if (cameraDepth.IsValid())
                    builder.UseTexture(cameraDepth, AccessFlags.Read);

                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc((PassData data, RasterGraphContext context) =>
                {
                    context.cmd.ClearRenderTarget(RTClearFlags.Color, Color.clear, 1f, 0);
                    if (data.cameraDepth.IsValid())
                        context.cmd.SetGlobalTexture(CameraDepthTextureId, data.cameraDepth);
                    context.cmd.DrawRendererList(data.list);
                });
            }
        }
    }
}
