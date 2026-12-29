using UnityEngine;
using System;
using System.Collections.Generic;

namespace Mine.Curves
{
    public enum CurveDistribution { Count, Spacing, ControlPoints }

    [Serializable]
    public sealed class CurveInstanceLayer : CurvePlacement
    {
        public Mesh Mesh;
        public CurveDistribution Distribution = CurveDistribution.Spacing;
        [Min(1)] public int Count = 16;
        [Min(0.001f)] public float Spacing = 1;

        internal override bool SameGeometry(CurvePlacement other) =>
            other is CurveInstanceLayer layer && base.SameGeometry(layer) &&
            Distribution == layer.Distribution && Count == layer.Count && Spacing == layer.Spacing;

        public int GetCount(CurvePath path, out int first)
        {
            first = 0;
            if (!path.Valid || Start >= End) return 0;
            if (Distribution == CurveDistribution.Count) return Mathf.Clamp(Count, 1, 65535);
            float min = Start * path.Length, max = End * path.Length;
            if (Distribution == CurveDistribution.ControlPoints)
            {
                while (first < path.KnotCount && path.KnotDistance(first) < min) first++;
                int last = path.KnotCount;
                while (last > first && path.KnotDistance(last - 1) > max) last--;
                return last - first;
            }
            float intervals = Mathf.Min(65535, (max - min) / Mathf.Max(0.001f, Spacing));
            bool cyclic = path.Loop && Start == 0 && End == 1;
            int count = cyclic ? Mathf.CeilToInt(intervals - 1e-5f) : Mathf.FloorToInt(intervals + 1e-5f) + 1;
            return Mathf.Clamp(count, 1, 65535);
        }

        public CurveSample Sample(CurvePath path, int index, int count, int first = 0)
        {
            if (Distribution == CurveDistribution.ControlPoints)
                return path.SampleByDistance(path.KnotDistance(first + index));
            if (Distribution == CurveDistribution.Spacing)
                return path.SampleByDistance(Start * path.Length + index * Mathf.Max(0.001f, Spacing));
            bool cyclic = path.Loop && Start == 0 && End == 1;
            float t = (float)index / Mathf.Max(1, cyclic ? count : count - 1);
            return path.Sample(Fraction(t));
        }
    }

    /// <summary>Rules shared by any number of spline instance generators.</summary>
    [CreateAssetMenu(menuName = "Mine/Curve/Instance Profile")]
    public sealed class CurveInstanceProfile : CurveProfile
    {
        public List<CurveInstanceLayer> Instances = new();
        public override IReadOnlyList<CurvePlacement> Layers => Instances;
    }
}
