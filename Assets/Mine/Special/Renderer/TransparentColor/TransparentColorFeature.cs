// ════════════════════════════════════════════════════════════════
//  Transparent Color Feature — schedules the shared camera color snapshot.
// ════════════════════════════════════════════════════════════════
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Mine.Rendering
{
    [DisallowMultipleRendererFeature("Transparent Color")]
    public sealed class TransparentColorFeature : ScriptableRendererFeature
    {
        private ScriptableRenderPass _beforeTransparents;

        public override void Create()
        {
            _beforeTransparents = TransparentColor.CreateBeforeTransparentsPass();
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            CameraData camera = renderingData.cameraData;
            if (camera.renderType == CameraRenderType.Base
                && (camera.cameraType == CameraType.Game || camera.cameraType == CameraType.SceneView))
                renderer.EnqueuePass(_beforeTransparents);
        }
    }
}
