// ════════════════════════════════════════════════════════════════
//  Transparent Feature — schedules independent transparent resources.
// ════════════════════════════════════════════════════════════════
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Mine.Rendering
{
    [DisallowMultipleRendererFeature("Transparent")]
    public sealed partial class TransparentFeature : ScriptableRendererFeature
    {
        public bool captureColor = true;
        public bool captureShadow;
        public ShadowSettings shadow = new();
        public bool captureView;
        public LayerMask viewLayerMask;

        /// <summary>Textures recorded by this feature for the current camera graph.</summary>
        public sealed class FrameResources : ContextItem
        {
            public TextureHandle ColorBeforeTransparents { get; internal set; }
            public TextureHandle ViewTransmission { get; internal set; }
            public TextureHandle LightTransmission { get; internal set; }

            public override void Reset()
            {
                ColorBeforeTransparents = TextureHandle.nullHandle;
                ViewTransmission = TextureHandle.nullHandle;
                LightTransmission = TextureHandle.nullHandle;
            }
        }

        public static FrameResources GetResources(ContextContainer frameData)
            => frameData.GetOrCreate<FrameResources>();

        private CameraResourcesPass _cameraPass;
        private LightTransmissionPass _lightPass;
        private LightTransmissionCleanupPass _lightCleanup;

        public override void Create()
        {
            _cameraPass = new CameraResourcesPass();
            _lightPass = new LightTransmissionPass(shadow);
            _lightCleanup = new LightTransmissionCleanupPass();
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (!SupportsCamera(renderingData.cameraData)) return;

            if (captureShadow)
            {
                _lightPass.renderPassEvent = shadow.passEvent;
                renderer.EnqueuePass(_lightPass);
                renderer.EnqueuePass(_lightCleanup);
            }

            int viewLayers = captureView ? viewLayerMask.value : 0;
            if (captureColor || viewLayers != 0)
            {
                _cameraPass.Setup(captureColor, viewLayers);
                renderer.EnqueuePass(_cameraPass);
            }
        }

        private static bool SupportsCamera(CameraData camera)
            => camera.renderType == CameraRenderType.Base
                && (camera.cameraType == CameraType.Game || camera.cameraType == CameraType.SceneView);
    }
}
