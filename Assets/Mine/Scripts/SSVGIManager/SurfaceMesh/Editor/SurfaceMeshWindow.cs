using UnityEngine;
using UnityEditor;
using System;

namespace Mine.Surfaces.Editor
{
    /// <summary>小屋静态表面检查器。窗口拥有快照和绘制目标，不操作当前场景。</summary>
    public sealed class SurfaceMeshWindow : EditorWindow
    {
        private static readonly string[] Modes = { "原网格", "重建表面", "拓扑", "重建采样点", "原始顶点", "世界法线" };
        private static readonly string[] Labels = { "内部", "重连", "开放", "硬边", "子网格", "歧义" };
        private static readonly Color32[] Colors =
        {
            new(93, 129, 157, 255), new(39, 246, 234, 255), new(255, 153, 44, 255),
            new(191, 212, 255, 255), new(218, 124, 255, 255), new(255, 45, 124, 255)
        };

        private CottagePreview _preview;
        private RenderTexture _target;
        private string[] _choices;
        private string[] _counts;
        private string _summary;
        private int _selection;
        private bool _dirty;
        [SerializeField] private CottagePreview.View _view = CottagePreview.View.Topology;

        [MenuItem("Tools/Surface Mesh/Emberfall Cottage")]
        public static void Open()
        {
            var window = GetWindow<SurfaceMeshWindow>("Surface Mesh");
            window.minSize = new Vector2(650, 410);
            window.Show();
        }

        private void OnDisable()
        {
            _preview?.Dispose();
            _preview = null;
            if (_target)
                DestroyImmediate(_target);
        }

        private void Reload()
        {
            var next = new CottagePreview();
            _preview?.Dispose();
            _preview = next;
            _choices = new string[next.Instances.Count + 1];
            _choices[0] = $"整座小屋 · {next.Instances.Count} 个实例";
            for (int i = 0; i < next.Instances.Count; i++)
                _choices[i + 1] = $"{i+1:00}   {next.Instances[i].Name}";
            _selection = 0;
            FrameSelection();
        }

        // ════════════════════════════════════════════════════════════
        //  取景与统计 — 成对邻接计一次，未连接的边按半边计
        // ════════════════════════════════════════════════════════════

        private void FrameSelection()
        {
            _preview.Rotation = _preview.InitialRotation;
            _preview.Center = _preview.InitialCenter;
            _preview.Size = _preview.InitialSize;
            if (_selection > 0)
            {
                var bounds = _preview.Instances[_selection - 1].Bounds;
                _preview.Center = bounds.center;
                _preview.Size = Mathf.Max(0.01f, bounds.extents.magnitude * 1.1f);
            }

            int vertices = 0, points = 0, faces = 0;
            var counts = new int[Labels.Length];
            for (int i = 0; i < _preview.Instances.Count; i++)
            {
                if (_selection != 0 && i != _selection - 1)
                    continue;
                var item = _preview.Instances[i];
                vertices += item.Original.vertexCount;
                var surface = item.Surface;
                points += surface.Positions.Count;
                faces += surface.Faces.Count;
                for (int k = 0; k < surface.Corners.Count; k++)
                {
                    var c = surface.Corners[k];
                    if (c.Opposite < 0 || k < c.Opposite)
                        counts[(int)c.Edge]++;
                }
            }

            _counts = Array.ConvertAll(counts, n => n.ToString("N0"));
            _summary = $"源顶点  {vertices:N0}       表面点  {points:N0}       三角形  {faces:N0}";
            if (_selection == 0)
                _summary += $"       共享几何模板  {_preview.TemplateCount}";
            _dirty = true;
        }

        private void OnGUI()
        {
            if (_preview == null)
                Reload();

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                int choice = EditorGUILayout.Popup(_selection, _choices, EditorStyles.toolbarPopup, GUILayout.Width(224));
                if (choice != _selection)
                {
                    _selection = choice;
                    FrameSelection();
                }
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("复位", EditorStyles.toolbarButton)) FrameSelection();
                if (GUILayout.Button("重读小屋", EditorStyles.toolbarButton)) Reload();
            }

            EditorGUI.BeginChangeCheck();
            _view = (CottagePreview.View)GUILayout.Toolbar((int)_view, Modes, GUILayout.Height(26));
            _dirty |= EditorGUI.EndChangeCheck();
            EditorGUILayout.LabelField(_summary, EditorStyles.boldLabel);
            var rect = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            HandleInput(rect);
            if (Event.current.type == EventType.Repaint)
                DrawPreview(rect);

            using (new EditorGUILayout.HorizontalScope())
            {
                for (int i = 0; i < Labels.Length; i++)
                {
                    var swatch = GUILayoutUtility.GetRect(10, 10, GUILayout.Width(10));
                    swatch.y += 4;
                    EditorGUI.DrawRect(swatch, Colors[i]);
                    GUILayout.Label(Labels[i] + "  " + _counts[i], EditorStyles.miniLabel);
                }
            }
            EditorGUILayout.LabelField("左键旋转   ·   右键平移   ·   滚轮缩放      |      内部、重连按边计，其余按面侧计", EditorStyles.miniLabel);
        }

        private void HandleInput(Rect rect)
        {
            var e = Event.current;
            if (!rect.Contains(e.mousePosition))
                return;
            if (e.type == EventType.ScrollWheel)
                _preview.Size = Mathf.Clamp(_preview.Size * Mathf.Exp(e.delta.y * 0.05f), 0.005f, 60f);
            else if (e.type == EventType.MouseDrag && e.button == 0)
                _preview.Rotation = Quaternion.AngleAxis(e.delta.x * 0.4f, Vector3.up)
                    * _preview.Rotation * Quaternion.AngleAxis(-e.delta.y * 0.4f, Vector3.right);
            else if (e.type == EventType.MouseDrag && e.button == 1)
                _preview.Center += _preview.Rotation * new Vector3(-e.delta.x, e.delta.y, 0)
                    * (2 * _preview.Size / Mathf.Max(1, rect.height));
            else
                return;
            e.Use();
            _dirty = true;
            Repaint();
        }

        private void DrawPreview(Rect rect)
        {
            float scale = EditorGUIUtility.pixelsPerPoint;
            int w = Mathf.Max(1, Mathf.RoundToInt(rect.width * scale));
            int h = Mathf.Max(1, Mathf.RoundToInt(rect.height * scale));
            if (!_target || _target.width != w || _target.height != h || !_target.IsCreated())
            {
                if (_target)
                    DestroyImmediate(_target);
                _target = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                    { hideFlags = HideFlags.HideAndDontSave };
                _target.Create();
                _dirty = true;
            }
            if (_dirty)
            {
                var previous = RenderTexture.active;
                try { _preview.Render(_target, _view, _selection - 1); }
                finally { RenderTexture.active = previous; }
                _dirty = false;
            }
            GUI.DrawTexture(rect, _target);
        }
    }
}
