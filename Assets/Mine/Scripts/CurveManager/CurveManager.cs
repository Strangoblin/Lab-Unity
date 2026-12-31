using UnityEngine;
using System;
using System.Collections.Generic;

namespace Mine.Curves
{
    /// <summary>Local curve source. Paths are immutable snapshots, replaced only when their inputs change.</summary>
    public interface ICurveSource
    {
        IReadOnlyList<CurvePath> Paths { get; }
        CurvePath Preview { get; }
        Matrix4x4 LocalToWorld { get; }
        int Version { get; }
        event Action Changed;
    }

    /// <summary>Resolves control objects, owns sampling caches and publishes curve changes.</summary>
    [ExecuteAlways, DisallowMultipleComponent, DefaultExecutionOrder(-50)]
    public sealed class CurveManager : MonoBehaviour, ICurveSource
    {
        [SerializeField] private List<CurveSpline> _splines = new();
        private readonly List<CurvePath> _paths = new();
        private readonly HashSet<string> _ids = new();
        private readonly Dictionary<string, CurvePath> _previous = new();
        private bool _dirty = true;

        public List<CurveSpline> Splines => _splines;
        public IReadOnlyList<CurvePath> Paths => _paths;
        public CurvePath Preview { get; private set; }
        public Matrix4x4 LocalToWorld { get; private set; }
        public int Version { get; private set; }
        public event Action Changed;

        private void OnEnable()
        {
            Rebuild();
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update += EditorTick;
#endif
        }

#if UNITY_EDITOR
        private void EditorTick()
        {
            if (!Application.IsPlaying(gameObject)) LateUpdate();
        }
#endif
        private void OnValidate() => _dirty = true;

        private void OnDisable()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= EditorTick;
#endif
            Preview = null;
            _paths.Clear();
            Publish();
        }

        private void LateUpdate()
        {
            if (NeedsRebuild()) Rebuild();
            else if (LocalToWorld != transform.localToWorldMatrix) Publish();
        }

        private bool NeedsRebuild()
        {
            if (_dirty || _paths.Count != _splines.Count) return true;
            for (int i = 0; i < _paths.Count; i++)
                if (!_paths[i].Matches(_splines[i], transform)) return true;
            return false;
        }

        private void Publish()
        {
            LocalToWorld = transform.localToWorldMatrix;
            Version++;
            Changed?.Invoke();
        }

        public void Rebuild()
        {
            _dirty = false;
            foreach (var path in _paths) _previous.Add(path.Id, path);
            _paths.Clear();
            foreach (var spline in _splines)
            {
                if (string.IsNullOrEmpty(spline.Id) || _ids.Contains(spline.Id)) spline.AssignNewId();
                _ids.Add(spline.Id);
                _previous.TryGetValue(spline.Id, out var cached);
                _paths.Add(cached != null && cached.Matches(spline, transform)
                    ? cached : new CurvePath(spline, transform, cached, false));
            }
            _ids.Clear();
            _previous.Clear();
            Publish();
        }

        // ═══════════════════════════════════════════════════════
        //  Transient stroke — never enters serialized data or Undo until committed.
        // ═══════════════════════════════════════════════════════
        public void SetPreview(CurveSpline stroke)
        {
            if (stroke == null && Preview == null) return;
            Preview = stroke == null ? null : new CurvePath(stroke, transform, null, true);
            Publish();
        }

        public void CommitStroke(CurveSpline stroke)
        {
            Preview = null;
            if (stroke != null && stroke.Count >= 2) _splines.Add(stroke);
            Rebuild();
        }

        // ═══════════════════════════════════════════════════════
        //  Data exchange — freeze all object references into local knots.
        // ═══════════════════════════════════════════════════════
        public void SaveTo(CurveData data)
        {
            data.Splines.Clear();
            foreach (var spline in _splines) data.Splines.Add(spline.Snapshot(transform));
        }

        public void Append(CurveData data)
        {
            foreach (var spline in data.Splines) _splines.Add(spline.Snapshot(transform));
            Rebuild();
        }

        public void Append(CurveAsset legacy)
        {
            var spline = new CurveSpline
            {
                Name = legacy.name, Loop = legacy.loop, Type = legacy.curveType
            };
            var points = legacy.controlPointPositions;
            if (points == null || points.Length < 2)
            {
                points = legacy.positions;
                spline.Type = CurveAsset.CurveType.Polyline;
            }
            if (points == null || points.Length < 2) return;
            foreach (var point in CurveBake.ProjectPositions(points, legacy.dimension))
                spline.Knots.Add(new CurveKnot(transform.InverseTransformPoint(point)));
            _splines.Add(spline);
            Rebuild();
        }
    }
}
