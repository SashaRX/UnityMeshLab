using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// The repair a collision mesh takes before it is simplified or decomposed, piece by piece
    /// (pieces: the parts joined by shared corners once welded by position):
    /// <list type="number">
    /// <item>closed: kept as it is;</item>
    /// <item>open and as good as without thickness (a plane, a fence card, a tent): a sheet, kept as it is, since a cap would only double it;</item>
    /// <item>open with flat holes (a barrier without its underside): a flat cap on each hole (<see cref="RemeshPlanarCap"/>);</item>
    /// <item>holes no flat cap closes, edges shared by three faces: when asked, a voxel remesh into a closed solid
    /// (<see cref="RemeshNative"/>) on cells small enough for the openings kept and the error allowed, refused when that needs more than <see cref="MaxResolution"/>;</item>
    /// <item>else left open.</item>
    /// </list>
    /// Openings a model has on purpose (a doorway in a closed wall) are no holes in its mesh and are not touched.
    /// Arrays in, arrays out: safe on a worker.
    /// </summary>
    internal static class CollisionOpenRepair
    {
        internal enum Outcome { Closed, Capped, Remeshed, Open }

        /// <summary>Cells across the piece's diagonal at most, and at least, for the remesh.</summary>
        internal const int MinResolution = 32, MaxResolution = 256;

        // A hole's outline counts as flat within this fraction of the piece's diagonal.
        const float CapFlatness = .002f;

        /// <summary>A piece whose mean thickness (twice its closed volume over its area) is under this fraction of its diagonal is a sheet.</summary>
        internal const float SheetThickness = .005f;

        /// <summary>How many pieces took each branch.</summary>
        internal struct Counts
        {
            internal int closed, capped, remeshed, sheets, open;
            /// <summary>How far a remesh may have moved a piece's surface, at most (model units): half a cell and its own simplification.</summary>
            internal float moved;
            /// <summary>Why the first piece left open stays open.</summary>
            internal string openReason;

            internal int Changed => capped + remeshed;

            internal void Add(Counts other)
            {
                closed += other.closed; capped += other.capped; remeshed += other.remeshed;
                sheets += other.sheets; open += other.open;
                moved = Math.Max(moved, other.moved);
                openReason ??= other.openReason;
            }
        }

        internal struct Repaired
        {
            /// <summary>Closed: every piece was; Capped / Remeshed: every piece is now (Remeshed when one was remeshed); Open: a piece is not.</summary>
            internal Outcome outcome;
            /// <summary>Welded, without degenerate or repeated faces; the pieces one after another.</summary>
            internal Vector3[] positions;
            internal int[] indices;
            internal int capsAdded;
            internal Counts pieces;
            /// <summary>Why a piece stays open, when one does.</summary>
            internal string reason;
        }

        /// <param name="maxClosedGap">Openings this wide stay open through a remesh (model units, 0: none).</param>
        /// <param name="maxError">How far a remesh may move the surface, voxels and simplification together (model units, 0: no limit).</param>
        /// <param name="cancel">Looked at before each piece, inside its caps and its remesh, and before each check of the caps against the other pieces.</param>
        internal static Repaired Repair(Vector3[] positions, int[] indices, CollisionMeshBuilder.OpenMeshes mode, float maxClosedGap, float maxError = 0,
            CancellationToken cancel = default)
        {
            cancel.ThrowIfCancellationRequested();
            // A part's mesh is repaired by each shape asked of it (Auto's hull, then the proxy; the budget's steps): the
            // same mesh and settings come to the same repair, so it is made once and handed out as a copy.
            if (indices != null && indices.Length > 3 * MaxKeptTriangles) return RepairAnew(positions, indices, mode, maxClosedGap, maxError, cancel);
            var key = new RepairKey(positions, indices, mode, maxClosedGap, maxError);
            lock (Memo)
                for (int m = 0; m < Memo.Count; m++)
                    if (Memo[m].key.Same(key))
                    {
                        var hit = Memo[m];
                        Memo.RemoveAt(m);
                        Memo.Add(hit);
                        cancel.ThrowIfCancellationRequested();
                        return Copy(hit.repaired);
                    }
            var repaired = RepairAnew(positions, indices, mode, maxClosedGap, maxError, cancel);
            lock (Memo)
            {
                Memo.Add((new RepairKey(key), Copy(repaired)));
                int kept = 0;
                foreach (var m in Memo) kept += m.key.Triangles;
                while (Memo.Count > 1 && (Memo.Count > MemoSize || kept > MaxKeptInAll))
                {
                    kept -= Memo[0].key.Triangles;
                    Memo.RemoveAt(0);
                }
            }
            return repaired;
        }

        /// <summary>How many repairs are kept, the last ones asked: a model's parts as one build asks them, a few each.</summary>
        internal const int MemoSize = 8;

        /// <summary>A mesh larger is repaired each time it is asked: its copies would weigh more than the repair takes.</summary>
        internal const int MaxKeptTriangles = 250000;

        /// <summary>How many triangles the kept repairs hold together at most, the oldest forgotten first.</summary>
        internal const int MaxKeptInAll = 500000;

        static readonly List<(RepairKey key, Repaired repaired)> Memo = new List<(RepairKey, Repaired)>();

        /// <summary>Forgets every kept repair (tests).</summary>
        internal static void ForgetRepairs() { lock (Memo) Memo.Clear(); }

        static Repaired Copy(Repaired repaired)
        {
            repaired.positions = (Vector3[])repaired.positions?.Clone();
            repaired.indices = (int[])repaired.indices?.Clone();
            return repaired;
        }

        /// <summary>A repair's input: the mesh by its contents (a hash to look by, the arrays to be sure) and the settings.</summary>
        readonly struct RepairKey
        {
            readonly Vector3[] positions;
            readonly int[] indices;
            readonly CollisionMeshBuilder.OpenMeshes mode;
            readonly float maxClosedGap, maxError;
            readonly ulong hash;

            /// <summary>The triangles of the mesh asked.</summary>
            internal int Triangles => indices.Length / 3;

            internal RepairKey(Vector3[] positions, int[] indices, CollisionMeshBuilder.OpenMeshes mode, float maxClosedGap, float maxError)
            {
                this.positions = positions ?? Array.Empty<Vector3>();
                this.indices = indices ?? Array.Empty<int>();
                this.mode = mode;
                // The gap and the error steer only a remesh: in another mode a repair is the same whatever they are.
                bool remesh = mode == CollisionMeshBuilder.OpenMeshes.Remesh;
                this.maxClosedGap = remesh ? maxClosedGap : 0;
                this.maxError = remesh ? maxError : 0;
                ulong h = 14695981039346656037UL;
                foreach (var p in this.positions)
                {
                    h = (h ^ (uint)BitConverter.SingleToInt32Bits(p.x)) * 1099511628211UL;
                    h = (h ^ (uint)BitConverter.SingleToInt32Bits(p.y)) * 1099511628211UL;
                    h = (h ^ (uint)BitConverter.SingleToInt32Bits(p.z)) * 1099511628211UL;
                }
                foreach (int i in this.indices) h = (h ^ (uint)i) * 1099511628211UL;
                hash = h;
            }

            /// <summary>The key kept: its own copy of the arrays, so a caller that changes its mesh afterwards changes nothing kept.</summary>
            internal RepairKey(RepairKey key)
            {
                this = key;
                positions = (Vector3[])key.positions.Clone();
                indices = (int[])key.indices.Clone();
            }

            internal bool Same(RepairKey other)
            {
                if (hash != other.hash || mode != other.mode || positions.Length != other.positions.Length || indices.Length != other.indices.Length
                    || BitConverter.SingleToInt32Bits(maxClosedGap) != BitConverter.SingleToInt32Bits(other.maxClosedGap)
                    || BitConverter.SingleToInt32Bits(maxError) != BitConverter.SingleToInt32Bits(other.maxError)) return false;
                for (int v = 0; v < positions.Length; v++)
                {
                    Vector3 a = positions[v], b = other.positions[v];
                    if (BitConverter.SingleToInt32Bits(a.x) != BitConverter.SingleToInt32Bits(b.x)
                        || BitConverter.SingleToInt32Bits(a.y) != BitConverter.SingleToInt32Bits(b.y)
                        || BitConverter.SingleToInt32Bits(a.z) != BitConverter.SingleToInt32Bits(b.z)) return false;
                }
                for (int i = 0; i < indices.Length; i++) if (indices[i] != other.indices[i]) return false;
                return true;
            }
        }

        static Repaired RepairAnew(Vector3[] positions, int[] indices, CollisionMeshBuilder.OpenMeshes mode, float maxClosedGap, float maxError,
            CancellationToken cancel)
        {
            CollisionCoacd.Weld(positions, indices, out var welded, out var faces);
            var result = new Repaired { outcome = Outcome.Open, positions = welded, indices = faces };
            if (faces.Length == 0) { result.reason = "no faces with area"; return result; }
            if (CollisionCoacd.Closed(faces))
            {
                result.outcome = Outcome.Closed;
                result.pieces.closed = Pieces(welded.Length, faces).Count;
                return result;
            }
            var originals = new List<Repaired>();
            foreach (var piece in Pieces(welded.Length, faces))
            {
                var corners = new List<int>(piece.Count * 3);
                foreach (int t in piece)
                {
                    corners.Add(faces[t]);
                    corners.Add(faces[t + 1]);
                    corners.Add(faces[t + 2]);
                }
                MeshGeometry.Submesh(welded, corners, out var own, out var local);
                originals.Add(new Repaired { positions = own, indices = local });
            }
            // Each piece on its own (pure arrays): on the pool's threads, kept in the pieces' order. A remesh goes
            // through the native plugin and stays on this thread.
            var each = new Repaired[originals.Count];
            if (mode == CollisionMeshBuilder.OpenMeshes.Remesh || each.Length < 2)
                for (int p = 0; p < each.Length; p++)
                {
                    cancel.ThrowIfCancellationRequested();
                    each[p] = Piece(originals[p].positions, originals[p].indices, mode, maxClosedGap, maxError, cancel);
                }
            else
                CollisionShapes.Each(each.Length, cancel, p => each[p] = Piece(originals[p].positions, originals[p].indices, mode, maxClosedGap, maxError, cancel));
            var repaired = new List<Repaired>(each);
            LeaveCapsThatCutOpen(repaired, originals, cancel);
            var points = new List<Vector3>(welded.Length);
            var tris = new List<int>(faces.Length);
            foreach (var one in repaired)
            {
                int offset = points.Count;
                points.AddRange(one.positions);
                foreach (int i in one.indices) tris.Add(i + offset);
                result.capsAdded += one.capsAdded;
                result.pieces.Add(one.pieces);
            }
            result.positions = points.ToArray();
            result.indices = tris.ToArray();
            var counts = result.pieces;
            result.reason = counts.open + counts.sheets > 0
                ? counts.openReason ?? $"{counts.sheets} sheet(s) without thickness"
                : null;
            result.outcome = counts.open + counts.sheets > 0 ? Outcome.Open
                : counts.remeshed > 0 ? Outcome.Remeshed
                : counts.capped > 0 ? Outcome.Capped : Outcome.Closed;
            return result;
        }

        // A piece's caps were checked against that piece alone: one that cuts another piece goes back to open. The pieces
        // are gone through in turn, since one set back to open is what the later ones are held against; a piece whose box
        // the cap does not reach is not looked into, so a model of a thousand capped bolts takes no pass over all of them per cap.
        static void LeaveCapsThatCutOpen(List<Repaired> repaired, List<Repaired> originals, CancellationToken cancel)
        {
            if (!repaired.Exists(piece => piece.pieces.capped > 0)) return;
            var boxes = repaired.ConvertAll(piece => MeshGeometry.FaceBounds(piece.positions, piece.indices));
            for (int p = 0; p < repaired.Count; p++)
            {
                cancel.ThrowIfCancellationRequested();
                if (repaired[p].pieces.capped == 0 || !CapsCutOthers(repaired, boxes, originals[p], p)) continue;
                repaired[p] = LeftOpen(originals[p], "a flat cap would cut another piece");
                boxes[p] = MeshGeometry.FaceBounds(repaired[p].positions, repaired[p].indices);
            }
        }

        /// <summary>One piece through the chain; its counts say which branch it took.</summary>
        static Repaired Piece(Vector3[] welded, int[] faces, CollisionMeshBuilder.OpenMeshes mode, float maxClosedGap, float maxError, CancellationToken cancel)
        {
            var result = new Repaired { outcome = Outcome.Open, positions = welded, indices = faces };
            if (CollisionCoacd.Closed(faces)) { result.outcome = Outcome.Closed; result.pieces.closed = 1; return result; }
            float diagonal = CollisionSimplifier.Diagonal(welded);
            if (OpenThickness(welded, faces) < SheetThickness * diagonal) return Sheet(result);
            if (mode == CollisionMeshBuilder.OpenMeshes.Leave) return LeftOpen(result, "open edges left as they are");
            var capped = result;
            if (TryCaps(welded, faces, cancel, ref capped))
            {
                capped.pieces.capped = 1;
                return capped;
            }
            if (mode != CollisionMeshBuilder.OpenMeshes.Remesh) return LeftOpen(result, capped.reason);
            var remeshed = result;
            if (TryRemesh(welded, faces, maxClosedGap, maxError, cancel, ref remeshed, out float cell, out float moved))
            {
                // A sheet voxelised is a shell a cell or two thick: the sheet itself is the better collider.
                if (Thickness(remeshed.positions, remeshed.indices) < Mathf.Max(SheetThickness * diagonal, 2 * cell)) return Sheet(result);
                remeshed.pieces.remeshed = 1;
                remeshed.pieces.moved = moved;
                return remeshed;
            }
            return LeftOpen(result, remeshed.reason ?? capped.reason);
        }

        /// <summary>
        /// Whether a face the caps of piece <paramref name="p"/> added (one whose corners are not a face of the piece as it
        /// was) meets a face of another piece: pieces share no corner once welded, so any contact is a cut.
        /// </summary>
        static bool CapsCutOthers(List<Repaired> pieces, List<(Vector3 min, Vector3 max)> boxes, Repaired original, int p)
        {
            var before = new HashSet<(Vector3, Vector3, Vector3)>();
            for (int t = 0; t + 2 < original.indices.Length; t += 3)
                before.Add(Sorted(original.positions[original.indices[t]], original.positions[original.indices[t + 1]], original.positions[original.indices[t + 2]]));
            var capped = pieces[p];
            for (int t = 0; t + 2 < capped.indices.Length; t += 3)
            {
                Vector3 a = capped.positions[capped.indices[t]], b = capped.positions[capped.indices[t + 1]], c = capped.positions[capped.indices[t + 2]];
                if (before.Contains(Sorted(a, b, c))) continue;
                var cap = new[] { RemeshCapIntersection.Point(a), RemeshCapIntersection.Point(b), RemeshCapIntersection.Point(c) };
                Vector3 low = Vector3.Min(a, Vector3.Min(b, c)), high = Vector3.Max(a, Vector3.Max(b, c));
                for (int q = 0; q < pieces.Count; q++)
                    if (q != p && Meets(low, high, boxes[q].min, boxes[q].max) && Cuts(cap, low, high, pieces[q])) return true;
            }
            return false;
        }

        // Whether two boxes meet, a shared side counted.
        static bool Meets(Vector3 low, Vector3 high, Vector3 min, Vector3 max) =>
            min.x <= high.x && low.x <= max.x && min.y <= high.y && low.y <= max.y && min.z <= high.z && low.z <= max.z;

        static bool Cuts(RemeshCapIntersection.Q[][] cap, Vector3 low, Vector3 high, Repaired other)
        {
            for (int t = 0; t + 2 < other.indices.Length; t += 3)
            {
                Vector3 a = other.positions[other.indices[t]], b = other.positions[other.indices[t + 1]], c = other.positions[other.indices[t + 2]];
                if (!Meets(low, high, Vector3.Min(a, Vector3.Min(b, c)), Vector3.Max(a, Vector3.Max(b, c)))) continue;
                var face = new[] { RemeshCapIntersection.Point(a), RemeshCapIntersection.Point(b), RemeshCapIntersection.Point(c) };
                try { if (RemeshCapIntersection.Improper(cap, face)) return true; }
                catch (ArgumentException) { /* a face without area touches nothing */ }
            }
            return false;
        }

        static (Vector3, Vector3, Vector3) Sorted(Vector3 a, Vector3 b, Vector3 c)
        {
            if (Before(b, a)) (a, b) = (b, a);
            if (Before(c, b)) (b, c) = (c, b);
            if (Before(b, a)) (a, b) = (b, a);
            return (a, b, c);
        }

        static bool Before(Vector3 a, Vector3 b) => a.x != b.x ? a.x < b.x : a.y != b.y ? a.y < b.y : a.z < b.z;

        static Repaired LeftOpen(Repaired piece, string reason)
        {
            piece.outcome = Outcome.Open;
            piece.reason = reason;
            piece.pieces.open = 1;
            piece.pieces.openReason = reason;
            return piece;
        }

        static Repaired Sheet(Repaired piece)
        {
            piece.outcome = Outcome.Open;
            piece.reason = "a sheet without thickness";
            piece.pieces.sheets = 1;
            return piece;
        }

        /// <summary>
        /// Mean thickness of a closed mesh: twice its volume over its area (a slab's thickness, whatever its size and
        /// wherever it stands).
        /// </summary>
        internal static float Thickness(Vector3[] positions, int[] indices) =>
            indices.Length < 3 ? 0 : Thickness(positions, indices, positions[indices[0]]);

        // Twice the volume about the point over the area.
        static float Thickness(Vector3[] positions, int[] indices, Vector3 about)
        {
            double area = 0;
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                Vector3 a = positions[indices[t]], b = positions[indices[t + 1]], c = positions[indices[t + 2]];
                area += Vector3.Cross(b - a, c - a).magnitude * .5;
            }
            return area > 0 ? (float)(2 * Math.Abs(MeshGeometry.SignedVolume(positions, indices, about)) / area) : 0;
        }

        /// <summary>
        /// Mean thickness of an open piece: its open edges closed by a cone to their mean point
        /// (any closing surface would do for the volume), twice that volume over the piece's own area.
        /// A plane, a fence card or a sheet bent in one direction encloses about nothing.
        /// </summary>
        internal static float OpenThickness(Vector3[] positions, int[] indices)
        {
            var open = new Dictionary<(int, int), int>();
            for (int t = 0; t + 2 < indices.Length; t += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = indices[t + k], b = indices[t + (k + 1) % 3];
                    if (open.TryGetValue((b, a), out int back))
                    {
                        if (back == 1) open.Remove((b, a)); else open[(b, a)] = back - 1;
                    }
                    else open[(a, b)] = open.TryGetValue((a, b), out int n) ? n + 1 : 1;
                }
            var apex = Vector3.zero;
            int corners = 0;
            foreach (var edge in open)
            {
                apex += positions[edge.Key.Item1] * edge.Value;
                corners += edge.Value;
            }
            if (corners > 0) apex /= corners;
            // The cone's faces all meet the apex: their volume about it is nothing.
            return Thickness(positions, indices, apex);
        }

        /// <summary>The faces of each piece: faces joined through shared corners.</summary>
        internal static List<List<int>> Pieces(int vertexCount, int[] faces)
        {
            var sets = new DisjointSet(vertexCount);
            for (int t = 0; t + 2 < faces.Length; t += 3)
            {
                sets.Union(faces[t], faces[t + 1]);
                sets.Union(faces[t], faces[t + 2]);
            }
            var byRoot = new Dictionary<int, List<int>>();
            var pieces = new List<List<int>>();
            for (int t = 0; t + 2 < faces.Length; t += 3)
            {
                int root = sets.Find(faces[t]);
                if (!byRoot.TryGetValue(root, out var list)) { byRoot[root] = list = new List<int>(); pieces.Add(list); }
                list.Add(t);
            }
            return pieces;
        }

        static bool TryCaps(Vector3[] welded, int[] faces, CancellationToken cancel, ref Repaired result)
        {
            try
            {
                float tolerance = CollisionSimplifier.Diagonal(welded) * CapFlatness;
                var support = RemeshPlanarCap.Prepare(welded, faces, "all", cancel,
                    mode: RemeshClosureMode.Caps, planeTolerance: tolerance, continueOnRefusal: true);
                CollisionCoacd.Weld(support.positions, support.indices, out var capped, out var cappedFaces);
                if (!CollisionCoacd.Closed(cappedFaces))
                {
                    result.reason = support.loopFailures.Count > 0
                        ? $"{support.loopFailures.Count} of {support.loops} holes could not take a flat cap"
                        : "edges shared by more than two faces";
                    return false;
                }
                result = new Repaired { outcome = Outcome.Capped, positions = capped, indices = cappedFaces, capsAdded = support.loops };
                return true;
            }
            catch (Exception e) when (e is InvalidOperationException || e is ArgumentException)
            {
                result.reason = e.Message;
                return false;
            }
        }

        /// <summary>
        /// Cells across the diagonal: a third of the largest gap kept open per cell, so a kept
        /// opening is three cells wide, and a cell no larger than twice the error allowed (a
        /// voxel surface stands up to half a cell off); with neither the remesher's own default.
        /// </summary>
        internal static int Resolution(float diagonal, float maxClosedGap, float maxError = 0) =>
            Mathf.Clamp(Needed(diagonal, maxClosedGap, maxError), MinResolution, MaxResolution);

        /// <summary>
        /// Cells across the diagonal the kept openings and the error need, unclamped; over
        /// <see cref="MaxResolution"/> the remesh would close those openings or stray too far, so it is refused.
        /// </summary>
        internal static int Needed(float diagonal, float maxClosedGap, float maxError = 0)
        {
            if (!(diagonal > 0)) return 128;
            double cells = 0;
            if (maxClosedGap > 0) cells = Math.Ceiling(diagonal / (maxClosedGap / 3.0));
            if (maxError > 0) cells = Math.Max(cells, Math.Ceiling(diagonal / (2.0 * maxError)));
            if (cells <= 0) return 128;
            return cells > int.MaxValue ? int.MaxValue : (int)cells;
        }

        // The remesh's error budget: half to the voxels (half a cell off), half to its simplification.
        static bool TryRemesh(Vector3[] welded, int[] faces, float maxClosedGap, float maxError, CancellationToken cancel,
            ref Repaired result, out float cell, out float moved)
        {
            cell = 0;
            moved = 0;
            try
            {
                float diagonal = CollisionSimplifier.Diagonal(welded);
                int needed = Needed(diagonal, maxClosedGap, maxError * .5f);
                if (needed > MaxResolution)
                {
                    result.reason = $"remesh refused: keeping openings of {Units(maxClosedGap)} within an error of {Units(maxError)} needs {needed} cells across, over {MaxResolution}";
                    return false;
                }
                RemeshNative.CheckAvailable(() => { });
                int resolution = Resolution(diagonal, maxClosedGap, maxError * .5f);
                cell = diagonal / resolution;
                var settings = new RemeshSettings { voxelResolution = resolution };
                // Relative to the mesh's extent, which the diagonal never undercuts.
                if (maxError > 0 && diagonal > 0) settings.maximumError = Mathf.Min(settings.maximumError, maxError * .5f / diagonal);
                var voxels = RemeshNative.Voxelize(welded, faces, settings, cancel);
                var simple = RemeshNative.Simplify(voxels, settings, cancel, out _);
                moved = cell * .5f + settings.maximumError * diagonal;
                CollisionCoacd.Weld(simple.positions, simple.indices, out var remeshed, out var remeshedFaces);
                if (!CollisionCoacd.Closed(remeshedFaces)) { result.reason = "the remesh is not closed"; return false; }
                result = new Repaired { outcome = Outcome.Remeshed, positions = remeshed, indices = remeshedFaces };
                return true;
            }
            catch (Exception e) when (e is InvalidOperationException || e is ArgumentException)
            {
                result.reason = "remesh: " + e.Message;
                return false;
            }
        }

        static string Units(float value) => value > 0 ? value.ToString("0.###", CultureInfo.InvariantCulture) : "any size";
    }
}
