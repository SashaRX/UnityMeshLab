// FbxGeometryCleanup.cs — the geometry faults of an FBX's own meshes, found and removed in the
// file as edits of its polygons: a corner that repeats the point before it (a quad that is a
// triangle), a polygon without area, a polygon that repeats another one (the same points in the
// same winding, on the same material), and a control point no polygon uses. Unity's import
// hides most of them (it shows no face without area and no unused point), so they are read
// from the file, never from Unity's mesh.
//
// What stays keeps everything the file holds for it: the polygons in their order, their corners
// in their winding and every per-corner, per-polygon, per-edge and per-point value, smoothing,
// skin weights and blend shapes included (the edit is made on the file's own records through
// FbxPolygonSplitFile; nothing is re-exported). A polygon only loses a repeated corner: no
// triangulation, no new diagonal.

using System;
using System.Collections.Generic;
using System.Linq;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System.IO;
using Autodesk.Fbx;
using UnityEditor;
#endif

namespace SashaRX.UnityMeshLab
{
    /// <summary>The geometry faults <see cref="FbxGeometryCleanup"/> removes from an FBX.</summary>
    [Flags]
    internal enum FbxCleanupFaults
    {
        None = 0,
        /// <summary>A corner at the point of the corner before it: the corner goes, the polygon keeps its shape.</summary>
        DoubledCorners = 1,
        /// <summary>A polygon without area (its corners on a line, or fewer than three points): it goes.</summary>
        FlatPolygons = 2,
        /// <summary>A polygon on the points of an earlier one in the same winding and on the same material: it goes, the first stays.</summary>
        RepeatedPolygons = 4,
        /// <summary>A control point no polygon uses: it goes, with its per-point values, weights and shape offsets.</summary>
        UnusedPoints = 8,
        All = DoubledCorners | FlatPolygons | RepeatedPolygons | UnusedPoints,
    }

    /// <summary>What a cleanup changes in one mesh, and how much of each fault it removes.</summary>
    internal sealed class FbxCleanupPlan
    {
        /// <summary>The polygons that stay and the corners they keep; null when every polygon stays whole.</summary>
        public FbxPolygonSplit polygons;
        /// <summary>The old control point of each point that stays, in order; null when every point stays.</summary>
        public int[] keptPoints;
        public int doubledCorners, flatPolygons, repeatedPolygons, unusedPoints;

        public bool Changes => polygons != null || keptPoints != null;
        public int Faults => doubledCorners + flatPolygons + repeatedPolygons + unusedPoints;

        /// <summary>The plan in words, each fault it removes with its count ("" when it removes none).</summary>
        public string Words()
        {
            var parts = new List<string>();
            if (flatPolygons > 0) parts.Add(MeshValidation.Plural(flatPolygons, "polygon", "polygons") + " without area");
            if (repeatedPolygons > 0) parts.Add(MeshValidation.Plural(repeatedPolygons, "repeated polygon", "repeated polygons"));
            if (doubledCorners > 0) parts.Add(MeshValidation.Plural(doubledCorners, "doubled corner", "doubled corners"));
            if (unusedPoints > 0) parts.Add(MeshValidation.Plural(unusedPoints, "unused point", "unused points"));
            return string.Join(", ", parts);
        }
    }

    internal static class FbxGeometryCleanup
    {
        /// <summary>
        /// What removing <paramref name="fixes"/> changes in a mesh of <paramref name="points"/>
        /// (x y z per control point), its polygons (<paramref name="sizes"/> corners each, the
        /// control point of every corner in <paramref name="cornerPoints"/>) and each polygon's
        /// material (null or -1 for none). Points at the same coordinates count as one point.
        /// </summary>
        internal static FbxCleanupPlan Plan(double[] points, int[] sizes, int[] cornerPoints, int[] materials, FbxCleanupFaults fixes)
        {
            if (points == null || sizes == null || cornerPoints == null || points.Length % 3 != 0 || sizes.Sum() != cornerPoints.Length)
                throw new ArgumentException("A cleanup needs whole point, polygon and corner arrays.");
            int pointCount = points.Length / 3;
            var slot = PointSlots(points);
            var plan = new FbxCleanupPlan();
            var newSizes = new List<int>(sizes.Length);
            var newCorners = new List<int>(cornerPoints.Length);
            var newPolygons = new List<int>(sizes.Length);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            bool reshaped = false;
            for (int p = 0, start = 0; p < sizes.Length; start += sizes[p], p++)
            {
                var corners = Enumerable.Range(start, sizes[p]).ToList();
                if (corners.Exists(c => cornerPoints[c] < 0 || cornerPoints[c] >= pointCount))
                    throw new ArgumentException($"Polygon {p} names a control point the mesh does not have.");
                var kept = WithoutDoubledCorners(corners, c => slot[cornerPoints[c]]);
                bool flat = kept.Count < 3 || Flat(points, kept.Select(c => cornerPoints[c]).ToList());
                if (flat && (fixes & FbxCleanupFaults.FlatPolygons) != 0) { plan.flatPolygons++; reshaped = true; continue; }
                if (!flat && !seen.Add(Key(kept.Select(c => slot[cornerPoints[c]]).ToList(), materials != null && p < materials.Length ? materials[p] : -1))
                    && (fixes & FbxCleanupFaults.RepeatedPolygons) != 0)
                {
                    plan.repeatedPolygons++; reshaped = true; continue;
                }
                if (kept.Count < corners.Count && kept.Count >= 3 && (fixes & FbxCleanupFaults.DoubledCorners) != 0)
                {
                    plan.doubledCorners += corners.Count - kept.Count;
                    reshaped = true;
                    corners = kept;
                }
                newSizes.Add(corners.Count);
                newCorners.AddRange(corners);
                newPolygons.Add(p);
            }
            if (reshaped)
                plan.polygons = new FbxPolygonSplit { sizes = newSizes.ToArray(), corners = newCorners.ToArray(), polygons = newPolygons.ToArray() };
            if ((fixes & FbxCleanupFaults.UnusedPoints) != 0)
            {
                var used = new bool[pointCount];
                foreach (int c in newCorners) used[cornerPoints[c]] = true;
                var keptPoints = Enumerable.Range(0, pointCount).Where(i => used[i]).ToArray();
                plan.unusedPoints = pointCount - keptPoints.Length;
                // A mesh left without polygons keeps its points: such a mesh is not written at all.
                if (plan.unusedPoints > 0 && keptPoints.Length > 0) plan.keptPoints = keptPoints;
                else plan.unusedPoints = 0;
            }
            if (newSizes.Count == 0)
            {
                // Nothing would be left of the mesh: it stays as the file has it.
                return new FbxCleanupPlan();
            }
            return plan;
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        /// <summary>What removing <paramref name="fixes"/> changes in an FBX mesh.</summary>
        internal static FbxCleanupPlan Plan(FbxMesh mesh, FbxCleanupFaults fixes)
        {
            var topology = new FbxLayerChannels.Topology(mesh);
            return Plan(FbxStructureEdit.ControlPoints(mesh), topology.polygonSizes, topology.cornerControlPoint,
                FbxStructureEdit.PolygonMaterials(mesh), fixes);
        }
#endif

        // Each point's first point at the same coordinates.
        static int[] PointSlots(double[] points)
        {
            int count = points.Length / 3;
            var slot = new int[count];
            var first = new Dictionary<(double, double, double), int>();
            for (int i = 0; i < count; i++)
            {
                var key = (points[i * 3], points[i * 3 + 1], points[i * 3 + 2]);
                if (!first.TryGetValue(key, out int at)) first[key] = at = i;
                slot[i] = at;
            }
            return slot;
        }

        // The corners left when each corner at the point of the corner kept before it goes (the
        // last one against the first too).
        static List<int> WithoutDoubledCorners(List<int> corners, Func<int, int> point)
        {
            var kept = new List<int>(corners.Count);
            foreach (int c in corners)
                if (kept.Count == 0 || point(kept[kept.Count - 1]) != point(c)) kept.Add(c);
            while (kept.Count > 1 && point(kept[kept.Count - 1]) == point(kept[0])) kept.RemoveAt(kept.Count - 1);
            return kept;
        }

        // A polygon without area: twice its area (Newell's normal, which a bent or concave polygon
        // gives too) is nothing next to its longest side, as Prepare's check holds a triangle to.
        static bool Flat(double[] points, List<int> polygon)
        {
            double nx = 0, ny = 0, nz = 0, longest = 0;
            for (int k = 0; k < polygon.Count; k++)
            {
                int a = polygon[k] * 3, b = polygon[(k + 1) % polygon.Count] * 3;
                double ax = points[a], ay = points[a + 1], az = points[a + 2];
                double bx = points[b], by = points[b + 1], bz = points[b + 2];
                nx += (ay - by) * (az + bz);
                ny += (az - bz) * (ax + bx);
                nz += (ax - bx) * (ay + by);
                double dx = bx - ax, dy = by - ay, dz = bz - az;
                longest = Math.Max(longest, dx * dx + dy * dy + dz * dz);
            }
            double doubleArea = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            return !(longest > 0) || doubleArea <= MeshValidation.FlatRatio * longest;
        }

        // A polygon's points in its winding from its smallest one, with its material: the same
        // polygon whichever corner it starts from, another one when it winds the other way.
        static string Key(List<int> points, int material)
        {
            int first = points.IndexOf(points.Min());
            return material + ":" + string.Join(",", points.Skip(first).Concat(points.Take(first)));
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        /// <summary>
        /// The faults each mesh of the FBX at <paramref name="fbxPath"/> holds, by mesh name (a mesh
        /// with none is left out); empty when the file cannot be read.
        /// </summary>
        internal static Dictionary<string, FbxCleanupPlan> Scan(string fbxPath)
        {
            var found = new Dictionary<string, FbxCleanupPlan>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(fbxPath) || !fbxPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) return found;
            try
            {
                using var document = FbxSourceDocument.Load(Path.GetFullPath(fbxPath));
                foreach (var mesh in document.Meshes)
                {
                    var plan = Plan(mesh, FbxCleanupFaults.All);
                    if (plan.Changes) found[mesh.GetName()] = plan;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidOperationException || ex is ArgumentException)
            {
                UvtLog.Warn($"[FBX Cleanup] '{fbxPath}' could not be read: {ex.Message}");
                found.Clear();
            }
            return found;
        }

        /// <summary>
        /// Removes <paramref name="fixes"/> from the meshes of the FBX at <paramref name="fbxPath"/>
        /// named in <paramref name="meshNames"/> (every mesh when null), writes the file whole or not
        /// at all and imports it again. What each mesh lost is added to <paramref name="log"/>.
        /// Unity's objects keep their meshes: a mesh keeps its name, so its ID.
        /// </summary>
        internal static FbxWriteOutcome Write(string fbxPath, IReadOnlyCollection<string> meshNames, FbxCleanupFaults fixes, List<string> log = null)
        {
            if (string.IsNullOrEmpty(fbxPath) || fixes == FbxCleanupFaults.None) return FbxWriteOutcome.NotWritten;
            string full = Path.GetFullPath(fbxPath);
            using (var document = FbxSourceDocument.Load(full))
            {
                var plans = new Dictionary<int, FbxCleanupPlan>();
                var names = new HashSet<string>();
                for (int i = 0; i < document.Meshes.Count; i++)
                {
                    var mesh = document.Meshes[i];
                    string name = mesh.GetName();
                    if (meshNames != null && !meshNames.Contains(name)) continue;
                    // The same mesh shown by several nodes is one record: it is cleaned once.
                    if (!names.Add(name)) throw new InvalidOperationException($"The FBX has more than one mesh named '{name}'; it is left as it is.");
                    var plan = Plan(mesh, fixes);
                    if (!plan.Changes) continue;
                    plans[i] = plan;
                    log?.Add($"'{name}': {plan.Words()} removed");
                }
                if (plans.Count == 0) return FbxWriteOutcome.Unchanged;
                document.Clean(plans);
                document.SaveAtomic(full);
            }
            AssetDatabase.ImportAsset(fbxPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            foreach (string line in log ?? new List<string>()) UvtLog.Info($"[FBX Cleanup] {line} -> {fbxPath}");
            return FbxWriteOutcome.Written;
        }
#endif
    }
}
