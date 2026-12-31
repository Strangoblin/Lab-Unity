using UnityEngine;
using UnityEditor;
using Mine.Curves;
using System;

/// <summary>Run with unityctl script execute. All fixtures live in a preview scene.</summary>
public class Script
{
    private static void Check(bool value, string name)
    {
        if (!value) throw new InvalidOperationException(name);
    }

    private static void CheckOutputs(CurveManager source, CurveData saved)
    {
        var profile = ScriptableObject.CreateInstance<CurveInstanceProfile>();
        var sections = ScriptableObject.CreateInstance<CurveMeshProfile>();
        try
        {
            var target = new GameObject("External output");
            target.transform.SetParent(source.transform, false);
            var instances = target.AddComponent<CurveInstanceManager>();
            var mesh = source.gameObject.AddComponent<CurveMeshManager>();
            string folder = "Assets/Mine/Scripts/CurveManager/Demo/";
            var layer = new CurveInstanceLayer
            {
                Mesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx"),
                Material = AssetDatabase.LoadAssetAtPath<Material>(folder + "Brass.mat"),
                Distribution = CurveDistribution.Count, Count = 5
            };
            profile.Instances.Add(layer);
            sections.Sections.Add(new CurvePlacement { Material = layer.Material });
            instances.Bind(source, profile);
            mesh.Bind(source, sections);
            Check(instances.GeneratedCount == 15 && mesh.GeneratedCount == 3, "shared source");
            int builds = instances.BuildCount;
            var stable = source.Paths[0];
            var positions = source.Paths[1].Positions;
            source.Splines[1].Twist += 10;
            source.Rebuild();
            instances.Refresh();
            mesh.Refresh();
            Check(instances.BuildCount == builds + 1 && source.Paths[0] == stable &&
                ReferenceEquals(positions, source.Paths[1].Positions), "only changed path rebuilt, bake reused");
            int meshBuilds = mesh.BuildCount;
            layer.Count = 8;
            profile.Invalidate();
            instances.Refresh();
            mesh.Refresh();
            Check(instances.GeneratedCount == 24 && mesh.BuildCount == meshBuilds, "independent rule changes");
            builds = instances.BuildCount;
            layer.Material = AssetDatabase.LoadAssetAtPath<Material>(folder + "Lagoon.mat");
            profile.Invalidate();
            source.Splines.Reverse();
            source.Rebuild();
            instances.Refresh();
            Check(instances.BuildCount == builds && source.Paths[2] == stable, "material and reorder reuse");
            var stroke = new CurveSpline { Knots = { new CurveKnot(Vector3.zero), new CurveKnot(Vector3.right) } };
            source.SetPreview(stroke);
            instances.Refresh();
            mesh.Refresh();
            source.SaveTo(saved);
            Check(instances.GeneratedCount == 32 && mesh.GeneratedCount == 4 && saved.Splines.Count == 3,
                "preview visible and excluded from save");
            source.SetPreview(null);
            instances.Refresh();
            mesh.Refresh();
            Check(instances.GeneratedCount == 24 && mesh.GeneratedCount == 3, "cancel preview");
            instances.enabled = false;
            Check(instances.GeneratedCount == 0 && mesh.GeneratedCount == 3, "independent disable");
            instances.enabled = true;
            Check(instances.GeneratedCount == 24, "reenable");
            instances.enabled = mesh.enabled = false;
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(profile);
            UnityEngine.Object.DestroyImmediate(sections);
        }
    }

    public static object Main()
    {
        var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
        var data = ScriptableObject.CreateInstance<CurveData>();
        try
        {
            var go = new GameObject("curve checks");
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);
            go.transform.position = new Vector3(2, 3, 4);
            var manager = go.AddComponent<CurveManager>();
            var path = new CurveSpline { Type = CurveAsset.CurveType.Polyline };
            path.Knots.Add(new CurveKnot(Vector3.zero));
            path.Knots.Add(new CurveKnot(Vector3.right, 0, 1));
            path.Knots.Add(new CurveKnot(10 * Vector3.right, 90, 3));
            manager.Splines.Add(path);
            var rule = new CurveInstanceLayer { Distribution = CurveDistribution.Count };
            var p = new CurvePath(path, go.transform);
            Check(Vector3.Distance(rule.Sample(p, 2, 5).Position, Vector3.right * 5) < 0.001f, "unequal spans");
            var mid = p.Sample(0.55f);
            Check(Mathf.Abs(mid.Radius - 2) < 0.001f && Mathf.Abs((mid.Rotation * Vector3.up).y - 0.7071f) < 0.001f, "tilt/radius");
            Check(p.Sample(1).Position == Vector3.right * 10, "open end");

            var loop = new CurveSpline { Loop = true, Twist = 180 };
            foreach (var v in new[] { Vector3.right, Vector3.forward, Vector3.left, Vector3.back })
                loop.Knots.Add(new CurveKnot(v));
            manager.Splines.Add(loop);
            foreach (CurveAsset.CurveType type in Enum.GetValues(typeof(CurveAsset.CurveType)))
            {
                loop.Type = type;
                p = new CurvePath(loop, go.transform);
                Check(Vector3.Distance(p.Sample(0).Position, p.Sample(1).Position) < 0.001f, "loop seam");
                Check(Vector3.Dot(p.Sample(0).Rotation * Vector3.up, p.Sample(1).Rotation * Vector3.up) < -0.999f, "half twist");
                Check(Vector3.Distance(rule.Sample(p, 3, 4).Position, Vector3.back) < 0.001f, "no repeated end");
            }
            Check(Mathf.Abs(p.Length - 4 * Mathf.Sqrt(2)) < 0.001f, "closing length");
            rule.TrimStart = rule.TrimEnd = 0.25f;
            Check(Vector3.Distance(rule.Sample(p, 0, 3).Position, Vector3.forward) < 0.001f &&
                Vector3.Distance(rule.Sample(p, 2, 3).Position, Vector3.back) < 0.001f, "trimmed ends");
            rule.TrimStart = rule.TrimEnd = 0;
            rule.Distribution = CurveDistribution.Spacing;
            rule.Spacing = p.Length / 4;
            Check(rule.GetCount(p, out _) == 4, "spacing seam");
            var line = manager.Splines[0];
            var straight = new CurvePath(line, go.transform);
            rule.Spacing = 3;
            Check(rule.GetCount(straight, out _) == 4 &&
                Mathf.Abs(rule.Sample(straight, 3, 4).Position.x - 9) < 0.001f, "fixed spacing");
            rule.Distribution = CurveDistribution.ControlPoints;
            Check(rule.GetCount(straight, out int first) == 3 &&
                rule.Sample(straight, 1, 3, first).Position == Vector3.right, "original knots");
            var group = new GameObject("controls").transform;
            group.SetParent(go.transform, false);
            for (int i = 0; i < 3; i++)
            {
                var child = new GameObject().transform;
                child.SetParent(group, false);
                child.localPosition = Vector3.up * i;
            }
            var objects = new CurveSpline { ControlParent = group };
            manager.Splines.Add(objects);
            manager.Rebuild();
            var vertical = manager.Paths[2];
            Check(Vector3.Dot(vertical.Sample(0.5f).Rotation * Vector3.forward, Vector3.up) > 0.999f, "vertical");
            manager.SaveTo(data);
            Check(data.Splines[1].Id == loop.Id, "persistent binding ID");
            group.GetChild(1).localPosition += Vector3.right;
            Check(!vertical.Matches(objects, go.transform), "live movement");
            Check(!data.Splines[2].ControlParent && data.Splines[2].Knots[1].Position == Vector3.up, "snapshot independent");
            manager.Splines.Clear();
            manager.Append(data);
            Check(manager.Paths.Count == 3 && manager.Paths[2].Length > 1.99f, "round trip");
            CheckOutputs(manager, data);
            var legacy = AssetDatabase.LoadAssetAtPath<CurveAsset>("Assets/Data/Curves/HeartCurve.asset");
            manager.Append(legacy);
            Check(manager.Paths.Count == 4 && manager.Paths[3].Valid, "legacy import");
            var zero = new CurveSpline { Knots = { new CurveKnot(Vector3.one), new CurveKnot(Vector3.one) } };
            Check(!new CurvePath(zero, go.transform).Valid, "degenerate");
            return "PASS - spacing, roll, radius, 3 loop types, vertical, live controls, snapshot, legacy, zero length, per-path invalidation, preview isolation, independent outputs";
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(data);
            UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
        }
    }
}
