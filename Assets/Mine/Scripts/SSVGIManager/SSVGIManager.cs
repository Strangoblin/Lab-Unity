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
        public enum DisplayMode { VertexGI, ScreenTemporal, ScreenCurrent, BaseOnly, Samples, Age, VertexDistribution,
            ScreenInput, FragOutput, PointCoverage, ObservedCoverage, CandidateCount, PointWeights, PeakWeight }
        public enum GIMode { Static, Dynamic, Hybrid }
        public enum InputMode { DiffuseGI, KnownColors }
        public enum VertexUpdateRate { EveryFrame = 1, Every2Frames = 2, Every4Frames = 4 }
        public enum PointLodMode { Stage = 0, Progressive = 1 }

        [Tooltip("Optional. Leave unassigned to use the Scene View and Base Game cameras automatically.")]
        public Camera samplingCamera;
        // Serialized output of the editor bake. Older scenes keep their explicit
        // receiver set until their first static bake. Raw SSGI also reads this set.
        [HideInInspector] public MeshFilter[] receivers = Array.Empty<MeshFilter>();
        [HideInInspector] public VGIPointLayout[] pointLayouts = Array.Empty<VGIPointLayout>();
        [HideInInspector] public bool staticBake;
        [HideInInspector] public int[] receiverLayoutIndices = Array.Empty<int>();
        public bool UsesStaticReceivers => staticBake || receivers == null || receivers.Length == 0;

        void Reset() => staticBake = true;

        internal VGIPointLayout LayoutFor(int receiver, Mesh mesh, bool batched)
        {
            // Static batching can replace sharedMesh with a combined mesh. The baked
            // index still identifies the original object-space query surface.
            if (staticBake && receiverLayoutIndices != null && receiver < receiverLayoutIndices.Length)
            {
                int id = receiverLayoutIndices[receiver];
                if (pointLayouts != null && (uint)id < (uint)pointLayouts.Length)
                {
                    var entry = pointLayouts[id];
                    if (entry && (batched || entry.mesh == mesh || entry.sourceMesh == mesh)) return entry;
                }
            }
            if (batched) return null;
            if (pointLayouts != null)
                foreach (var layout in pointLayouts)
                    if (layout && (layout.mesh == mesh || layout.sourceMesh == mesh))
                        return layout;
            return null;
        }

        public GIMode giMode = GIMode.Static;
        public LayerMask dynamicLayers = ~0;
        public bool updateStaticGI = true;
        [Range(1f, 64f)] public float staticWeight = 8f;
        [Range(0f, 1f)] public float staticConfidence = .015f;

        public bool IncludesReceiver(GameObject obj) => obj.isStatic ||
            (giMode != GIMode.Static && (dynamicLayers.value & (1 << obj.layer)) != 0);

        internal StaticGICache StaticGI { get; } = new();
        public void ClearStaticGI() => StaticGI.Dispose();
        public Vector4[] ReadStaticForValidation(MeshFilter filter) => StaticGI.Read(filter);

        public DisplayMode display = DisplayMode.VertexGI;
        [Tooltip("Vertex Distribution dot radius in pixels. Cyan = observed, amber = missing or expired.")]
        [Range(.5f, 4)] public float vertexRadius = 1.2f;
        public InputMode input = InputMode.DiffuseGI;
        [Min(0)] public float intensity = 1;
        [Tooltip("Refresh vertex DiffuseGI history at this interval after the first eight observations.")]
        public VertexUpdateRate vertexUpdateRate = VertexUpdateRate.EveryFrame;
        [Min(0.01f)] public float timeConstant = 0.5f;
        [Min(0.001f)] public float maxDepthError = 0.055f;
        [Min(0)] public float holdSeconds = 1.5f;
        [Min(0.01f)] public float staleFadeSeconds = 1f;
        [Tooltip("Use prefix levels from VGIPointLayout. Disable to keep full LOD0.")]
        public bool enablePointLod = true;
        [Tooltip("Target screen pixels between active GI points. Larger = coarser.")]
        [Range(1f, 200f)] public float lodPixelSpacing = 32f;
        [Tooltip("Hysteresis margin on point count boundaries.")]
        [Range(0f, .5f)] public float lodHysteresis = .15f;
        [Tooltip("Visible front-facing fraction of surface area.")]
        [Range(.1f, 2f)] public float lodVisibilityFactor = .5f;
        [Tooltip("Camera render frames for a full fade in or out in Stage and Progressive. 0 switches immediately.")]
        [Range(0, 120)] public int lodWarmupUpdates = 16;
        [Tooltip("Stage uses baked discrete level tables; Progressive uses one master table with continuous active count and radius.")]
        public PointLodMode lodMode = PointLodMode.Progressive;
        [Tooltip("-1 = automatic. 0..levels-1 forces a LOD level (0 = full point set).")]
        public int lodOverride = -1;

        // The offscreen validation driver uses a fixed observation clock.
        public float StepSecondsOverride { get; set; }
        public int ActiveVertexCount => Geometry.HistoryCount;
        public int SharedVertexCount => Geometry.Vertices?.count ?? 0;
        public int BatchCount => Geometry.Batches.Count;
        public uint Frame => _lastGameHistory?.frame ?? 0;
        public float SampleTime => _lastGameHistory?.sampleTime ?? 0;

        internal VGIReceiverGeometry Geometry { get; } = new();

        [StructLayout(LayoutKind.Sequential)]
        public struct VertexHistory
        {
            public Vector3 mean;
            public uint count;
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
            public int? vertexOnlySettings;
            public readonly Dictionary<MeshFilter, PointLod> lod = new();
            public float[] phases;
            public GraphicsBuffer pointPhases;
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
                lod.Clear();
                PauseVertexUpdates();
            }

            public void PauseVertexUpdates() => lastVertexFrame = 0;

            public bool NeedsVertexUpdate(uint interval) =>
                vertexObservations < 8 || lastVertexFrame == 0 || _vertexInterval != interval ||
                frame - lastVertexFrame >= interval;

            public float RecordVertexObservation(uint interval, float frameStep)
            {
                float elapsed = lastVertexFrame == 0 || _vertexInterval != interval
                    ? frameStep : sampleTime - _lastVertexTime;
                vertexObservations++;
                lastVertexFrame = frame;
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
                // Trace settings invalidate radiance, independently of spatial LOD.
                vertices?.Dispose();
                vertices = null;
                vertexObservations = 0;
                PauseVertexUpdates();
            }

            public void ReleaseBuffer()
            {
                pointPhases?.Dispose();
                pointPhases = null;
                phases = null;
                lod.Clear();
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
            Geometry.Dispose();
            ClearStaticGI();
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

        // Call after editing a Mesh in place. Assigning a different Mesh is detected automatically.
        public void RefreshGeometry()
        {
            Geometry.Dispose();
            ClearStaticGI();
            ResetHistory();
        }

        VertexHistory[] _zeros = Array.Empty<VertexHistory>();

        internal void InvalidateRange(int start, int count)
        {
            if (_zeros.Length < count)
                _zeros = new VertexHistory[count];
            foreach (var history in _cameraHistories)
            {
                history.vertices?.SetData(_zeros, 0, start, count);
                history.PauseVertexUpdates();
            }
        }

        internal bool UsesPointLayouts => staticBake || pointLayouts?.Length > 0;
        internal void EnsureGeometry() => Geometry.Sync(this);

        internal float BeginObservation(Camera camera, out CameraHistory history)
        {
            EnsureGeometry();
            if (_lastInput != input)
            {
                _lastInput = input;
                ResetHistory();
            }

            history = GetHistory(camera);
            double now = Time.realtimeSinceStartupAsDouble;
            float dt = StepSecondsOverride > 0 ? StepSecondsOverride : (float)(now - history.lastTime);
            history.lastTime = now;
            dt = Mathf.Clamp(dt, 1f / 240f, 0.1f);
            history.frame++;
            history.sampleTime += dt;
            return dt;
        }

        // A prefix target preserves non-increasing phase by point ID, even on reversal.
        // Only [solid, active) needs a fractional weight in the shader.
        internal sealed class PointLod
        {
            public bool progressive;
            public int targetLevel, displayLevel, targetCount, solid, active;
            public float mass;

            public static float Weight(float t) => t * t * (3f - 2f * t);

            public void Advance(float[] phases, int offset, float step, ref int dirtyStart, ref int dirtyEnd)
            {
                int first = Mathf.Min(solid, targetCount);
                int end = Mathf.Max(active, targetCount);
                if (first == end) return;
                dirtyStart = Mathf.Min(dirtyStart, offset + first);
                dirtyEnd = Mathf.Max(dirtyEnd, offset + end);
                solid = active = first;
                double sum = first;
                for (int i = first; i < end; i++)
                {
                    float t = Mathf.MoveTowards(phases[offset + i], i < targetCount ? 1f : 0f, step);
                    // Snap numerical residue so N steps always reach the exact endpoint.
                    t = t < 1e-5f ? 0f : t > 1f - 1e-5f ? 1f : t;
                    phases[offset + i] = t;
                    if (t == 1f) solid++;
                    if (t > 0f) active++;
                    sum += Weight(t);
                }
                mass = (float)sum;
            }
        }

        // Called once per receiver draw frame, including frames without a GI observation.
        internal bool UpdatePointLod(CameraHistory history, int pixelHeight)
        {
            var camera = history.camera;
            int height = pixelHeight > 0 ? pixelHeight : Mathf.Max(1, camera.scaledPixelHeight);
            float projection = height * Mathf.Abs(camera.projectionMatrix.m11) * .5f;
            float spacing = Mathf.Max(1f, lodPixelSpacing);
            int dirtyStart = Geometry.HistoryCount, dirtyEnd = 0;
            bool gatherNewPoints = false;
            if (history.pointPhases == null)
            {
                history.phases = new float[Geometry.HistoryCount];
                history.pointPhases = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Geometry.HistoryCount, sizeof(float));
            }
            foreach (var batch in Geometry.Batches)
            {
                if (batch.lodCounts == null || !batch.Visible(camera.cullingMask)) continue;
                if (!enablePointLod)
                {
                    history.lod.Remove(batch.filter);
                    continue;
                }
                bool progressive = lodMode == PointLodMode.Progressive && batch.progressiveQuery != null;
                bool reset = !history.lod.TryGetValue(batch.filter, out var state) || state.progressive != progressive;
                if (reset)
                {
                    state = new PointLod { progressive = progressive };
                    history.lod[batch.filter] = state;
                    Array.Clear(history.phases, batch.firstHistory, batch.stride);
                }

                var counts = batch.lodCounts;
                int last = counts.Length - 1;
                var matrix = batch.matrices[0];
                var bounds = batch.mesh.bounds;
                var center = matrix.MultiplyPoint3x4(bounds.center);
                float eyeDepth = Vector3.Dot(center - camera.transform.position, camera.transform.forward);
                float radius = matrix.MultiplyVector(bounds.extents).magnitude;
                // A surface entirely behind the camera has no projected density.
                // Clamping it to the near plane would silently promote it to LOD0.
                if (!reset && eyeDepth + radius < camera.nearClipPlane && (progressive || lodOverride < 0))
                    continue;
                float depth = camera.orthographic ? 1f : Mathf.Max(camera.nearClipPlane, eyeDepth);
                float pxPerMeter = projection / depth;
                bool tiny = radius * pxPerMeter < 2f;
                float needed = lodVisibilityFactor * Mathf.Max(0f, batch.layout.surfaceArea) * pxPerMeter * pxPerMeter
                    / (spacing * spacing);
                if (progressive)
                {
                    state.targetCount = tiny ? counts[last] : Mathf.Clamp(Mathf.RoundToInt(needed), counts[last], batch.stride);
                }
                else
                {
                    int level = state.targetLevel;
                    if (lodOverride >= 0) level = Mathf.Min(lodOverride, last);
                    else if (tiny) level = last;
                    else
                    {
                        while (level < last && needed <= counts[level + 1] * (1f - lodHysteresis)) level++;
                        while (level > 0 && needed > counts[level] * (1f + lodHysteresis)) level--;
                    }
                    state.targetLevel = level;
                    state.targetCount = counts[level];
                    gatherNewPoints |= !reset && state.targetCount > state.solid;
                }
                float step = reset || lodWarmupUpdates <= 0 ? 1f : 1f / lodWarmupUpdates;
                state.Advance(history.phases, batch.firstHistory, step, ref dirtyStart, ref dirtyEnd);
                if (state.solid == state.active) state.displayLevel = state.targetLevel;
            }
            if (dirtyEnd > dirtyStart)
                history.pointPhases.SetData(history.phases, dirtyStart, dirtyStart, dirtyEnd - dirtyStart);
            return gatherNewPoints;
        }

        PointLod ReadLod(Camera camera, MeshFilter filter)
        {
            var history = camera ? _cameraHistories.Find(item => item.camera == camera) : _lastGameHistory;
            return history != null && filter && history.lod.TryGetValue(filter, out var state) ? state : null;
        }

        public int ReadLodProgressiveCount(Camera camera, MeshFilter filter)
        {
            var state = ReadLod(camera, filter);
            return state != null && state.progressive ? state.targetCount : 0;
        }

        public float ReadLodEffectiveCount(Camera camera, MeshFilter filter) => ReadLod(camera, filter)?.mass ?? 0f;
        public int ReadLodDisplayLevel(Camera camera, MeshFilter filter) => ReadLod(camera, filter)?.displayLevel ?? 0;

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
