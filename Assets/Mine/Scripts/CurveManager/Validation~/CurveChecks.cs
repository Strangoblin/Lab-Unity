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
            var p = new CurvePath(path, go.transform);
            Check(Vector3.Distance(p.InstanceSample(2, 5).Position, Vector3.right * 5) < 0.001f, "unequal spans");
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
                Check(Vector3.Distance(p.InstanceSample(3, 4).Position, Vector3.back) < 0.001f, "no repeated end");
            }
            Check(Mathf.Abs(p.Length - 4 * Mathf.Sqrt(2)) < 0.001f, "closing length");
            var layer = new CurveLayer { TrimStart = 0.25f, TrimEnd = 0.25f };
            loop.Layers.Add(layer);
            Check(Vector3.Distance(p.InstanceSample(0, 3, layer).Position, Vector3.forward) < 0.001f &&
                Vector3.Distance(p.InstanceSample(2, 3, layer).Position, Vector3.back) < 0.001f, "trimmed ends");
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
            layer.TrimStart = 0;
            Check(data.Splines[1].Layers[0].TrimStart == 0.25f, "layer snapshot independent");
            group.GetChild(1).localPosition += Vector3.right;
            Check(!vertical.Matches(objects, go.transform), "live movement");
            Check(!data.Splines[2].ControlParent && data.Splines[2].Knots[1].Position == Vector3.up, "snapshot independent");
            manager.Splines.Clear();
            manager.Append(data);
            Check(manager.Paths.Count == 3 && manager.Paths[2].Length > 1.99f, "round trip");
            var legacy = AssetDatabase.LoadAssetAtPath<CurveAsset>("Assets/Data/Curves/HeartCurve.asset");
            manager.Append(legacy);
            Check(manager.Paths.Count == 4 && manager.Paths[3].Valid, "legacy import");
            var zero = new CurveSpline { Knots = { new CurveKnot(Vector3.one), new CurveKnot(Vector3.one) } };
            Check(!new CurvePath(zero, go.transform).Valid, "degenerate");
            return "PASS - spacing, roll, radius, 3 loop types, vertical, live controls, snapshot, legacy, zero length";
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(data);
            UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
        }
    }
}
