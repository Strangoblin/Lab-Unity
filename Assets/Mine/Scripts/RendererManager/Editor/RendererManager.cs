using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using System;
using System.IO;
using System.Linq;

namespace Mine.Rendering
{
    /// <summary>Applies a render pipeline, camera renderer, and Lighting Settings to a scene.</summary>
    public sealed class RendererManager : EditorWindow
    {
        private const string Menu = "Tools/Manager/Renderer Profile...";
        private const string DefaultSettingsPath = "Assets/Mine/Scripts/RendererManager/RendererSettings.asset";
        private const string QualitySettingsPath = "ProjectSettings/QualitySettings.asset";

        [SerializeField] private SceneAsset _sceneAsset;
        [SerializeField] private ScriptableRendererData _renderer;
        [SerializeField] private UniversalRenderPipelineAsset _pipeline;
        [SerializeField] private LightingSettings _lighting;
        [SerializeField] private string _settingsPath = DefaultSettingsPath;

        private Vector2 _scrollPosition;
        private string _status;
        private MessageType _statusType;

        private bool HasSettings => _sceneAsset && _renderer && _pipeline && _lighting;

        [MenuItem(Menu)]
        internal static void ShowWindow()
        {
            var window = GetWindow<RendererManager>("Renderer Profile");
            if (!window._sceneAsset)
                window._sceneAsset = AssetDatabase.LoadAssetAtPath<SceneAsset>(SceneManager.GetActiveScene().path);
            window.minSize = new Vector2(420f, 210f);
        }

        internal static void Edit(RendererManagerSettings settings)
        {
            ShowWindow();
            var window = GetWindow<RendererManager>();
            window._settingsPath = AssetDatabase.GetAssetPath(settings);
            window.RunAction(window.LoadSettings);
        }

        private void OnGUI()
        {
            _scrollPosition = EditorGUILayout.BeginScrollView(_scrollPosition);
            EditorGUILayout.LabelField("Renderer Profile", EditorStyles.boldLabel);
            EditorGUILayout.Space(4f);

            using (new EditorGUILayout.VerticalScope("box"))
            {
                _sceneAsset = (SceneAsset)EditorGUILayout.ObjectField("Scene", _sceneAsset, typeof(SceneAsset), false);
                _renderer = (ScriptableRendererData)EditorGUILayout.ObjectField("Renderer", _renderer, typeof(ScriptableRendererData), false);
                _pipeline = (UniversalRenderPipelineAsset)EditorGUILayout.ObjectField("Pipeline", _pipeline, typeof(UniversalRenderPipelineAsset), false);
                _lighting = (LightingSettings)EditorGUILayout.ObjectField("Lighting", _lighting, typeof(LightingSettings), false);
            }

            EditorGUILayout.Space(8f);
            DrawPathRow();
            EditorGUILayout.Space(4f);
            DrawActionRow();

            if (!string.IsNullOrEmpty(_status))
            {
                EditorGUILayout.Space(8f);
                EditorGUILayout.HelpBox(_status, _statusType);
            }

            EditorGUILayout.EndScrollView();
        }

        private void DrawPathRow()
        {
            using var row = new EditorGUILayout.HorizontalScope();
            _settingsPath = EditorGUILayout.TextField("Path", _settingsPath);
            if (!GUILayout.Button("Browse", GUILayout.Width(64f)))
                return;

            if (!TryGetSettingsPath(out string path))
                path = DefaultSettingsPath;
            string directory = Path.GetDirectoryName(path);
            if (!AssetDatabase.IsValidFolder(directory))
                directory = "Assets";

            string chosen = EditorUtility.SaveFilePanelInProject(titleContent.text, Path.GetFileName(path),
                "asset", "Choose configuration path", directory);
            if (!string.IsNullOrEmpty(chosen))
                _settingsPath = chosen;
        }

        private void DrawActionRow()
        {
            using var row = new EditorGUILayout.HorizontalScope();
            bool canSet = HasSettings && !EditorApplication.isPlayingOrWillChangePlaymode;
            using (new EditorGUI.DisabledScope(!canSet))
            {
                if (GUILayout.Button("Set", GUILayout.Height(30f)))
                    RunAction(() => Apply(_sceneAsset, _renderer, _pipeline, _lighting));
            }

            if (GUILayout.Button("Load", GUILayout.Height(30f)))
                RunAction(LoadSettings);

            using (new EditorGUI.DisabledScope(!HasSettings))
            {
                if (GUILayout.Button("Save", GUILayout.Height(30f)))
                    RunAction(SaveSettings);
            }
        }

        private void RunAction(Func<string> action)
        {
            try
            {
                _status = action();
                _statusType = MessageType.Info;
            }
            catch (Exception error)
            {
                _status = error.Message;
                _statusType = MessageType.Error;
            }
        }

        private string LoadSettings()
        {
            string path = GetSettingsPath();
            if (AssetDatabase.LoadMainAssetAtPath(path) is not RendererManagerSettings settings)
                throw new InvalidOperationException($"未在此路径找到 Renderer Manager 配置：{path}");

            _sceneAsset = settings.Scene;
            _renderer = settings.Renderer;
            _pipeline = settings.Pipeline;
            _lighting = settings.Lighting;
            return $"已加载配置：{path}";
        }

        private string SaveSettings()
        {
            string path = GetSettingsPath();
            UnityEngine.Object existing = AssetDatabase.LoadMainAssetAtPath(path);
            var settings = existing as RendererManagerSettings;
            if (settings)
            {
                if (!AssetDatabase.IsOpenForEdit(settings))
                    throw new InvalidOperationException($"配置无法写入：{path}");
                if (!EditorUtility.DisplayDialog("Overwrite Asset", $"Overwrite the configuration at\n{path}?",
                        "Overwrite", "Cancel"))
                    return null;
            }
            else if (existing || File.Exists(path) || Directory.Exists(path))
            {
                throw new InvalidOperationException($"路径已被其他资产占用：{path}");
            }

            EditorGUIUtility.PingObject(SaveSettingsAsset(settings, path));
            return $"已保存配置：{path}";
        }

        private RendererManagerSettings SaveSettingsAsset(RendererManagerSettings settings, string path)
        {
            if (settings)
            {
                Undo.RecordObject(settings, "Save Renderer Manager Settings");
                settings.Set(_sceneAsset, _renderer, _pipeline, _lighting);
                EditorUtility.SetDirty(settings);
                AssetDatabase.SaveAssetIfDirty(settings);
                return settings;
            }

            EnsureSettingsFolder(Path.GetDirectoryName(path));
            settings = CreateInstance<RendererManagerSettings>();
            settings.Set(_sceneAsset, _renderer, _pipeline, _lighting);
            try
            {
                AssetDatabase.CreateAsset(settings, path);
                if (!EditorUtility.IsPersistent(settings))
                    throw new IOException($"无法创建配置：{path}");
                return settings;
            }
            finally
            {
                if (!EditorUtility.IsPersistent(settings))
                    DestroyImmediate(settings);
            }
        }

        private string GetSettingsPath()
        {
            if (!TryGetSettingsPath(out string path))
                throw new ArgumentException("Path 必须是 Assets/ 下的 .asset 文件路径。");
            return path;
        }

        private bool TryGetSettingsPath(out string path)
        {
            path = _settingsPath?.Trim().Replace('\\', '/') ?? string.Empty;
            char[] invalidCharacters = Path.GetInvalidFileNameChars();
            return path.StartsWith("Assets/", StringComparison.Ordinal)
                && path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)
                && path.Split('/').All(segment => segment.Length > 0 && segment != "." && segment != ".."
                    && segment.IndexOfAny(invalidCharacters) < 0)
                && !string.IsNullOrEmpty(Path.GetFileNameWithoutExtension(path));
        }

        private static void EnsureSettingsFolder(string directory)
        {
            if (AssetDatabase.IsValidFolder(directory))
                return;

            string parent = Path.GetDirectoryName(directory);
            EnsureSettingsFolder(parent);
            string guid = AssetDatabase.CreateFolder(parent, Path.GetFileName(directory));
            if (string.IsNullOrEmpty(guid) || !AssetDatabase.IsValidFolder(directory))
                throw new IOException($"无法创建配置目录：{directory}");
        }

        // ════════════════════════════════════════════════════════════
        //  场景应用 — 设置管线、相机 Renderer 和 Lighting Settings
        // ════════════════════════════════════════════════════════════

        public static string Apply(SceneAsset sceneAsset, ScriptableRendererData renderer,
            UniversalRenderPipelineAsset pipeline, LightingSettings lighting)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("请在 Edit Mode 应用场景设置。");

            string path = AssetDatabase.GetAssetPath(sceneAsset);
            if (string.IsNullOrEmpty(path) || !renderer || !pipeline || !lighting)
                throw new ArgumentException("请选择场景、渲染器、管线和光照资产。");

            Scene scene = SceneManager.GetSceneByPath(path);
            bool wasInHierarchy = scene.IsValid();
            bool wasLoaded = scene.isLoaded;
            Scene previousActiveScene = SceneManager.GetActiveScene();
            if (!wasLoaded)
                scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);

            bool keepOpen = wasLoaded;
            try
            {
                bool hadUnsavedChanges = wasLoaded && scene.isDirty;
                string status = ApplyToScene(scene, renderer, pipeline, lighting, out bool changed);
                if (changed && !hadUnsavedChanges && !EditorSceneManager.SaveScene(scene))
                {
                    keepOpen = true;
                    throw new InvalidOperationException($"场景 {scene.name} 已配置，但保存失败。已保留在 Hierarchy 中。");
                }

                if (hadUnsavedChanges && changed)
                    status += "\n场景已有未保存编辑，本次设置已应用，随场景一起保存。";
                Debug.Log($"Renderer Manager: {status}", sceneAsset);
                return status;
            }
            finally
            {
                if (!keepOpen)
                {
                    if (previousActiveScene.IsValid() && previousActiveScene.isLoaded)
                        SceneManager.SetActiveScene(previousActiveScene);
                    EditorSceneManager.CloseScene(scene, !wasInHierarchy);
                }

                SceneView.RepaintAll();
                EditorApplication.QueuePlayerLoopUpdate();
            }
        }

        internal static string ApplyActive(RendererManagerSettings settings)
        {
            var scene = SceneManager.GetActiveScene();
            if (EditorApplication.isPlayingOrWillChangePlaymode || !scene.IsValid() || !scene.isLoaded ||
                EditorSceneManager.IsPreviewScene(scene) || PrefabStageUtility.GetCurrentPrefabStage() != null)
                throw new InvalidOperationException("请在 Edit Mode 打开普通场景。");
            if (!settings || !settings.Renderer || !settings.Pipeline || !settings.Lighting)
                throw new ArgumentException("配置缺少 Renderer、Pipeline 或 Lighting。");

            string status = ApplyToScene(scene, settings.Renderer, settings.Pipeline, settings.Lighting, out bool changed);
            SceneView.RepaintAll();
            EditorApplication.QueuePlayerLoopUpdate();
            return changed ? status + "\n已应用到当前场景，尚未保存。" : status;
        }

        private static string ApplyToScene(Scene scene, ScriptableRendererData renderer,
            UniversalRenderPipelineAsset pipeline, LightingSettings lighting, out bool changed)
        {
            Camera camera = FindTargetCamera(scene);
            int rendererIndex = EnsureRenderer(pipeline, renderer);
            string quality = ApplyQuality(pipeline);
            changed = ApplyCameraRenderer(camera, rendererIndex);
            if (Lightmapping.GetLightingSettingsForScene(scene) != lighting)
            {
                Lightmapping.SetLightingSettingsForScene(scene, lighting);
                changed = true;
            }
            if (changed) EditorSceneManager.MarkSceneDirty(scene);
            string cameraName = camera ? camera.name : "无 Base Camera";
            return $"{scene.name} · {cameraName}\n{quality} / {pipeline.name} / {renderer.name} / {lighting.name}";
        }

        internal static Camera FindTargetCamera(Scene scene)
        {
            var cameras = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<Camera>(true))
                .Where(camera => !camera.TryGetComponent<UniversalAdditionalCameraData>(out var data)
                    || data.renderType == CameraRenderType.Base)
                .ToArray();
            if (cameras.Length <= 1)
                return cameras.FirstOrDefault();

            var mainCameras = cameras.Where(camera => camera.CompareTag("MainCamera")).ToArray();
            if (mainCameras.Length != 1)
                throw new InvalidOperationException($"场景 {scene.name} 有多台 Base Camera，请将目标相机标记为唯一的 MainCamera。");
            return mainCameras[0];
        }

        private static int EnsureRenderer(UniversalRenderPipelineAsset pipeline, ScriptableRendererData renderer)
        {
            var data = pipeline.rendererDataList;
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] == renderer)
                    return i;
            }

            if (!AssetDatabase.IsOpenForEdit(pipeline))
                throw new InvalidOperationException($"管线 {pipeline.name} 无法写入，无法添加渲染器 {renderer.name}。");

            using var settings = new SerializedObject(pipeline);
            var list = settings.FindProperty("m_RendererDataList");
            int index = list.arraySize;
            list.InsertArrayElementAtIndex(index);
            list.GetArrayElementAtIndex(index).objectReferenceValue = renderer;
            settings.ApplyModifiedProperties();
            AssetDatabase.SaveAssetIfDirty(pipeline);
            return index;
        }

        private static string ApplyQuality(UniversalRenderPipelineAsset pipeline)
        {
            int currentIndex = QualitySettings.GetQualityLevel();
            string[] names = QualitySettings.names;
            if (GraphicsSettings.currentRenderPipeline == pipeline)
                return names[currentIndex];

            for (int i = 0; i < names.Length; i++)
            {
                if (QualitySettings.GetRenderPipelineAssetAt(i) != pipeline)
                    continue;

                QualitySettings.SetQualityLevel(i, true);
                return names[i];
            }

            var settingsAsset = AssetDatabase.LoadAllAssetsAtPath(QualitySettingsPath).FirstOrDefault();
            if (!settingsAsset)
                throw new InvalidOperationException("无法读取项目的 Quality Settings。");

            using var settings = new SerializedObject(settingsAsset);
            var levels = settings.FindProperty("m_QualitySettings");
            int previousCount = levels.arraySize;
            if (!levels.GetArrayElementAtIndex(currentIndex).DuplicateCommand())
                throw new InvalidOperationException("无法复制当前 Quality 档。");

            levels = settings.FindProperty("m_QualitySettings");
            if (levels.arraySize != previousCount + 1)
                throw new InvalidOperationException("复制 Quality 档后，配置数量不匹配。");

            int duplicateIndex = currentIndex + 1;
            if (duplicateIndex != previousCount)
                levels.MoveArrayElement(duplicateIndex, previousCount);

            var profile = levels.GetArrayElementAtIndex(previousCount);
            string qualityName = ObjectNames.GetUniqueName(names, pipeline.name);
            profile.FindPropertyRelative("name").stringValue = qualityName;
            profile.FindPropertyRelative("customRenderPipeline").objectReferenceValue = pipeline;
            settings.ApplyModifiedProperties();
            AssetDatabase.SaveAssetIfDirty(settingsAsset);
            QualitySettings.SetQualityLevel(previousCount, true);
            return qualityName;
        }

        private static bool ApplyCameraRenderer(Camera camera, int rendererIndex)
        {
            if (!camera)
                return false;

            if (!camera.TryGetComponent<UniversalAdditionalCameraData>(out var data))
                data = Undo.AddComponent<UniversalAdditionalCameraData>(camera.gameObject);

            using var settings = new SerializedObject(data);
            var index = settings.FindProperty("m_RendererIndex");
            if (index.intValue == rendererIndex)
                return false;

            index.intValue = rendererIndex;
            settings.ApplyModifiedProperties();
            return true;
        }
    }
}
