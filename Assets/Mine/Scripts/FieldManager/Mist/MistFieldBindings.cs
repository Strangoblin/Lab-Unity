using UnityEngine;

namespace Mine.Fields
{
    /// <summary>
    /// Mist channel contract: local 2.5D delta state, local perturbation velocity,
    /// warm-start pressure and orthographic world-space ground height.
    /// </summary>
    public sealed class MistFieldBindings : IFieldBindings
    {
        public const string Key = "Mist";

        public static readonly MistFieldBindings Instance = new MistFieldBindings();

        internal static readonly int GroundHeightTexId = Shader.PropertyToID("_MistGroundHeightTex");
        internal static readonly int ObstacleHeightTexId = Shader.PropertyToID("_MistObstacleHeightTex");
        internal static readonly int StateTexId        = Shader.PropertyToID("_MistStateTex");
        internal static readonly int VelocityTexId     = Shader.PropertyToID("_MistVelocityTex");
        internal static readonly int PressureTexId     = Shader.PropertyToID("_MistPressureTex");

        internal static readonly int WorldToUVId       = Shader.PropertyToID("_MistFieldWorldToUV");
        internal static readonly int DomainParamsId    = Shader.PropertyToID("_MistFieldDomainParams");
        internal static readonly int TexelParamsId     = Shader.PropertyToID("_MistFieldTexelParams");
        internal static readonly int HeightParamsId    = Shader.PropertyToID("_MistFieldHeightParams");
        internal static readonly int VerticalBoundsId  = Shader.PropertyToID("_MistFieldVerticalBounds");

        internal static readonly int ValidId           = Shader.PropertyToID("_MistFieldValid");
        internal static readonly int TimeId            = Shader.PropertyToID("_MistFieldTime");
        internal static readonly int VersionId         = Shader.PropertyToID("_MistFieldVersion");

        private static readonly Vector4 DefaultWorldToUV      = new Vector4(0f, 0f, 1f, 1f);
        private static readonly Vector4 DefaultDomainParams   = new Vector4(0f, 0f, 0f, 1f);
        private static readonly Vector4 DefaultTexelParams    = new Vector4(1f, 1f, 1f, 0.08f);
        private static readonly Vector4 DefaultHeightParams   = new Vector4(1f, 1f, 3f, 0.5f);
        private static readonly Vector4 DefaultVerticalBounds = new Vector4(-10f, 20f, 0f, 0f);

        private MistFieldBindings() { }

        public string FieldKey => Key;

        // ════════════════════════════════════════════════════════════
        //  Neutral bindings — safe zero-delta fallback when absent
        // ════════════════════════════════════════════════════════════
        public void BindNeutral(ComputeShader shader, int kernel)
        {
            shader.SetTexture(kernel, GroundHeightTexId, Texture2D.blackTexture);
            shader.SetTexture(kernel, ObstacleHeightTexId, Texture2D.blackTexture);
            shader.SetTexture(kernel, StateTexId, Texture2D.blackTexture);
            shader.SetTexture(kernel, VelocityTexId, Texture2D.blackTexture);
            shader.SetTexture(kernel, PressureTexId, Texture2D.blackTexture);
            shader.SetVector(WorldToUVId, DefaultWorldToUV);
            shader.SetVector(DomainParamsId, DefaultDomainParams);
            shader.SetVector(TexelParamsId, DefaultTexelParams);
            shader.SetVector(HeightParamsId, DefaultHeightParams);
            shader.SetVector(VerticalBoundsId, DefaultVerticalBounds);
            shader.SetFloat(ValidId, 0f);
            shader.SetFloat(TimeId, 0f);
            shader.SetFloat(VersionId, 0f);
        }

        public void BindNeutralGlobals()
        {
            Shader.SetGlobalTexture(GroundHeightTexId, Texture2D.blackTexture);
            Shader.SetGlobalTexture(ObstacleHeightTexId, Texture2D.blackTexture);
            Shader.SetGlobalTexture(StateTexId, Texture2D.blackTexture);
            Shader.SetGlobalTexture(VelocityTexId, Texture2D.blackTexture);
            Shader.SetGlobalTexture(PressureTexId, Texture2D.blackTexture);
            Shader.SetGlobalVector(WorldToUVId, DefaultWorldToUV);
            Shader.SetGlobalVector(DomainParamsId, DefaultDomainParams);
            Shader.SetGlobalVector(TexelParamsId, DefaultTexelParams);
            Shader.SetGlobalVector(HeightParamsId, DefaultHeightParams);
            Shader.SetGlobalVector(VerticalBoundsId, DefaultVerticalBounds);
            Shader.SetGlobalFloat(ValidId, 0f);
            Shader.SetGlobalFloat(TimeId, 0f);
            Shader.SetGlobalFloat(VersionId, 0f);
        }
    }
}
