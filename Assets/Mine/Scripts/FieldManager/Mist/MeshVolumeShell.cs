// ════════════════════════════════════════════════════════════
//  MeshVolumeShell — 体积包络细分盒壳网格（通用骨架）
// ════════════════════════════════════════════════════════════
using UnityEngine;
using UnityEngine.Rendering;

namespace Mine.Fields
{
    /// <summary>
    /// 体积网格化渲染的壳体网格骨架：在单位盒 [-0.5, 0.5]³ 生成封闭盒壳。
    /// 细分按三轴段数均布，Mist 的侧壁只需要一段。
    /// 三角形统一向外，供双面 Pass 同时读取进入与退出距离。
    /// </summary>
    /// <remarks>
    /// 网格只提供均匀的世界空间采样密度；顶面与底面由 Mist 的顶点阶段采样局部高度范围后位移。
    /// 顶点不存法线（渲染不使用），bounds 固定为单位盒。
    /// </remarks>
    public static class MeshVolumeShell
    {
        public const int MaxSegmentsPerAxis = 1024;
        public const int MinSegmentsPerAxis = 1;

        /// <summary>按各轴段数生成单位盒封闭壳体网格；调用方负责销毁。</summary>
        public static Mesh Create(int segX, int segY, int segZ)
        {
            segX = Mathf.Clamp(segX, MinSegmentsPerAxis, MaxSegmentsPerAxis);
            segY = Mathf.Clamp(segY, MinSegmentsPerAxis, MaxSegmentsPerAxis);
            segZ = Mathf.Clamp(segZ, MinSegmentsPerAxis, MaxSegmentsPerAxis);

            int sideX = segX + 1;
            int sideY = segY + 1;
            int sideZ = segZ + 1;
            // 顶/底 (X×Z) + 前后墙 (X×Y) + 左右墙 (Z×Y)，各自独立顶点。
            int vertexCount = 2 * sideX * sideZ + 2 * sideX * sideY + 2 * sideZ * sideY;
            int quadCount = 2 * segX * segZ + 2 * segX * segY + 2 * segZ * segY;

            var vertices = new Vector3[vertexCount];
            var indices = new int[quadCount * 6];

            // 每个面以 (origin, U, V) 参数化并按统一绕序写入：
            // p00→p01→p11 / p00→p11→p10；法线 = V×U，六组轴选取均保证朝外。
            int vertexOffset = 0;
            int indexOffset = 0;
            AddFace(vertices, indices, ref vertexOffset, ref indexOffset, segX, segZ,
                new Vector3(-0.5f, 0.5f, -0.5f), Vector3.right, Vector3.forward);
            AddFace(vertices, indices, ref vertexOffset, ref indexOffset, segX, segZ,
                new Vector3(-0.5f, -0.5f, 0.5f), Vector3.right, Vector3.back);
            AddFace(vertices, indices, ref vertexOffset, ref indexOffset, segX, segY,
                new Vector3(0.5f, -0.5f, 0.5f), Vector3.left, Vector3.up);
            AddFace(vertices, indices, ref vertexOffset, ref indexOffset, segX, segY,
                new Vector3(-0.5f, -0.5f, -0.5f), Vector3.right, Vector3.up);
            AddFace(vertices, indices, ref vertexOffset, ref indexOffset, segZ, segY,
                new Vector3(0.5f, -0.5f, -0.5f), Vector3.forward, Vector3.up);
            AddFace(vertices, indices, ref vertexOffset, ref indexOffset, segZ, segY,
                new Vector3(-0.5f, -0.5f, 0.5f), Vector3.back, Vector3.up);

            var mesh = new Mesh
            {
                name = "MeshVolumeShell_" + segX + "x" + segY + "x" + segZ,
                hideFlags = HideFlags.HideAndDontSave,
            };
            if (vertexCount > 65535)
                mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(vertices);
            mesh.SetTriangles(indices, 0, false);
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one);
            return mesh;
        }

        static void AddFace(Vector3[] vertices, int[] indices,
            ref int vertexOffset, ref int indexOffset, int segU, int segV,
            Vector3 origin, Vector3 uAxis, Vector3 vAxis)
        {
            int sideU = segU + 1;
            int sideV = segV + 1;
            float stepU = 1f / segU;
            float stepV = 1f / segV;
            for (int v = 0; v < sideV; v++)
            {
                for (int u = 0; u < sideU; u++)
                {
                    int index = vertexOffset + v * sideU + u;
                    vertices[index] = origin + uAxis * (u * stepU) + vAxis * (v * stepV);
                }
            }

            int cursor = indexOffset;
            for (int v = 0; v < segV; v++)
            {
                for (int u = 0; u < segU; u++)
                {
                    int p00 = vertexOffset + v * sideU + u;
                    int p10 = p00 + 1;
                    int p01 = p00 + sideU;
                    int p11 = p01 + 1;
                    indices[cursor++] = p00;
                    indices[cursor++] = p01;
                    indices[cursor++] = p11;
                    indices[cursor++] = p00;
                    indices[cursor++] = p11;
                    indices[cursor++] = p10;
                }
            }
            vertexOffset += sideU * sideV;
            indexOffset = cursor;
        }
    }
}
