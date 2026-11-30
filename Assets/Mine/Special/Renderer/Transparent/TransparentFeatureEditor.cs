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
            DrawLayerMask(serializedObject.FindProperty(nameof(TransparentFeature.viewLayerMask)));

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Depth", EditorStyles.boldLabel);
            DrawCapture(nameof(TransparentFeature.captureDepth));

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Shadow Color", EditorStyles.boldLabel);
            DrawCapture(nameof(TransparentFeature.captureShadowColor));

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Shadow Depth", EditorStyles.boldLabel);
            DrawCapture(nameof(TransparentFeature.captureShadowDepth));
            SerializedProperty shadow = serializedObject.FindProperty(nameof(TransparentFeature.shadow));
            DrawShadowSettings(shadow);

            serializedObject.ApplyModifiedProperties();
        }

        private void DrawCapture(string fieldName, string label = "Capture")
        {
            SerializedProperty capture = serializedObject.FindProperty(fieldName);
            EditorGUILayout.PropertyField(capture, new GUIContent(label, capture.tooltip));
        }

        private static void DrawLayerMask(SerializedProperty mask)
        {
            EditorGUILayout.PropertyField(mask, new GUIContent("Layer Mask", mask.tooltip));
        }

        private static void DrawShadowSettings(SerializedProperty shadow)
        {
            shadow.isExpanded = EditorGUILayout.Foldout(shadow.isExpanded, "Shared Shadow Settings", true);
            if (!shadow.isExpanded)
                return;

            using (new EditorGUI.IndentLevelScope())
            {
                DrawLayerMask(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.layerMask)));
                EditorGUILayout.PropertyField(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.resolution)));
                EditorGUILayout.PropertyField(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.padding)));
                EditorGUILayout.PropertyField(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.depthPadding)));
                EditorGUILayout.PropertyField(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.depthBias)));
                EditorGUILayout.PropertyField(shadow.FindPropertyRelative(nameof(TransparentFeature.ShadowSettings.passEvent)));
            }
        }
    }
}
#endif
