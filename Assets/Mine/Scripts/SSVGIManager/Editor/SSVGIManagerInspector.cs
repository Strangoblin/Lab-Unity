using System;
using UnityEditor;
using UnityEngine;
using Mode = Mine.SSVGI.SSVGIManager.DisplayMode;

namespace Mine.SSVGI.Editor
{
    [CustomEditor(typeof(SSVGIManager)), CanEditMultipleObjects]
    public sealed class SSVGIManagerInspector : UnityEditor.Editor
    {
        static readonly string[] Views = { "Composite", "Base Only", "Vertex Distribution", "Screen Input", "GI Only" };
        static readonly int[] Modes = { (int)Mode.VertexGI, (int)Mode.BaseOnly, (int)Mode.VertexDistribution,
            (int)Mode.ScreenInput, (int)Mode.FragOutput };
        bool advanced;
        string summary;
        MessageType status;

        SerializedProperty Prop(string name) => serializedObject.FindProperty(name);

        void Field(string name, string label, string tooltip = null)
        {
            var property = Prop(name);
            EditorGUILayout.PropertyField(property, new GUIContent(label, tooltip ?? property.tooltip));
        }

        static void DrawSection(string title)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var manager = (SSVGIManager)target;
            DrawSection("Data");
            Field(nameof(manager.giMode), "GI Mode", "Static caches static receivers. Dynamic uses camera history only. Hybrid caches static receivers and tracks moving ones per camera.");
            var giMode = Prop(nameof(manager.giMode));
            bool usesCache = giMode.hasMultipleDifferentValues || giMode.intValue != (int)SSVGIManager.GIMode.Dynamic;
            if (giMode.hasMultipleDifferentValues || giMode.intValue != (int)SSVGIManager.GIMode.Static)
                Field(nameof(manager.dynamicLayers), "Dynamic Layers", "Layers for non-static receivers. Update Receivers after adding objects or layers.");
            if (usesCache)
                Field(nameof(manager.updateStaticGI), "Update Static GI", "Turn off to freeze the cache. Missing samples still use camera history.");

            DrawSection("Render");
            var display = Prop(nameof(manager.display));
            EditorGUI.showMixedValue = display.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            int selected = EditorGUILayout.IntPopup("Preview", display.intValue, Views, Modes);
            if (EditorGUI.EndChangeCheck()) display.intValue = selected;
            EditorGUI.showMixedValue = false;
            var mode = (Mode)display.intValue;
            if (mode == Mode.VertexDistribution)
                Field(nameof(manager.vertexRadius), "Vertex Radius (px)", "Purple indicates cached GI, cyan live history and amber missing or expired samples.");
            if (mode == Mode.FragOutput)
                EditorGUILayout.HelpBox("GI Only shows unscaled lighting. Use Composite to preview intensity.", MessageType.Info);
            using (new EditorGUI.DisabledScope(!display.hasMultipleDifferentValues &&
                mode != Mode.VertexGI && mode != Mode.ScreenCurrent && mode != Mode.ScreenTemporal))
                Field(nameof(manager.intensity), "Intensity", "Scales receiver lighting before the SSGI Diffuse GI intensity is applied.");

            DrawSection("Sampling");
            var response = Prop(nameof(manager.timeConstant));
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.Slider(response, .01f, 3f, new GUIContent("Vertex Color Buffer (s)",
                "Longer values smooth lighting changes. Sets offscreen hold to 3× and fade to 2× this duration."));
            if (EditorGUI.EndChangeCheck())
            {
                Prop(nameof(manager.holdSeconds)).floatValue = 3f * response.floatValue;
                Prop(nameof(manager.staleFadeSeconds)).floatValue = 2f * response.floatValue;
            }
            var lod = Prop(nameof(manager.enablePointLod));
            using (new EditorGUI.DisabledScope(!lod.boolValue && !lod.hasMultipleDifferentValues))
            {
                Field(nameof(manager.lodPixelSpacing), "Vertex Spacing (px)");
                Field(nameof(manager.lodWarmupUpdates), "Vertex Blend Frames");
            }
            EditorGUILayout.Space();
            advanced = EditorGUILayout.Foldout(advanced, "Advanced & Debug", true);
            if (advanced)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    if (usesCache)
                    {
                        Field(nameof(manager.staticWeight), "Static Weight", "Accumulated weight needed to fully trust static lighting.");
                        Field(nameof(manager.staticConfidence), "Min Confidence", "Reject weak observations and grazing angles.");
                    }
                    Field(nameof(manager.samplingCamera), "Sampling Camera");
                    Field(nameof(manager.vertexUpdateRate), "Update Rate", "Used when SSGI Diffuse Update Rate is Auto.");
                    Field(nameof(manager.maxDepthError), "Max Depth Error");
                    Field(nameof(manager.holdSeconds), "Offscreen Hold (s)");
                    Field(nameof(manager.staleFadeSeconds), "Offscreen Fade (s)");
                    Field(nameof(manager.enablePointLod), "Distance LOD");
                    if (lod.boolValue || lod.hasMultipleDifferentValues)
                    {
                        Field(nameof(manager.lodMode), "LOD Mode");
                        Field(nameof(manager.lodVisibilityFactor), "Visibility Factor");
                        if (Prop(nameof(manager.lodMode)).intValue == (int)SSVGIManager.PointLodMode.Stage)
                        {
                            Field(nameof(manager.lodHysteresis), "LOD Hysteresis");
                            Field(nameof(manager.lodOverride), "LOD Override");
                        }
                    }
                    Field(nameof(manager.input), "Input");
                    Field(nameof(manager.display), "Debug View");
                }
            }
            serializedObject.ApplyModifiedProperties();
            DrawActions(manager, usesCache);
        }

        void DrawActions(SSVGIManager manager, bool usesCache)
        {
            DrawSection("Actions");
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(serializedObject.isEditingMultipleObjects ||
                    EditorApplication.isPlayingOrWillChangePlaymode || EditorUtility.IsPersistent(manager)))
                {
                    if (GUILayout.Button(new GUIContent("Update Receivers", "Collect receivers, bake missing layouts and reset lighting history.")))
                    {
                        try
                        {
                            summary = StaticReceiverBake.Apply(manager);
                            status = MessageType.Info;
                        }
                        catch (Exception ex)
                        {
                            summary = ex.Message;
                            status = MessageType.Error;
                        }
                        serializedObject.Update();
                    }
                }
                if (usesCache && GUILayout.Button("Clear Static GI"))
                {
                    foreach (SSVGIManager item in targets) item.ClearStaticGI();
                    SceneView.RepaintAll();
                }
            }
            DrawSection("Status");
            if (serializedObject.isEditingMultipleObjects)
            {
                EditorGUILayout.HelpBox("Select one manager to update receivers or inspect the current layout.", MessageType.Info);
                return;
            }
            EditorGUILayout.LabelField("Receivers", manager.receivers.Length.ToString());
            EditorGUILayout.LabelField("Layouts", manager.pointLayouts.Length.ToString());
            EditorGUILayout.LabelField("GI Points", manager.ActiveVertexCount.ToString("N0"));
            if (!manager.UsesStaticReceivers)
                EditorGUILayout.HelpBox("Legacy bindings are active. Use Update Receivers to collect objects by GI Mode.", MessageType.Info);
            if (!string.IsNullOrEmpty(summary)) EditorGUILayout.HelpBox(summary, status);
        }
    }
}
