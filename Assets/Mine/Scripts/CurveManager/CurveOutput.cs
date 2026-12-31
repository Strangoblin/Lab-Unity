using UnityEngine;
using UnityEngine.Rendering;
using System;
using System.Collections.Generic;

namespace Mine.Curves
{
    /// <summary>One source, one default preset, optional per-spline overrides keyed by stable ID.</summary>
    [ExecuteAlways]
    public abstract class CurveOutput : MonoBehaviour
    {
        [Serializable]
        private struct Binding
        {
            public string Id;
            public CurveProfile Profile;
        }

        [SerializeField] private CurveManager _source;
        [SerializeField] private CurveProfile _defaultProfile;
        [SerializeField] private List<Binding> _overrides = new();
        private readonly Dictionary<string, Group> _groups = new();
        private readonly List<string> _removed = new();
        private CurveManager _bound;
        private bool _dirty;
        private int _generation;

        public abstract Type ProfileType { get; }
        public CurveManager Source => _source;
        public CurveProfile DefaultProfile => _defaultProfile;
        public int GeneratedCount { get; private set; }
        public int BuildCount { get; private set; }

        public void Bind(CurveManager source, CurveProfile profile)
        {
            ValidateType(profile);
            _source = source;
            _defaultProfile = profile;
            Refresh();
        }

        public void SetOverride(string id, CurveProfile profile)
        {
            ValidateType(profile);
            _overrides.RemoveAll(b => b.Id == id);
            if (profile) _overrides.Add(new Binding { Id = id, Profile = profile });
            Refresh();
        }

        public CurveProfile GetOverride(string id)
        {
            foreach (var entry in _overrides)
                if (entry.Id == id) return entry.Profile;
            return null;
        }

        private void ValidateType(CurveProfile profile)
        {
            if (profile && !ProfileType.IsInstanceOfType(profile))
                throw new ArgumentException("Expected " + ProfileType.Name);
        }

        protected void Reset() => _source = GetComponent<CurveManager>();
        protected void OnValidate() => _dirty = true;

        protected void OnEnable()
        {
            if (!_source) _source = GetComponent<CurveManager>();
            Refresh();
            RenderPipelineManager.beginCameraRendering += Draw;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update += EditorTick;
#endif
        }

        protected void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= Draw;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= EditorTick;
#endif
            if (_bound) _bound.Changed -= Invalidate;
            _bound = null;
            foreach (var group in _groups.Values) group.Trim(0);
            _groups.Clear();
            GeneratedCount = 0;
        }

        private void Invalidate() => _dirty = true;

#if UNITY_EDITOR
        private void EditorTick()
        {
            if (Application.IsPlaying(gameObject)) return;
            int previous = _generation;
            LateUpdate();
            if (previous != _generation) UnityEditor.SceneView.RepaintAll();
        }
#endif

        protected void LateUpdate()
        {
            if (!_dirty)
            {
                foreach (var group in _groups.Values)
                    if (!group.Profile || group.Version != group.Profile.Version) { _dirty = true; break; }
            }
            if (_dirty) Refresh();
        }

        // ═══════════════════════════════════════════════════════
        //  Synchronize once per update, never from a camera callback.
        // ═══════════════════════════════════════════════════════
        public void Refresh()
        {
            if (!isActiveAndEnabled) return;
            if (_source != _bound)
            {
                if (_bound) _bound.Changed -= Invalidate;
                _bound = _source;
                if (_bound) _bound.Changed += Invalidate;
            }
            _dirty = false;
            _generation++;
            GeneratedCount = 0;
            if (_bound && _bound.isActiveAndEnabled)
            {
                SyncSource(_bound);
            }
            foreach (var pair in _groups)
            {
                if (pair.Value.Generation == _generation) continue;
                pair.Value.Trim(0);
                _removed.Add(pair.Key);
            }
            foreach (var id in _removed) _groups.Remove(id);
            _removed.Clear();
        }

        private void SyncSource(ICurveSource source)
        {
            for (int i = 0; i < source.Paths.Count; i++) Sync(source.Paths[i], source.LocalToWorld);
            if (source.Preview != null) Sync(source.Preview, source.LocalToWorld);
        }

        private void Sync(CurvePath path, Matrix4x4 matrix)
        {
            if (!path.Valid) return;
            var profile = GetOverride(path.Id);
            if (!profile) profile = _defaultProfile;
            if (!profile || !ProfileType.IsInstanceOfType(profile)) return;
            if (!_groups.TryGetValue(path.Id, out var group))
                _groups.Add(path.Id, group = new Group());
            group.Generation = _generation;
            var layers = profile.Layers;
            group.Trim(layers.Count);
            for (int i = 0; i < layers.Count; i++)
            {
                var layer = layers[i];
                if (i == group.Batches.Count) group.Batches.Add(new Batch());
                var batch = group.Batches[i];
                if (layer == null || layer.Start >= layer.End)
                {
                    batch.Release();
                    continue;
                }
                bool rebuild = path != group.Path || batch.Settings == null || !layer.SameGeometry(batch.Settings);
                if (rebuild)
                {
                    Build(batch, path, layer);
                    batch.Settings = layer.Snapshot();
                    BuildCount++;
                }
                batch.Material = layer.Material;
                BindResources(batch, layer);
                if (rebuild || group.Matrix != matrix) batch.Transform(matrix);
                if (batch.Mesh && batch.Material) GeneratedCount += batch.Count;
            }
            group.Path = path;
            group.Matrix = matrix;
            group.Profile = profile;
            group.Version = profile.Version;
        }

        protected virtual void BindResources(Batch batch, CurvePlacement layer) { }
        protected abstract void Build(Batch batch, CurvePath path, CurvePlacement layer);

        private void Draw(ScriptableRenderContext context, Camera camera)
        {
            if (!_bound || !_bound.isActiveAndEnabled || camera.cameraType == CameraType.Preview ||
                (camera.cullingMask & (1 << gameObject.layer)) == 0) return;
#if UNITY_EDITOR
            if (camera.cameraType == CameraType.SceneView && UnityEditor.SceneVisibilityManager.instance.IsHidden(gameObject)) return;
#endif
            foreach (var group in _groups.Values)
                foreach (var batch in group.Batches) batch.Draw(camera, gameObject.layer);
        }

        private sealed class Group
        {
            public readonly List<Batch> Batches = new();
            public CurvePath Path;
            public Matrix4x4 Matrix;
            public int Generation;
            public CurveProfile Profile;
            public int Version;

            public void Trim(int count)
            {
                for (int i = Batches.Count - 1; i >= count; i--)
                {
                    Batches[i].Release();
                    Batches.RemoveAt(i);
                }
            }
        }

        // ═══════════════════════════════════════════════════════
        //  Draw storage — only procedural meshes are owned. Capacity survives stroke growth.
        // ═══════════════════════════════════════════════════════
        protected sealed class Batch
        {
            private const int BatchSize = 511;
            public Mesh Mesh;
            public bool Owned;
            public Material Material;
            public CurvePlacement Settings;
            public Matrix4x4[] Local = Array.Empty<Matrix4x4>();
            private Matrix4x4[] _world = Array.Empty<Matrix4x4>();
            public int Count { get; private set; }

            public void Resize(int count)
            {
                Count = count;
                if (count <= Local.Length) return;
                int capacity = Mathf.NextPowerOfTwo(count);
                Local = new Matrix4x4[capacity];
                _world = new Matrix4x4[capacity];
            }

            public void Release()
            {
                if (Owned && Mesh)
                {
                    if (Application.isPlaying) Destroy(Mesh);
                    else DestroyImmediate(Mesh);
                }
                Mesh = null;
                Settings = null;
                Count = 0;
            }

            public void Transform(Matrix4x4 parent)
            {
                for (int i = 0; i < Count; i++) _world[i] = parent * Local[i];
            }

            public void Draw(Camera camera, int layer)
            {
                if (!Mesh || !Material || Count == 0) return;
                var parameters = new RenderParams(Material)
                {
                    camera = camera, layer = layer, shadowCastingMode = ShadowCastingMode.On,
                    receiveShadows = true, lightProbeUsage = LightProbeUsage.Off
                };
                if (Count > 1 && Material.enableInstancing && SystemInfo.supportsInstancing)
                {
                    for (int start = 0; start < Count; start += BatchSize)
                        Graphics.RenderMeshInstanced(parameters, Mesh, 0, _world, Mathf.Min(BatchSize, Count - start), start);
                }
                else
                {
                    for (int i = 0; i < Count; i++) Graphics.RenderMesh(parameters, Mesh, 0, _world[i]);
                }
            }
        }
    }
}
