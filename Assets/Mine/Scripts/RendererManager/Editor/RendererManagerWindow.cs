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
    /// <summary>Browse saved Renderer Manager configurations and apply them to the active scene.</summary>
    internal sealed class RendererManagerWindow : EditorWindow
    {
        private RendererManagerSettings[] _profiles;
        private Vector2 _scroll;
        private string _search = "";
        private string _status;
        private MessageType _messageType;

        [MenuItem("Tools/Manager/Renderer Manager")]
        private static void Open()
        {
            GetWindow<RendererManagerWindow>("Renderer Manager").minSize = new Vector2(490, 300);
        }

        private void OnEnable() => Refresh();
        private void OnProjectChange() => Refresh();
        private void OnHierarchyChange() => Repaint();
        private void OnFocus() => Repaint();
        private void OnInspectorUpdate()
        {
            if (hasFocus) Repaint();
        }

        private void Refresh()
        {
            _profiles = AssetDatabase.FindAssets("t:RendererManagerSettings", new[] { "Assets" })
                .Select(AssetDatabase.GUIDToAssetPath).OrderBy(path => path)
                .Select(AssetDatabase.LoadAssetAtPath<RendererManagerSettings>).Where(profile => profile).ToArray();
            Repaint();
        }

        private void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label($"Configurations  {_profiles.Length}", EditorStyles.boldLabel);
                _search = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField);
                if (GUILayout.Button("Refresh", EditorStyles.toolbarButton)) Refresh();
                if (GUILayout.Button("Edit Profile…", EditorStyles.toolbarButton)) RendererManager.ShowWindow();
            }

            Scene scene = SceneManager.GetActiveScene();
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            bool canApply = scene.IsValid() && scene.isLoaded && !EditorApplication.isPlayingOrWillChangePlaymode &&
                !EditorSceneManager.IsPreviewScene(scene) && PrefabStageUtility.GetCurrentPrefabStage() == null;
            Camera camera = null;
            if (canApply)
            {
                try { camera = RendererManager.FindTargetCamera(scene); }
                catch (InvalidOperationException ex)
                {
                    EditorGUILayout.HelpBox(ex.Message, MessageType.Warning);
                    canApply = false;
                }
            }

            var renderer = CurrentRenderer(camera, pipeline);
            var lighting = canApply ? Lightmapping.GetLightingSettingsForScene(scene) : null;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField($"Active scene    {scene.name}    /    {(camera ? camera.name : "No Base Camera")}", EditorStyles.boldLabel);
                EditorGUILayout.LabelField($"{NameOf(renderer)}   ·   {NameOf(pipeline)}   ·   {NameOf(lighting)}");
                if (canApply && !camera)
                    EditorGUILayout.HelpBox("No Base Camera. Only Quality, pipeline and lighting can be applied.", MessageType.Warning);
                EditorGUILayout.LabelField("Apply switches Quality and may save a new Quality level or pipeline renderer. It never saves the scene.", EditorStyles.wordWrappedMiniLabel);
            }
            if (!string.IsNullOrEmpty(_status)) EditorGUILayout.HelpBox(_status, _messageType);

            using var scroll = new EditorGUILayout.ScrollViewScope(_scroll);
            _scroll = scroll.scrollPosition;
            int shown = 0;
            foreach (var profile in _profiles)
            {
                if (!profile) continue;
                string path = AssetDatabase.GetAssetPath(profile);
                string summary = $"{NameOf(profile.Renderer)}   ·   {NameOf(profile.Pipeline)}   ·   {NameOf(profile.Lighting)}";
                if ((path + " " + summary + " " + NameOf(profile.Scene)).IndexOf(_search, StringComparison.OrdinalIgnoreCase) < 0) continue;
                shown++;
                bool valid = profile.Renderer && profile.Pipeline && profile.Lighting;
                bool active = valid && profile.Pipeline == pipeline && profile.Renderer == renderer && profile.Lighting == lighting;
                using var box = new EditorGUILayout.VerticalScope(EditorStyles.helpBox);
                using (new EditorGUILayout.HorizontalScope())
                {
                    string badge = !valid ? "   ·   Incomplete" : active ? "   ·   Active" : "";
                    if (GUILayout.Button(new GUIContent(profile.name + badge, path), EditorStyles.boldLabel))
                        EditorGUIUtility.PingObject(profile);
                    if (GUILayout.Button("Edit…", GUILayout.Width(60))) RendererManager.Edit(profile);
                    using (new EditorGUI.DisabledScope(!valid || !canApply))
                        if (GUILayout.Button("Apply to Active", GUILayout.Width(120))) Apply(profile);
                }
                EditorGUILayout.LabelField(summary, EditorStyles.wordWrappedLabel);
                EditorGUILayout.LabelField($"Saved scene   {NameOf(profile.Scene)}    /    {path}", EditorStyles.wordWrappedMiniLabel);
            }
            if (shown == 0) EditorGUILayout.HelpBox("No matching configurations. Save one in Edit Profile.", MessageType.Info);
        }

        private static string NameOf(UnityEngine.Object asset) => asset ? asset.name : "—";

        private static ScriptableRendererData CurrentRenderer(Camera camera, UniversalRenderPipelineAsset pipeline)
        {
            if (!camera || !pipeline) return null;
            int index = -1;
            if (camera.TryGetComponent<UniversalAdditionalCameraData>(out var data))
            {
                using var serialized = new SerializedObject(data);
                index = serialized.FindProperty("m_RendererIndex").intValue;
            }
            var list = pipeline.rendererDataList;
            if (index < 0 || index >= list.Length || !list[index])
            {
                using var asset = new SerializedObject(pipeline);
                index = asset.FindProperty("m_DefaultRendererIndex").intValue;
            }
            return (uint)index < list.Length ? list[index] : null;
        }

        private void Apply(RendererManagerSettings profile)
        {
            try
            {
                _status = RendererManager.ApplyActive(profile);
                _messageType = MessageType.Info;
            }
            catch (Exception ex)
            {
                _status = ex.Message;
                _messageType = MessageType.Error;
            }
        }
    }
}
