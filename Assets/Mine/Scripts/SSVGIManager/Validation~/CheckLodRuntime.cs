using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Mine.SSVGI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public static class Script
{
    const string Demo = "Assets/Mine/Scripts/SSVGIManager/Demo/";
    const int W = 1080, H = 720;

    static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    static VGIPointLayout LayoutFor(SSVGIManager manager, MeshFilter filter)
    {
        foreach (var layout in manager.pointLayouts)
            if (layout && layout.mesh == filter.sharedMesh) return layout;
        return null;
    }

    public static object Main()
    {
        var preview = EditorSceneManager.OpenPreviewScene(Demo + "SSVGI.unity");
        var oldPipe = QualitySettings.renderPipeline;
        var target = new RenderTexture(W, H, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        var sb = new StringBuilder();
        try
        {
            QualitySettings.renderPipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(Demo + "SSVGI_Pipeline.asset");
            var objects = preview.GetRootGameObjects();
            var camera = objects.Select(o => o.GetComponent<Camera>()).Single(c => c);
            var manager = objects.Select(o => o.GetComponent<SSVGIManager>()).Single(m => m);
            camera.scene = preview;
            camera.overrideSceneCullingMask = EditorSceneManager.GetSceneCullingMask(preview);
            camera.aspect = W / (float)H;
            camera.GetUniversalAdditionalCameraData().SetRenderer(0);
            manager.giMode = SSVGIManager.GIMode.Dynamic;
            manager.StepSecondsOverride = 1f / 60f;
            manager.vertexUpdateRate = SSVGIManager.VertexUpdateRate.EveryFrame;
            manager.input = SSVGIManager.InputMode.DiffuseGI;
            manager.display = SSVGIManager.DisplayMode.FragOutput;
            manager.enablePointLod = true;
            manager.lodMode = SSVGIManager.PointLodMode.Stage;
            target.Create();
            var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
            Check(RenderPipeline.SupportsRenderRequest(camera, request), "No camera request");

            void Render(int frames)
            {
                for (int i = 0; i < frames; i++)
                    RenderPipeline.SubmitRenderRequest(camera, request);
            }

            int slots = 0;
            foreach (var filter in manager.receivers)
            {
                var layout = LayoutFor(manager, filter);
                Check(layout != null && layout.HasLod && layout.levelCounts.Length >= 2, "Missing LOD layout " + filter.name);
                slots += layout.positions.Length;
            }

            int[][] activeObserved = new int[3][];
            for (int level = 0; level < 3; level++)
            {
                manager.lodOverride = level;
                manager.ResetHistory();
                Render(8);
                var history = manager.ReadHistoryForValidation(camera);
                Check(history.Length == slots, "History slot count changed at LOD" + level);
                activeObserved[level] = new int[manager.receivers.Length];
                int offset = 0;
                for (int r = 0; r < manager.receivers.Length; r++)
                {
                    var layout = LayoutFor(manager, manager.receivers[r]);
                    int active = layout.levelCounts[level];
                    int observed = 0;
                    for (int i = 0; i < layout.positions.Length; i++)
                    {
                        if (history[offset + i].count == 0) continue;
                        Check(i < active, "Inactive point observed at LOD" + level + " " + layout.mesh.name + " id=" + i);
                        observed++;
                    }
                    Check(observed > 0, "No observed points at LOD" + level + " " + layout.mesh.name);
                    activeObserved[level][r] = observed;
                    offset += layout.positions.Length;
                }
                Check(offset == slots, "History offset mismatch");
                sb.AppendLine("LOD" + level + " observed=" + activeObserved[level].Sum());
            }
            Check(activeObserved[0].Sum() > activeObserved[1].Sum(), "LOD1 did not reduce observations");
            Check(activeObserved[1].Sum() > activeObserved[2].Sum(), "LOD2 did not reduce observations");

            // Probe the actual blend, not just the last settled level. Every4Frames
            // must not stretch a transition, including when the finer target is L0.
            var displayProbe = manager.receivers[0];
            var counts = LayoutFor(manager, displayProbe).levelCounts;
            void ExpectMass(float expected, string label)
            {
                float actual = manager.ReadLodEffectiveCount(camera, displayProbe);
                Check(Mathf.Abs(actual - expected) < .002f, label + " expected=" + expected + " actual=" + actual);
            }
            manager.vertexUpdateRate = SSVGIManager.VertexUpdateRate.Every4Frames;
            manager.lodWarmupUpdates = 16;
            manager.lodOverride = 1;
            manager.ResetHistory();
            Render(8);
            ExpectMass(counts[1], "Stage first frame");
            var before = manager.ReadHistoryForValidation(camera);
            manager.lodOverride = 0;
            Render(8);
            ExpectMass((counts[0] + counts[1]) * .5f, "Stage L1 to L0 midpoint");
            Render(7);
            Check(manager.ReadLodDisplayLevel(camera, displayProbe) == 1, "Stage settled early");
            Render(1);
            Check(manager.ReadLodDisplayLevel(camera, displayProbe) == 0, "Stage L0 delayed");
            ExpectMass(counts[0], "Stage full");
            var after = manager.ReadHistoryForValidation(camera);
            int retained = 0;
            int offset2 = 0;
            foreach (var filter in manager.receivers)
            {
                var layout = LayoutFor(manager, filter);
                int active = layout.levelCounts[1];
                for (int i = 0; i < active; i++)
                    if (before[offset2 + i].count > 0 && after[offset2 + i].count >= before[offset2 + i].count)
                        retained++;
                offset2 += layout.positions.Length;
            }
            Check(retained > 0, "Prefix history was reset on LOD switch");
            manager.lodOverride = 2;
            Render(8);
            ExpectMass((counts[0] + counts[2]) * .5f, "Stage L0 to L2 midpoint");
            manager.lodOverride = 1;
            Render(4);
            ExpectMass(counts[2] + (counts[1] - counts[2]) * Mathf.SmoothStep(0, 1, .75f)
                + (counts[0] - counts[1]) * Mathf.SmoothStep(0, 1, .25f), "Stage three levels");
            Render(4);
            ExpectMass(counts[1], "Stage reversal");
            manager.lodWarmupUpdates = 0;
            manager.lodOverride = 2;
            Render(1);
            ExpectMass(counts[2], "Stage immediate");
            sb.AppendLine("historyRetained=" + retained + " Stage bidirectional blend and reversal passed");

            // Auto selection must enforce some valid active prefix on every receiver.
            manager.lodOverride = -1;
            manager.enablePointLod = true;
            manager.ResetHistory();
            Render(8);
            var autoHistory = manager.ReadHistoryForValidation(camera);
            offset2 = 0;
            var auto = new StringBuilder();
            foreach (var filter in manager.receivers)
            {
                var layout = LayoutFor(manager, filter);
                int display = manager.ReadLodDisplayLevel(camera, filter);
                int active = layout.levelCounts[Mathf.Clamp(display, 0, layout.levelCounts.Length - 1)];
                int maxId = -1, observed = 0;
                for (int i = 0; i < layout.positions.Length; i++)
                {
                    if (autoHistory[offset2 + i].count == 0) continue;
                    Check(i < active, "Auto observed outside display prefix");
                    maxId = i;
                    observed++;
                }
                Check(observed > 0, "Auto observed no points " + filter.name);
                auto.Append(filter.name + ":L" + display + "(" + active + "):" + maxId + "/" + observed + " ");
                offset2 += layout.positions.Length;
            }
            sb.AppendLine("auto " + auto);

            // Progressive branch: continuous active count, all master histories gathered.
            manager.lodOverride = -1;
            manager.lodMode = SSVGIManager.PointLodMode.Progressive;
            manager.ResetHistory();
            Render(8);
            var progressiveHistory = manager.ReadHistoryForValidation(camera);
            int progressiveObserved = 0;
            foreach (var h in progressiveHistory) if (h.count > 0) progressiveObserved++;
            Check(progressiveObserved == activeObserved[0].Sum(), "Progressive did not gather full master history");
            var progressiveLayout = LayoutFor(manager, displayProbe);
            int progressiveCount = manager.ReadLodProgressiveCount(camera, displayProbe);
            Check(progressiveCount >= progressiveLayout.levelCounts[progressiveLayout.levelCounts.Length - 1] &&
                progressiveCount <= progressiveLayout.positions.Length, "Progressive count out of range");
            Check(progressiveCount < progressiveLayout.positions.Length, "Progressive did not reduce active points");
            var cameraPos = camera.transform.position;
            var cameraForward = camera.transform.forward;
            camera.transform.position = cameraPos - cameraForward * 8f;
            manager.ResetHistory();
            Render(8);
            int farCount = manager.ReadLodProgressiveCount(camera, displayProbe);
            Check(farCount > 0 && farCount <= progressiveCount, "Progressive count did not fall with distance");
            manager.lodWarmupUpdates = 16;
            camera.transform.position = cameraPos;
            Render(8);
            ExpectMass((farCount + progressiveCount) * .5f, "Progressive midpoint");
            camera.transform.position = cameraPos - cameraForward * 8f;
            Render(4);
            ExpectMass(Mathf.SmoothStep(farCount, progressiveCount, .25f), "Progressive reversal");
            Render(4);
            ExpectMass(farCount, "Progressive exit");
            camera.transform.position = cameraPos;
            Render(16);
            ExpectMass(progressiveCount, "Progressive enter");
            manager.lodWarmupUpdates = 0;
            camera.transform.position = cameraPos - cameraForward * 8f;
            Render(1);
            ExpectMass(farCount, "Progressive immediate");
            manager.enablePointLod = false;
            Render(1);
            Check(manager.ReadLodProgressiveCount(camera, displayProbe) == 0, "LOD still enabled");
            manager.enablePointLod = true;
            manager.lodWarmupUpdates = 64;
            camera.transform.position = cameraPos;
            Render(1);
            ExpectMass(progressiveCount, "Progressive re-enable");
            manager.lodMode = SSVGIManager.PointLodMode.Stage;
            manager.ResetHistory();
            sb.AppendLine("progressive observed=" + progressiveObserved + " count=" + progressiveCount + " farCount=" + farCount);
            return "LOD runtime passed · " + sb;
        }
        finally
        {
            QualitySettings.renderPipeline = oldPipe;
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
            EditorSceneManager.ClosePreviewScene(preview);
        }
    }
}
