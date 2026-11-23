#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace Mine.Rendering
{
    [CustomEditor(typeof(TransparentFeature)), CanEditMultipleObjects]
    internal sealed class TransparentFeatureEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(TransparentFeature.captureColor)));
            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(TransparentFeature.captureView)));
            DrawLayerMask(serializedObject.FindProperty(nameof(TransparentFeature.viewLayerMask)));

            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(TransparentFeature.captureShadow)));
            SerializedProperty shadow = serializedObject.FindProperty(nameof(TransparentFeature.shadow));
            DrawLayerMask(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.layerMask)));
            DrawShadowSettings(shadow);
            EditorGUILayout.PropertyField(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.passEvent)));

            serializedObject.ApplyModifiedProperties();
        }

        private static void DrawLayerMask(SerializedProperty mask)
        {
            EditorGUILayout.PropertyField(mask, new GUIContent("Layer Mask", mask.tooltip));
        }

        private static void DrawShadowSettings(SerializedProperty shadow)
        {
            shadow.isExpanded = EditorGUILayout.Foldout(shadow.isExpanded, "Shadow Settings", true);
            if (!shadow.isExpanded)
                return;

            using (new EditorGUI.IndentLevelScope())
            {
                EditorGUILayout.PropertyField(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.shaderTag)));
                EditorGUILayout.PropertyField(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.resolution)));
                EditorGUILayout.PropertyField(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.padding)));
                EditorGUILayout.PropertyField(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.depthPadding)));
                EditorGUILayout.PropertyField(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.depthBias)));
            }
        }
    }
}
#endif
