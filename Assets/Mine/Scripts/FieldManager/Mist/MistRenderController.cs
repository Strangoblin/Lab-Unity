// ════════════════════════════════════════════════════════════
//  MistRenderController — scene-level HDR RenderGraph pass injector
// ════════════════════════════════════════════════════════════
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Mine.Fields
{
    /// <summary>
    /// Enqueues MistRenderPass onto Game and SceneView cameras via RenderPipelineManager
    /// without editing shared UniversalRendererData assets (e.g. PC_Renderer.asset).
    /// Settings belong to MistFieldProvider. MistRenderPass deduplicates camera injection.
    /// </summary>
    [ExecuteAlways]
    public sealed class MistRenderController : MonoBehaviour
    {
        private MistRenderPass _pass;

        private void OnEnable()
        {
            _pass = new MistRenderPass();
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        }

        private void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            _pass?.Release();
            _pass = null;
        }

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (!_pass.Prepare(camera))
                return;

            var data = camera.GetUniversalAdditionalCameraData();
            if (data.renderType != CameraRenderType.Overlay)
                data.scriptableRenderer?.EnqueuePass(_pass);
        }
    }
}
