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

            EditorGUILayout.LabelField("HDR Color", EditorStyles.boldLabel);
            DrawCapture(nameof(TransparentFeature.captureColor), "Capture Snapshot");
            DrawCapture(nameof(TransparentFeature.captureView), "Capture Glass Transmission");

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Depth", EditorStyles.boldLabel);
            DrawCapture(nameof(TransparentFeature.captureDepth));
            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(TransparentFeature.depthPassEvent)));

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Normal", EditorStyles.boldLabel);
            DrawCapture(nameof(TransparentFeature.captureNormal));
            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(TransparentFeature.normalPassEvent)));

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Shadow", EditorStyles.boldLabel);
            SerializedProperty shadow = serializedObject.FindProperty(nameof(TransparentFeature.shadow));
            DrawShadowField(shadow, nameof(TransparentFeature.ShadowSettings.captureColor), "Capture Color");
            DrawShadowField(shadow, nameof(TransparentFeature.ShadowSettings.captureDepth), "Capture Depth");
            EditorGUILayout.PropertyField(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.resolution)));
            EditorGUILayout.PropertyField(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.padding)));
            EditorGUILayout.PropertyField(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.depthPadding)));
            EditorGUILayout.PropertyField(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.depthBias)));
            EditorGUILayout.PropertyField(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.passEvent)));

            serializedObject.ApplyModifiedProperties();
        }

        private void DrawCapture(string fieldName, string label = "Capture")
        {
            SerializedProperty capture = serializedObject.FindProperty(fieldName);
            EditorGUILayout.PropertyField(capture, new GUIContent(label, capture.tooltip));
        }

        private static void DrawShadowField(SerializedProperty shadow, string fieldName, string label)
        {
            SerializedProperty field = shadow.FindPropertyRelative(fieldName);
            EditorGUILayout.PropertyField(field, new GUIContent(label, field.tooltip));
        }
    }
}
#endif
