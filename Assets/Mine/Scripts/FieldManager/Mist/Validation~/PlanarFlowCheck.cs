using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEditor;
using Mine.Fields;
using Object = UnityEngine.Object;

// Edit-mode test for MistDemo. Check the normal terrain composite before switching to
// an isolated top-down flat field. No scene object, material or asset is saved.
public class Script
{
    static float[] Read(RenderTexture rt)
    {
        var req = AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBAFloat);
        req.WaitForCompletion();
        if (req.hasError) throw new Exception("Readback failed: " + rt.name);
        var values = req.GetData<float>().ToArray();
        if (values.Any(x => !float.IsFinite(x))) throw new Exception("Nonfinite: " + rt.name);
        return values;
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    static void CheckShift(RenderTexture src, float[] warp, int n)
    {
        var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
            "Assets/Mine/Scripts/FieldManager/Mist/MistField.compute"));
        var dst = new RenderTexture(src.descriptor);
        try
        {
            dst.Create();
            int k = shader.FindKernel("ShiftDisplacement");
            shader.SetInt("_Resolution", n);
            shader.SetInts("_DeltaPixels", 3, -2);
            shader.SetVector("_EdgeAbsorb", Vector4.zero);
            shader.SetTexture(k, "_DisplacementPrev", src);
            shader.SetTexture(k, "_DisplacementNext", dst);
            shader.Dispatch(k, (n+7)/8, (n+7)/8, 1);
            var shifted = Read(dst);
            for (int y=0; y<n; ++y) for (int x=0; x<n; ++x) for (int i=0; i<4; ++i)
            {
                float expected = x+3<n && y>=2 ? warp[((y-2)*n+x+3)*4+i] : 0;
                if (shifted[(y*n+x)*4+i] != expected) throw new Exception($"Bad shift at ({x},{y}) channel {i}");
            }
        }
        finally
        {
            dst.Release();
            Object.DestroyImmediate(dst);
            Object.DestroyImmediate(shader);
        }
    }

    public static object Main()
    {
        var p = (MistFieldProvider)FieldManager.GetProvider("Mist");
        Check(!Application.isPlaying && p && p.LocalReady && Camera.main, "Open MistDemo in Edit Mode with Local Fog.");
        var r = p.RenderSettings;
        Check(!r.flowEnabled && r.densityTexture && r.shellHeightCompute, "Use the reference configuration with Planar Flow off.");
        var saved = JsonUtility.ToJson(r);
        var originalEvent = r.passEvent;
        var dirty = p.gameObject.scene.isDirty;
        var center = p.PublishedCenter;
        var xz = new Vector2(center.x, center.z);
        int n = p.Resolution;
        int captures;
        var root = "tmp/sessions/" + DateTime.Now.ToString("yyyy-MM-dd") + "-mist-flow-" + Guid.NewGuid().ToString("N").Substring(0,8) + "/output/";
        Directory.CreateDirectory(root);
        var report = new List<string> {root};
        const int width = 512;
        var temp = new GameObject("Planar flow test"){hideFlags = HideFlags.HideAndDontSave};
        var savedRT = RenderTexture.active;
        var flat = RenderTexture.GetTemporary(p.GroundHeightRT.descriptor);
        var target = RenderTexture.GetTemporary(width, width, 24, RenderTextureFormat.ARGB32);
        var pixels = new Texture2D(width, width, TextureFormat.RGBA32, false);
        var map = new Texture2D(2,2,TextureFormat.RGBAFloat,false,true);
        Graphics.CopyTexture(p.GroundHeightRT, flat);
        try
        {
            var camera = temp.AddComponent<Camera>();
            camera.CopyFrom(Camera.main);
            camera.enabled = false;
            camera.allowMSAA = false;
            camera.aspect = 1;
            camera.transform.SetPositionAndRotation(Camera.main.transform.position, Camera.main.transform.rotation);
            var data = camera.GetUniversalAdditionalCameraData();
            data.SetRenderer(0);
            data.requiresDepthTexture = true;
            data.renderPostProcessing = false;
            var request = new UniversalRenderPipeline.SingleCameraRequest {destination=target};
            Color32[] Render(string name)
            {
                RenderPipeline.SubmitRenderRequest(camera,request);
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0,0,width,width),0,0,false);
                RenderTexture.active = savedRT;
                File.WriteAllBytes(root + name + ".png",pixels.EncodeToPNG());
                return pixels.GetPixels32();
            }

            void Step(int count)
            {
                for (int i=0; i<count; i++) p.ForceStepSnapshot(1f/30f);
            }
            void Reset()
            {
                r.flowEnabled = false;
                p.ForceStepSnapshot(0,false);
                Check(!p.DisplacementRT && !p.ObstacleHeightRT && p.LocalReady, "Flow disable leaked resources or disabled fog");
                r.flowEnabled = true;
                p.ForceStepSnapshot(0,false);
            }

            // Catch a weak, slow drive that can still pass a changed-pixel test on bright fog.
            // Use the demo's density texture, unmodified lighting and real ground.
            double Rms(float[] values)
            {
                double sum = 0;
                for (int i=0; i<values.Length; i+=4)
                    sum += values[i]*values[i] + values[i+1]*values[i+1];
                return Math.Sqrt(sum/(n*n));
            }
            double Difference(Color32[] a, Color32[] b) =>
                a.Select((c,i)=>(double)Math.Abs(c.g-b[i].g)).Average();

            r.volumeMode = MistVolumeMode.Mesh;
            r.debugMode = MistDebugMode.Off;
            r.speed = 0;
            r.flowMap = null;
            r.flowStrength = 0;
            r.interaction = 0;
            r.scale = 6.4f;
            var divergence = typeof(MistFieldProvider).GetField("_divergence",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            r.obstacle = 1;
            Reset();
            var terrain = Read(p.GroundHeightRT);
            var tops = Read(p.ObstacleHeightRT);
            r.slopeWeight = 0;
            r.speed = 1;
            r.rotation = 0;
            foreach (var mode in new[]{MistVolumeMode.Mesh, MistVolumeMode.AABB})
            {
                r.volumeMode = mode;
                Reset();
                captures = p.GroundCaptureCount;
                var ground = p.GroundHeightRT;
                var displacement = p.DisplacementRT;
                r.obstacle = 0;
                p.ForceStepSnapshot(0,false);
                Check(p.LocalReady && !p.ObstacleHeightRT && p.GroundHeightRT == ground &&
                    p.DisplacementRT == displacement && p.GroundCaptureCount == captures, "Unexpected reset on disable");
                Step(15);
                var free = Read((RenderTexture)divergence.GetValue(p));
                Check(!free.Where((x,i)=>x!=(i%4==0 ? 0 : 1)).Any() &&
                    Rms(Read(p.VelocityRT))==0 && Read(p.DisplacementRT).All(x=>x==0), "Residual obstacle forcing");
                p.MarkGroundDirty();
                p.ForceStepSnapshot(0,false);
                Check(!p.ObstacleHeightRT && p.GroundCaptureCount==captures+1 &&
                    terrain.SequenceEqual(Read(ground)), "Ground-only capture failed");

                r.obstacle = .5f;
                p.ForceStepSnapshot(0,false);
                Check(p.ObstacleHeightRT && p.GroundCaptureCount==captures+2 &&
                    tops.SequenceEqual(Read(p.ObstacleHeightRT)), "Obstacle recapture failed");
                captures = p.GroundCaptureCount;
                Step(1);
                var half = Read((RenderTexture)divergence.GetValue(p));
                r.obstacle = 1;
                Step(30);
                Check(p.GroundCaptureCount == captures, "Positive obstacle change recaptured terrain");
                var mask = Read((RenderTexture)divergence.GetValue(p));
                var v = Read(p.VelocityRT);
                var shifts = Read(p.DisplacementRT);
                float thickness = mode == MistVolumeMode.Mesh ? p.BaseThickness : Mathf.Min(p.BaseThickness,p.Size.y);
                int solid=0, partial=0, closedFaces=0;
                float lateral=0;
                for (int z=1; z<n-1; ++z) for (int x=1; x<n-1; ++x)
                {
                    int k = (z*n+x)*4;
                    float bottom = mode == MistVolumeMode.Mesh ? terrain[k] : center.y-thickness*.5f;
                    float open = 1f - Mathf.Clamp01((tops[k]-bottom)/thickness);
                    Check(Mathf.Abs(half[k+3]-(.5f+.5f*open))<.001f,"Wrong half-strength opening");
                    Check(Mathf.Abs(mask[k+3]-open)<.001f,"Wrong obstacle height reference");
                    if (open == 0)
                    {
                        ++solid;
                        for (int i=0; i<4; ++i) Check(shifts[k+i]==0,"Solid column retained displacement");
                    }
                    else if (open < 1) ++partial;
                    for (int axis=0; axis<2; ++axis)
                    {
                        if (mask[k+1+axis] != 0) continue;
                        ++closedFaces;
                        Check(v[k+axis]==0,"Flux through closed obstacle face");
                    }
                    lateral = Mathf.Max(lateral,Mathf.Abs(v[k+1]));
                }
                Check(solid>0 && closedFaces>0 && lateral>.01f,"No deflection from demo obstacles");
                report.Add($"{mode} solid={solid}, partial={partial}, sealed faces={closedFaces}, lateral peak={lateral:F3} m/s");
                r.debugMode = MistDebugMode.Obstacle;
                Render(mode+"-obstacles");
                r.debugMode = MistDebugMode.Off;
                Render(mode+"-terrain");
            }
            r.speed = 0;
            r.volumeMode = MistVolumeMode.Mesh;
            r.obstacle = 0;
            captures = p.GroundCaptureCount;
            r.slopeWeight = 3;
            Reset();
            Step(15);
            var velocity = Read(p.VelocityRT);
            double downhill = 0;
            for (int z=1; z<n-1; ++z) for (int x=1; x<n-1; ++x)
            {
                int k = (z*n+x)*4;
                downhill += (terrain[k]-terrain[k+4])*n/p.Size.x*velocity[k]
                          + (terrain[k]-terrain[k+4*n])*n/p.Size.z*velocity[k+1];
            }
            Check(downhill > 0, "Weight did not drive the Mesh flow downhill");
            // A nonzero velocity can settle into a static UV warp. Test actual motion
            // once the solver is warm, with neither scroll nor texture forcing.
            Step(225);
            var slopeFrame = Render("slope-8s");
            double repeat = Difference(slopeFrame, Render("slope-repeat"));
            Step(15);
            double movement = Difference(slopeFrame, Render("slope-8.5s"));
            Check(movement > repeat + .35, $"Slope transport stalled: {repeat:F3} -> {movement:F3}");
            report.Add($"Slope-only velocity RMS {Rms(velocity):F3} m/s, settled image change {repeat:F3} -> {movement:F3}");
            r.volumeMode = MistVolumeMode.AABB;
            Reset();
            Step(15);
            Check(Rms(Read(p.VelocityRT)) == 0, "Ground influenced AABB");
            r.volumeMode = MistVolumeMode.Mesh;
            r.slopeWeight = 0;
            Reset();
            Step(15);
            var still = Render("terrain-0");
            double control = Difference(still, Render("terrain-repeat"));
            r.flowStrength = 1;
            Step(15);
            double normal = Rms(Read(p.DisplacementRT));
            Reset();
            r.flowStrength = 5;
            Step(15);
            double strong = Rms(Read(p.DisplacementRT));
            double change = Difference(still, Render("terrain-5"));
            Check(normal > .05 && strong > 3*normal && change > control + .25,
                $"Weak Mesh flow after 0.5 s: {normal:F3} / {strong:F3} m, image {control:F3} -> {change:F3}");
            Step(105);
            var settled = Read(p.DisplacementRT);
            Step(30);
            var later = Read(p.DisplacementRT);
            double evolution = Rms(later.Zip(settled,(x,y)=>x-y).ToArray());
            Check(evolution > .1, "Flow froze on stationary density texture");
            r.flowStrength = 0;
            Step(60);
            Check(Rms(Read(p.DisplacementRT)) < Rms(later)*.2, "Flow did not settle after Strength returned to zero");
            report.Add($"Terrain 0.5 s RMS {normal:F3} / {strong:F3} m, green difference {control:F3} -> {change:F3}, evolution {evolution:F3} m");
            Check(p.GroundCaptureCount==captures, "Flow without obstacles recaptured terrain");
            r.obstacle = 1;
            Reset();
            captures = p.GroundCaptureCount;

            camera.cullingMask = 0;
            camera.fieldOfView = 55;
            camera.transform.SetPositionAndRotation(center + Vector3.up * 25, Quaternion.Euler(90,0,0));
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            RenderTexture.active = p.ObstacleHeightRT;
            GL.Clear(false,true,new Color(center.y - p.Size.y * .5f,0,0,0));
            RenderTexture.active = p.GroundHeightRT;
            GL.Clear(false,true,new Color(center.y,0,0,0));
            RenderTexture.active = savedRT;
            r.volumeMode = MistVolumeMode.Mesh;
            r.passEvent = (RenderPassEvent)599;
            r.globalEnabled = false;
            r.speed = 0;
            r.debugMode = MistDebugMode.MistBuffer;
            r.stepCount = 21;
            r.softness = .25f;
            r.threshold = .04f;
            r.ambientIntensity = 2f;
            r.flowMap = null;
            r.flowStrength = 0;
            var baseline = Render("flat");
            Check(baseline.Any(c=>c.g>10), "Empty baseline");
            r.volumeMode = MistVolumeMode.AABB;
            var aabb = Render("box");

            // Synthetic columns isolate fog clipping from scene depth, including bridge undersides.
            foreach (var mode in new[]{MistVolumeMode.Mesh, MistVolumeMode.AABB})
            {
                r.volumeMode = mode;
                float thickness = mode == MistVolumeMode.Mesh ? p.BaseThickness : Mathf.Min(p.BaseThickness,p.Size.y);
                float bottom = mode == MistVolumeMode.Mesh ? center.y : center.y-.5f*thickness;
                var empty = mode == MistVolumeMode.Mesh ? baseline : aabb;
                double MeanGreen(Color32[] colors) => colors.Average(c=>(double)c.g);
                double FogAbove(float fraction)
                {
                    RenderTexture.active = p.ObstacleHeightRT;
                    GL.Clear(false,true,new Color(bottom+fraction*thickness,0,0,0));
                    RenderTexture.active = savedRT;
                    return MeanGreen(Render(mode+"-column-"+fraction));
                }
                double fullFog = MeanGreen(empty), overLow = FogAbove(.5f), overHigh = FogAbove(1.1f);
                // Leave the full-height texture bound to test sampling independently of release.
                r.obstacle = .5f;
                double reduced = MeanGreen(Render(mode+"-half-strength"));
                r.obstacle = 0;
                Check(empty.SequenceEqual(Render(mode+"-no-obstacle")), "Zero strength still clipped "+mode);
                r.obstacle = 1;
                Check(reduced>0 && reduced<fullFog, "Missing partial obstacle influence "+mode);
                report.Add($"{mode} green at strength 0 / 0.5 / 1 {fullFog:F2} / {reduced:F2} / {overHigh:F2}");
                Check(overHigh==0 && overLow>0 && overLow<fullFog,"Bad clipping: "+mode);
                report.Add($"{mode} green at empty / half / full blockage {fullFog:F2} / {overLow:F2} / {overHigh:F2}");
            }
            r.obstacle = 0;
            r.volumeMode = MistVolumeMode.Mesh;
            Reset();
            r.speed = .65f;
            r.slopeWeight = 5;
            Step(30);
            Check(Read(p.DisplacementRT).All(x=>x==0), "Base motion or flat ground caused displacement");
            // Wind now transports the scalar too. Isolate Weight on fresh still air.
            r.speed = 0;
            Reset();
            Step(30);
            Check(baseline.SequenceEqual(Render("flat-weight")), "Weight moved a horizontal surface");
            r.slopeWeight = 0;
            Check(baseline.SequenceEqual(Render("zero")), "Neutral flow changed the image");

            r.flowStrength = 1;
            Step(120);
            var warp = Read(p.DisplacementRT);
            float amplitude = warp.Max(x=>Math.Abs(x));
            float shear = Enumerable.Range(0,n*n).Max(i=>Math.Abs(warp[i*4]-warp[i*4+2]));
            Check(amplitude > .001f && shear > .0001f, "No two-layer deformation");
            CheckShift(p.DisplacementRT, warp, n);
            report.Add($"Shift (+3,-2) matched all {n*n*4} components including exposed borders.");
            var driven = Render("stream");
            int different = driven.Where((c,i)=>!c.Equals(baseline[i])).Count();
            Check(different > 100, "Flow did not change sampled texture");
            report.Add($"R stream: displacement {amplitude:F4} m, shear {shear:F4} m, {different} changed pixels");

            r.volumeMode = MistVolumeMode.AABB;
            int changedBox = Render("box-stream").Where((c,i)=>!c.Equals(aabb[i])).Count();
            Check(changedBox > 100, "Flow did not affect AABB");
            report.Add($"AABB: {changedBox} changed pixels");
            r.volumeMode = MistVolumeMode.Mesh;
            r.speed = .65f;
            Step(30);
            Check(Read(p.DisplacementRT).Any(x=>Math.Abs(x)>.001f), "Missing flow with texture scroll");
            Render("moving");
            r.speed = 0;

            Reset();
            map.SetPixels(Enumerable.Repeat(new Color(1,.5f,0,1),4).ToArray());
            map.Apply();
            r.flowMap = map;
            Step(10);
            var field = Read(p.VelocityRT);
            int mid = (n/2*n+n/2)*4;
            Check(field[mid]>.01f && Math.Abs(field[mid+1]) < .01f, "Bad RG flow direction");
            report.Add($"RG velocity at center {field[mid]:F4}, {field[mid+1]:F4} m/s");

            Reset();
            r.flowMap = null;
            r.flowStrength = 0;
            p.PushFlow(xz, new Vector2(8,0), 2);
            Step(1);
            field = Read(p.VelocityRT);
            var impulse = Read(p.PressureRT);
            Check(impulse.Where((_,i)=>i%4==0).Max(x=>Math.Abs(x))>0, "No pressure");
            float minCurl=0,maxCurl=0;
            var rhs = Read((RenderTexture)divergence.GetValue(p));
            double sum=0, before=0;
            for (int j=1;j<n-1;j++) for (int i=1;i<n-1;i++)
            {
                int k=(j*n+i)*4;
                float curl=(field[k+5]-field[k+1])*n/p.Size.x-(field[k+n*4]-field[k])*n/p.Size.z;
                minCurl=Math.Min(minCurl,curl);
                maxCurl=Math.Max(maxCurl,curl);
                float div=(field[k]-field[k-4])*n/p.Size.x+(field[k+1]-field[k-n*4+1])*n/p.Size.z;
                sum+=div*div;
                before+=rhs[k]*rhs[k];
            }
            Check(minCurl<-.1f && maxCurl>.1f,"Missing counter-rotating vortex pair");
            Check(sum<before, "Projection did not lower divergence");
            report.Add($"Pulse curl {minCurl:F3} .. {maxCurl:F3}, divergence RMS {Math.Sqrt(before)/(n-2):F4} -> {Math.Sqrt(sum)/(n-2):F4}");
            r.debugMode = MistDebugMode.Vorticity;
            camera.cullingMask = Camera.main.cullingMask;
            var curlView = Render("curl");
            Check(curlView.Any(c=>c.r>100 && c.r>c.b*2) && curlView.Any(c=>c.b>100 && c.b>c.r*2),
                "Missing signed vorticity display");
            camera.cullingMask = 0;
            r.debugMode = MistDebugMode.MistBuffer;
            Step(19);
            Render("pulse");
            Step(160);
            var remaining = Read(p.VelocityRT).Where((_,i)=>i%4<2).Max(x=>Math.Abs(x));
            Check(remaining<1,$"Impulse did not decay: {remaining}");
            report.Add($"Peak velocity after 6 s {remaining:F4} m/s");
            r.obstacle = 1;
            r.flowEnabled=false;
            p.ForceStepSnapshot(0,false);
            Check(!p.ObstacleHeightRT && !p.DisplacementRT && baseline.SequenceEqual(Render("off")), "Flow disable mismatch");
            Check(p.GroundCaptureCount==captures,"Static stepping recaptured the ground");
        }
        finally
        {
            JsonUtility.FromJsonOverwrite(saved,r);
            r.passEvent=originalEvent;
            p.ForceStepSnapshot(0,false);
            Graphics.CopyTexture(flat,p.GroundHeightRT);
            RenderTexture.active=savedRT;
            RenderTexture.ReleaseTemporary(target);
            RenderTexture.ReleaseTemporary(flat);
            Object.DestroyImmediate(map);
            Object.DestroyImmediate(pixels);
            Object.DestroyImmediate(temp);
        }
        Check(dirty==p.gameObject.scene.isDirty && JsonUtility.ToJson(r)==saved,"Settings not restored");
        report.Add("Restored");
        File.WriteAllLines(root+"result.txt",report);
        return report;
    }
}
