// ════════════════════════════════════════════════════════════════
//  Transparent Feature — light-space transmission color and depth.
// ════════════════════════════════════════════════════════════════
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Mine.Rendering
{
    internal sealed class TransparentLightPass : ScriptableRenderPass
    {
        private static readonly ShaderTagId ShadowColorTag = new("TransparentShadowColor");
        private static readonly ShaderTagId ShadowDepthTag = new("TransparentShadowDepth");
        private static readonly ShaderTagId LightModeTag = new("LightMode");
        private static readonly int ShadowColorId = Shader.PropertyToID("_TransparentShadowColorTexture");
        private static readonly int ShadowDepthId = Shader.PropertyToID("_TransparentShadowDepthTexture");
        private static readonly int WorldToLightId = Shader.PropertyToID("_TransparentShadowWorldToLight");
        private static readonly int BoundsId = Shader.PropertyToID("_TransparentShadowParams");
        private static readonly int DepthParamsId = Shader.PropertyToID("_TransparentShadowDepth");

        private readonly TransparentFeature.ShadowSettings _settings;
        private bool _captureColor;
        private bool _captureDepth;

        sealed class PassData
        {
            public RendererListHandle list;
            public Matrix4x4 worldToLight;
            public Vector4 bounds;
            public Vector4 depthParams;
        }

        public TransparentLightPass(TransparentFeature.ShadowSettings settings)
        {
            _settings = settings;
            requiresIntermediateTexture = false;
        }

        public void Enqueue(ScriptableRenderer renderer, bool captureColor, bool captureDepth)
        {
            _captureColor = captureColor;
            _captureDepth = captureDepth;
            renderPassEvent = _settings.passEvent;
            renderer.EnqueuePass(this);
        }

        public override void OnCameraCleanup(CommandBuffer cmd)
            => cmd.SetGlobalVector(DepthParamsId, Vector4.zero);

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            UniversalLightData lightData = frameData.Get<UniversalLightData>();
            if (lightData.mainLightIndex < 0
                || lightData.mainLightIndex >= lightData.visibleLights.Length)
            {
                return;
            }

            Light mainLight = lightData.visibleLights[lightData.mainLightIndex].light;
            if (mainLight == null || mainLight.type != LightType.Directional)
            {
                return;
            }

            Matrix4x4 worldToLight = mainLight.transform.worldToLocalMatrix;
            if (!TryComputeBounds(worldToLight, _captureColor, _captureDepth,
                    out Vector2 center, out Vector2 size, out float minZ, out float maxZ))
            {
                return;
            }

            var resources = TransparentFrameResources.Get(frameData);
            var bounds = new Vector4(center.x, center.y, size.x, size.y);
            var depthParams = new Vector4(minZ, maxZ, _captureColor && _captureDepth ? 1f : 0f, _settings.depthBias);
            if (_captureColor)
                resources.ShadowColor = RecordShadow(graph, frameData, ShadowColorTag, ShadowColorId,
                    GraphicsFormat.R16G16B16A16_SFloat, "Transparent.ShadowColor", worldToLight, bounds, depthParams);
            if (_captureDepth)
                resources.ShadowDepth = RecordShadow(graph, frameData, ShadowDepthTag, ShadowDepthId,
                    GraphicsFormat.R16_SFloat, "Transparent.ShadowDepth", worldToLight, bounds, depthParams);
        }

        private TextureHandle RecordShadow(RenderGraph graph, ContextContainer frameData, ShaderTagId tag, int textureId,
            GraphicsFormat format, string name, Matrix4x4 worldToLight, Vector4 bounds, Vector4 depthParams)
        {
            var rendering = frameData.Get<UniversalRenderingData>();
            var camera = frameData.Get<UniversalCameraData>();
            var lights = frameData.Get<UniversalLightData>();
            var drawing = RenderingUtils.CreateDrawingSettings(tag, rendering, camera, lights, SortingCriteria.CommonOpaque);
            drawing.perObjectData = PerObjectData.None;

            var filtering = new FilteringSettings(RenderQueueRange.transparent, -1);
            var desc = new TextureDesc(_settings.resolution, _settings.resolution)
            {
                format = format,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                clearBuffer = true,
                clearColor = Color.white,
                msaaSamples = MSAASamples.None,
                name = name
            };
            TextureHandle texture = graph.CreateTexture(desc);
            using var builder = graph.AddRasterRenderPass<PassData>(name, out var passData);
            passData.list = graph.CreateRendererList(new RendererListParams(rendering.cullResults, drawing, filtering));
            passData.worldToLight = worldToLight;
            passData.bounds = bounds;
            passData.depthParams = depthParams;
            builder.UseRendererList(passData.list);
            builder.SetRenderAttachment(texture, 0, AccessFlags.Write);
            builder.AllowGlobalStateModification(true);
            builder.SetGlobalTextureAfterPass(texture, textureId);
            builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
            {
                context.cmd.SetGlobalMatrix(WorldToLightId, data.worldToLight);
                context.cmd.SetGlobalVector(BoundsId, data.bounds);
                context.cmd.SetGlobalVector(DepthParamsId, data.depthParams);
                context.cmd.DrawRendererList(data.list);
            });
            return texture;
        }

        // ════════════════════════════════════════════════════════
        //  TryComputeBounds — transparent capture-pass renderers → light-space XY/Z bounds.
        // ════════════════════════════════════════════════════════
        bool TryComputeBounds(Matrix4x4 worldToLight, bool includeColor, bool includeDepth,
            out Vector2 center, out Vector2 size, out float minZ, out float maxZ)
        {
            center = Vector2.zero;
            size = Vector2.zero;
            minZ = 0f;
            maxZ = 0f;

            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            minZ = float.MaxValue;
            maxZ = float.MinValue;
            bool found = false;

            Renderer[] renderers = Object.FindObjectsByType<Renderer>(
                FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            foreach (Renderer renderer in renderers)
            {
                if (renderer == null || !renderer.enabled
                    || !HasCapturePass(renderer, includeColor, includeDepth))
                    continue;

                Bounds bounds = renderer.bounds;
                Vector3 c = bounds.center;
                Vector3 e = bounds.extents;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = c + new Vector3(
                        (i & 1) == 0 ? -e.x : e.x,
                        (i & 2) == 0 ? -e.y : e.y,
                        (i & 4) == 0 ? -e.z : e.z);
                    Vector3 p = worldToLight.MultiplyPoint3x4(corner);
                    minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
                    minY = Mathf.Min(minY, p.y); maxY = Mathf.Max(maxY, p.y);
                    minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
                    found = true;
                }
            }

            if (!found)
                return false;

            center = new Vector2((minX + maxX) * 0.5f, (minY + maxY) * 0.5f);
            size = new Vector2(
                Mathf.Max(0.001f, (maxX - minX) * _settings.padding),
                Mathf.Max(0.001f, (maxY - minY) * _settings.padding));

            minZ -= _settings.depthPadding;
            maxZ += _settings.depthPadding;
            if (maxZ - minZ < 0.001f)
                maxZ = minZ + 0.001f;
            return true;
        }

        static bool HasCapturePass(Renderer renderer, bool includeColor, bool includeDepth)
        {
            Material[] materials = renderer.sharedMaterials;
            if (materials == null)
                return false;

            foreach (Material material in materials)
            {
                if (material == null || material.shader == null)
                    continue;
                int queue = material.renderQueue;
                if (queue < 2501 || queue > 5000)
                    continue;

                Shader shader = material.shader;
                int passCount = shader.passCount;
                for (int pass = 0; pass < passCount; ++pass)
                {
                    ShaderTagId tag = shader.FindPassTagValue(pass, LightModeTag);
                    if ((includeColor && tag.name == ShadowColorTag.name)
                        || (includeDepth && tag.name == ShadowDepthTag.name))
                        return true;
                }
            }
            return false;
        }
    }
}
