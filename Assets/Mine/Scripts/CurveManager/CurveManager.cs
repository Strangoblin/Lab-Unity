using UnityEngine;
using UnityEngine.Rendering;
using System.Collections.Generic;

namespace Mine.Curves
{
    /// <summary>Owns independent local splines and disposable draw data in edit and play modes.</summary>
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class CurveManager : MonoBehaviour
    {
        [SerializeField] private List<CurveSpline> _splines = new();
        private readonly List<CurvePath> _paths = new();
        private readonly List<Batch> _batches = new();
        private bool _dirty = true;
        private Matrix4x4 _matrix;

        public List<CurveSpline> Splines => _splines;
        public IReadOnlyList<CurvePath> Paths => _paths;

        private void OnEnable()
        {
            _dirty = true;
            RenderPipelineManager.beginCameraRendering += Draw;
        }

        private void OnValidate() => _dirty = true;

        private void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= Draw;
            Clear();
        }

        private void LateUpdate()
        {
            if (NeedsRebuild()) Rebuild();
            var matrix = transform.localToWorldMatrix;
            if (_matrix == matrix) return;
            _matrix = matrix;
            foreach (var batch in _batches) batch.Transform(matrix);
        }

        private bool NeedsRebuild()
        {
            if (_dirty || _paths.Count != _splines.Count) return true;
            for (int i = 0; i < _paths.Count; i++)
                if (!_paths[i].Matches(_splines[i], transform)) return true;
            return false;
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

        // ═══════════════════════════════════════════════════════
        //  Cache — only generated profile meshes are owned by this component.
        // ═══════════════════════════════════════════════════════
        public void Rebuild()
        {
            Clear();
            _dirty = false;
            _matrix = transform.localToWorldMatrix;
            foreach (var spline in _splines)
            {
                var path = new CurvePath(spline, transform);
                _paths.Add(path);
                if (!path.Valid || !isActiveAndEnabled) continue;
                foreach (var layer in spline.Layers)
                {
                    if (!layer.Material || layer.Start >= layer.End || (!layer.Sweep && !layer.Mesh)) continue;
                    var batch = new Batch(path, layer);
                    batch.Transform(_matrix);
                    _batches.Add(batch);
                }
            }
        }

        private void Clear()
        {
            foreach (var batch in _batches)
            {
                if (!batch.Owned) continue;
                if (Application.IsPlaying(gameObject)) Destroy(batch.Mesh);
                else DestroyImmediate(batch.Mesh);
            }
            _batches.Clear();
            _paths.Clear();
        }

        private void Draw(ScriptableRenderContext context, Camera camera)
        {
            if (camera.cameraType == CameraType.Preview || (camera.cullingMask & (1 << gameObject.layer)) == 0) return;
#if UNITY_EDITOR
            if (camera.cameraType == CameraType.SceneView && UnityEditor.SceneVisibilityManager.instance.IsHidden(gameObject)) return;
#endif
            foreach (var batch in _batches) batch.Draw(camera, gameObject.layer);
        }

        private sealed class Batch
        {
            private const int BatchSize = 511;
            public readonly Mesh Mesh;
            public readonly bool Owned;
            private readonly Material _material;
            private readonly Matrix4x4[] _local;
            private readonly Matrix4x4[] _world;

            public Batch(CurvePath path, CurveLayer layer)
            {
                Owned = layer.Sweep;
                Mesh = Owned ? CurveSweep.Build(path, layer) : layer.Mesh;
                _material = layer.Material;
                int count = Owned ? 1 : Mathf.Clamp(layer.Count, 1, 65535);
                _local = new Matrix4x4[count];
                _world = new Matrix4x4[count];
                for (int i = 0; i < count; i++)
                    _local[i] = Owned ? Matrix4x4.identity : path.InstanceSample(i, count, layer).Instance(layer);
            }

            public void Transform(Matrix4x4 parent)
            {
                for (int i = 0; i < _world.Length; i++) _world[i] = parent * _local[i];
            }

            public void Draw(Camera camera, int layer)
            {
                if (!Mesh || !_material) return;
                var parameters = new RenderParams(_material)
                {
                    camera = camera, layer = layer, shadowCastingMode = ShadowCastingMode.On,
                    receiveShadows = true, lightProbeUsage = LightProbeUsage.Off
                };
                if (_world.Length > 1 && _material.enableInstancing && SystemInfo.supportsInstancing)
                {
                    for (int start = 0; start < _world.Length; start += BatchSize)
                        Graphics.RenderMeshInstanced(parameters, Mesh, 0, _world,
                            Mathf.Min(BatchSize, _world.Length - start), start);
                }
                else
                {
                    foreach (var matrix in _world) Graphics.RenderMesh(parameters, Mesh, 0, matrix);
                }
            }
        }
    }
}
