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
            Check(occupied<-.7f && Math.Abs(Read(p.StateRT)[mid]-occupied)<.001f,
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
            var rhs=(RenderTexture)typeof(MistFieldProvider).GetField("_divergence",
                BindingFlags.Instance|BindingFlags.NonPublic).GetValue(p);
            Check(a[mid-16]<-3.7f && a[mid+16]>3.7f && Read(rhs)[mid]==-1,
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
            // With gain 5 the footprint spans several cells. A solid column
            // immediately west of the body must interrupt that expansion.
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
                Check(blocked[mid]==0 && blocked[mid+4]==0 && blocked[mid+8]<-.9f && blocked[mid+28]<-.3f,
                    "Wide AABB wake crossed a solid wall or failed to expand on the open side");
                r.interaction=1;
                cube.transform.position=center+Vector3.right*4;
                Reset();
                Graphics.CopyTexture(wall,p.ObstacleHeightRT);
                for(int j=0;j<16;j++)
                {
                    cube.transform.position-=Vector3.right*.125f;
                    Step();
                }
                Step(12);
                blocked=Read(p.StateRT);
                Check(blocked.Where((_,i)=>i%4==0 && (i/4)%n<=n/2+1).All(x=>x==0),
                    "Moving pile leaked through a solid column");
            }
            finally { Object.DestroyImmediate(wall); }
            var oldRT=p.DisplacementRT;
            r.interaction=0;
            p.ForceStepSnapshot(0,false);
            Check(!p.InteractionRT && p.DisplacementRT==oldRT,"Zero gain reset unrelated state");
            var cleared=Read(p.StateRT);
            Check(Peak(cleared,0)==0 && Peak(cleared,1)==0,"Zero gain retained wake");
            report.Add("Static obstacle exclusion and zero-gain resource release passed.");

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
            // A constant texture cannot reveal a UV warp. Measure the actual wake
            // behind the trailing face, its rim and its recovery in open air.
            r.densityTexture=null;
            var uniform=Sweep(0,"uniformOff");
            var swept=Sweep(1,"uniformOn");
            int trail=mid+(-4*n-17)*4;
            var wake=Read(p.StateRT);
            float rim=wake.Where((_,i)=>i%4==0).Max();
            int pixelsChanged=uniform.Where((pixel,i)=>Math.Abs(pixel.g-swept[i].g)>5).Count();
            report.Add($"Uniform Mesh wake low/high={wake[trail]:F3}/{wake[trail+1]:F3}, rim={rim:F3}, changed green >5={pixelsChanged}");
            Check(Input()[trail+2]==0 && wake[trail]<-.4f && wake[trail+1]<-.2f && rim>.05f && pixelsChanged>1000,
                "Expected visible clearing outside the body and a denser edge");
            // Follow excess in world space after the body stops. A bright
            // border tied to the footprint cannot pass this check.
            (float amount,float distance) Front(int sign)
            {
                float mass=0, moment=0;
                var field=Read(p.StateRT);
                for(int z=-6;z<6;z++)
                for(int x=-14;x<14;x++)
                {
                    float d=sign*(contact.x+(x+.5f)*.5f-cube.transform.position.x);
                    if(d<.75f) continue;
                    float excess=Mathf.Max(0,field[mid+((z-4)*n-14+x)*4]);
                    mass+=excess;
                    moment+=excess*d;
                }
                return (mass,moment/Mathf.Max(mass,1e-5f));
            }
            foreach(int sign in new[]{1,-1})
            {
                if(sign<0)
                {
                    cube.transform.position=contact+Vector3.right*3;
                    Reset();
                    for(int j=0;j<30;j++)
                    {
                        cube.transform.position-=Vector3.right*.125f;
                        Step();
                    }
                }
                var start=Front(sign);
                var rear=Front(-sign);
                Step(15);
                Still(Input());
                var end=Front(sign);
                report.Add($"X{sign:+0;-0} front/rear={start.amount:F3}/{rear.amount:F3}, after stop={end.amount:F3}, distance {start.distance:F3} -> {end.distance:F3} m");
                Check(start.amount>1 && start.amount>rear.amount && end.amount>.25f &&
                    end.distance>start.distance+.4f,"No directional pile continuing past stop");
                Step(90);
                float remaining=Front(sign).amount;
                report.Add($"Front after 3 further seconds at rest={remaining:F4}");
                Check(remaining<end.amount*.05f,"Stationary body accumulated a pile");
            }
            Sweep(1,"beforeLift");
            cube.transform.position+=Vector3.up*5;
            Step(90);
            float residual=Peak(Read(p.StateRT),0);
            report.Add($"Peak low-layer deviation 3 s after exit={residual:F4}");
            Check(residual<.1f,"Wake failed to recover");
            cube.transform.position-=Vector3.up*5;
            Step();
            Check(Peak(Read(p.StateRT),0)>.5f,"Re-entry missing");
            processor.enabled=false;
            Step();
            Check(!p.InteractionRT && !UniversalInteractionManager.GetProcessor("mist") &&
                Peak(Read(p.StateRT),0)==0,"Missing processor cleanup");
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
