using UnityEngine;
using Mine.CamController;

namespace Mine.MotionController
{
    /// <summary>将物体速度和碰撞转换为 ToonMotion 的逐物体形变参数。</summary>
    [DisallowMultipleComponent]
    public sealed class MotionController : MonoBehaviour
    {
        [Header("引用")]
        [SerializeField] private Renderer _targetRenderer;
        [SerializeField] private Rigidbody _body;

        [Header("运动形变")]
        [SerializeField, Min(0.01f)] private float _referenceSpeed = 6f;
        [SerializeField, Range(0f, 0.35f)] private float _verticalStretch = 0.22f;
        [SerializeField, Range(0f, 0.5f)] private float _followThrough = 0.38f;
        [SerializeField, Min(0.01f)] private float _followThroughTime = 0.12f;
        [SerializeField, Min(0.01f)] private float _shapeBlendTime = 0.08f;

        [Header("碰撞形变")]
        [SerializeField, Min(0.01f)] private float _referenceImpactSpeed = 5f;
        [SerializeField, Range(0f, 0.6f)] private float _impactSquash = 0.42f;
        [SerializeField, Min(0.04f)] private float _impactDuration = 0.48f;

        private const float MinScaleY = 0.4f;
        private const float MaxScaleY = 1.6f;
        private const float MaxShear = 0.5f;
        private const float ImpactAttack = 0.18f;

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
        private float _impactProgress;
        private float _impactFromScale;
        private float _impactToScale;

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
            _impactProgress = 1f;
            _shape = RestShape;

            _originalBounds = _renderer.localBounds;
            _pivotOS = _originalBounds.center;
            _pivotOS.y = _originalBounds.min.y;
            _deformedBounds = CalculateBounds(_originalBounds);
            _renderer.localBounds = _deformedBounds;
            WriteShape(RestShape, RestShape);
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

            float stretch = Mathf.Clamp01(Mathf.Abs(velocityOS.y) / referenceSpeed) * _verticalStretch;
            float scaleY = EvaluateVerticalScale(1f + stretch, deltaTime, blendWeight);

            Vector4 nextShape = new Vector4(Mathf.Clamp(scaleY, MinScaleY, MaxScaleY), shear.x, shear.y, 0f);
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
        // 纵向形变 — 落地从可见缩放开始，起跳可接管回弹
        // ════════════════════════════════════════════════════════════

        /// <summary>用 0～1 的强度触发一次压缩与弹性回弹，可由脚本或动画事件调用。</summary>
        public void PlayImpact(float strength)
        {
            if (strength <= 0f)
                return;

            _impactFromScale = _shape.x;
            _impactToScale = 1f - _impactSquash * Mathf.Clamp01(strength);
            _impactProgress = 0f;
        }

        private void HandleJumpStarted()
        {
            _impactProgress = 1f;
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (!isActiveAndEnabled || _renderer == null)
                return;

            float impactSpeed = 0f;
            Vector3 up = _renderer.transform.up;
            for (int i = 0; i < collision.contactCount; i++)
            {
                Vector3 normal = collision.GetContact(i).normal;
                if (Vector3.Dot(normal, up) > 0.5f)
                    impactSpeed = Mathf.Max(impactSpeed, Mathf.Abs(Vector3.Dot(collision.relativeVelocity, normal)));
            }

            PlayImpact(impactSpeed / Mathf.Max(0.01f, _referenceImpactSpeed));
        }

        private float EvaluateVerticalScale(float travelScale, float deltaTime, float blendWeight)
        {
            _impactProgress = Mathf.Clamp01(_impactProgress + deltaTime / Mathf.Max(0.04f, _impactDuration));
            if (_impactProgress >= 1f)
                return Mathf.Lerp(_shape.x, travelScale, blendWeight);

            if (_impactProgress < ImpactAttack)
            {
                float t = _impactProgress / ImpactAttack;
                float eased = t < 0.5f ? 4f * t * t * t : 1f - 4f * (1f - t) * (1f - t) * (1f - t);
                return Mathf.Lerp(_impactFromScale, _impactToScale, eased);
            }

            float release = (_impactProgress - ImpactAttack) / (1f - ImpactAttack);
            float elastic = Mathf.Pow(2f, -9f * release) * Mathf.Cos(release * (20f * Mathf.PI / 3f));
            return Mathf.LerpUnclamped(travelScale, _impactToScale, elastic);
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
            _block.SetVector(PivotId, new Vector4(_pivotOS.x, _pivotOS.y, _pivotOS.z, 0f));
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
