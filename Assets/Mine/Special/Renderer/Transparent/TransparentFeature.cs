// ════════════════════════════════════════════════════════════════
//  Transparent Feature — schedules independent transparent resources.
// ════════════════════════════════════════════════════════════════
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Mine.Rendering
{
    [DisallowMultipleRendererFeature("Transparent")]
    public sealed class TransparentFeature : ScriptableRendererFeature
    {
        [System.Serializable]
        public sealed class ShadowSettings
        {
            [Tooltip("Captures light-space transmission color.")]
            public bool captureColor;
            [Tooltip("Captures normalized light-space depth.")]
            public bool captureDepth;

            [Range(256, 4096)]
            [Tooltip("Square light-space map resolution.")]
            public int resolution = 1024;

            [Range(1f, 2f)]
            [Tooltip("Extra light-space XY padding around the transparent bounds.")]
            public float padding = 1.25f;

            [Range(0f, 50f)]
            [Tooltip("Extra light-space depth padding around the transparent bounds.")]
            public float depthPadding = 10f;

            [Range(0f, 0.05f)]
            [Tooltip("Normalized depth bias when comparing receiver against glass depth.")]
            public float depthBias = 0.003f;

            [Tooltip("Must run before opaque receivers sample the transparent map.")]
            public RenderPassEvent passEvent = RenderPassEvent.BeforeRenderingOpaques;
        }

        [Tooltip("Copies the full HDR camera color before drawing transparent objects.")]
        public bool captureColor = true;

        [Tooltip("Captures camera-space transmission of transparent materials declaring TransparentHDRColor.")]
        public bool captureView;

        [Tooltip("Captures transparent materials declaring TransparentDepth after transparency.")]
        public bool captureDepth = true;
        [Tooltip("Frame event for TransparentDepth capture. Clamped to AfterRenderingTransparents or later.")]
        public RenderPassEvent depthPassEvent = RenderPassEvent.AfterRenderingTransparents;

        [Tooltip("Captures transparent materials declaring TransparentNormal after transparency.")]
        public bool captureNormal = true;
        [Tooltip("Frame event for TransparentNormal capture. Clamped to AfterRenderingTransparents or later.")]
        public RenderPassEvent normalPassEvent = RenderPassEvent.AfterRenderingTransparents;

        public ShadowSettings shadow = new();

        private TransparentCameraPass _cameraPass;
        private TransparentCameraPass.SurfaceDepthPass _surfaceDepthPass;
        private TransparentCameraPass.SurfaceNormalPass _surfaceNormalPass;
        private TransparentLightPass _lightPass;

        public override void Create()
        {
            _cameraPass = new TransparentCameraPass();
            _surfaceDepthPass = new TransparentCameraPass.SurfaceDepthPass();
            _surfaceNormalPass = new TransparentCameraPass.SurfaceNormalPass();
            _lightPass = new TransparentLightPass(shadow);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (!SupportsCamera(renderingData.cameraData)) return;

            if (shadow.captureColor || shadow.captureDepth)
                _lightPass.Enqueue(renderer, shadow.captureColor, shadow.captureDepth);

            if (captureColor || captureView)
            {
                _cameraPass.ConfigureCapture(captureColor, captureView);
                renderer.EnqueuePass(_cameraPass);
            }
            if (captureDepth)
            {
                _surfaceDepthPass.renderPassEvent = ClampSurfaceEvent(depthPassEvent);
                renderer.EnqueuePass(_surfaceDepthPass);
            }
            if (captureNormal)
            {
                _surfaceNormalPass.renderPassEvent = ClampSurfaceEvent(normalPassEvent);
                renderer.EnqueuePass(_surfaceNormalPass);
            }
        }

        private static RenderPassEvent ClampSurfaceEvent(RenderPassEvent passEvent)
            => passEvent < RenderPassEvent.AfterRenderingTransparents
                ? RenderPassEvent.AfterRenderingTransparents
                : passEvent;

        private static bool SupportsCamera(CameraData camera)
            => camera.renderType == CameraRenderType.Base
                && (camera.cameraType == CameraType.Game || camera.cameraType == CameraType.SceneView);
    }
}
