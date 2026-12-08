// FbxPolygonSplitFile.Cleanup.cs — a geometry cleanup (FbxGeometryCleanup) made on the file's
// own records: polygons left out, a doubled corner left out of its polygon, unused control
// points left out. Every value of what stays is copied as it is: per-corner and per-polygon
// layers follow their corners and polygons, per-edge layers (smoothing, creases, visibility)
// their sides, per-point layers, cluster weights and shape offsets their points.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal static partial class FbxPolygonSplitFile
    {
        internal static void ApplyCleanup(string path, IReadOnlyDictionary<string, FbxCleanupPlan> plans)
            => Rewrite(path, (objects, meshes) => {
                foreach (var pair in plans)
                {
                    var mesh = meshes(pair.Key);
                    if (pair.Value.polygons != null) Reshape(mesh, pair.Value.polygons);
                    if (pair.Value.keptPoints != null) KeepPoints(objects, mesh, pair.Value.keptPoints);
                }
            });

        // The plan's polygons with the corners it names, in their order: a polygon left out takes
        // its sides with it, unless another polygon still has one; the side a doubled corner leaves
        // (its point repeated on another control point) keeps the values of the side it was, and
        // only a side that was none before is a new edge, smooth where it has a smoothing value.
        static void Reshape(Node mesh, FbxPolygonSplit plan)
        {
            var polygonNode = mesh.Child(PolygonIndexName) ?? throw new IOException("FBX has no polygon indices.");
            var (oldPoints, next, polygonCount) = ReadPolygons(polygonNode);
            if (plan.corners.Any(c => c < 0 || c >= oldPoints.Length) || plan.polygons.Any(p => p < 0 || p >= polygonCount))
                throw new IOException("FBX cleanup names corners or polygons the mesh does not have.");
            var points = plan.corners.Select(c => oldPoints[c]).ToArray();
            var newNext = CornerSuccessors(plan.sizes, points.Length);
            var vertices = mesh.Child("Vertices");
            var coordinates = vertices == null ? null : Doubles(vertices);
            var (edgeMap, oldEdgeCount) = KeptEdges(mesh.Child(EdgesName), oldPoints, next, plan.corners, points, newNext, coordinates);
            foreach (var layer in mesh.children.Where(n => n.name.StartsWith(LayerElementPrefix, StringComparison.Ordinal)))
                RemapLayer(layer, plan, oldPoints.Length, polygonCount, edgeMap, oldEdgeCount);
            int at = 0;
            foreach (int size in plan.sizes) { at += size; points[at - 1] = ~points[at - 1]; }
            SetInts(polygonNode, points);
        }

        // Each entry of the edge table whose side some polygon still has, on its own corner where
        // that corner stays with the same side, else on a corner of that side (an entry repeated
        // for each polygon along a side stays repeated, each on its polygon); then, for each side no
        // entry names, the entry of the side it stands for where corners between its two ends left
        // (the last of them to the far end: the same side in space), else a new entry. Returns, for
        // each new entry, the old entry it came from or -1.
        static (int[] map, int count) KeptEdges(Node node, int[] oldPoints, int[] oldNext, int[] oldCorners, int[] points, int[] next, double[] coordinates)
        {
            if (node == null) return (null, 0);
            var oldEdges = IntArray(node);
            var sides = new Dictionary<(int, int), int>();
            for (int c = 0; c < points.Length; ++c) sides.TryAdd(Edge(points[c], points[next[c]]), c);
            var newEdges = new List<int>();
            var originals = new List<int>();
            var named = new HashSet<(int, int)>();
            var entryOf = new Dictionary<(int, int), int>();
            var newCornerOf = new Dictionary<int, int>();
            for (int c = 0; c < points.Length; ++c) newCornerOf[oldCorners[c]] = c;
            for (int e = 0; e < oldEdges.Length; ++e)
            {
                int corner = oldEdges[e];
                if (corner < 0 || corner >= oldPoints.Length) throw new IOException("FBX has an invalid edge index.");
                var side = Edge(oldPoints[corner], oldPoints[oldNext[corner]]);
                entryOf.TryAdd(side, e);
                // On its own corner where that corner stays with the same side; else on the side's first corner.
                if (!(newCornerOf.TryGetValue(corner, out int kept) && Edge(points[kept], points[next[kept]]) == side)
                    && !sides.TryGetValue(side, out kept)) continue;
                named.Add(side);
                newEdges.Add(kept); originals.Add(e);
            }
            for (int c = 0; c < points.Length; ++c)
            {
                if (!named.Add(Edge(points[c], points[next[c]]))) continue;
                newEdges.Add(c);
                originals.Add(EntryOfCollapsedSide(oldCorners[c], oldCorners[next[c]], oldPoints, oldNext, coordinates, entryOf));
            }
            SetInts(node, newEdges.ToArray());
            return (originals.ToArray(), oldEdges.Length);
        }

        // The old entry of the side a new side stands for when corners between its ends (`from` and
        // `to`, old corners of one polygon) left: every corner left out sits on one of the two ends'
        // points, so of the old sides from `from` to `to` exactly one spans the gap, the same side in
        // space. -1 when no corner left between them, or no entry names that side.
        static int EntryOfCollapsedSide(int from, int to, int[] oldPoints, int[] oldNext, double[] coordinates, Dictionary<(int, int), int> entryOf)
        {
            if (coordinates == null || oldNext[from] == to) return -1;
            // The same place as the plan reads it (FbxGeometryCleanup's point slots): the same coordinates exactly.
            bool SamePlace(int a, int b) => (coordinates[a * 3], coordinates[a * 3 + 1], coordinates[a * 3 + 2])
                .Equals((coordinates[b * 3], coordinates[b * 3 + 1], coordinates[b * 3 + 2]));
            int found = -1;
            for (int corner = from, steps = 0; corner != to; corner = oldNext[corner], ++steps)
            {
                if (steps > oldPoints.Length) return -1;
                int after = oldNext[corner];
                if (SamePlace(oldPoints[corner], oldPoints[after])) continue;
                if (found >= 0) return -1;
                found = corner;
            }
            return found >= 0 && entryOf.TryGetValue(Edge(oldPoints[found], oldPoints[oldNext[found]]), out int e) ? e : -1;
        }

        // Only the control points of `kept` (old point per new point), renumbered in that order.
        static void KeepPoints(Node objects, Node mesh, int[] kept)
        {
            var vertices = mesh.Child("Vertices") ?? throw new IOException("FBX has no control points.");
            int oldCount = BitConverter.ToInt32(vertices.properties[0], 1) / 3;
            var newIndex = Enumerable.Repeat(-1, oldCount).ToArray();
            for (int i = 0; i < kept.Length; ++i)
            {
                if (kept[i] < 0 || kept[i] >= oldCount) throw new IOException("FBX cleanup keeps a control point the mesh does not have.");
                newIndex[kept[i]] = i;
            }
            var polygons = mesh.Child(PolygonIndexName) ?? throw new IOException("FBX has no polygon indices.");
            var renumbered = IntArray(polygons).Select(v =>
            {
                int point = newIndex[v < 0 ? ~v : v];
                if (point < 0) throw new IOException("FBX cleanup would leave out a control point a polygon uses.");
                return v < 0 ? ~point : point;
            }).ToArray();
            RemapArray(vertices, kept, oldCount, false);
            SetInts(polygons, renumbered);
            foreach (var layer in mesh.children.Where(n => n.name.StartsWith(LayerElementPrefix, StringComparison.Ordinal)))
                SplitPointLayer(layer, kept, oldCount);
            KeepPointBindings(objects, BitConverter.ToInt64(mesh.properties[0], 1), newIndex);
        }

        // Clusters, shapes and a skin's blend weights on the mesh's points keep the entries of the points that stay, renumbered.
        static void KeepPointBindings(Node objects, long meshId, int[] newIndex)
        {
            var pending = new Queue<long>(); pending.Enqueue(meshId);
            var seen = new HashSet<long> { meshId };
            while (pending.Count > 0)
            {
                long parent = pending.Dequeue();
                foreach (var child in BoundPointNodes(objects, parent))
                {
                    long id = BitConverter.ToInt64(child.properties[0], 1);
                    if (!seen.Add(id)) continue;
                    pending.Enqueue(id);
                    KeepPointBinding(child, newIndex);
                }
            }
        }

        static void KeepPointBinding(Node child, int[] newIndex)
        {
            string kind = StringValue(child.properties[2]);
            if (kind == "BlendShape" || kind == "BlendShapeChannel") return;
            if (kind != "Cluster" && kind != "Shape" && kind != "Skin") throw new IOException($"FBX cleanup cannot keep the '{kind}' deformer's points.");
            var indexNode = child.Child("Indexes");
            if (indexNode == null) return;
            var indices = IntArray(indexNode);
            var entries = new List<int>();
            var renumbered = new List<int>();
            for (int i = 0; i < indices.Length; ++i)
            {
                int v = indices[i];
                if (v < 0 || v >= newIndex.Length || newIndex[v] < 0) continue;
                entries.Add(i); renumbered.Add(newIndex[v]);
            }
            if (entries.Count == indices.Length && renumbered.SequenceEqual(indices)) return;
            // A skin's own Indexes hold its blend weights (linear against dual quaternion) by point.
            var fields = kind == "Cluster" ? new[] { "Weights" } : kind == "Skin" ? new[] { "BlendWeights" } : new[] { "Vertices", "Normals" };
            foreach (string field in fields)
            {
                var array = child.Child(field);
                if (array != null && indices.Length > 0) RemapArray(array, entries.ToArray(), indices.Length, false);
            }
            SetInts(indexNode, renumbered.ToArray());
        }
    }
}
