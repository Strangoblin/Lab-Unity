using UnityEngine;
using UnityEditor;

namespace Mine.Curves.Editor
{
    /// <summary>Bind a preset to every new stroke or override it on a named spline.</summary>
    [CustomEditor(typeof(CurveOutput), true)]
    public sealed class CurveOutputEditor : UnityEditor.Editor
    {
        private bool _showOverrides;

        public override void OnInspectorGUI()
        {
            var output = (CurveOutput)target;
            EditorGUI.BeginChangeCheck();
            var source = (CurveManager)EditorGUILayout.ObjectField("Curve source", output.Source, typeof(CurveManager), true);
            var profile = (CurveProfile)EditorGUILayout.ObjectField("Default profile", output.DefaultProfile, output.ProfileType, false);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(output, "Bind curve profile");
                output.Bind(source, profile);
                PrefabUtility.RecordPrefabInstancePropertyModifications(output);
            }
            if (!source) return;
            if (!profile)
                EditorGUILayout.HelpBox("Assign a default profile for new strokes. Create one via Assets → Create → Mine → Curve.", MessageType.Info);

            _showOverrides = EditorGUILayout.Foldout(_showOverrides, "Spline overrides", true);
            if (_showOverrides)
            {
                foreach (var spline in source.Splines)
                {
                    var previous = output.GetOverride(spline.Id);
                    var next = (CurveProfile)EditorGUILayout.ObjectField(spline.Name, previous, output.ProfileType, false);
                    if (next == previous) continue;
                    Undo.RecordObject(output, "Override curve profile");
                    output.SetOverride(spline.Id, next);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(output);
                }
            }
            EditorGUILayout.LabelField("Generated", output.GeneratedCount.ToString());
        }
    }
}
