using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.SceneManagement;
using Mine.Surfaces;

namespace Mine.SSVGI
{
    /// <summary>为场景选择接收几何，按相机隔离观测时间、更新频率与光照历史。</summary>
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class SSVGIManager : MonoBehaviour
    {
        public enum DisplayMode { VertexGI, ScreenTemporal, ScreenCurrent, BaseOnly, Samples, Age }
        public enum InputMode { DiffuseGI, KnownColors }
        public enum VertexUpdateRate { EveryFrame = 1, Every2Frames = 2, Every4Frames = 4 }
        public enum ReceiverSampling { MeshVertices = 0, SurfaceProbes = 1, StaticVGI = 2, AuthoredProbes = 3 }
        public enum ProbeDetail { Auto = -1, LOD0 = 0, LOD1 = 1, LOD2 = 2 }

        [Tooltip("Optional. Leave unassigned to use the Scene View and Base Game cameras automatically.")]
        public Camera samplingCamera;
        public MeshFilter[] receivers = Array.Empty<MeshFilter>();
        [Tooltip("Authored Probes uses imported layouts. Surface Probes samples readable meshes at runtime. Static VGI samples visible surfaces.")]
        public ReceiverSampling sampling = ReceiverSampling.MeshVertices;
        [Header("Authored Probes")]
        [Tooltip("One .vgi layout per distinct receiver mesh. Instances share positions in local space.")]
        [SerializeField] private VGIProbeBinding[] _probeBindings = Array.Empty<VGIProbeBinding>();
        public VGIProbeBinding[] ProbeBindings
        {
            get => _probeBindings;
            set => _probeBindings = value ?? Array.Empty<VGIProbeBinding>();
        }

        [Header("Surface and Authored Probes")]
        [Tooltip("World-space spacing. Authored layouts must match this after uniform scale.")]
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

        readonly VGIReceiverGeometry _geometry = new();
        internal StaticReceiverRegistry StaticRegistry => _geometry.StaticRegistry;
        internal int VertexCount => _geometry.VertexCount;
        internal uint ReceiverRevision => _geometry.ReceiverRevision;
        internal GraphicsBuffer Anchors => _geometry.Anchors;
        internal SSVGIProbeGeometry ProbeGeometry => _geometry.ProbeGeometry;
        internal IReadOnlyList<VGIReceiverGeometry.Receiver> Entries => _geometry.Entries;
        internal float Spacing => float.IsFinite(probeSpacing) ? Mathf.Clamp(probeSpacing, 0.05f, 1f) : 0.2f;

        public void RefreshStaticReceivers() => StaticRegistry?.Invalidate();
        internal void RefreshReceivers() => _geometry.RefreshReceivers();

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
        readonly List<CameraHistory> _cameraHistories = new();
        CameraHistory _lastGameHistory;
        InputMode _lastInput;

        void OnValidate() => probeSpacing = Spacing;

        void OnEnable() => Owners.Add(this);

        void OnDisable()
        {
            Owners.Remove(this);
            _geometry.Dispose();
            foreach (var history in _cameraHistories)
                history.ReleaseBuffer();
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
            _geometry.InvalidateAnchors();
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
            if (!_geometry.Sync(this))
                return;
            foreach (var history in _cameraHistories)
            {
                history.ReleaseBuffer();
                history.ResetTime();
            }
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
    }
}
