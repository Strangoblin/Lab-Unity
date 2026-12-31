// ════════════════════════════════════════════════════════════════
//  MistPhase2AChecks — compile, contract, GroundHeightRT, reprojection & visual checks
// ════════════════════════════════════════════════════════════════
using System;
using System.Collections.Generic;
using System.IO;
using Mine.Fields;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UObject = UnityEngine.Object;

public class Script
{
    private const string MistFolder = "Assets/Mine/Scripts/FieldManager/Mist";
    private const string ScenePath  = MistFolder + "/MistDemo.unity";
    private const string OutDir     = "tmp/sessions/2026-12-26-mist-phase2a";

    [Serializable]
    public sealed class Report
    {
        public string suite = "MistPhase2AChecks";
        public int passed;
        public int failed;
        public List<string> details = new List<string>();
        public List<string> artifacts = new List<string>();
    }

    public static object Main(string[] args)
    {
        var report = new Report();
        if (args != null && args.Length > 0 && args[0] == "heights")
        {
            var active = EditorSceneManager.GetActiveScene();
            Require(!Application.isPlaying && active.path == ScenePath, "Open MistDemo in Edit Mode.");
            var current = FieldManager.GetProvider("Mist") as MistFieldProvider;
            Require(current && current.LocalReady, "Enable Local Fog.");
            bool dirty = active.isDirty;
            CheckGroundHeightAccuracyAndOrientation(report, current);
            Require(active.isDirty == dirty, "Height check changed the scene.");
            Require(report.failed == 0, string.Join("\n", report.details));
            return report.details;
        }
        Directory.CreateDirectory(OutDir);

        Scene prevScene = EditorSceneManager.GetActiveScene();
        bool prevSceneWasDirty = prevScene.isDirty;
        string prevScenePath = prevScene.path;

        try
        {
            CheckShadersAndCompute(report);
            CheckBindingsAndOrder(report);

            // Load MistDemo exclusively in a clean copy (restore previous scene in finally).
            Scene demoScene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            Require(demoScene.IsValid(), "Failed to open MistDemo.unity");

            var provider = UObject.FindFirstObjectByType<MistFieldProvider>();
            var controller = UObject.FindFirstObjectByType<MistRenderController>();
            var mainCam = Camera.main;
            var target = GameObject.Find("MistFollowTarget");
            Require(provider != null, "MistFieldProvider not found in MistDemo");
            Require(controller != null, "MistRenderController not found in MistDemo");
            Require(mainCam != null, "Main Camera not found in MistDemo");
            Require(target != null, "MistFollowTarget not found in MistDemo");

            // Ensure initial snapshot is captured cleanly.
            provider.MarkGroundDirty();
            provider.ForceStepSnapshot(0f, runFixedSteps: false);

            CheckGroundHeightAccuracyAndOrientation(report, provider);
            CheckStationaryZeroCostAndSnappedReproject(report, provider, target.transform);
            CheckVisualModesAndCaptures(report, provider, controller, mainCam);
        }
        catch (Exception ex)
        {
            report.failed++;
            report.details.Add("FATAL " + ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            if (!string.IsNullOrEmpty(prevScenePath) && File.Exists(prevScenePath))
                EditorSceneManager.OpenScene(prevScenePath, OpenSceneMode.Single);
        }

        string reportPath = Path.Combine(OutDir, "report.json");
        File.WriteAllText(reportPath, JsonUtility.ToJson(report, true));
        report.artifacts.Add(reportPath);
        return report;
    }

    private static void CheckShadersAndCompute(Report report)
    {
        Run(report, "compile.shaders_and_compute", () =>
        {
            AssertShaderZeroErrors(MistFolder + "/Mist.shader");
            AssertShaderZeroErrors(MistFolder + "/MistGroundHeightCapture.shader");
            AssertShaderZeroErrors(MistFolder + "/Demo/GroundLit.shader");
            AssertShaderZeroErrors(MistFolder + "/Demo/ObstacleLit.shader");

            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(MistFolder + "/MistField.compute");
            Require(cs != null, "MistField.compute missing");
            Require(cs.FindKernel("ClearMistBuffers") >= 0, "ClearMistBuffers kernel missing");
            Require(cs.FindKernel("ReprojectAndFade") >= 0, "ReprojectAndFade kernel missing");
        });
    }

    private static void AssertShaderZeroErrors(string path)
    {
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
        Require(shader != null, "Shader missing: " + path);
        var msgs = ShaderUtil.GetShaderMessages(shader);
        var errors = new List<string>();
        foreach (var m in msgs)
        {
            if (m.severity == ShaderCompilerMessageSeverity.Error)
                errors.Add(m.message + " (line " + m.line + ")");
        }
        Require(errors.Count == 0, path + " compile errors: " + string.Join("; ", errors));
    }

    private static void CheckBindingsAndOrder(Report report)
    {
        Run(report, "contract.bindings_and_order", () =>
        {
            Require(MistFieldBindings.Key == "Mist", "Mist key mismatch");
            Require(MistFieldBindings.Instance.FieldKey == "Mist", "Mist instance key mismatch");

            var temp = new GameObject("MistOrderCheck");
            temp.SetActive(false);
            try
            {
                var wind = temp.AddComponent<WindFieldProvider>();
                var wave = temp.AddComponent<WaveFieldProvider>();
                var mist = temp.AddComponent<MistFieldProvider>();
                Require(wind.FieldOrder < wave.FieldOrder && wave.FieldOrder < mist.FieldOrder,
                    $"Expected Wind({wind.FieldOrder}) < Wave({wave.FieldOrder}) < Mist({mist.FieldOrder})");
            }
            finally
            {
                UObject.DestroyImmediate(temp);
            }

            MistFieldBindings.Instance.BindNeutralGlobals();
            Require(Mathf.Approximately(Shader.GetGlobalFloat("_MistFieldValid"), 0f), "Neutral _MistFieldValid != 0");
            Require(ReferenceEquals(Shader.GetGlobalTexture("_MistStateTex"), Texture2D.blackTexture), "Neutral _MistStateTex not black");
        });
    }

    private static void CheckGroundHeightAccuracyAndOrientation(Report report, MistFieldProvider provider)
    {
        Run(report, "gpu.height_pass_selection", () =>
        {
            var follow = typeof(MistFieldProvider).GetField("_followTarget",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var original = follow.GetValue(provider);
            var settings = provider.RenderSettings;
            bool flow = settings.flowEnabled;
            float obstacle = settings.obstacle, interaction = settings.interaction;
            var groundMat = GameObject.Find("MistTestTerrain").GetComponent<MeshRenderer>().sharedMaterial;
            var stoneMat = GameObject.Find("StoneBridge").GetComponent<MeshRenderer>().sharedMaterial;
            var plainMat = GameObject.Find("MistFollowTarget").GetComponent<MeshRenderer>().sharedMaterial;
            var anchor = new GameObject("Height grid") { hideFlags = HideFlags.HideAndDontSave };
            var probe = GameObject.CreatePrimitive(PrimitiveType.Cube);
            probe.hideFlags = HideFlags.HideAndDontSave;
            var renderer = probe.GetComponent<MeshRenderer>();

            void Capture()
            {
                int before = provider.GroundCaptureCount;
                provider.MarkGroundDirty();
                provider.ForceStepSnapshot(0, false);
                Require(provider.GroundCaptureCount == before + 1, "Expected one capture for both maps");
            }
            int Index(float x, float z)
            {
                int n = provider.Resolution;
                Vector3 size = provider.Size;
                return Mathf.FloorToInt((z / size.z + .5f) * n) * n + Mathf.FloorToInt((x / size.x + .5f) * n);
            }
            try
            {
                anchor.transform.position = Vector3.up * 4;
                follow.SetValue(provider, anchor.transform);
                settings.flowEnabled = true;
                settings.obstacle = 1;
                settings.interaction = 0;
                probe.transform.position = Vector3.up * 14;
                probe.transform.localScale = Vector3.one * 2;
                renderer.sharedMaterial = plainMat;
                Capture();
                var ground = ReadbackRT(provider.GroundHeightRT);
                var solids = ReadbackRT(provider.ObstacleHeightRT);
                int centre = Index(0, 0);
                float floor = provider.PublishedCenter.y - provider.Size.y * .5f;
                Require(Mathf.Abs(ground[centre].r - 1.45f) < .35f && Mathf.Abs(solids[centre].r - floor) < .01f,
                    "Plain Lit geometry entered a height map");
                Require(ground[Index(20, 2)].r > 16 && ground[Index(20, 2)].r < 19.5f &&
                        ground[Index(-2, 22)].r > 19.5f && ground[Index(-2, 22)].r < 23,
                    "Terrain orientation or ground pass incorrect");
                void Landmark(int x, int z, float top)
                {
                    int i = Index(x, z);
                    report.details.Add($"({x},{z}) ground={ground[i].r:F3}, obstacle={solids[i].r:F3}");
                    Require(ground[i].r > floor && ground[i].r < top - .3f && Mathf.Abs(solids[i].r - top) < .25f,
                        "Obstacle replaced terrain or did not write height");
                }
                Landmark(10, -8, 10);
                Landmark(-2, 6, 7.5f);
                Landmark(-8, -6, 3.12f);

                foreach (int layer in new[] { 0, 3 })
                {
                    probe.layer = layer;
                    renderer.sharedMaterial = groundMat;
                    Capture();
                    Require(Mathf.Abs(ReadbackRT(provider.GroundHeightRT)[centre].r - 15) < .01f &&
                        ReadbackRT(provider.ObstacleHeightRT)[centre].r == solids[centre].r,
                        $"GroundHeight selection failed on layer {layer}");
                    renderer.sharedMaterial = stoneMat;
                    Capture();
                    Require(ReadbackRT(provider.GroundHeightRT)[centre].r == ground[centre].r &&
                        Mathf.Abs(ReadbackRT(provider.ObstacleHeightRT)[centre].r - 15) < .01f,
                        $"ObstacleHeight selection failed on layer {layer}");
                }
                settings.obstacle = 0;
                Capture();
                Require(!provider.ObstacleHeightRT && ReadbackRT(provider.GroundHeightRT)[centre].r == ground[centre].r,
                    "Ground-only capture retained obstacle data");
            }
            finally
            {
                follow.SetValue(provider, original);
                settings.flowEnabled = flow;
                settings.obstacle = obstacle;
                settings.interaction = interaction;
                UObject.DestroyImmediate(probe);
                UObject.DestroyImmediate(anchor);
                provider.MarkGroundDirty();
                provider.ForceStepSnapshot(0, false);
            }
        });
    }

    private static void CheckStationaryZeroCostAndSnappedReproject(Report report, MistFieldProvider provider, Transform target)
    {
        Run(report, "gpu.stationary_zero_cost_and_snapped_reproject", () =>
        {
            Vector3 origPos = target.position;
            try
            {
                int capturesBefore = provider.GroundCaptureCount;
                for (int i = 0; i < 10; i++)
                    provider.ForceStepSnapshot(1f / 30f, runFixedSteps: true);
                Require(provider.GroundCaptureCount == capturesBefore,
                    $"Stationary steps triggered ground captures: {capturesBefore} -> {provider.GroundCaptureCount}");

                // Sub-half-texel nudge (texel = 64/128 = 0.5 m -> nudge 0.12 m) must NOT shift SnappedCenter or re-capture.
                Vector3 snappedBefore = provider.PublishedCenter;
                target.position = snappedBefore + new Vector3(0.12f, 0f, -0.10f);
                provider.ForceStepSnapshot(1f / 30f, runFixedSteps: true);
                Require(provider.PublishedCenter == snappedBefore, "Sub-texel nudge shifted SnappedCenter");
                Require(provider.GroundCaptureCount == capturesBefore, "Sub-texel nudge triggered ground capture");

                // Exact +4.0 m (+8 texels in +X) move must shift SnappedCenter by exact 4.0 m and re-capture once.
                target.position = origPos + new Vector3(4.0f, 0f, 0f);
                provider.ForceStepSnapshot(1f / 30f, runFixedSteps: true);
                Vector3 delta = provider.PublishedCenter - snappedBefore;
                Require(Mathf.Abs(delta.x - 4.0f) < 1e-4f && Mathf.Abs(delta.z) < 1e-4f,
                    $"SnappedCenter delta expected (4,0), got ({delta.x:F4},{delta.z:F4})");
                Require(provider.GroundCaptureCount == capturesBefore + 1,
                    $"Expected exactly +1 ground capture on shift, got {provider.GroundCaptureCount - capturesBefore}");
            }
            finally
            {
                target.position = origPos;
                provider.MarkGroundDirty();
                provider.ForceStepSnapshot(0f, runFixedSteps: false);
            }
        });
    }

    private static void CheckVisualModesAndCaptures(Report report, MistFieldProvider provider,
        MistRenderController controller, Camera mainCam)
    {
        Run(report, "visual.hdr_modes_and_debug_captures", () =>
        {
            var origMode = provider.RenderSettings.volumeMode;
            provider.RenderSettings.volumeMode = MistVolumeMode.AABB;
            var settings = provider.RenderSettings;
            bool origLocal = settings.localEnabled, origGlobal = settings.globalEnabled;
            MistDebugMode origDebug = provider.RenderSettings.debugMode;
            Vector3 origCamPos = mainCam.transform.position;
            Quaternion origCamRot = mainCam.transform.rotation;

            try
            {
                // 0. Baseline with Mist controller disabled (clean scene)
                controller.enabled = false;
                Color[] imgClean = CaptureCameraPNG(mainCam, Path.Combine(OutDir, "00_no_mist_baseline.png"), report);
                controller.enabled = true;

                settings.debugMode = MistDebugMode.Off;
                settings.localEnabled = true;
                settings.globalEnabled = false;
                provider.ForceStepSnapshot(0f, false);
                Color[] imgBox = CaptureCameraPNG(mainCam, Path.Combine(OutDir, "01_aabb.png"), report);
                settings.volumeMode = MistVolumeMode.Mesh;
                Color[] imgMesh = CaptureCameraPNG(mainCam, Path.Combine(OutDir, "02_mesh.png"), report);
                settings.globalEnabled = true;
                CaptureCameraPNG(mainCam, Path.Combine(OutDir, "03_both.png"), report);
                settings.localEnabled = false;
                provider.ForceStepSnapshot(0f, false);
                Color[] imgGlobalOnly = CaptureCameraPNG(mainCam, Path.Combine(OutDir, "04_global.png"), report);
                settings.localEnabled = true;
                settings.globalEnabled = false;
                provider.ForceStepSnapshot(0f, false);

                // 5. Debug: GroundHeight
                provider.RenderSettings.debugMode = MistDebugMode.GroundHeight;
                Color[] imgDebugGround = CaptureCameraPNG(mainCam, Path.Combine(OutDir, "05_debug_ground_height.png"), report);

                // 6. Debug: DomainMask
                provider.RenderSettings.debugMode = MistDebugMode.DomainMask;
                CaptureCameraPNG(mainCam, Path.Combine(OutDir, "06_debug_domain_mask.png"), report);

                // 7. Camera INSIDE mist volume
                provider.RenderSettings.debugMode = MistDebugMode.Off;
                mainCam.transform.SetPositionAndRotation(new Vector3(-10f, 4.4f, -14f), Quaternion.identity);
                mainCam.transform.LookAt(new Vector3(4f, 5.2f, 6f));
                Color[] imgInside = CaptureCameraPNG(mainCam, Path.Combine(OutDir, "07_camera_inside_volume.png"), report);

                float rmsCleanVsBox = ComputeRMS(imgClean, imgBox);
                float rmsBoxVsMesh = ComputeRMS(imgBox, imgMesh);
                float rmsCleanVsGlobal = ComputeRMS(imgClean, imgGlobalOnly);
                float rmsCleanVsDebug = ComputeRMS(imgClean, imgDebugGround);
                float insideMeanLuma = ComputeMeanLuma(imgInside);

                report.details.Add(
                    $"INFO visual_rms clean_vs_box={rmsCleanVsBox:F4} box_vs_mesh={rmsBoxVsMesh:F4} clean_vs_global={rmsCleanVsGlobal:F4} clean_vs_debugGround={rmsCleanVsDebug:F4} insideLuma={insideMeanLuma:F4}");

                Require(rmsCleanVsBox > 0.02f, "Local mist produced negligible visual change vs clean baseline");
                Require(rmsBoxVsMesh > 0.01f, "AABB vs Mesh produced negligible visual difference");
                Require(rmsCleanVsGlobal > 0.005f, "Global analytic fog with local layer disabled produced negligible visual change");
                Require(rmsCleanVsDebug > 0.05f, "GroundHeight debug mode produced negligible visual change");
                Require(insideMeanLuma > 0.05f && !float.IsNaN(insideMeanLuma), "Camera inside volume produced invalid/black frame");
            }
            finally
            {
                provider.enabled = true;
                settings.volumeMode = origMode;
                settings.localEnabled = origLocal;
                settings.globalEnabled = origGlobal;
                provider.ForceStepSnapshot(0f, false);
                controller.enabled = true;
                provider.RenderSettings.debugMode = origDebug;
                mainCam.transform.SetPositionAndRotation(origCamPos, origCamRot);
            }
        });
    }

    private static Color[] CaptureCameraPNG(Camera cam, string filePath, Report report)
    {
        const int w = 960;
        const int h = 540;
        var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32)
        {
            name = "MistVerifyCapture",
            antiAliasing = 1
        };
        rt.Create();
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        try
        {
            VolumeManager.instance.Update(cam.transform, cam.cullingMask);
            var request = new UniversalRenderPipeline.SingleCameraRequest { destination = rt };
            Require(RenderPipeline.SupportsRenderRequest(cam, request), "Camera does not support SingleCameraRequest");
            RenderPipeline.SubmitRenderRequest(cam, request);

            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;

            File.WriteAllBytes(filePath, tex.EncodeToPNG());
            report.artifacts.Add(filePath);
            return tex.GetPixels();
        }
        finally
        {
            rt.Release();
            UObject.DestroyImmediate(rt);
            UObject.DestroyImmediate(tex);
        }
    }

    private static Color[] ReadbackRT(RenderTexture rt)
    {
        var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBAFloat, false, true);
        try
        {
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            return tex.GetPixels();
        }
        finally
        {
            UObject.DestroyImmediate(tex);
        }
    }

    private static float ComputeRMS(Color[] a, Color[] b)
    {
        double sum = 0.0;
        for (int i = 0; i < a.Length; i++)
        {
            double dr = a[i].r - b[i].r;
            double dg = a[i].g - b[i].g;
            double db = a[i].b - b[i].b;
            sum += (dr * dr + dg * dg + db * db) / 3.0;
        }
        return (float)Math.Sqrt(sum / Math.Max(a.Length, 1));
    }

    private static float ComputeMeanLuma(Color[] pixels)
    {
        double sum = 0.0;
        for (int i = 0; i < pixels.Length; i++)
            sum += 0.2126 * pixels[i].r + 0.7152 * pixels[i].g + 0.0722 * pixels[i].b;
        return (float)(sum / Math.Max(pixels.Length, 1));
    }

    private static void Run(Report report, string name, Action test)
    {
        try
        {
            test();
            report.passed++;
            report.details.Add("PASS " + name);
        }
        catch (Exception ex)
        {
            report.failed++;
            report.details.Add("FAIL " + name + ": " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static void Require(bool cond, string message)
    {
        if (!cond) throw new InvalidOperationException(message);
    }
}
