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

        public readonly float Tilt;
        public readonly float Distance;
        public readonly float Factor;
        public readonly float Curvature;
        public Vector3 Tangent => Rotation * Vector3.forward;
        public Vector3 Normal => Rotation * Vector3.up;

        internal CurveSample(Vector3 position, Quaternion rotation, float radius, float tilt,
            float distance, float factor, float curvature)
        {
            Position = position;
            Rotation = rotation;
            Radius = radius;
            Tilt = tilt;
            Distance = distance;
            Factor = factor;
            Curvature = curvature;
        }
    }

    /// <summary>Arc length lookup with parallel transport, seam correction and unwrapped twist.</summary>
    public sealed class CurvePath
    {
        private readonly int _steps;
        private readonly CurveAsset.CurveType _type;
        private readonly CurveAsset.CurveDimension _dimension;
        private readonly CurveFrame _frame;
        private const float Epsilon = 1e-5f;
        private readonly CurveBake.Result _bake;
        private readonly Quaternion[] _frames;
        private readonly CurveKnot[] _knots;
        private readonly float _twist;

        public string Id { get; }
        public int KnotCount => _knots.Length;
        public float Length => _bake.totalLength;
        public bool Loop { get; }
        public bool Valid => Length > Epsilon;
        public int Segments => Loop ? _bake.sampleCount : _bake.sampleCount - 1;
        public IReadOnlyList<Vector3> Positions => _bake.positions;

        public CurvePath(CurveSpline spline, Transform owner) : this(spline, owner, null, false) { }

        internal CurvePath(CurveSpline spline, Transform owner, CurvePath previous, bool preview)
        {
            Id = spline.Id;
            _steps = preview ? 6 : 24;
            _type = spline.Type;
            _dimension = spline.Dimension;
            _frame = spline.Frame;
            Loop = spline.Loop;
            _twist = spline.Twist;
            _knots = new CurveKnot[spline.Count];
            bool reuse = previous != null && previous.SameShapeSettings(spline) && previous._steps == _steps;
            for (int i = 0; i < _knots.Length; i++)
            {
                _knots[i] = spline.ReadKnot(owner, i);
                if (reuse && _knots[i].Position != previous._knots[i].Position) reuse = false;
            }
            if (reuse)
            {
                _bake = previous._bake;
                if (Valid) _frames = previous._frame == _frame ? previous._frames : BuildFrames(_frame);
                return;
            }
            var points = Array.ConvertAll(_knots, k => k.Position);
            if (points.Length < (Loop ? 3 : 2)) return;

            int spans = Loop ? points.Length : points.Length - 1;
            _bake = CurveBake.Bake(points, spline.Type, spline.Dimension, _steps * spans, Loop);
            if (Valid) _frames = BuildFrames(spline.Frame);
        }

        private bool SameShapeSettings(CurveSpline spline) =>
            _knots.Length == spline.Count && Loop == spline.Loop && _type == spline.Type &&
            _dimension == spline.Dimension;

        public bool Matches(CurveSpline spline, Transform owner)
        {
            if (Id != spline.Id || !SameShapeSettings(spline) || _twist != spline.Twist || _frame != spline.Frame) return false;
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

            int span = a / _steps;
            var start = _knots[span];
            var end = _knots[(span + 1) % _knots.Length];
            float u = (a % _steps + f) / _steps;
            float roll = Mathf.Lerp(start.Tilt, end.Tilt, u) + t * _twist;
            float radius = Mathf.Max(0, Mathf.Lerp(start.Radius, end.Radius, u));
            return new CurveSample(position, basis * Quaternion.AngleAxis(roll, Vector3.forward), radius,
                roll, distance, t, Mathf.Lerp(_bake.curvatures[a], _bake.curvatures[b], f));
        }

        public CurveSample SampleByDistance(float distance) => Sample(distance / Length);

        public float KnotDistance(int index)
        {
            if (!Valid || index < 0 || index >= KnotCount) throw new ArgumentOutOfRangeException(nameof(index));
            return _bake.arcLengths[index * _steps];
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
