using UnityEngine;
using Mine.CamController;

namespace Mine.MotionController
{
    /// <summary>将物体速度和碰撞转换为 ToonMotion 的逐物体形变参数。</summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(50)]
    public sealed class MotionController : MonoBehaviour
    {
        [Header("引用")]
        [SerializeField] private Renderer _targetRenderer;
        [SerializeField] private Rigidbody _body;

        [Header("水平形变")]
        [SerializeField, Min(0.01f)] private float _referenceSpeed = 6f;
        [SerializeField, Range(0f, 0.5f)] private float _followThrough = 0.38f;
        [SerializeField, Min(0.01f)] private float _followThroughTime = 0.12f;
        [SerializeField, Min(0.01f)] private float _shapeBlendTime = 0.08f;

        [Header("纵向弹性")]
        [Tooltip("纵向自然频率（Hz）。数值越高，受相同冲量时形变越浅、回弹越快。")]
        [SerializeField, Min(0.1f)] private float _axialFrequency = 2f;
        [Tooltip("纵向阻尼比。1 为临界阻尼，较低的数值保留更多回弹。")]
        [SerializeField, Range(0.05f, 1f)] private float _axialDampingRatio = 0.38f;
        [Tooltip("达到参考下落速度时的额外纵向拉伸。横截面沿用弹簧形变，额外拉伸可以增加体积。")]
        [SerializeField, Range(0f, 0.35f)] private float _fallStretch = 0.22f;

        private const float MinScaleY = 0.4f;
        private const float MaxScaleY = 1.6f;
        private const float MaxShear = 0.5f;
        private const float ManualImpactSpeed = 5f;
        // 底部固定且位移与高度成正比时，均匀质量的投影系数为 (1/2)/(1/3)。
        private const float AxialParticipation = 1.5f;

        private static readonly float MinAxialStrain = Mathf.Log(MinScaleY);
        private static readonly float MaxAxialStrain = Mathf.Log(MaxScaleY);

        private static readonly int ShapeId = Shader.PropertyToID("_ToonMotionShape");
        private static readonly int PrevShapeId = Shader.PropertyToID("_ToonMotionPrevShape");
        private static readonly int PivotId = Shader.PropertyToID("_ToonMotionPivotOS");
        private static readonly Vector4 RestShape = new Vector4(1f, 0f, 0f, 0f);

        private Renderer _renderer;
        private RigidbodyMover _mover;
        private MaterialPropertyBlock _block;
        private Bounds _originalBounds;
        private Bounds _deformedBounds;
        private Vector3 _pivotOS;
        private Vector3 _lastPositionWS;
        private Vector3 _laggedVelocityWS;
        private Vector4 _shape;
        private float _previousAxialStrain;
        private float _axialStrain;
        private float _axialRate;
        private float _pendingAxialRateChange;
        private float _appliedFallStretch;

        // ════════════════════════════════════════════════════════════
        // 生命周期 — 初始化、逐帧更新与还原
        // ════════════════════════════════════════════════════════════

        private void OnEnable()
        {
            _renderer = _targetRenderer != null ? _targetRenderer : GetComponent<Renderer>();
            if (_renderer == null)
                return;

            if (_body == null)
                _body = GetComponentInParent<Rigidbody>();

            if (_body != null && _body.TryGetComponent(out _mover))
                _mover.JumpStarted += HandleJumpStarted;

            _block ??= new MaterialPropertyBlock();
            _lastPositionWS = transform.position;
            _laggedVelocityWS = ReadVelocity(0f);
            _previousAxialStrain = 0f;
            _axialStrain = 0f;
            _axialRate = 0f;
            _pendingAxialRateChange = 0f;
            _appliedFallStretch = 0f;
            _shape = RestShape;

            _originalBounds = _renderer.localBounds;
            _pivotOS = _originalBounds.center;
            _pivotOS.y = _originalBounds.min.y;
            _deformedBounds = CalculateBounds(_originalBounds);
            _renderer.localBounds = _deformedBounds;
            WriteShape(RestShape, RestShape);
        }

        private void FixedUpdate()
        {
            if (_renderer == null)
                return;

            _previousAxialStrain = _axialStrain;
            _axialRate += _pendingAxialRateChange;
            _pendingAxialRateChange = 0f;
            if (_axialStrain != 0f || _axialRate != 0f)
                AdvanceAxialSpring(Time.fixedDeltaTime);
        }

        private void LateUpdate()
        {
            if (_renderer == null)
                return;

            float deltaTime = Time.deltaTime;
            Vector3 velocityWS = ReadVelocity(deltaTime);
            _lastPositionWS = transform.position;
            float referenceSpeed = Mathf.Max(0.01f, _referenceSpeed);
            float blendWeight = BlendWeight(deltaTime, _shapeBlendTime);
            Vector3 velocityOS = _renderer.transform.InverseTransformDirection(velocityWS);
            Vector2 targetShear = CalculateTargetShear(velocityWS, velocityOS, referenceSpeed);
            Vector2 shear = Vector2.Lerp(new Vector2(_shape.y, _shape.z), targetShear, blendWeight);
            _laggedVelocityWS = Vector3.Lerp(_laggedVelocityWS, velocityWS, BlendWeight(deltaTime, _followThroughTime));

            float physicsPhase = (float)((Time.timeAsDouble - Time.fixedTimeAsDouble) / Time.fixedDeltaTime);
            float springScaleY = Mathf.Clamp(Mathf.Exp(Mathf.Lerp(_previousAxialStrain, _axialStrain, physicsPhase)), MinScaleY, MaxScaleY);
            float fallStretchTarget = Mathf.Clamp01(-velocityOS.y / referenceSpeed) * _fallStretch;
            _appliedFallStretch = Mathf.Lerp(_appliedFallStretch, fallStretchTarget, blendWeight);
            float extraStretch = Mathf.Min(_appliedFallStretch, MaxScaleY / springScaleY - 1f);

            Vector4 nextShape = new Vector4(springScaleY * (1f + extraStretch), shear.x, shear.y, extraStretch);
            WriteShape(nextShape, _shape);
            _shape = nextShape;
        }

        private void OnDisable()
        {
            if (_mover != null)
                _mover.JumpStarted -= HandleJumpStarted;
            _mover = null;

            if (_renderer == null)
                return;

            WriteShape(RestShape, RestShape);
            if (_renderer.localBounds.Equals(_deformedBounds))
            {
                _renderer.ResetLocalBounds();
                if (!_renderer.localBounds.Equals(_originalBounds))
                    _renderer.localBounds = _originalBounds;
            }
            _renderer = null;
        }

        // ════════════════════════════════════════════════════════════
        // 水平形变 — 只沿驱动方向取加速量，松键和减速时回正
        // ════════════════════════════════════════════════════════════

        private Vector2 CalculateTargetShear(Vector3 velocityWS, Vector3 velocityOS, float referenceSpeed)
        {
            Vector3 driveOS = _mover != null && _mover.isActiveAndEnabled
                ? _renderer.transform.InverseTransformDirection(_mover.MovementIntentWS)
                : velocityOS;
            Vector2 driveDirection = new Vector2(driveOS.x, driveOS.z).normalized;
            Vector3 speedChangeOS = _renderer.transform.InverseTransformDirection(velocityWS - _laggedVelocityWS);
            float speedGain = Vector2.Dot(new Vector2(speedChangeOS.x, speedChangeOS.z), driveDirection);
            float amount = Mathf.Clamp01(speedGain / referenceSpeed) * Mathf.Clamp(_followThrough, 0f, MaxShear);
            return -driveDirection * amount;
        }

        private static float BlendWeight(float deltaTime, float blendTime)
            => 1f - Mathf.Exp(-deltaTime / Mathf.Max(0.01f, blendTime));

        // ════════════════════════════════════════════════════════════
        // 纵向形变 — 落地和蹬地冲量作用于同一个阻尼模态
        // ════════════════════════════════════════════════════════════

        /// <summary>用 0～1 的强度触发一次压缩与弹性回弹，可由脚本或动画事件调用。</summary>
        public void PlayImpact(float strength)
        {
            QueueAxialCompression(ManualImpactSpeed * Mathf.Clamp01(strength));
        }

        private void HandleJumpStarted()
        {
            QueueAxialCompression(Vector3.Dot(_mover.JumpVelocityChangeWS, _renderer.transform.up));
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (!isActiveAndEnabled || _renderer == null)
                return;

            Vector3 up = _renderer.transform.up;
            for (int i = 0; i < collision.contactCount; i++)
            {
                Vector3 normal = collision.GetContact(i).normal;
                if (Vector3.Dot(normal, up) > 0.5f)
                {
                    float speedChange = _body != null && !_body.isKinematic
                        ? Mathf.Abs(Vector3.Dot(collision.impulse, up)) / _body.mass
                        : Mathf.Abs(Vector3.Dot(collision.relativeVelocity, up));
                    QueueAxialCompression(speedChange);
                    return;
                }
            }
        }

        private void QueueAxialCompression(float speedChange)
        {
            if (_renderer == null || speedChange <= 0f)
                return;

            float height = _renderer.transform.TransformVector(Vector3.up * _originalBounds.size.y).magnitude;
            _pendingAxialRateChange -= AxialParticipation * speedChange / Mathf.Max(0.01f, height);
        }

        private void AdvanceAxialSpring(float deltaTime)
        {
            float omega = 2f * Mathf.PI * Mathf.Max(0.1f, _axialFrequency);
            float dampingRatio = Mathf.Clamp(_axialDampingRatio, 0.05f, 1f);
            float decayRate = dampingRatio * omega;
            float envelope = Mathf.Exp(-decayRate * deltaTime);
            float initialSlope = _axialRate + decayRate * _axialStrain;

            // 欠阻尼的闭式解在临界阻尼处收敛到 sin(wt)/w = t。
            float dampedOmega = omega * Mathf.Sqrt(1f - dampingRatio * dampingRatio);
            float phase = dampedOmega * deltaTime;
            float cosPhase = Mathf.Cos(phase);
            float sinOverOmega = dampedOmega > 0.0001f ? Mathf.Sin(phase) / dampedOmega : deltaTime;
            float displacement = _axialStrain * cosPhase + initialSlope * sinOverOmega;
            float rate = _axialRate * cosPhase - (dampedOmega * dampedOmega * _axialStrain + decayRate * initialSlope) * sinOverOmega;
            _axialStrain = envelope * displacement;
            _axialRate = envelope * rate;

            if (_axialStrain < MinAxialStrain)
            {
                _axialStrain = MinAxialStrain;
                _axialRate = Mathf.Max(0f, _axialRate);
            }
            else if (_axialStrain > MaxAxialStrain)
            {
                _axialStrain = MaxAxialStrain;
                _axialRate = Mathf.Min(0f, _axialRate);
            }
            else if (Mathf.Abs(_axialStrain) < 0.00001f && Mathf.Abs(_axialRate) < 0.0001f)
            {
                _axialStrain = 0f;
                _axialRate = 0f;
            }
        }

        // ════════════════════════════════════════════════════════════
        // 渲染绑定 — 传递形变状态，提供覆盖最大形变的局部包围盒
        // ════════════════════════════════════════════════════════════

        private Vector3 ReadVelocity(float deltaTime)
        {
            if (_body != null && !_body.isKinematic)
                return _body.linearVelocity;

            return deltaTime > 0f ? (transform.position - _lastPositionWS) / deltaTime : Vector3.zero;
        }

        private void WriteShape(Vector4 shape, Vector4 previousShape)
        {
            _renderer.GetPropertyBlock(_block);
            _block.SetVector(ShapeId, shape);
            _block.SetVector(PrevShapeId, previousShape);
            _block.SetVector(PivotId, new Vector4(_pivotOS.x, _pivotOS.y, _pivotOS.z, _originalBounds.size.y));
            _renderer.SetPropertyBlock(_block);
        }

        private Bounds CalculateBounds(Bounds source)
        {
            float maxRadialScale = 1f / Mathf.Sqrt(MinScaleY);
            float maxHorizontalOffset = source.size.y * MaxShear;
            float extentX = source.extents.x * maxRadialScale + maxHorizontalOffset;
            float extentZ = source.extents.z * maxRadialScale + maxHorizontalOffset;
            var result = new Bounds();
            result.SetMinMax(_pivotOS + new Vector3(-extentX, 0f, -extentZ),
                _pivotOS + new Vector3(extentX, source.size.y * MaxScaleY, extentZ));
            return result;
        }
    }
}
