using UnityEngine;
using System;
using System.Collections.Generic;
using Mine.Surfaces;

namespace Mine.SSVGI
{
    /// <summary>按 Mesh 引用绑定局部探针模板。不同实例仅共享几何，不共享光照。</summary>
    [Serializable]
    public struct VGIProbeBinding
    {
        public Mesh mesh;
        public VGIProbeAsset layout;
    }

    /// <summary>导入时展开的局部空间单方向探针。运行时无需读回源网格。</summary>
    public sealed class VGIProbeAsset : ScriptableObject
    {
        [Serializable]
        public struct Sample
        {
            public Vector3 position;
            public Vector3 normal;
            public int lastLevel;
        }

        [SerializeField, HideInInspector] private Sample[] _samples;
        [SerializeField, HideInInspector] private float _spacing;
        [SerializeField, HideInInspector] private Bounds _bounds;
        [SerializeField, HideInInspector] private Hash128 _revision;

        public int Count => _samples?.Length ?? 0;
        public float Spacing => _spacing;
        public Sample this[int index] => _samples[index];
        internal Hash128 Revision => _revision;

#if UNITY_EDITOR
        public static VGIProbeAsset CreateImported(Sample[] samples, float spacing, Hash128 revision)
        {
            var asset = CreateInstance<VGIProbeAsset>();
            asset._samples = samples;
            asset._spacing = spacing;
            asset._revision = revision;
            asset._bounds = new Bounds(samples[0].position, Vector3.zero);
            foreach (var point in samples)
                asset._bounds.Encapsulate(point.position);
            return asset;
        }
#endif

        // ════════════════════════════════════════════════════════════
        //  同一邻域索引共用世界间距，拒绝拉伸、剪切及错位模板
        // ════════════════════════════════════════════════════════════
        internal bool Fits(Bounds bounds, Matrix4x4 matrix, float spacing)
        {
            if (Count == 0 || !(_spacing > 0))
                return false;
            bounds.Expand(0.002f);
            if (!bounds.Contains(_bounds.min) || !bounds.Contains(_bounds.max))
                return false;

            float ratio = _spacing / spacing;
            Vector3 x = matrix.MultiplyVector(Vector3.right) * ratio;
            Vector3 y = matrix.MultiplyVector(Vector3.up) * ratio;
            Vector3 z = matrix.MultiplyVector(Vector3.forward) * ratio;
            const float tolerance = 0.001f;
            return Mathf.Abs(x.sqrMagnitude - 1) < tolerance && Mathf.Abs(y.sqrMagnitude - 1) < tolerance &&
                Mathf.Abs(z.sqrMagnitude - 1) < tolerance && Mathf.Abs(Vector3.Dot(x, y)) < tolerance &&
                Mathf.Abs(Vector3.Dot(y, z)) < tolerance && Mathf.Abs(Vector3.Dot(z, x)) < tolerance;
        }

        internal void AppendInstance(List<SurfaceProbeSet.Probe> points, int instance, Matrix4x4 matrix)
        {
            var normalMatrix = matrix.inverse.transpose;
            for (int i = 0; i < Count; i++)
            {
                var sample = _samples[i];
                points.Add(new SurfaceProbeSet.Probe(matrix.MultiplyPoint3x4(sample.position),
                    normalMatrix.MultiplyVector(sample.normal), instance, i, sample.lastLevel));
            }
        }
    }
}
