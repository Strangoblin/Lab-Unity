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

    public static object Main()
    {
        var report = new Report();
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
        Run(report, "gpu.ground_height_accuracy_and_orientation", () =>
        {
            RenderTexture rt = provider.GroundHeightRT;
            Require(rt != null && rt.IsCreated(), "GroundHeightRT not created");
            Require(provider.GroundCaptureCount >= 1, "GroundHeightRT never captured");

            Color[] pixels = ReadbackRT(rt);
            int res = rt.width;
            Vector3 size = provider.Size;
            Vector3 center = provider.PublishedCenter;
            float originX = center.x - size.x * 0.5f;
            float originZ = center.z - size.z * 0.5f;

            float SampleGPU(float wx, float wz)
            {
                float u = Mathf.Clamp01((wx - originX) / size.x);
                float v = Mathf.Clamp01((wz - originZ) / size.z);
                int px = Mathf.Clamp(Mathf.FloorToInt(u * res), 0, res - 1);
                int py = Mathf.Clamp(Mathf.FloorToInt(v * res), 0, res - 1);
                return pixels[py * res + px].r;
            }

            // Asymmetric landmarks verify both WorldY accuracy AND (+X, +Z) orientation (no Y-flip):
            // 1. Valley center (0, 0) ~ 1.45 m (sum of surrounding Gaussian ridge tails)
            // 2. +X ridge (20, 2) ~ 17.9 m
            // 3. +Z ridge (-2, 22) ~ 21.4 m
            // 4. SteepRockWall top (10, -8) = 10.0 m (pos y=5.5, scale y=9 -> top 10.0)
            // 5. StoneBridge deck (-2, 6) = 7.5 m (pos y=7.0, scale y=1.0 -> top 7.5)
            // 6. ValleyLayer6Reference (-8, -6) = 3.0 m (pos y=2.8, scale y=0.4 -> top 3.0)
            float yValley = SampleGPU(0f, 0f);
            float yRidgeX = SampleGPU(20f, 2f);
            float yRidgeZ = SampleGPU(-2f, 22f);
            float yWall   = SampleGPU(10f, -8f);
            float yBridge = SampleGPU(-2f, 6f);
            float yLayer6 = SampleGPU(-8f, -6f);

            report.details.Add(
                $"INFO ground_samples valley={yValley:F2} ridgeX={yRidgeX:F2} ridgeZ={yRidgeZ:F2} wall={yWall:F2} bridge={yBridge:F2} layer6={yLayer6:F2}");

            Require(Mathf.Abs(yValley - 1.45f) < 0.35f, $"Valley Y off: {yValley:F2}");
            Require(yRidgeX > 16.0f && yRidgeX < 19.5f, $"+X ridge Y off (orientation check): {yRidgeX:F2}");
            Require(yRidgeZ > 19.5f && yRidgeZ < 23.0f, $"+Z ridge Y off (Y-flip check): {yRidgeZ:F2}");
            Require(Mathf.Abs(yWall - 10.0f) < 0.25f, $"SteepRockWall top Y off: {yWall:F2} (expected ~10.0)");
            Require(Mathf.Abs(yBridge - 7.5f) < 0.25f, $"StoneBridge deck Y off: {yBridge:F2} (expected ~7.5)");
            Require(Mathf.Abs(yLayer6 - 3.0f) < 0.25f, $"Layer6 reference Y off: {yLayer6:F2} (expected ~3.0)");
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
                target.position = origPos + new Vector3(0.12f, 0f, -0.10f);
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
