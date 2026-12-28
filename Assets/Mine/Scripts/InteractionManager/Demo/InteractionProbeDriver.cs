using UnityEngine;

namespace Mine.Interaction
{
    /// <summary>Drive the demonstration probe between two world points during playback.</summary>
    [AddComponentMenu("")]
    public sealed class InteractionProbeDriver : MonoBehaviour
    {
        [SerializeField] private Vector3 _start = new Vector3(-14f, 0.3f, 0f);
        [SerializeField] private Vector3 _end   = new Vector3(14f, 0.3f, 0f);
        [Tooltip("Round trips per second. 0.12 ≈ 8 s per one-way pass.")]
        [SerializeField, Min(0f)] private float _speed = 0.12f;
        [Tooltip("Sideways sway amplitude in metres.")]
        [SerializeField, Min(0f)] private float _sway = 1.2f;

        private float _phase;

        private void OnEnable() => Apply();

        private void Update() => Advance(Time.deltaTime);

        private void Advance(float deltaTime)
        {
            if (_speed <= 0f)
                return;

            _phase += Mathf.Max(deltaTime, 0f) * _speed;
            Apply();
        }

        private void Apply()
        {
            float t = Mathf.PingPong(_phase, 1f);
            Vector3 position = Vector3.Lerp(_start, _end, t);
            position.z += Mathf.Sin(_phase * Mathf.PI * 2f) * _sway;
            transform.position = position;
        }
    }
}
