using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Mine.Fields;
using Mine.Interaction;
using UnityEditor;
using UnityEngine.Rendering.Universal;
using System.Reflection;
using Object = UnityEngine.Object;

// Run in MistDemo Edit Mode. Rebuilds transient flow history, never saves the scene.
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

    public static object Main()
    {
        var p = FieldManager.GetProvider("Mist") as MistFieldProvider;
        Check(!Application.isPlaying && p && p.LocalReady && !UniversalInteractionManager.HasActiveManager,
            "Open MistDemo in Edit Mode without a live InteractionManager.");
        var follow = typeof(MistFieldProvider).GetField("_followTarget",BindingFlags.NonPublic|BindingFlags.Instance);
        var saved = follow.GetValue(p);
        float thickness = p.BaseThickness;
        bool enabled = p.RenderSettings.flowEnabled;
        var probe = new GameObject("Fixed test grid"){hideFlags=HideFlags.HideAndDontSave};
        try
        {
            probe.transform.position = new Vector3(-11,4.1f,0);
            follow.SetValue(p,probe.transform);
            p.BaseThickness = 1;
            p.RenderSettings.flowEnabled = false;
            p.ForceStepSnapshot(0,false);
            return Test();
        }
        finally
        {
            p.BaseThickness = thickness;
            follow.SetValue(p,saved);
            p.RenderSettings.flowEnabled = enabled;
            p.ForceStepSnapshot(0,false);
            Object.DestroyImmediate(probe);
        }
    }

    static object Test()
    {
        var p=(MistFieldProvider)FieldManager.GetProvider("Mist");
        Check(!Application.isPlaying && p && p.LocalReady && Camera.main && !UniversalInteractionManager.HasActiveManager,
            "Open MistDemo in Edit Mode without a live InteractionManager.");
        int n=p.Resolution, mid=(n/2*n+n/2)*4;
        Check(n==128 && p.Size.x==64 && p.Size.z==64 && p.BaseThickness==1,"Use 128², 64 x 64 m, 1 m thick.");
        var r=p.RenderSettings;
        var saved=JsonUtility.ToJson(r);
        var dirty=p.gameObject.scene.isDirty;
        var center=p.PublishedCenter;
        var follow=typeof(MistFieldProvider).GetField("_followTarget",BindingFlags.NonPublic|BindingFlags.Instance);
        var oldFollow=follow.GetValue(p);
        var root="tmp/sessions/"+DateTime.Now.ToString("yyyy-MM-dd")+"-mist-interaction-"+Guid.NewGuid().ToString("N").Substring(0,8)+"/output/";
        Directory.CreateDirectory(root);
        var report=new List<string>{root};
        var group=new GameObject("Mist interaction test"){hideFlags=HideFlags.HideAndDontSave};
        group.transform.position=center;
        var current=RenderTexture.active;
        var target=RenderTexture.GetTemporary(768,512,24,RenderTextureFormat.ARGB32);
        var pixels=new Texture2D(768,512,TextureFormat.RGBA32,false);
        var cube=GameObject.CreatePrimitive(PrimitiveType.Cube);
        cube.hideFlags=HideFlags.HideAndDontSave;
        cube.transform.SetParent(group.transform,false);
        var body=cube.GetComponent<MeshRenderer>();
        var source=new Texture2D(1,1,TextureFormat.RFloat,false,true);
        // Camera position must not move the manager or its children.
        var view=new GameObject("Mist view"){hideFlags=HideFlags.HideAndDontSave};
        var cam=view.AddComponent<Camera>();
        cam.CopyFrom(Camera.main);
        cam.allowMSAA=false;
        cam.enabled=false;
        cam.aspect=1.5f;
        var viewData=cam.GetUniversalAdditionalCameraData();
        viewData.SetRenderer(0);
        viewData.requiresDepthTexture=true;
        viewData.renderPostProcessing=false;
        Color32[] Capture(string name,MistDebugMode mode)
        {
            r.debugMode=mode;
            RenderPipeline.SubmitRenderRequest(cam,new UniversalRenderPipeline.SingleCameraRequest{destination=target});
            RenderTexture.active=target;
            pixels.ReadPixels(new Rect(0,0,target.width,target.height),0,0,false);
            RenderTexture.active=current;
            File.WriteAllBytes(root+name+".png",pixels.EncodeToPNG());
            return pixels.GetPixels32();
        }
        void Step(int frames=1)
        {
            for(int i=0;i<frames;i++) p.ForceStepSnapshot(1f/30);
        }
        void Reset()
        {
            r.flowEnabled=false;
            p.ForceStepSnapshot(0,false);
            Check(!p.InteractionRT,"Map retained after disabling flow");
            Check(Peak(Read(p.StateRT),0)==0,"Wake retained after disabling flow");
            r.flowEnabled=true;
            Step();
        }
        // Inject a tracer directly into the existing fog field, with a black background.
        void Mark(int sign, int start)
        {
            var seed = new Texture2D(n,n,TextureFormat.RGBAHalf,false,true);
            try
            {
                var data = Enumerable.Repeat(new Color(0,-1f/16384,0,0),n*n).ToArray();
                for (int z=-2;z<2;z++)
                for (int x=start;x<start+2;x++)
                    data[mid/4+z*n+(sign==1 ? x : -x-1)].r=1;
                seed.SetPixels(data);
                seed.Apply(false);
                Graphics.CopyTexture(seed,p.StateRT);
            }
            finally { Object.DestroyImmediate(seed); }
        }
        float[] Input() => Read(p.InteractionRT);
        float Peak(float[] a,int channel) => a.Where((_,i)=>i%4==channel).Max(v=>Math.Abs(v));
        float Sum(float[] a,int channel) => a.Where((_,i)=>i%4==channel).Sum();
        void Still(float[] a)
        {
            Check(Peak(a,0)<.002f && Peak(a,1)<.002f && Peak(a,3)<.002f, "Stationary body injected motion");
        }
        try
        {
            r.flowEnabled=true;
            var texture=r.densityTexture;
            r.densityTexture=null;
            r.interaction=1;
            r.obstacle=0;
            r.flowStrength=r.slopeWeight=r.speed=0;
            r.volumeMode=MistVolumeMode.AABB;
            cube.transform.localScale=new Vector3(2,.5f,1);
            follow.SetValue(p,cube.transform);
            Reset();
            var a=Input();
            Still(a);
            Check(Math.Abs(Sum(a,2)-4)<.01,"Anchor or submerged thickness mismatch");
            float occupied=Read(p.StateRT)[mid];
            Step(15);
            Check(Math.Abs(occupied-.5f)<.002f && Math.Abs(Read(p.StateRT)[mid]-occupied)<.001f,
                "Stationary AABB footprint missing or accumulating");
            cube.transform.position+=Vector3.right*.5f;
            Step();
            Check(Peak(Input(),0)>14.9f && Peak(Input(),3)>14.9f,"Moving anchor lost world motion");
            cube.transform.position=center;
            follow.SetValue(p,oldFollow);
            var manager=group.AddComponent<UniversalInteractionManager>();
            var processor=group.AddComponent<MistInteractionProcessor>();
            processor.interactors=new[]{body,body};
            Check(UniversalInteractionManager.GetProcessor("mist")==processor,"Missing processor");
            Reset();
            Still(Input());
            Check(Math.Abs(Sum(Input(),2)-4)<.01,"Duplicate body counted");
            cube.transform.position+=Vector3.right*.125f;
            Step();
            a=Input();
            Check(Math.Abs(a[mid]-3.75f)<.01 && Math.Abs(a[mid+1])<.001,"Bad X speed");
            Check(a[mid+8+3]>3.7f && a[mid-8+3]<-3.7f && Math.Abs(Sum(a,3))<.01,"Bad front/rear source pair");
            var velocity=Read(p.VelocityRT);
            Check(velocity[mid]>.05,"Drag did not enter the fluid");
            report.Add($"X input {a[mid]:F4} m/s, projected {velocity[mid]:F4}, rate {a[mid-5]:F4} to {a[mid+11]:F4} /s");
            Step();
            Still(Input());
            cube.transform.position+=Vector3.forward*.25f;
            p.ForceStepSnapshot(2f/30);
            a=Input();
            Check(Math.Abs(a[mid+1]-3.75f)<.02,"Z or catch-up mismatch");
            cube.transform.position+=Vector3.up*.5f;
            Step();
            a=Input();
            Check(Math.Abs(a[mid+2]-.25f)<.001 && a[mid+3]<-7.4f,"Bad lift");
            cube.transform.position+=Vector3.up;
            Step(2);
            Check(Sum(Input(),2)==0,"Airborne body influenced slab");
            cube.transform.position=center;
            Step();
            Check(Input()[mid+3]>14.9f,"Missing vertical entry");
            cube.transform.Rotate(Vector3.up,6);
            Step();
            Check(Peak(Input(),1)>.4f,"Rotation lost");
            cube.transform.rotation=Quaternion.identity;
            Step();
            var props=new MaterialPropertyBlock();
            props.SetVector("_ToonMotionPivotOS",new Vector4(0,-.5f,0,1));
            props.SetVector("_ToonMotionShape",new Vector4(1,.15f,0,0));
            body.SetPropertyBlock(props);
            Step();
            Check(Peak(Input(),0)>.1f,"Deformation lost");
            body.SetPropertyBlock(null);
            Step(2);
            Still(Input());
            var anchor=new GameObject("Grid"){hideFlags=HideFlags.HideAndDontSave};
            anchor.transform.SetParent(group.transform,false);
            follow.SetValue(p,anchor.transform);
            anchor.transform.position+=new Vector3(1,0,-.5f);
            Step();
            Still(Input());
            Check(Math.Abs(Sum(Input(),2)-4)<.01,"Grid reproject changed occupied area");
            follow.SetValue(p,oldFollow);
            cube.transform.position=center+Vector3.right*8;
            Step(2);
            Check(Sum(Input(),2)==0,"Capture outside manager domain");
            report.Add("Z, two fixed ticks, lift, drop, rotation, Toon bend, grid shift and manager bounds passed.");

            var second=Object.Instantiate(cube,group.transform);
            second.hideFlags=HideFlags.HideAndDontSave;
            second.transform.position=center-Vector3.right*2;
            cube.transform.position=center+Vector3.right*2;
            processor.interactors=new[]{body,second.GetComponent<MeshRenderer>()};
            Reset();
            Check(Math.Abs(Sum(Input(),2)-8)<.01,"Missing second body");
            source.SetPixelData(new[]{1f},0);
            source.Apply(false);
            p.SetTargetDivergence(source,new Vector2(center.x+.25f,center.z+.25f),new Vector2(.5f,.5f));
            cube.transform.position+=Vector3.right*.125f;
            second.transform.position-=Vector3.right*.125f;
            Step();
            a=Input();
            RenderTexture Rhs() => (RenderTexture)typeof(MistFieldProvider).GetField("_divergence",
                BindingFlags.Instance|BindingFlags.NonPublic).GetValue(p);
            Check(a[mid-16]<-3.7f && a[mid+16]>3.7f && Read(Rhs())[mid]==-1,
                "Opposed bodies or external source missing");
            p.SetTargetDivergence(null);
            processor.interactors=new[]{body};
            Object.DestroyImmediate(second);
            report.Add("Two opposed bodies and an independent external source passed.");

            // Avoid the demo's separate anchor sphere at the centre of the box.
            cube.transform.position=center + Vector3.right*2;
            r.obstacle=1;
            Reset();
            Check(!body.forceRenderingOff && Read(p.ObstacleHeightRT)[mid+16]<center.y-.5f,"Body baked into obstacle");
            cube.transform.position+=Vector3.right*.125f;
            Step();
            Check(Peak(Input(),3)>1 && Peak(Read(p.VelocityRT),0)>.1,"Interaction missing with full obstacles");
            // A stationary full column seals its shared faces. No widening at rest.
            r.interaction=5;
            cube.transform.position=center+Vector3.right*2;
            Reset();
            var wall=new Texture2D(n,n,TextureFormat.RFloat,false,true);
            try
            {
                var heights=Enumerable.Repeat(center.y-p.Size.y,n*n).ToArray();
                for(int z=0;z<n;z++) heights[z*n+n/2+1]=center.y+p.Size.y;
                wall.SetPixelData(heights,0);
                wall.Apply(false);
                Graphics.CopyTexture(wall,p.ObstacleHeightRT);
                Step(8);
                var blocked=Read(p.StateRT);
                Check(blocked[mid]==1 && blocked[mid+4]==0 && blocked[mid+8]==0 && blocked[mid+28]==1,
                    "Incorrect stationary coverage or wall");
                Check(Read(Rhs())[mid+8+1]==0,"Fully occupied moving-body face open at rest");
                r.interaction=1;
                r.densityTexture=Texture2D.blackTexture;
                cube.transform.position=center+Vector3.right*4;
                Reset();
                Graphics.CopyTexture(wall,p.ObstacleHeightRT);
                Mark(1,3);
                for(int j=0;j<16;j++)
                {
                    cube.transform.position-=Vector3.right*.125f;
                    Step();
                }
                Step(12);
                blocked=Read(p.StateRT);
                Check(blocked.Where((_,i)=>i%4==0 && (i/4)%n<=n/2+1).All(x=>x==0),
                    "Marked fog leaked through a solid column");
            }
            finally { Object.DestroyImmediate(wall); }
            var oldRT=p.DisplacementRT;
            r.interaction=0;
            p.ForceStepSnapshot(0,false);
            Check(!p.InteractionRT && p.DisplacementRT==oldRT,"Zero gain reset unrelated state");
            var cleared=Read(p.StateRT);
            Check(Peak(cleared,0)==0 && Peak(cleared,1)==0,"Zero gain retained wake");
            report.Add("Static obstacle exclusion and zero-gain resource release passed.");

            r.densityTexture=texture;
            // Compare identical trajectories with feedback off/on. Use cached terrain at the test site.
            r.volumeMode=MistVolumeMode.Mesh;
            r.obstacle=0;
            r.globalEnabled=false;
            r.debugMode=MistDebugMode.Off;
            var ground=Read(p.GroundHeightRT)[mid+(-4*n-14)*4];
            var contact=new Vector3(center.x-7,ground+.5f,center.z-2);
            manager.enabled=false;
            group.transform.position=contact;
            manager.enabled=true;
            report.Add("Sweep centre "+contact);
            cube.transform.localScale=new Vector3(1.5f,2,1.5f);
            cam.transform.SetPositionAndRotation(contact+new Vector3(0,7,-4),Quaternion.LookRotation(new Vector3(0,-7,4)));
            cam.fieldOfView=40;
            Color32[] Sweep(float gain,string label)
            {
                r.interaction=gain;
                cube.transform.position=contact-Vector3.right*3;
                Reset();
                for(int j=1;j<=30;j++)
                {
                    cube.transform.position=contact+Vector3.right*(-3+j*.125f);
                    Step();
                }
                return Capture(label,MistDebugMode.Off);
            }
            var neutral=Sweep(0,"off");
            var driven=Sweep(1,"on");
            int changed=neutral.Where((pixel,i)=>Math.Abs(pixel.g-driven[i].g)>3).Count();
            a=Input();
            report.Add($"Mesh covered={Sum(a,2):F2}, peak rate={Peak(a,3):F2}, changed green >3={changed}");
            Check(Sum(a,2)>1 && Peak(a,3)>1 && changed>100, "No visible mesh response");
            var cover=Capture("coverage",MistDebugMode.Interaction);
            Check(cover.Any(q=>q.g>150 && q.r<90) && cover.Any(q=>q.r>180 && q.b<85)
                && cover.Any(q=>q.b>180 && q.r<85), "Coverage or signed debug colours missing");
            Capture("velocity",MistDebugMode.MistVelocity);
            var curl=Capture("curl",MistDebugMode.Vorticity);
            Check(curl.Any(q=>q.r>150 && q.r>q.b*2) && curl.Any(q=>q.b>150 && q.b>q.r*2),
                "Missing vortex pair after horizontal sweep");
            r.densityTexture=null;
            var uniform=Sweep(0,"uniformOff");
            var flat=Read(p.StateRT);
            Check(flat.Where((_,i)=>i%4==0).All(v=>v==1),"Constant fog changed in still air");
            var swept=Sweep(1,"uniformOn");
            int trail=mid+(-4*n-17)*4;
            var wake=Read(p.StateRT);
            int pixelsChanged=uniform.Where((pixel,i)=>Math.Abs(pixel.g-swept[i].g)>5).Count();
            report.Add($"Mesh trail density={wake[trail]:F3}, peak={Peak(wake,0):F3}, changed green >5={pixelsChanged}");
            Check(Input()[trail+2]==0 && wake[trail]<.95f && Peak(wake,0)<=1 && pixelsChanged>1000,
                "Expected visible clearing without an artificial peak");
            cube.transform.position+=Vector3.up*5;
            Step(90);
            float minimum=Read(p.StateRT).Where((_,i)=>i%4==0).Min();
            report.Add($"Minimum after 3 s recovery={minimum:F4}");
            Check(minimum>.9f,"Fog failed to recover");
            cube.transform.position-=Vector3.up*5;
            Step();
            Check(Read(p.StateRT).Where((_,i)=>i%4==0).Min()<.5f,"Re-entry missing");
            processor.enabled=false;
            Step();
            Check(!p.InteractionRT && !UniversalInteractionManager.GetProcessor("mist") &&
                Read(p.StateRT).Where((_,i)=>i%4==0).All(v=>v==1),"Missing processor cleanup");

            // Wind transports the whole field even when there is no interactor.
            r.volumeMode=MistVolumeMode.AABB;
            r.densityTexture=Texture2D.blackTexture;
            r.rotation=0;
            foreach(float speed in new[]{.01f,.1f,1f,3.75f,30f})
            {
                r.speed=speed;
                Reset();
                Mark(1,3);
                Step();
                var field=Read(p.StateRT);
                float flux=field[mid+5*4];
                float expected=Mathf.Min(1,speed/15f)*Mathf.Exp(-1f/30);
                Check(Math.Abs(flux-expected)<Mathf.Max(.000001f,.002f*expected) &&
                    Math.Abs(Sum(field,0)-8*Mathf.Exp(-1f/30))<.01f,"Incorrect donor limit or moving fog budget");
                report.Add($"Wind {speed} m/s, new neighbour {flux:F6}, expected {expected:F6}");
            }
            r.rotation=45;
            r.speed=Mathf.Sqrt(2);
            Reset();
            Mark(1,3);
            Step();
            var diagonal=Read(p.StateRT);
            Check(diagonal[mid+20]>.064f && Math.Abs(diagonal[mid+20]-diagonal[mid+8*n+12])<.001f,
                "Diagonal flow lost one face");
            r.speed=r.rotation=0;
            Reset();
            Mark(1,3);
            var previous=Read(p.StateRT);
            anchor.transform.position=center+Vector3.right*.5f;
            follow.SetValue(p,anchor.transform);
            p.ForceStepSnapshot(0,false);
            var shifted=Read(p.StateRT);
            Check(shifted[mid+8]==1 && shifted[mid+16]==0 && Sum(shifted,0)==Sum(previous,0),
                "Zero-step shift lost the marker");
            follow.SetValue(p,oldFollow);
            p.ForceStepSnapshot(0,false);
            Check(Read(p.StateRT)[mid+16]==1,"Marker failed to shift back");

            // A symmetric marker ahead of the moving body should advance in
            // both directions, then continue only with residual projected air.
            manager.enabled=false;
            group.transform.position=center;
            manager.enabled=true;
            processor.enabled=true;
            (float amount,float distance,float width) Marker(int sign)
            {
                var field=Read(p.StateRT);
                float amount=0, moment=0, width=0;
                for(int i=0;i<n*n;i++)
                {
                    float v=field[i*4];
                    Check(v>=0 && v<=1,"Unbounded fog");
                    amount+=v;
                    moment+=v*sign*(i%n+.5f-n/2)*.5f;
                    width+=v*Mathf.Abs(i/n+.5f-n/2)*.5f;
                }
                return (amount,moment/Mathf.Max(amount,1e-6f),width/Mathf.Max(amount,1e-6f));
            }
            foreach(float speed in new[]{.01f,.1f,1f})
            {
                cube.transform.position=center;
                Reset();
                Mark(1,2);
                cube.transform.position+=Vector3.right*(speed/30);
                Step();
                var slow=Marker(1);
                report.Add($"Body {speed} m/s, one-step tracer shift {slow.distance-1.5f:F6} m");
                Check(slow.amount>7.5f && Math.Abs(slow.distance-1.5f)<.05f,
                    "Tiny contact moved a whole cell");
            }
            foreach(int sign in new[]{1,-1})
            {
                cube.transform.position=center;
                Reset();
                Check(Peak(Read(p.StateRT),0)==0,"Nonzero fog over black");
                Mark(sign,3);
                var start=Marker(sign);
                for(int j=0;j<8;j++)
                {
                    cube.transform.position+=Vector3.right*(sign*.125f);
                    Step();
                }
                var stop=Marker(sign);
                Step(6);
                Still(Input());
                var end=Marker(sign);
                report.Add($"X{sign:+0;-0} centre {start.distance:F4} -> {stop.distance:F4} -> {end.distance:F4} m, lateral {start.width:F4} -> {end.width:F4}, amount {end.amount:F3}");
                Check(stop.distance>start.distance+.05f && end.distance>stop.distance && end.width>start.width && end.amount>1,
                    "No directional transport, lateral deflection or residual flow");
            }
        }
        finally
        {
            follow.SetValue(p,oldFollow);
            r.flowEnabled=false;
            p.ForceStepSnapshot(0,false);
            Object.DestroyImmediate(source);
            Object.DestroyImmediate(view);
            Object.DestroyImmediate(group);
            RenderTexture.active=current;
            RenderTexture.ReleaseTemporary(target);
            Object.DestroyImmediate(pixels);
            JsonUtility.FromJsonOverwrite(saved,r);
            p.ForceStepSnapshot(0,false);
            File.WriteAllLines(root+"result.txt",report);
        }
        Check(JsonUtility.ToJson(r)==saved && dirty==p.gameObject.scene.isDirty,"Settings not restored");
        return report;
    }
}
