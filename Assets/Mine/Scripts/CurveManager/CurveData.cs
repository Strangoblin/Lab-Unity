using UnityEngine;
using System;
using System.Collections.Generic;

namespace Mine.Curves
{
    /// <summary>Portable local splines with resolved knots and no scene dependencies.</summary>
    [CreateAssetMenu(menuName = "Mine/Curve Data")]
    public sealed class CurveData : ScriptableObject
    {
        public List<CurveSpline> Splines = new();
    }

    [Serializable]
    public struct CurveKnot
    {
        public Vector3 Position;
        public float Tilt;
        [Min(0)] public float Radius;

        public CurveKnot(Vector3 position, float tilt = 0, float radius = 1)
        {
            Position = position;
            Tilt = tilt;
            Radius = radius;
        }
    }

    public enum CurveFrame { Transport, Upright }
    public enum CurveAlignment { Follow, Level, Fixed }

    /// <summary>A profile swept along the path or a set of equidistant mesh instances.</summary>
    [Serializable]
    public sealed class CurveLayer
    {
        public string Name = "Instances";
        public Material Material;
        public bool Sweep;
        [Range(0, 1)] public float TrimStart;
        [Range(0, 1)] public float TrimEnd;
        public Mesh Mesh;
        [Min(1)] public int Count = 16;
        public CurveAlignment Alignment;
        public Vector3 Offset;
        public Vector3 Rotation;
        public Vector3 Scale = Vector3.one;

        public float Start => Mathf.Clamp01(TrimStart);
        public float End => 1f - Mathf.Clamp01(TrimEnd);
        public float Fraction(float t) => Mathf.Lerp(Start, End, t);
    }

    /// <summary>Each optional control parent contributes one ordered chain of direct children.</summary>
    [Serializable]
    public sealed class CurveSpline
    {
        public string Name = "Spline";
        public Transform ControlParent;
        public CurveAsset.CurveType Type;
        public CurveAsset.CurveDimension Dimension;
        public bool Loop;
        public CurveFrame Frame;
        [Tooltip("Total additional roll in degrees over the entire path.")]
        public float Twist;
        public List<CurveKnot> Knots = new();
        public List<CurveLayer> Layers = new();

        public int Count => ControlParent ? ControlParent.childCount : Knots.Count;

        public CurveKnot ReadKnot(Transform owner, int index)
        {
            if (!ControlParent) return Knots[index];
            var child = ControlParent.GetChild(index);
            return new CurveKnot(owner.InverseTransformPoint(child.position),
                Mathf.DeltaAngle(0, child.localEulerAngles.z), Mathf.Abs(child.localScale.x));
        }

        public CurveSpline Snapshot(Transform owner)
        {
            var copy = (CurveSpline)MemberwiseClone();
            copy.ControlParent = null;
            copy.Knots = new List<CurveKnot>(Count);
            for (int i = 0; i < Count; i++) copy.Knots.Add(ReadKnot(owner, i));
            copy.Layers = new List<CurveLayer>();
            foreach (var layer in Layers)
                copy.Layers.Add(new CurveLayer
                {
                    Name = layer.Name, Material = layer.Material, Mesh = layer.Mesh,
                    Sweep = layer.Sweep, Count = layer.Count, Alignment = layer.Alignment,
                    TrimStart = layer.TrimStart, TrimEnd = layer.TrimEnd,
                    Offset = layer.Offset, Rotation = layer.Rotation, Scale = layer.Scale
                });
            return copy;
        }
    }
}
