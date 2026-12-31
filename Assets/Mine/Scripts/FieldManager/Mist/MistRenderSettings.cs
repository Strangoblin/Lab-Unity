using System;
using Mine.Rendering;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.Serialization;

namespace Mine.Fields
{
    public enum MistVolumeMode { AABB, Mesh }

    public enum MistQuality
    {
        [InspectorName("Low")] Low,
        [InspectorName("Medium")] Medium,
        [InspectorName("High")] High
    }

    public enum MistDebugMode
    {
        Off = 0,
        GroundHeight = 1,
        MistState = 2,
        MistVelocity = 3,
        MistBuffer = 4,
        DomainMask = 5,
        StepCount = 6,
        Vorticity = 7,
        Obstacle = 8,
        Interaction = 9
    }

    public readonly struct MistQualityTier
    {
        public readonly int downsample;
        public readonly int steps;
        public readonly int meshSteps, meshExtraSteps, meshMaxSteps;

        public MistQualityTier(int downsample, int steps, int meshSteps, int meshMaxSteps, int meshExtraSteps = 0)
        {
            this.downsample = downsample;
            this.steps = steps;
            this.meshSteps = meshSteps;
            this.meshMaxSteps = meshMaxSteps;
            this.meshExtraSteps = meshExtraSteps;
        }
    }

    /// <summary>
    /// Render settings owned by MistFieldProvider. Both injectors use the same instance.
    /// </summary>
    [Serializable]
    public sealed class MistRenderSettings
    {
        [HideInInspector] public Shader mistShader;
        [HideInInspector] public ComputeShader shellHeightCompute;
        [HideInInspector] public bool showInSceneView = true;
        [NonSerialized] public RenderPassEvent passEvent = RenderPassEvent.BeforeRenderingPostProcessing;

        public bool localEnabled = true;
        public MistVolumeMode volumeMode = MistVolumeMode.Mesh;
        [Tooltip("Cells along the longer horizontal side, capped at Camera Resolution. The shorter side follows the volume aspect ratio.")]
        [Range(16, 512)] public int meshSegments = 64;

        [Tooltip("AABB budgets 12 / 20 / 28 steps. Mesh adapts to the visible length.")]
        public MistQuality quality = MistQuality.Medium;
        [Tooltip("Zero follows the quality tier. Positive values override the ray budget.")]
        [Min(0)] public int stepCount;
        [Tooltip("Extinction length in metres. Larger values give lighter mist.")]
        [Min(0.001f)] public float softness = 6.25f;

        public bool globalEnabled;
        [Tooltip("Independent world-space box center, in metres.")]
        public Vector3 globalCenter = Vector3.zero;
        public Vector3 globalSize = new Vector3(520f, 80f, 520f);
        [ColorUsage(false, true)] public Color globalFogColor = new Color(0.58f, 0.68f, 0.78f, 1f);
        [Tooltip("Extinction length in metres at the bottom of the box.")]
        [Min(0.001f)] public float globalSoftness = 83.33333f;
        [Tooltip("Exponential density fade from the bottom to the top of the box.")]
        [Min(0f)] public float globalHeightFade = 4f;

        [Tooltip("Maximum samples per point. A single tap uses only the base texture.")]
        [Range(1, 5)] public int textureTaps = 5;
        [Tooltip("Repeat texture, red channel. Empty gives uniform mist.")]
        public Texture2D densityTexture;
        [Tooltip("Texture cycles per 256 metres, as in SSC.")]
        [Min(0f)] public float scale = 6.4f;
        [FormerlySerializedAs("driftSpeedLow"), Min(0f)] public float speed = 0.65f;
        [FormerlySerializedAs("fallbackDriftAngle"), Range(0f, 360f)] public float rotation = 25f;
        [FormerlySerializedAs("sparsity"), Tooltip(VolumeScroll.DensityOffsetTip), Range(0f, 1f)] public float densityOffset = VolumeScroll.DefaultDensityOffset;
        [FormerlySerializedAs("fluidity"), Tooltip(VolumeScroll.SpeedOffsetTip), Range(0f, 2f)] public float speedOffset = VolumeScroll.DefaultSpeedOffset;
        [FormerlySerializedAs("directionAngle"), Tooltip(VolumeScroll.DirectionOffsetTip), Range(0f, 180f)] public float directionOffset = 15f;
        [Tooltip("Lower cutoff of the sampled density.")]
        [Range(0f, 1f)] public float threshold = 0.08f;
        [Tooltip("Fade width as a fraction of the field half-size.")]
        [Range(0f, 1f)] public float edgeFade = 0.16f;
        [FormerlySerializedAs("topColor"), ColorUsage(false, false)]
        public Color baseColorA = new Color(0.95f, 0.96f, 0.94f, 1f);
        [FormerlySerializedAs("bottomColor"), ColorUsage(false, false)]
        public Color baseColorB = new Color(0.16f, 0.23f, 0.34f, 1f);
        [Range(-1f, 1f)] public float phaseG = 0.58f;
        [Tooltip("Isotropic scattering added to the normalized HG lobe.")]
        [Range(0f, 2f)] public float secondaryScattering = 1f;
        [Tooltip("Ambient sky/environment contribution.")]
        [Range(0f, 2f)] public float ambientIntensity = 0.52f;
        [Tooltip("Self-shadowing optical depth probe distance along main light direction (m).")]
        [FormerlySerializedAs("lightShadowDistance"), Range(0f, 12f)] public float lightDistance = 3.5f;

        public bool flowEnabled;
        [Tooltip("Optional linear RG flow map. Empty uses the rotated gradient of Density Texture.")]
        public Texture2D flowMap;
        [Tooltip("Target local speed in m/s before projection. Zero lets existing eddies decay while texture scrolling continues.")]
        [Range(0f, 5f)] public float flowStrength = 1f;
        [Tooltip("Downhill speed added per unit slope before pressure projection (m/s). Independent of Strength.")]
        [Range(0f, 5f)] public float slopeWeight;
        [Tooltip("Obstacle influence on local fog and flow. Zero skips obstacle capture and blocking.")]
        [Range(0f, 1f)] public float obstacle = 1f;
        [Tooltip("Body drag and displaced air. At 1, use the measured coverage. Without a manager, use the Anchor mesh. Zero releases the interaction maps.")]
        [Range(0f, 5f)] public float interaction;

        public MistDebugMode debugMode = MistDebugMode.Off;

        // ── Pure quality tier expansion ─────────────────────────────
        public static MistQualityTier GetTier(MistQuality quality)
        {
            switch (quality)
            {
                case MistQuality.Low:  return new MistQualityTier(2, 12, 6, 16);
                case MistQuality.High: return new MistQualityTier(1, 28, 12, 64);
                default:               return new MistQualityTier(1, 20, 8, 40, 4);
            }
        }

        // ── Precomputed Shader Property IDs ─────────────────────────
        internal static readonly int MistBufferTexId        = Shader.PropertyToID("_MistBufferTex");
        internal static readonly int MistBufferSizeId       = Shader.PropertyToID("_MistBufferSize");
        internal static readonly int ObstacleId = Shader.PropertyToID("_MistObstacle");
        internal static readonly int MistDensityParamsId    = Shader.PropertyToID("_MistDensityParams");
        internal static readonly int GlobalCenterId = Shader.PropertyToID("_MistGlobalCenter");
        internal static readonly int GlobalSizeId = Shader.PropertyToID("_MistGlobalSize");
        internal static readonly int MistNoiseParamsId      = Shader.PropertyToID("_MistNoiseParams");
        internal static readonly int DensityTextureId = Shader.PropertyToID("_MistDensityTexture");
        internal static readonly int ScrollAId = Shader.PropertyToID("_MistScrollA");
        internal static readonly int ScrollBId = Shader.PropertyToID("_MistScrollB");
        internal static readonly int ScrollCId = Shader.PropertyToID("_MistScrollC");
        internal static readonly int StepCountId = Shader.PropertyToID("_Count");
        internal static readonly int TextureTapsId = Shader.PropertyToID("_TextureTaps");
        internal static readonly int MeshBudgetId = Shader.PropertyToID("_MistMeshBudget");
        internal static readonly int MistBaseColorBId      = Shader.PropertyToID("_MistBaseColorB");
        internal static readonly int MistBaseColorAId         = Shader.PropertyToID("_MistBaseColorA");
        internal static readonly int MistGlobalColorId      = Shader.PropertyToID("_MistGlobalColor");
        internal static readonly int MistLightParamsId      = Shader.PropertyToID("_MistLightParams");
        internal static readonly int MistDebugParamsId      = Shader.PropertyToID("_MistDebugParams");
    }
}
