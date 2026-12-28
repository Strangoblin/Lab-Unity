using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Mine.Fields;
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
        var p = (MistFieldProvider)FieldManager.GetProvider("Mist");
        Check(!Application.isPlaying && p && p.LocalReady, "Open MistDemo with Local Fog enabled in Edit Mode");
        var r = p.RenderSettings;
        var saved = JsonUtility.ToJson(r);
        bool dirty = p.gameObject.scene.isDirty;
        int n = p.Resolution, mid = n/2;
        var center = new Vector2(p.PublishedCenter.x,p.PublishedCenter.z);
        var size = new Vector2(p.Size.x,p.Size.z);
        float dx = size.x/n, dz = size.y/n;
        Check(n == 128 && Mathf.Abs(dx-.5f)<1e-5f && Mathf.Abs(dz-.5f)<1e-5f,
            "Flux benchmark requires MistDemo reference grid (128 cells, 64 x 64 m)");
        var map = new Texture2D(n,n,TextureFormat.RFloat,false,true);
        var tops = new Texture2D(n,n,TextureFormat.RFloat,false,true);
        var rates = new float[n*n];
        var divergence = typeof(MistFieldProvider).GetField("_divergence",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var root = "tmp/sessions/" + DateTime.Now.ToString("yyyy-MM-dd") + "-mist-source-" +
            Guid.NewGuid().ToString("N").Substring(0,8) + "/output/";
        Directory.CreateDirectory(root);
        var report = new List<string>{root};
        void Reset(float obstacle = 0)
        {
            r.flowEnabled = false;
            p.ForceStepSnapshot(0,false);
            r.flowEnabled = true;
            r.obstacle = obstacle;
            p.ForceStepSnapshot(0,false);
            Array.Clear(rates,0,rates.Length);
        }
        void Bind()
        {
            map.SetPixelData(rates,0);
            map.Apply(false);
            p.SetTargetDivergence(map,center,size);
        }
        void Step(int count)
        {
            for (int j=0; j<count; j++) p.ForceStepSnapshot(1f/30);
        }
        float Div(float[] v,int x,int z)
        {
            int i = 4*(z*n+x);
            return (v[i]-v[i-4])/dx + (v[i+1]-v[i+1-4*n])/dz;
        }
        double Flux(float[] v)
        {
            double total = 0;
            for (int j=1;j<n-1;j++)
            {
                total += (v[4*(j*n+n-2)]-v[4*j*n])*dz;
                total += (v[4*((n-2)*n+j)+1]-v[4*j+1])*dx;
            }
            return total;
        }
        void Save(string label,float[] v)
        {
            using var writer = new BinaryWriter(File.Create(root+label+".bin"));
            writer.Write(n);
            writer.Write(dx);
            writer.Write(dz);
            for (int i=0;i<n*n;i++) { writer.Write(v[i*4]); writer.Write(v[i*4+1]); }
        }
        try
        {
            r.interaction = 0;
            r.densityTexture = null;
            r.flowMap = null;
            r.speed = r.slopeWeight = r.flowStrength = 0;
            r.volumeMode = MistVolumeMode.Mesh;
            Reset();
            p.PushFlow(center,new Vector2(8,0),2);
            Step(4);
            var baseline = Read(p.VelocityRT);
            Reset();
            Bind();
            p.PushFlow(center,new Vector2(8,0),2);
            Step(4);
            Check(baseline.SequenceEqual(Read(p.VelocityRT)), "Zero target changed impulse");
            report.Add("Zero map and unbound pulse matched exactly.");

            // Integrated divergence and flux have units m²/s in this horizontal solver.
            foreach (int sign in new[]{1,-1,0})
            {
                Reset();
                int a = sign == 0 ? mid-4 : mid, b = mid+4;
                rates[mid*n+a] = sign == -1 ? -1 : 1;
                if (sign == 0) rates[mid*n+b] = -1;
                Bind();
                Step(1);
                float[] v = Read(p.VelocityRT);
                float first = Div(v,a,mid);
                float density = Read(p.StateRT)[(mid*n+a)*4];
                Check(sign == -1 ? density == 1 : density > .95f && density < .99f,
                    "Expected clean-air dilution at the source and no pile at the sink");
                Check(first * rates[mid*n+a] > .5f, "Wrong initial divergence "+first);
                Step(59);
                v = Read(p.VelocityRT);
                double early = Flux(v)/(dx*dz);
                Save(sign==1 ? "source" : sign==-1 ? "sink" : "pair",v);
                Step(180);
                v = Read(p.VelocityRT);
                double flux = Flux(v)/(dx*dz);
                float local = Div(v,a,mid);
                report.Add($"sign={sign} div first/steady={first:F4}/{local:F4}, flux per cell area 2s/8s={early:F4}/{flux:F4}");
                Check(Math.Abs(local - rates[mid*n+a]) < .06f, "Steady source mismatch "+local);
                if (sign == 0) Check(Math.Abs(Div(v,b,mid)+1)<.06, "Unbalanced pair");
                Check(Math.Abs(flux-sign)<.01, "Boundary flux mismatch "+flux);
                p.SetTargetDivergence(null);
                Step(60);
                Check(Math.Abs(Div(Read(p.VelocityRT),a,mid))<.02, "Stale source after unbind");
            }

            // A small off-centre rectangular emitter is fixed in world XZ, outside is zero.
            Reset();
            Array.Fill(rates,1f);
            Bind();
            p.SetTargetDivergence(map,center+new Vector2(6*dx,-4*dz),new Vector2(4*dx,2*dz));
            Step(1);
            var rectangle = Read((RenderTexture)divergence.GetValue(p));
            for (int j=0; j<n; j++) for (int i=0; i<n; i++)
            {
                bool inside = i>=mid+4 && i<mid+8 && j>=mid-5 && j<mid-3;
                Check(rectangle[4*(j*n+i)]==(inside ? -1 : 0),"World rectangle mismatch");
            }
            report.Add("Off-centre 4 x 2 target mapped exactly, no edge bleed.");

            // Two sealed pockets with opposite nonzero means, a solid and an open source.
            r.volumeMode = MistVolumeMode.AABB;
            Reset(1);
            var heights = Enumerable.Repeat(p.PublishedCenter.y-p.Size.y,n*n).ToArray();
            for (int z=-5;z<=5;z++) for (int x=-10;x<=10;x++)
            {
                int k = (mid+z)*n+mid+x;
                if (Math.Abs(z)==5 || x%10==0) heights[k] = p.PublishedCenter.y+p.Size.y;
            }
            int isolated = (mid+10)*n+mid;
            foreach (int offset in new[]{-1,1,-n,n}) heights[isolated+offset]=p.PublishedCenter.y+p.Size.y;
            tops.SetPixelData(heights,0);
            tops.Apply(false);
            Graphics.CopyTexture(tops,p.ObstacleHeightRT);
            int c = mid*n+mid;
            rates[c-5] = 1;
            rates[c+5] = -1;
            rates[c] = 1;
            rates[c+14] = 1;
            rates[isolated] = .3f;
            Bind();
            Step(1);
            var rhs = Read((RenderTexture)divergence.GetValue(p));
            double left=0,right=0;
            for (int z=-4;z<=4;z++) for (int x=1;x<=9;x++)
            {
                left += rhs[4*(c+z*n-x)];
                right += rhs[4*(c+z*n+x)];
            }
            Check(Math.Abs(left)<.002 && Math.Abs(right)<.002 && rhs[4*c]==0 &&
                rhs[4*(c-5)]<-.95 && rhs[4*(c+5)]>.95 && rhs[4*(c+14)]==-1,
                $"Region balance failed {left}/{right}, wall={rhs[4*c]}, open={rhs[4*(c+14)]}");
            Step(59);
            var field = Read(p.VelocityRT);
            Save("closed",field);
            Check(Read(p.PressureRT)[4*isolated]==0, "Pressure drift in isolated cell");
            for(int z=-4;z<=4;z++)
                Check(field[4*(c+z*n-1)]==0 && field[4*(c+z*n)]==0, "Leaking wall");
            report.Add($"Sealed RHS sums={left:F5}/{right:F5}, solid=0, open=-1, no wall flux or isolated pressure drift");
            // At half strength the wall is permeable and the two pockets connect to the border.
            Reset(.5f);
            Graphics.CopyTexture(tops,p.ObstacleHeightRT);
            rates[c] = 1;
            rates[c-5] = 1;
            Bind();
            Step(1);
            rhs = Read((RenderTexture)divergence.GetValue(p));
            Check(rhs[4*c]==-.5f && rhs[4*(c-5)]==-1, "Partial opening misapplied");
            report.Add("Half obstacle accepted half the target, adjacent cells stayed open.");
            Reset();
            Step(2);
            Check(Read(p.VelocityRT).Where((_,i)=>i%4<2).All(x=>x==0), "Target survived flow disable");
        }
        finally
        {
            p.SetTargetDivergence(null);
            r.flowEnabled = false;
            p.ForceStepSnapshot(0,false);
            JsonUtility.FromJsonOverwrite(saved,r);
            p.ForceStepSnapshot(0,false);
            Object.DestroyImmediate(map);
            Object.DestroyImmediate(tops);
            File.WriteAllLines(root+"result.txt",report);
        }
        Check(JsonUtility.ToJson(r)==saved && dirty==p.gameObject.scene.isDirty,"Settings not restored");
        return report;
    }
}
