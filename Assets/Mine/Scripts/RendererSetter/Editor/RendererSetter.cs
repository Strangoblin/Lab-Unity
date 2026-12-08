using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using System;
using System.Linq;

namespace Mine.Rendering
{
    /// <summary>Applies a render pipeline, camera renderer, and Lighting Settings to a scene.</summary>
    public sealed class RendererSetter : EditorWindow
    {
        private const string Menu = "Tools/Renderer Setter";
        private const string QualitySettingsPath = "ProjectSettings/QualitySettings.asset";

        [SerializeField] private SceneAsset _sceneAsset;
        [SerializeField] private ScriptableRendererData _renderer;
        [SerializeField] private UniversalRenderPipelineAsset _pipeline;
        [SerializeField] private LightingSettings _lighting;

        private string _status;
        private MessageType _statusType;

        [MenuItem(Menu)]
        private static void ShowWindow()
        {
            var window = GetWindow<RendererSetter>("Renderer Setter");
            if (!window._sceneAsset)
                window._sceneAsset = AssetDatabase.LoadAssetAtPath<SceneAsset>(SceneManager.GetActiveScene().path);
            window.minSize = new Vector2(420, 160);
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField("Renderer Setter", EditorStyles.boldLabel);
            _sceneAsset = (SceneAsset)EditorGUILayout.ObjectField("Scene", _sceneAsset, typeof(SceneAsset), false);
            _renderer = (ScriptableRendererData)EditorGUILayout.ObjectField("Renderer", _renderer, typeof(ScriptableRendererData), false);
            _pipeline = (UniversalRenderPipelineAsset)EditorGUILayout.ObjectField("Pipeline", _pipeline, typeof(UniversalRenderPipelineAsset), false);
            _lighting = (LightingSettings)EditorGUILayout.ObjectField("Lighting", _lighting, typeof(LightingSettings), false);

            GUILayout.Space(8);
            bool canApply = _sceneAsset && _renderer && _pipeline && _lighting && !EditorApplication.isPlayingOrWillChangePlaymode;
            using (new EditorGUI.DisabledScope(!canApply))
            {
                if (GUILayout.Button("Set Scene Renderer", GUILayout.Height(32)))
                {
                    try
                    {
                        _status = Apply(_sceneAsset, _renderer, _pipeline, _lighting);
                        _statusType = MessageType.Info;
                    }
                    catch (Exception error)
                    {
                        _status = error.Message;
                        _statusType = MessageType.Error;
                    }
                }
            }

            if (!string.IsNullOrEmpty(_status))
                EditorGUILayout.HelpBox(_status, _statusType);
        }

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

            bool hadUnsavedChanges = wasLoaded && scene.isDirty;
            bool keepOpen = wasLoaded;
            try
            {
                Camera camera = FindTargetCamera(scene);
                int rendererIndex = EnsureRenderer(pipeline, renderer);
                string quality = ApplyQuality(pipeline);

                bool changed = ApplyCameraRenderer(camera, rendererIndex);
                if (Lightmapping.GetLightingSettingsForScene(scene) != lighting)
                {
                    Lightmapping.SetLightingSettingsForScene(scene, lighting);
                    changed = true;
                }

                if (changed)
                {
                    EditorSceneManager.MarkSceneDirty(scene);
                    if (!hadUnsavedChanges && !EditorSceneManager.SaveScene(scene))
                    {
                        keepOpen = true;
                        throw new InvalidOperationException($"场景 {scene.name} 已配置，但保存失败。已保留在 Hierarchy 中。");
                    }
                }

                string cameraName = camera ? camera.name : "无 Base Camera";
                string status = $"{scene.name} · {cameraName}\n{quality} / {pipeline.name} / {renderer.name} / {lighting.name}";
                if (hadUnsavedChanges && changed)
                    status += "\n场景已有未保存编辑，本次设置已应用，随场景一起保存。";
                Debug.Log($"Renderer Setter: {status}", sceneAsset);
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

        private static Camera FindTargetCamera(Scene scene)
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
