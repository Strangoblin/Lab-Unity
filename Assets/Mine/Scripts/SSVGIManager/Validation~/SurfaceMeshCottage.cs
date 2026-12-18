// Edit Mode, unityctl script execute -f Assets/Mine/Scripts/SSVGIManager/Validation~/SurfaceMeshCottage.cs
using UnityEngine;
using UnityEditor;
using Mine.Surfaces;
using Mine.Surfaces.Editor;
using System;
using System.IO;
using System.Linq;
using Object = UnityEngine.Object;
using Edge = Mine.Surfaces.SurfaceMesh.EdgeKind;

public static class Script
{
    public static object Main()
    {
        CheckSeams();
        CheckProbeRules();
        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        int previews = UnityEditor.SceneManagement.EditorSceneManager.previewSceneCount;
        using var preview = new CottagePreview();
        Require(scene == UnityEngine.SceneManagement.SceneManager.GetActiveScene() &&
            previews == UnityEditor.SceneManagement.EditorSceneManager.previewSceneCount, "Scene not restored");
        var totals = new int[6];
        int vertices = 0, triangles = 0, points = 0;
        foreach (var item in preview.Instances)
        {
            var s = item.Surface;
            var source = item.Original.vertices;
            var indices = item.Original.triangles;
            Require(s.SkippedFaces == 0 && s.SkippedSubmeshes == 0 && s.Corners.Count == indices.Length,
                "Unexpected skipped geometry on " + item.Name);
            vertices += source.Length;
            triangles += s.Faces.Count;
            points += s.Positions.Count;
            for (int i = 0; i < indices.Length; i++)
            {
                var c = s.Corners[i];
                Require(c.SourceVertex == indices[i] && s.Positions[c.Point].Equals(source[indices[i]]), "Position");
                Require(Mathf.Abs(s.Normals[c.Point].magnitude - 1) < 0.0001f, "Normal");
                int j = c.Opposite;
                if (j < 0 || i < j) totals[(int)c.Edge]++;
                Require((j >= 0) == (c.Edge == Edge.Interior || c.Edge == Edge.Rejoined), "Connection");
                if (j >= 0)
                    Require(s.Corners[j].Opposite == i && j / 3 != i / 3 && s.Corners[j].Edge == c.Edge &&
                        s.Corners[SurfaceMesh.Next(j)].Point == c.Point, "Adjacency");
            }
            for (int i = 0; i < s.Faces.Count; i++)
            {
                Require(s.Faces[i].Triangle == i && s.Faces[i].Submesh == 0, "Face mapping");
                var expected = source[indices[3*i]] * 0.5f + source[indices[3*i+1]] * 0.25f + source[indices[3*i+2]] * 0.25f;
                Require((expected - s.Evaluate(i, new Vector2(0.25f, 0.25f))).sqrMagnitude < 1e-10f, "Sample");
            }
        }

        Require(preview.Instances.Count == 29 && preview.TemplateCount == 28 &&
            vertices == 23064 && triangles == 9790 && points == 17088 &&
            totals.SequenceEqual(new[] {3737,2988,1496,13968,0,456}), "Cottage baseline");
        var stones = preview.Instances.Where(i => i.Name.StartsWith("Shared receiver")).ToArray();
        Require(stones.Length == 2 && stones[0].Surface == stones[1].Surface && stones[0].Matrix != stones[1].Matrix,
            "Shared instance");
        var coarse = preview.Instances.Single(i => i.Original.vertexCount == 4).Surface;
        Require(coarse.Positions.Count == 4 && coarse.Corners.Count(c => c.Edge == Edge.Open) == 4, "Terrace");
        var fine = preview.Instances.Single(i => i.Original.vertexCount == 675).Surface;
        Require(fine.Positions.Count == 675 && fine.Corners.Count(c => c.Edge == Edge.Open) == 100, "Fine terrace");
        var uniform = CheckSampling(preview);
        var levels = CheckLevels(preview);

        var output = "tmp/sessions/" + DateTime.Now.ToString("yyyy-MM-dd") + "-surface-" + Guid.NewGuid().ToString("N").Substring(0,8) + "/output";
        Directory.CreateDirectory(output);
        var target = RenderTexture.GetTemporary(1200, 800, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var image = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
        var old = RenderTexture.active;
        var report = new System.Text.StringBuilder();
        report.AppendLine(uniform);
        report.AppendLine(levels);
        CheckCottageProbes(preview, report);
        try
        {
            Color32[] original = null;
            int cyan = int.MaxValue;
            foreach (CottagePreview.View view in Enum.GetValues(typeof(CottagePreview.View)))
            {
                preview.Render(target, view);
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                File.WriteAllBytes(Path.Combine(output, view + ".png"), image.EncodeToPNG());
                var data = image.GetPixels32();
                if (original == null) original = data;
                int different = 0, coverage = 0, silhouette = 0;
                for (int i = 0; i < data.Length; i++)
                {
                    if (!original[i].Equals(data[i])) different++;
                    if (!data[i].Equals(data[0])) coverage++;
                    if (original[i].Equals(original[0]) != data[i].Equals(data[0])) silhouette++;
                }
                report.AppendLine($"{view} coverage={coverage} diff={different} silhouette={silhouette}");
                Require(coverage > 0 && silhouette == 0, "Unexpected coverage for " + view);
                Require(view <= CottagePreview.View.Surface ? different == 0 : different > 0, "Unexpected output for " + view);
                if (view == CottagePreview.View.Uniform)
                    CheckMarkers(data);
                if (view == CottagePreview.View.Probes)
                    Require(data.Any(c => c.r > 220 && c.g > 130 && c.b < 100) &&
                        data.Any(c => c.g > 220 && c.b > 220 && c.r < 120), "Shared and single markers");
            }
            preview.ShowCoverage = true;
            preview.Render(target, CottagePreview.View.Probes);
            RenderTexture.active = target;
            image.ReadPixels(new Rect(0,0,target.width,target.height), 0, 0);
            File.WriteAllBytes(Path.Combine(output, "ProbeCoverage.png"), image.EncodeToPNG());
            var coveragePixels = image.GetPixels32();
            Require(coveragePixels.Any(c => c.g > 225 && c.r < 100 && c.b < 170) &&
                coveragePixels.Any(c => c.r > 225 && c.g < 100 && c.b < 140), "Coverage colors");
            preview.ShowCoverage = false;
            for (int level = 1; level <= 2; level++)
            {
                preview.Level = level;
                preview.Render(target, CottagePreview.View.Uniform);
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0,0,target.width,target.height), 0, 0);
                File.WriteAllBytes(Path.Combine(output, $"LOD{level}.png"), image.EncodeToPNG());
                CheckMarkers(image.GetPixels32());
                preview.Render(target, CottagePreview.View.Probes);
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0,0,target.width,target.height), 0, 0);
                File.WriteAllBytes(Path.Combine(output, $"Probes{level}.png"), image.EncodeToPNG());
            }
            preview.Level = 0;
            preview.Render(target, CottagePreview.View.Probes, 0);
            Require(preview.GetProbes(0).GetLayer(0).CrossInstance == 0, "Isolated selection");
            preview.SetSpacing(0.4f);
            Require(preview.GetSamples(0).Sampling.Spacing == 0.4f, "Spacing refresh");
            Require(preview.GetProbes(0).Set.Anchors.Count == preview.GetSamples(0).Count(0), "Stale probe buffer");
            preview.Render(target, CottagePreview.View.Uniform, 0);

            void CheckMarkers(Color32[] pixels)
            {
                int n = pixels.Count(c => c.g > 220 && c.b > 220 && c.r < 120);
                Require(n > 0 && n < cyan, "LOD marker count");
                cyan = n;
                report.AppendLine($"LOD {preview.Level} marker pixels {n}");
            }
            var shader = Shader.Find("Hidden/Mine/SurfaceMesh/CottagePreview");
            Require(shader && !ShaderUtil.ShaderHasError(shader), "Preview shader");
        }
        finally
        {
            RenderTexture.active = old;
            RenderTexture.ReleaseTemporary(target);
            Object.DestroyImmediate(image);
        }
        report.AppendLine($"{vertices} vertices, {triangles} triangles, {points} points, edges={string.Join(",", totals)}");
        report.AppendLine(output);
        return report.ToString();
    }

    static void CheckProbeRules()
    {
        var set = new SurfaceProbeSet(new[]
        {
            new SurfaceProbeSet.Anchor(Vector3.zero, Vector3.up, 0, 0, 2),
            new SurfaceProbeSet.Anchor(Vector3.right * 0.12f, Vector3.up, 1, 0, 0),
            new SurfaceProbeSet.Anchor(Vector3.left * 0.12f, Vector3.up, 2, 0, 0),
            new SurfaceProbeSet.Anchor(Vector3.zero, Vector3.down, 0, 1, 1),
            new SurfaceProbeSet.Anchor(Vector3.up * 0.05f, Vector3.up, 0, 2, 0),
            new SurfaceProbeSet.Anchor(Vector3.zero, Vector3.forward, 0, 3, 0)
        }, 0.2f);
        Require(set.Count(0) == 5 && set.Count(1) == 2 && set.Count(2) == 1, "Cluster gates");
        Require(set.Owners[0] == set.Owners[1] && set.Owners[0] != set.Owners[2], "Chained merge");
        Require(set.Find(Vector3.zero, Vector3.down, 0) == set.Owners[3] &&
            set.Find(Vector3.zero, Vector3.down, 2) == -1 &&
            set.Find(Vector3.up * 0.05f, Vector3.up, 2) == -1, "Direction and plane rejection");

        var light = new Vector4[set.Anchors.Count];
        light[0] = new Vector4(1, 0, 0, 0.75f);
        light[1] = new Vector4(0, 0, 1, 0.25f);
        light[3] = new Vector4(0, 0, 0, 1);
        var output = new Vector4[set.Count(0)];
        set.Resolve(0, light, output);
        Require(output[0] == new Vector4(0.75f, 0, 0.25f, 1) && output[set.Owners[3]].w == 1 &&
            output[set.Owners[2]] == Vector4.zero, "RGB, valid black or missing");
        set.Resolve(2, light, output);
        Require(output[0] == light[0] && output.Skip(1).All(c => c == Vector4.zero), "Inactive observations");
    }

    static void CheckCottageProbes(CottagePreview preview, System.Text.StringBuilder report)
    {
        var probes = preview.GetProbes();
        var set = probes.Set;
        var repeated = new SurfaceProbeSet(set.Anchors, preview.Spacing);
        Require(set.Owners.SequenceEqual(repeated.Owners), "Unstable probe assignment");
        for (int i = 0; i < set.Anchors.Count; i++)
        {
            var a = set.Anchors[i];
            var p = set.Probes[set.Owners[i]];
            var seed = set.Anchors[p.AnchorIndex];
            var delta = a.Position - seed.Position;
            Require(set.Owners[i] < set.Count(a.LastLevel) && seed.LastLevel >= a.LastLevel &&
                delta.magnitude <= set.Radius + 0.00001f &&
                Vector3.Dot(a.Normal, seed.Normal) >= SurfaceProbeSet.NormalThreshold &&
                Mathf.Abs(Vector3.Dot(a.Normal,delta)) <= set.PlaneTolerance &&
                Mathf.Abs(Vector3.Dot(seed.Normal,delta)) <= set.PlaneTolerance, "Invalid probe membership");
        }
        for (int level = 0; level <= 2; level++)
        {
            var layer = probes.GetLayer(level);
            Require(layer.Samples == preview.Instances.Sum(item => item.Samples.Count(level)) &&
                layer.Samples > set.Count(level) && layer.Shared >= layer.CrossInstance &&
                layer.MatchedArea > 0 && layer.MatchedArea < layer.EmptyArea, "Cottage sharing");
            report.AppendLine($"Probes {level}: {layer.Samples}->{set.Count(level)}, shared {layer.Shared}, cross-instance {layer.CrossInstance}, empty face candidates {layer.MatchedTriangles}/{layer.EmptyTriangles}, area {layer.MatchedArea:F2}/{layer.EmptyArea:F2}");
        }
    }

    static string CheckLevels(CottagePreview preview)
    {
        Require(SurfaceSampleLod.Select(5.5f,0) == 0 && SurfaceSampleLod.Select(5.5f,1) == 1 &&
            SurfaceSampleLod.Select(1,0) == 2 && SurfaceSampleLod.Select(10,2) == 0, "LOD hysteresis");
        var report = new System.Text.StringBuilder();
        int previousCount = int.MaxValue;
        for (int level = 0; level <= 2; level++)
        {
            int total = 0, empty = 0;
            double emptyArea = 0;
            Vector3[] terrace = null;
            for (int i = 0; i < preview.Instances.Count; i++)
            {
                var item = preview.Instances[i];
                var s = item.Surface;
                var lod = preview.GetSamples(i);
                var grid = lod.Sampling;
                int count = lod.Count(level);
                total += count;
                Require(count > 0 && count <= lod.Count(Math.Max(0, level - 1)), "Nested count");
                var ids = lod.Indices.Take(count).ToArray();
                Require(ids.Distinct().Count() == count && lod.Count(0) == grid.Points.Count, "Sample IDs");
                var used = new bool[grid.PatchCount];
                foreach (int id in ids)
                {
                    var sample = grid.Points[id];
                    Require(grid.PatchByFace[sample.Face] == sample.Patch, "Sample ownership");
                    used[sample.Patch] = true;
                }
                empty += lod.EmptyPatches(level);
                Require(used.Count(b => !b) == lod.EmptyPatches(level), "Patch count");
                for (int face = 0; face < s.Faces.Count; face++)
                {
                    if (used[grid.PatchByFace[face]]) continue;
                    int a = 3*face;
                    Vector3 Vertex(int k) => item.Matrix.MultiplyVector(s.Positions[s.Corners[a+k].Point]);
                    emptyArea += 0.5 * Vector3.Cross(Vertex(1)-Vertex(0),Vertex(2)-Vertex(0)).magnitude;
                }
                if (item.Original.vertexCount != 4 && item.Original.vertexCount != 675) continue;
                var pts = ids.Select(j => s.Evaluate(grid.Points[j].Face, grid.Points[j].BC)).ToArray();
                if (terrace != null)
                    Require(pts.Length == terrace.Length && terrace.All(a => pts.Any(b => (a-b).sqrMagnitude < 1e-8f)),
                        "LOD differs between terraces");
                terrace = pts;
            }
            Require(total < previousCount, "LOD did not reduce count");
            previousCount = total;
            report.AppendLine($"LOD {level}: {total} samples, terrace {terrace.Length}, empty {empty}, area {emptyArea:F2}");
        }
        return report.ToString();
    }

    static string CheckSampling(CottagePreview preview)
    {
        const float spacing = 0.2f;
        int points = 0, patches = 0, empty = 0;
        float area = 0;
        var terrace = new System.Collections.Generic.List<Vector3[]>();
        foreach (var item in preview.Instances)
        {
            var s = item.Surface;
            var grid = SurfaceSampling.Build(s, item.Matrix, spacing);
            points += grid.Points.Count;
            area += grid.Area;
            patches += grid.PatchCount;
            empty += grid.PatchCount - grid.Points.Select(p => p.Patch).Distinct().Count();
            Require(grid.Points.Count > 0, "Empty instance");
            foreach (var p in grid.Points)
                Require(p.Face >= 0 && p.Face < s.Faces.Count && p.BC.x >= 0 && p.BC.y >= 0 &&
                    p.BC.x + p.BC.y <= 1.000001f, "Barycentric coordinates");
            if (item.Original.vertexCount == 10368)
                Require(Math.Abs(grid.Points.Count * spacing * spacing / grid.Area - 1) < 0.1f, "Roof density");
            if (item.Original.vertexCount != 4 && item.Original.vertexCount != 675)
                continue;
            var positions = grid.Points.Select(p => s.Evaluate(p.Face, p.BC)).ToArray();
            Require(positions.Length == 525, "Terrace density");
            foreach (var a in positions)
                Require(positions.Count(b => (a - b).magnitude < spacing - 0.0001f) == 1, "Cell collision");
            terrace.Add(positions);
            var scaled = SurfaceSampling.Build(s, Matrix4x4.Scale(new Vector3(2, 1, 1)), spacing);
            Require(Math.Abs(scaled.Area - 2 * grid.Area) < 0.001f &&
                Math.Abs(scaled.Points.Count - 2 * positions.Length) < 50, "World scale");
            var repeat = SurfaceSampling.Build(s, item.Matrix, spacing);
            Require(grid.Points.SequenceEqual(repeat.Points), "Unstable sample order");
        }
        Require(terrace.Count == 2 && terrace[0].All(a => terrace[1].Any(b => (a-b).sqrMagnitude < 1e-8f)),
            "Tessellation affected terrace positions");
        Require(Math.Abs(points * spacing * spacing / area - 1) < 0.05f, "Cottage density");
        return $"Uniform: {points} on {area:F2} square units, empty patches {empty}/{patches}, A/B 525 each";
    }

    static void CheckSeams()
    {
        var mesh = new Mesh();
        try
        {
            mesh.vertices = new[]{Vector3.zero, Vector3.right, Vector3.up, Vector3.up, Vector3.right,
                Vector3.one - Vector3.forward, Vector3.forward};
            mesh.triangles = new[]{0,1,2,3,4,5,0,0,1};
            var s = SurfaceMeshBuilder.Build(mesh);
            Require(s.Positions.Count == 4 && s.Corners[1].Edge == Edge.Rejoined && s.SkippedFaces == 1, "Seam");
            mesh.triangles = new[]{0,1,2,3,4,6};
            Require(SurfaceMeshBuilder.Build(mesh).Corners[1].Edge == Edge.Hard, "Crease");
            mesh.triangles = new[]{0,1,2,3,4,5,3,4,6};
            Require(SurfaceMeshBuilder.Build(mesh).Corners.Count(c => c.Edge == Edge.Ambiguous) == 3, "Non-manifold");
            mesh.triangles = new[]{0,1,2,2,1,0};
            Require(SurfaceMeshBuilder.Build(mesh).Positions.Count == 6, "Back-to-back triangle");
            mesh.triangles = new[]{0,1,2,2,5,6};
            Require(SurfaceMeshBuilder.Build(mesh).Positions.Count == 6, "Point contact");
            mesh.subMeshCount = 2;
            mesh.SetTriangles(new[]{0,1,2}, 0);
            mesh.SetTriangles(new[]{0,1,2}, 1, true, 3);
            s = SurfaceMeshBuilder.Build(mesh);
            Require(s.Corners[1].Edge == Edge.Submesh && s.Corners[3].SourceVertex == 3, "Submesh");
        }
        finally { Object.DestroyImmediate(mesh); }
    }

    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
