using Mine.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace Mine.Fields
{
    // Reuse the provider's velocity and pressure pairs. The two displacement layers
    // and the pressure right-hand side exist only during a local-flow preview or game.
    public sealed partial class MistFieldProvider
    {
        private const int PressureIterations = 15;
        private RenderTexture _displacementA, _displacementB, _divergence;
        private int _kShift, _kVelocity, _kDivergence, _kPressure, _kProject, _kDisplacement;
        private int _kDensityFlux, _kDensity, _kClearDensity;
        private Vector2 _streamPhase;
        internal const float SlopePeriod = 4f;
        internal float SlopeTime { get; private set; }
        private Vector4 _flowPulse;
        private float _pulseRadius;
        private Texture _targetDivergence;
        private Vector4 _targetDomain;
        private ComputeBuffer _flowRegions;
        private int _kInitRegions, _kLinkRegions, _kSumTargets, _kBalanceTargets;

        private RTHandle _obstacleHeight;
        public RenderTexture ObstacleHeightRT => _obstacleHeight?.rt;
        internal float ObstacleStrength => _renderSettings.flowEnabled && ObstacleHeightRT ? Mathf.Clamp01(_renderSettings.obstacle) : 0f;
        private Texture ObstacleTexture => ObstacleHeightRT ? (Texture)ObstacleHeightRT : Texture2D.blackTexture;

        public RenderTexture DisplacementRT => _displacementA;

        // One world-space test impulse consumed on the next fixed step, never on a grid shift.
        public void PushFlow(Vector2 positionXZ, Vector2 impulse, float radius)
        {
            if (!_renderSettings.flowEnabled || !_renderSettings.localEnabled) return;
            _flowPulse = new Vector4(positionXZ.x, positionXZ.y, impulse.x, impulse.y);
            _pulseRadius = Mathf.Max(0f, radius);
        }

        /// <summary>
        /// Bind a caller-owned linear signed R texture (1/s) over a world XZ rectangle.
        /// Positive values expel flow. Pass null to stop. Sampled at every fixed step.
        /// </summary>
        public void SetTargetDivergence(Texture rates, Vector2 centerXZ = default, Vector2 sizeXZ = default)
        {
            if (rates && (rates.dimension != TextureDimension.Tex2D || !(sizeXZ.x > 0 && sizeXZ.y > 0)))
                throw new System.ArgumentException("Expected a 2D rate map and positive world XZ size.");
            _targetDivergence = rates;
            _targetDomain = rates ? new Vector4(centerXZ.x, centerXZ.y, 1f / sizeXZ.x, 1f / sizeXZ.y) : default;
            if (!rates && !_interaction) ReleaseFlowRegions();
        }

        private void ReleaseFlowRegions()
        {
            _flowRegions?.Release();
            _flowRegions = null;
        }

        private static void ClearFlowTexture(RenderTexture texture)
        {
            var old = RenderTexture.active;
            try
            {
                RenderTexture.active = texture;
                GL.Clear(false, true, Color.clear);
            }
            finally { RenderTexture.active = old; }
        }

        private void ReleaseObstacleHeight()
        {
            if (_obstacleHeight == null) return;
            Shader.SetGlobalTexture(MistFieldBindings.ObstacleHeightTexId, Texture2D.blackTexture);
            _obstacleHeight.Release();
            _obstacleHeight = null;
        }

        // Crossing zero changes only the obstacle map. Preserve ground and flow history.
        private void EnsureObstacleHeight()
        {
            if (_renderSettings.obstacle <= 0f)
            {
                ReleaseObstacleHeight();
                return;
            }
            if (ObstacleHeightRT) return;
            _obstacleHeight = RTHandles.Alloc(Resolution, Resolution, UnityEngine.Experimental.Rendering.GraphicsFormat.R32_SFloat,
                filterMode: FilterMode.Point, wrapMode: TextureWrapMode.Clamp, name: "Mist_ObstacleHeight");
            _groundDirty = true;
        }

        private void ReleaseFlow()
        {
            _targetDivergence = null;
            ReleaseInteraction();
            ReleaseFlowRegions();
            ReleaseObstacleHeight();
            ReleaseRT(ref _displacementA);
            ReleaseRT(ref _displacementB);
            ReleaseRT(ref _divergence);
            _streamPhase = Vector2.zero;
            SlopeTime = 0f;
            _pulseRadius = 0f;
        }

        private void EnsureFlow()
        {
            if (!_renderSettings.flowEnabled)
            {
                if (_displacementA)
                {
                    ResetDensity();
                    ReleaseFlow();
                    ClearFlowTexture(_velA);
                    ClearFlowTexture(_pressureA);
                }
                return;
            }
            EnsureObstacleHeight();
            EnsureInteraction();
            if (!NeedsRegionBalance) ReleaseFlowRegions();
            if (_displacementA) return;

            _kShift = _computeShader.FindKernel("ShiftDisplacement");
            _kVelocity = _computeShader.FindKernel("AdvectVelocity");
            _kDivergence = _computeShader.FindKernel("ComputeDivergence");
            _kPressure = _computeShader.FindKernel("SolvePressure");
            _kProject = _computeShader.FindKernel("ProjectVelocity");
            _kDisplacement = _computeShader.FindKernel("AdvectDisplacement");
            _kDensityFlux = _computeShader.FindKernel("ComputeDensityFlux");
            _kDensity = _computeShader.FindKernel("AdvectDensity");
            _kClearDensity = _computeShader.FindKernel("ClearDensity");
            _displacementA = CreateRT("Mist_DisplacementA", Resolution, RenderTextureFormat.ARGBHalf, 0, true);
            _displacementB = CreateRT("Mist_DisplacementB", Resolution, RenderTextureFormat.ARGBHalf, 0, true);
            _divergence = CreateRT("Mist_DivergenceAndOpenness", Resolution, RenderTextureFormat.ARGBHalf, 0, true);
            ClearFlowTexture(_displacementA);
        }

        // Full body coverage can also isolate a pocket without any static obstacles.
        private bool NeedsRegionBalance => _interaction || (_targetDivergence && ObstacleStrength >= 1f);

        private void BalanceClosedRegions(int groups)
        {
            if (!NeedsRegionBalance) return;

            if (_flowRegions == null)
            {
                _kInitRegions = _computeShader.FindKernel("InitFlowRegions");
                _kLinkRegions = _computeShader.FindKernel("LinkFlowRegions");
                _kSumTargets = _computeShader.FindKernel("SumFlowTargets");
                _kBalanceTargets = _computeShader.FindKernel("BalanceFlowTargets");
                _flowRegions = new ComputeBuffer(Resolution * Resolution, 4 * sizeof(int));
            }
            void Dispatch(int kernel)
            {
                _computeShader.SetBuffer(kernel, "_FlowRegions", _flowRegions);
                _computeShader.Dispatch(kernel, groups, groups, 1);
            }
            Dispatch(_kInitRegions);
            _computeShader.SetTexture(_kLinkRegions, "_Divergence", _divergence);
            Dispatch(_kLinkRegions);
            _computeShader.SetTexture(_kSumTargets, "_Divergence", _divergence);
            Dispatch(_kSumTargets);
            _computeShader.SetTexture(_kBalanceTargets, "_DivergenceOut", _divergence);
            Dispatch(_kBalanceTargets);
        }

        private void DispatchDisplacement(int kernel, int groups)
        {
            _computeShader.SetTexture(kernel, "_DisplacementPrev", _displacementA);
            _computeShader.SetTexture(kernel, "_DisplacementNext", _displacementB);
            _computeShader.Dispatch(kernel, groups, groups, 1);
            Swap(ref _displacementA, ref _displacementB);
        }

        // Immediately follows ReprojectAndFade, with the same dt, grid shift and edge window.
        private void StepFlow(float dt, Vector2Int shift, int groups)
        {
            if (!_displacementA) return;
            if (shift != Vector2Int.zero) DispatchDisplacement(_kShift, groups);
            if (dt <= 0f) return;

            StepInteraction(dt, groups);
            var settings = _renderSettings;
            var spacing = TexelSize;
            float frequency = Mathf.Max(0f, settings.scale) / 256f;
            float angle = settings.rotation * Mathf.Deg2Rad;
            var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            var baseVelocity = direction * settings.speed;
            double time = Application.isPlaying ? Time.timeAsDouble : Time.realtimeSinceStartupAsDouble;
            VolumeScroll.Compute(time, -settings.speed, settings.rotation, frequency,
                out var phase, out _, out var detail, settings.directionOffset, settings.speedOffset, settings.densityOffset);
            _computeShader.SetVector("_DensityScroll", phase);
            _computeShader.SetVector("_DensityGrid", new Vector4(GridOffset.x, GridOffset.y, detail.z, settings.textureTaps));
            _computeShader.SetTexture(_kDensityFlux, "_DensitySource",
                settings.densityTexture ? settings.densityTexture : Texture2D.whiteTexture);
            Texture2D source = settings.flowMap ? settings.flowMap : settings.densityTexture;
            float strength = source ? Mathf.Max(0f, settings.flowStrength) : 0f;
            if (!settings.flowMap)
            {
                // Moving the force pattern across the base scroll keeps the warp evolving
                // even when Speed is zero. Integrate changes without jumping on slider edits.
                var cross = new Vector2(-direction.y, direction.x);
                _streamPhase -= cross * (0.35f * strength * frequency * dt);
                _streamPhase.x = Mathf.Repeat(_streamPhase.x, 1f);
                _streamPhase.y = Mathf.Repeat(_streamPhase.y, 1f);
                phase.x += _streamPhase.x;
                phase.y += _streamPhase.y;
            }
            _computeShader.SetVector("_FlowGrid", new Vector4(Size.x, Size.z, spacing.x, spacing.y));
            _computeShader.SetVector("_FlowMotion", new Vector4(baseVelocity.x, baseVelocity.y, strength, frequency));
            _computeShader.SetVector("_FlowPhase", new Vector4(GridOffset.x * frequency + phase.x,
                GridOffset.y * frequency + phase.y, 0f, 0f));
            _computeShader.SetInt("_FlowVectorMap", settings.flowMap ? 1 : 0);
            _computeShader.SetTexture(_kVelocity, "_FlowSource", source ? source : Texture2D.blackTexture);
            _computeShader.SetTexture(_kVelocity, MistFieldBindings.GroundHeightTexId, _groundHeightRT);
            float weight = settings.volumeMode == MistVolumeMode.Mesh ? settings.slopeWeight : 0f;
            SlopeTime = weight > 0f ? Mathf.Repeat(SlopeTime + dt, SlopePeriod) : 0f;
            _computeShader.SetFloat("_SlopeWeight", weight);
            _computeShader.SetFloat("_GroundFloor", DefaultGroundY);
            _computeShader.SetFloat("_PulseRadius", _pulseRadius);
            _computeShader.SetVector("_FlowPulse", new Vector4(_flowPulse.x - _snappedCenter.x,
                _flowPulse.y - _snappedCenter.z, _flowPulse.z, _flowPulse.w));
            _pulseRadius = 0f;

            _computeShader.SetTexture(_kVelocity, s_VelocityPrevId, _velA);
            _computeShader.SetTexture(_kVelocity, s_VelocityNextId, _velB);
            _computeShader.Dispatch(_kVelocity, groups, groups, 1);

            bool mesh = settings.volumeMode == MistVolumeMode.Mesh;
            _computeShader.SetVector("_ObstacleParams", new Vector4(mesh ? 1f : 0f,
                _snappedCenter.y - 0.5f * BoxThickness, mesh ? BaseThickness : BoxThickness, ObstacleStrength));
            var domain = _targetDivergence ? _targetDomain : Vector4.zero;
            domain.x -= _snappedCenter.x;
            domain.y -= _snappedCenter.z;
            _computeShader.SetVector("_TargetDomain", domain);
            _computeShader.SetTexture(_kDivergence, "_TargetDivergence",
                _targetDivergence ? _targetDivergence : Texture2D.blackTexture);
            _computeShader.SetTexture(_kDivergence, MistFieldBindings.GroundHeightTexId, _groundHeightRT);
            _computeShader.SetTexture(_kDivergence, MistFieldBindings.ObstacleHeightTexId, ObstacleTexture);
            _computeShader.SetTexture(_kDivergence, s_VelocityPrevId, _velB);
            _computeShader.SetTexture(_kDivergence, "_DivergenceOut", _divergence);
            _computeShader.Dispatch(_kDivergence, groups, groups, 1);
            BalanceClosedRegions(groups);

            _computeShader.SetTexture(_kPressure, "_Divergence", _divergence);
            for (int i = 0; i < PressureIterations; ++i)
            {
                _computeShader.SetTexture(_kPressure, s_PressurePrevId, _pressureA);
                _computeShader.SetTexture(_kPressure, s_PressureNextId, _pressureB);
                _computeShader.Dispatch(_kPressure, groups, groups, 1);
                Swap(ref _pressureA, ref _pressureB);
            }

            _computeShader.SetTexture(_kProject, "_Divergence", _divergence);
            _computeShader.SetTexture(_kProject, s_PressurePrevId, _pressureA);
            _computeShader.SetTexture(_kProject, s_VelocityPrevId, _velB);
            _computeShader.SetTexture(_kProject, s_VelocityNextId, _velA);
            _computeShader.Dispatch(_kProject, groups, groups, 1);

            _computeShader.SetTexture(_kDisplacement, "_Divergence", _divergence);
            _computeShader.SetTexture(_kDisplacement, s_VelocityPrevId, _velA);
            DispatchDisplacement(_kDisplacement, groups);
            StepDensity(dt, groups);
        }

        private void ResetDensity()
        {
            _computeShader.SetInt(s_ResolutionId, Resolution);
            DispatchDensity(_kClearDensity, (Resolution + 7) / 8);
        }

        private void DispatchDensity(int kernel, int groups)
        {
            _computeShader.SetTexture(kernel, s_StatePrevId, _stateA);
            _computeShader.SetTexture(kernel, s_StateNextId, _stateB);
            _computeShader.Dispatch(kernel, groups, groups, 1);
            Swap(ref _stateA, ref _stateB);
        }

        private void StepDensity(float dt, int groups)
        {
            // After projection and UV advection the old buffers are scratch.
            // Both receivers of a shared face use the same rounded flux and donor.
            _computeShader.SetTexture(_kDensityFlux, "_Divergence", _divergence);
            _computeShader.SetTexture(_kDensityFlux, s_VelocityPrevId, _velA);
            _computeShader.SetTexture(_kDensityFlux, s_StatePrevId, _stateA);
            _computeShader.SetTexture(_kDensityFlux, "_DisplacementPrev", _displacementA);
            _computeShader.SetTexture(_kDensityFlux, "_DensityCellOut", _velB);
            _computeShader.SetTexture(_kDensityFlux, "_DensityFluxOut", _displacementB);
            _computeShader.Dispatch(_kDensityFlux, groups, groups, 1);

            _computeShader.SetTexture(_kDensity, "_Divergence", _divergence);
            _computeShader.SetTexture(_kDensity, "_DensityCell", _velB);
            _computeShader.SetTexture(_kDensity, "_DensityFlux", _displacementB);
            _computeShader.SetTexture(_kDensity, "_TargetDivergence",
                _targetDivergence ? _targetDivergence : Texture2D.blackTexture);
            _computeShader.SetFloat("_DensityRecovery", 1f - Mathf.Exp(-dt));
            DispatchDensity(_kDensity, groups);
        }
    }
}
