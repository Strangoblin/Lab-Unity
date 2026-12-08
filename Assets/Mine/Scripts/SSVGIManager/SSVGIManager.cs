using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Mine.SSVGI
{
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class SSVGIManager : MonoBehaviour
    {
        public enum DisplayMode { VertexGI, ScreenTemporal, ScreenCurrent, BaseOnly, Samples, Age }
        public enum InputMode { DiffuseGI, KnownColors }

        public Camera samplingCamera;
        public MeshFilter[] receivers = Array.Empty<MeshFilter>();
        public DisplayMode display = DisplayMode.VertexGI;
        public InputMode input = InputMode.DiffuseGI;
        [Header("Contribution Strengths")]
        [Min(0)] public float intensity = 1;
        [Range(0, 10)] public float aoIntensity;
        [Range(0, 10)] public float specularIntensity;
        [Header("Vertex History")]
        [Min(0.01f)] public float timeConstant = 0.5f;
        [Min(0.001f)] public float maxDepthError = 0.055f;
        [Min(0)] public float holdSeconds = 1.5f;
        [Min(0.01f)] public float staleFadeSeconds = 1f;

        // The offscreen validation driver uses a fixed observation clock.
        public float StepSecondsOverride { get; set; }
        public uint Frame { get; private set; }
        public float SampleTime { get; private set; }

        internal int VertexCount { get; private set; }
        internal GraphicsBuffer Anchors { get; private set; }
        internal GraphicsBuffer History { get; private set; }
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
            public AnchorPair[] localAnchors;
            public Matrix4x4 matrix;
            public uint generation;
            public uint uploadedGeneration;
            public bool available;
        }

        static readonly List<SSVGIManager> Owners = new();
        readonly List<Receiver> _entries = new();
        MeshFilter[] _registered = Array.Empty<MeshFilter>();
        readonly HashSet<MeshFilter> _unsupported = new();
        InputMode _lastInput;
        double _lastTime;
        bool _ready;

        void OnEnable()
        {
            Owners.Add(this);
            _lastTime = Time.realtimeSinceStartupAsDouble;
        }

        void OnDisable()
        {
            Owners.Remove(this);
            Release();
        }

        internal static SSVGIManager Find(Camera camera)
        {
            foreach (var owner in Owners)
                if (owner && owner.samplingCamera == camera && owner.gameObject.scene == camera.gameObject.scene)
                    return owner;
            return null;
        }

        public void ResetHistory()
        {
            foreach (var entry in _entries)
                entry.generation++;
            Frame = 0;
            SampleTime = 0;
            _lastTime = Time.realtimeSinceStartupAsDouble;
        }

        public VertexHistory[] ReadHistoryForValidation()
        {
            var result = new VertexHistory[VertexCount];
            History?.GetData(result);
            return result;
        }

        internal float BeginObservation()
        {
            bool rebuild = !_ready || receivers.Length != _registered.Length;
            for (int i = 0; !rebuild && i < receivers.Length; i++)
                rebuild = receivers[i] != _registered[i];
            foreach (var entry in _entries)
                rebuild |= !entry.filter || !entry.renderer || entry.filter.sharedMesh != entry.mesh ||
                    entry.mesh.vertexCount != entry.localAnchors.Length;
            if (rebuild)
                Rebuild();

            if (_lastInput != input)
            {
                _lastInput = input;
                ResetHistory();
            }

            double now = Time.realtimeSinceStartupAsDouble;
            float dt = StepSecondsOverride > 0 ? StepSecondsOverride : (float)(now - _lastTime);
            _lastTime = now;
            dt = Mathf.Clamp(dt, 1f / 240f, 0.1f);
            Frame++;
            SampleTime += dt;
            return dt;
        }

        internal void RefreshReceivers()
        {
            foreach (var entry in _entries)
            {
                var current = entry.renderer.localToWorldMatrix;
                bool available = IsAvailable(entry.renderer);
                if (entry.matrix == current && entry.generation == entry.uploadedGeneration && entry.available == available)
                    continue;
                if (entry.matrix != current)
                {
                    entry.matrix = current;
                    entry.generation++;
                }
                entry.available = available;
                Upload(entry);
            }
        }

        bool IsAvailable(MeshRenderer renderer) => renderer.enabled && renderer.gameObject.activeInHierarchy &&
            (samplingCamera.cullingMask & (1 << renderer.gameObject.layer)) != 0;

        void Rebuild()
        {
            Release();
            _registered = (MeshFilter[])receivers.Clone();
            _ready = true;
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
                    matrix = renderer.localToWorldMatrix, generation = 1, localAnchors = BuildAnchors(mesh),
                    available = IsAvailable(renderer)
                };
                VertexCount += mesh.vertexCount;
                _entries.Add(entry);
            }

            if (VertexCount == 0)
                return;
            Anchors = new GraphicsBuffer(GraphicsBuffer.Target.Structured, VertexCount, Marshal.SizeOf<AnchorPair>());
            History = new GraphicsBuffer(GraphicsBuffer.Target.Structured, VertexCount, Marshal.SizeOf<VertexHistory>());
            History.SetData(new VertexHistory[VertexCount]);
            foreach (var entry in _entries)
                Upload(entry);
            Frame = 0;
            SampleTime = 0;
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
                return new Vector4(position.x, position.y, position.z, entry.available ? value.w : 0);
            }
            Vector4 TransformNormal(Vector4 value)
            {
                Vector3 normal = normalMatrix.MultiplyVector(value).normalized;
                return new Vector4(normal.x, normal.y, normal.z, entry.generation);
            }
        }

        void Release()
        {
            Anchors?.Dispose();
            History?.Dispose();
            Anchors = null;
            History = null;
            VertexCount = 0;
            _entries.Clear();
            _ready = false;
        }
    }
}
