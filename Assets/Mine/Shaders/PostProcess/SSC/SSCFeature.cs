// ════════════════════════════════════════════════════════════
//  SSC Feature — screen space clouds
// ════════════════════════════════════════════════════════════
using Mine.Rendering;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;
using UnityEngine.Serialization;

/// <summary>
/// 屏幕空间云（SSC）：低分辨率 ray march 生成密度/散射缓冲，再与相机颜色合成。
/// 噪声固定使用 2D 循环纹理的 R 通道，不再保留 3D / RG 噪声分支。
/// </summary>
/// <remarks>
/// 渲染流：XZ 列密度与邻域高度 → Ray March → 云缓冲（并导出 `_SSCCloudTexture` 全局，A 通道为覆盖率）；
/// Composite → 新颜色目标；最后把新目标接回 cameraColor。两段 Pass 分别调度，
/// Ray March 可早于其它后处理，供 MaskRBR 等消费者扣除云区。两段 Pass 都通过
/// RenderGraph 的 TextureHandle 声明依赖，不创建额外的主色拷贝。
/// </remarks>
public sealed class SSCFeature : ScriptableRendererFeature
{
    public enum RayCount
    {
        COUNT64,
        COUNT128,
        COUNT256,
        COUNT32 = 3
    }

    public enum Quality
    {
        [InspectorName("Low")] Low,
        [InspectorName("Medium")] Medium,
        [InspectorName("High")] High
    }

    public readonly struct Tier
    {
        public readonly RayCount rayCount;
        public readonly int downsample;

        // RayCount preserves the serialized enum indices, not the number of samples.
        public int Steps => rayCount switch
        {
            RayCount.COUNT32 => 32,
            RayCount.COUNT64 => 64,
            RayCount.COUNT128 => 128,
            RayCount.COUNT256 => 256,
            _ => 64
        };

        public Tier(RayCount rayCount, int downsample)
        {
            this.rayCount = rayCount;
            this.downsample = downsample;
        }
    }

    public static Tier GetTier(Quality quality)
    {
        switch (quality)
        {
            case Quality.Low: return new Tier(RayCount.COUNT32, 3);
            case Quality.High: return new Tier(RayCount.COUNT128, 1);
            default: return new Tier(RayCount.COUNT64, 2);
        }
    }

    // 云缓冲的 A 通道是覆盖率；消费者（MaskRBR）按 (1 - coverage) 扣除源遮罩。
    public static readonly int CloudTextureID = Shader.PropertyToID("_SSCCloudTexture");

    // 本次相机是否已记录 Ray March。消费者在 RecordRenderGraph 中读取，
    // 仅在为 true 时声明全局纹理依赖，避免 SSC 关闭时 UseGlobalTexture 抛异常。
    public static bool CloudOcclusionReady { get; private set; }

    // 本相机 SSC 的产出／写入时刻，供消费者校验偏序；SSC 未启用时为 null。
    // 一个 Feature 有两段时间，passEvent 这种单值字段表达不了，故单独发布。
    public static RenderPassEvent? CloudBufferEvent { get; private set; }
    public static RenderPassEvent? CloudCompositeEvent { get; private set; }

    // 本相机 SSC 云层几何与纹理尺寸，供 SpecularGI 做有限高度视差反射。
    public static Vector4 CloudCenterAndMiddle { get; private set; }
    public static Vector4 CloudSize { get; private set; }
    public static Vector4 CloudTextureSize { get; private set; }
    public static bool CloudDebugActive { get; private set; }
    public static bool CloudComposited { get; private set; }

    static SSCFeature()
    {
        RenderPipelineManager.beginCameraRendering += ResetCloudOcclusion;
    }

    static void ResetCloudOcclusion(ScriptableRenderContext context, Camera camera)
    {
        CloudOcclusionReady = false;
        CloudBufferEvent = null;
        CloudCompositeEvent = null;
        CloudCenterAndMiddle = Vector4.zero;
        CloudSize = Vector4.zero;
        CloudTextureSize = Vector4.zero;
        CloudDebugActive = false;
        CloudComposited = false;
    }

    [System.Serializable]
    public sealed class Settings : ISerializationCallbackReceiver
    {
        [Header("Technical")]
        public Shader sscShader;

        [Header("Performance")]
        public Quality quality = Quality.Medium;
        [Tooltip("Steps per cloud layer. Zero follows Quality (32 / 64 / 128).")]
        [Min(0)] public int stepCount;

        [Header("Artistic")]
        [Tooltip("Carve fine detail into the cloud surface. Zero disables erosion. Requires at least 3 texture taps.")]
        [Range(0f, 1f)] public float edgeErosion = 0.55f;
        [Tooltip("Blend from a single light probe (0) to four probes (1). Any positive value adds three samples along the light ray.")]
        [Range(0f, 1f)] public float fourPointShadow = 1f;

        [Space(6)]
        [FormerlySerializedAs("baseColorA")] public Color layer1BaseColorA = Color.white;
        [FormerlySerializedAs("baseColorB")] public Color layer1BaseColorB = Color.black;
        [Tooltip("HG anisotropy: higher values concentrate direct light into the forward lobe.")]
        [FormerlySerializedAs("phaseG")] [Range(-1f, 1f)] public float layer1PhaseG = 0.8f;
        [Tooltip("Additive isotropic HG0 lobe used to approximate cloud multiple scattering.")]
        [FormerlySerializedAs("secondaryScattering")] [Range(0f, 2f)] public float layer1SecondaryScattering = 1.0f;
        [FormerlySerializedAs("ambientIntensity")] [Range(0f, 2f)] public float layer1AmbientIntensity = 1.0f;
        [Tooltip("Light probe offset along the light direction, in world units.")]
        [FormerlySerializedAs("lightDistance")] [Range(0f, 10f)] public float layer1LightDistance = 10.0f;
        [Tooltip("Beer-Lambert extinction length: optical depth = density * march step / softness.")]
        [FormerlySerializedAs("softness")] [Range(0f, 10f)] public float layer1Softness = 8.0f;

        [Space(6)]
        public Color layer2BaseColorA = Color.white;
        public Color layer2BaseColorB = Color.black;
        [Range(-1f, 1f)] public float layer2PhaseG = 0.8f;
        [Range(0f, 2f)] public float layer2SecondaryScattering = 1.0f;
        [Range(0f, 2f)] public float layer2AmbientIntensity = 1.0f;
        [Tooltip("Light probe offset along the light direction, in world units.")]
        [Range(0f, 10f)] public float layer2LightDistance = 10.0f;
        [Tooltip("Beer-Lambert extinction length: optical depth = density * march step / softness.")]
        [Range(0f, 10f)] public float layer2Softness = 8.0f;

        [Header("Texture")]
        [Tooltip("Maximum density bands for both layers. A single tap uses only the base texture.")]
        [Range(1, 5)] public int textureTaps = 5;
        [FormerlySerializedAs("mainTex2D")] public Texture2D layer1Tex;
        [FormerlySerializedAs("scale")] [Range(0f, 100.0f)] public float layer1Scale = 1.0f;
        [FormerlySerializedAs("speed")] [Range(0f, 100.0f)] public float layer1Speed = 1.0f;
        [FormerlySerializedAs("rotation")] [Range(0f, 360.0f)] public float layer1Rotation = 0.0f;
        [FormerlySerializedAs("layer1Sparsity"), Tooltip(VolumeScroll.DensityOffsetTip), Range(0f, 1f)] public float layer1DensityOffset = VolumeScroll.DefaultDensityOffset;
        [FormerlySerializedAs("layer1Fluidity"), Tooltip(VolumeScroll.SpeedOffsetTip), Range(0f, 2f)] public float layer1SpeedOffset = VolumeScroll.DefaultSpeedOffset;
        [FormerlySerializedAs("layer1DirectionAngle"), Tooltip(VolumeScroll.DirectionOffsetTip), Range(0f, 180f)] public float layer1DirectionOffset;
        [FormerlySerializedAs("threshold")] [Range(0f, 1f)] public float layer1Threshold = 0.2f;

        [Space(6)]
        public Texture2D layer2Tex;
        [Range(0f, 100.0f)] public float layer2Scale = 2.7f;
        [Range(0f, 100.0f)] public float layer2Speed = 1.25f;
        [Range(0f, 360.0f)] public float layer2Rotation = 118.0f;
        [FormerlySerializedAs("layer2Sparsity"), Tooltip(VolumeScroll.DensityOffsetTip), Range(0f, 1f)] public float layer2DensityOffset = VolumeScroll.DefaultDensityOffset;
        [FormerlySerializedAs("layer2Fluidity"), Tooltip(VolumeScroll.SpeedOffsetTip), Range(0f, 2f)] public float layer2SpeedOffset = VolumeScroll.DefaultSpeedOffset;
        [FormerlySerializedAs("layer2DirectionAngle"), Tooltip(VolumeScroll.DirectionOffsetTip), Range(0f, 180f)] public float layer2DirectionOffset;
        [Range(0f, 1f)] public float layer2Threshold = 0.26f;

        [SerializeField, HideInInspector, FormerlySerializedAs("downsample")]
        int _legacyDownsample = -1;
        [SerializeField, HideInInspector] RayCount _customRayCount = RayCount.COUNT64;
        [SerializeField, HideInInspector] int _customDownsample = 2;
        [SerializeField, HideInInspector] bool _preserveCustomBudget;
        [SerializeField, HideInInspector] Quality _customBudgetQuality = Quality.Medium;

        [Header("Volume")]
        [Range(0f, 100.0f)] public float layer1Height = 100.0f;
        [Tooltip("World XZ center. The texture moves with this layer.")]
        public Vector2 layer1AnchorXZ;
        [Tooltip("Fade width relative to the horizontal radius.")]
        [Range(0f, 1f)] public float layer1EdgeFade = 0.5f;
        [FormerlySerializedAs("thickness")] [Range(0f, 1.0f)] public float layer1Thickness = 0.5f;
        [Tooltip("Fixed density peak within the layer bounds. Local cloud thickness contracts around this height.")]
        [FormerlySerializedAs("middle")] [Range(0f, 1f)] public float layer1Middle = 0.5f;
        [FormerlySerializedAs("size")] public Vector3 layer1Size = new Vector3(100, 50, 100);

        [Space(6)]
        public bool layer2Enabled = true;
        [Range(0f, 100.0f)] public float layer2Height = 67.0f;
        [Tooltip("World XZ center. The texture moves with this layer.")]
        public Vector2 layer2AnchorXZ;
        [Tooltip("Fade width relative to the horizontal radius.")]
        [Range(0f, 1f)] public float layer2EdgeFade = 0.5f;
        [Range(0f, 1.0f)] public float layer2Thickness = 0.42f;
        [Tooltip("Fixed density peak within the layer bounds. Local cloud thickness contracts around this height.")]
        [Range(0f, 1f)] public float layer2Middle = 0.38f;
        public Vector3 layer2Size = new Vector3(640, 12, 640);

        [Header("Event")]
        [Tooltip("When the cloud buffer is produced and exported as _SSCCloudTexture. Consumers such as MaskRBR must run later than this.")]
        [FormerlySerializedAs("rayMarchEvent")]
        public RenderPassEvent cloudBufferEvent = RenderPassEvent.AfterRenderingOpaques;
        [Tooltip("When SSC writes the composited color back to the camera. Keep it after every consumer of the cloud buffer, otherwise rays are added on top of the clouds.")]
        [FormerlySerializedAs("passEvent")]
        public RenderPassEvent compositeEvent = RenderPassEvent.AfterRenderingTransparents;

        [Header("Debug")]
        [FormerlySerializedAs("SSCFeature")]
        [Tooltip("true = 直接输出 SSC 云缓冲，跳过场景合成。")]
        public bool showSSC = false;

        public Tier Budget
        {
            get
            {
                if (_preserveCustomBudget)
                {
                    if (quality == _customBudgetQuality)
                        return new Tier(_customRayCount, Mathf.Clamp(_customDownsample, 0, 4));

                    _preserveCustomBudget = false;
                    _customBudgetQuality = quality;
                }

                return GetTier(quality);
            }
        }

        // 兼容旧脚本的预算组合。显式正整数步数优先于档位。
        public RayCount rayCount
        {
            get => Budget.rayCount;
            set => SetBudget(value, downsample);
        }

        public int downsample
        {
            get => Budget.downsample;
            set => SetBudget(rayCount, value);
        }

        public void SetBudget(RayCount rays, int shift)
        {
            _customRayCount = rays;
            _customDownsample = shift;
            for (int i = (int)Quality.Low; i <= (int)Quality.High; i++)
            {
                Tier tier = GetTier((Quality)i);
                if (tier.rayCount != rays || tier.downsample != shift) continue;
                quality = (Quality)i;
                _customBudgetQuality = quality;
                _preserveCustomBudget = false;
                return;
            }

            _customBudgetQuality = quality;
            _preserveCustomBudget = true;
        }

        public void OnBeforeSerialize() { }

        public void OnAfterDeserialize()
        {
            if ((int)quality < (int)Quality.Low || quality > Quality.High)
                quality = Quality.Medium;

            if (_legacyDownsample < 0) return;

            Quality migrated = _legacyDownsample >= 3 ? Quality.Low
                : _legacyDownsample <= 1 ? Quality.High
                : Quality.Medium;
            quality = migrated;
            _customBudgetQuality = quality;
            _preserveCustomBudget = false;
            _legacyDownsample = -1;
        }

        internal static readonly int CountID = Shader.PropertyToID("_Count");
        internal static readonly int TextureTapsID = Shader.PropertyToID("_TextureTaps");
        internal static readonly int AnchorsID = Shader.PropertyToID("_CloudAnchors");
        internal static readonly int EdgeFadeID = Shader.PropertyToID("_CloudEdgeFade");
        internal static readonly int BoundsCenterID = Shader.PropertyToID("_CloudBoundsCenter");
        internal static readonly int BoundsSizeID = Shader.PropertyToID("_CloudBoundsSize");
        internal static readonly int BaseColorAID = Shader.PropertyToID("_BaseColorA");
        internal static readonly int BaseColorBID = Shader.PropertyToID("_BaseColorB");
        internal static readonly int BaseColor2AID = Shader.PropertyToID("_BaseColor2A");
        internal static readonly int BaseColor2BID = Shader.PropertyToID("_BaseColor2B");
        internal static readonly int Cloud2ParamAID = Shader.PropertyToID("_Cloud2ParamA");
        internal static readonly int Cloud2ParamBID = Shader.PropertyToID("_Cloud2ParamB");
        internal static readonly int Cloud2MiddleID = Shader.PropertyToID("_Cloud2Middle");
        internal static readonly int Cloud2ThresholdID = Shader.PropertyToID("_Cloud2Threshold");
        internal static readonly int Cloud2PhaseGID = Shader.PropertyToID("_Cloud2PhaseG");
        internal static readonly int Cloud2SecondaryScatteringID = Shader.PropertyToID("_Cloud2SecondaryScattering");
        internal static readonly int Cloud2AmbientIntensityID = Shader.PropertyToID("_Cloud2AmbientIntensity");
        internal static readonly int Cloud2EnabledID = Shader.PropertyToID("_Cloud2Enabled");
        internal static readonly int Scroll1AID = Shader.PropertyToID("_Scroll1A");
        internal static readonly int Scroll1BID = Shader.PropertyToID("_Scroll1B");
        internal static readonly int Scroll1CID = Shader.PropertyToID("_Scroll1C");
        internal static readonly int Scroll2AID = Shader.PropertyToID("_Scroll2A");
        internal static readonly int Scroll2BID = Shader.PropertyToID("_Scroll2B");
        internal static readonly int Scroll2CID = Shader.PropertyToID("_Scroll2C");
        internal static readonly int MainTex2DID = Shader.PropertyToID("_MainTex2D");
        internal static readonly int Layer2TexID = Shader.PropertyToID("_Layer2Tex");
        internal static readonly int ParamAID = Shader.PropertyToID("_CloudParamA");
        internal static readonly int ParamBID = Shader.PropertyToID("_CloudParamB");
        internal static readonly int CloudMiddleID = Shader.PropertyToID("_CloudMiddle");
        internal static readonly int CloudThresholdID = Shader.PropertyToID("_CloudThreshold");
        internal static readonly int PhaseGID = Shader.PropertyToID("_PhaseG");
        internal static readonly int SecondaryScatteringID = Shader.PropertyToID("_SecondaryScattering");
        internal static readonly int AmbientIntensityID = Shader.PropertyToID("_AmbientIntensity");
        internal static readonly int LightDistanceID = Shader.PropertyToID("_LightDistance");
        internal static readonly int SoftnessID = Shader.PropertyToID("_Softness");
        internal static readonly int Cloud2LightDistanceID = Shader.PropertyToID("_Cloud2LightDistance");
        internal static readonly int Cloud2SoftnessID = Shader.PropertyToID("_Cloud2Softness");
        internal static readonly int SSCTexID = Shader.PropertyToID("_SSCTex");
        internal static readonly int ColumnsID = Shader.PropertyToID("_SSCColumns");
        internal static readonly int ErosionID = Shader.PropertyToID("_SSCErosion");
        internal static readonly int EdgeErosionID = Shader.PropertyToID("_EdgeErosion");
        internal static readonly int FourPointShadowID = Shader.PropertyToID("_FourPointShadow");
        internal static readonly int TextureSizeID = Shader.PropertyToID("_SSCTextureSize");
        internal static readonly int DownsampleID = Shader.PropertyToID("_SSCDownsample");
    }

    // Ray March 与 Composite 之间共享本帧的云缓冲与尺寸；TextureHandle 只在同一张图中有效。
    sealed class FrameState
    {
        public TextureHandle cloudTexture;
        public TextureHandle columns;
        public TextureHandle erosion;
        public Vector4 textureSize;
        public int downsample;
    }

    // ════════════════════════════════════════════════════════════
    //  Ray March — 低分辨率云缓冲，导出覆盖率全局
    // ════════════════════════════════════════════════════════════
    sealed class RayMarchPass : ScriptableRenderPass
    {
        sealed class PassData
        {
            public Material material;
            public TextureHandle source;
            public TextureHandle cloudRT;
            public TextureHandle columns;
            public TextureHandle erosion;
        }

        sealed class ColumnPassData
        {
            public Material material;
        }

        const int RayMarchPassIndex = 0;
        const int ColumnPassIndex = 2;
        const int BlurXPassIndex = 3;
        const int BlurZPassIndex = 4;

        readonly Settings _settings;
        readonly Material _material;
        readonly FrameState _state;

        public RayMarchPass(Settings settings, Material material, FrameState state)
        {
            _settings = settings;
            _material = material;
            _state = state;
            renderPassEvent = settings.cloudBufferEvent;
            requiresIntermediateTexture = true;
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();

            _state.cloudTexture = default;
            TextureHandle source = resources.activeColorTexture;
            if (!source.IsValid() || _material == null) return;

            Tier tier = _settings.Budget;
            Bounds bounds = ComputeUnionBounds(_settings);
            ConfigureMaterial(tier, bounds);
            _state.columns = BuildColumns(graph);

            RenderTextureDescriptor desc = cameraData.cameraTargetDescriptor;
            desc.depthBufferBits = 0;
            desc.msaaSamples = 1;
            desc.bindMS = false;
            desc.useMipMap = false;
            desc.autoGenerateMips = false;

            int shift = tier.downsample;
            RenderTextureDescriptor cloudDesc = desc;
            cloudDesc.width = Mathf.Max(1, desc.width >> shift);
            cloudDesc.height = Mathf.Max(1, desc.height >> shift);
            // 云 RGB 是预乘辐亮度，A 是覆盖率；相机 HDR 格式可能没有 alpha。
            cloudDesc.graphicsFormat = GraphicsFormat.R16G16B16A16_SFloat;
            _state.textureSize = new Vector4(
                1f / cloudDesc.width, 1f / cloudDesc.height, cloudDesc.width, cloudDesc.height);
            _state.downsample = shift;

            TextureHandle cloudRT = UniversalRenderer.CreateRenderGraphTexture(
                graph, cloudDesc, "_SSCCloudRT", false, FilterMode.Bilinear);

            TextureHandle depth = resources.cameraDepthTexture;
            AddRayMarchPass(graph, source, cloudRT, depth);
            _state.cloudTexture = cloudRT;
            CloudOcclusionReady = true;
            CloudCenterAndMiddle = new Vector4(bounds.center.x, bounds.center.y, bounds.center.z, Mathf.Clamp01(_settings.layer1Middle));
            CloudSize = bounds.size;
            CloudTextureSize = _state.textureSize;
            CloudDebugActive = _settings.showSSC;
        }

        // 两层分别映射自己的 XZ 范围，共用同一张纹理。分辨率只随世界尺寸变化。
        TextureHandle BuildColumns(RenderGraph graph)
        {
            Vector3 first = _settings.layer1Size;
            Vector3 second = _settings.layer2Enabled ? _settings.layer2Size : Vector3.zero;
            static int Pixels(float a, float b) =>
                Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(Mathf.Abs(a), Mathf.Abs(b)) * 2f), 64, 1024);
            var desc = new TextureDesc(Pixels(first.x, second.x), Pixels(first.z, second.z))
            {
                format = GraphicsFormat.R16G16B16A16_SFloat,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = "SSC Column Density"
            };
            TextureHandle raw = graph.CreateTexture(desc);
            desc.name = "SSC Columns X";
            TextureHandle horizontal = graph.CreateTexture(desc);
            desc.name = "SSC Columns XZ";
            TextureHandle columns = graph.CreateTexture(desc);
            // 两层各用一个通道保存侵蚀细节，不经过高度滤波。
            desc.name = "SSC Erosion";
            desc.format = GraphicsFormat.R16G16_SFloat;
            _state.erosion = graph.CreateTexture(desc);
            using (var builder = graph.AddRasterRenderPass<ColumnPassData>("SSC Column Density", out var pass))
            {
                pass.material = _material;
                builder.SetRenderAttachment(raw, 0, AccessFlags.WriteAll);
                builder.SetRenderAttachment(_state.erosion, 1, AccessFlags.WriteAll);
                builder.SetRenderFunc(static (ColumnPassData data, RasterGraphContext context) =>
                    Blitter.BlitTexture(context.cmd, new Vector4(1, 1, 0, 0), data.material, ColumnPassIndex));
            }
            graph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(raw, horizontal, _material, BlurXPassIndex),
                passName: "SSC Height X");
            graph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(horizontal, columns, _material, BlurZPassIndex),
                passName: "SSC Height Z");
            return columns;
        }

        void AddRayMarchPass(RenderGraph graph, TextureHandle source, TextureHandle cloudRT, TextureHandle depth)
        {
            using (var builder = graph.AddUnsafePass<PassData>("SSC Ray March", out var passData))
            {
                passData.material = _material;
                passData.source = source;
                passData.cloudRT = cloudRT;
                passData.columns = _state.columns;
                passData.erosion = _state.erosion;

                builder.UseTexture(source, AccessFlags.Read);
                builder.UseTexture(passData.columns, AccessFlags.Read);
                builder.UseTexture(passData.erosion, AccessFlags.Read);
                if (depth.IsValid()) builder.UseTexture(depth, AccessFlags.Read);
                builder.UseTexture(cloudRT, AccessFlags.Write);
                builder.SetGlobalTextureAfterPass(cloudRT, CloudTextureID);
                builder.AllowPassCulling(false);

                builder.SetRenderFunc((PassData data, UnsafeGraphContext context) =>
                {
                    CommandBuffer cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                    cmd.SetGlobalTexture(Settings.ColumnsID, data.columns);
                    cmd.SetGlobalTexture(Settings.ErosionID, data.erosion);
                    Blitter.BlitCameraTexture(cmd, data.source, data.cloudRT, data.material, RayMarchPassIndex);
                });
            }
        }

        static Bounds ComputeUnionBounds(Settings settings)
        {
            static Bounds LayerBounds(Vector2 anchor, float height, Vector3 size)
            {
                var extent = new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z));
                return new Bounds(new Vector3(anchor.x, height, anchor.y), Vector3.Max(extent, Vector3.one * 1e-6f));
            }

            Bounds bounds = LayerBounds(settings.layer1AnchorXZ, settings.layer1Height, settings.layer1Size);
            if (settings.layer2Enabled)
                bounds.Encapsulate(LayerBounds(settings.layer2AnchorXZ, settings.layer2Height, settings.layer2Size));
            return bounds;
        }

        void ComputeScrollPhaseVectors(out Vector4 s1A, out Vector4 s1B, out Vector4 s1C,
            out Vector4 s2A, out Vector4 s2B, out Vector4 s2C)
        {
            double time = Time.realtimeSinceStartupAsDouble;
            VolumeScroll.Compute(time, _settings.layer1Speed, _settings.layer1Rotation, _settings.layer1Scale / 256f,
                out s1A, out s1B, out s1C, _settings.layer1DirectionOffset, _settings.layer1SpeedOffset, _settings.layer1DensityOffset);
            VolumeScroll.Compute(time, _settings.layer2Speed, _settings.layer2Rotation, _settings.layer2Scale / 256f,
                out s2A, out s2B, out s2C, _settings.layer2DirectionOffset, _settings.layer2SpeedOffset, _settings.layer2DensityOffset);
        }

        // ════════════════════════════════════════════════════════════
        //  ConfigureMaterial — 每帧把 Inspector 参数与实际步数写入材质
        // ════════════════════════════════════════════════════════════
        void ConfigureMaterial(Tier tier, Bounds bounds)
        {
            _material.SetColor(Settings.BaseColorAID, _settings.layer1BaseColorA);
            _material.SetColor(Settings.BaseColorBID, _settings.layer1BaseColorB);
            _material.SetColor(Settings.BaseColor2AID, _settings.layer2BaseColorA);
            _material.SetColor(Settings.BaseColor2BID, _settings.layer2BaseColorB);
            Texture tex1 = _settings.layer1Tex != null ? _settings.layer1Tex : Texture2D.whiteTexture;
            Texture tex2 = _settings.layer2Tex != null ? _settings.layer2Tex : _settings.layer1Tex;
            _material.SetTexture(Settings.MainTex2DID, tex1);
            _material.SetTexture(Settings.Layer2TexID, tex2 != null ? tex2 : Texture2D.whiteTexture);
            _material.SetVector(Settings.ParamAID,
                new Vector4(_settings.layer1Scale, _settings.layer1Speed, _settings.layer1Rotation, _settings.layer1Height));
            _material.SetVector(Settings.ParamBID,
                new Vector4(_settings.layer1Size.x, _settings.layer1Size.y, _settings.layer1Size.z, _settings.layer1Thickness));
            _material.SetFloat(Settings.CloudMiddleID, _settings.layer1Middle);
            _material.SetFloat(Settings.CloudThresholdID, _settings.layer1Threshold);
            _material.SetFloat(Settings.PhaseGID, _settings.layer1PhaseG);
            _material.SetFloat(Settings.SecondaryScatteringID, _settings.layer1SecondaryScattering);
            _material.SetFloat(Settings.AmbientIntensityID, _settings.layer1AmbientIntensity);
            _material.SetVector(Settings.Cloud2ParamAID,
                new Vector4(_settings.layer2Scale, _settings.layer2Speed, _settings.layer2Rotation, _settings.layer2Height));
            _material.SetVector(Settings.Cloud2ParamBID,
                new Vector4(_settings.layer2Size.x, _settings.layer2Size.y, _settings.layer2Size.z, _settings.layer2Thickness));
            _material.SetFloat(Settings.Cloud2MiddleID, _settings.layer2Middle);
            _material.SetFloat(Settings.Cloud2ThresholdID, _settings.layer2Threshold);
            _material.SetFloat(Settings.Cloud2PhaseGID, _settings.layer2PhaseG);
            _material.SetFloat(Settings.Cloud2SecondaryScatteringID, _settings.layer2SecondaryScattering);
            _material.SetFloat(Settings.Cloud2AmbientIntensityID, _settings.layer2AmbientIntensity);
            _material.SetFloat(Settings.Cloud2EnabledID, _settings.layer2Enabled ? 1f : 0f);
            ComputeScrollPhaseVectors(out Vector4 scroll1A, out Vector4 scroll1B, out Vector4 scroll1C,
                out Vector4 scroll2A, out Vector4 scroll2B, out Vector4 scroll2C);
            _material.SetVector(Settings.Scroll1AID, scroll1A);
            _material.SetVector(Settings.Scroll1BID, scroll1B);
            _material.SetVector(Settings.Scroll1CID, scroll1C);
            _material.SetVector(Settings.Scroll2AID, scroll2A);
            _material.SetVector(Settings.Scroll2BID, scroll2B);
            _material.SetVector(Settings.Scroll2CID, scroll2C);
            _material.SetFloat(Settings.LightDistanceID, _settings.layer1LightDistance);
            _material.SetFloat(Settings.SoftnessID, _settings.layer1Softness);
            _material.SetFloat(Settings.Cloud2LightDistanceID, _settings.layer2LightDistance);
            _material.SetFloat(Settings.Cloud2SoftnessID, _settings.layer2Softness);
            _material.SetVector(Settings.TextureSizeID, _state.textureSize);
            _material.SetFloat(Settings.DownsampleID, _state.downsample);

            _material.SetInteger(Settings.CountID, _settings.stepCount > 0 ? _settings.stepCount : tier.Steps);
            _material.SetInteger(Settings.TextureTapsID, Mathf.Clamp(_settings.textureTaps, 1, 5));
            _material.SetFloat(Settings.EdgeErosionID, Mathf.Clamp01(_settings.edgeErosion));
            _material.SetFloat(Settings.FourPointShadowID, Mathf.Clamp01(_settings.fourPointShadow));
            Vector2 a = _settings.layer1AnchorXZ;
            Vector2 b = _settings.layer2AnchorXZ;
            _material.SetVector(Settings.AnchorsID, new Vector4(a.x, a.y, b.x, b.y));
            _material.SetVector(Settings.EdgeFadeID, new Vector4(_settings.layer1EdgeFade, _settings.layer2EdgeFade, 0f, 0f));
            _material.SetVector(Settings.BoundsCenterID, bounds.center);
            _material.SetVector(Settings.BoundsSizeID, bounds.size);
        }
    }

    // ════════════════════════════════════════════════════════════
    //  Composite — 预乘合成，接管相机颜色
    // ════════════════════════════════════════════════════════════
    sealed class CompositePass : ScriptableRenderPass
    {
        sealed class PassData
        {
            public Material material;
            public TextureHandle source;
            public TextureHandle cloudRT;
            public TextureHandle compositeRT;
            public TextureHandle columns;
            public TextureHandle erosion;
            public bool showSSC;
            public Vector4 textureSize;
            public int downsample;
        }

        const int CompositePassIndex = 1;

        readonly Settings _settings;
        readonly Material _material;
        readonly FrameState _state;

        public CompositePass(Settings settings, Material material, FrameState state)
        {
            _settings = settings;
            _material = material;
            _state = state;
            renderPassEvent = settings.compositeEvent;
            requiresIntermediateTexture = true;
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();

            TextureHandle source = resources.activeColorTexture;
            if (!source.IsValid() || _material == null || !_state.cloudTexture.IsValid()) return;

            RenderTextureDescriptor desc = cameraData.cameraTargetDescriptor;
            desc.depthBufferBits = 0;
            desc.msaaSamples = 1;
            desc.bindMS = false;
            desc.useMipMap = false;
            desc.autoGenerateMips = false;

            TextureHandle compositeRT = UniversalRenderer.CreateRenderGraphTexture(
                graph, desc, "_SSCCompositeRT", false, FilterMode.Bilinear);

            TextureHandle depth = resources.cameraDepthTexture;
            AddCompositePass(graph, source, _state.cloudTexture, compositeRT, depth);

            // 合成结果直接接管相机颜色，后续 Pass 读取新颜色。
            resources.cameraColor = compositeRT;
            CloudComposited = true;
        }

        void AddCompositePass(RenderGraph graph, TextureHandle source, TextureHandle cloudRT,
            TextureHandle compositeRT, TextureHandle depth)
        {
            using (var builder = graph.AddUnsafePass<PassData>("SSC Composite", out var passData))
            {
                passData.material = _material;
                passData.source = source;
                passData.cloudRT = cloudRT;
                passData.compositeRT = compositeRT;
                passData.columns = _state.columns;
                passData.erosion = _state.erosion;
                passData.showSSC = _settings.showSSC;
                passData.textureSize = _state.textureSize;
                passData.downsample = _state.downsample;

                builder.UseTexture(source, AccessFlags.Read);
                if (depth.IsValid()) builder.UseTexture(depth, AccessFlags.Read);
                builder.UseTexture(cloudRT, AccessFlags.Read);
                builder.UseTexture(passData.columns, AccessFlags.Read);
                builder.UseTexture(passData.erosion, AccessFlags.Read);
                builder.UseTexture(compositeRT, AccessFlags.Write);
                builder.AllowPassCulling(false);

                builder.SetRenderFunc((PassData data, UnsafeGraphContext context) =>
                {
                    CommandBuffer cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);

                    if (data.showSSC)
                    {
                        Blitter.BlitCameraTexture(cmd, data.cloudRT, data.compositeRT);
                        return;
                    }

                    data.material.SetVector(Settings.TextureSizeID, data.textureSize);
                    data.material.SetFloat(Settings.DownsampleID, data.downsample);
                    cmd.SetGlobalTexture(Settings.SSCTexID, data.cloudRT);
                    cmd.SetGlobalTexture(Settings.ColumnsID, data.columns);
                    cmd.SetGlobalTexture(Settings.ErosionID, data.erosion);
                    Blitter.BlitCameraTexture(
                        cmd, data.source, data.compositeRT, data.material, CompositePassIndex);
                });
            }
        }
    }

    public Settings settings = new Settings();
    Material _material;
    RayMarchPass _rayMarchPass;
    CompositePass _compositePass;
    FrameState _frameState;

    // ════════════════════════════════════════════════════════════
    //  生命周期 — 两个 Pass 共享材质与帧状态
    // ════════════════════════════════════════════════════════════
    public override void Create()
    {
        CoreUtils.Destroy(_material);
        _material = settings.sscShader != null ? CoreUtils.CreateEngineMaterial(settings.sscShader) : null;
        _frameState = new FrameState();
        _rayMarchPass = _material != null
            ? new RayMarchPass(settings, _material, _frameState) : null;
        _compositePass = _material != null ? new CompositePass(settings, _material, _frameState) : null;
    }

    protected override void Dispose(bool disposing)
    {
        CoreUtils.Destroy(_material);
        _material = null;
        _rayMarchPass = null;
        _compositePass = null;
        _frameState = null;
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        // 所有 Feature 的 AddRenderPasses 都在任何 Pass 录制之前完成，
        // 因此这里发布的两个时刻对消费者（不论其在列表中的先后）都已可见。
        CloudBufferEvent = settings.cloudBufferEvent;
        CloudCompositeEvent = settings.compositeEvent;

        if (_rayMarchPass == null || _compositePass == null) return;
        _rayMarchPass.renderPassEvent = settings.cloudBufferEvent;
        _compositePass.renderPassEvent = settings.compositeEvent;
        renderer.EnqueuePass(_rayMarchPass);
        renderer.EnqueuePass(_compositePass);
    }
}
