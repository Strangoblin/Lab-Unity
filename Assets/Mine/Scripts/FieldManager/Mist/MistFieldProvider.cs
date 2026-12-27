using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Mine.GizmoRendering;

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Mine.Fields
{
    /// <summary>
    /// 2.5D Mist field producer registered with FieldManager.
    /// Owns SnappedCenter texel alignment, on-demand orthographic GroundHeightRT capture,
    /// ping-pong MistStateRT / MistVelRT / PressureRT lifecycle, and LateUpdate snapshot alignment.
    /// </summary>
    [ExecuteAlways, DefaultExecutionOrder(100)] // after MotionController (50)
    public sealed partial class MistFieldProvider : FieldProvider, IGizmoSource
    {
        public enum Quality
        {
            [InspectorName("64")] Low = 64,
            [InspectorName("128")] Medium = 128,
            [InspectorName("256")] High = 256,
            [InspectorName("512")] Ultra = 512
        }

        [SerializeField, HideInInspector] private ComputeShader _computeShader;
        [SerializeField, HideInInspector] private Shader _groundCaptureShader;
        [SerializeField, HideInInspector] private Camera _groundCaptureCamera;
        [SerializeField, HideInInspector] private int _captureRendererIndex = 1;
        [SerializeField] private LayerMask _groundLayerMask = (1 << 0) | (1 << 6);
        [SerializeField, Tooltip("Ground capture and field resolution per axis.")] private Quality _quality = Quality.Medium;
        [SerializeField, Tooltip("Center of the local volume. Defaults to this transform.")]
        private Transform _followTarget;
        [SerializeField, Tooltip("Full world-axis dimensions in metres. Also defines the capture bounds.")]
        private Vector3 _size = new Vector3(64f, 44f, 64f);
        [SerializeField, Min(0.1f), Tooltip("Fog height in metres. Mesh follows the ground. AABB is centered on the anchor.")]
        private float _baseThickness = 4f;
        [Tooltip("Exponential density fade per metre above ground for Mesh, or across the full height for AABB.")]
        [SerializeField, FormerlySerializedAs("_heightFalloff"), Min(0f)]
        private float _heightFade = 0.45f;
        // The custom inspector draws the individual settings in their respective sections.
        [SerializeField, HideInInspector] private MistRenderSettings _renderSettings = new MistRenderSettings();
        public MistRenderSettings RenderSettings => _renderSettings;

        [SerializeField, HideInInspector] private string _gizmoMember = "Mist";

        // ── Compute property IDs ────────────────────────────────────
        private static readonly int s_ResolutionId       = Shader.PropertyToID("_Resolution");
        private static readonly int s_DeltaPixelsId      = Shader.PropertyToID("_DeltaPixels");
        private static readonly int s_EdgeAbsorbId       = Shader.PropertyToID("_EdgeAbsorb");
        private static readonly int s_DeltaTimeId        = Shader.PropertyToID("_DeltaTime");
        private static readonly int s_StateRecoverRateId = Shader.PropertyToID("_StateRecoverRate");
        private static readonly int s_VelocityDampingId  = Shader.PropertyToID("_VelocityDamping");
        private static readonly int s_StatePrevId        = Shader.PropertyToID("_StatePrev");
        private static readonly int s_StateNextId        = Shader.PropertyToID("_StateNext");
        private static readonly int s_VelocityPrevId     = Shader.PropertyToID("_VelocityPrev");
        private static readonly int s_VelocityNextId     = Shader.PropertyToID("_VelocityNext");
        private static readonly int s_PressurePrevId     = Shader.PropertyToID("_PressurePrev");
        private static readonly int s_PressureNextId     = Shader.PropertyToID("_PressureNext");

        // Matches InteractionDomainEdge.hlsl INTERACTION_DOMAIN_FADE and InteractionProcessor absorb constant.
        private const float DomainFadeWidth = 0.08f;
        private const float DomainBandAbsorb = 12f;
        private const double FixedStepSeconds = 1.0 / 30.0;
        private const double MaxCatchUpSeconds = 0.25;
        private const float CaptureNearClip = 0.5f;

        // ── Runtime resources ───────────────────────────────────────
        private RenderTexture _groundHeightRT;
        private RenderTexture _stateA, _stateB;
        private RenderTexture _velA, _velB;
        private RenderTexture _pressureA, _pressureB;
        private Material _groundCaptureMaterial;
        private MistGroundHeightCapturePass _groundCapturePass;

        private int _kClearBuffers = -1;
        private int _kReprojectAndFade = -1;
        private int _allocatedResolution;

        private Vector3 _snappedCenter;
        private Vector3 _lastSnappedCenter;
        internal Vector2 GridOffset { get; private set; }
        private bool _hasLastCenter;
        private bool _groundDirty = true;
        private int _capturedLayers;
        private bool _captureInFlight;

        private double _simAccumulator;
        private Vector3 _allocatedSize;
        private float _pendingDeltaTime;
        private bool _playStepPending;
        private int _groundCaptureCount;
        private int _simStepCount;

#if UNITY_EDITOR
        private double _lastEditorTime;
#endif

        // ── FieldProvider contract ──────────────────────────────────
        public override string FieldKey => MistFieldBindings.Key;
        public override int FieldOrder => 0;

        // ── Public diagnostics & read-only accessors ────────────────
        public int Resolution => (int)_quality;
        public Vector3 Size
        {
            get => Vector3.Max(_size, Vector3.one * 0.1f);
            set { _size = Vector3.Max(value, Vector3.one * 0.1f); MarkGroundDirty(); }
        }
        public float BaseThickness { get => _baseThickness; set { _baseThickness = Mathf.Max(0.1f, value); PublishField(); } }
        public float HeightFade { get => _heightFade; set { _heightFade = Mathf.Max(0f, value); PublishField(); } }
        private Vector2 TexelSize => new Vector2(Size.x, Size.z) / Resolution;
        private float DefaultGroundY => _snappedCenter.y - Size.y * 0.5f;
        public bool LocalReady => IsReady && _renderSettings.localEnabled && _groundHeightRT && _stateA;
        public Vector3 SnappedCenter => ComputeSnappedCenter();
        public Vector3 PublishedCenter => _snappedCenter;
        public RenderTexture GroundHeightRT => _groundHeightRT;
        internal float BoxThickness => Mathf.Min(BaseThickness, Size.y);
        public RenderTexture StateRT => _stateA;
        public RenderTexture VelocityRT => _velA;
        public RenderTexture PressureRT => _pressureA;
        public int GroundCaptureCount => _groundCaptureCount;
        public int SimulationStepCount => _simStepCount;

        public void MarkGroundDirty()
        {
            _groundDirty = true;
        }

        // ════════════════════════════════════════════════════════════
        //  Gizmo declaration — shows local 2.5D AABB volume in Scene View
        // ════════════════════════════════════════════════════════════
        public string Member
        {
            get => _gizmoMember;
            set => _gizmoMember = value;
        }

        public GizmoForm Form => GizmoForm.Volume;

        private void OnDrawGizmos() => GizmoRender.Draw(this, false);
        private void OnDrawGizmosSelected() => GizmoRender.Draw(this, true);

        public void DrawGizmos(GizmoCanvas canvas)
        {
            if (_renderSettings.localEnabled)
            {
                Vector3 size = Size;
                if (_renderSettings.volumeMode == MistVolumeMode.AABB) size.y = BoxThickness;
                canvas.WireBox(ComputeSnappedCenter(), size);
            }
            if (_renderSettings.globalEnabled)
                canvas.WireBox(_renderSettings.globalCenter, Vector3.Max(_renderSettings.globalSize, Vector3.one * 0.1f));
        }

        // ════════════════════════════════════════════════════════════
        //  Lifecycle — FieldProvider hooks + LateUpdate snapshot alignment
        // ════════════════════════════════════════════════════════════
        protected override void OnEnable()
        {
#if UNITY_EDITOR
            if (PrefabUtility.IsPartOfPrefabAsset(this)
                || UnityEditor.SceneManagement.PrefabStageUtility.GetPrefabStage(gameObject) != null)
                return;
#endif
            base.OnEnable();
        }

        protected override bool InitializeField()
        {
            _kClearBuffers = _kReprojectAndFade = -1;
            _snappedCenter = ComputeSnappedCenter();
            _hasLastCenter = false;
            _groundDirty = true;
            _groundCaptureCount = _simStepCount = 0;
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
#if UNITY_EDITOR
            _lastEditorTime = 0d;
            EditorApplication.update += EditorTick;
#endif
            return true;
        }

        // Allocate and free outside OnValidate. Global-only fog has no field dependency.
        private bool EnsureLocalField()
        {
            // Dedicated capture camera renders only on explicit requests, never to the game view.
            if (_groundCaptureCamera && _groundCaptureCamera.enabled)
                _groundCaptureCamera.enabled = false;
            if (!_renderSettings.localEnabled || !_computeShader)
            {
                if (_groundHeightRT)
                {
                    ResetGlobals();
                    ReleaseLocal();
                }
                return false;
            }
            if (_kClearBuffers < 0)
            {
                _kClearBuffers = _computeShader.FindKernel("ClearMistBuffers");
                _kReprojectAndFade = _computeShader.FindKernel("ReprojectAndFade");
            }
            if (_capturedLayers != _groundLayerMask.value) _groundDirty = true;
            EnsureCaptureResources();
            EnsureRenderTextures();
            EnsureFlow();
            return true;
        }

        protected override void SimulateField(float time, float deltaTime)
        {
            if (!Application.isPlaying) return;
            _pendingDeltaTime = deltaTime;
            _playStepPending = true;
        }

        private void LateUpdate()
        {
            if (!IsReady || !Application.isPlaying || !EnsureLocalField()) return;
            float dt = _playStepPending ? _pendingDeltaTime : Time.deltaTime;
            _playStepPending = false;
            StepSnapshot(dt, _hasLastCenter);
            PublishField();
        }

        protected override void OnValidate()
        {
            _size = Size;
            _renderSettings.globalSize = Vector3.Max(_renderSettings.globalSize, Vector3.one * 0.1f);
            base.OnValidate();
        }

        protected override void ReleaseField()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
#if UNITY_EDITOR
            EditorApplication.update -= EditorTick;
            _lastEditorTime = 0d;
#endif
            ReleaseLocal();
        }

        private void ReleaseLocal()
        {
            if (_groundCaptureCamera && _groundCaptureCamera.targetTexture == _groundHeightRT)
                _groundCaptureCamera.targetTexture = null;

            ReleaseFlow();
            ReleaseRT(ref _groundHeightRT);
            ReleaseRT(ref _stateA);
            ReleaseRT(ref _stateB);
            ReleaseRT(ref _velA);
            ReleaseRT(ref _velB);
            ReleaseRT(ref _pressureA);
            ReleaseRT(ref _pressureB);

            DestroyUnityObject(ref _groundCaptureMaterial);
            _groundCapturePass = null;
            _allocatedResolution = 0;
            _simAccumulator = 0d;
            GridOffset = Vector2.zero;
            _hasLastCenter = false;
            _playStepPending = false;
        }

        // ════════════════════════════════════════════════════════════
        //  Snapshot stepping — SnappedCenter, GroundHeightRT & 30 Hz compute
        // ════════════════════════════════════════════════════════════
        public void ForceStepSnapshot(float deltaTime, bool runFixedSteps = true)
        {
            if (!IsReady || !EnsureLocalField()) return;
            StepSnapshot(deltaTime, runFixedSteps);
            PublishField();
        }

        private void StepSnapshot(float deltaTime, bool runFixedSteps)
        {
            Vector3 currentCenter = ComputeSnappedCenter();
            if (!_hasLastCenter)
            {
                _lastSnappedCenter = currentCenter;
                _hasLastCenter = true;
            }

            Vector2 worldDelta = new Vector2(
                currentCenter.x - _lastSnappedCenter.x,
                currentCenter.z - _lastSnappedCenter.z);
            Vector2 texel = TexelSize;
            Vector2Int deltaPixels = new Vector2Int(Mathf.RoundToInt(worldDelta.x / texel.x),
                Mathf.RoundToInt(worldDelta.y / texel.y));
            bool domainShifted = deltaPixels.x != 0 || deltaPixels.y != 0;

            // Reproject procedural UVs by the same texel delta as the field, relative to its initial grid.
            GridOffset += Vector2.Scale(deltaPixels, texel);
            _snappedCenter = currentCenter;

            if (_groundDirty || domainShifted || currentCenter.y != _lastSnappedCenter.y)
            {
                _capturedLayers = _groundLayerMask.value;
                CaptureGroundHeight();
                _groundDirty = false;
            }

            if (runFixedSteps)
            {
                _simAccumulator += System.Math.Min(System.Math.Max(0d, (double)deltaTime), MaxCatchUpSeconds);
                _remainingSteps = (int)(_simAccumulator / FixedStepSeconds);
                bool consumedShift = false;
                while (_simAccumulator >= FixedStepSeconds)
                {
                    Vector2Int stepPixels = consumedShift ? Vector2Int.zero : deltaPixels;
                    Vector2 stepWorldDelta = consumedShift ? Vector2.zero : worldDelta;
                    DispatchReprojectAndFade((float)FixedStepSeconds, stepPixels, stepWorldDelta);
                    consumedShift = true;
                    _simAccumulator -= FixedStepSeconds;
                    _remainingSteps--;
                    _simStepCount++;
                }

                // If the domain shifted on a fast frame before reaching 1/30 s, still reproject
                // immediately so state textures never lag behind PublishedCenter.
                if (domainShifted && !consumedShift)
                {
                    DispatchReprojectAndFade(0f, deltaPixels, worldDelta);
                    _simStepCount++;
                }
            }
            else if (domainShifted)
            {
                DispatchReprojectAndFade(0f, deltaPixels, worldDelta);
                _simStepCount++;
            }

            _lastSnappedCenter = _snappedCenter;
        }

        // ════════════════════════════════════════════════════════════
        //  GroundHeightRT capture — zero-cost when stationary
        // ════════════════════════════════════════════════════════════
        private void CaptureGroundHeight()
        {
#if UNITY_EDITOR
            if (PrefabUtility.IsPartOfPrefabAsset(this)
                || UnityEditor.SceneManagement.PrefabStageUtility.GetPrefabStage(gameObject) != null)
            {
                ClearGroundHeightToDefault();
                return;
            }
#endif
            if (_groundCaptureCamera == null || _groundHeightRT == null || _groundCapturePass == null || _groundCaptureMaterial == null)
            {
                ClearGroundHeightToDefault();
                return;
            }

            Vector3 size = Size;
            float camY = _snappedCenter.y + size.y * 0.5f + CaptureNearClip;
            float farClip = size.y + CaptureNearClip;

            Vector3 camPos = new Vector3(_snappedCenter.x, camY, _snappedCenter.z);
            Quaternion camRot = Quaternion.LookRotation(Vector3.down, Vector3.forward);
            _groundCaptureCamera.transform.SetPositionAndRotation(camPos, camRot);
            _groundCaptureCamera.orthographic = true;
            _groundCaptureCamera.orthographicSize = size.z * 0.5f;
            _groundCaptureCamera.aspect = size.x / size.z;
            _groundCaptureCamera.nearClipPlane = CaptureNearClip;
            _groundCaptureCamera.farClipPlane = farClip;
            // Ground and obstacles share culling, then get separate renderer lists.
            _groundCaptureCamera.cullingMask = _obstacleHeight != null ? ~0 : _groundLayerMask.value;
            _groundCaptureCamera.useOcclusionCulling = false;
            _groundCaptureCamera.clearFlags = CameraClearFlags.SolidColor;
            _groundCaptureCamera.backgroundColor = new Color(DefaultGroundY, 0f, 0f, 1f);
            _groundCaptureCamera.allowHDR = false;
            _groundCaptureCamera.allowMSAA = false;
            _groundCaptureCamera.targetTexture = _groundHeightRT;

            var additional = _groundCaptureCamera.GetUniversalAdditionalCameraData();
            if (additional != null)
            {
                additional.SetRenderer(_captureRendererIndex);
                additional.renderPostProcessing = false;
                additional.requiresColorOption = CameraOverrideOption.Off;
                additional.requiresDepthOption = CameraOverrideOption.On;
            }

            _groundCapturePass.Configure(_groundCaptureMaterial, _groundLayerMask, _obstacleHeight, camY, CaptureNearClip, farClip, DefaultGroundY);

            var request = new UniversalRenderPipeline.SingleCameraRequest
            {
                destination = _groundHeightRT
            };
            if (!RenderPipeline.SupportsRenderRequest(_groundCaptureCamera, request))
            {
                ClearGroundHeightToDefault();
                return;
            }

            var bodies = _bodies;
            _captureInFlight = true;
            try
            {
                bodies?.HideFromCapture(true);
                RenderPipeline.SubmitRenderRequest(_groundCaptureCamera, request);
                _groundCaptureCount++;
            }
            finally
            {
                bodies?.HideFromCapture(false);
                _captureInFlight = false;
            }
        }

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (!_captureInFlight || _groundCapturePass == null || camera != _groundCaptureCamera)
                return;

            var additional = camera.GetUniversalAdditionalCameraData();
            if (additional != null && additional.scriptableRenderer != null)
                additional.scriptableRenderer.EnqueuePass(_groundCapturePass);
        }

        private void ClearGroundHeightToDefault()
        {
            if (_groundHeightRT == null) return;
            var prev = RenderTexture.active;
            RenderTexture.active = _groundHeightRT;
            GL.Clear(true, true, new Color(DefaultGroundY, 0f, 0f, 1f));
            if (ObstacleHeightRT)
            {
                RenderTexture.active = ObstacleHeightRT;
                GL.Clear(false, true, new Color(DefaultGroundY, 0f, 0f, 1f));
            }
            RenderTexture.active = prev;
        }

        // ════════════════════════════════════════════════════════════
        //  Compute dispatch — ReprojectAndFade + ping-pong swap
        // ════════════════════════════════════════════════════════════
        private void DispatchReprojectAndFade(float dt, Vector2Int deltaPixels, Vector2 worldDelta)
        {
            int res = Resolution;
            int groups = (res + 7) / 8;

            _computeShader.SetInt(s_ResolutionId, res);
            _computeShader.SetInts(s_DeltaPixelsId, deltaPixels.x, deltaPixels.y);
            _computeShader.SetVector(s_EdgeAbsorbId, EdgeAbsorbPerStep(worldDelta, Size));
            _computeShader.SetFloat(s_DeltaTimeId, dt);
            _computeShader.SetFloat(s_StateRecoverRateId, 0.15f);
            _computeShader.SetFloat(s_VelocityDampingId, 3f);

            _computeShader.SetTexture(_kReprojectAndFade, s_StatePrevId, _stateA);
            _computeShader.SetTexture(_kReprojectAndFade, s_StateNextId, _stateB);
            _computeShader.SetTexture(_kReprojectAndFade, s_VelocityPrevId, _velA);
            _computeShader.SetTexture(_kReprojectAndFade, s_VelocityNextId, _velB);
            _computeShader.SetTexture(_kReprojectAndFade, s_PressurePrevId, _pressureA);
            _computeShader.SetTexture(_kReprojectAndFade, s_PressureNextId, _pressureB);
            _computeShader.Dispatch(_kReprojectAndFade, groups, groups, 1);

            Swap(ref _stateA, ref _stateB);
            Swap(ref _velA, ref _velB);
            Swap(ref _pressureA, ref _pressureB);
            StepFlow(dt, deltaPixels, groups);
        }

        private void ClearSimulationBuffers()
        {
            int res = Resolution;
            int groups = (res + 7) / 8;
            _computeShader.SetInt(s_ResolutionId, res);

            ClearBufferPair(_stateA, _velA, _pressureA, groups);
            ClearBufferPair(_stateB, _velB, _pressureB, groups);
        }

        private void ClearBufferPair(RenderTexture state, RenderTexture vel, RenderTexture pressure, int groups)
        {
            _computeShader.SetTexture(_kClearBuffers, s_StateNextId, state);
            _computeShader.SetTexture(_kClearBuffers, s_VelocityNextId, vel);
            _computeShader.SetTexture(_kClearBuffers, s_PressureNextId, pressure);
            _computeShader.Dispatch(_kClearBuffers, groups, groups, 1);
        }

        // ════════════════════════════════════════════════════════════
        //  Resource ownership — ping-pong RTs & capture material
        // ════════════════════════════════════════════════════════════
        private void EnsureCaptureResources()
        {
            if (_groundCaptureShader == null)
                _groundCaptureShader = Shader.Find("Mist/GroundHeightCapture");

            if (_groundCaptureShader != null && _groundCaptureMaterial == null)
            {
                _groundCaptureMaterial = CoreUtils.CreateEngineMaterial(_groundCaptureShader);
                _groundCaptureMaterial.name = "Mist.GroundHeightCapture";
            }

            if (_groundCaptureMaterial != null && _groundCapturePass == null)
                _groundCapturePass = new MistGroundHeightCapturePass(_groundCaptureMaterial);
        }

        private void EnsureRenderTextures()
        {
            int res = Resolution;
            if (_allocatedResolution == res && _groundHeightRT && _stateA && _velA && _pressureA)
            {
                if (_allocatedSize != Size)
                {
                    _allocatedSize = Size;
                    GridOffset = Vector2.zero;
                    _hasLastCenter = false;
                    _groundDirty = true;
                    ReleaseFlow();
                    ClearSimulationBuffers();
                }
                return;
            }

            if (_groundCaptureCamera && _groundCaptureCamera.targetTexture == _groundHeightRT)
                _groundCaptureCamera.targetTexture = null;
            _allocatedSize = Size;
            _hasLastCenter = false;
            GridOffset = Vector2.zero;

            ReleaseFlow();
            ReleaseRT(ref _groundHeightRT);
            ReleaseRT(ref _stateA);
            ReleaseRT(ref _stateB);
            ReleaseRT(ref _velA);
            ReleaseRT(ref _velB);
            ReleaseRT(ref _pressureA);
            ReleaseRT(ref _pressureB);

            // RenderGraph requires camera target textures to carry a depth buffer.
            _groundHeightRT = CreateRT("Mist_GroundHeight", res, RenderTextureFormat.RFloat, depthBits: 24, randomWrite: false);
            _stateA         = CreateRT("Mist_StateA", res, RenderTextureFormat.ARGBHalf, depthBits: 0, randomWrite: true);
            _stateB         = CreateRT("Mist_StateB", res, RenderTextureFormat.ARGBHalf, depthBits: 0, randomWrite: true);
            _velA           = CreateRT("Mist_VelA", res, RenderTextureFormat.RGHalf, depthBits: 0, randomWrite: true);
            _velB           = CreateRT("Mist_VelB", res, RenderTextureFormat.RGHalf, depthBits: 0, randomWrite: true);
            // RHalf stalls small pressure corrections before a sustained source reaches the boundary.
            _pressureA      = CreateRT("Mist_PressureA", res, RenderTextureFormat.RFloat, depthBits: 0, randomWrite: true);
            _pressureB      = CreateRT("Mist_PressureB", res, RenderTextureFormat.RFloat, depthBits: 0, randomWrite: true);

            _allocatedResolution = res;
            _groundDirty = true;
            ClearGroundHeightToDefault();
            ClearSimulationBuffers();
        }

        // ════════════════════════════════════════════════════════════
        //  Publication and explicit Compute bindings
        // ════════════════════════════════════════════════════════════
        protected override void PublishField()
        {
            if (!LocalReady)
            {
                ResetGlobals();
                return;
            }

            ComputeMappingVectors(out Vector4 worldToUV, out Vector4 domainParams,
                out Vector4 texelParams, out Vector4 heightParams, out Vector4 verticalBounds);

            Shader.SetGlobalTexture(MistFieldBindings.GroundHeightTexId, _groundHeightRT);
            Shader.SetGlobalTexture(MistFieldBindings.ObstacleHeightTexId, ObstacleTexture);
            Shader.SetGlobalTexture(MistFieldBindings.StateTexId, _stateA);
            Shader.SetGlobalTexture(MistFieldBindings.VelocityTexId, _velA);
            Shader.SetGlobalTexture(MistFieldBindings.PressureTexId, _pressureA);
            Shader.SetGlobalVector(MistFieldBindings.WorldToUVId, worldToUV);
            Shader.SetGlobalVector(MistFieldBindings.DomainParamsId, domainParams);
            Shader.SetGlobalVector(MistFieldBindings.TexelParamsId, texelParams);
            Shader.SetGlobalVector(MistFieldBindings.HeightParamsId, heightParams);
            Shader.SetGlobalVector(MistFieldBindings.VerticalBoundsId, verticalBounds);
            Shader.SetGlobalFloat(MistFieldBindings.ValidId, 1f);
            Shader.SetGlobalFloat(MistFieldBindings.TimeId, SampleTime);
            Shader.SetGlobalFloat(MistFieldBindings.VersionId, Version);
        }

        public override void BindCompute(ComputeShader shader, int kernel)
        {
            if (!LocalReady)
            {
                MistFieldBindings.Instance.BindNeutral(shader, kernel);
                return;
            }

            ComputeMappingVectors(out Vector4 worldToUV, out Vector4 domainParams,
                out Vector4 texelParams, out Vector4 heightParams, out Vector4 verticalBounds);

            shader.SetTexture(kernel, MistFieldBindings.GroundHeightTexId, _groundHeightRT);
            shader.SetTexture(kernel, MistFieldBindings.ObstacleHeightTexId, ObstacleTexture);
            shader.SetTexture(kernel, MistFieldBindings.StateTexId, _stateA);
            shader.SetTexture(kernel, MistFieldBindings.VelocityTexId, _velA);
            shader.SetTexture(kernel, MistFieldBindings.PressureTexId, _pressureA);
            shader.SetVector(MistFieldBindings.WorldToUVId, worldToUV);
            shader.SetVector(MistFieldBindings.DomainParamsId, domainParams);
            shader.SetVector(MistFieldBindings.TexelParamsId, texelParams);
            shader.SetVector(MistFieldBindings.HeightParamsId, heightParams);
            shader.SetVector(MistFieldBindings.VerticalBoundsId, verticalBounds);
            shader.SetFloat(MistFieldBindings.ValidId, 1f);
            shader.SetFloat(MistFieldBindings.TimeId, SampleTime);
            shader.SetFloat(MistFieldBindings.VersionId, Version);
        }

        public override void ResetGlobals() => MistFieldBindings.Instance.BindNeutralGlobals();

        private void ComputeMappingVectors(out Vector4 worldToUV, out Vector4 domainParams,
            out Vector4 texelParams, out Vector4 heightParams, out Vector4 verticalBounds)
        {
            Vector3 size = Size;
            float minY = _snappedCenter.y - size.y * 0.5f;
            worldToUV = new Vector4(_snappedCenter.x - size.x * 0.5f, _snappedCenter.z - size.z * 0.5f,
                1f / size.x, 1f / size.z);
            domainParams = new Vector4(_snappedCenter.x, _snappedCenter.y, _snappedCenter.z, size.x);
            texelParams = new Vector4(Resolution, 1f / Resolution, TexelSize.x, DomainFadeWidth);
            heightParams = new Vector4(size.z, TexelSize.y, BaseThickness, HeightFade);
            verticalBounds = new Vector4(minY, minY + size.y, minY, 0f);
        }

        // ════════════════════════════════════════════════════════════
        //  Edit-mode preview — 30 Hz follow-target & ground sync
        // ════════════════════════════════════════════════════════════
#if UNITY_EDITOR
        private void EditorTick()
        {
            if (!IsReady || Application.isPlaying || !EnsureLocalField())
                return;

            double now = EditorApplication.timeSinceStartup;
            if (_lastEditorTime <= 0d)
            {
                _lastEditorTime = now;
                return;
            }

            double elapsed = now - _lastEditorTime;
            _lastEditorTime = now;
            if (elapsed <= 0d) return;

            Vector3 currentCenter = ComputeSnappedCenter();
            bool shifted = currentCenter != _lastSnappedCenter;
            bool updateGround = _groundDirty || shifted;
            if (!updateGround && !_displacementA) return;

            int previousStep = _simStepCount;
            StepSnapshot((float)elapsed, runFixedSteps: true);
            if (!updateGround && previousStep == _simStepCount)
                return;
            PublishField();
            SceneView.RepaintAll();
            if (_displacementA) EditorApplication.QueuePlayerLoopUpdate();
        }
#endif

        // ════════════════════════════════════════════════════════════
        //  Math & RT helpers
        // ════════════════════════════════════════════════════════════
        private Vector3 ComputeSnappedCenter()
        {
            Vector3 center = _followTarget != null ? _followTarget.position : transform.position;
            Vector2 texel = TexelSize;
            center.x = Mathf.Round(center.x / texel.x) * texel.x;
            center.z = Mathf.Round(center.z / texel.y) * texel.y;
            return center;
        }

        private static Vector2 EdgeAbsorbPerStep(Vector2 delta, Vector3 size)
        {
            return new Vector2(Mathf.Abs(delta.x) / size.x, Mathf.Abs(delta.y) / size.z)
                * (DomainBandAbsorb / DomainFadeWidth);
        }

        private static RenderTexture CreateRT(string name, int res, RenderTextureFormat format, int depthBits, bool randomWrite)
        {
            var rt = new RenderTexture(res, res, depthBits, format)
            {
                name = name,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                autoGenerateMips = false,
                enableRandomWrite = randomWrite,
                hideFlags = HideFlags.HideAndDontSave,
            };
            rt.Create();
            return rt;
        }

        private static void ReleaseRT(ref RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            if (Application.isPlaying) Destroy(rt);
            else DestroyImmediate(rt);
            rt = null;
        }

        private static void DestroyUnityObject<T>(ref T obj) where T : Object
        {
            if (obj == null) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
            obj = null;
        }

        private static void Swap(ref RenderTexture a, ref RenderTexture b)
        {
            RenderTexture tmp = a;
            a = b;
            b = tmp;
        }
    }
}
