using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Mine.SSVGI.Editor
{
    public static partial class SurfacePointBaker
    {
        public sealed class LodBuildInfo
        {
            public int[] counts, emptyCells, tableLengths, tableOffsets;
            public float[] levelRadii;
            public float surfaceArea, baseSpacing;
        }

        // 从已有 LOD0 点集重排前缀并生成共享点集的分档表；不复制点数组到各档。
        public static VGIPointLayout BuildLodLayout(VGIPointLayout source, int levels, float spacingScale,
            int lodMode, out LodBuildInfo info)
        {
            if (!source || !source.mesh || !source.mesh.isReadable || source.mesh.subMeshCount != 1 ||
                source.mesh.GetTopology(0) != MeshTopology.Triangles ||
                !source.mesh.HasVertexAttribute(VertexAttribute.Normal) ||
                source.positions == null || source.normals == null ||
                source.positions.Length == 0 || source.normals.Length != source.positions.Length)
                throw new ArgumentException("Invalid LOD0 layout.");
            float baseSpacing = source.radius / RadiusScale;
            if (!(baseSpacing > 0)) throw new ArgumentException("LOD0 radius must be positive.");
            spacingScale = Mathf.Max(1.05f, spacingScale);

            int n = source.positions.Length;
            var patches = Patches(source.mesh, Vector3.one);
            var sourcePatch = new int[n];
            var sourceFace = new int[n];
            LocatePoints(patches, source.positions, sourcePatch, sourceFace);

            var patchSourceIds = new List<int>[patches.Count];
            for (int p = 0; p < patches.Count; p++) patchSourceIds[p] = new List<int>();
            for (int i = 0; i < n; i++) patchSourceIds[sourcePatch[i]].Add(i);
            var patchOrders = new List<int>[patches.Count];
            for (int p = 0; p < patches.Count; p++)
                patchOrders[p] = FarthestOrder(patchSourceIds[p], source.positions);

            var counts = new List<int>();
            int levelLimit = Mathf.Max(2, levels);
            for (int k = 0; k < levelLimit; k++)
            {
                int c = k == 0 ? n : Mathf.RoundToInt(n / Mathf.Pow(spacingScale, 2 * k));
                if (k > 0) c = Mathf.Min(c, counts[counts.Count - 1] - 1);
                c = Mathf.Min(c, n);
                if (c < 1) break;
                counts.Add(c);
            }
            int L = counts.Count;
            var perPatch = new int[L][];
            perPatch[0] = new int[patches.Count];
            for (int p = 0; p < patches.Count; p++) perPatch[0][p] = patchOrders[p].Count;
            for (int k = 1; k < L; k++)
            {
                perPatch[k] = AllocatePatchCounts(perPatch[k - 1], counts[k]);
                int total = 0;
                for (int p = 0; p < patches.Count; p++) total += perPatch[k][p];
                counts[k] = total;
            }
            var radii = new List<float>(L);
            for (int k = 0; k < L; k++)
                radii.Add(source.radius * Mathf.Sqrt((float)n / Mathf.Max(1, counts[k])));

            var points = new List<Vector3>(n);
            var normals = new List<Vector3>(n);
            var pointPatch = new List<int>(n);
            var pointFace = new List<int>(n);
            // Master order: coarse layers first, then finer additions, so every
            // stage is an exact prefix and each patch keeps its own nested order.
            for (int k = L - 1; k >= 0; k--)
            for (int p = 0; p < patches.Count; p++)
            {
                int from = k == L - 1 ? 0 : perPatch[k + 1][p];
                int to = perPatch[k][p];
                for (int r = from; r < to; r++)
                {
                    int orig = patchOrders[p][r];
                    points.Add(source.positions[orig]);
                    normals.Add(source.normals[orig].normalized);
                    pointPatch.Add(sourcePatch[orig]);
                    pointFace.Add(sourceFace[orig]);
                }
            }
            if (points.Count != n) throw new InvalidOperationException("LOD point ordering lost points.");

            // Fixed cell grid shared by every stage. Cell offsets are relative to
            // the start of each level table, so one master mesh serves all levels.
            var facePatch = new List<int>();
            var faceLocal = new List<int>();
            var faceCellN = new List<int>();
            var faceCellStart = new List<int>();
            int totalCells = 0;
            int faceCount = 0;
            foreach (var patch in patches) faceCount += patch.Count;
            for (int p = 0; p < patches.Count; p++)
            for (int fi = 0; fi < patches[p].Count; fi++)
            {
                var f = patches[p][fi];
                int nCell = Mathf.Max(1, Mathf.CeilToInt(f.Size / baseSpacing));
                facePatch.Add(p);
                faceLocal.Add(fi);
                faceCellN.Add(nCell);
                faceCellStart.Add(totalCells);
                totalCells = checked(totalCells + nCell * (nCell + 1) / 2);
            }

            var meshPositions = new List<Vector3>();
            var meshNormals = new List<Vector3>();
            var coords = new List<Vector4>();
            double area = 0;
            for (int f = 0; f < faceCount; f++)
            {
                var fce = patches[facePatch[f]][faceLocal[f]];
                int nCell = faceCellN[f];
                int start = faceCellStart[f];
                meshPositions.Add(fce.a.p); meshNormals.Add(fce.a.n); coords.Add(new Vector4(0, 0, start, nCell));
                meshPositions.Add(fce.b.p); meshNormals.Add(fce.b.n); coords.Add(new Vector4(1, 0, start, nCell));
                meshPositions.Add(fce.c.p); meshNormals.Add(fce.c.n); coords.Add(new Vector4(0, 1, start, nCell));
                area += .5 * Vector3.Cross(fce.U, fce.V).magnitude;
            }

            var patchIds = new List<int>[patches.Count];
            var patchFaces = new List<int>[patches.Count];
            for (int p = 0; p < patches.Count; p++)
            {
                patchIds[p] = new List<int>();
                patchFaces[p] = new List<int>();
            }
            for (int i = 0; i < n; i++)
            {
                int p = pointPatch[i];
                patchIds[p].Add(i);
                patchFaces[p].Add(pointFace[i]);
            }

            var allTables = new List<int>();
            var offsets = new int[L + 1];
            var tableLengths = new int[L];
            var emptyCells = new int[L];
            for (int k = 0; k < L; k++)
            {
                offsets[k] = allTables.Count;
                int count = counts[k];
                float radius = radii[k];
                float r2 = radius * radius;
                float levelSpacing = radius / RadiusScale;
                float margin2 = StepSquared(levelSpacing);
                var supports = new Support[patches.Count][];
                for (int p = 0; p < patches.Count; p++)
                    supports[p] = ReachabilityIds(patches[p], patchIds[p], points, patchFaces[p], levelSpacing);
                var table = new List<int>(totalCells + count * 16);
                table.AddRange(new int[totalCells]);
                for (int f = 0; f < faceCount; f++)
                {
                    int p = facePatch[f];
                    var fce = patches[p][faceLocal[f]];
                    int nCell = faceCellN[f];
                    int cellCursor = faceCellStart[f];
                    for (int y = 0; y < nCell; y++)
                    for (int x = 0; x < nCell - y; x++)
                    {
                        var bounds = CellBounds(fce, nCell, x, y);
                        int list = table.Count;
                        table[cellCursor++] = list;
                        table.Add(0);
                        foreach (int id in patchIds[p])
                        {
                            if (id >= count) break;
                            if (bounds.SqrDistance(points[id]) > r2) continue;
                            if (!supports[p][faceLocal[f]].Intersects(id, bounds, margin2)) continue;
                            table.Add(id);
                        }
                        int length = table.Count - list - 1;
                        table[list] = length;
                        if (length == 0) emptyCells[k]++;
                    }
                }
                tableLengths[k] = table.Count;
                allTables.AddRange(table);
            }
            offsets[L] = allTables.Count;

            var layout = ScriptableObject.CreateInstance<VGIPointLayout>();
            layout.name = source.name;
            layout.positions = points.ToArray();
            layout.normals = normals.ToArray();
            layout.radius = radii[0];
            layout.cells = totalCells;
            layout.patches = patches.Count;
            layout.table = new int[tableLengths[0]];
            Array.Copy(allTables.ToArray(), offsets[0], layout.table, 0, tableLengths[0]);
            layout.levelCounts = counts.ToArray();
            layout.levelRadii = radii.ToArray();
            layout.levelTableOffsets = offsets;
            layout.levelTables = allTables.ToArray();
            layout.surfaceArea = (float)area;
            layout.lodMode = lodMode;

            var mesh = new Mesh
            {
                name = source.mesh.name,
                indexFormat = meshPositions.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            mesh.SetVertices(meshPositions);
            mesh.SetNormals(meshNormals);
            mesh.SetUVs(3, coords);
            var indices = new int[meshPositions.Count];
            for (int i = 0; i < indices.Length; i++) indices[i] = i;
            mesh.SetTriangles(indices, 0);
            mesh.UploadMeshData(false);
            layout.mesh = mesh;

            info = new LodBuildInfo
            {
                counts = layout.levelCounts,
                emptyCells = emptyCells,
                tableLengths = tableLengths,
                tableOffsets = offsets,
                levelRadii = layout.levelRadii,
                surfaceArea = layout.surfaceArea,
                baseSpacing = baseSpacing
            };
            return layout;
        }

        // Build one progressive query table at the coarsest radius. Runtime filters
        // candidates by active point-id prefix and current continuous radius.
        public static void AttachProgressiveTable(VGIPointLayout layout)
        {
            if (!layout || !layout.HasLod || !layout.mesh || layout.positions == null || layout.mesh == null)
                throw new ArgumentException("Expected LOD layout for progressive table.");
            int n = layout.positions.Length;
            float baseSpacing = layout.radius / RadiusScale;
            if (!(baseSpacing > 0)) throw new ArgumentException("Layout radius must be positive.");
            var patches = Patches(layout.mesh, Vector3.one);
            var facePatch = new List<int>();
            var faceLocal = new List<int>();
            var faceCellN = new List<int>();
            var faceCellStart = new List<int>();
            int totalCells = 0;
            for (int p = 0; p < patches.Count; p++)
            for (int fi = 0; fi < patches[p].Count; fi++)
            {
                var f = patches[p][fi];
                int nCell = Mathf.Max(1, Mathf.CeilToInt(f.Size / baseSpacing));
                facePatch.Add(p);
                faceLocal.Add(fi);
                faceCellN.Add(nCell);
                faceCellStart.Add(totalCells);
                totalCells = checked(totalCells + nCell * (nCell + 1) / 2);
            }
            if (totalCells != layout.cells)
                throw new InvalidOperationException("Progressive table cell grid mismatch: " + totalCells + " vs " + layout.cells);

            var uv = new List<Vector4>();
            layout.mesh.GetUVs(3, uv);
            var triangles = layout.mesh.triangles;
            int faceCount = facePatch.Count;
            if (triangles.Length / 3 != faceCount || uv.Count != layout.mesh.vertexCount)
                throw new InvalidOperationException("Progressive table face count mismatch.");
            for (int f = 0; f < faceCount; f++)
            {
                int vi = triangles[f * 3];
                if ((int)uv[vi].z != faceCellStart[f] || (int)uv[vi].w != faceCellN[f])
                    throw new InvalidOperationException("Progressive table face order mismatch at " + f);
            }

            var pointPatch = new int[n];
            var pointFace = new int[n];
            LocatePoints(patches, layout.positions, pointPatch, pointFace);
            var patchIds = new List<int>[patches.Count];
            var patchFaces = new List<int>[patches.Count];
            for (int p = 0; p < patches.Count; p++)
            {
                patchIds[p] = new List<int>();
                patchFaces[p] = new List<int>();
            }
            for (int i = 0; i < n; i++)
            {
                int p = pointPatch[i];
                patchIds[p].Add(i);
                patchFaces[p].Add(pointFace[i]);
            }
            float maxRadius = layout.levelRadii[layout.levelRadii.Length - 1];
            float maxR2 = maxRadius * maxRadius;
            float supportSpacing = maxRadius / RadiusScale;
            float margin2 = StepSquared(supportSpacing);
            var supports = new Support[patches.Count][];
            for (int p = 0; p < patches.Count; p++)
                supports[p] = ReachabilityIds(patches[p], patchIds[p], new List<Vector3>(layout.positions), patchFaces[p], supportSpacing);

            var table = new List<int>(totalCells + n * 16);
            table.AddRange(new int[totalCells]);
            for (int f = 0; f < faceCount; f++)
            {
                int p = facePatch[f];
                var fce = patches[p][faceLocal[f]];
                int nCell = faceCellN[f];
                int cellCursor = faceCellStart[f];
                for (int y = 0; y < nCell; y++)
                for (int x = 0; x < nCell - y; x++)
                {
                    var bounds = CellBounds(fce, nCell, x, y);
                    int list = table.Count;
                    table[cellCursor++] = list;
                    table.Add(0);
                    foreach (int id in patchIds[p])
                    {
                        if (bounds.SqrDistance(layout.positions[id]) > maxR2) continue;
                        if (!supports[p][faceLocal[f]].Intersects(id, bounds, margin2)) continue;
                        table.Add(id);
                    }
                    table[list] = table.Count - list - 1;
                }
            }
            layout.progressiveTable = table.ToArray();
        }

        static List<int> FarthestOrder(List<int> ids, Vector3[] positions)
        {
            int m = ids.Count;
            var order = new List<int>(m);
            if (m == 0) return order;
            var used = new bool[m];
            var nearest = new float[m];
            Array.Fill(nearest, float.PositiveInfinity);
            int pick = m / 2;
            for (int t = 0; t < m; t++)
            {
                int id = ids[pick];
                order.Add(id);
                used[pick] = true;
                var p = positions[id];
                int next = -1;
                float best = -1f;
                for (int i = 0; i < m; i++)
                {
                    if (used[i]) continue;
                    float d = (positions[ids[i]] - p).sqrMagnitude;
                    if (d < nearest[i]) nearest[i] = d;
                    if (nearest[i] > best) { best = nearest[i]; next = i; }
                }
                if (t + 1 < m)
                {
                    if (next < 0) { next = 0; while (used[next]) next++; }
                    pick = next;
                }
            }
            return order;
        }

        static int[] AllocatePatchCounts(int[] previous, int target)
        {
            int P = previous.Length;
            var result = new int[P];
            int active = 0;
            for (int p = 0; p < P; p++) if (previous[p] > 0) active++;
            int min = target >= active ? 1 : 0;
            double total = 0;
            for (int p = 0; p < P; p++) total += previous[p];
            double sum = 0;
            for (int p = 0; p < P; p++)
            {
                double exact = total > 0 ? target * previous[p] / total : 0;
                int v = Mathf.Min(previous[p], (int)Math.Floor(exact));
                if (previous[p] > 0) v = Mathf.Max(v, min);
                v = Mathf.Min(v, previous[p]);
                result[p] = v;
                sum += v;
            }
            while (sum > target)
            {
                int pick = -1;
                for (int p = 0; p < P; p++)
                    if (result[p] > (previous[p] > 0 ? min : 0) && (pick < 0 || result[p] > result[pick]))
                        pick = p;
                if (pick < 0) break;
                result[pick]--;
                sum--;
            }
            while (sum < target)
            {
                int pick = -1;
                double best = -1;
                for (int p = 0; p < P; p++)
                {
                    if (result[p] >= previous[p]) continue;
                    double exact = total > 0 ? target * previous[p] / total : 0;
                    double frac = exact - result[p];
                    if (frac > best) { best = frac; pick = p; }
                }
                if (pick < 0) break;
                result[pick]++;
                sum++;
            }
            return result;
        }

        static void LocatePoints(List<List<Face>> patches, Vector3[] positions, int[] patchIds, int[] faceIds)
        {
            for (int i = 0; i < positions.Length; i++)
            {
                float best = float.PositiveInfinity;
                for (int p = 0; p < patches.Count; p++)
                for (int fi = 0; fi < patches[p].Count; fi++)
                {
                    var q = ClosestOnTriangle(patches[p][fi], positions[i]);
                    float d = (q - positions[i]).sqrMagnitude;
                    if (d < best)
                    {
                        best = d;
                        patchIds[i] = p;
                        faceIds[i] = fi;
                    }
                }
            }
        }

        // Same graph reachability as Reachability, but point ids are arbitrary
        // master indices instead of a contiguous [first, first+count) block.
        static Support[] ReachabilityIds(List<Face> patch, List<int> ids, List<Vector3> points,
            List<int> pointFaces, float spacing)
        {
            var result = new Support[patch.Count];
            for (int i = 0; i < patch.Count; i++) result[i] = new Support();
            if (patch.Count == 0 || ids.Count == 0) return result;

            var original = new Graph();
            var triangles = new int[patch.Count * 3];
            for (int i = 0; i < patch.Count; i++)
            {
                var f = patch[i];
                int a = triangles[3 * i] = original.Add(f.a, i);
                int b = triangles[3 * i + 1] = original.Add(f.b, i);
                int c = triangles[3 * i + 2] = original.Add(f.c, i);
                original.Triangle(a, b, c);
            }
            var refined = new Graph();
            for (int i = 0; i < original.Count; i++) refined.Add(original.vertices[i], -1);
            for (int i = 0; i < patch.Count; i++)
                refined.Refine(triangles[3 * i], triangles[3 * i + 1], triangles[3 * i + 2], i, StepSquared(spacing));

            float limit = spacing * (RadiusScale * 1.12f + GraphStep);
            var faceNodes = new List<int>[patch.Count];
            for (int i = 0; i < patch.Count; i++) faceNodes[i] = new List<int>();
            for (int n = 0; n < refined.Count; n++)
            foreach (int fi in refined.incident[n])
                if (fi >= 0) faceNodes[fi].Add(n);

            var dist = new float[refined.Count];
            var queue = new SortedSet<(float cost, int id)>();
            for (int k = 0; k < ids.Count; k++)
            {
                int globalId = ids[k];
                var p = points[globalId];
                int faceIndex = pointFaces[k];
                Array.Fill(dist, float.PositiveInfinity);
                queue.Clear();
                foreach (int n in faceNodes[faceIndex])
                {
                    float cost = Vector3.Distance(p, refined.P(n));
                    if (cost > limit) continue;
                    dist[n] = cost;
                    queue.Add((cost, n));
                }
                while (queue.Count > 0)
                {
                    var entry = queue.Min;
                    queue.Remove(entry);
                    if (entry.cost > dist[entry.id] + 1e-6f || entry.cost > limit) continue;
                    foreach (int j in refined.edges[entry.id])
                    {
                        float cost = entry.cost + Vector3.Distance(refined.P(entry.id), refined.P(j));
                        if (cost <= limit && cost < dist[j] - 1e-6f)
                        {
                            dist[j] = cost;
                            queue.Add((cost, j));
                        }
                    }
                }
                for (int n = 0; n < refined.Count; n++)
                {
                    if (dist[n] > limit) continue;
                    float remaining = Mathf.Max(0f, limit - dist[n]);
                    foreach (int fi in refined.incident[n])
                        if (fi >= 0) result[fi].Route(globalId, refined.P(n), remaining);
                }
                result[faceIndex].Add(globalId, p);
            }
            return result;
        }
    }
}
