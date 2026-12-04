using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Mine.CamController
{
    /// <summary>
    /// WASD 控制刚体移动，空格在有地面支撑时起跳。
    /// 输入方向基于相机朝向投影到水平面。
    /// </summary>
    public class RigidbodyMover : MonoBehaviour
    {
        // ── 参数 ──────────────────────────────────────────────────────

        [Header("移动")]
        [SerializeField] private float _moveForce  = 20f;
        [SerializeField] private float _maxSpeed   = 8f;
        [SerializeField] private float _stopDamping = 0.9f;   // 松手后减速系数

        [Header("跳跃")]
        [SerializeField, Min(0f)] private float _jumpHeight = 1.25f;
        [SerializeField, Range(0.1f, 1f)] private float _ascentGravityScale = 0.65f;
        [SerializeField, Min(1f)] private float _fallGravityScale = 2.4f;

        [Header("参考")]
        [SerializeField] private Transform _cameraTransform;

        // ── 内部 ──────────────────────────────────────────────────────

        private Rigidbody _rb;
        private readonly HashSet<Collider> _groundSupports = new HashSet<Collider>();
        private bool _jumpRequested;
        private bool _jumpInProgress;

        /// <summary>最近一次物理更新采用的世界空间移动意图。</summary>
        public Vector3 MovementIntentWS { get; private set; }

        /// <summary>上一次起跳施加的世界空间速度增量，单位 m/s。</summary>
        public Vector3 JumpVelocityChangeWS { get; private set; }

        /// <summary>刚体获得起跳速度时触发。</summary>
        public event Action JumpStarted;

        // ════════════════════════════════════════════════════════════
        //  初始化
        // ════════════════════════════════════════════════════════════

        private void Awake()
        {
            _rb = GetComponent<Rigidbody>();

            if (_cameraTransform == null && Camera.main != null)
                _cameraTransform = Camera.main.transform;
        }

        private void Update()
        {
            // 在输入更新帧记录边沿，由下一次物理更新消费。
            if (Keyboard.current?.spaceKey.wasPressedThisFrame == true)
                _jumpRequested = true;
        }

        private void OnDisable()
        {
            _jumpRequested = false;
            _jumpInProgress = false;
            MovementIntentWS = Vector3.zero;
        }

        // ════════════════════════════════════════════════════════════
        //  物理驱动 — FixedUpdate
        // ════════════════════════════════════════════════════════════

        private void FixedUpdate()
        {
            bool jumpRequested = _jumpRequested;
            _jumpRequested = false;
            MovementIntentWS = Vector3.zero;
            if (_rb == null || _cameraTransform == null) return;
            if (GetComponentInChildren<Camera>() == null) return;  // 无相机子级则不响应

            DriveHorizontalMovement();
            DriveJump(jumpRequested);
        }

        private void DriveHorizontalMovement()
        {
            Vector2 input = ReadMovementInput();
            if (input != Vector2.zero)
            {
                MovementIntentWS = ComputeMoveDirection(input);
                _rb.AddForce(MovementIntentWS * _moveForce, ForceMode.Force);

                // 限速
                Vector3 flatVel = new Vector3(_rb.linearVelocity.x, 0f, _rb.linearVelocity.z);
                if (flatVel.magnitude > _maxSpeed)
                {
                    flatVel = flatVel.normalized * _maxSpeed;
                    _rb.linearVelocity = new Vector3(flatVel.x, _rb.linearVelocity.y, flatVel.z);
                }
            }
            else
            {
                // 无输入时：水平方向阻尼减速
                Vector3 v = _rb.linearVelocity;
                v.x *= _stopDamping;
                v.z *= _stopDamping;
                _rb.linearVelocity = v;
            }
        }

        // ════════════════════════════════════════════════════════════
        // 跳跃 — 按高度计算起跳速度，分别调整上升和下降的有效重力
        // ════════════════════════════════════════════════════════════

        private void DriveJump(bool jumpRequested)
        {
            if ((!jumpRequested && !_jumpInProgress) || !_rb.useGravity || _rb.isKinematic)
                return;

            Vector3 gravity = Physics.gravity;
            float gravityMagnitude = gravity.magnitude;
            if (gravityMagnitude <= Mathf.Epsilon)
                return;

            Vector3 up = -gravity / gravityMagnitude;
            float verticalSpeed = Vector3.Dot(_rb.linearVelocity, up);
            if (_jumpInProgress && verticalSpeed <= 0f && HasGroundSupport())
                _jumpInProgress = false;

            if (jumpRequested && !_jumpInProgress && _jumpHeight > 0f && HasGroundSupport())
            {
                float launchSpeed = Mathf.Sqrt(2f * gravityMagnitude * _ascentGravityScale * _jumpHeight);
                JumpVelocityChangeWS = (launchSpeed - verticalSpeed) * up;
                _rb.linearVelocity += JumpVelocityChangeWS;
                verticalSpeed = launchSpeed;
                _jumpInProgress = true;
                JumpStarted?.Invoke();
            }

            if (_jumpInProgress)
            {
                float gravityScale = verticalSpeed > 0f ? _ascentGravityScale : _fallGravityScale;
                _rb.AddForce(gravity * (gravityScale - 1f), ForceMode.Acceleration);
            }
        }

        // ════════════════════════════════════════════════════════════
        // 地面接触 — 保留支撑直到碰撞分离，覆盖刚体休眠时的站立
        // ════════════════════════════════════════════════════════════

        private void OnCollisionEnter(Collision collision) => UpdateGroundSupport(collision);

        private void OnCollisionStay(Collision collision) => UpdateGroundSupport(collision);

        private void OnCollisionExit(Collision collision) => _groundSupports.Remove(collision.collider);

        private void UpdateGroundSupport(Collision collision)
        {
            Vector3 up = -Physics.gravity.normalized;
            for (int i = 0; i < collision.contactCount; i++)
            {
                if (Vector3.Dot(collision.GetContact(i).normal, up) >= 0.5f)
                {
                    _groundSupports.Add(collision.collider);
                    return;
                }
            }

            _groundSupports.Remove(collision.collider);
        }

        private bool HasGroundSupport()
        {
            _groundSupports.RemoveWhere(support => support == null || !support.enabled || !support.gameObject.activeInHierarchy);
            return _groundSupports.Count > 0;
        }

        // ════════════════════════════════════════════════════════════
        //  输入读取
        // ════════════════════════════════════════════════════════════

        private Vector2 ReadMovementInput()
        {
            var kb = Keyboard.current;
            if (kb == null) return Vector2.zero;

            float x = 0f;
            float y = 0f;

            if (kb.dKey.isPressed || kb.rightArrowKey.isPressed)  x += 1f;
            if (kb.aKey.isPressed || kb.leftArrowKey.isPressed)   x -= 1f;
            if (kb.wKey.isPressed || kb.upArrowKey.isPressed)     y += 1f;
            if (kb.sKey.isPressed || kb.downArrowKey.isPressed)   y -= 1f;

            return new Vector2(x, y);
        }

        // ════════════════════════════════════════════════════════════
        //  移动方向 — 基于相机朝向投影至水平面
        // ════════════════════════════════════════════════════════════

        private Vector3 ComputeMoveDirection(Vector2 input)
        {
            Vector3 forward = _cameraTransform.forward;
            Vector3 right   = _cameraTransform.right;

            forward.y = 0f;
            right.y   = 0f;
            forward.Normalize();
            right.Normalize();

            return forward * input.y + right * input.x;
        }
    }
}
