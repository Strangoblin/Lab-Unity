// ════════════════════════════════════════════════════════════════
//  UpdateFieldManagerPrefab — idempotently mount Mist child on FieldManager.prefab
// ════════════════════════════════════════════════════════════════
using Mine.Fields;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

public class Script
{
    private const string PrefabPath        = "Assets/Mine/Scripts/FieldManager/FieldManager.prefab";
    private const string MistFolder        = "Assets/Mine/Scripts/FieldManager/Mist";
    private const string MistComputePath   = MistFolder + "/MistField.compute";
    private const string CaptureShaderPath = MistFolder + "/MistGroundHeightCapture.shader";

    private const int DefaultLayer   = 0;
    private const int ReferenceLayer = 6;

    public static object Main()
    {
        ComputeShader mistCompute = AssetDatabase.LoadAssetAtPath<ComputeShader>(MistComputePath);
        Shader captureShader = AssetDatabase.LoadAssetAtPath<Shader>(CaptureShaderPath);
        Require(mistCompute != null, "Missing " + MistComputePath);
        Require(captureShader != null, "Missing " + CaptureShaderPath);

        GameObject root = PrefabUtility.LoadPrefabContents(PrefabPath);
        Require(root != null, "Failed to load prefab: " + PrefabPath);

        try
        {
            Transform mistTf = root.transform.Find("Mist");
            GameObject mistGO;
            if (mistTf == null)
            {
                mistGO = new GameObject("Mist");
                mistGO.transform.SetParent(root.transform, false);
            }
            else
            {
                mistGO = mistTf.gameObject;
            }
            mistGO.transform.localPosition = Vector3.zero;
            mistGO.transform.localRotation = Quaternion.identity;
            mistGO.transform.localScale = Vector3.one;

            // Dedicated disabled orthographic ground-height capture camera under Mist
            Transform camTf = mistGO.transform.Find("Mist Ground Camera");
            GameObject camGO;
            if (camTf == null)
            {
                camGO = new GameObject("Mist Ground Camera");
                camGO.transform.SetParent(mistGO.transform, false);
            }
            else
            {
                camGO = camTf.gameObject;
            }

            Camera groundCam = camGO.GetComponent<Camera>();
            if (groundCam == null) groundCam = camGO.AddComponent<Camera>();
            groundCam.orthographic = true;
            groundCam.orthographicSize = 32f;
            groundCam.nearClipPlane = 0.5f;
            groundCam.farClipPlane = 44.5f;
            groundCam.clearFlags = CameraClearFlags.SolidColor;
            groundCam.backgroundColor = Color.black;
            groundCam.cullingMask = (1 << DefaultLayer) | (1 << ReferenceLayer);
            groundCam.depth = -20f;
            groundCam.allowHDR = false;
            groundCam.allowMSAA = false;
            groundCam.enabled = false;

            var additional = groundCam.GetUniversalAdditionalCameraData();
            additional.SetRenderer(1); // IA_Renderer
            additional.renderPostProcessing = false;
            additional.requiresColorOption = CameraOverrideOption.Off;
            additional.requiresDepthOption = CameraOverrideOption.On;

            MistFieldProvider provider = mistGO.GetComponent<MistFieldProvider>();
            if (provider == null) provider = mistGO.AddComponent<MistFieldProvider>();
            provider.enabled = true;

            SetObject(provider, "_computeShader", mistCompute);
            SetObject(provider, "_renderSettings.mistShader", AssetDatabase.LoadAssetAtPath<Shader>(MistFolder + "/Mist.shader"));
            SetObject(provider, "_renderSettings.shellHeightCompute", AssetDatabase.LoadAssetAtPath<ComputeShader>(MistFolder + "/MistShellHeight.compute"));
            if (!provider.RenderSettings.densityTexture)
                SetObject(provider, "_renderSettings.densityTexture", AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Textures/Voronoi.asset"));
            SetObject(provider, "_groundCaptureShader", captureShader);
            SetObject(provider, "_followTarget", null);
            SetObject(provider, "_groundCaptureCamera", groundCam);
            SetInt(provider, "_captureRendererIndex", 1);
            SetInt(provider, "_groundLayerMask", (1 << DefaultLayer) | (1 << ReferenceLayer));
            provider.Size = new Vector3(64f, 44f, 64f);
            SetFloat(provider, "_baseThickness", 4.2f);
            SetFloat(provider, "_heightFade", 0.45f);
            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
            return "Updated FieldManager.prefab with Mist child (MistFieldProvider + Mist Ground Camera).";
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    private static void Require(bool cond, string msg)
    {
        if (!cond) throw new System.InvalidOperationException(msg);
    }

    private static void SetObject(Object target, string prop, Object val)
    {
        var so = new SerializedObject(target);
        var p = so.FindProperty(prop);
        Require(p != null, target.GetType().Name + "." + prop + " missing");
        p.objectReferenceValue = val;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void SetFloat(Object target, string prop, float val)
    {
        var so = new SerializedObject(target);
        var p = so.FindProperty(prop);
        Require(p != null, target.GetType().Name + "." + prop + " missing");
        p.floatValue = val;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void SetInt(Object target, string prop, int val)
    {
        var so = new SerializedObject(target);
        var p = so.FindProperty(prop);
        Require(p != null, target.GetType().Name + "." + prop + " missing");
        p.intValue = val;
        so.ApplyModifiedPropertiesWithoutUndo();
    }
}
