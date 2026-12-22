using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Mine.SSVGI
{
    /// <summary>为场景选择接收几何，按相机隔离观测时间、更新频率与光照历史。</summary>
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class SSVGIManager : MonoBehaviour
    {
        public enum DisplayMode { VertexGI, ScreenTemporal, ScreenCurrent, BaseOnly, Samples, Age }
        public enum InputMode { DiffuseGI, KnownColors }
        public enum VertexUpdateRate { EveryFrame = 1, Every2Frames = 2, Every4Frames = 4 }
        public enum ProbeDetail { LOD0 = 0, LOD1 = 1, LOD2 = 2 }

        [Tooltip("Optional. Leave unassigned to use the Scene View and Base Game cameras automatically.")]
        public Camera samplingCamera;
        [Header("VGI Assets")]
        [Tooltip("Bind each visible mesh instance directly to its .vgi vertices.")]
        [SerializeField] private VGIProbeBinding[] _probeBindings = Array.Empty<VGIProbeBinding>();
        public VGIProbeBinding[] ProbeBindings
        {
            get => _probeBindings;
            set => _probeBindings = value ?? Array.Empty<VGIProbeBinding>();
        }

        [Tooltip("Use only the selected subset of the authored vertices.")]
        public ProbeDetail probeLod = ProbeDetail.LOD0;
        [Header("Display")]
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
        public int ActiveVertexCount => ProbeGeometry?.Count(Mathf.Clamp((int)probeLod, 0, VGIProbeAsset.MaxLevel)) ?? 0;
        public uint Frame => _lastGameHistory?.frame ?? 0;
        public float SampleTime => _lastGameHistory?.sampleTime ?? 0;

        readonly VGIReceiverGeometry _geometry = new();
        internal SSVGIProbeGeometry ProbeGeometry => _geometry.ProbeGeometry;
        internal int VertexCount => ProbeGeometry?.Count(0) ?? 0;
        internal uint ReceiverRevision => _geometry.Revision;
        internal GraphicsBuffer Anchors => ProbeGeometry.Anchors;
        internal VGIReceiverGeometry.Receiver[] Entries => _geometry.Entries;

        [StructLayout(LayoutKind.Sequential)]
        public struct VertexHistory
        {
            public Vector3 mean;
            public uint count;
            public uint lastFrame;
            public uint firstFrame;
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
            foreach (var history in _cameraHistories)
            {
                history.ReleaseBuffer();
                history.ResetTime();
            }
        }

        public VertexHistory[] ReadHistoryForValidation(Camera camera = null)
        {
            var history = camera ? _cameraHistories.Find(item => item.camera == camera) : _lastGameHistory;
            if (history?.vertices == null)
                return Array.Empty<VertexHistory>();
            var result = new VertexHistory[history.vertices.count];
            history.vertices.GetData(result);
            return result;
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
            if (_geometry.Sync(this))
                ResetHistory();
        }

        internal float BeginObservation(Camera camera, out CameraHistory history)
        {
            EnsureGeometry();
            if (_lastInput != input)
            {
                _lastInput = input;
                ResetHistory();
            }

            history = GetHistory(camera);
            int level = Mathf.Clamp((int)probeLod, 0, VGIProbeAsset.MaxLevel);
            if (history.probeLevel != level)
            {
                history.probeLevel = level;
                history.PauseVertexUpdates();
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
