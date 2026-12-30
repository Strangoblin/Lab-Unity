using System;
using System.Collections.Generic;
using UnityEngine;

namespace Mine.SSVGI.Editor
{
    public static partial class SurfacePointBaker
    {
        public enum Sampling { Chord, Geodesic, Weighted, Direct }

        /// <summary>Editor-only measurements, indexed by the original mesh or refined graph.</summary>
        public sealed class Analysis
        {
            public Vector3[] original, nodes;
            public int[] triangles, landmarks, ab, bc, ca, region, owner, seeds;
            public float[] importance, distance;
            public float[] confidence, residual;
            public float diameter, maxRadius;
        }

        // Each graph belongs to one connected smooth patch. The original graph is frozen before subdivision.
        sealed class Graph
        {
            public readonly List<Sample> vertices = new();
            public readonly List<HashSet<int>> edges = new();
            public readonly List<float> area = new();
            public readonly List<HashSet<int>> incident = new();
            readonly Dictionary<Vector3Int, int> index = new();
            public float[] density;
            public int Count => vertices.Count;
            public Vector3 P(int i) => vertices[i].p;

            public int Add(Sample s, int source)
            {
                var key = Vector3Int.RoundToInt(s.p * 100000);
                if (index.TryGetValue(key, out int id)) return id;
                index.Add(key, id = Count);
                vertices.Add(s);
                incident.Add(new HashSet<int> {source});
                area.Add(0);
                edges.Add(new HashSet<int>());
                return id;
            }

            void Connect(int i, int j)
            {
                edges[i].Add(j);
                edges[j].Add(i);
            }

            public void Triangle(int a, int b, int c)
            {
                Connect(a,b);
                Connect(b,c);
                Connect(c,a);
                float share = Vector3.Cross(P(b) - P(a), P(c) - P(a)).magnitude / 6;
                area[a] += share;
                area[b] += share;
                area[c] += share;
            }

            // Normal change per metre is stronger on tight bends. Inward bends get extra density.
            public void Measure(bool weighted, float spacing)
            {
                density = new float[Count];
                for (int i = 0; i < Count; i++)
                {
                    float risk = 0;
                    if (weighted)
                    foreach (int j in edges[i])
                    {
                        var e = P(j) - P(i);
                        var dn = vertices[j].n - vertices[i].n;
                        float k = (dn.magnitude * .24f + Mathf.Max(0, -Vector3.Dot(e.normalized, dn)) * .38f)
                            / Mathf.Max(.00001f, e.magnitude);
                        risk = Mathf.Max(risk, k * spacing);
                    }
                    density[i] = 1 + Mathf.Min(.75f, risk);
                }
            }

            // Bisect only the longest edge. Shared midpoint identities stitch adjacent faces.
            public void Refine(int a, int b, int c, int source, float limit2)
            {
                float ab = (P(b)-P(a)).sqrMagnitude;
                float bc = (P(c)-P(b)).sqrMagnitude;
                float ca = (P(a)-P(c)).sqrMagnitude;
                if (Mathf.Max(ab, Mathf.Max(bc, ca)) <= limit2)
                {
                    Triangle(a,b,c);
                    incident[a].Add(source);
                    incident[b].Add(source);
                    incident[c].Add(source);
                    return;
                }
                if (bc > ab && bc >= ca) (a,b,c) = (b,c,a);
                else if (ca > ab && ca > bc) (a,b,c) = (c,a,b);
                int m = Add(new Sample((P(a)+P(b))*.5f, (vertices[a].n+vertices[b].n)*.5f), source);
                if (m == a || m == b) throw new ArgumentException("Subdivision exceeds weld precision.");
                Refine(a,m,c,source,limit2);
                Refine(m,b,c,source,limit2);
            }
        }

        // Incremental multi-source Dijkstra. Only improved distances propagate after an insertion.
        sealed class Field
        {
            readonly Graph graph;
            readonly SortedSet<(float cost, int id)> queue = new();
            public readonly float[] distance;
            public readonly int[] owner, previous;

            public Field(Graph g)
            {
                graph = g;
                distance = new float[g.Count];
                owner = new int[g.Count];
                previous = new int[g.Count];
                Array.Fill(distance, float.PositiveInfinity);
            }

            public void Insert(int seed, int label, float limit = float.PositiveInfinity)
            {
                if (distance[seed] == 0) return;
                distance[seed] = 0;
                previous[seed] = -1;
                owner[seed] = label;
                queue.Add((0,seed));
                while (queue.Count > 0)
                {
                    var entry = queue.Min;
                    queue.Remove(entry);
                    int i = entry.id;
                    if (entry.cost > distance[i]) continue;
                    foreach (int j in graph.edges[i])
                    {
                        float cost = entry.cost + Vector3.Distance(graph.P(i),graph.P(j))
                            * .5f * (graph.density[i] + graph.density[j]);
                        if (cost > limit || cost >= distance[j]) continue;
                        previous[j] = i;
                        distance[j] = cost;
                        owner[j] = label;
                        queue.Add((cost,j));
                    }
                }
            }

            public int Farthest()
            {
                int id = 0;
                for (int i = 1; i < distance.Length; i++)
                    if (distance[i] > distance[id]) id = i;
                if (float.IsInfinity(distance[id])) throw new ArgumentException("Disconnected surface graph.");
                return id;
            }

            public int[] Path(int end)
            {
                var path = new List<int>();
                for (int i = end; i >= 0; i = previous[i]) path.Add(i);
                path.Reverse();
                return path.ToArray();
            }
        }

        static Analysis Landmarks(Graph mesh, int[] triangles)
        {
            int start = 0;
            for (int i = 1; i < mesh.Count; i++)
                if (mesh.P(i).sqrMagnitude > mesh.P(start).sqrMagnitude) start = i;
            var sweep = new Field(mesh);
            sweep.Insert(start,0);
            int a = sweep.Farthest();
            var fromA = new Field(mesh);
            fromA.Insert(a,0);
            int b = fromA.Farthest();
            var ab = fromA.Path(b);
            var fromPath = new Field(mesh);
            foreach (int node in ab) fromPath.Insert(node,0);
            int c = fromPath.Farthest();
            if (fromPath.distance[c] <= 0) throw new ArgumentException("No off-path vertex.");
            var fromB = new Field(mesh);
            fromB.Insert(b,0);
            var ca = fromA.Path(c);
            Array.Reverse(ca);
            return new Analysis
            {
                original = mesh.vertices.ConvertAll(s => s.p).ToArray(), triangles = triangles,
                landmarks = new[] {a,b,c}, ab = ab, bc = fromB.Path(c), ca = ca, diameter = fromA.distance[b]
            };
        }

        // Split the largest uncovered graph region. Final samples are surface representatives of
        // the resulting cells, chosen only after all regions and their weighted areas are known.
        static void Partition(Graph g, Analysis trace, int budget, List<Vector3> points,
            List<Vector3> directions, out int[] representatives)
        {
            if (budget > g.Count) throw new ArgumentException("Too few graph nodes for requested regions.");
            var field = new Field(g);
            trace.seeds = new int[budget];
            for (int i = 0; i < budget; i++)
            {
                int seed = i < 3 ? trace.landmarks[i] : field.Farthest();
                field.Insert(seed, i);
                trace.seeds[i] = seed;
                if (i == 2)
                {
                    trace.region = (int[])field.owner.Clone();
                    trace.distance = (float[])field.distance.Clone();
                }
            }
            trace.nodes = g.vertices.ConvertAll(v=>v.p).ToArray();
            trace.importance = g.density;
            trace.owner = field.owner;
            trace.maxRadius = field.distance[field.Farthest()];
            var center = new Vector3[budget];
            var sum = new float[budget];
            for (int i = 0; i < g.Count; i++)
            {
                int k = field.owner[i];
                float mass = g.area[i] * g.density[i] * g.density[i];
                center[k] += mass * g.P(i);
                sum[k] += mass;
            }
            representatives = new int[budget];
            var best = new float[budget];
            Array.Fill(best, float.PositiveInfinity);
            for (int i = 0; i < g.Count; i++)
            {
                int k = field.owner[i];
                float d = (g.P(i) - center[k]/sum[k]).sqrMagnitude;
                if (d >= best[k]) continue;
                best[k] = d;
                representatives[k] = i;
            }
            foreach (int i in representatives)
            {
                points.Add(g.P(i));
                directions.Add(g.vertices[i].n);
            }
        }

        static Analysis SampleGraph(List<Face> patch, float spacing, Sampling mode, int budget,
            List<Vector3> points, List<Vector3> directions, out Support[] reachable)
        {
            var mesh = new Graph();
            var triangles = new int[patch.Count * 3];
            for (int i = 0; i < patch.Count; i++)
            {
                var f = patch[i];
                int a = triangles[3*i] = mesh.Add(f.a,i);
                int b = triangles[3*i+1] = mesh.Add(f.b,i);
                int c = triangles[3*i+2] = mesh.Add(f.c,i);
                mesh.Triangle(a,b,c);
            }
            mesh.Measure(mode == Sampling.Weighted, spacing);
            var trace = Landmarks(mesh, triangles);
            var refined = new Graph();
            for (int i = 0; i < mesh.Count; i++) refined.Add(mesh.vertices[i],-1);
            for (int i = 0; i < patch.Count; i++)
                refined.Refine(triangles[3*i], triangles[3*i+1], triangles[3*i+2], i, StepSquared(spacing));
            refined.Measure(mode == Sampling.Weighted, spacing);
            Partition(refined, trace, budget, points, directions, out var reps);
            reachable = ReachableFaces(patch.Count, refined, reps, spacing);
            return trace;
        }

        // Record only locally reachable witnesses on each face. Spatial proximity alone lets
        // a ball wrap around a tight fold even when the surface path is much longer.
        sealed class Support
        {
            readonly Dictionary<int, List<(Vector3 p, float remaining)>> routes = new();
            public void Route(int id, Vector3 p, float remaining)
            {
                if (!routes.TryGetValue(id,out var list)) routes[id] = list = new();
                list.Add((p,remaining));
            }
            readonly Dictionary<int, List<Vector3>> locations = new();
            public void Add(int id, Vector3 p)
            {
                if (!locations.TryGetValue(id, out var list)) locations[id] = list = new List<Vector3>();
                list.Add(p);
            }
            public bool Intersects(int id, Bounds cell, float margin2)
            {
                if (routes.TryGetValue(id,out var paths))
                    foreach (var path in paths)
                        if (cell.SqrDistance(path.p) <= path.remaining*path.remaining) return true;
                if (locations.TryGetValue(id, out var list))
                    foreach (var p in list)
                        if (cell.SqrDistance(p) <= margin2) return true;
                return false;
            }
        }

        static Support[] ReachableFaces(int count, Graph g, int[] reps, float spacing)
        {
            var result = new Support[count];
            for (int i = 0; i < count; i++) result[i] = new Support();
            // Physical distance for interpolation, independently of the density used to split regions.
            g.Measure(false,spacing);
            // Allow 12% edge-path detour and one graph step at the edge of a query cell.
            float limit = spacing * (RadiusScale * 1.12f + GraphStep);
            for (int k = 0; k < reps.Length; k++)
            {
                var field = new Field(g);
                field.Insert(reps[k], 0, limit);
                for (int node = 0; node < g.Count; node++)
                    if (field.distance[node] <= limit)
                        foreach (int face in g.incident[node])
                            if (face >= 0) result[face].Add(k,g.P(node));
            }
            return result;
        }
    }
}
