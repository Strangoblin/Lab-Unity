using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.SceneManagement;
using Mine.Surfaces;

namespace Mine.SSVGI
{
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class SSVGIManager : MonoBehaviour
    {
        public enum DisplayMode { VertexGI, ScreenTemporal, ScreenCurrent, BaseOnly, Samples, Age }
        public enum InputMode { DiffuseGI, KnownColors }
        public enum VertexUpdateRate { EveryFrame = 1, Every2Frames = 2, Every4Frames = 4 }
        public enum ReceiverSampling { MeshVertices, SurfaceProbes, StaticVGI }
        public enum ProbeDetail { Auto = -1, LOD0 = 0, LOD1 = 1, LOD2 = 2 }

        [Tooltip("Optional. Leave unassigned to use the Scene View and Base Game cameras automatically.")]
        public Camera samplingCamera;
        public MeshFilter[] receivers = Array.Empty<MeshFilter>();
        [Tooltip("Static VGI places persistent world-space points on visible surfaces. Surface Probes uses a prebuilt grid.")]
        public ReceiverSampling sampling = ReceiverSampling.MeshVertices;
        [Header("Surface Probes")]
        [Tooltip("World-space spacing. Changes rebuild all static probes and clear their history.")]
        [Delayed] public float probeSpacing = 0.2f;
        [Tooltip("Auto uses projected spacing on orthographic cameras. Perspective uses LOD 0.")]
        public ProbeDetail probeLod = ProbeDetail.LOD0;
        [Header("Static VGI")]
        [Tooltip("Discover opaque static MeshRenderers in this scene. Disable to use Receivers only.")]
        public bool discoverStatic = true;
        public LayerMask staticLayers = ~0;
        [Tooltip("Target pixel spacing. Empty screen regions do not request probes.")]
        [Range(2, 32)] public int probePixels = 8;
        [Tooltip("Upper bound per camera. Spacing increases if the visible region exceeds this budget.")]
        [Range(1, 65536)] public int probeBudget = 16384;
        [Tooltip("Maximum sampled slots per diffuse trace. Remaining slots rotate on subsequent traces.")]
        [Range(1, 65536)] public int updatesPerObservation = 16384;
        [Header("Prototype display")]
        [Tooltip("Show occupied static probe positions on the prototype renderer.")]
        public bool showStaticProbes;
        public DisplayMode display = DisplayMode.VertexGI;
        public InputMode input = InputMode.DiffuseGI;
        [Header("Diffuse GI")]
        [Min(0)] public float intensity = 1;
        [Header("Performance")]
        [Tooltip("Refresh vertex DiffuseGI history at this interval after the first eight observations.")]
        public VertexUpdateRate vertexUpdateRate = VertexUpdateRate.EveryFrame;
        [Header("Vertex History")]
        [Min(0.01f)] public float timeConstant = 0.5f;
        [Min(0.001f)] public float maxDepthError = 0.055f;
        [Min(0)] public float holdSeconds = 1.5f;
        [Min(0.01f)] public float staleFadeSeconds = 1f;

        // The offscreen validation driver uses a fixed observation clock.
        public float StepSecondsOverride { get; set; }
        public uint Frame => _lastGameHistory?.frame ?? 0;
        public float SampleTime => _lastGameHistory?.sampleTime ?? 0;

        internal StaticReceiverRegistry StaticRegistry { get; private set; }
        public void RefreshStaticReceivers() => StaticRegistry?.Invalidate();

        internal int VertexCount { get; private set; }
        internal uint ReceiverRevision { get; private set; }
        internal GraphicsBuffer Anchors { get; private set; }
        internal SSVGIProbeGeometry ProbeGeometry { get; private set; }
        private float _builtSpacing;
        private float Spacing => float.IsFinite(probeSpacing) ? Mathf.Clamp(probeSpacing, 0.05f, 1f) : 0.2f;
        internal IReadOnlyList<Receiver> Entries => _entries;

        [StructLayout(LayoutKind.Sequential)]
        internal struct AnchorPair
        {
            public Vector4 positionA, normalA, positionB, normalB;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct VertexHistory
        {
            public Vector3 mean;
            public uint count;
            public uint lastFrame;
            public uint generation;
            public float lastTime;
            public float confidence;
        }

        internal sealed class Receiver
        {
            public MeshFilter filter;
            public MeshRenderer renderer;
            public Mesh mesh;
            public int offset;
            public int sourceCount;
            public AnchorPair[] localAnchors;
            public Matrix4x4 matrix;
            public uint generation;
            public uint uploadedGeneration;
            public int layer;
            public bool available;
        }

        internal sealed class CameraHistory
        {
            public readonly Camera camera;
            public GraphicsBuffer vertices;
            public uint frame;
            public float sampleTime;
            public double lastTime;
            public DisplayMode previousDisplay;
            public uint vertexObservations;
            public uint lastVertexFrame;
            public uint observedReceiverRevision;
            public int probeLevel;
            public StaticProbeCache staticCache;
            public int? vertexOnlySettings;
            uint _vertexInterval;
            float _lastVertexTime;
            bool _hasTraceKey;
            SSGITemporalFilter.HistoryKey _traceKey;

            public CameraHistory(Camera camera)
            {
                this.camera = camera;
                ResetTime();
            }

            public void ResetTime()
            {
                frame = 0;
                sampleTime = 0;
                lastTime = Time.realtimeSinceStartupAsDouble;
                vertexObservations = 0;
                PauseVertexUpdates();
            }

            public void PauseVertexUpdates() => lastVertexFrame = 0;

            public bool NeedsVertexUpdate(uint interval, uint receiverRevision) =>
                vertexObservations < 8 || lastVertexFrame == 0 || _vertexInterval != interval ||
                observedReceiverRevision != receiverRevision || frame - lastVertexFrame >= interval;

            public float RecordVertexObservation(uint interval, uint receiverRevision, float frameStep)
            {
                float elapsed = lastVertexFrame == 0 || _vertexInterval != interval
                    ? frameStep : sampleTime - _lastVertexTime;
                vertexObservations++;
                lastVertexFrame = frame;
                observedReceiverRevision = receiverRevision;
                _lastVertexTime = sampleTime;
                _vertexInterval = interval;
                return Mathf.Max(frameStep, elapsed);
            }

            internal void SetTraceKey(SSGITemporalFilter.HistoryKey key)
            {
                if (_hasTraceKey && _traceKey.Equals(key))
                    return;

                _hasTraceKey = true;
                _traceKey = key;
                ReleaseBuffer();
                vertexObservations = 0;
                PauseVertexUpdates();
            }

            public void ReleaseBuffer()
            {
                staticCache?.Dispose();
                staticCache = null;
                vertices?.Dispose();
                vertices = null;
            }

            public void EnsureBuffer(int count)
            {
                if (vertices != null)
                    return;
                vertices = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, Marshal.SizeOf<VertexHistory>());
                vertices.SetData(new VertexHistory[count]);
            }
        }

        static readonly List<SSVGIManager> Owners = new();
        readonly List<Receiver> _entries = new();
        readonly List<CameraHistory> _cameraHistories = new();
        MeshFilter[] _registered = Array.Empty<MeshFilter>();
        readonly HashSet<MeshFilter> _unsupported = new();
        CameraHistory _lastGameHistory;
        InputMode _lastInput;
        bool _ready;

        void OnValidate() => probeSpacing = Spacing;

        void OnEnable() => Owners.Add(this);

        void OnDisable()
        {
            Owners.Remove(this);
            ReleaseGeometry();
            _cameraHistories.Clear();
            _lastGameHistory = null;
        }

        internal static SSVGIManager Find(Camera camera)
        {
            var scene = camera.gameObject.scene;
#if UNITY_EDITOR
            if (camera.cameraType == CameraType.SceneView)
            {
                if (UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage() != null)
                    return null;
                scene = SceneManager.GetActiveScene();
            }
#endif
            SSVGIManager automatic = null;
            foreach (var owner in Owners)
            {
                if (!owner || owner.gameObject.scene != scene)
                    continue;
                if (owner.samplingCamera == camera)
                    return owner;
                if (!automatic && !owner.samplingCamera)
                    automatic = owner;
            }
            return automatic;
        }

        public void ResetHistory()
        {
            foreach (var entry in _entries)
                entry.generation++;
            foreach (var history in _cameraHistories)
            {
                if (ProbeGeometry != null || StaticRegistry != null)
                    history.ReleaseBuffer();
                history.ResetTime();
            }
        }

        public VertexHistory[] ReadHistoryForValidation(Camera camera = null)
        {
            var history = camera ? _cameraHistories.Find(item => item.camera == camera) : _lastGameHistory;
            if (history?.staticCache != null)
                return Array.ConvertAll(history.staticCache.Read(), p => p.history);
            if (history?.vertices == null)
                return Array.Empty<VertexHistory>();
            var result = new VertexHistory[history.vertices.count];
            history.vertices.GetData(result);
            return result;
        }

        public StaticProbe[] ReadStaticProbesForValidation(Camera camera) =>
            _cameraHistories.Find(item => item.camera == camera)?.staticCache?.Read() ?? Array.Empty<StaticProbe>();

        [StructLayout(LayoutKind.Sequential)]
        public struct StaticProbe
        {
            public Vector3 position;
            public uint owner;
            public Vector3 normal;
            public uint pixel;
            public VertexHistory history;
        }

        internal void PauseVertexUpdates(Camera camera)
        {
            foreach (var history in _cameraHistories)
                if (history.camera == camera)
                {
                    history.PauseVertexUpdates();
                    return;
                }
        }

        internal void EnsureGeometry()
        {
            if (sampling == ReceiverSampling.StaticVGI)
            {
                if (StaticRegistry == null)
                {
                    ReleaseGeometry();
                    StaticRegistry = new StaticReceiverRegistry();
                }
                if (StaticRegistry.Sync(this))
                    ReceiverRevision++;
                return;
            }
            if (StaticRegistry != null)
                ReleaseGeometry();
            bool probes = sampling == ReceiverSampling.SurfaceProbes;
            bool rebuild = !_ready || receivers.Length != _registered.Length ||
                probes != (ProbeGeometry != null) || (probes && _builtSpacing != Spacing);
            for (int i = 0; !rebuild && i < receivers.Length; i++)
                rebuild = receivers[i] != _registered[i];
            foreach (var entry in _entries)
            {
                if (rebuild)
                    break;
                rebuild = !entry.filter || !entry.renderer || entry.filter.sharedMesh != entry.mesh ||
                    !entry.mesh || entry.mesh.vertexCount != entry.sourceCount ||
                    (probes && (entry.matrix != entry.renderer.localToWorldMatrix ||
                        entry.available != IsAvailable(entry.renderer) || entry.layer != entry.renderer.gameObject.layer));
            }
            if (rebuild)
                Rebuild();
        }

        internal float BeginObservation(Camera camera, out CameraHistory history, int targetHeight = 0)
        {
            EnsureGeometry();
            if (_lastInput != input)
            {
                _lastInput = input;
                ResetHistory();
            }

            history = GetHistory(camera);
            if (ProbeGeometry != null)
            {
                int level = Mathf.Clamp((int)probeLod, 0, SurfaceSampleLod.MaxLevel);
                if (probeLod == ProbeDetail.Auto && camera.orthographic)
                {
                    int height = targetHeight > 0 ? targetHeight : camera.scaledPixelHeight;
                    level = SurfaceSampleLod.Select(Spacing * height / (2f * camera.orthographicSize), history.probeLevel);
                }
                if (history.probeLevel != level)
                {
                    history.probeLevel = level;
                    history.PauseVertexUpdates();
                }
            }
            double now = Time.realtimeSinceStartupAsDouble;
            float dt = StepSecondsOverride > 0 ? StepSecondsOverride : (float)(now - history.lastTime);
            history.lastTime = now;
            dt = Mathf.Clamp(dt, 1f / 240f, 0.1f);
            history.frame++;
            history.sampleTime += dt;
            return dt;
        }

        CameraHistory GetHistory(Camera camera)
        {
            CameraHistory match = null;
            for (int i = _cameraHistories.Count - 1; i >= 0; i--)
            {
                var history = _cameraHistories[i];
                if (!history.camera)
                {
                    history.ReleaseBuffer();
                    _cameraHistories.RemoveAt(i);
                }
                else if (history.camera == camera)
                    match = history;
            }
            if (match == null)
            {
                match = new CameraHistory(camera);
                _cameraHistories.Add(match);
            }
            if (camera.cameraType == CameraType.Game)
                _lastGameHistory = match;
            return match;
        }

        internal void RefreshReceivers()
        {
            if (StaticRegistry != null || ProbeGeometry != null)
                return;
            bool changed = false;
            foreach (var entry in _entries)
            {
                var current = entry.renderer.localToWorldMatrix;
                bool available = IsAvailable(entry.renderer);
                int layer = entry.renderer.gameObject.layer;
                if (entry.matrix == current && entry.generation == entry.uploadedGeneration &&
                    entry.available == available && entry.layer == layer)
                    continue;
                if (entry.matrix != current)
                {
                    entry.matrix = current;
                    entry.generation++;
                }
                entry.available = available;
                entry.layer = layer;
                Upload(entry);
                changed = true;
            }
            if (changed)
                ReceiverRevision++;
        }

        static bool IsAvailable(MeshRenderer renderer) => renderer.enabled && renderer.gameObject.activeInHierarchy;

        void Rebuild()
        {
            ReleaseGeometry();
            _registered = (MeshFilter[])receivers.Clone();
            bool probes = sampling == ReceiverSampling.SurfaceProbes;
            var seen = new HashSet<MeshFilter>();
            foreach (var filter in _registered)
            {
                if (!filter || !seen.Add(filter))
                    continue;
                var mesh = filter.sharedMesh;
                if (!filter.TryGetComponent<MeshRenderer>(out var renderer) || !mesh || !mesh.isReadable ||
                    mesh.subMeshCount != 1 || mesh.vertexCount == 0 || mesh.GetTopology(0) != MeshTopology.Triangles ||
                    mesh.GetBaseVertex(0) != 0 || renderer.isPartOfStaticBatch || filter.gameObject.scene != gameObject.scene)
                {
                    if (_unsupported.Add(filter))
                        Debug.LogWarning("SSVGI requires a readable, single-submesh triangle mesh with base vertex zero and no static batching.", filter);
                    continue;
                }

                var entry = new Receiver
                {
                    filter = filter, renderer = renderer, mesh = mesh, offset = VertexCount,
                    matrix = renderer.localToWorldMatrix, generation = 1, sourceCount = mesh.vertexCount,
                    localAnchors = probes ? null : BuildAnchors(mesh),
                    available = IsAvailable(renderer), layer = renderer.gameObject.layer
                };
                VertexCount += mesh.vertexCount;
                _entries.Add(entry);
            }

            if (probes)
            {
                _builtSpacing = Spacing;
                ProbeGeometry = new SSVGIProbeGeometry(_entries, _builtSpacing);
                VertexCount = ProbeGeometry.Set.Count(0);
            }
            _ready = true;
            if (VertexCount == 0)
                return;
            Anchors = new GraphicsBuffer(GraphicsBuffer.Target.Structured, VertexCount, Marshal.SizeOf<AnchorPair>());
            if (probes)
            {
                ProbeGeometry.Upload(Anchors, _entries);
                return;
            }
            foreach (var entry in _entries)
                Upload(entry);
        }

        static AnchorPair[] BuildAnchors(Mesh mesh)
        {
            var positions = mesh.vertices;
            var normals = mesh.normals;
            var indices = mesh.GetIndices(0);
            var anchors = new AnchorPair[positions.Length];
            for (int i = 0; i < indices.Length; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                var faceNormal = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                if (faceNormal.sqrMagnitude < 1e-12f)
                    continue;
                faceNormal.Normalize();
                AddAnchor(a, b, c, faceNormal);
                AddAnchor(b, c, a, faceNormal);
                AddAnchor(c, a, b, faceNormal);
            }
            return anchors;

            void AddAnchor(int i, int j, int k, Vector3 faceNormal)
            {
                var offset = ((positions[j] - positions[i]) + (positions[k] - positions[i])) * 0.08f;
                var position = positions[i] + Vector3.ClampMagnitude(offset, 0.16f);
                var normal = normals.Length == positions.Length ? normals[i] : faceNormal;
                if (Vector3.Dot(normal, faceNormal) < 0.35f)
                    return;
                ref var pair = ref anchors[i];
                var p = new Vector4(position.x, position.y, position.z, 1);
                var n = new Vector4(normal.x, normal.y, normal.z, 0);
                if (pair.positionA.w == 0)
                    (pair.positionA, pair.normalA) = (p, n);
                else if (pair.positionB.w == 0)
                    (pair.positionB, pair.normalB) = (p, n);
            }
        }

        void Upload(Receiver entry)
        {
            var normalMatrix = entry.matrix.inverse.transpose;
            var world = new AnchorPair[entry.localAnchors.Length];
            for (int i = 0; i < world.Length; i++)
            {
                var source = entry.localAnchors[i];
                world[i] = new AnchorPair
                {
                    positionA = TransformPoint(source.positionA),
                    normalA = TransformNormal(source.normalA),
                    positionB = TransformPoint(source.positionB),
                    normalB = TransformNormal(source.normalB)
                };
            }
            entry.uploadedGeneration = entry.generation;
            Anchors.SetData(world, 0, entry.offset, world.Length);

            Vector4 TransformPoint(Vector4 value)
            {
                Vector3 position = entry.matrix.MultiplyPoint3x4(value);
                // Zero marks a missing anchor. Otherwise w stores layer + 1 for camera-specific filtering.
                float layer = entry.available && value.w != 0 ? entry.layer + 1 : 0;
                return new Vector4(position.x, position.y, position.z, layer);
            }
            Vector4 TransformNormal(Vector4 value)
            {
                Vector3 normal = normalMatrix.MultiplyVector(value).normalized;
                return new Vector4(normal.x, normal.y, normal.z, entry.generation);
            }
        }

        void ReleaseGeometry()
        {
            StaticRegistry = null;
            ProbeGeometry?.Dispose();
            ProbeGeometry = null;
            Anchors?.Dispose();
            Anchors = null;
            foreach (var history in _cameraHistories)
            {
                history.ReleaseBuffer();
                history.ResetTime();
            }
            VertexCount = 0;
            _entries.Clear();
            _ready = false;
        }
    }
}
