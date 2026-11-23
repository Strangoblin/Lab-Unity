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
        public bool captureColor = true;
        public bool captureShadow;
        public TransparentShadowFeature.Settings shadow = new();
        public bool captureView;
        public LayerMask viewLayerMask;

        private ScriptableRenderPass _colorPass;
        private ScriptableRenderPass _shadowPass;
        private ScriptableRenderPass _shadowCleanup;
        private TransparentViewPass _viewPass;

        public override void Create()
        {
            _colorPass = TransparentColor.CreateBeforeTransparentsPass();
            // Preserve the opaque depth copy timing for consumers that inspect transparent coverage.
            _colorPass.ConfigureInput(ScriptableRenderPassInput.Depth);
            _shadowPass = TransparentShadowFeature.CreateCapturePass(shadow);
            _shadowCleanup = TransparentShadowFeature.CreateCleanupPass();
            _viewPass = new TransparentViewPass();
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (!SupportsCamera(renderingData.cameraData)) return;

            if (captureColor)
                renderer.EnqueuePass(_colorPass);
            if (captureShadow)
            {
                _shadowPass.renderPassEvent = shadow.passEvent;
                renderer.EnqueuePass(_shadowPass);
                renderer.EnqueuePass(_shadowCleanup);
            }
            if (captureView && viewLayerMask.value != 0)
            {
                _viewPass.layerMask = viewLayerMask;
                renderer.EnqueuePass(_viewPass);
            }
        }

        internal static bool SupportsCamera(CameraData camera)
            => camera.renderType == CameraRenderType.Base
                && (camera.cameraType == CameraType.Game || camera.cameraType == CameraType.SceneView);
    }
}
