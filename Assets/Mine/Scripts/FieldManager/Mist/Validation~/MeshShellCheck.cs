using System;
using System.IO;
using System.Linq;
using Mine.Fields;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEditor;
using System.Collections.Generic;
using Object = UnityEngine.Object;

public class Script
{
    const string Session = "tmp/sessions/2026-12-27-mist-panel";
    public static object Main(string[] args)
    {
        var provider = FieldManager.GetProvider("Mist") as MistFieldProvider;
        var controller = Object.FindFirstObjectByType<MistRenderController>();
        if (!provider || !controller || !Camera.main || !controller.isActiveAndEnabled || !provider.GroundHeightRT)
            throw new Exception("Open MistDemo with its Mist controller and a valid field.");
        if (provider.GroundCaptureCount == 0) provider.ForceStepSnapshot(0f, false);
        if (provider.GroundCaptureCount == 0) throw new Exception("Ground height has not been captured.");
        bool benchmark = args != null && args.Length > 0 && args[0] == "benchmark";
        var settings = provider.RenderSettings;
        var captureCamera = provider.GetComponentsInChildren<Camera>(true).Single();
        if (!settings.localEnabled) throw new Exception("Enable Local Fog for the test fixture.");
        if (!settings.shellHeightCompute || !settings.shellHeightCompute.HasKernel("CalculateHeights"))
            throw new Exception("Missing shell height kernel.");
        var shader = settings.mistShader;
        if (!shader || shader.passCount != 5)
            throw new Exception("Missing Mist shader.");
        var mat = new Material(shader);
        try
        {
            foreach (bool mesh in new[]{false,true})
            {
                mat.shaderKeywords = mesh ? new[]{"MIST_MESH"} : Array.Empty<string>();
                for (int pass = 0; pass < shader.passCount; ++pass)
                    ShaderUtil.CompilePass(mat, pass, true);
            }
        }
        finally { Object.DestroyImmediate(mat); }
        foreach (var msg in ShaderUtil.GetShaderMessages(shader))
            if (msg.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)
                throw new Exception(msg.message + " at " + msg.line);
        var originalEvent = settings.passEvent;
        var originalSize = provider.Size;
        var scene = provider.gameObject.scene;
        bool dirty = scene.isDirty;
        string before = JsonUtility.ToJson(settings);
        var old = RenderTexture.active;
        var go = new GameObject("Mist shell probe") { hideFlags = HideFlags.HideAndDontSave };
        int w = benchmark ? 1920 : 960, h = benchmark ? 1080 : 540;
        var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
        var tex = new Texture2D(benchmark ? 1 : w, benchmark ? 1 : h, TextureFormat.RGBA32, false);
        var root = Session + "/" + (benchmark ? "benchmark-" : "visual-") + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        var samples = new List<string>{"pose,round,mode,index,submitMs,wallMs"};
        var details = new List<string>();
        Directory.CreateDirectory(root);
        try
        {
            var cam = go.AddComponent<Camera>();
            cam.CopyFrom(Camera.main);
            cam.enabled = false;
            cam.aspect = 16f/9f;
            cam.allowMSAA = false;
            cam.allowDynamicResolution = false;
            var data = cam.GetUniversalAdditionalCameraData();
            data.SetRenderer(0);
            data.requiresDepthTexture = true;
            data.renderPostProcessing = false;
            settings.speed = 0;
            settings.stepCount = 0;
            settings.textureTaps = 5;
            settings.quality = MistQuality.Medium;
            settings.debugMode = MistDebugMode.Off;
            settings.meshSegments = 64;
            settings.globalEnabled = false;
            details.Add($"{SystemInfo.graphicsDeviceName} {SystemInfo.graphicsDeviceType} {Application.unityVersion} {w}x{h} {scene.path} FOV {cam.fieldOfView} renderer 0 post off, Mist drift frozen, other effects live");
            details.Add(JsonUtility.ToJson(settings));
            details.Add("Medium AABB 20 vs Mesh 4-40, 64x64. Per block 8 warmup, 12 measurements. SubmitRenderRequest + ReadPixels(1x1), wall ms.");
            details.Add($"field {provider.PublishedCenter} {provider.Resolution} size {provider.Size} thickness {provider.BaseThickness}");
            rt.Create();
            var req = new UniversalRenderPipeline.SingleCameraRequest { destination = rt };
            if (!RenderPipeline.SupportsRenderRequest(cam, req)) throw new Exception("No SingleCameraRequest.");
            if (!benchmark)
            {
                cam.transform.SetPositionAndRotation(Camera.main.transform.position, Camera.main.transform.rotation);
                CheckControls(cam, req, rt, tex, provider, details);
            }
            foreach (string pose in new[]{"main", "grazing", "inside"})
            {
                settings.passEvent = originalEvent;
                cam.transform.SetPositionAndRotation(Camera.main.transform.position, Camera.main.transform.rotation);
                if (pose != "main")
                {
                    cam.transform.position = pose == "inside" ? new Vector3(-10,4.4f,-14) : new Vector3(-12,12,-28);
                    cam.transform.LookAt(new Vector3(4,5.2f,6));
                }
                details.Add($"{pose} {cam.transform.position} {cam.transform.rotation}");
                if (benchmark)
                {
                    for (int round = 0; round < 3; ++round)
                    for (int block = 0; block < 2; ++block)
                    {
                        settings.volumeMode = (MistVolumeMode)((round + block) % 2);
                        var watch = new System.Diagnostics.Stopwatch();
                        for (int i = -8; i < 12; ++i)
                        {
                            watch.Restart();
                            RenderPipeline.SubmitRenderRequest(cam, req);
                            double submit = watch.Elapsed.TotalMilliseconds;
                            RenderTexture.active = rt;
                            tex.ReadPixels(new Rect(0,0,1,1),0,0,false);
                            watch.Stop();
                            RenderTexture.active = old;
                            if (i >= 0) samples.Add(FormattableString.Invariant($"{pose},{round},{settings.volumeMode},{i},{submit},{watch.Elapsed.TotalMilliseconds}"));
                        }
                    }
                    continue;
                }
                foreach (var variant in new[]{"AABB","Mesh","budget","coarse","fallback","global","both","off"})
                {
                    settings.volumeMode = variant == "AABB" ? MistVolumeMode.AABB : MistVolumeMode.Mesh;
                    settings.debugMode = variant == "budget" ? MistDebugMode.StepCount : MistDebugMode.Off;
                    settings.meshSegments = variant == "coarse" ? 32 : 64;
                    settings.localEnabled = variant != "off" && variant != "global";
                    settings.globalEnabled = variant == "global" || variant == "both";
                    int captures = provider.GroundCaptureCount, simulation = provider.SimulationStepCount;
                    provider.ForceStepSnapshot(0f, false);
                    if (captureCamera.enabled || (!settings.localEnabled && captureCamera.targetTexture))
                        throw new Exception("Ground camera entered automatic rendering or retained its target");
                    if (!settings.localEnabled && (provider.GroundHeightRT || provider.StateRT ||
                        provider.VelocityRT || provider.PressureRT || provider.GroundCaptureCount != captures ||
                        provider.SimulationStepCount != simulation || Shader.GetGlobalFloat("_MistFieldValid") != 0))
                        throw new Exception("Inactive local field retained resources or executed");
                    var cs = settings.shellHeightCompute;
                    if (variant == "fallback") settings.shellHeightCompute = null;
                    RenderPipeline.SubmitRenderRequest(cam, req);
                    RenderTexture.active = rt;
                    tex.ReadPixels(new Rect(0,0,w,h),0,0);
                    tex.Apply();
                    settings.shellHeightCompute = cs;
                    File.WriteAllBytes(root + "/" + pose + "-" + variant + ".png", tex.EncodeToPNG());
                    RenderTexture.active = old;
                    if (variant == "budget" && !tex.GetPixels32().Any(c => c.r > 120 && c.g > 80 && c.b < 8))
                        throw new Exception("No adaptive mesh steps in " + pose);
                }
            }
        }
        finally
        {
            JsonUtility.FromJsonOverwrite(before,settings);
            settings.passEvent = originalEvent;
            provider.Size = originalSize;
            provider.ForceStepSnapshot(0, false);
            RenderTexture.active = old;
            rt.Release();
            Object.DestroyImmediate(tex);
            Object.DestroyImmediate(rt);
            Object.DestroyImmediate(go);
        }
        bool restored = JsonUtility.ToJson(settings) == before && scene.isDirty == dirty && provider.Size == originalSize && provider.LocalReady && settings.passEvent == originalEvent;
        details.Add("Restored " + restored);
        File.WriteAllLines(root + "/metadata.txt",details);
        if (benchmark) File.WriteAllLines(root + "/samples.csv",samples);
        if (!restored) throw new Exception("State restoration failed.");
        return new {root,dirty,restored,shader.passCount};
    }

    // Test the isolated Mist debug view. Each probe restores the live configuration.
    static void CheckControls(Camera cam, UniversalRenderPipeline.SingleCameraRequest request,
        RenderTexture rt, Texture2D tex, MistFieldProvider provider, List<string> details)
    {
        var settings = provider.RenderSettings;
        float thickness = provider.BaseThickness;
        var volumeSize = provider.Size;
        var originalEvent = settings.passEvent;
        float edge = settings.edgeFade, secondary = settings.secondaryScattering;
        string saved = JsonUtility.ToJson(settings);
        var previous = RenderTexture.active;
        Color32[] Read()
        {
            RenderPipeline.SubmitRenderRequest(cam, request);
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
            RenderTexture.active = previous;
            return tex.GetPixels32();
        }
        void Changed(string tag, Color32[] a, Color32[] b)
        {
            int count = 0;
            for (int i = 0; i < a.Length; i++)
                if (!a[i].Equals(b[i])) count++;
            if (count < 20) throw new Exception("No visible effect: " + tag);
            details.Add(tag + " changed pixels " + count);
        }

        try
        {
            settings.passEvent = (RenderPassEvent)599;
            settings.globalEnabled = false;
            settings.debugMode = MistDebugMode.StepCount;
            foreach (var mode in new[] {MistVolumeMode.AABB, MistVolumeMode.Mesh})
            {
                settings.volumeMode = mode;
                foreach (var q in new[] {MistQuality.Low, MistQuality.Medium, MistQuality.High})
                {
                    settings.quality = q;
                    settings.stepCount = 0;
                    var auto = Read();
                    if (!auto.Any(c => c.r > 0 || c.g > 0))
                        throw new Exception("Empty budget " + mode + " " + q);
                    details.Add(mode + " " + q + " auto budget nonempty");
                }
                settings.quality = MistQuality.Medium;
                settings.stepCount = 1;
                var last = Read();
                foreach (int count in new[] {3, 6, 7, 13, 37})
                {
                    settings.stepCount = count;
                    var pixels = Read();
                    Changed(mode + " steps " + count, last, pixels);
                    last = pixels;
                }
            }

            settings.debugMode = MistDebugMode.MistBuffer;
            settings.stepCount = 17;
            settings.textureTaps = 5;
            var densityTexture = settings.densityTexture;
            if (!densityTexture) throw new Exception("Assign a density texture on the demo provider.");
            var baseline = Read();
            if (!baseline.SequenceEqual(Read())) throw new Exception("Unstable isolated MistBuffer.");
            provider.BaseThickness = thickness < 2f ? 4.2f : 1f;
            Changed("Mesh base thickness", baseline, Read());
            provider.BaseThickness = thickness;
            settings.textureTaps = 1;
            Changed("tap limit", baseline, Read());
            settings.textureTaps = 5;
            settings.densityTexture = null;
            var uniform = Read();
            Changed("texture fallback", baseline, uniform);
            settings.textureTaps = 1;
            if (!uniform.SequenceEqual(Read())) throw new Exception("Uniform fallback changed with tap count.");
            settings.textureTaps = 5;
            settings.densityTexture = densityTexture;
            settings.edgeFade = edge < 0.5f ? 1f : 0f;
            Changed("edge fade", baseline, Read());
            settings.edgeFade = edge;
            settings.secondaryScattering = secondary > 0.5f ? 0f : 1f;
            Changed("secondary scattering", baseline, Read());
            settings.secondaryScattering = secondary;
            settings.volumeMode = MistVolumeMode.AABB;
            var box = Read();
            provider.BaseThickness = thickness * 2;
            if (!box.SequenceEqual(Read())) throw new Exception("Mesh thickness affected AABB.");
            provider.BaseThickness = thickness;
            settings.volumeMode = MistVolumeMode.Mesh;
            var shell = settings.shellHeightCompute;
            settings.shellHeightCompute = null;
            if (!box.SequenceEqual(Read())) throw new Exception("Missing shell did not reproduce AABB.");
            settings.shellHeightCompute = shell;
            details.Add("Missing shell matched AABB. Uniform fallback matched at 1 and 5 taps.");

            settings.globalEnabled = true;
            settings.globalCenter = new Vector3(99999, 0, 0);
            if (!baseline.SequenceEqual(Read())) throw new Exception("Distant global box changed local fog.");
            settings.globalCenter = provider.PublishedCenter;
            settings.globalSize = new Vector3(90, 48, 90);
            settings.globalSoftness = 20;
            settings.globalHeightFade = 0;
            var both = Read();
            Changed("global overlap", baseline, both);
            settings.globalHeightFade = 6;
            Changed("global height fade", both, Read());
            settings.globalEnabled = false;
            settings.softness *= 2f;
            Changed("local softness", baseline, Read());

            foreach (var size in new[] {new Vector3(64,44,32), new Vector3(32,44,64)})
            {
                provider.Size = size;
                provider.ForceStepSnapshot(0, false);
                var mapping = Shader.GetGlobalVector("_MistFieldWorldToUV");
                var groundCam = provider.GetComponentsInChildren<Camera>(true).Single();
                if (!Mathf.Approximately(mapping.z * size.x, 1) || !Mathf.Approximately(mapping.w * size.z, 1)
                    || !Mathf.Approximately(groundCam.aspect, size.x / size.z)
                    || !Mathf.Approximately(groundCam.orthographicSize * 2, size.z)
                    || !Mathf.Approximately(groundCam.farClipPlane - groundCam.nearClipPlane, size.y))
                    throw new Exception("Bad capture bounds for " + size);
                var rect = Read();
                if (!rect.Any(c => c.r > 10)) throw new Exception("Empty rectangular mesh " + size);
                details.Add("Rectangular field and camera " + size + " aspect " + groundCam.aspect);
            }
        }
        finally
        {
            RenderTexture.active = previous;
            provider.BaseThickness = thickness;
            JsonUtility.FromJsonOverwrite(saved, settings);
            settings.passEvent = originalEvent;
            provider.Size = volumeSize;
            provider.ForceStepSnapshot(0, false);
        }
    }
}
