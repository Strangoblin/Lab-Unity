using Mine.Interaction;
using UnityEngine;
using UnityEngine.Rendering;

namespace Mine.Fields
{
    public sealed partial class MistFieldProvider
    {
        // A spatial snapshot is resolved directly onto the solver grid, independent
        // of the manager's surface resolution. No screen velocity or camera history.
        private MistInteractionBodies _bodies, _anchorBody;
        private int _bodyRevision, _kInteraction, _kWakeFlux, _kWake, _kClearWake;
        private RenderTexture _bodyCapture, _interaction, _wakeDrift;
        private Vector2Int _driftShift;
        private int _remainingSteps;
        private Vector4 _interactionArea;
        public RenderTexture InteractionRT => _interaction;

        private void EnsureInteraction()
        {
            MistInteractionBodies next = null;
            _interactionArea = Vector4.zero;
            if (_renderSettings.interaction > 0 && _groundCaptureMaterial)
            {
                if (UniversalInteractionManager.HasActiveManager)
                {
                    var processor = UniversalInteractionManager.GetProcessor("mist") as MistInteractionProcessor;
                    if (processor)
                    {
                        next = processor.SampleBodies();
                        var manager = UniversalInteractionManager.Instance;
                        // The shared surface camera may be disabled or have rendered before LateUpdate.
                        var center = manager.SnappedCenter;
                        _interactionArea = new Vector4(center.x, center.z, manager.AreaSize * .5f, 1f);
                    }
                }
                else if (_followTarget && _followTarget.TryGetComponent(out MeshRenderer anchor))
                {
                    next = _anchorBody ??= new MistInteractionBodies();
                    next.Sync(null, anchor);
                }
            }

            if (next == null || next.Count == 0)
            {
                if (_bodies != null) ReleaseInteraction();
                return;
            }
            if (next != _bodies || _bodyRevision != next.Revision)
            {
                if (_obstacleHeight != null) _groundDirty = true;
                _bodies = next;
                _bodyRevision = next.Revision;
                _bodies.ResetHistory();
            }
            if (_interaction) return;
            _kInteraction = _computeShader.FindKernel("ResolveInteraction");
            _kWakeFlux = _computeShader.FindKernel("ComputeWakeFlux");
            _kWake = _computeShader.FindKernel("AdvectWake");
            _kClearWake = _computeShader.FindKernel("ClearWake");
            int res = Resolution;
            int samples = res <= 256 ? 4 : 2;
            _bodyCapture = CreateRT("Mist_BodyCoverage", res*samples, RenderTextureFormat.ARGBHalf, 0, false);
            _interaction = CreateRT("Mist_Interaction", res, RenderTextureFormat.ARGBHalf, 0, true);
            _wakeDrift = CreateRT("Mist_WakeDrift", res, RenderTextureFormat.RGHalf, 0, true);
            _driftShift = Vector2Int.zero;
            ClearFlowTexture(_wakeDrift);
            ClearFlowTexture(_interaction);
        }

        private void StepWake(int groups)
        {
            void BindTransport(int kernel, RenderTexture driftIn, RenderTexture driftOut)
            {
                _computeShader.SetTexture(kernel, "_DriftPrev", driftIn);
                _computeShader.SetTexture(kernel, "_DriftNext", driftOut);
                _computeShader.SetTexture(kernel, "_MistInteraction", _interaction);
                _computeShader.SetTexture(kernel, "_Divergence", _divergence);
                _computeShader.SetTexture(kernel, s_VelocityPrevId, _velA);
            }

            // After projection and displacement swap, both old buffers are
            // scratch until the next step. Keep only the resulting drift.
            BindTransport(_kWakeFlux, _wakeDrift, _velB);
            _computeShader.SetInts("_DriftShift", _driftShift.x, _driftShift.y);
            _driftShift = Vector2Int.zero;
            _computeShader.SetTexture(_kWakeFlux, s_StatePrevId, _stateA);
            _computeShader.SetTexture(_kWakeFlux, "_WakeFluxOut", _displacementB);
            _computeShader.Dispatch(_kWakeFlux, groups, groups, 1);

            BindTransport(_kWake, _velB, _wakeDrift);
            _computeShader.SetTexture(_kWake, "_WakeFlux", _displacementB);
            DispatchWake(_kWake, groups);
        }

        private void DispatchWake(int kernel, int groups)
        {
            _computeShader.SetTexture(kernel, s_StatePrevId, _stateA);
            _computeShader.SetTexture(kernel, s_StateNextId, _stateB);
            _computeShader.Dispatch(kernel, groups, groups, 1);
            Swap(ref _stateA, ref _stateB);
        }

        private void ReleaseInteraction(bool clearWake = true)
        {
            if (clearWake && _interaction)
            {
                _computeShader.SetInt(s_ResolutionId, Resolution);
                DispatchWake(_kClearWake, (Resolution + 7) / 8);
            }
            if (_bodies != null && _obstacleHeight != null) _groundDirty = true;
            _bodies = _anchorBody = null;
            ReleaseRT(ref _wakeDrift);
            ReleaseRT(ref _interaction);
            ReleaseRT(ref _bodyCapture);
        }

        private void StepInteraction(float dt, int groups)
        {
            if (_interaction)
            {
                var center = new Vector2(_snappedCenter.x, _snappedCenter.z);
                bool mesh = _renderSettings.volumeMode == MistVolumeMode.Mesh;
                _groundCaptureMaterial.SetTexture("_MistCaptureGround", _groundHeightRT);
                _groundCaptureMaterial.SetVector("_MistCaptureXZ", new Vector4(center.x, center.y, 1f/Size.x, 1f/Size.z));
                _groundCaptureMaterial.SetVector("_MistCaptureLayer", new Vector4(mesh ? 1 : 0,
                    _snappedCenter.y - BoxThickness * .5f, 1f / (mesh ? BaseThickness : BoxThickness), 1f/dt));
                var cmd = CommandBufferPool.Get("Mist Interaction");
                var active = RenderTexture.active;
                try
                {
                    cmd.SetRenderTarget(_bodyCapture);
                    cmd.ClearRenderTarget(false, true, Color.clear);
                    _bodies.Draw(cmd, _groundCaptureMaterial, 1f / Mathf.Max(1, _remainingSteps));
                    Graphics.ExecuteCommandBuffer(cmd);
                }
                finally
                {
                    RenderTexture.active = active;
                    CommandBufferPool.Release(cmd);
                }
                _computeShader.SetInt("_BodySamples", _bodyCapture.width / Resolution);
                _computeShader.SetVector("_BodyArea", _interactionArea);
                _computeShader.SetVector("_BodyGrid", new Vector4(center.x,center.y,TexelSize.x,TexelSize.y));
                _computeShader.SetTexture(_kInteraction, "_BodyCapture", _bodyCapture);
                _computeShader.SetTexture(_kInteraction, "_InteractionOut", _interaction);
                _computeShader.Dispatch(_kInteraction, groups, groups, 1);
            }

            Texture input = _interaction ? (Texture)_interaction : Texture2D.blackTexture;
            _computeShader.SetFloat("_InteractionGain", _interaction ? Mathf.Clamp(_renderSettings.interaction, 0, 5) : 0);
            _computeShader.SetTexture(_kVelocity, "_MistInteraction", input);
            _computeShader.SetTexture(_kDivergence, "_MistInteraction", input);
        }
    }
}
