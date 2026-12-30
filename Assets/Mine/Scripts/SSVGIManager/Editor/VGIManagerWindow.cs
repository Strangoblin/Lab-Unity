using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEditor;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Object = UnityEngine.Object;

namespace Mine.SSVGI.Editor
{
    /// <summary>Inspect every baked source mesh and stage per-scene layouts without opening the target scene.</summary>
    internal sealed class VGIManagerWindow : EditorWindow
    {
        [SerializeField] private SceneAsset _target;
        [SerializeField] private List<Mesh> _sources = new();
        private readonly Dictionary<Mesh, VGIPointLayout> _resolved = new();
        private readonly HashSet<VGIPointLayout> _standalone = new();
        private VGIPointLayout[] _layouts;
        private SSVGIManager[] _managers;
        private Vector2 _scroll;
        private Vector2 _queueScroll;
        private string _search = "";
        private string _message;
        private MessageType _type;
        private string TargetPath => AssetDatabase.GetAssetPath(_target);

        [MenuItem("Tools/Manager/VGI Manager")]
        private static void Open()
        {
            GetWindow<VGIManagerWindow>("VGI Manager").minSize = new Vector2(560, 460);
        }

        private void OnEnable()
        {
            if (!_target) _target = ActiveSceneAsset();
            Undo.undoRedoPerformed += Refresh;
            Refresh();
        }

        private void OnDisable() => Undo.undoRedoPerformed -= Refresh;
        private void OnProjectChange() => Refresh();
        private void OnHierarchyChange() => RefreshManagers();

        private static SceneAsset ActiveSceneAsset() =>
            AssetDatabase.LoadAssetAtPath<SceneAsset>(SceneManager.GetActiveScene().path);

        private void RefreshManagers()
        {
            _managers = _target ? VGILayoutLibrary.Managers(SceneManager.GetSceneByPath(TargetPath)) : Array.Empty<SSVGIManager>();
            Repaint();
        }

        private void Refresh()
        {
            _layouts = VGILayoutLibrary.Scan().OrderBy(layout => AssetDatabase.GetAssetPath(layout))
                .ThenBy(layout => VGILayoutLibrary.Source(layout)?.name).ToArray();
            _standalone.Clear();
            foreach (var layout in _layouts)
                if (VGILayoutLibrary.Standalone(layout)) _standalone.Add(layout);
            RefreshManagers();
            ResolveQueue();
        }

        private void ResolveQueue()
        {
            _sources.RemoveAll(mesh => !mesh);
            _resolved.Clear();
            if (!_target) return;
            foreach (var source in _sources)
            {
                try { _resolved[source] = StaticReceiverBake.FindExisting(source, TargetPath, out _); }
                catch (InvalidOperationException error) { Message(error.Message, MessageType.Warning); }
            }
        }

        private void OnGUI()
        {
            bool editing = !EditorApplication.isPlayingOrWillChangePlaymode;
            if (editing) HandleDrop();
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label($"Project layouts   {_layouts.Length}", EditorStyles.boldLabel);
                _search = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField);
                if (GUILayout.Button("Refresh", EditorStyles.toolbarButton)) Refresh();
                if (GUILayout.Button("Point Baker…", EditorStyles.toolbarButton)) SurfaceBakeWindow.ShowWindow();
            }

            using (new EditorGUI.DisabledScope(!editing))
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                DrawTarget();
                GUILayout.Box("Drop meshes, models, prefabs or a scene here to preview", GUILayout.ExpandWidth(true), GUILayout.Height(26));
                if (_target && _managers.Length != 1)
                {
                    string hint = !SceneManager.GetSceneByPath(TargetPath).isLoaded
                        ? "Open the target scene to bind or unbind receivers."
                        : _managers.Length == 0 ? "Add an SSVGIManager to the target scene to bind receivers."
                        : "Multiple managers found. Update receivers in each Inspector.";
                    EditorGUILayout.LabelField(hint, EditorStyles.miniLabel);
                }
                if (_sources.Count > 0) DrawQueue();
            }
            if (!string.IsNullOrEmpty(_message)) EditorGUILayout.HelpBox(_message, _type);

            using var scroll = new EditorGUILayout.ScrollViewScope(_scroll);
            _scroll = scroll.scrollPosition;
            string group = null;
            foreach (var layout in _layouts)
            {
                if (!layout) continue;
                string path = AssetDatabase.GetAssetPath(layout);
                var source = VGILayoutLibrary.Source(layout);
                string name = source ? source.name : layout.name + " (missing mesh)";
                if ((name + " " + path + " " + AssetDatabase.GetAssetPath(source)).IndexOf(_search, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                string section = _standalone.Contains(layout) ? Path.GetDirectoryName(path) : path;
                if (section != group)
                {
                    group = section;
                    EditorGUILayout.Space(4);
                    EditorGUILayout.LabelField(group, EditorStyles.wordWrappedMiniLabel);
                }
                DrawLayout(layout, name, editing);
            }
            if (group == null) EditorGUILayout.HelpBox("No matching layouts. Drop a model or scene above.", MessageType.Info);
        }

        private void DrawTarget()
        {
            using var row = new EditorGUILayout.HorizontalScope();
            GUILayout.Label("Target", GUILayout.Width(44));
            var scene = (SceneAsset)EditorGUILayout.ObjectField(_target, typeof(SceneAsset), false);
            if (GUILayout.Button("Active", GUILayout.Width(58))) scene = ActiveSceneAsset();
            if (scene != _target)
            {
                _target = scene;
                _sources.Clear();
                _message = null;
                RefreshManagers();
                ResolveQueue();
            }
            using (new EditorGUI.DisabledScope(!_target))
                if (GUILayout.Button("Scan Scene", GUILayout.Width(94))) Run(() => Stage(new Object[] { _target }));
            using (new EditorGUI.DisabledScope(_managers.Length != 1))
                if (GUILayout.Button(new GUIContent("Update Receivers", "Bind all eligible objects in the loaded target. Requires one SSVGIManager."), GUILayout.Width(135)))
                    Run(() => Message(StaticReceiverBake.Apply(_managers[0])));
        }

        private void DrawQueue()
        {
            int missing = _resolved.Count(pair => !pair.Value);
            var removable = _resolved.Values.Where(layout => layout && _standalone.Contains(layout)).Distinct().ToArray();
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"{_sources.Count} meshes   ·   {missing} missing", EditorStyles.boldLabel);
                using (new EditorGUI.DisabledScope(!_target || missing == 0))
                    if (GUILayout.Button("Bake Missing", GUILayout.Width(108))) Run(BakeMissing);
                using (new EditorGUI.DisabledScope(removable.Length == 0))
                    if (GUILayout.Button($"Trash ({removable.Length})…", GUILayout.Width(90))) Run(() => Trash(removable));
                if (GUILayout.Button("Clear", GUILayout.Width(56))) Run(() => { _sources.Clear(); _message = null; });
            }
            using var scroll = new EditorGUILayout.ScrollViewScope(_queueScroll, GUILayout.Height(Mathf.Min(110, _sources.Count * 22 + 4)));
            _queueScroll = scroll.scrollPosition;
            foreach (var mesh in _sources)
            {
                using var row = new EditorGUILayout.HorizontalScope();
                if (GUILayout.Button(new GUIContent(mesh.name, AssetDatabase.GetAssetPath(mesh)), EditorStyles.linkLabel, GUILayout.ExpandWidth(true)))
                    EditorGUIUtility.PingObject(mesh);
                bool valid = _resolved.TryGetValue(mesh, out var existing);
                string state = !_target ? "Select target" : !valid ? "Blocked" : !existing ? "Missing" :
                    _standalone.Contains(existing) ? "Baked" : "Bundled";
                if (existing)
                {
                    if (GUILayout.Button(state, EditorStyles.linkLabel, GUILayout.Width(96))) EditorGUIUtility.PingObject(existing);
                }
                else GUILayout.Label(state, GUILayout.Width(96));
                if (GUILayout.Button("×", GUILayout.Width(24))) Run(() => _sources.Remove(mesh));
            }
        }

        private void DrawLayout(VGIPointLayout layout, string name, bool editing)
        {
            bool standalone = _standalone.Contains(layout);
            using var row = new EditorGUILayout.HorizontalScope(EditorStyles.helpBox);
            var source = VGILayoutLibrary.Source(layout);
            if (GUILayout.Button(new GUIContent(name, AssetDatabase.GetAssetPath(source)), EditorStyles.boldLabel))
                EditorGUIUtility.PingObject(source ? (Object)source : layout);
            GUILayout.Label($"{layout.positions?.Length ?? 0:N0} pts    {Math.Max(1, layout.LodLevels)} LOD", GUILayout.Width(145));
            if (GUILayout.Button(new GUIContent(standalone ? "Asset" : "Bundle", AssetDatabase.GetAssetPath(layout)), GUILayout.Width(62)))
                EditorGUIUtility.PingObject(layout);

            using var disabled = new EditorGUI.DisabledScope(!editing);
            var bound = _managers.Where(manager => manager && VGILayoutLibrary.Uses(manager, layout)).ToArray();
            if (bound.Length > 0 && GUILayout.Button("Unbind…", GUILayout.Width(72)))
                Run(() => Unbind(layout, bound));
            if (!standalone) return;
            using (new EditorGUI.DisabledScope(!layout.sourceMesh))
                if (GUILayout.Button("Edit…", GUILayout.Width(52))) SurfaceBakeWindow.OpenLayout(layout);
            if (GUILayout.Button("Trash…", GUILayout.Width(60))) Run(() => Trash(new[] { layout }));
        }

        // ════════════════════════════════════════════════════════════
        //  Staging — a scene sets the destination, models accumulate in the queue
        // ════════════════════════════════════════════════════════════

        private void HandleDrop()
        {
            var current = Event.current;
            if (current.type != EventType.DragUpdated && current.type != EventType.DragPerform) return;
            var items = DragAndDrop.objectReferences;
            bool accepted = items.Length > 0 && items.All(item => item is Mesh or GameObject or SceneAsset)
                && items.Count(item => item is SceneAsset) <= 1;
            DragAndDrop.visualMode = accepted ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
            bool perform = accepted && current.type == EventType.DragPerform;
            if (perform) DragAndDrop.AcceptDrag();
            current.Use();
            if (perform) Run(() => Stage(items));
        }

        private void Stage(Object[] items)
        {
            var scene = items.OfType<SceneAsset>().SingleOrDefault();
            var candidates = items.SelectMany(VGILayoutLibrary.ModelMeshes).ToList();
            if (scene)
            {
                candidates.AddRange(VGILayoutLibrary.SceneMeshes(AssetDatabase.GetAssetPath(scene)));
                _target = scene;
                _sources.Clear();
            }
            var meshes = candidates.Distinct().ToArray();
            int skipped = 0;
            foreach (var mesh in meshes)
            {
                if (!mesh || !EditorUtility.IsPersistent(mesh) || !SurfaceBakePipeline.CanBake(mesh) ||
                    _standalone.Any(layout => layout.mesh == mesh))
                {
                    skipped++;
                    continue;
                }
                if (!_sources.Contains(mesh)) _sources.Add(mesh);
            }

            if (meshes.Length == 0) Message("No eligible MeshFilters found.", MessageType.Warning);
            else if (skipped > 0) Message($"Skipped {skipped} unsupported or temporary meshes.", MessageType.Warning);
            else Message(_target ? "Bake Missing creates layouts only. Update Receivers binds all eligible objects." :
                "Choose a saved target scene before baking.");
        }

        private void BakeMissing()
        {
            int created = 0;
            int processed = 0;
            try
            {
                foreach (var mesh in _sources)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("VGI Manager", mesh.name, (float)processed / _sources.Count)) break;
                    if (_resolved.TryGetValue(mesh, out var existing) && !existing)
                        StaticReceiverBake.Resolve(mesh, TargetPath, ref created);
                    processed++;
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
            Message($"Created {created} layouts for {_target.name}. Checked {processed}/{_sources.Count} meshes.");
        }

        private void Unbind(VGIPointLayout layout, SSVGIManager[] managers)
        {
            if (!EditorUtility.DisplayDialog("Unbind VGI receivers?",
                $"Remove all bindings for {layout.name} in {_target.name}?\n" +
                string.Join("\n", managers.Select(manager => manager.name)) +
                "\nThe asset is kept. Update Receivers can bind it again.", "Unbind", "Cancel")) return;
            foreach (var manager in managers) VGILayoutLibrary.Unbind(manager, layout);
            Message("Unbound receivers. Save the scene before removing the layout.");
        }

        private void Trash(VGIPointLayout[] layouts)
        {
            int count = VGILayoutLibrary.Trash(layouts);
            if (count > 0) Message($"Moved {count} layouts to Trash.");
        }

        private void Run(Action action)
        {
            try { action(); }
            catch (Exception ex) { Message(ex.Message, MessageType.Error); }
            Refresh();
            GUIUtility.ExitGUI();
        }

        private void Message(string text, MessageType type = MessageType.Info)
        {
            _message = text;
            _type = type;
        }
    }
}
