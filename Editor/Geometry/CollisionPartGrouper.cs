using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>Group disconnected geometry by proximity and principal plane.
    /// This preserves independently oriented structures before convex decomposition.</summary>
    internal static class CollisionPartGrouper
    {
        internal sealed class Part
        {
            internal readonly List<int> indices = new List<int>();
            internal readonly List<Vector3> points = new List<Vector3>();
            internal Vector3 normal;
            internal Bounds bounds;
            internal readonly List<Part> elements = new List<Part>();
            internal IEnumerable<Part> Elements
            {
                get
                {
                    if (elements.Count == 0) yield return this;
                    else foreach (var element in elements) yield return element;
                }
            }
        }

        /// <summary>The parts of a mesh; none for a mesh whose faces have no area.</summary>
        internal static List<Part> Group(Vector3[] vertices, int[] indices, float gapRatio, float angle)
        {
            if (indices.Length == 0) return new List<Part>();
            float tolerance = CollisionWeld.Tolerance(vertices);
            var slots = CollisionWeld.Slots(vertices, tolerance, out _, out _);
            int faceCount = indices.Length / 3;
            var forest = new DisjointSet(faceCount);
            var edgeFace = new Dictionary<(int, int), int>();
            // UV/normal seams share geometric edges. A single shared point does
            // not make two shells one manifold element.
            for (int f = 0; f < faceCount; f++)
            {
                for (int k = 0; k < 3; k++)
                {
                    int a = slots[indices[f * 3 + k]], b = slots[indices[f * 3 + (k + 1) % 3]];
                    if (a == b) continue;
                    var edge = a < b ? (a, b) : (b, a);
                    if (edgeFace.TryGetValue(edge, out int other)) forest.Union(f, other);
                    else edgeFace.Add(edge, f);
                }
            }
            var parts = new List<Part>();
            var rootToPart = new Dictionary<int, int>();
            var pointSets = new List<HashSet<Vector3>>();
            for (int f = 0; f < faceCount; f++)
            {
                // A face with two corners at one place is a leftover of the modelling or of an export: no part of its own, and
                // no edge more in the part it hangs on. Compared exactly: a face a hair wide taken out of a part leaves a crack.
                if (Collapsed(vertices[indices[f * 3]], vertices[indices[f * 3 + 1]], vertices[indices[f * 3 + 2]])) continue;
                int root = forest.Find(f);
                if (!rootToPart.TryGetValue(root, out int part))
                {
                    part = parts.Count;
                    rootToPart.Add(root, part);
                    parts.Add(new Part());
                    pointSets.Add(new HashSet<Vector3>(ExactVector3Comparer.Instance));
                }
                for (int k = 0; k < 3; k++)
                {
                    int index = indices[f * 3 + k];
                    parts[part].indices.Add(index);
                    var point = vertices[index];
                    if (!pointSets[part].Add(point)) continue;
                    if (parts[part].points.Count == 0) parts[part].bounds = new Bounds(point, Vector3.zero);
                    else parts[part].bounds.Encapsulate(point);
                    parts[part].points.Add(point);
                }
            }
            // Nothing convex can be made of a part no wider than a line, and one such part would fail the whole mesh.
            parts.RemoveAll(part => !HasWidth(vertices, part, tolerance));
            if (parts.Count == 0) return parts;
            Vector3 min = parts[0].points[0], max = min;
            foreach (var part in parts)
                foreach (var point in part.points)
                {
                    min = Vector3.Min(min, point);
                    max = Vector3.Max(max, point);
                }
            foreach (var part in parts)
                MeshGeometry.PrincipalExtents(part.points, out part.normal);
            float gap = (max - min).magnitude * gapRatio;
            if (gap <= 0 || parts.Count < 2) return parts;
            var groups = new DisjointSet(parts.Count);
            float cosine = Mathf.Cos(angle * Mathf.Deg2Rad);
            var order = new List<int>();
            for (int i = 0; i < parts.Count; i++) order.Add(i);
            order.Sort((a, b) => parts[a].bounds.min.x.CompareTo(parts[b].bounds.min.x));
            var surfaces = new TriangleBvh[parts.Count];
            // Sweep broad phase, then exact triangle-surface proximity. Vertex
            // sampling alone misses vertex-to-face and edge-to-edge approaches.
            for (int n = 0; n < order.Count; n++)
            {
                int a = order[n];
                for (int m = n + 1; m < order.Count; m++)
                {
                    int b = order[m];
                    if (parts[b].bounds.min.x > parts[a].bounds.max.x + gap) break;
                    if (groups.Connected(a, b)) continue;
                    if (Mathf.Abs(Vector3.Dot(parts[a].normal, parts[b].normal)) < cosine) continue;
                    if (MeshGeometry.BoundsDistance(parts[a].bounds, parts[b].bounds) > gap) continue;
                    if (surfaces[b] == null) surfaces[b] = new TriangleBvh(vertices, parts[b].indices.ToArray());
                    if (SurfacesNear(vertices, parts[a].indices, surfaces[b], gap)) groups.Union(a, b);
                }
            }
            var merged = new List<Part>();
            rootToPart.Clear();
            for (int i = 0; i < parts.Count; i++)
            {
                int root = groups.Find(i);
                if (!rootToPart.TryGetValue(root, out int group))
                {
                    group = merged.Count;
                    rootToPart.Add(root, group);
                    merged.Add(new Part());
                }
                Absorb(merged[group], parts[i]);
            }
            foreach (var part in merged) MeshGeometry.PrincipalExtents(part.points, out part.normal);
            return merged;
        }

        static bool Collapsed(Vector3 a, Vector3 b, Vector3 c) => a.Equals(b) || b.Equals(c) || a.Equals(c);

        // Its faces' area over its length, against what the weld tells from one point: an area of 0 would miss a line aslant
        // to the axes, whose cross products are rounding.
        static bool HasWidth(Vector3[] vertices, Part part, float tolerance)
        {
            float area = 0;
            for (int i = 0; i < part.indices.Count; i += 3)
            {
                Vector3 a = vertices[part.indices[i]], b = vertices[part.indices[i + 1]], c = vertices[part.indices[i + 2]];
                area += Vector3.Cross(b - a, c - a).magnitude;
            }
            return area > tolerance * part.bounds.size.magnitude;
        }

        static bool SurfacesNear(Vector3[] positions, List<int> indices, TriangleBvh target, float gap)
        {
            for (int f = 0; f < indices.Count; f += 3)
                if (target.HasTriangleWithin(positions[indices[f]], positions[indices[f + 1]], positions[indices[f + 2]], gap)) return true;
            return false;
        }

        /// <summary>Parts beyond this many are first joined in runs along the longest axis,
        /// so the pairwise pass stays near a few million distances.</summary>
        internal const int MaxPairwiseParts = 2048;

        /// <summary>
        /// Joins groups until no more than <paramref name="budget"/> remain, the nearest
        /// first (the gap between their bounds; ties go to the lower indices), so a hull
        /// budget smaller than the number of groups is met instead of refused. Returns how
        /// many groups were joined into others; the result keeps the groups' first-seen order.
        /// </summary>
        internal static List<Part> MergeToBudget(List<Part> groups, int budget, out int merged)
        {
            merged = 0;
            budget = Mathf.Max(1, budget);
            if (groups.Count <= budget) return groups;
            var runs = groups.Count > MaxPairwiseParts ? JoinRuns(groups, MaxPairwiseParts) : groups;
            merged = groups.Count - runs.Count;
            var sets = new DisjointSet(runs.Count);
            int remaining = runs.Count;
            foreach (var pair in PairsByGap(runs))
            {
                if (remaining <= budget) break;
                if (sets.Union(pair.a, pair.b)) remaining--;
            }
            var labels = sets.Labels(out int count);
            var result = new List<Part>(count);
            for (int i = 0; i < count; i++) result.Add(null);
            for (int i = 0; i < runs.Count; i++)
            {
                if (result[labels[i]] == null) result[labels[i]] = new Part();
                else merged++;
                Absorb(result[labels[i]], runs[i]);
            }
            foreach (var part in result) MeshGeometry.PrincipalExtents(part.points, out part.normal);
            return result;
        }

        struct Pair { internal float gap; internal int a, b; }

        static List<Pair> PairsByGap(List<Part> parts)
        {
            var pairs = new List<Pair>(parts.Count * (parts.Count - 1) / 2);
            for (int a = 0; a < parts.Count; a++)
                for (int b = a + 1; b < parts.Count; b++)
                    pairs.Add(new Pair { gap = MeshGeometry.BoundsDistance(parts[a].bounds, parts[b].bounds), a = a, b = b });
            pairs.Sort(ByGap);
            return pairs;
        }

        static int ByGap(Pair x, Pair y)
        {
            int order = x.gap.CompareTo(y.gap);
            if (order == 0) order = x.a.CompareTo(y.a);
            if (order == 0) order = x.b.CompareTo(y.b);
            return order;
        }

        // Too many groups for pairwise gaps: neighbours along the longest axis of the whole
        // model are joined in equal runs first. Deterministic: ties keep the input order.
        static List<Part> JoinRuns(List<Part> groups, int runCount)
        {
            var all = groups[0].bounds;
            foreach (var part in groups) all.Encapsulate(part.bounds);
            var size = all.size;
            int axis = 2;
            if (size.x >= size.y && size.x >= size.z) axis = 0;
            else if (size.y >= size.z) axis = 1;
            var order = new List<int>(groups.Count);
            for (int i = 0; i < groups.Count; i++) order.Add(i);
            order.Sort((x, y) => {
                int c = groups[x].bounds.center[axis].CompareTo(groups[y].bounds.center[axis]);
                return c != 0 ? c : x.CompareTo(y);
            });
            var runs = new List<Part>(runCount);
            for (int r = 0; r < runCount; r++)
            {
                int from = (int)((long)r * order.Count / runCount), to = (int)((long)(r + 1) * order.Count / runCount);
                var run = new Part();
                for (int n = from; n < to; n++) Absorb(run, groups[order[n]]);
                runs.Add(run);
            }
            return runs;
        }

        static void Absorb(Part into, Part part)
        {
            if (into.points.Count == 0) into.bounds = part.bounds;
            else into.bounds.Encapsulate(part.bounds);
            foreach (var element in part.Elements) into.elements.Add(element);
            into.indices.AddRange(part.indices);
            into.points.AddRange(part.points);
        }
    }
}
