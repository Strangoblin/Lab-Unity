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

    static Mesh DemoMesh(string name)
    {
        foreach (var asset in AssetDatabase.LoadAllAssetsAtPath("Assets/Mine/Scripts/SSVGIManager/Demo/SSVGI.asset"))
            if (asset is Mesh mesh && mesh.name == name) return mesh;
        throw new InvalidOperationException("Missing demo mesh " + name);
    }

    static bool SamePositions(VGIPointLayout a, VGIPointLayout b)
    {
        if (a.positions.Length != b.positions.Length) return false;
        for (int i = 0; i < a.positions.Length; i++)
            if ((a.positions[i] - b.positions[i]).sqrMagnitude > 1e-10f) return false;
        return true;
    }

    public static object Main()
    {
        var plane = DemoMesh("Plane A");
        var baseSettings = new SurfaceBakePipeline.Settings
        {
            sampling = SurfaceBakePipeline.BaseSampling.Chord, spacing = .18f, budget = 64,
            processFields = false, fields = new SurfacePointBaker.FieldSettings { evaluatorSamples = 512, evaluatorRays = 8 }
        };
        var baseResult = SurfaceBakePipeline.Bake(plane, Vector3.one, "Plane A", baseSettings);
        Check(baseResult.layout.positions.Length == 64, "Chord budget count");
        Check(baseResult.layout.cells > 0 && baseResult.layout.table.Length > baseResult.layout.cells, "Query table");
        Check(baseResult.baselineSamples != null && baseResult.baselineSamples.All(m => m.live > 0), "Base coverage");

        var identity = baseSettings.Clone();
        identity.processFields = true;
        identity.fields.geometry = identity.fields.visibility = identity.fields.evaluation = false;
        var identityResult = SurfaceBakePipeline.Bake(plane, Vector3.one, "Plane A", identity);
        Check(SamePositions(baseResult.layout, identityResult.layout), "Constant field changed points");
        Check(baseResult.layout.table.SequenceEqual(identityResult.layout.table), "Constant field changed table");

        var fold = DemoMesh("Fold");
        var fieldSettings = new SurfaceBakePipeline.Settings
        {
            sampling = SurfaceBakePipeline.BaseSampling.Chord, spacing = .18f, budget = 136,
            processFields = true,
            fields = new SurfacePointBaker.FieldSettings
            {
                evaluatorSamples = 512, evaluatorRays = 16, passes = 1
            }
        };
        var fieldResult = SurfaceBakePipeline.Bake(fold, Vector3.one, "Fold", fieldSettings);
        Check(fieldResult.summary != null && fieldResult.summary.emptyCells == 0, "Field layout has empty cells");
        Check(fieldResult.processedSamples != null && fieldResult.processedSamples.All(m => m.live > 0), "Field coverage");
        Check(!SamePositions(fieldResult.baseline, fieldResult.layout), "Fields did not influence placement");
        var uv = new System.Collections.Generic.List<Vector4>();
        fieldResult.layout.mesh.GetUVs(3, uv);
        Check(uv.Count == fieldResult.layout.mesh.vertexCount, "TEXCOORD3 count");

        var left = DemoMesh("Left");
        var leftSettings = new SurfaceBakePipeline.Settings
        {
            sampling = SurfaceBakePipeline.BaseSampling.Chord, spacing = .18f, budget = 0,
            processFields = false, fields = new SurfacePointBaker.FieldSettings { evaluatorSamples = 256, evaluatorRays = 8 }
        };
        var leftResult = SurfaceBakePipeline.Bake(left, Vector3.one, "Left", leftSettings);
        Check(leftResult.layout.patches == 6 && leftResult.layout.positions.Length == 938, "Multi-patch layout");
        Check(leftResult.baselineSamples != null && leftResult.baselineSamples.All(m => m.live > 0), "Multi-patch coverage");

        return "Chord, field identity, Fold fields, multi-patch topology table passed";
    }
}
