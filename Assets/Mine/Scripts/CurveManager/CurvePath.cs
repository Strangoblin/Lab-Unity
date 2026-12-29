using UnityEngine;
using System;
using System.Collections.Generic;

namespace Mine.Curves
{
    /// <summary>One local-space sample. Rotation maps +Z to the tangent and +Y to tilted up.</summary>
    public readonly struct CurveSample
    {
        public readonly Vector3 Position;
        public readonly Quaternion Rotation;
        public readonly float Radius;

        public CurveSample(Vector3 position, Quaternion rotation, float radius)
        {
            Position = position;
            Rotation = rotation;
            Radius = radius;
        }

        public Matrix4x4 Instance(CurveLayer layer)
        {
            var rotation = Rotation;
            if (layer.Alignment == CurveAlignment.Fixed) rotation = Quaternion.identity;
            if (layer.Alignment == CurveAlignment.Level)
            {
                var flat = Vector3.ProjectOnPlane(Rotation * Vector3.forward, Vector3.up);
                rotation = flat.sqrMagnitude > 1e-8f ? Quaternion.LookRotation(flat) : Quaternion.identity;
            }
            return Matrix4x4.TRS(Position + rotation * (layer.Offset * Radius),
                rotation * Quaternion.Euler(layer.Rotation), layer.Scale * Radius);
        }
    }

    /// <summary>Arc length lookup with parallel transport, seam correction and unwrapped twist.</summary>
    public sealed class CurvePath
    {
        private const int Steps = 24;
        private const float Epsilon = 1e-5f;
        private readonly CurveBake.Result _bake;
        private readonly Quaternion[] _frames;
        private readonly CurveKnot[] _knots;
        private readonly float _twist;

        public float Length => _bake.totalLength;
        public bool Loop { get; }
        public bool Valid => Length > Epsilon;
        public int Segments => Loop ? _bake.sampleCount : _bake.sampleCount - 1;
        public IReadOnlyList<Vector3> Positions => _bake.positions;

        public CurvePath(CurveSpline spline, Transform owner)
        {
            Loop = spline.Loop;
            _twist = spline.Twist;
            _knots = new CurveKnot[spline.Count];
            var points = new Vector3[_knots.Length];
            for (int i = 0; i < points.Length; i++)
            {
                _knots[i] = spline.ReadKnot(owner, i);
                points[i] = _knots[i].Position;
            }
            if (points.Length < (Loop ? 3 : 2)) return;

            int spans = Loop ? points.Length : points.Length - 1;
            _bake = CurveBake.Bake(points, spline.Type, spline.Dimension, Steps * spans, Loop);
            if (Valid) _frames = BuildFrames(spline.Frame);
        }

        public bool Matches(CurveSpline spline, Transform owner)
        {
            if (_knots.Length != spline.Count) return false;
            for (int i = 0; i < _knots.Length; i++)
            {
                var knot = spline.ReadKnot(owner, i);
                if (knot.Position != _knots[i].Position || knot.Tilt != _knots[i].Tilt ||
                    knot.Radius != _knots[i].Radius) return false;
            }
            return true;
        }

        // ═══════════════════════════════════════════════════════
        //  Distance lookup — the closing span has a virtual end at Length.
        // ═══════════════════════════════════════════════════════
        public CurveSample Sample(float fraction)
        {
            if (!Valid) throw new InvalidOperationException("Spline has no measurable length.");
            float t = Mathf.Clamp01(fraction);
            float distance = t * Length;
            int index = Array.BinarySearch(_bake.arcLengths, distance);
            int a = Mathf.Clamp(index < 0 ? ~index - 1 : index, 0, Segments - 1);
            int b = (a + 1) % _bake.sampleCount;
            float f = Mathf.InverseLerp(_bake.arcLengths[a], b == 0 ? Length : _bake.arcLengths[b], distance);
            var position = Vector3.Lerp(_bake.positions[a], _bake.positions[b], f);
            var basis = Quaternion.Slerp(_frames[a], _frames[a + 1], f);

            int span = a / Steps;
            var start = _knots[span];
            var end = _knots[(span + 1) % _knots.Length];
            float u = (a % Steps + f) / Steps;
            float roll = Mathf.Lerp(start.Tilt, end.Tilt, u) + t * _twist;
            float radius = Mathf.Max(0, Mathf.Lerp(start.Radius, end.Radius, u));
            return new CurveSample(position, basis * Quaternion.AngleAxis(roll, Vector3.forward), radius);
        }

        public CurveSample InstanceSample(int index, int count, CurveLayer layer = null)
        {
            bool cyclic = Loop && (layer == null || (layer.Start == 0 && layer.End == 1));
            float t = (float)index / Mathf.Max(1, cyclic ? count : count - 1);
            return Sample(layer == null ? t : layer.Fraction(t));
        }

        // ═══════════════════════════════════════════════════════
        //  Orientation — distribute the accumulated seam error before artistic roll.
        // ═══════════════════════════════════════════════════════
        private Quaternion[] BuildFrames(CurveFrame mode)
        {
            var frames = new Quaternion[Segments + 1];
            var up = Vector3.up;
            var previous = Vector3.forward;
            for (int i = 0; i <= Segments; i++)
            {
                var tangent = _bake.tangents[i % _bake.sampleCount];
                if (tangent.sqrMagnitude < Epsilon) tangent = previous;
                if (i > 0) up = Quaternion.FromToRotation(previous, tangent) * up;
                if (mode == CurveFrame.Upright && Mathf.Abs(tangent.y) < 0.9999f) up = Vector3.up;
                if (Mathf.Abs(Vector3.Dot(tangent, up)) > 0.99999f)
                    up = Mathf.Abs(tangent.x) < 0.9f ? Vector3.right : Vector3.forward;
                frames[i] = Quaternion.LookRotation(tangent, up);
                up = frames[i] * Vector3.up;
                previous = tangent;
            }
            if (Loop)
            {
                float correction = Vector3.SignedAngle(up, frames[0] * Vector3.up, previous);
                for (int i = 1; i < Segments; i++)
                    frames[i] *= Quaternion.AngleAxis(correction * _bake.arcLengths[i] / Length, Vector3.forward);
                frames[Segments] = frames[0];
            }
            return frames;
        }
    }
}
