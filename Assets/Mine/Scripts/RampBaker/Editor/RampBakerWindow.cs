// ════════════════════════════════════════════════════════════
//  RampBakerWindow — 色带烘焙窗口。
//  生产工具标准结构：固定资产路径 + Bake / Load / Save + 资产所有权；
//  源数据在 ColorRampAsset 上编辑，烘焙逻辑在服务层 RampBaker。
// ════════════════════════════════════════════════════════════

#if UNITY_EDITOR
using System.IO;
using Mine.RampBaker;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Color Ramp 烘焙窗口 —— 把 ColorRampAsset 烘成 width×1 的纹理资产。
/// </summary>
public sealed class RampBakerWindow : EditorWindow
{
    // ── 资产所有权 ──────────────────────────────────────────
    private UnityEngine.Object _asset;

    private bool _ownsAsset;

    // ── 源数据 ──────────────────────────────────────────────
    [SerializeField] private ColorRampAsset _source;

    private SerializedObject _sourceEditor;

    // ── 固定资产路径（Save = Load）──────────────────────────
    [SerializeField] private string _assetPath = "Assets/Textures/ColorRamp.asset";

    private Vector2 _scrollPos;

    private string AssetPath
    {
        get => _assetPath;
        set => _assetPath = value;
    }

    private string BakeLabel => "Bake";

    // ════════════════════════════════════════════════════════
    //  菜单入口
    // ════════════════════════════════════════════════════════

    [MenuItem("Tools/Baker/Color Ramp Baker...")]
    public static void ShowWindow()
    {
        var window = GetWindow<RampBakerWindow>(false, "Color Ramp Baker", true);
        window.minSize = new Vector2(380f, 560f);
        window.Show();
    }

    // ════════════════════════════════════════════════════════
    //  GUI — 标题 → 源 / 设置 → 路径行 → 行动行 → 预览
    // ════════════════════════════════════════════════════════

    private void OnGUI()
    {
        HandleAssetDrop();

        _scrollPos = EditorGUILayout.BeginScrollView(_scrollPos);

        EditorGUILayout.LabelField("Color Ramp Baker", EditorStyles.boldLabel);
        EditorGUILayout.Space(4f);

        DrawSourceRow();
        DrawSourceSettings();

        EditorGUILayout.Space(4f);
        DrawAssetPathRow();

        EditorGUILayout.Space(4f);
        DrawActionRow();

        EditorGUILayout.Space(8f);
        DrawPreview();

        EditorGUILayout.EndScrollView();
    }

    // ── 源数据与设置 ────────────────────────────────────────

    private void DrawSourceRow()
    {
        EditorGUILayout.BeginHorizontal();

        ColorRampAsset source = (ColorRampAsset)EditorGUILayout.ObjectField(
            "Source", _source, typeof(ColorRampAsset), false);
        if (source != _source)
        {
            _source = source;
            _sourceEditor = null;
        }

        if (GUILayout.Button("New", GUILayout.Width(48f)))
        {
            CreateSourceAsset();
        }

        EditorGUILayout.EndHorizontal();
    }

    private void DrawSourceSettings()
    {
        if (_source == null)
        {
            EditorGUILayout.HelpBox(
                "Assign or create a ColorRampAsset, or drag one into this window.",
                MessageType.Info);
            return;
        }

        if (_sourceEditor == null || _sourceEditor.targetObject != _source)
        {
            _sourceEditor = new SerializedObject(_source);
        }

        _sourceEditor.Update();

        EditorGUILayout.Space(4f);
        EditorGUILayout.LabelField("Ramp", EditorStyles.boldLabel);

        EditorGUILayout.PropertyField(_sourceEditor.FindProperty("_stops"), true);
        EditorGUILayout.PropertyField(_sourceEditor.FindProperty("_interpolation"));
        EditorGUILayout.PropertyField(_sourceEditor.FindProperty("_colorMode"));
        EditorGUILayout.PropertyField(_sourceEditor.FindProperty("_resolution"));

        using (new EditorGUI.IndentLevelScope())
        {
            EditorGUILayout.PropertyField(_sourceEditor.FindProperty("_arcDirection"));
            EditorGUILayout.PropertyField(_sourceEditor.FindProperty("_arcTurns"));
        }

        _sourceEditor.ApplyModifiedProperties();
    }

    private void CreateSourceAsset()
    {
        string path = EditorUtility.SaveFilePanelInProject(
            "Create Color Ramp", "ColorRamp", "asset", "Choose asset path", "Assets");
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        var ramp = ScriptableObject.CreateInstance<ColorRampAsset>();
        AssetDatabase.CreateAsset(ramp, path);
        AssetDatabase.SaveAssets();

        _source = ramp;
        _sourceEditor = null;
        EditorGUIUtility.PingObject(ramp);
    }

    // ── 预览 ────────────────────────────────────────────────

    private void DrawPreview()
    {
        Texture2D baked = Asset as Texture2D;
        if (baked == null)
        {
            EditorGUILayout.HelpBox("Bake or load a ramp texture to preview.", MessageType.Info);
            return;
        }

        Rect rect = GUILayoutUtility.GetRect(10f, 48f, GUILayout.ExpandWidth(true));
        if (Event.current.type == EventType.Repaint)
        {
            GUI.DrawTexture(rect, baked, ScaleMode.StretchToFill, true);
            DrawStopTicks(rect);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 1f), new Color(0f, 0f, 0f, 0.5f));
            EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 1f, rect.width, 1f), new Color(0f, 0f, 0f, 0.5f));
        }

        EditorGUILayout.LabelField($"{baked.width}×{baked.height}", EditorStyles.miniLabel);
    }

    private void DrawStopTicks(Rect rect)
    {
        if (_source == null || _source.Stops == null)
        {
            return;
        }

        foreach (RampStop stop in _source.Stops)
        {
            float x = rect.x + rect.width * Mathf.Clamp01(stop.position);
            EditorGUI.DrawRect(new Rect(x - 0.5f, rect.y, 1f, rect.height), new Color(1f, 1f, 1f, 0.75f));
        }
    }

    // ════════════════════════════════════════════════════════
    //  烘焙 — 委托服务层，产物所有权交给窗口
    // ════════════════════════════════════════════════════════

    private UnityEngine.Object BakeCore()
    {
        return RampBaker.Bake(_source);
    }

    // ════════════════════════════════════════════════════════
    //  工具可调整
    // ════════════════════════════════════════════════════════

    private bool CanBake => _source != null;

    private bool ShowBakeProgress => false;

    private bool HasSaveableAsset => _asset != null;

    private void OnAssetChanged() { }

    private UnityEngine.Object Asset => _asset;

    // ════════════════════════════════════════════════════════
    //  生命周期 — 窗口关闭时释放自产资产
    // ════════════════════════════════════════════════════════

    private void OnDisable()
    {
        _sourceEditor = null;
        ReleaseAsset();
    }

    // ════════════════════════════════════════════════════════
    //  共享 UI — 路径行与行动行
    // ════════════════════════════════════════════════════════

    private void DrawAssetPathRow(string label = "Asset Path")
    {
        EditorGUILayout.BeginHorizontal();
        AssetPath = EditorGUILayout.TextField(label, AssetPath);
        if (GUILayout.Button("Browse", GUILayout.Width(64f)))
        {
            string directory = Path.GetDirectoryName(AssetPath);
            if (string.IsNullOrEmpty(directory)) directory = "Assets";

            string chosen = EditorUtility.SaveFilePanelInProject(
                titleContent.text, Path.GetFileName(AssetPath), "asset", "Choose asset path", directory);
            if (!string.IsNullOrEmpty(chosen))
            {
                AssetPath = chosen;
            }
        }
        EditorGUILayout.EndHorizontal();
    }

    private void DrawActionRow()
    {
        EditorGUILayout.BeginHorizontal();

        using (new EditorGUI.DisabledScope(!CanBake))
        {
            if (GUILayout.Button(BakeLabel, GUILayout.Height(30f)))
            {
                Bake();
            }
        }

        if (GUILayout.Button("Load", GUILayout.Height(30f)))
        {
            LoadFromAsset();
        }

        using (new EditorGUI.DisabledScope(!HasSaveableAsset))
        {
            if (GUILayout.Button("Save", GUILayout.Height(30f)))
            {
                SaveToAsset();
            }
        }

        EditorGUILayout.EndHorizontal();
    }

    // ── 拖拽 — ColorRampAsset 设为源，Texture2D 作为回看 ─────

    private void HandleAssetDrop()
    {
        if (!AssetPathDropTarget.TryConsumeWindowDrop(this, IsSupportedDrop, out UnityEngine.Object dropped))
        {
            return;
        }

        if (dropped is ColorRampAsset source)
        {
            _source = source;
            _sourceEditor = null;
            Repaint();
            return;
        }

        if (dropped is Texture2D)
        {
            AssetPath = AssetDatabase.GetAssetPath(dropped);
            LoadFromAsset();
        }
    }

    private static bool IsSupportedDrop(UnityEngine.Object candidate)
    {
        return candidate is ColorRampAsset || candidate is Texture2D;
    }

    // ════════════════════════════════════════════════════════
    //  行动实现 — 烘焙 / 回看 / 落盘
    // ════════════════════════════════════════════════════════

    private void Bake()
    {
        UnityEngine.Object baked = null;
        if (ShowBakeProgress)
        {
            EditorUtility.DisplayProgressBar(titleContent.text, "Baking...", 0.5f);
        }

        try
        {
            baked = BakeCore();
        }
        catch (System.Exception exception)
        {
            Debug.LogException(exception);
        }
        finally
        {
            if (ShowBakeProgress)
            {
                EditorUtility.ClearProgressBar();
            }
        }

        if (baked != null)
        {
            SetAsset(baked, true);
        }
    }

    private void LoadFromAsset()
    {
        if (!AssetFiles.IsValidAssetPath(AssetPath))
        {
            Debug.LogWarning($"{titleContent.text}: \"{AssetPath}\" is not a valid asset path.");
            return;
        }

        UnityEngine.Object loaded = AssetFiles.Load(AssetPath);
        if (loaded == null)
        {
            Debug.LogWarning($"{titleContent.text}: no asset at \"{AssetPath}\".");
            return;
        }

        SetAsset(loaded, false);
    }

    private void SaveToAsset()
    {
        UnityEngine.Object saved = AssetFiles.Save(_asset, AssetPath);
        if (saved == null)
        {
            return;
        }

        SetAsset(saved, false);
        EditorGUIUtility.PingObject(saved);
        Debug.Log($"{titleContent.text}: saved to {AssetPath}");
    }

    // ════════════════════════════════════════════════════════
    //  所有权 — 自产资产由窗口接管，落盘 / 载入的资产不销毁
    // ════════════════════════════════════════════════════════

    private void SetAsset(UnityEngine.Object asset, bool owned)
    {
        ReleaseAsset();
        _asset = asset;
        _ownsAsset = owned;
        OnAssetChanged();
        Repaint();
    }

    private void ReleaseAsset()
    {
        if (_ownsAsset && _asset != null)
        {
            DestroyImmediate(_asset);
        }

        _asset = null;
        _ownsAsset = false;
    }

    private static class AssetFiles
    {
        // ════════════════════════════════════════════════════════
        //  路径校验 — Assets/ 下的 .asset，且不含 . / .. 段
        // ════════════════════════════════════════════════════════

        public static bool IsValidAssetPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            string normalized = Normalize(path);
            if (!normalized.StartsWith("Assets/", System.StringComparison.Ordinal))
            {
                return false;
            }

            if (!normalized.EndsWith(".asset", System.StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            foreach (string segment in normalized.Split('/'))
            {
                if (segment == "." || segment == "..")
                {
                    return false;
                }
            }

            return true;
        }

        // ════════════════════════════════════════════════════════
        //  回看 / 落盘
        // ════════════════════════════════════════════════════════

        public static UnityEngine.Object Load(string path)
        {
            return IsValidAssetPath(path) ? AssetDatabase.LoadMainAssetAtPath(Normalize(path)) : null;
        }

        public static UnityEngine.Object Save(UnityEngine.Object source, string path)
        {
            if (source == null || !IsValidAssetPath(path))
            {
                Debug.LogError($"ProductionTools: invalid save request (source={source}, path=\"{path}\").");
                return null;
            }

            string normalized = Normalize(path);
            UnityEngine.Object existing = AssetDatabase.LoadMainAssetAtPath(normalized);

            if (existing == source)
            {
                EditorUtility.SetDirty(existing);
                AssetDatabase.SaveAssetIfDirty(existing);
                return existing;
            }

            if (existing != null && !existing.GetType().IsInstanceOfType(source))
            {
                Debug.LogError($"ProductionTools: \"{normalized}\" already holds a {existing.GetType().Name}, "
                    + $"cannot save a {source.GetType().Name} there.");
                return null;
            }

            if (existing != null && !EditorUtility.DisplayDialog(
                    "Overwrite Asset",
                    $"The file already exists. Overwrite it?\n{normalized}",
                    "Overwrite",
                    "Cancel"))
            {
                return null;
            }

            EnsureFolders(Path.GetDirectoryName(normalized));

            if (existing != null)
            {
                EditorUtility.CopySerialized(source, existing);
                existing.name = Path.GetFileNameWithoutExtension(normalized);
                EditorUtility.SetDirty(existing);
                AssetDatabase.SaveAssetIfDirty(existing);
                return existing;
            }

            UnityEngine.Object copy = UnityEngine.Object.Instantiate(source);
            copy.name = Path.GetFileNameWithoutExtension(normalized);
            AssetDatabase.CreateAsset(copy, normalized);
            AssetDatabase.SaveAssetIfDirty(copy);
            return copy;
        }

        // ════════════════════════════════════════════════════════
        //  目录 — 逐级补齐 Assets 下缺失目录
        // ════════════════════════════════════════════════════════

        public static void EnsureFolders(string directory)
        {
            if (string.IsNullOrEmpty(directory) || AssetDatabase.IsValidFolder(directory))
            {
                return;
            }

            string parent = Normalize(Path.GetDirectoryName(directory));
            if (string.IsNullOrEmpty(parent) || parent == directory
                || !parent.StartsWith("Assets", System.StringComparison.Ordinal))
            {
                return;
            }

            EnsureFolders(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(directory));
        }

        private static string Normalize(string path)
        {
            return string.IsNullOrEmpty(path) ? string.Empty : path.Replace('\\', '/');
        }
    }
}
#endif
