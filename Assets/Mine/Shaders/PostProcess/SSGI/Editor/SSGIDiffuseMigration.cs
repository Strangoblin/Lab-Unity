using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Mine.Rendering.Editor
{
    internal static class SSGIDiffuseMigration
    {
        const string Menu = "Assets/Rendering/Split Legacy SSGI Diffuse GI";
        const string VertexResources = "Assets/Mine/Scripts/SSVGIManager/";

        [MenuItem(Menu, true)]
        static bool CanMigrate() => Selection.activeObject is UniversalRendererData renderer &&
            renderer.rendererFeatures.Exists(feature => feature is SSGIFeature) &&
            !renderer.rendererFeatures.Exists(feature => feature is DiffuseGIFeature);

        [MenuItem(Menu)]
        static void MigrateSelected()
        {
            var renderer = (UniversalRendererData)Selection.activeObject;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorUtility.IsDirty(renderer) ||
                renderer.rendererFeatures.Exists(feature => feature && EditorUtility.IsDirty(feature)))
            {
                Debug.LogWarning("Save the Renderer and its pending Feature edits in Edit Mode before splitting SSGI.", renderer);
                return;
            }
            Migrate(renderer);
        }

        internal static DiffuseGIFeature Migrate(UniversalRendererData renderer)
        {
            if (renderer.rendererFeatures.Exists(feature => feature is DiffuseGIFeature))
                throw new InvalidOperationException("The Renderer already has a standalone SSGI Feature.");
            int legacyIndex = renderer.rendererFeatures.FindIndex(feature => feature is SSGIFeature);
            if (legacyIndex < 0)
                throw new InvalidOperationException("The Renderer has no legacy SSGI Feature.");

            var legacy = (SSGIFeature)renderer.rendererFeatures[legacyIndex];
            var source = legacy.settings;
            if (!source.diffuseGI.shader)
                throw new InvalidOperationException("The legacy Diffuse GI shader is missing.");

            var diffuse = ScriptableObject.CreateInstance<DiffuseGIFeature>();
            diffuse.name = "SSGI (Diffuse GI)";
            diffuse.settings = JsonUtility.FromJson<DiffuseGIFeature.Settings>(JsonUtility.ToJson(source.diffuseGI));
            diffuse.trace = JsonUtility.FromJson<SSGITraceControls>(JsonUtility.ToJson(source.trace));
            diffuse.controls.temporalShader = source.temporalShader;
            diffuse.controls.temporalBlend = source.temporal.diffuseGI;
            diffuse.controls.performance = source.performance.diffuseGI;
            diffuse.controls.intensity = source.intensity.diffuseGI;
            diffuse.controls.receiverAlbedo = Color.white;
            diffuse.controls.vertexGatherShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(VertexResources + "SSVGIGather.compute");
            diffuse.controls.vertexSurfaceShader = AssetDatabase.LoadAssetAtPath<Shader>(VertexResources + "SSVGISurface.shader");
            diffuse.SetActive(legacy.isActive);

            Undo.RegisterCompleteObjectUndo(new UnityEngine.Object[] { renderer, legacy }, "Split Legacy SSGI Diffuse GI");
            AssetDatabase.AddObjectToAsset(diffuse, renderer);
            Undo.RegisterCreatedObjectUndo(diffuse, "Split Legacy SSGI Diffuse GI");
            renderer.rendererFeatures.Insert(legacyIndex, diffuse);
            using var serialized = new SerializedObject(renderer);
            var featureMap = serialized.FindProperty("m_RendererFeatureMap");
            featureMap.arraySize = renderer.rendererFeatures.Count;
            for (int i = 0; i < renderer.rendererFeatures.Count; i++)
            {
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(renderer.rendererFeatures[i], out _, out long fileId);
                featureMap.GetArrayElementAtIndex(i).longValue = fileId;
            }
            serialized.ApplyModifiedPropertiesWithoutUndo();

            source.intensity.diffuseGI = 0;
            if (source.debug == SSGIFeature.DebugMode.DiffuseGI)
            {
                source.debug = SSGIFeature.DebugMode.Off;
                diffuse.controls.debug = DiffuseGIFeature.DebugMode.Indirect;
            }
            renderer.SetDirty();
            EditorUtility.SetDirty(legacy);
            EditorUtility.SetDirty(renderer);
            AssetDatabase.SaveAssetIfDirty(renderer);
            return diffuse;
        }
    }
}
