// ════════════════════════════════════════════════════════════
//  MistFeature — URP ScriptableRendererFeature wrapper for MistRenderPass
// ════════════════════════════════════════════════════════════
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Mine.Fields
{
    /// <summary>
    /// RendererFeature entry point for volumetric 2.5D Mist.
    /// Ready to attach to PC_Renderer when promoted out of scene-level MistRenderController.
    /// </summary>
    public sealed class MistFeature : ScriptableRendererFeature
    {
        private MistRenderPass _pass;

        public override void Create()
        {
            _pass?.Release();
            _pass = new MistRenderPass();
        }

        protected override void Dispose(bool disposing)
        {
            _pass?.Release();
            _pass = null;
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var camera = renderingData.cameraData;
            if (camera.renderType != CameraRenderType.Overlay && _pass.Prepare(camera.camera))
                renderer.EnqueuePass(_pass);
        }
    }
}
