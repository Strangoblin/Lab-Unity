using System;
using System.Linq;
using Mine.SSVGI;
using Mine.SSVGI.Editor;
using UnityEditor;
using UnityEngine;

public static class Script
{
    static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    public static object Main()
    {
        var layouts=AssetDatabase.LoadAllAssetsAtPath("Assets/Mine/Scripts/SSVGIManager/Demo/SSVGI.asset").OfType<VGIPointLayout>().ToArray();
        Check(layouts.Length==8,"Expected the fixed demo");
        var a=layouts.Single(l=>l.mesh.name=="Plane A");
        var b=layouts.Single(l=>l.mesh.name=="Plane B");
        // Independent dense XY raster from SurfacePoints.cs, 540 x 720 per plane.
        void Plane(VGIPointLayout layout, float ramp, float step)
        {
            var e=new SurfaceEvaluator(layout,8192,16);
            Check(Math.Abs(e.Area-3.24)<1e-5,"Plane area");
            var data=e.Evaluate();
            Check(data.All(m=>m.live>0 && m.constant<1e-5f && m.sh<1e-5f &&
                m.effective>=.9999f && m.effective<=m.live+.0001f && m.peak<=1.0001f &&
                m.peak*m.effective>=.9999f && m.offset<layout.radius),"Support, normalization or SH");
            Check(Math.Abs(data.Average(m=>m.rampX)-ramp)<.00025,"Ramp mismatch");
            Check(Math.Abs(data.Average(m=>m.step)-step)<.001,"Step mismatch");
            Check(data.All(m=>Math.Abs(m.offset-new Vector2(m.rampX*1.62f,m.rampY*2).magnitude)<2e-6f),
                "Centroid/gradient identity");
            var mask=Enumerable.Repeat(true,layout.positions.Length).ToArray();
            var none=e.Evaluate(mask);
            Check(none.All(m=>m.live==0 && m.covered>0 && m.constant==1 && m.peak==0),"Missing support");
            mask[0]=false;
            var one=e.Evaluate(mask).Where(m=>m.live>0).ToArray();
            Check(one.Length>0 && one.All(m=>m.effective==1 && m.peak==1),"Single contributor");
        }
        // 当前 Demo 布局已替换为 2026-12-24 的场处理烘焙结果。
        Plane(a,.004912f,.058241f);
        Plane(b,.004673f,.059788f);

        var broken=UnityEngine.Object.Instantiate(a);
        try
        {
            broken.radius=.01f;
            Check(new SurfaceEvaluator(broken,512,8).Evaluate().Any(m=>m.covered==0),
                "Failed to detect sparse support");
            broken.table[0]=int.MaxValue;
            bool rejected=false;
            try { new SurfaceEvaluator(broken,512,8); }
            catch (ArgumentException) { rejected=true; }
            Check(rejected,"Corrupt list accepted");
        }
        finally { UnityEngine.Object.DestroyImmediate(broken); }
        return "Plane A/B · Balanced · area, ramp, step, moments, SH, missing/single, holes and corrupt table passed";
    }
}
