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

        [Header("阻力项")]
        [Tooltip("达到 Reference Speed 时的持续后倾幅度。低速时按水平速度的平方减弱，0 关闭。")]
        [SerializeField, Range(0f, MaxShear)] private float _dragBend = 0.10f;

        [Header("碰撞弹性")]
        [Tooltip("弹性模态的自然频率（Hz）。数值越高，受相同冲量时形变越浅、回弹越快。")]
        [SerializeField, Min(0.1f)] private float _axialFrequency = 2f;
        [Tooltip("弹性模态的阻尼比。1 为临界阻尼，较低的数值保留更多回弹。")]
        [SerializeField, Range(0.05f, 1f)] private float _axialDampingRatio = 0.38f;
        [Tooltip("达到参考下落速度时的额外纵向拉伸。横截面沿用弹簧形变，额外拉伸可以增加体积。")]
        [SerializeField, Range(0f, 0.35f)] private float _fallStretch = 0.22f;

        private const float MinScaleY = 0.4f;
        private const float MaxScaleY = 1.6f;
        private const float MaxShear = 0.5f;
        private const float ManualImpactSpeed = 5f;
        // 底部固定且位移与高度成正比时，均匀质量的投影系数为 (1/2)/(1/3)。
        private const float AxialParticipation = 1.5f;
        // 对横向弯曲基函数 t²(3−t)/2，均匀质量的投影系数为 (3/8)/(33/140)。
        private const float BendParticipation = 35f / 22f;

        private static readonly float MinAxialStrain = Mathf.Log(MinScaleY);
        private static readonly float MaxAxialStrain = Mathf.Log(MaxScaleY);

        private static readonly int ShapeId = Shader.PropertyToID("_ToonMotionShape");
        private static readonly int PrevShapeId = Shader.PropertyToID("_ToonMotionPrevShape");
        private static readonly int PivotId = Shader.PropertyToID("_ToonMotionPivotOS");
        private static readonly int PrevRow0Id = Shader.PropertyToID("_ToonMotionPrevRow0");
        private static readonly int PrevRow1Id = Shader.PropertyToID("_ToonMotionPrevRow1");
        private static readonly int PrevRow2Id = Shader.PropertyToID("_ToonMotionPrevRow2");
        private static readonly int PrevRow3Id = Shader.PropertyToID("_ToonMotionPrevRow3");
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
        private Vector2 _steeringBend;
        private Vector3 _previousElasticStrainOS;
        private Vector3 _elasticStrainOS;
        private Vector3 _elasticRateOS;
        private Vector3 _pendingElasticRateOS;
        private float _appliedFallStretch;
        private Matrix4x4 _previousObjectToWorld;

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
            _steeringBend = Vector2.zero;
            _previousElasticStrainOS = Vector3.zero;
            _elasticStrainOS = Vector3.zero;
            _elasticRateOS = Vector3.zero;
            _pendingElasticRateOS = Vector3.zero;
            _appliedFallStretch = 0f;
            _shape = RestShape;

            _originalBounds = _renderer.localBounds;
            _pivotOS = _originalBounds.center;
            _pivotOS.y = _originalBounds.min.y;
            _deformedBounds = CalculateBounds(_originalBounds);
            _renderer.localBounds = _deformedBounds;
            _previousObjectToWorld = _renderer.transform.localToWorldMatrix;
            WriteShape(RestShape, RestShape, _previousObjectToWorld);
        }

        private void FixedUpdate()
        {
            if (_renderer == null)
                return;

            _previousElasticStrainOS = _elasticStrainOS;
            _elasticRateOS += _pendingElasticRateOS;
            _pendingElasticRateOS = Vector3.zero;
            if (_elasticStrainOS.sqrMagnitude > 0f || _elasticRateOS.sqrMagnitude > 0f)
                AdvanceElasticSpring(Time.fixedDeltaTime);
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
            Vector2 targetShear = CalculateTargetShear(velocityWS, velocityOS, referenceSpeed)
                + CalculateDragBend(velocityOS, referenceSpeed);
            _steeringBend = Vector2.Lerp(_steeringBend, targetShear, blendWeight);
            _laggedVelocityWS = Vector3.Lerp(_laggedVelocityWS, velocityWS, BlendWeight(deltaTime, _followThroughTime));

            float physicsPhase = (float)((Time.timeAsDouble - Time.fixedTimeAsDouble) / Time.fixedDeltaTime);
            Vector3 strainOS = Vector3.Lerp(_previousElasticStrainOS, _elasticStrainOS, physicsPhase);
            Vector2 bend = Vector2.ClampMagnitude(_steeringBend + new Vector2(strainOS.x, strainOS.z), MaxShear);
            float springScaleY = Mathf.Clamp(Mathf.Exp(strainOS.y), MinScaleY, MaxScaleY);
            float fallStretchTarget = Mathf.Clamp01(-velocityOS.y / referenceSpeed) * _fallStretch;
            _appliedFallStretch = Mathf.Lerp(_appliedFallStretch, fallStretchTarget, blendWeight);
            float extraStretch = Mathf.Min(_appliedFallStretch, MaxScaleY / springScaleY - 1f);

            Vector4 nextShape = new Vector4(springScaleY * (1f + extraStretch), bend.x, bend.y, extraStretch);
            Matrix4x4 objectToWorld = _renderer.transform.localToWorldMatrix;
            WriteShape(nextShape, _shape, _previousObjectToWorld);
            _shape = nextShape;
            _previousObjectToWorld = objectToWorld;
        }

        private void OnDisable()
        {
            if (_mover != null)
                _mover.JumpStarted -= HandleJumpStarted;
            _mover = null;

            if (_renderer == null)
                return;

            WriteShape(RestShape, RestShape, _renderer.transform.localToWorldMatrix);
            if (_renderer.localBounds.Equals(_deformedBounds))
            {
                _renderer.ResetLocalBounds();
                if (!_renderer.localBounds.Equals(_originalBounds))
                    _renderer.localBounds = _originalBounds;
            }
            _renderer = null;
        }

        // ════════════════════════════════════════════════════════════
        // 水平形变 — 沿驱动方向取加速量，叠加速度驱动的阻力项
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

        private Vector2 CalculateDragBend(Vector3 velocityOS, float referenceSpeed)
        {
            Vector2 horizontalVelocity = new Vector2(velocityOS.x, velocityOS.z);
            float speed = horizontalVelocity.magnitude;
            float speedRatio = Mathf.Clamp01(speed / referenceSpeed);
            float amplitude = Mathf.Clamp(_dragBend, 0f, MaxShear) * speedRatio * speedRatio;
            return -horizontalVelocity * (amplitude / Mathf.Max(speed, 0.00001f));
        }

        private static float BlendWeight(float deltaTime, float blendTime)
            => 1f - Mathf.Exp(-deltaTime / Mathf.Max(0.01f, blendTime));

        // ════════════════════════════════════════════════════════════
        // 碰撞形变 — 支撑方向压缩，横向合冲量决定双截面弯曲
        // ════════════════════════════════════════════════════════════

        /// <summary>用 0～1 的强度触发一次压缩与弹性回弹，可由脚本或动画事件调用。</summary>
        public void PlayImpact(float strength)
        {
            QueueElasticVelocityChange(Vector3.up * (ManualImpactSpeed * Mathf.Clamp01(strength)));
        }

        private void HandleJumpStarted()
        {
            float speedChange = Vector3.Dot(_mover.JumpVelocityChangeWS, _renderer.transform.up);
            QueueElasticVelocityChange(Vector3.up * Mathf.Max(0f, speedChange));
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (!isActiveAndEnabled || _renderer == null)
                return;

            Vector3 up = _renderer.transform.up;
            Vector3 normalSum = Vector3.zero;
            bool hasSupport = false;
            for (int i = 0; i < collision.contactCount; i++)
            {
                Vector3 normal = collision.GetContact(i).normal;
                normalSum += normal;
                hasSupport |= Vector3.Dot(normal, up) > 0.5f;
            }

            Vector3 velocityChangeWS = _body != null && !_body.isKinematic
                ? collision.impulse / _body.mass
                : Vector3.Project(collision.relativeVelocity, normalSum);
            if (Vector3.Dot(velocityChangeWS, normalSum) < 0f)
                velocityChangeWS = -velocityChangeWS;

            Vector3 velocityChangeOS = _renderer.transform.InverseTransformDirection(velocityChangeWS);
            velocityChangeOS.y = hasSupport ? Mathf.Max(0f, velocityChangeOS.y) : 0f;
            QueueElasticVelocityChange(velocityChangeOS);
        }

        private void QueueElasticVelocityChange(Vector3 velocityChangeOS)
        {
            if (_renderer == null || velocityChangeOS.sqrMagnitude == 0f)
                return;

            float height = _renderer.transform.TransformVector(Vector3.up * _originalBounds.size.y).magnitude;
            Vector3 participation = new Vector3(BendParticipation, AxialParticipation, BendParticipation);
            _pendingElasticRateOS -= Vector3.Scale(velocityChangeOS, participation) / Mathf.Max(0.01f, height);
        }

        private void AdvanceElasticSpring(float deltaTime)
        {
            float omega = 2f * Mathf.PI * Mathf.Max(0.1f, _axialFrequency);
            float dampingRatio = Mathf.Clamp(_axialDampingRatio, 0.05f, 1f);
            float decayRate = dampingRatio * omega;
            float envelope = Mathf.Exp(-decayRate * deltaTime);
            Vector3 initialSlope = _elasticRateOS + decayRate * _elasticStrainOS;

            // 欠阻尼的闭式解在临界阻尼处收敛到 sin(wt)/w = t。
            float dampedOmega = omega * Mathf.Sqrt(1f - dampingRatio * dampingRatio);
            float phase = dampedOmega * deltaTime;
            float cosPhase = Mathf.Cos(phase);
            float sinOverOmega = dampedOmega > 0.0001f ? Mathf.Sin(phase) / dampedOmega : deltaTime;
            Vector3 displacement = _elasticStrainOS * cosPhase + initialSlope * sinOverOmega;
            Vector3 rate = _elasticRateOS * cosPhase - (dampedOmega * dampedOmega * _elasticStrainOS + decayRate * initialSlope) * sinOverOmega;
            _elasticStrainOS = envelope * displacement;
            _elasticRateOS = envelope * rate;

            if (_elasticStrainOS.y < MinAxialStrain)
            {
                _elasticStrainOS.y = MinAxialStrain;
                _elasticRateOS.y = Mathf.Max(0f, _elasticRateOS.y);
            }
            else if (_elasticStrainOS.y > MaxAxialStrain)
            {
                _elasticStrainOS.y = MaxAxialStrain;
                _elasticRateOS.y = Mathf.Min(0f, _elasticRateOS.y);
            }

            Vector2 bend = new Vector2(_elasticStrainOS.x, _elasticStrainOS.z);
            if (bend.sqrMagnitude > MaxShear * MaxShear)
            {
                Vector2 direction = bend.normalized;
                Vector2 bendRate = new Vector2(_elasticRateOS.x, _elasticRateOS.z);
                bendRate -= Mathf.Max(0f, Vector2.Dot(bendRate, direction)) * direction;
                _elasticStrainOS.x = MaxShear * direction.x;
                _elasticStrainOS.z = MaxShear * direction.y;
                _elasticRateOS.x = bendRate.x;
                _elasticRateOS.z = bendRate.y;
            }

            if (_elasticStrainOS.sqrMagnitude < 1e-10f && _elasticRateOS.sqrMagnitude < 1e-8f)
            {
                _elasticStrainOS = Vector3.zero;
                _elasticRateOS = Vector3.zero;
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

        private void WriteShape(Vector4 shape, Vector4 previousShape, Matrix4x4 previousObjectToWorld)
        {
            _renderer.GetPropertyBlock(_block);
            _block.SetVector(ShapeId, shape);
            _block.SetVector(PrevShapeId, previousShape);
            _block.SetVector(PivotId, new Vector4(_pivotOS.x, _pivotOS.y, _pivotOS.z, _originalBounds.size.y));
            _block.SetVector(PrevRow0Id, previousObjectToWorld.GetRow(0));
            _block.SetVector(PrevRow1Id, previousObjectToWorld.GetRow(1));
            _block.SetVector(PrevRow2Id, previousObjectToWorld.GetRow(2));
            _block.SetVector(PrevRow3Id, previousObjectToWorld.GetRow(3));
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
