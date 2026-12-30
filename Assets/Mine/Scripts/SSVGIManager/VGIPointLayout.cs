using UnityEngine;

namespace Mine.SSVGI
{
    /// <summary>静态表面点和重心坐标分区。TEXCOORD3 记录局部坐标、表偏移和每边分区数。</summary>
    /// <remarks>LOD 可选：positions/normals 始终是 LOD0 完整点集；每档只取前 levelCounts[k] 个点。</remarks>
    public sealed class VGIPointLayout : ScriptableObject
    {
        // Scene bakes draw the query mesh separately, preserving the original renderer.
        public Mesh sourceMesh;
        public Mesh mesh;
        public Vector3[] positions, normals;
        public float radius;
        // Each cell points to [count, local point indices...] in this same array.
        public int[] table;
        public int cells, patches;

        // Optional LOD. Empty = single level. Level 0 is the finest/full point set.
        public int[] levelCounts;
        public float[] levelRadii;
        public int[] levelTableOffsets;
        public int[] levelTables;
        public int[] progressiveTable;
        public float surfaceArea;
        public int lodMode;

        public bool HasLod => levelCounts != null && levelCounts.Length > 0;
        public int LodLevels => levelCounts != null ? levelCounts.Length : 0;
    }
}
