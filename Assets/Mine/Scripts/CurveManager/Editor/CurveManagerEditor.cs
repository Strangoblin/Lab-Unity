using UnityEngine;
using UnityEditor;
using System.Collections.Generic;

namespace Mine.Curves.Editor
{
    /// <summary>Scene strokes, knot handles and reusable curve data for one manager.</summary>
    [CustomEditor(typeof(CurveManager))]
    public sealed class CurveManagerEditor : UnityEditor.Editor
    {
        private CurveManager Manager => (CurveManager)target;
        private int _active;
        private bool _draw;
        private float _spacing = 0.15f;
        private CurveAsset.CurveDimension _plane = CurveAsset.CurveDimension.XZ;
        private Object _source;
        private Transform _group;
        private readonly List<Vector3> _stroke = new();
        private Plane _drawingPlane;
        private int _control;

        [MenuItem("GameObject/Curve/Curve Manager", false, 10)]
        private static void Create(MenuCommand command)
        {
            var go = new GameObject("Curve Manager", typeof(CurveManager));
            GameObjectUtility.SetParentAndAlign(go, command.context as GameObject);
            Undo.RegisterCreatedObjectUndo(go, "Create Curve Manager");
            Selection.activeGameObject = go;
        }

        private void OnDisable() => Cancel();

        public override void OnInspectorGUI()
        {
            var curves = Manager.Splines;
            _active = Mathf.Clamp(_active, 0, Mathf.Max(0, curves.Count - 1));
            EditorGUILayout.LabelField("Scene drawing", EditorStyles.boldLabel);
            _plane = (CurveAsset.CurveDimension)EditorGUILayout.EnumPopup("Plane (XYZ = View)", _plane);
            _spacing = Mathf.Max(0.001f, EditorGUILayout.FloatField("Point spacing", _spacing));
            if (GUILayout.Button(_draw ? "Stop drawing   [Esc]" : "Draw freehand in Scene", EditorStyles.miniButton))
            {
                if (_draw) Cancel();
                else _draw = true;
                SceneView.RepaintAll();
            }
            if (_draw) EditorGUILayout.HelpBox("Drag LMB to add a spline. Alt orbits. Esc finishes.", MessageType.Info);
            _group = (Transform)EditorGUILayout.ObjectField("Object group", _group, typeof(Transform), true);
            using (new EditorGUI.DisabledScope(!_group))
            {
                if (GUILayout.Button("Add one spline per child group"))
                {
                    Record("Add object splines");
                    foreach (Transform parent in _group)
                        if (parent.childCount >= 2)
                            curves.Add(new CurveSpline { Name = parent.name, ControlParent = parent });
                    Changed();
                }
            }
            EditorGUILayout.Space();
            EditorGUILayout.LabelField($"Splines  ·  {curves.Count}", EditorStyles.boldLabel);
            if (curves.Count > 0)
            {
                var names = new string[curves.Count];
                for (int i = 0; i < names.Length; i++) names[i] = $"{i + 1}   {curves[i].Name}";
                _active = EditorGUILayout.Popup("Edit spline", _active, names);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Add spline"))
                {
                    Record("Add spline");
                    curves.Add(new CurveSpline { Knots = { new CurveKnot(Vector3.zero), new CurveKnot(Vector3.right) } });
                    Changed();
                }
                using (new EditorGUI.DisabledScope(curves.Count == 0))
                {
                    if (GUILayout.Button("Remove spline"))
                    {
                        Record("Remove spline");
                        curves.RemoveAt(_active);
                        Changed();
                    }
                }
            }
            if (curves.Count > 0) DrawSpline(curves[_active]);
            DrawAssets();
        }

        private void DrawSpline(CurveSpline curve)
        {
            serializedObject.Update();
            var item = serializedObject.FindProperty("_splines").GetArrayElementAtIndex(_active);
            foreach (string field in new[] { "Name", "ControlParent", "Type", "Dimension", "Loop", "Frame", "Twist" })
                EditorGUILayout.PropertyField(item.FindPropertyRelative(field));
            if (!curve.ControlParent) EditorGUILayout.PropertyField(item.FindPropertyRelative("Knots"), true);
            else EditorGUILayout.HelpBox("Direct children drive knots. Local Z rotation sets tilt, X scale sets radius.", MessageType.Info);
            if (curve.Count < (curve.Loop ? 3 : 2))
                EditorGUILayout.HelpBox("Needs 2 knots for a path or 3 for a loop.", MessageType.Warning);
            var layers = item.FindPropertyRelative("Layers");
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Geometry", EditorStyles.boldLabel);
            for (int i = 0; i < layers.arraySize; i++)
            {
                var layer = layers.GetArrayElementAtIndex(i);
                using var box = new EditorGUILayout.VerticalScope(EditorStyles.helpBox);
                using (new EditorGUILayout.HorizontalScope())
                {
                    layer.isExpanded = EditorGUILayout.Foldout(layer.isExpanded,
                        layer.FindPropertyRelative("Name").stringValue, true);
                    if (GUILayout.Button("−", GUILayout.Width(25)))
                    {
                        layers.DeleteArrayElementAtIndex(i);
                        break;
                    }
                }
                if (!layer.isExpanded) continue;
                foreach (string field in new[] { "Name", "Material", "Sweep" })
                    EditorGUILayout.PropertyField(layer.FindPropertyRelative(field));
                if (!layer.FindPropertyRelative("Sweep").boolValue)
                {
                    EditorGUILayout.PropertyField(layer.FindPropertyRelative("Mesh"));
                    EditorGUILayout.PropertyField(layer.FindPropertyRelative("Count"));
                }
                foreach (string field in new[] { "TrimStart", "TrimEnd", "Alignment", "Offset", "Rotation", "Scale" })
                    EditorGUILayout.PropertyField(layer.FindPropertyRelative(field));
            }
            if (serializedObject.ApplyModifiedProperties()) SceneView.RepaintAll();
            if (GUILayout.Button("Add geometry layer"))
            {
                Record("Add geometry layer");
                curve.Layers.Add(new CurveLayer());
                Changed(false);
            }
        }

        private void DrawAssets()
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Curve data", EditorStyles.boldLabel);
            _source = EditorGUILayout.ObjectField("Data / legacy asset", _source, typeof(ScriptableObject), false);
            using (new EditorGUI.DisabledScope(_source is not CurveData && _source is not CurveAsset))
            {
                if (GUILayout.Button("Append from asset"))
                {
                    Record("Append curve data");
                    if (_source is CurveData data) Manager.Append(data);
                    else Manager.Append((CurveAsset)_source);
                    Changed();
                }
            }
            if (!GUILayout.Button("Save all as Curve Data…")) return;
            var path = EditorUtility.SaveFilePanelInProject("Save Curve Data", Manager.name, "asset", "Select curve data");
            if (string.IsNullOrEmpty(path)) return;
            var existing = AssetDatabase.LoadMainAssetAtPath(path);
            if (existing && existing is not CurveData)
            {
                EditorUtility.DisplayDialog("Curve Manager", "Choose a CurveData asset or a new path.", "OK");
                return;
            }
            var output = existing ? (CurveData)existing : CreateInstance<CurveData>();
            if (existing) Undo.RecordObject(output, "Update curve data");
            Manager.SaveTo(output);
            if (!existing) AssetDatabase.CreateAsset(output, path);
            EditorUtility.SetDirty(output);
            AssetDatabase.SaveAssetIfDirty(output);
            _source = output;
        }

        private void Record(string action) => Undo.RecordObject(Manager, action);

        private void Changed(bool selectLast = true)
        {
            if (selectLast) _active = Mathf.Max(0, Manager.Splines.Count - 1);
            PrefabUtility.RecordPrefabInstancePropertyModifications(Manager);
            Manager.Rebuild();
            SceneView.RepaintAll();
            Repaint();
        }

        // ═══════════════════════════════════════════════════════
        //  Scene editing — one drag is one undoable, independent spline.
        // ═══════════════════════════════════════════════════════
        private void OnSceneGUI()
        {
            var owner = Manager.transform;
            for (int i = 0; i < Manager.Paths.Count; i++)
            {
                var path = Manager.Paths[i];
                if (!path.Valid) continue;
                Handles.color = i == _active ? Color.cyan : new Color(0.7f, 0.8f, 0.9f);
                var line = new Vector3[path.Segments + 1];
                for (int j = 0; j < line.Length; j++)
                    line[j] = owner.TransformPoint(path.Positions[j % path.Positions.Count]);
                Handles.DrawAAPolyLine(3, line);
            }
            if (_draw) { DrawStroke(owner); return; }
            if (_active >= Manager.Splines.Count) return;
            var curve = Manager.Splines[_active];
            for (int i = 0; i < curve.Count; i++)
            {
                var knot = curve.ReadKnot(owner, i);
                var point = owner.TransformPoint(knot.Position);
                Handles.color = Color.yellow;
                EditorGUI.BeginChangeCheck();
                var next = Handles.FreeMoveHandle(point, HandleUtility.GetHandleSize(point) * 0.065f,
                    Vector3.zero, Handles.SphereHandleCap);
                if (!EditorGUI.EndChangeCheck()) continue;
                if (curve.ControlParent)
                {
                    var child = curve.ControlParent.GetChild(i);
                    Undo.RecordObject(child, "Move curve control");
                    child.position = next;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(child);
                }
                else
                {
                    Record("Move curve knot");
                    knot.Position = owner.InverseTransformPoint(next);
                    curve.Knots[i] = knot;
                }
                Changed(false);
            }
        }

        private void Cancel()
        {
            if (_control != 0 && GUIUtility.hotControl == _control) GUIUtility.hotControl = 0;
            _control = 0;
            _stroke.Clear();
            _draw = false;
        }

        private void DrawStroke(Transform owner)
        {
            var e = Event.current;
            int id = GUIUtility.GetControlID(FocusType.Passive);
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                Cancel();
                Repaint();
                e.Use();
                return;
            }
            if (e.type == EventType.Layout && !e.alt) HandleUtility.AddDefaultControl(id);
            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && HandleUtility.nearestControl == id)
            {
                Vector3 normal = _plane switch
                {
                    CurveAsset.CurveDimension.XY => owner.forward,
                    CurveAsset.CurveDimension.XZ => owner.up,
                    CurveAsset.CurveDimension.YZ => owner.right,
                    _ => SceneView.currentDrawingSceneView.camera.transform.forward
                };
                _drawingPlane = new Plane(normal, owner.position);
                GUIUtility.hotControl = _control = id;
                _stroke.Clear();
            }
            if (_control == 0 || GUIUtility.hotControl != _control) return;
            if (e.type == EventType.Repaint)
            {
                Handles.color = Color.yellow;
                if (_stroke.Count > 1) Handles.DrawAAPolyLine(3, _stroke.ToArray());
            }
            if (e.type != EventType.MouseDown && e.type != EventType.MouseDrag && e.type != EventType.MouseUp) return;
            var ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
            if (_drawingPlane.Raycast(ray, out float distance))
            {
                var point = ray.GetPoint(distance);
                float threshold = e.type == EventType.MouseUp ? 0.001f : _spacing;
                if (_stroke.Count == 0 || Vector3.Distance(point, _stroke[^1]) >= threshold) _stroke.Add(point);
            }
            if (e.type == EventType.MouseUp)
            {
                GUIUtility.hotControl = _control = 0;
                if (_stroke.Count >= 2)
                {
                    Record("Draw spline");
                    var spline = new CurveSpline { Name = "Stroke", Dimension = _plane };
                    foreach (var point in _stroke) spline.Knots.Add(new CurveKnot(owner.InverseTransformPoint(point)));
                    Manager.Splines.Add(spline);
                    Changed();
                }
                _stroke.Clear();
            }
            e.Use();
            SceneView.RepaintAll();
        }
    }
}
