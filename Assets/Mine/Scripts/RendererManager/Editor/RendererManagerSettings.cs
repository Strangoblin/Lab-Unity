using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEditor;

namespace Mine.Rendering
{
    /// <summary>Stores the four asset references used by Renderer Manager.</summary>
    [UnityEngine.Scripting.APIUpdating.MovedFrom(true, sourceNamespace: "Mine.Rendering", sourceClassName: "RendererSetterSettings")]
    internal sealed class RendererManagerSettings : ScriptableObject
    {
        [SerializeField] private SceneAsset _scene;
        [SerializeField] private ScriptableRendererData _renderer;
        [SerializeField] private UniversalRenderPipelineAsset _pipeline;
        [SerializeField] private LightingSettings _lighting;

        internal SceneAsset Scene => _scene;
        internal ScriptableRendererData Renderer => _renderer;
        internal UniversalRenderPipelineAsset Pipeline => _pipeline;
        internal LightingSettings Lighting => _lighting;

        internal void Set(SceneAsset scene, ScriptableRendererData renderer, UniversalRenderPipelineAsset pipeline,
            LightingSettings lighting)
        {
            _scene = scene;
            _renderer = renderer;
            _pipeline = pipeline;
            _lighting = lighting;
        }
    }
}
