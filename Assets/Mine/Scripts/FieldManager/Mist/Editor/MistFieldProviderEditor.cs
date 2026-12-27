using UnityEditor;
using UnityEngine;

namespace Mine.Fields.Editor
{
    [CustomEditor(typeof(MistFieldProvider)), CanEditMultipleObjects]
    public sealed class MistFieldProviderEditor : UnityEditor.Editor
    {
        private SerializedProperty _render;
        private bool _debug;

        private void OnEnable() => _render = serializedObject.FindProperty("_renderSettings");

        private void Field(string name, string label = null)
        {
            var property = name[0] == '_' ? serializedObject.FindProperty(name) : _render.FindPropertyRelative(name);
            EditorGUILayout.PropertyField(property, new GUIContent(label ?? property.displayName, property.tooltip));
        }

        private bool Layer(string name, string title)
        {
            var enabled = _render.FindPropertyRelative(name);
            var row = EditorGUILayout.GetControlRect();
            var label = EditorGUI.BeginProperty(row, new GUIContent(title), enabled);
            EditorGUI.BeginChangeCheck();
            bool value = EditorGUI.ToggleLeft(row, label, enabled.boolValue, EditorStyles.boldLabel);
            if (EditorGUI.EndChangeCheck()) enabled.boolValue = value;
            EditorGUI.EndProperty();
            return enabled.boolValue || enabled.hasMultipleDifferentValues;
        }

        private static void Title(string title)
        {
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var local = _render.FindPropertyRelative("localEnabled");
            if (local.boolValue || local.hasMultipleDifferentValues)
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    Title("Camera");
                    Field("_groundLayerMask", "Ground Layer Mask");
                    Field("_quality", "Resolution");
                }
                EditorGUILayout.Space(4);

                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    Title("Volume");
                    Field("volumeMode", "Mode");
                    Field("_followTarget", "Anchor");
                    Field("_size", "Size");
                    Field("_baseThickness", "Base Thickness");
                }
                EditorGUILayout.Space(4);

                var mode = _render.FindPropertyRelative("volumeMode");
                if (mode.hasMultipleDifferentValues || mode.intValue == (int)MistVolumeMode.Mesh)
                {
                    using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                    {
                        Title("Mesh");
                        Field("meshSegments");
                    }
                    EditorGUILayout.Space(4);
                }
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if (Layer("localEnabled", "Local Fog"))
                {
                    using (new EditorGUI.IndentLevelScope())
                    {
                        Title("Marching");
                        Field("quality");
                        Field("stepCount");
                        EditorGUILayout.Space(4);
                        Title("Texture");
                        Field("textureTaps", "Texture Taps");
                        Field("densityTexture", "Density Texture");
                        Field("scale");
                        Field("speed");
                        Field("rotation");
                        Field("densityOffset");
                        Field("speedOffset");
                        Field("directionOffset");
                        Field("threshold");
                        EditorGUILayout.Space(4);
                        if (Layer("flowEnabled", "Planar Flow"))
                        {
                            Field("flowMap", "Flow Map");
                            Field("flowStrength", "Strength");
                            var mode = _render.FindPropertyRelative("volumeMode");
                            if (mode.hasMultipleDifferentValues || mode.intValue == (int)MistVolumeMode.Mesh)
                                Field("slopeWeight", "Weight");
                            Field("obstacle");
                            Field("interaction");
                        }
                        EditorGUILayout.Space(4);
                        Title("Shape");
                        Field("edgeFade");
                        Field("_heightFade", "Height Fade");
                        EditorGUILayout.Space(4);
                        Title("Scattering");
                        Field("baseColorA", "Base Color A");
                        Field("baseColorB", "Base Color B");
                        Field("softness");
                        Field("phaseG", "Phase G");
                        Field("secondaryScattering");
                        Field("ambientIntensity");
                        Field("lightDistance");
                    }
                }
            }

            EditorGUILayout.Space(4);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if (Layer("globalEnabled", "Global Fog"))
                {
                    using (new EditorGUI.IndentLevelScope())
                    {
                        Field("globalCenter", "Center");
                        Field("globalSize", "Size");
                        Field("globalFogColor", "Color");
                        Field("globalSoftness", "Softness");
                        Field("globalHeightFade", "Height Fade");
                    }
                }
            }
            if (local.boolValue || local.hasMultipleDifferentValues)
            {
                _debug = EditorGUILayout.Foldout(_debug, "Debug", true);
                if (_debug)
                {
                    Field("debugMode", "View");
                    if (_render.FindPropertyRelative("flowEnabled").boolValue && GUILayout.Button("Pulse at Anchor"))
                    {
                        foreach (MistFieldProvider provider in targets)
                        {
                            var center = provider.PublishedCenter;
                            provider.PushFlow(new Vector2(center.x, center.z), new Vector2(8f, 0f), 2f);
                        }
                    }
                }
            }

            if (serializedObject.ApplyModifiedProperties())
                SceneView.RepaintAll();
        }
    }
}
