using UnityEngine;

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
        private MaterialPropertyBlock _block;
        private Bounds _originalBounds;
        private Bounds _deformedBounds;
        private Vector3 _pivotOS;
        private Vector3 _lastPositionWS;
        private Vector3 _laggedVelocityWS;
        private Vector4 _shape;
        private float _impactProgress;
        private float _impactFrom;
        private float _impactTo;
        private float _impactOffset;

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

            _block ??= new MaterialPropertyBlock();
            _lastPositionWS = transform.position;
            _laggedVelocityWS = ReadVelocity(0f);
            _impactProgress = 1f;
            _impactOffset = 0f;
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

            Transform renderTransform = _renderer.transform;
            Vector3 lagOS = renderTransform.InverseTransformDirection(_laggedVelocityWS - velocityWS);
            float referenceSpeed = Mathf.Max(0.01f, _referenceSpeed);
            Vector2 shear = Vector2.ClampMagnitude(new Vector2(lagOS.x, lagOS.z) / referenceSpeed, 1f)
                * Mathf.Clamp(_followThrough, 0f, MaxShear);
            float followWeight = 1f - Mathf.Exp(-deltaTime / Mathf.Max(0.01f, _followThroughTime));
            _laggedVelocityWS = Vector3.Lerp(_laggedVelocityWS, velocityWS, followWeight);

            float verticalSpeed = Vector3.Dot(velocityWS, renderTransform.up);
            float stretch = Mathf.Clamp01(Mathf.Abs(verticalSpeed) / referenceSpeed) * _verticalStretch;
            AdvanceImpact(deltaTime);
            float scaleY = Mathf.Clamp(1f + stretch + _impactOffset, MinScaleY, MaxScaleY);

            Vector4 nextShape = new Vector4(scaleY, shear.x, shear.y, 0f);
            WriteShape(nextShape, _shape);
            _shape = nextShape;
        }

        private void OnDisable()
        {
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
        // 时间曲线 — 受力压缩，随后过冲并回到原形
        // ════════════════════════════════════════════════════════════

        /// <summary>用 0～1 的强度触发一次压缩与弹性回弹，可由脚本或动画事件调用。</summary>
        public void PlayImpact(float strength)
        {
            if (strength <= 0f)
                return;

            _impactFrom = _impactOffset;
            _impactTo = -_impactSquash * Mathf.Clamp01(strength);
            _impactProgress = 0f;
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

        private void AdvanceImpact(float deltaTime)
        {
            _impactProgress = Mathf.Clamp01(_impactProgress + deltaTime / Mathf.Max(0.04f, _impactDuration));
            if (_impactProgress >= 1f)
            {
                _impactOffset = 0f;
                return;
            }

            if (_impactProgress < ImpactAttack)
            {
                float t = _impactProgress / ImpactAttack;
                float eased = t < 0.5f ? 4f * t * t * t : 1f - 4f * (1f - t) * (1f - t) * (1f - t);
                _impactOffset = Mathf.Lerp(_impactFrom, _impactTo, eased);
                return;
            }

            float release = (_impactProgress - ImpactAttack) / (1f - ImpactAttack);
            float elastic = Mathf.Pow(2f, -9f * release) * Mathf.Cos(release * (20f * Mathf.PI / 3f));
            _impactOffset = _impactTo * elastic;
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
