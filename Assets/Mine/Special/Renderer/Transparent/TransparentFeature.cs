// ════════════════════════════════════════════════════════════════
//  Transparent Feature — schedules independent transparent resources.
// ════════════════════════════════════════════════════════════════
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.Serialization;

namespace Mine.Rendering
{
    [DisallowMultipleRendererFeature("Transparent")]
    public sealed class TransparentFeature : ScriptableRendererFeature
    {
        [System.Serializable]
        public sealed class ShadowSettings
        {
            [Range(256, 4096)]
            [Tooltip("Square light-space map resolution.")]
            public int resolution = 1024;

            [Range(1f, 2f)]
            [Tooltip("Extra light-space XY padding around the layer bounds.")]
            public float padding = 1.25f;

            [Range(0f, 50f)]
            [Tooltip("Extra light-space depth padding around the layer bounds.")]
            public float depthPadding = 10f;

            [Range(0f, 0.05f)]
            [Tooltip("Normalized depth bias when comparing receiver against glass depth.")]
            public float depthBias = 0.003f;

            [Tooltip("Objects on these layers are additionally rendered into the transparent shadow map; " +
                     "align it with the TransparentWithShadow layer.")]
            public LayerMask layerMask = 0;

            [Header("Pass Timing")]
            [Tooltip("Must run before opaque receivers sample the transparent map.")]
            public RenderPassEvent passEvent = RenderPassEvent.BeforeRenderingOpaques;
        }

        [Tooltip("Copies the full HDR camera color before drawing transparent objects.")]
        public bool captureColor = true;

        [Tooltip("Captures camera-space glass transmission for SSL.")]
        public bool captureView;
        [Tooltip("Transparent glass layers included in the camera-space capture.")]
        public LayerMask viewLayerMask;

        [Tooltip("Captures registered opaque occluders before transparency and adds transparent surfaces afterwards.")]
        public bool captureDepth = true;

        [FormerlySerializedAs("captureShadow")]
        [Tooltip("Captures light-space transmission color.")]
        public bool captureShadowColor;
        [Tooltip("Captures normalized light-space depth.")]
        public bool captureShadowDepth;
        public ShadowSettings shadow = new();

        private TransparentCameraPass _cameraPass;
        private TransparentCameraPass.SurfaceDepthPass _surfaceDepthPass;
        private TransparentLightPass _lightPass;

        public override void Create()
        {
            _cameraPass = new TransparentCameraPass();
            _surfaceDepthPass = new TransparentCameraPass.SurfaceDepthPass();
            _lightPass = new TransparentLightPass(shadow);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (!SupportsCamera(renderingData.cameraData)) return;

            if (captureShadowColor || captureShadowDepth)
                _lightPass.Enqueue(renderer, captureShadowColor, captureShadowDepth);

            int viewLayers = captureView ? viewLayerMask.value : 0;
            if (captureColor || captureDepth || viewLayers != 0)
            {
                _cameraPass.ConfigureCapture(captureColor, captureDepth, viewLayers);
                renderer.EnqueuePass(_cameraPass);
                if (captureDepth)
                    renderer.EnqueuePass(_surfaceDepthPass);
            }
        }

        private static bool SupportsCamera(CameraData camera)
            => camera.renderType == CameraRenderType.Base
                && (camera.cameraType == CameraType.Game || camera.cameraType == CameraType.SceneView);
    }
}
