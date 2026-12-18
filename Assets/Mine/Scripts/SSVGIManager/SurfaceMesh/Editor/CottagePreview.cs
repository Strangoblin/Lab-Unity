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
        public enum View { Original, Surface, Topology, Points, OriginalPoints, Normals, Uniform, Probes }
        public enum ProbeView { Active, Omitted, Empty }
        public ProbeView ProbeMode { get; set; }
        private CottageProbes _probes;
        public const float DefaultSpacing = 0.2f;
        public int Level { get; set; }
        public float Spacing { get; private set; } = DefaultSpacing;

        public sealed class Instance
        {
            public string Name;
            public Matrix4x4 Matrix;
            public Bounds Bounds;
            public Color Tint;
            public Mesh Original;
            public SurfaceMesh Surface;
            internal Mesh Display, OriginalPoints;
            internal GraphicsBuffer Buffer;
            public SurfaceSampleLod Samples { get; internal set; }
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
            _probes?.Dispose();
            foreach (var item in _instances)
                item.Buffer?.Dispose();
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
        //  均布预处理 — 间距改变时才重建，变更 LOD 只调整绘制数量
        // ════════════════════════════════════════════════════════════

        public void SetSpacing(float spacing)
        {
            if (!float.IsFinite(spacing) || spacing <= 0)
                throw new ArgumentOutOfRangeException(nameof(spacing));
            if (Spacing == spacing)
                return;
            Spacing = spacing;
            _probes?.Dispose();
            _probes = null;
            foreach (var item in _instances)
            {
                item.Buffer?.Dispose();
                item.Buffer = null;
                item.Samples = null;
            }
        }

        public SurfaceSampleLod GetSamples(int index)
        {
            var item = _instances[index];
            return item.Samples ??= new SurfaceSampleLod(SurfaceSampling.Build(item.Surface, item.Matrix, Spacing));
        }

        public CottageProbes GetProbes(int selected = -1)
        {
            if (_probes != null && _probes.Selection != selected)
            {
                _probes.Dispose();
                _probes = null;
            }
            return _probes ??= new CottageProbes(this, selected);
        }

        private void DrawSamples(CommandBuffer cmd, int index, Matrix4x4 clip, RenderTexture target)
        {
            var item = _instances[index];
            var lod = GetSamples(index);
            int count = lod.Count(Level);
            if (count == 0)
                return;
            if (item.Buffer == null)
            {
                var data = new Vector4[2 * lod.Indices.Count];
                var s = item.Surface;
                for (int i = 0; i < lod.Indices.Count; i++)
                {
                    var sample = lod.Sampling.Points[lod.Indices[i]];
                    int a = sample.Face * 3;
                    var p = s.Positions[s.Corners[a].Point];
                    var n = Vector3.Cross(s.Positions[s.Corners[a+1].Point] - p, s.Positions[s.Corners[a+2].Point] - p);
                    data[2*i] = s.Evaluate(sample.Face, sample.BC);
                    data[2*i+1] = n.normalized;
                }
                item.Buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, data.Length, 16);
                item.Buffer.SetData(data);
            }
            DrawMarkers(cmd, clip * item.Matrix, target, item.Buffer, count);
        }

        private void DrawMarkers(CommandBuffer cmd, Matrix4x4 matrix, RenderTexture target, GraphicsBuffer buffer, int count)
        {
            if (count == 0)
                return;
            _properties.Clear();
            _properties.SetBuffer("_Samples", buffer);
            _properties.SetMatrix("_LocalToClip", matrix);
            _properties.SetMatrix("_PlaneToClip", matrix.inverse.transpose);
            _properties.SetVector("_PixelSize", new Vector4(2f / target.width, 2f / target.height, 0, 0));
            cmd.DrawProcedural(Matrix4x4.identity, _material, 1, MeshTopology.Triangles, count * 6, 1, _properties);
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
            _properties.Clear();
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
            if (view == View.Uniform || (view == View.Probes && ProbeMode != ProbeView.Empty))
                for (int i = 0; i < _instances.Count; i++)
                    if (selected < 0 || i == selected)
                        DrawSamples(cmd, i, worldToClip, target);
            if (view == View.Probes)
            {
                if (ProbeMode == ProbeView.Empty)
                {
                    var layer = GetProbes(selected).GetLayer(Level);
                    DrawMarkers(cmd, worldToClip, target, layer.Coverage, layer.EmptyTriangles);
                }
                else if (ProbeMode == ProbeView.Omitted)
                {
                    var layer = GetProbes(selected).GetOmitted(Level);
                    DrawMarkers(cmd, worldToClip, target, layer.OmittedMarkers, layer.Omitted);
                }
            }
            Graphics.ExecuteCommandBuffer(cmd);
        }
    }
}
