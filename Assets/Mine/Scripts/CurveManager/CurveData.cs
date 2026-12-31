using UnityEngine;
using System;
using System.Collections.Generic;

namespace Mine.Curves
{
    /// <summary>Portable local splines with resolved knots, independent of any generator.</summary>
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
        [SerializeField, HideInInspector] private string _id = Guid.NewGuid().ToString("N");
        public string Id => _id;
        internal void AssignNewId() => _id = Guid.NewGuid().ToString("N");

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
            return copy;
        }
    }
}
