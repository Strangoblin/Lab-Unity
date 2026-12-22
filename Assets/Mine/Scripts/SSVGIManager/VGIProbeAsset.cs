using UnityEngine;
using System;

namespace Mine.SSVGI
{
    /// <summary>接收实例直接绑定局部 VGI 顶点资产。</summary>
    [Serializable]
    public struct VGIProbeBinding
    {
        public MeshFilter filter;
        public VGIProbeAsset layout;
    }

    /// <summary>显式局部顶点，位置、方向与所属 LOD 均来自资产。</summary>
    public sealed class VGIProbeAsset : ScriptableObject
    {
        public const int MaxLevel = 2;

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

        internal bool TryGetWorldSpacing(Bounds bounds, Matrix4x4 matrix, out float spacing)
        {
            spacing = 0;
            bounds.Expand(0.002f);
            if (Count == 0 || !bounds.Contains(_bounds.min) || !bounds.Contains(_bounds.max))
                return false;

            Vector3 x = matrix.MultiplyVector(Vector3.right);
            Vector3 y = matrix.MultiplyVector(Vector3.up);
            Vector3 z = matrix.MultiplyVector(Vector3.forward);
            float scale = x.magnitude;
            spacing = _spacing * scale;
            if (!(spacing > 0) || !float.IsFinite(spacing) || matrix.determinant == 0)
                return false;
            x /= scale;
            y /= scale;
            z /= scale;
            const float tolerance = 0.001f;
            return Mathf.Abs(y.sqrMagnitude - 1) < tolerance && Mathf.Abs(z.sqrMagnitude - 1) < tolerance &&
                Mathf.Abs(Vector3.Dot(x, y)) < tolerance && Mathf.Abs(Vector3.Dot(y, z)) < tolerance &&
                Mathf.Abs(Vector3.Dot(z, x)) < tolerance;
        }
    }
}
