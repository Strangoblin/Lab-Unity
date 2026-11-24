using UnityEngine;

namespace Mine.ToonOutline
{
    /// <summary>Supplies the previous world-space pivot of the renderer for the outline shader.</summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(100)]
    public sealed class ToonOutlineMotion : MonoBehaviour
    {
        private static readonly int k_PreviousPivotId = Shader.PropertyToID("_PreviousPivotWS");

        private Renderer _renderer;
        private MaterialPropertyBlock _properties;
        private Vector3 _previousPivot;

        private void OnEnable()
        {
            if (!TryGetComponent(out _renderer))
            {
                Debug.LogError("ToonOutlineMotion requires a Renderer on the same GameObject.", this);
                enabled = false;
                return;
            }

            _properties ??= new MaterialPropertyBlock();
            _previousPivot = transform.position;
            PublishPreviousPivot(0f);
        }

        private void LateUpdate()
        {
            float frameTime = Time.deltaTime;
            PublishPreviousPivot(frameTime > 0f ? 1f / frameTime : 0f);
            _previousPivot = transform.position;
        }

        private void OnDisable()
        {
            PublishPreviousPivot(0f);
        }

        private void PublishPreviousPivot(float inverseFrameTime)
        {
            if (!_renderer)
                return;

            _renderer.GetPropertyBlock(_properties);
            _properties.SetVector(k_PreviousPivotId,
                new Vector4(_previousPivot.x, _previousPivot.y, _previousPivot.z, inverseFrameTime));
            _renderer.SetPropertyBlock(_properties);
        }
    }
}
