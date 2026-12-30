using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Mine.SSVGI.Editor
{
    /// <summary>Build, inspect and save an object-space GI layout without modifying the source mesh.</summary>
    public sealed class SurfaceBakeWindow : EditorWindow
    {
        const string Title = "SSVGI Point Baker";
        [SerializeField] Mesh _source;
        [SerializeField] SurfaceBakePipeline.Settings _settings = new();
        [SerializeField] SurfaceLODBake.Settings _lod = new();
        [SerializeField] string _outputPath = "Assets/Mine/Generated/SSVGI/PointLayout.asset";
        [SerializeField] bool _refreshManagers = true;
        VGIPointLayout _asset;
        Vector2 _scroll;
        string _status;
        MessageType _messageType;

        [MenuItem("Tools/Baker/SSVGI Point Baker...")]
        public static void ShowWindow()
        {
            var window = GetWindow<SurfaceBakeWindow>(false, Title, true);
            window.minSize = new Vector2(430f, 570f);
            if (!window._source) window.UseSelection();
            window.Show();
        }

        internal static void OpenLayout(VGIPointLayout layout)
        {
            ShowWindow();
            GetWindow<SurfaceBakeWindow>().LoadLayout(layout);
        }

        void OnEnable()
        {
            titleContent = new GUIContent(Title);
            _settings ??= new SurfaceBakePipeline.Settings();
            _settings.fields ??= new SurfacePointBaker.FieldSettings();
            _lod ??= new SurfaceLODBake.Settings();
        }

        void OnDisable() => SetAsset(null);

        void SetAsset(VGIPointLayout next)
        {
            if (_asset != next) SurfaceBakePipeline.ReleaseTemporary(_asset);
            _asset = next;
        }

        void UseSelection()
        {
            if (Selection.activeObject is Mesh mesh) SetSource(mesh);
            else if (Selection.activeGameObject && Selection.activeGameObject.TryGetComponent<MeshFilter>(out var filter))
                SetSource(filter.sharedMesh);
            else if (Selection.activeObject is VGIPointLayout layout) LoadLayout(layout);
        }

        void SetSource(Mesh source)
        {
            if (_source == source) return;
            SetAsset(null);
            _source = source;
            _status = null;
            if (_source) UseScenePath();
        }

        void UseScenePath()
        {
            try
            {
                _outputPath = StaticReceiverBake.LayoutPath(_source, SceneManager.GetActiveScene().path);
                _status = null;
            }
            catch (InvalidOperationException ex)
            {
                _outputPath = "Assets/Mine/Generated/SSVGI/PointLayout.asset";
                SetStatus(ex.Message + " Choose a standalone path to save separately.", MessageType.Warning);
            }
        }

        void OnGUI()
        {
            if (AssetPathDropTarget.TryConsumeWindowDrop(this, obj => obj is VGIPointLayout || obj is Mesh, out var dropped))
            {
                if (dropped is Mesh mesh) SetSource(mesh);
                else LoadLayout((VGIPointLayout)dropped);
            }

            using var scroll = new EditorGUILayout.ScrollViewScope(_scroll);
            _scroll = scroll.scrollPosition;
            EditorGUILayout.LabelField(Title, EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                SetSource((Mesh)EditorGUILayout.ObjectField("Source Mesh", _source, typeof(Mesh), false));
                if (GUILayout.Button("Use Selected", GUILayout.Width(98))) UseSelection();
            }
            if (_source && !EditorUtility.IsPersistent(_source))
                EditorGUILayout.HelpBox("Save the source mesh as an asset before baking.", MessageType.Warning);
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.Space();
            DrawBaseGeneration();
            EditorGUILayout.Space();
            DrawFieldProcessing();
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Distance LOD", EditorStyles.boldLabel);
            _lod.levels = Mathf.Max(2, EditorGUILayout.IntField("Levels", _lod.levels));
            _lod.spacingScale = Mathf.Max(1.05f, EditorGUILayout.FloatField("Spacing Scale", _lod.spacingScale));
            _lod.buildProgressive = EditorGUILayout.Toggle("Progressive Table", _lod.buildProgressive);
            if (EditorGUI.EndChangeCheck() && _asset && !EditorUtility.IsPersistent(_asset))
            {
                SetAsset(null);
                SetStatus("Settings changed. Bake to update the layout.");
            }

            EditorGUILayout.Space();
            DrawOutput();
            if (_asset)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Layout", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("GI Points", (_asset.positions?.Length ?? 0).ToString("N0"));
                EditorGUILayout.LabelField("LOD Counts", _asset.HasLod ? string.Join(" / ", _asset.levelCounts) : "LOD 0");
                EditorGUILayout.LabelField("Query Cells", _asset.cells.ToString("N0"));
                EditorGUILayout.LabelField("Progressive Table", _asset.progressiveTable?.Length > 0 ? "Yes" : "No");
            }
            if (!string.IsNullOrEmpty(_status)) EditorGUILayout.HelpBox(_status, _messageType);
        }

        void DrawBaseGeneration()
        {
            EditorGUILayout.LabelField("Base Generation", EditorStyles.boldLabel);
            _settings.sampling = (SurfaceBakePipeline.BaseSampling)EditorGUILayout.EnumPopup("Sampling", _settings.sampling);
            _settings.spacing = Mathf.Max(.01f, EditorGUILayout.FloatField("Spacing (m)", _settings.spacing));
            _settings.budget = Mathf.Max(0, EditorGUILayout.IntField("Budget (0 = spacing)", _settings.budget));
            if (_settings.sampling != SurfaceBakePipeline.BaseSampling.Chord && _settings.budget <= 0)
                EditorGUILayout.HelpBox("Use a positive budget and a single connected smooth patch.", MessageType.Warning);
        }

        void DrawFieldProcessing()
        {
            EditorGUILayout.LabelField("Field Processing", EditorStyles.boldLabel);
            _settings.processFields = EditorGUILayout.Toggle("Enable Fields", _settings.processFields);
            if (!_settings.processFields) return;
            var f = _settings.fields;
            using (new EditorGUI.IndentLevelScope())
            {
                f.geometry = EditorGUILayout.Toggle("Geometry Field", f.geometry);
                if (f.geometry) f.geometryWeight = Mathf.Max(0f, EditorGUILayout.FloatField("Geometry Weight", f.geometryWeight));
                f.visibility = EditorGUILayout.Toggle("Visibility Variation", f.visibility);
                if (f.visibility) f.visibilityWeight = Mathf.Max(0f, EditorGUILayout.FloatField("Visibility Weight", f.visibilityWeight));
                f.evaluation = EditorGUILayout.Toggle("Evaluation Field", f.evaluation);
                if (f.evaluation) f.evaluationWeight = Mathf.Max(0f, EditorGUILayout.FloatField("Evaluation Weight", f.evaluationWeight));
                f.passes = Mathf.Max(1, EditorGUILayout.IntField("Field Passes", f.passes));
                using (new EditorGUI.DisabledScope(!f.evaluation))
                {
                    f.evaluatorSamples = Mathf.Max(8, EditorGUILayout.IntField("Evaluator Samples", f.evaluatorSamples));
                    f.evaluatorRays = Mathf.Max(1, EditorGUILayout.IntField("Evaluator Rays", f.evaluatorRays));
                }
            }
        }

        void DrawOutput()
        {
            EditorGUILayout.LabelField("Output", EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                _outputPath = EditorGUILayout.TextField("Asset Path", _outputPath);
                if (GUILayout.Button("Browse", GUILayout.Width(64)))
                {
                    string folder = Path.GetDirectoryName(_outputPath)?.Replace('\\', '/');
                    string path = EditorUtility.SaveFilePanelInProject(Title, Path.GetFileName(_outputPath), "asset",
                        "Choose a layout path", AssetDatabase.IsValidFolder(folder) ? folder : "Assets");
                    if (!string.IsNullOrEmpty(path)) _outputPath = path;
                }
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                _refreshManagers = EditorGUILayout.Toggle("Refresh Managers", _refreshManagers);
                using (new EditorGUI.DisabledScope(!_source))
                    if (GUILayout.Button("Use Scene Path", GUILayout.Width(120))) UseScenePath();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!_source || !EditorUtility.IsPersistent(_source) ||
                    (_settings.sampling != SurfaceBakePipeline.BaseSampling.Chord && _settings.budget <= 0)))
                    if (GUILayout.Button("Bake", GUILayout.Height(30))) Bake();
                if (GUILayout.Button("Load", GUILayout.Height(30))) LoadFromAsset();
                using (new EditorGUI.DisabledScope(!_asset || !SurfaceBakePipeline.IsAssetPath(_outputPath)))
                    if (GUILayout.Button("Save", GUILayout.Height(30))) SaveToAsset();
            }
        }

        VGIPointLayout BakeCore() => SurfaceBakePipeline.BakeReceiver(_source, _source.name, _settings.Clone(), _lod);

        void Bake()
        {
            SetAsset(null);
            try
            {
                EditorUtility.DisplayProgressBar(Title, "Building surface points and LOD tables...", .5f);
                SetAsset(BakeCore());
                SetStatus("Baked in memory. Save to write the layout.");
            }
            catch (Exception ex) { SetStatus(ex.Message, MessageType.Error); }
            finally { EditorUtility.ClearProgressBar(); }
        }

        void LoadLayout(VGIPointLayout layout)
        {
            if (!layout || !layout.mesh || !layout.sourceMesh || !AssetDatabase.IsMainAsset(layout))
            {
                SetStatus("Choose a standalone GI layout asset.", MessageType.Warning);
                return;
            }
            SetAsset(layout);
            _outputPath = AssetDatabase.GetAssetPath(layout);
            _source = layout.sourceMesh;
            SetStatus("Loaded " + layout.name + ". Baking settings are unchanged.");
        }

        void LoadFromAsset()
        {
            LoadLayout(SurfaceBakePipeline.IsAssetPath(_outputPath)
                ? AssetDatabase.LoadMainAssetAtPath(_outputPath) as VGIPointLayout : null);
        }

        void SaveToAsset()
        {
            try
            {
                var existing = AssetDatabase.LoadMainAssetAtPath(_outputPath);
                if (existing && existing != _asset)
                {
                    if (existing is not VGIPointLayout layout || (layout.sourceMesh != _asset.sourceMesh))
                        throw new InvalidOperationException("Choose a different path. This asset belongs to another source.");
                    if (!EditorUtility.DisplayDialog(Title, "Update the layout and its query mesh in place?\n" +
                        _outputPath, "Update", "Cancel")) return;
                }
                _outputPath = SurfaceBakePipeline.Save(_asset, _outputPath, true);
                SetAsset(AssetDatabase.LoadAssetAtPath<VGIPointLayout>(_outputPath));
                if (!_asset) throw new InvalidOperationException("Could not reload the saved layout.");
                if (_refreshManagers && existing) SurfaceBakePipeline.RefreshSceneManagers(_asset);
                SetStatus(existing ? "Updated " + _outputPath :
                    "Saved " + _outputPath + "\nUse Update Receivers to bind layouts saved at the scene path.");
            }
            catch (Exception ex) { SetStatus(ex.Message, MessageType.Error); }
        }

        void SetStatus(string text, MessageType type = MessageType.Info)
        {
            _status = text;
            _messageType = type;
        }
    }
}
