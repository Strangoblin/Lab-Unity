using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor.SceneManagement;
using System;
using System.Collections.Generic;
using Object = UnityEngine.Object;

namespace Mine.Surfaces.Editor
{
    /// <summary>从小屋预览场景提取静态快照。共享几何模板，只持有独立的实例矩阵与颜色。</summary>
    public sealed class CottagePreview : IDisposable
    {
        public const string ScenePath = "Assets/Mine/Scripts/SSVGIManager/Demo/EmberfallCottage.unity";
        public enum View { Original, Surface, Topology, Points, OriginalPoints, Normals }

        public sealed class Instance
        {
            public string Name;
            public Matrix4x4 Matrix;
            public Bounds Bounds;
            public Color Tint;
            public Mesh Original;
            public SurfaceMesh Surface;
            internal Mesh Display, OriginalPoints;
        }

        private readonly Dictionary<Mesh, (SurfaceMesh surface, Mesh display, Mesh originalPoints)> _templates = new();
        private readonly List<Instance> _instances = new();
        private readonly Material _material;
        private readonly MaterialPropertyBlock _properties = new();

        public IReadOnlyList<Instance> Instances => _instances;
        public int TemplateCount => _templates.Count;
        public Vector3 Center { get; set; }
        public Quaternion Rotation { get; set; }
        public float Size { get; set; }
        public Vector3 InitialCenter { get; }
        public Quaternion InitialRotation { get; }
        public float InitialSize { get; }

        // ════════════════════════════════════════════════════════════
        //  快照 — 只为可见候选实例构建模板，不保存场景和临时网格
        // ════════════════════════════════════════════════════════════

        public CottagePreview()
        {
            var scene = EditorSceneManager.OpenPreviewScene(ScenePath);
            try
            {
                _material = new Material(Shader.Find("Hidden/Mine/SurfaceMesh/CottagePreview"))
                    { hideFlags = HideFlags.HideAndDontSave };
                Camera camera = null;
                foreach (var root in scene.GetRootGameObjects())
                {
                    if (root.TryGetComponent<Camera>(out var found))
                        camera = found;
                    foreach (var filter in root.GetComponentsInChildren<MeshFilter>())
                    {
                        if (!filter.TryGetComponent<MeshRenderer>(out var renderer) ||
                            !renderer.enabled || renderer.forceRenderingOff)
                            continue;
                        Add(filter.sharedMesh, renderer);
                    }
                }

                if (!camera || _instances.Count == 0)
                    throw new InvalidOperationException("Missing camera or meshes in EmberfallCottage.");
                InitialRotation = Rotation = camera.transform.rotation;
                InitialSize = Size = camera.orthographicSize;
                var bounds = _instances[0].Bounds;
                foreach (var item in _instances)
                    bounds.Encapsulate(item.Bounds);
                var axis = camera.transform.forward;
                var origin = camera.transform.position;
                InitialCenter = Center = origin + axis * Vector3.Dot(bounds.center - origin, axis);
            }
            catch
            {
                Dispose();
                throw;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        private void Add(Mesh mesh, MeshRenderer renderer)
        {
            if (!mesh || mesh.subMeshCount != 1 || renderer.isPartOfStaticBatch)
                throw new InvalidOperationException($"Unexpected cottage geometry on {renderer.name}.");
            if (!_templates.TryGetValue(mesh, out var template))
            {
                var surface = SurfaceMeshBuilder.Build(mesh);
                template = (surface, CreateDisplayMesh(surface), CreateDisplayMesh(null, mesh));
                _templates.Add(mesh, template);
            }

            var mat = renderer.sharedMaterial;
            _instances.Add(new Instance
            {
                Name = renderer.name, Matrix = renderer.localToWorldMatrix, Bounds = renderer.bounds,
                Tint = mat && mat.HasProperty("_BaseColor") ? mat.GetColor("_BaseColor").linear : Color.gray,
                Original = mesh, Surface = template.surface, Display = template.display,
                OriginalPoints = template.originalPoints
            });
        }

        public void Dispose()
        {
            foreach (var item in _templates.Values)
            {
                Object.DestroyImmediate(item.display);
                Object.DestroyImmediate(item.originalPoints);
            }
            _templates.Clear();
            _instances.Clear();
            Object.DestroyImmediate(_material);
        }

        // ════════════════════════════════════════════════════════════
        //  预览 — 展开角点以传入重心坐标和对边类别，仅用于调试绘制
        // ════════════════════════════════════════════════════════════

        private static Mesh CreateDisplayMesh(SurfaceMesh surface, Mesh original = null)
        {
            // 原始顶点直接按源索引展开，独立于表面重建结果。
            var sourceIndices = original ? original.GetIndices(0, true) : null;
            var sourcePositions = original ? original.vertices : null;
            var sourceNormals = original ? original.normals : null;
            int count = sourceIndices?.Length ?? surface.Corners.Count;
            var vertices = new Vector3[count];
            var normals = new Vector3[count];
            var bary = new Vector3[count];
            var edges = new Vector3[count];
            var indices = new int[count];
            for (int i = 0; i < count; i++)
            {
                bary[i][i % 3] = 1;
                indices[i] = i;
                if (sourceIndices != null)
                {
                    int id = sourceIndices[i];
                    vertices[i] = sourcePositions[id];
                    normals[i] = sourceNormals.Length == 0 ? Vector3.up : sourceNormals[id];
                    continue;
                }
                var corner = surface.Corners[i];
                vertices[i] = surface.Positions[corner.Point];
                normals[i] = surface.Normals[corner.Point];
                int face = i - i % 3;
                edges[i] = new Vector3((int)surface.Corners[face + 1].Edge,
                    (int)surface.Corners[face + 2].Edge, (int)surface.Corners[face].Edge);
            }

            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.SetUVs(0, bary);
            mesh.SetUVs(1, edges);
            mesh.triangles = indices;
            return mesh;
        }

        public void Render(RenderTexture target, View view, int selected = -1)
        {
            float width = Size * target.width / target.height;
            var projection = Matrix4x4.Ortho(-width, width, -Size, Size, -80, 80);
            var worldToView = Matrix4x4.TRS(Center, Rotation, new Vector3(1, 1, -1)).inverse;
            var worldToClip = GL.GetGPUProjectionMatrix(projection, true) * worldToView;

            using var cmd = new CommandBuffer { name = "Cottage SurfaceMesh Preview" };
            cmd.SetRenderTarget(target);
            cmd.ClearRenderTarget(true, true, new Color(0.008f, 0.014f, 0.026f));
            for (int i = 0; i < _instances.Count; i++)
            {
                if (selected >= 0 && selected != i)
                    continue;
                var item = _instances[i];
                _properties.SetMatrix("_LocalToClip", worldToClip * item.Matrix);
                _properties.SetMatrix("_NormalToWorld", item.Matrix.inverse.transpose);
                _properties.SetVector("_Tint", item.Tint);
                _properties.SetInt("_View", (int)view);
                var mesh = view == View.Original ? item.Original :
                    view == View.OriginalPoints ? item.OriginalPoints : item.Display;
                cmd.DrawMesh(mesh, Matrix4x4.identity, _material, 0, 0, _properties);
            }
            Graphics.ExecuteCommandBuffer(cmd);
        }
    }
}
