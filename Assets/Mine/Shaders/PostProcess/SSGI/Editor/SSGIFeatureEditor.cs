using System;
using UnityEditor;
using UnityEngine;

namespace Mine.Rendering.Editor
{
    [CustomEditor(typeof(SSGIFeature)), CanEditMultipleObjects]
    internal sealed class SSGIFeatureEditor : UnityEditor.Editor
    {
        static readonly GUIContent DiffuseLabel = new("Diffuse GI");
        static readonly GUIContent SpecularLabel = new("Specular GI");
        static readonly GUIContent DepthInputLabel = new("Depth Input");
        static readonly GUIContent ColorOutputLabel = new("Color Output");

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var settings = serializedObject.FindProperty(nameof(SSGIFeature.settings));
            if (EditorGUILayout.PropertyField(settings, includeChildren: false))
            {
                using var indent = new EditorGUI.IndentLevelScope();
                var field = settings.Copy();
                for (bool visible = field.NextVisible(true); visible && field.depth == settings.depth + 1;
                    visible = field.NextVisible(false))
                {
                    switch (field.name)
                    {
                        case nameof(SSGIFeature.Settings.diffuseGI):
                            DrawModule(field, DiffuseLabel, () => DrawDiffuseOptions(settings));
                            break;
                        case nameof(SSGIFeature.Settings.specularGI):
                            DrawModule(field, SpecularLabel, () => EditorGUILayout.PropertyField(
                                settings.FindPropertyRelative(nameof(SSGIFeature.Settings.specularDepthInput)), DepthInputLabel));
                            break;
                        case nameof(SSGIFeature.Settings.diffuseDepthInput):
                        case nameof(SSGIFeature.Settings.specularDepthInput):
                        case nameof(SSGIFeature.Settings.diffuseColorOutput):
                        case nameof(SSGIFeature.Settings.vertexGatherShader):
                        case nameof(SSGIFeature.Settings.vertexReceiverShader):
                            break;
                        default:
                            EditorGUILayout.PropertyField(field, includeChildren: true);
                            break;
                    }
                }
            }

            serializedObject.ApplyModifiedProperties();
        }

        static void DrawDiffuseOptions(SerializedProperty settings)
        {
            EditorGUILayout.PropertyField(settings.FindPropertyRelative(nameof(SSGIFeature.Settings.diffuseDepthInput)), DepthInputLabel);
            EditorGUILayout.PropertyField(settings.FindPropertyRelative(nameof(SSGIFeature.Settings.diffuseColorOutput)), ColorOutputLabel);
            EditorGUILayout.PropertyField(settings.FindPropertyRelative(nameof(SSGIFeature.Settings.vertexGatherShader)));
            EditorGUILayout.PropertyField(settings.FindPropertyRelative(nameof(SSGIFeature.Settings.vertexReceiverShader)));
        }

        static void DrawModule(SerializedProperty module, GUIContent label, Action drawOptions)
        {
            if (!EditorGUILayout.PropertyField(module, label, includeChildren: false))
                return;

            using var indent = new EditorGUI.IndentLevelScope();
            drawOptions();
            var field = module.Copy();
            for (bool visible = field.NextVisible(true); visible && field.depth == module.depth + 1;
                visible = field.NextVisible(false))
                EditorGUILayout.PropertyField(field, includeChildren: true);
        }
    }
}
