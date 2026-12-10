using UnityEditor;
using UnityEngine;

namespace Mine.Rendering.Editor
{
    [CustomEditor(typeof(DiffuseGIFeature))]
    internal sealed class SSGIInspector : UnityEditor.Editor
    {
        const string VertexResourceDirectory = "Assets/Mine/Scripts/SSVGIManager/";

        static readonly GUIContent DiffuseGI = new("Diffuse GI");
        static readonly GUIContent InputMask = new("Input Mask",
            "Transparent materials on these layers can block indirect light if they have a DepthOnly pass.");
        static readonly GUIContent ColorOutput = new("Color Output");

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var controls = serializedObject.FindProperty(nameof(DiffuseGIFeature.controls));

            EditorGUILayout.PropertyField(controls.FindPropertyRelative(nameof(SSGIStandaloneControls.temporalShader)));

            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(DiffuseGIFeature.trace)), true);

            DrawSection("Technical · Modules");
            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(DiffuseGIFeature.settings)), DiffuseGI, true);

            EditorGUILayout.PropertyField(controls.FindPropertyRelative(nameof(SSGIStandaloneControls.performance)), DiffuseGI);

            DrawSection("Intensity");
            EditorGUILayout.PropertyField(controls.FindPropertyRelative(nameof(DiffuseGIFeature.Controls.intensity)), DiffuseGI);

            EditorGUILayout.PropertyField(controls.FindPropertyRelative(nameof(SSGIStandaloneControls.temporalBlend)), DiffuseGI);

            DrawSection("Event");
            DrawEvent(controls);

            EditorGUILayout.PropertyField(controls.FindPropertyRelative(nameof(DiffuseGIFeature.Controls.debug)));

            serializedObject.ApplyModifiedProperties();
        }

        static void DrawSection(string name)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(name, EditorStyles.boldLabel);
        }

        static void DrawEvent(SerializedProperty controls)
        {
            EditorGUILayout.PropertyField(controls.FindPropertyRelative(nameof(DiffuseGIFeature.Controls.passEvent)));

            var depthInput = controls.FindPropertyRelative(nameof(DiffuseGIFeature.Controls.depthInput));
            EditorGUILayout.PropertyField(depthInput);
            using (new EditorGUI.DisabledScope(depthInput.intValue == (int)DiffuseGIFeature.DepthInput.Opaque))
            {
                EditorGUILayout.PropertyField(
                    controls.FindPropertyRelative(nameof(DiffuseGIFeature.Controls.transparentOccluderLayers)), InputMask);
            }

            var output = controls.FindPropertyRelative(nameof(DiffuseGIFeature.Controls.output));
            using var change = new EditorGUI.ChangeCheckScope();
            EditorGUILayout.PropertyField(output, ColorOutput);
            if (change.changed && output.intValue == (int)DiffuseGIFeature.OutputMode.Vertex)
                AssignMissingVertexResources(controls);
        }

        internal static void AssignMissingVertexResources(SerializedProperty controls)
        {
            var gather = controls.FindPropertyRelative(nameof(DiffuseGIFeature.Controls.vertexGatherShader));
            if (!gather.objectReferenceValue)
                gather.objectReferenceValue = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                    VertexResourceDirectory + "SSVGIGather.compute");

            var surface = controls.FindPropertyRelative(nameof(DiffuseGIFeature.Controls.vertexSurfaceShader));
            if (!surface.objectReferenceValue)
                surface.objectReferenceValue = AssetDatabase.LoadAssetAtPath<Shader>(
                    VertexResourceDirectory + "SSVGISurface.shader");
        }
    }
}
