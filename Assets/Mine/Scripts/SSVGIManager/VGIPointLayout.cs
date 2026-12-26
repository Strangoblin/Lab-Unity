using UnityEngine;

namespace Mine.SSVGI
{
    /// <summary>静态表面点和重心坐标分区。TEXCOORD3 记录局部坐标、表偏移和每边分区数。</summary>
    public sealed class VGIPointLayout : ScriptableObject
    {
        public Mesh mesh;
        public Vector3[] positions, normals;
        public float radius;
        // Each cell points to [count, local point indices...] in this same array.
        public int[] table;
        public int cells, patches;
    }
}
