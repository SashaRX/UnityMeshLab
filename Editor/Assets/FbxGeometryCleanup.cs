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

        /// <summary>
        /// Every polygon of the mesh is a fault the plan would remove: nothing would be left, so
        /// the mesh stays as the file has it (no change), and the counts say what it holds.
        /// </summary>
        public bool leavesNothing;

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

    /// <summary>Which mesh of a file (by its ordinal) each Unity mesh name stands for, and the names that stand for none or several.</summary>
    internal sealed class FbxCleanupMatch
    {
        public readonly Dictionary<string, int> ordinals = new Dictionary<string, int>(StringComparer.Ordinal);
        public readonly List<string> missing = new List<string>();
        public readonly List<string> ambiguous = new List<string>();
    }

    /// <summary>One model file read for its faults: what each Unity mesh of it holds, and what could not be read.</summary>
    internal sealed class FbxCleanupScan
    {
        public string path;
        /// <summary>The faults of each mesh with some, by its Unity name.</summary>
        public readonly Dictionary<string, FbxCleanupPlan> found = new Dictionary<string, FbxCleanupPlan>(StringComparer.Ordinal);
        /// <summary>Unity names no node of the file carries, and names nodes of several meshes carry: those meshes were not read.</summary>
        public readonly List<string> missing = new List<string>(), ambiguous = new List<string>();
        /// <summary>Why the file was not read at all; null when it was.</summary>
        public string failure;
        /// <summary>Meshes whose faults a Fix leaves where they are, by Unity name, with the reason.</summary>
        public readonly Dictionary<string, string> kept = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Whether part of what was asked went unread: then the file is not known to be clean.</summary>
        public bool Incomplete => failure != null || missing.Count > 0 || ambiguous.Count > 0;

        /// <summary>What went unread, in words; null when nothing did.</summary>
        public string Unread()
        {
            if (failure != null) return $"'{path}' could not be read: {failure}";
            var parts = new List<string>();
            if (missing.Count > 0) parts.Add("no node is named " + string.Join(", ", missing.Select(n => $"'{n}'")));
            if (ambiguous.Count > 0) parts.Add("nodes of several meshes are named " + string.Join(", ", ambiguous.Select(n => $"'{n}'")));
            return parts.Count == 0 ? null : $"'{path}': {string.Join("; ", parts)}, so those meshes were not checked";
        }

        /// <summary>The faults a Fix leaves in the file, a line per mesh with the reason.</summary>
        public IEnumerable<string> Kept() => kept.Select(k => $"'{path}': '{k.Key}' keeps its faults: {k.Value}");
    }

    internal static class FbxGeometryCleanup
    {
        /// <summary>
        /// What removing <paramref name="fixes"/> changes in a mesh of <paramref name="points"/>
        /// (x y z per control point), its polygons (<paramref name="sizes"/> corners each, the
        /// control point of every corner in <paramref name="cornerPoints"/>) and each polygon's
        /// material (null or -1 for none). Points at the same coordinates count as one point.
        /// </summary>
        internal static FbxCleanupPlan Plan(double[] points, int[] sizes, int[] cornerPoints, int[] materials, FbxCleanupFaults fixes, bool deformed = false)
        {
            if (points == null || sizes == null || cornerPoints == null || points.Length % 3 != 0 || sizes.Sum() != cornerPoints.Length)
                throw new ArgumentException("A cleanup needs whole point, polygon and corner arrays.");
            int pointCount = points.Length / 3;
            // A deformed mesh (skin, blend shapes) moves its points apart and off a line: there only
            // the same control point is the same point, and only fewer than three of them make no area.
            var slot = deformed ? Enumerable.Range(0, pointCount).ToArray() : PointSlots(points);
            var plan = new FbxCleanupPlan();
            var newSizes = new List<int>(sizes.Length);
            var newCorners = new List<int>(cornerPoints.Length);
            var newPolygons = new List<int>(sizes.Length);
            var seen = new SeenPolygons();
            // One polygon's corners without the doubled ones and the place of each, filled anew for every polygon: a
            // list of its own for each of a million polygons is what such a plan would spend its time on.
            var kept = new List<int>();
            var places = new List<int>();
            bool reshaped = false;
            for (int p = 0, start = 0; p < sizes.Length; start += sizes[p], p++)
            {
                for (int c = start; c < start + sizes[p]; c++)
                    if (cornerPoints[c] < 0 || cornerPoints[c] >= pointCount)
                        throw new ArgumentException($"Polygon {p} names a control point the mesh does not have.");
                WithoutDoubledCorners(start, sizes[p], cornerPoints, slot, kept, places);
                bool flat = FewerThanThree(places) || (!deformed && Flat(points, cornerPoints, kept));
                if (flat && (fixes & FbxCleanupFaults.FlatPolygons) != 0) { plan.flatPolygons++; reshaped = true; continue; }
                if (!flat && (fixes & FbxCleanupFaults.RepeatedPolygons) != 0
                    && !seen.Add(places, materials != null && p < materials.Length ? materials[p] : -1))
                {
                    plan.repeatedPolygons++; reshaped = true; continue;
                }
                bool doubled = kept.Count < sizes[p] && kept.Count >= 3 && (fixes & FbxCleanupFaults.DoubledCorners) != 0;
                if (doubled)
                {
                    plan.doubledCorners += sizes[p] - kept.Count;
                    reshaped = true;
                    newCorners.AddRange(kept);
                }
                else
                    for (int c = start; c < start + sizes[p]; c++) newCorners.Add(c);
                newSizes.Add(doubled ? kept.Count : sizes[p]);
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
                // Nothing would be left of the mesh: it stays as the file has it, and says why.
                return new FbxCleanupPlan
                {
                    leavesNothing = true, doubledCorners = plan.doubledCorners, flatPolygons = plan.flatPolygons,
                    repeatedPolygons = plan.repeatedPolygons,
                };
            }
            return plan;
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        /// <summary>What removing <paramref name="fixes"/> changes in an FBX mesh.</summary>
        internal static FbxCleanupPlan Plan(FbxMesh mesh, FbxCleanupFaults fixes) => Plan(mesh, fixes, FbxStructureEdit.HasDeformers(mesh));

        static FbxCleanupPlan Plan(FbxMesh mesh, FbxCleanupFaults fixes, bool deformed)
        {
            var topology = new FbxLayerChannels.Topology(mesh);
            return Plan(FbxStructureEdit.ControlPoints(mesh), topology.polygonSizes, topology.cornerControlPoint,
                FbxStructureEdit.PolygonMaterials(mesh), fixes, deformed);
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

        // The corners left when each corner at the place of the corner kept before it goes (the
        // last one against the first too), and their places.
        static void WithoutDoubledCorners(int start, int size, int[] cornerPoints, int[] slot, List<int> kept, List<int> places)
        {
            kept.Clear();
            places.Clear();
            for (int c = start; c < start + size; c++)
            {
                int place = slot[cornerPoints[c]];
                if (places.Count > 0 && places[places.Count - 1] == place) continue;
                kept.Add(c);
                places.Add(place);
            }
            while (kept.Count > 1 && places[places.Count - 1] == places[0])
            {
                kept.RemoveAt(kept.Count - 1);
                places.RemoveAt(places.Count - 1);
            }
        }

        // Whether the places are fewer than three different ones.
        static bool FewerThanThree(List<int> places)
        {
            int second = -1;
            foreach (int place in places)
            {
                if (place == places[0] || place == second) continue;
                if (second >= 0) return false;
                second = place;
            }
            return true;
        }

        // The polygons met so far, each told by its places in its winding and its material (Key). A triangle or a quad
        // is kept as its numbers: written out as words, a dense mesh's polygons are most of a plan's time and memory.
        sealed class SeenPolygons
        {
            readonly HashSet<(int, int, int, int, int)> small = new HashSet<(int, int, int, int, int)>();
            readonly HashSet<string> large = new HashSet<string>(StringComparer.Ordinal);

            // Whether the polygon was not met before; it has at least three corners.
            internal bool Add(List<int> places, int material)
            {
                int n = places.Count;
                if (n > 4) return large.Add(Key(places, material));
                int first = SmallestRotation(places);
                return small.Add((places[first], places[(first + 1) % n], places[(first + 2) % n], n == 4 ? places[(first + 3) % n] : -1, material));
            }
        }

        // A polygon without area: every corner on the line through its two farthest points, as
        // close to it as Prepare's check holds a triangle to (twice the area against the longest
        // side squared). Never Newell's normal: a polygon that crosses itself (a bow tie) has none
        // and still covers area, so it stays.
        static bool Flat(double[] points, int[] cornerPoints, List<int> corners)
        {
            int a = -1, b = -1;
            double longest = 0;
            for (int i = 0; i < corners.Count; i++)
                for (int j = i + 1; j < corners.Count; j++)
                {
                    int from = cornerPoints[corners[i]], to = cornerPoints[corners[j]];
                    double d = DistanceSquared(points, from, to);
                    if (d > longest) { longest = d; a = from; b = to; }
                }
            if (!(longest > 0)) return true;
            double ux = points[b * 3] - points[a * 3], uy = points[b * 3 + 1] - points[a * 3 + 1], uz = points[b * 3 + 2] - points[a * 3 + 2];
            foreach (int c in corners)
            {
                int p = cornerPoints[c];
                double vx = points[p * 3] - points[a * 3], vy = points[p * 3 + 1] - points[a * 3 + 1], vz = points[p * 3 + 2] - points[a * 3 + 2];
                double cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
                if (Math.Sqrt(cx * cx + cy * cy + cz * cz) > MeshValidation.FlatRatio * longest) return false;
            }
            return true;
        }

        static double DistanceSquared(double[] points, int a, int b)
        {
            double dx = points[b * 3] - points[a * 3], dy = points[b * 3 + 1] - points[a * 3 + 1], dz = points[b * 3 + 2] - points[a * 3 + 2];
            return dx * dx + dy * dy + dz * dz;
        }

        // A polygon's points in its winding from the rotation that reads smallest, with its
        // material: the same polygon whichever corner it starts from, another one when it winds
        // the other way. The smallest rotation, not the first smallest point: a polygon that comes
        // back to its smallest point ([0,1,3,0,2]) starts there twice.
        internal static string Key(IReadOnlyList<int> points, int material)
        {
            int n = points.Count, best = SmallestRotation(points);
            var rotated = new int[n];
            for (int k = 0; k < n; k++) rotated[k] = points[(best + k) % n];
            return material + ":" + string.Join(",", rotated);
        }

        // The corner the points read smallest from.
        static int SmallestRotation(IReadOnlyList<int> points)
        {
            int n = points.Count, best = 0;
            for (int start = 1; start < n; start++)
                for (int k = 0; k < n; k++)
                {
                    int x = points[(start + k) % n], y = points[(best + k) % n];
                    if (x == y) continue;
                    if (x < y) best = start;
                    break;
                }
            return best;
        }

        /// <summary>
        /// Which mesh of a file each Unity mesh name stands for. Unity names a mesh after a node
        /// that shows it, never after the FBX geometry's own name, so a name is looked up among the
        /// nodes of each mesh (<paramref name="nodeNames"/>, by the mesh's ordinal). A name no mesh
        /// shows is missing; a name nodes of more than one mesh carry is ambiguous: neither is
        /// cleaned, and the caller says so.
        /// </summary>
        internal static FbxCleanupMatch Match(IReadOnlyList<IReadOnlyList<string>> nodeNames, IEnumerable<string> unityNames)
        {
            var match = new FbxCleanupMatch();
            foreach (string name in unityNames.Where(n => n != null).Distinct(StringComparer.Ordinal))
            {
                var ordinals = Enumerable.Range(0, nodeNames.Count)
                    .Where(i => nodeNames[i] != null && nodeNames[i].Contains(name, StringComparer.Ordinal)).ToList();
                if (ordinals.Count == 1) match.ordinals[name] = ordinals[0];
                else if (ordinals.Count == 0) match.missing.Add(name);
                else match.ambiguous.Add(name);
            }
            return match;
        }

        /// <summary>
        /// The names of the meshes over which the import replays a stored triangle list from the sidecar (sidecar mode,
        /// an entry with its optimised triangles): that replay would put back the polygons a cleanup takes out of the
        /// file. Read on the main thread so the file's own work may run on a worker.
        /// </summary>
        internal static HashSet<string> Replayed(string assetPath)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (!PostprocessorDefineManager.IsEnabled()) return names;
            var data = SidecarStore.Load(assetPath);
            if (data == null) return names;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            // The first entry of a name is the one the import finds (Uv2DataAsset.Find).
            foreach (var entry in data.entries)
                if (entry != null && seen.Add(entry.meshName ?? "") && entry.optimizedTriangles != null && entry.optimizedTriangles.Length > 0)
                    names.Add(entry.meshName);
            return names;
        }

        static string SidecarReason(string unityName)
            => $"'{unityName}' has its lightmap UVs and triangles replayed from the sidecar on import, which would put the removed polygons back; "
                + "save its UV2 into the FBX (or clear the sidecar's entry) first";

        /// <summary>
        /// Why the model file at <paramref name="assetPath"/> may not be rewritten, null when it may:
        /// a file of a package the Package Manager keeps (registry, Git, built-in, tarball) is put back
        /// as it was on the next resolve, and a read-only file is someone's lock.
        /// </summary>
        internal static string ReadOnlyReason(string assetPath, UnityEditor.PackageManager.PackageSource? source, bool readOnlyFile)
        {
            if (source is UnityEditor.PackageManager.PackageSource s
                && s != UnityEditor.PackageManager.PackageSource.Embedded && s != UnityEditor.PackageManager.PackageSource.Local)
                return $"'{assetPath}' belongs to a {s} package, which the Package Manager restores; edit it where the package is made";
            if (readOnlyFile) return $"'{assetPath}' is read-only on disk";
            return null;
        }

        /// <summary>
        /// The faults of the meshes of the FBX at <paramref name="assetPath"/> that Unity shows under
        /// <paramref name="unityNames"/>. A file that cannot be read, or a build without the FBX
        /// Exporter package, is no clean file: the scan says why in <see cref="FbxCleanupScan.failure"/>.
        /// </summary>
        internal static FbxCleanupScan Scan(string assetPath, IEnumerable<string> unityNames) => ScanFile(ReadScan(assetPath, unityNames));

        /// <summary>What a scan reads of Unity, taken on the main thread: <see cref="ScanFile"/> then runs on any thread.</summary>
        internal sealed class ScanInput
        {
            internal string path, full, failure;
            internal List<string> names;
            internal HashSet<string> replayed;
        }

        /// <summary>The main-thread half of <see cref="Scan"/>: the file's place on disk and the sidecar's replayed meshes.</summary>
        internal static ScanInput ReadScan(string assetPath, IEnumerable<string> unityNames)
        {
            var input = new ScanInput { path = assetPath, names = unityNames?.ToList() ?? new List<string>() };
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (string.IsNullOrEmpty(assetPath) || !assetPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
            {
                input.failure = "it is not an FBX file";
                return input;
            }
            try
            {
                input.full = AssetFilePath.Physical(assetPath);
                input.replayed = Replayed(assetPath);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                input.failure = ex.Message;
                UvtLog.Warn($"[FBX Cleanup] '{assetPath}' could not be read: {ex.Message}");
            }
#endif
            return input;
        }

        /// <summary>The file's half of <see cref="Scan"/>: no Unity object, so a worker may run it.</summary>
        internal static FbxCleanupScan ScanFile(ScanInput input)
        {
            string assetPath = input.path;
            var scan = new FbxCleanupScan { path = assetPath };
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (input.failure != null)
            {
                scan.failure = input.failure;
                return scan;
            }
            var unityNames = input.names;
            try
            {
                using var document = FbxSourceDocument.Load(input.full);
                var match = Match(NodeNames(document), unityNames);
                scan.missing.AddRange(match.missing);
                scan.ambiguous.AddRange(match.ambiguous);
                foreach (var pair in match.ordinals)
                {
                    var mesh = document.Meshes[pair.Value];
                    var plan = Plan(mesh, FbxCleanupFaults.All);
                    if (FbxStructureEdit.HasDeformers(mesh))
                    {
                        // What only its rest pose shows stays, and is said.
                        var rest = Plan(mesh, FbxCleanupFaults.All, false);
                        int more = rest.flatPolygons + rest.repeatedPolygons + rest.doubledCorners
                            - plan.flatPolygons - plan.repeatedPolygons - plan.doubledCorners;
                        if (more > 0)
                            scan.kept[pair.Key] = $"{(more == 1 ? "1 fault" : more + " faults")} of its rest pose stay: it is skinned or has blend shapes, "
                                + "so points at one place or on a line can part when it deforms";
                    }
                    if (plan.leavesNothing)
                        scan.kept[pair.Key] = $"every polygon of it is one of {plan.Words()}; removing them would leave no mesh, so it stays as it is";
                    else if (plan.Changes) scan.found[pair.Key] = plan;
                }
                foreach (var name in scan.found.Keys.Where(input.replayed.Contains).ToList())
                {
                    scan.kept[name] = SidecarReason(name);
                    scan.found.Remove(name);
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                // Whatever stopped the read, the file was not checked: nothing found is no OK.
                scan.found.Clear();
                scan.failure = ex.Message;
                UvtLog.Warn($"[FBX Cleanup] '{assetPath}' could not be read: {ex.Message}");
            }
#else
            scan.failure = "the FBX Exporter package (com.unity.formats.fbx) is not in the project, so the file's own polygons cannot be read";
#endif
            return scan;
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // The names of the nodes that show each mesh, by the mesh's ordinal.
        static List<IReadOnlyList<string>> NodeNames(FbxSourceDocument document)
            => document.Meshes.Select(m => (IReadOnlyList<string>)Enumerable.Range(0, m.GetNodeCount()).Select(n => m.GetNode(n).GetName()).ToList()).ToList();

        /// <summary>
        /// Removes <paramref name="fixes"/> from the meshes of the FBX at <paramref name="assetPath"/>
        /// that Unity shows under <paramref name="unityNames"/> (every mesh when null), writes the file
        /// whole or not at all and imports it again. What each mesh lost is added to <paramref name="log"/>.
        /// Refuses, writing nothing, when a name is no mesh of the file or the nodes of more than one,
        /// or when the file may not be rewritten (<see cref="ReadOnlyReason"/>). Unity's objects keep
        /// their meshes: the file's GUID stays, and a mesh keeps its node's name, so its file ID.
        /// </summary>
        internal static FbxWriteOutcome Write(string assetPath, IReadOnlyCollection<string> unityNames, FbxCleanupFaults fixes, List<string> log = null)
        {
            var input = ReadWrite(assetPath, unityNames, fixes);
            if (input == null) return FbxWriteOutcome.NotWritten;
            using var edited = EditFile(input);
            var outcome = FbxWriteOutcome.NotWritten;
            using (var steps = CommitSteps(edited, log, false, made => outcome = made))
                while (steps.MoveNext()) { /* one call: each step right after the last */ }
            return outcome;
        }

        /// <summary>What a cleanup's write reads of Unity, taken on the main thread by <see cref="ReadWrite"/>.</summary>
        internal sealed class WriteInput
        {
            internal string path, full;
            internal List<string> names;
            internal FbxCleanupFaults fixes;
            internal HashSet<string> replayed;
        }

        /// <summary>The file edited, not saved yet (<see cref="CommitSteps"/> saves it); nothing to save when <see cref="Changed"/> is false.</summary>
        internal sealed class Edited : IDisposable
        {
            internal WriteInput input;
            internal FbxSourceDocument document;
            /// <summary>The file as it was when it was loaded.</summary>
            internal (long length, long written) source;
            internal readonly List<string> lines = new List<string>();
            internal bool Changed => document != null;
            public void Dispose()
            {
                document?.Dispose();
                document = null;
            }
        }

        /// <summary>
        /// The main-thread half before the edit: the file's place, whether it may be rewritten (throws the refusal) and the
        /// sidecar's replayed meshes. Null when there is nothing to do.
        /// </summary>
        internal static WriteInput ReadWrite(string assetPath, IReadOnlyCollection<string> unityNames, FbxCleanupFaults fixes)
        {
            if (string.IsNullOrEmpty(assetPath) || fixes == FbxCleanupFaults.None) return null;
            string full = AssetFilePath.Physical(assetPath);
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(assetPath);
            string refusal = ReadOnlyReason(assetPath, package?.source,
                File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReadOnly) != 0);
            if (refusal != null) throw new InvalidOperationException(refusal + "; it is left as it is.");
            return new WriteInput { path = assetPath, full = full, names = unityNames?.ToList(), fixes = fixes, replayed = Replayed(assetPath) };
        }

        /// <summary>
        /// The file loaded and cleaned through the FBX SDK, not saved: no Unity object, so a worker may run it. Throws the
        /// refusals <see cref="Write"/> names; the caller disposes what it returns.
        /// </summary>
        internal static Edited EditFile(WriteInput input, System.Threading.CancellationToken token = default)
        {
            var edited = new Edited { input = input, source = FbxPolygonSplitFile.SourceFingerprint(input.full) };
            var document = FbxSourceDocument.Load(input.full);
            try
            {
                var unityNames = input.names;
                IEnumerable<KeyValuePair<string, int>> targets;
                if (unityNames == null)
                    targets = Enumerable.Range(0, document.Meshes.Count).Select(i => new KeyValuePair<string, int>(document.Meshes[i].GetNodeCount() > 0
                        ? document.Meshes[i].GetNode(0).GetName() : document.Meshes[i].GetName(), i));
                else
                {
                    var match = Match(NodeNames(document), unityNames);
                    if (match.ambiguous.Count > 0)
                        throw new InvalidOperationException($"nodes of more than one mesh are named {Quoted(match.ambiguous)}: which one Unity shows cannot be told; the file is left as it is.");
                    if (match.missing.Count > 0)
                        throw new InvalidOperationException($"no node of the file is named {Quoted(match.missing)}; the file is left as it is.");
                    targets = match.ordinals;
                }
                var plans = new Dictionary<int, FbxCleanupPlan>();
                foreach (var target in targets)
                {
                    token.ThrowIfCancellationRequested();
                    if (plans.ContainsKey(target.Value)) continue;
                    var plan = Plan(document.Meshes[target.Value], input.fixes);
                    if (!plan.Changes) continue;
                    if (input.replayed.Contains(target.Key))
                        throw new InvalidOperationException(SidecarReason(target.Key) + "; the file is left as it is.");
                    plans[target.Value] = plan;
                    edited.lines.Add($"'{target.Key}': {plan.Words()} removed");
                }
                if (plans.Count == 0)
                {
                    document.Dispose();
                    return edited;
                }
                document.Clean(plans);
                token.ThrowIfCancellationRequested();
                edited.document = document;
                return edited;
            }
            catch
            {
                document.Dispose();
                throw;
            }
        }

        /// <summary>
        /// The half after the edit, in the steps of a job (<paramref name="sliced"/>: the file is written on a worker) or
        /// drained in one call: the file saved whole or not at all and, in the step that puts it in place, imported again
        /// (Unity's import cannot be split). Refused when something else saved the file since it was read.
        /// <paramref name="done"/> hears the outcome. Disposes the document, also when the steps are stopped, which leaves
        /// the file as it was.
        /// </summary>
        internal static IEnumerator<float> CommitSteps(Edited edited, List<string> log, bool sliced, Action<FbxWriteOutcome> done)
        {
            if (!edited.Changed)
            {
                done(FbxWriteOutcome.Unchanged);
                yield break;
            }
            string assetPath = edited.input.path;
            try
            {
                edited.document.BeforeReplace = () => RequireAsRead(edited);
                using var save = edited.document.SaveAtomicSteps(edited.input.full, null, sliced);
                while (save.MoveNext()) yield return save.Current;
            }
            finally { edited.Dispose(); }
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            log?.AddRange(edited.lines);
            foreach (string line in edited.lines) UvtLog.Info($"[FBX Cleanup] {line} -> {assetPath}");
            done(FbxWriteOutcome.Written);
        }

        // The editor is free while the file is cleaned and written: one saved by a modelling tool meanwhile holds work the
        // cleaned copy does not have.
        static void RequireAsRead(Edited edited)
        {
            if (FbxPolygonSplitFile.SourceFingerprint(edited.input.full) != edited.source)
                throw new IOException("something else saved the file while it was cleaned; run the fix again on the file as it is now.");
        }

        static string Quoted(IEnumerable<string> names) => string.Join(", ", names.Select(n => $"'{n}'"));
#endif
    }
}
