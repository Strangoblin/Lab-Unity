using UnityEngine;
using UnityEditor;
using Mine.RampBaker;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Object = UnityEngine.Object;
using Filter = Mine.TextureManager.TextureCatalog.Filter;

namespace Mine.TextureManager
{
    /// <summary>Browse project textures and LUTs without touching their consumers.</summary>
    internal sealed class TextureManagerWindow : EditorWindow
    {
        private const float DetailsWidth = 272;
        private const float CardHeight = 128;
        private const float CardWidth = 148;
        private static readonly string[] Tabs = { "All", "LUT", "2D", "3D", "Cube", "Array", "RT", "Ramp" };

        [SerializeField] private string _selectedGuid;
        [SerializeField] private string _search = "";
        [SerializeField] private Filter _filter;
        private readonly HashSet<string> _files = new();
        private string[] _folders = Array.Empty<string>();
        private List<TextureCatalog> _catalog;
        private List<TextureCatalog> _visible;
        private readonly string[] _tabs = new string[Tabs.Length];
        private TextureCatalog _selected;
        private Vector2 _scroll;
        private Vector2 _detailsScroll;
        private string _rename;
        private string _error;
        private UnityEditor.Editor _preview;
        private Texture2D _rampPreview;
        private TextureCatalog _drag;
        private Vector2 _mouseDown;
        private GUIStyle _caption;
        private GUIStyle _metadata;

        [MenuItem("Tools/Manager/Texture Manager")]
        private static void Open()
        {
            GetWindow<TextureManagerWindow>("Texture Manager").minSize = new Vector2(760, 510);
        }

        private void OnEnable() => Refresh();
        private void OnProjectChange() => Refresh();
        private void OnDisable() => ReleasePreview();

        private void ReleasePreview()
        {
            if (_preview) DestroyImmediate(_preview);
            if (_rampPreview) DestroyImmediate(_rampPreview);
            _preview = null;
            _rampPreview = null;
        }

        private void Refresh()
        {
            _catalog = TextureCatalog.Scan();
            FilterResults();
            Repaint();
        }

        private void FilterResults()
        {
            var scope = _catalog.Where(item => item.MatchesScope(_search, _files, _folders)).ToList();
            for (int i = 0; i < Tabs.Length; i++)
                _tabs[i] = $"{Tabs[i]}  {scope.Count(item => item.Matches((Filter)i))}";
            _visible = scope.Where(item => item.Matches(_filter)).ToList();
            SelectItem(_visible.FirstOrDefault(item => item.Guid == _selectedGuid) ?? _visible.FirstOrDefault());
        }

        private void SelectItem(TextureCatalog item)
        {
            if (_selected == item) return;
            ReleasePreview();
            _selected = item;
            _selectedGuid = item?.Guid;
            _detailsScroll = Vector2.zero;
            _rename = null;
            _drag = null;
        }

        private void OnGUI()
        {
            HandleDrop();
            DrawToolbar();
            if (!string.IsNullOrEmpty(_error))
            {
                using var row = new EditorGUILayout.HorizontalScope();
                EditorGUILayout.HelpBox(_error, MessageType.Warning);
                if (GUILayout.Button("Dismiss", GUILayout.Width(70))) _error = null;
            }
            using var body = new EditorGUILayout.HorizontalScope();
            DrawGrid(GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)));
            using var details = new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Width(DetailsWidth), GUILayout.ExpandHeight(true));
            using var scroll = new EditorGUILayout.ScrollViewScope(_detailsScroll, GUILayout.Width(DetailsWidth - 6));
            _detailsScroll = scroll.scrollPosition;
            if (_selected != null) DrawDetails(_selected);
            else EditorGUILayout.HelpBox("No matches. Clear search or change the filter.", MessageType.Info);
        }

        private void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label("Textures", EditorStyles.boldLabel, GUILayout.Width(68));
                string query = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField);
                if (query != _search)
                {
                    _search = query;
                    _scroll = Vector2.zero;
                    FilterResults();
                }
                if (GUILayout.Button("Refresh", EditorStyles.toolbarButton)) Refresh();
                if (GUILayout.Button("Create", EditorStyles.toolbarDropDown)) ShowTools();
            }
            EditorGUILayout.Space(3);
            var filter = (Filter)GUILayout.Toolbar((int)_filter, _tabs);
            if (filter != _filter)
            {
                _filter = filter;
                _scroll = Vector2.zero;
                FilterResults();
            }

            using var row = new EditorGUILayout.HorizontalScope();
            if (_files.Count + _folders.Length == 0)
                GUILayout.Label("Drop project textures or folders to filter    ·    Drag a tile out to use the asset", EditorStyles.miniLabel);
            else
            {
                string scope = _files.Count == 0 && _folders.Length == 1 ? _folders[0] : $"Assets  {_files.Count}    Folders  {_folders.Length}";
                GUILayout.Label("Scope    " + scope, EditorStyles.miniBoldLabel);
                if (GUILayout.Button("Clear scope", EditorStyles.miniButton, GUILayout.Width(90))) SetScope(Array.Empty<Object>());
            }
        }

        private static void ShowTools()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("FGD LUT"), false, FGDLutBakerWindow.ShowWindow);
            menu.AddItem(new GUIContent("SSS LUT"), false, SSSLutBaker.SSSLutBakerWindow.ShowWindow);
            menu.AddItem(new GUIContent("Fabric LUT"), false, FabricLutBaker.FabricLutBakerWindow.ShowWindow);
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Color Ramp"), false, RampBakerWindow.ShowWindow);
            menu.AddItem(new GUIContent("Noise"), false, NoiseGeneratorWindow.ShowWindow);
            menu.AddItem(new GUIContent("HDR Map"), false, HDRMaps.Editor.HDRMapBakerWindow.ShowWindow);
            menu.AddItem(new GUIContent("HDR Map Converter"), false, HDRMaps.Editor.HDRMapConverterWindow.ShowWindow);
            menu.ShowAsContext();
        }

        // ════════════════════════════════════════════════════════════
        //  Grid — load visible thumbnails only
        // ════════════════════════════════════════════════════════════

        private void DrawGrid(Rect rect)
        {
            if (Event.current.type == EventType.Layout || rect.width <= 20) return;
            _caption ??= new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter };
            _metadata ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter };
            float width = rect.width - 18;
            int columns = Mathf.Max(1, Mathf.FloorToInt(width / CardWidth));
            float cell = width / columns;
            int rows = (_visible.Count + columns - 1) / columns;
            _scroll = GUI.BeginScrollView(rect, _scroll, new Rect(0, 0, width, rows * CardHeight));
            int first = Mathf.Max(0, Mathf.FloorToInt(_scroll.y / CardHeight));
            int last = Mathf.Min(rows, Mathf.CeilToInt((_scroll.y + rect.height) / CardHeight));
            for (int index = first * columns; index < Math.Min(_visible.Count, last * columns); index++)
            {
                var card = new Rect(index % columns * cell + 3, index / columns * CardHeight + 2, cell - 6, CardHeight - 5);
                DrawCard(card, _visible[index]);
            }
            GUI.EndScrollView();
        }

        private void DrawCard(Rect card, TextureCatalog item)
        {
            var evt = Event.current;
            if (evt.type == EventType.MouseDown && evt.button == 0 && card.Contains(evt.mousePosition))
            {
                GUI.FocusControl(null);
                SelectItem(item);
                _drag = item;
                _mouseDown = evt.mousePosition;
                if (evt.clickCount == 2) Inspect(AssetDatabase.LoadMainAssetAtPath(item.Path));
                evt.Use();
                Repaint();
            }
            if (evt.type == EventType.MouseDrag && _drag == item && (evt.mousePosition - _mouseDown).sqrMagnitude > 16)
            {
                var asset = AssetDatabase.LoadMainAssetAtPath(item.Path);
                _drag = null;
                if (!asset) return;
                DragAndDrop.PrepareStartDrag();
                DragAndDrop.objectReferences = new[] { asset };
                DragAndDrop.StartDrag(item.Name);
                evt.Use();
            }
            if (evt.type == EventType.MouseUp) _drag = null;
            if (evt.type != EventType.Repaint) return;

            bool selected = item == _selected;
            EditorGUI.DrawRect(card, selected ? new Color(.16f, .37f, .60f) : new Color(0, 0, 0, .12f));
            var image = new Rect(card.x + 4, card.y + 4, card.width - 8, 79);
            EditorGUI.DrawRect(image, new Color(.12f, .12f, .12f));
            var main = AssetDatabase.LoadMainAssetAtPath(item.Path);
            if (!main) return;
            if (main is Texture2D flat) DrawFlat(image, flat);
            else if (main is RenderTexture rt) DrawRenderTexture(image, rt);
            else
            {
                var thumb = AssetPreview.GetAssetPreview(main);
                if (!thumb && AssetPreview.IsLoadingAssetPreviews()) Repaint();
                thumb = thumb ? thumb : AssetPreview.GetMiniThumbnail(main);
                if (thumb) GUI.DrawTexture(image, thumb, ScaleMode.ScaleToFit);
            }

            string kind = item.IsLut ? "LUT" : Tabs[(int)item.Kind];
            string info = main is Texture texture ? TextureCatalog.Dimensions(texture) : "Source";
            var title = new GUIContent(item.Name, item.Path);
            float size = _caption.CalcSize(title).x;
            if (size > card.width - 8)
            {
                int half = Mathf.FloorToInt(item.Name.Length * (card.width - 26) / (size * 2));
                title.text = item.Name.Substring(0, half) + "…" + item.Name.Substring(item.Name.Length - half);
            }
            GUI.Label(new Rect(card.x + 3, card.y + 84, card.width - 6, 20), title, _caption);
            GUI.Label(new Rect(card.x, card.y + 103, card.width, 16), $"{kind}    {info}", _metadata);
        }

        private static void DrawRenderTexture(Rect rect, RenderTexture rt)
        {
            // The native RenderTexture inspector can reserialize an older asset on enable.
            if (rt.IsCreated() && rt.dimension == UnityEngine.Rendering.TextureDimension.Tex2D)
                EditorGUI.DrawPreviewTexture(rect, rt, null, ScaleMode.ScaleToFit);
            else GUI.Label(rect, "RT · No live preview", EditorStyles.centeredGreyMiniLabel);
        }

        private static void DrawFlat(Rect rect, Texture2D texture)
        {
            EditorGUI.DrawPreviewTexture(rect, texture, null, texture.height == 1 ? ScaleMode.StretchToFill : ScaleMode.ScaleToFit);
        }

        // ════════════════════════════════════════════════════════════
        //  Asset details — previews are owned by the window
        // ════════════════════════════════════════════════════════════

        private void DrawDetails(TextureCatalog item)
        {
            var asset = AssetDatabase.LoadMainAssetAtPath(item.Path);
            if (!asset) return;
            EditorGUILayout.LabelField(item.Name, EditorStyles.boldLabel);
            var rect = GUILayoutUtility.GetRect(1, 164, GUILayout.ExpandWidth(true));
            DrawPreview(rect, asset);
            if (asset is Texture texture)
            {
                EditorGUILayout.LabelField($"{asset.GetType().Name}    ·    {TextureCatalog.Dimensions(texture)}", EditorStyles.boldLabel);
                EditorGUILayout.LabelField(texture.graphicsFormat.ToString(), EditorStyles.miniLabel);
                EditorGUILayout.LabelField($"{texture.mipmapCount} mips    ·    {texture.filterMode}    ·    {texture.wrapMode}", EditorStyles.miniLabel);
            }
            else if (asset is ColorRampAsset ramp)
                EditorGUILayout.LabelField($"Ramp source    ·    {ramp.Stops.Count} stops    ·    {ramp.Resolution} px");
            var file = new FileInfo(item.Path);
            if (file.Exists) EditorGUILayout.LabelField("File    " + EditorUtility.FormatBytes(file.Length), EditorStyles.miniLabel);
            EditorGUILayout.LabelField(item.Path, EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Inspect")) Inspect(asset);
                if (GUILayout.Button("Ping")) EditorGUIUtility.PingObject(asset);
                if (GUILayout.Button("Copy path")) EditorGUIUtility.systemCopyBuffer = item.Path;
            }

            EditorGUILayout.Space(6);
            using var disabled = new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode);
            if (asset is Texture)
            {
                if (item.NamedLut)
                    EditorGUILayout.LabelField("LUT detected by file name", EditorStyles.miniLabel);
                if (!item.NamedLut || item.LabelledLut)
                    if (GUILayout.Button(item.LabelledLut ? "Remove LUT label" : "Add LUT label")) Run(item.ToggleLabel);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Duplicate")) Run(item.Duplicate);
                if (GUILayout.Button("Rename…")) _rename = item.Name;
                if (GUILayout.Button("Trash…")) Run(item.Trash);
            }
            if (_rename != null)
            {
                _rename = EditorGUILayout.TextField(_rename);
                using var row = new EditorGUILayout.HorizontalScope();
                if (GUILayout.Button("Cancel")) _rename = null;
                if (GUILayout.Button("Rename")) Run(() => item.Rename(_rename));
            }
        }

        private void DrawPreview(Rect rect, Object asset)
        {
            EditorGUI.DrawRect(rect, new Color(.12f, .12f, .12f));
            if (asset is ColorRampAsset ramp)
            {
                if (!_rampPreview) _rampPreview = Mine.RampBaker.RampBaker.Bake(ramp);
                if (_rampPreview) DrawFlat(rect, _rampPreview);
            }
            else if (asset is Texture2D texture) DrawFlat(rect, texture);
            else if (asset is RenderTexture rt) DrawRenderTexture(rect, rt);
            else
            {
                UnityEditor.Editor.CreateCachedEditor(asset, null, ref _preview);
                if (_preview && _preview.HasPreviewGUI()) _preview.OnInteractivePreviewGUI(rect, GUIStyle.none);
                else GUI.Label(rect, "No preview available", EditorStyles.centeredGreyMiniLabel);
            }
        }

        private static void Inspect(Object asset)
        {
            Selection.activeObject = asset;
            EditorGUIUtility.PingObject(asset);
        }

        private void Run(Func<string> operation)
        {
            try
            {
                _error = null;
                string guid = operation();
                if (guid != _selectedGuid && guid != null)
                {
                    _files.Clear();
                    _folders = Array.Empty<string>();
                    _filter = Filter.All;
                    _search = "";
                }
                _selectedGuid = guid;
                Refresh();
                if (_selected != null && guid == _selected.Guid)
                {
                    int columns = Mathf.Max(1, Mathf.FloorToInt((position.width - DetailsWidth - 18) / CardWidth));
                    _scroll.y = _visible.IndexOf(_selected) / columns * CardHeight;
                }
            }
            catch (Exception ex) { _error = ex.Message; }
            GUIUtility.ExitGUI();
        }

        // ════════════════════════════════════════════════════════════
        //  Project drop — narrow the view, never relocate files
        // ════════════════════════════════════════════════════════════

        private void HandleDrop()
        {
            var evt = Event.current;
            if (evt.type != EventType.DragUpdated && evt.type != EventType.DragPerform) return;
            Object[] items = DragAndDrop.objectReferences;
            bool accepted = items.Length > 0 && items.All(item =>
            {
                string path = AssetDatabase.GetAssetPath(item);
                return path == "Assets" || path.StartsWith("Assets/", StringComparison.Ordinal) &&
                    (AssetDatabase.IsValidFolder(path) || _catalog.Any(entry => entry.Path == path));
            });
            DragAndDrop.visualMode = accepted ? DragAndDropVisualMode.Link : DragAndDropVisualMode.Rejected;
            if (accepted && evt.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                SetScope(items);
            }
            evt.Use();
        }

        private void SetScope(Object[] items)
        {
            string[] paths = items.Select(AssetDatabase.GetAssetPath).Distinct().ToArray();
            _folders = paths.Where(AssetDatabase.IsValidFolder).ToArray();
            _files.Clear();
            foreach (string path in paths.Except(_folders)) _files.Add(AssetDatabase.AssetPathToGUID(path));
            _filter = Filter.All;
            _search = "";
            _scroll = Vector2.zero;
            FilterResults();
            Repaint();
        }
    }
}
