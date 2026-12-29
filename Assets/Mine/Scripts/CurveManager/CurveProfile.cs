using UnityEngine;
using System;
using System.Collections.Generic;

namespace Mine.Curves
{
    public enum CurveAlignment { Follow, Level, Fixed }

    /// <summary>Placement in the curve's local frame, shared by profiles and instances.</summary>
    [Serializable]
    public class CurvePlacement
    {
        public string Name = "Layer";
        public Material Material;
        [Range(0, 1)] public float TrimStart;
        [Range(0, 1)] public float TrimEnd;
        public CurveAlignment Alignment;
        public Vector3 Offset;
        public Vector3 Rotation;
        public Vector3 Scale = Vector3.one;

        public float Start => Mathf.Clamp01(TrimStart);
        public float End => 1f - Mathf.Clamp01(TrimEnd);
        public float Fraction(float t) => Mathf.Lerp(Start, End, t);

        public Matrix4x4 Matrix(CurveSample sample)
        {
            var rotation = sample.Rotation;
            if (Alignment == CurveAlignment.Fixed) rotation = Quaternion.identity;
            if (Alignment == CurveAlignment.Level)
            {
                var flat = Vector3.ProjectOnPlane(sample.Tangent, Vector3.up);
                rotation = flat.sqrMagnitude > 1e-8f ? Quaternion.LookRotation(flat) : Quaternion.identity;
            }
            return Matrix4x4.TRS(sample.Position + rotation * (Offset * sample.Radius),
                rotation * Quaternion.Euler(Rotation), Scale * sample.Radius);
        }

        internal CurvePlacement Snapshot() => (CurvePlacement)MemberwiseClone();

        internal virtual bool SameGeometry(CurvePlacement other) =>
            Start == other.Start && End == other.End && Alignment == other.Alignment &&
            Offset == other.Offset && Rotation == other.Rotation && Scale == other.Scale;
    }

    /// <summary>A reusable generator preset. Invalidate after editing layers from code.</summary>
    public abstract class CurveProfile : ScriptableObject
    {
        public abstract IReadOnlyList<CurvePlacement> Layers { get; }
        public int Version { get; private set; }
        public void Invalidate() => Version++;
        protected void OnValidate() => Invalidate();
    }
}
