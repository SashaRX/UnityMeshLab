// UvMirrorUnfold.cs — the mirrored halves of a flat surface as one UV island for the repack.
//
// A table top mirrored in UV0 is two shells on top of each other in UV0, split apart by Symmetry Split.
// Packed as they are, the lightmap has a seam along the mirror line and padding between the halves.
// Where two shells meet along an edge of the model, in one plane, with opposite UV handedness and the
// same vertices on both sides (every channel equal), one of them is turned over across that edge and
// its vertices there are welded to the other's: one shell, no seam. A shell joined this way joins its
// own mirrored neighbours next (four quadrants become one island). Nothing is joined where the
// unfolded half would lie over the other, or where the edges two groups share do not fit one rigid move.
// Only the repack's work copy changes: UV0 as authored comes back after the pack.
//
// Sew cut pieces: a wall cut into pieces for a texture atlas (no tiling) has every piece on the same part of
// the texture, each its own shell, and the lightmap gets a seam at every cut. Two shells that meet along an
// edge of the model in one plane on different UV0 are laid side by side the same way: one is moved (turned
// over when it is mirrored) so the edge lies on its other side. Their vertices at the cut differ in UV0, so
// they stay two in the mesh: the pack reads a welded copy and its lightmap UVs go back to the mesh as it was
// (TakeLightmap), both vertices of a cut on one lightmap point. Shells of one hand on the same UV0 across an
// edge were cut apart on purpose (junction cuts, Symmetry Split) and stay apart.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class UvMirrorUnfold
    {
        /// <summary>The widest angle between the two faces across an edge that is joined: one plane.</summary>
        internal const float MaxAngle = 5f;

        /// <summary>How far an edge shared by two groups may miss after the move, as a share of the moved group's UV diagonal.</summary>
        const double SeamTolerance = 1e-4;

        /// <summary>
        /// How much larger or smaller a piece may be made to lie against its neighbour: pieces of an atlas
        /// are seldom at one texel density, and the pack sets every island's density anyway.
        /// </summary>
        internal const double MaxScale = 2;

        /// <summary>Which shells are joined.</summary>
        [Flags]
        internal enum Joins
        {
            /// <summary>Halves of opposite hand on the same UV0 along the edge: a mirror line.</summary>
            Mirrored = 1,
            /// <summary>Pieces on different UV0 along the edge: a surface cut apart for a texture atlas.</summary>
            Cut = 2,
        }

        internal sealed class Plan
        {
            /// <summary>Per vertex: its UV with the mirrored halves unfolded.</summary>
            internal Vector2[] uv;
            /// <summary>Per vertex: the vertex it is welded to (itself where nothing is joined).</summary>
            internal int[] vertex;
            /// <summary>Per vertex: the vertex it is one with in the mesh itself: welded on a mirror line, itself at a cut, where UV0 differs.</summary>
            internal int[] kept;
            /// <summary>Shells turned over and joined; shells before; pairs left apart because the halves would overlap or do not fit.</summary>
            internal int joined, shells, overlapping, misfit;
            /// <summary>Joined shells that were made larger or smaller to fit: another UV0 density than the neighbour's.</summary>
            internal int scaled;
            /// <summary>
            /// Why edges were not joins: edges two shells share that are joins; that bend; that lie on the same UV0
            /// (a deliberate cut, or a mirror line not asked for); at a shell without one UV hand; and edges of
            /// one face only (a border, or a neighbour whose vertices are not at the same positions) or of over two.
            /// </summary>
            internal int seams, bent, sameUv, unhanded, lone, crowded;
        }

        /// <summary>The unfolded copy of a mesh and its UV0 for the pack (in the metric the plan was made in).</summary>
        internal sealed class Unfolded
        {
            internal Mesh mesh;
            internal Vector2[] uv;
            /// <summary>
            /// The copy only carries the pack and its lightmap goes back to another mesh (<see cref="TakeLightmap"/>):
            /// pieces sewn at a cut keep their own vertices, and a junction cut after the joins splits some.
            /// False: the copy replaces the source.
            /// </summary>
            internal bool standsIn;
            /// <summary>The mesh the lightmap goes back to when it is not the source itself: the source with its mirror lines welded.</summary>
            internal Mesh kept;
        }

        struct Seam
        {
            // The same edge of the model in two shells: a0-a1 in one, b0-b1 in the other (a0 and b0 at one position).
            public int a0, a1, b0, b1;
            public float length;
            // The two sides differ (in UV0 at a cut, in another channel on a mirror line): their vertices cannot be one in the mesh.
            public bool cut;
        }

        // A shell as it came: its faces, and the box they lie in where its group stands now.
        sealed class Piece
        {
            public readonly List<int> faces = new List<int>();
            public Vector2 min, max;
        }

        // The shells joined so far, which move as one.
        sealed class Group
        {
            public readonly List<Piece> pieces = new List<Piece>();
            public readonly List<int> vertices = new List<int>();
            /// <summary>The seams with a side in this group, by their place in the list of them all.</summary>
            public readonly List<int> seams = new List<int>();
            public int faces, sign;
            /// <summary>Which group this is. Of two joined the one that stays goes on; the one laid against it, turned and scaled, is no more.</summary>
            public int id;
        }

        enum Fit { Joined, Misfit, Overlapping }

        /// <summary>
        /// Which shells are turned over and joined. <paramref name="sameVertex"/>: two vertices at one
        /// position carry the same data in every channel but UV0, so one can stand for both where their UV0 agree.
        /// </summary>
        internal static Plan Find(Vector3[] positions, Vector2[] uv, int[] triangles, Func<int, int, bool> sameVertex,
            Joins joins = Joins.Mirrored, CancellationToken token = default)
        {
            int faceCount = triangles.Length / 3;
            var plan = new Plan { uv = (Vector2[])uv.Clone(), vertex = Enumerable.Range(0, uv.Length).ToArray() };
            var shells = new DisjointSet(uv.Length);
            for (int f = 0; f < faceCount; ++f)
            {
                shells.Union(triangles[f * 3], triangles[f * 3 + 1]);
                shells.Union(triangles[f * 3], triangles[f * 3 + 2]);
            }
            var groups = Groups(uv, triangles, shells);
            plan.shells = groups.Count;
            if (groups.Count < 2)
                return plan;
            var seams = Seams(positions, uv, triangles, shells, groups, sameVertex, joins, plan, token);
            plan.seams = seams.Count;
            if (seams.Count == 0)
                return plan;

            for (int i = 0; i < seams.Count; ++i)
            {
                groups[shells.Find(seams[i].a0)].seams.Add(i);
                groups[shells.Find(seams[i].b0)].seams.Add(i);
            }

            var state = new State { triangles = triangles, seams = seams, shells = shells, groups = groups, weld = new DisjointSet(uv.Length), kept = new DisjointSet(uv.Length) };
            int id = 0;
            foreach (var group in groups.Values)
                group.id = id++;
            // Pairs left apart. A group that stays where it is keeps them as it grows, since the edge that did not fit
            // is still among those the two share. One laid against another has that one's density from then on, so
            // what did not fit it before is tried again.
            var refused = new Dictionary<(int, int), Fit>();
            bool progress = true;
            while (progress)
            {
                progress = false;
                foreach (var seam in seams)
                {
                    token.ThrowIfCancellationRequested();
                    int a = shells.Find(seam.a0), b = shells.Find(seam.b0);
                    if (a == b)
                        continue;
                    int one = groups[a].id, other = groups[b].id;
                    var pair = (Math.Min(one, other), Math.Max(one, other));
                    if (refused.ContainsKey(pair))
                        continue;
                    var fit = Attempt(plan, state, a, b);
                    if (fit == Fit.Joined)
                        progress = true;
                    else
                        refused.Add(pair, fit);
                }
            }
            var standing = new HashSet<int>(groups.Values.Select(group => group.id));
            var apart = refused.Where(pair => standing.Contains(pair.Key.Item1) && standing.Contains(pair.Key.Item2)).ToList();
            plan.misfit = apart.Count(pair => pair.Value == Fit.Misfit);
            plan.overlapping = apart.Count - plan.misfit;
            for (int v = 0; v < plan.vertex.Length; ++v)
                plan.vertex[v] = state.weld.Find(v);
            plan.kept = Enumerable.Range(0, uv.Length).Select(state.kept.Find).ToArray();
            return plan;
        }

        sealed class State
        {
            public int[] triangles;
            public List<Seam> seams;
            public DisjointSet shells, weld, kept;
            public Dictionary<int, Group> groups;
            public readonly UvAtlasDiagnostics.IntersectionTest test = new UvAtlasDiagnostics.IntersectionTest();
        }

        // One pair of groups: the smaller is laid against the other and joined to it, unless it does not fit or would overlap.
        static Fit Attempt(Plan plan, State state, int a, int b)
        {
            int countA = state.groups[a].faces, countB = state.groups[b].faces;
            // Of two alike, the one that comes later in the mesh moves.
            bool moveB = countB < countA || countB == countA && b > a;
            int still = moveB ? a : b, moved = moveB ? b : a;
            var into = state.groups[still];
            var from = state.groups[moved];
            var pairs = Pairs(state, still, moved);
            if (!Move(plan.uv, pairs, into, from, out var before, out double scale))
                return Fit.Misfit;
            if (Overlap(plan.uv, state, into, from))
            {
                for (int i = 0; i < before.Length; ++i)
                    plan.uv[from.vertices[i]] = before[i];
                return Fit.Overlapping;
            }
            foreach (var (vertex, onto, cut) in pairs)
            {
                state.weld.Union(vertex, onto);
                if (!cut)
                    state.kept.Union(vertex, onto);
            }
            foreach (var piece in from.pieces)
                Measure(piece, plan.uv, state.triangles);
            state.shells.Union(still, moved);
            into.pieces.AddRange(from.pieces);
            into.faces += from.faces;
            into.vertices.AddRange(from.vertices);
            into.seams.AddRange(from.seams);
            state.groups.Remove(still);
            state.groups.Remove(moved);
            state.groups.Add(state.shells.Find(still), into);
            plan.joined++;
            if (Math.Abs(scale - 1) > 0.01)
                plan.scaled++;
            return Fit.Joined;
        }

        // The vertices of the moved group on the edges it shares with the still one, each with the vertex it lands on.
        static List<(int vertex, int onto, bool cut)> Pairs(State state, int still, int moved)
        {
            // Every edge the two share is a seam of the moved group, which is the smaller; the longest first, as they stand.
            var shared = state.groups[moved].seams.Where(i => state.shells.Find(state.seams[i].a0) == still || state.shells.Find(state.seams[i].b0) == still).ToList();
            shared.Sort();
            var pairs = new List<(int, int, bool)>();
            foreach (int i in shared)
            {
                var seam = state.seams[i];
                bool forward = state.shells.Find(seam.a0) == still;
                pairs.Add(forward ? (seam.b0, seam.a0, seam.cut) : (seam.a0, seam.b0, seam.cut));
                pairs.Add(forward ? (seam.b1, seam.a1, seam.cut) : (seam.a1, seam.b1, seam.cut));
            }
            return pairs;
        }

        // Each shell's faces, vertices and UV handedness (0: no UV area, or faces of both hands: not a shell to unfold).
        static Dictionary<int, Group> Groups(Vector2[] uv, int[] triangles, DisjointSet shells)
        {
            var groups = new Dictionary<int, Group>();
            var mixed = new HashSet<int>();
            for (int f = 0; f < triangles.Length / 3; ++f)
            {
                int root = shells.Find(triangles[f * 3]);
                if (!groups.TryGetValue(root, out var group))
                {
                    group = new Group();
                    group.pieces.Add(new Piece());
                    groups.Add(root, group);
                }
                group.pieces[0].faces.Add(f);
                ++group.faces;
                int sign = Math.Sign(MeshGeometry.DoubledUvArea(uv[triangles[f * 3]], uv[triangles[f * 3 + 1]], uv[triangles[f * 3 + 2]]));
                if (sign == 0)
                    continue;
                if (group.sign != 0 && group.sign != sign)
                    mixed.Add(root);
                group.sign = sign;
            }
            foreach (int root in mixed)
                groups[root].sign = 0;
            foreach (var group in groups.Values)
                Measure(group.pieces[0], uv, triangles);
            for (int v = 0; v < uv.Length; ++v)
                if (groups.TryGetValue(shells.Find(v), out var group))
                    group.vertices.Add(v);
            return groups;
        }

        // The edges two shells share in one plane that the joins asked for cover; the longest first.
        static List<Seam> Seams(Vector3[] positions, Vector2[] uv, int[] triangles, DisjointSet shells,
            Dictionary<int, Group> groups, Func<int, int, bool> sameVertex, Joins joins, Plan plan, CancellationToken token)
        {
            var normals = MeshGeometry.FaceNormals(positions, triangles);
            var uses = EdgeUses(positions, triangles);
            float cosine = Mathf.Cos(MaxAngle * Mathf.Deg2Rad);
            var seams = new List<Seam>();
            foreach (var list in uses.Values)
            {
                token.ThrowIfCancellationRequested();
                if (list.Count != 2)
                {
                    if (list.Count == 1) plan.lone++;
                    else plan.crowded++;
                    continue;
                }
                var (fa, a0, a1) = list[0];
                var (fb, b0, b1) = list[1];
                int ra = shells.Find(a0), rb = shells.Find(b0);
                if (ra == rb)
                    continue;
                int hands = groups[ra].sign * groups[rb].sign;
                if (hands == 0 || Vector3.Dot(normals[fa], normals[fb]) < cosine)
                {
                    if (hands == 0) plan.unhanded++;
                    else plan.bent++;
                    continue;
                }
                bool sameUv = uv[a0].Equals(uv[b0]) && uv[a1].Equals(uv[b1]);
                // A mirror line or a cut. Halves of opposite hand on the same UV0 are a mirror line; pieces
                // elsewhere in UV0 are a cut.
                bool wanted = sameUv
                    ? hands < 0 && (joins & Joins.Mirrored) != 0
                    : (joins & Joins.Cut) != 0;
                if (!wanted)
                {
                    plan.sameUv++;
                    continue;
                }
                // The two sides become one vertex in the mesh only where they are the same vertex. An imported
                // mesh's are not on a mirror line: the tangent turns over with the UV hand, so they stay two
                // there, as at a cut, and only share their lightmap point.
                bool apart = !sameUv || !sameVertex(a0, b0) || !sameVertex(a1, b1);
                seams.Add(new Seam { a0 = a0, a1 = a1, b0 = b0, b1 = b1, cut = apart, length = Vector3.Distance(positions[a0], positions[a1]) });
            }
            return seams.OrderByDescending(seam => seam.length).ThenBy(seam => Math.Min(seam.a0, seam.b0)).ToList();
        }

        // Every edge of the model by its two positions, with the faces that use it and their vertices at its ends.
        static Dictionary<(Vector3, Vector3), List<(int face, int low, int high)>> EdgeUses(Vector3[] positions, int[] triangles)
        {
            var uses = new Dictionary<(Vector3, Vector3), List<(int face, int low, int high)>>();
            for (int i = 0; i < triangles.Length; ++i)
            {
                int v = triangles[i], w = triangles[i - i % 3 + (i + 1) % 3];
                if (positions[v].Equals(positions[w]))
                    continue;
                bool ordered = MeshGeometry.ComparePositions(positions[v], positions[w]) < 0;
                int low = ordered ? v : w, high = ordered ? w : v;
                var key = (positions[low], positions[high]);
                if (!uses.TryGetValue(key, out var list))
                {
                    list = new List<(int, int, int)>(2);
                    uses.Add(key, list);
                }
                list.Add((i / 3, low, high));
            }
            return uses;
        }

        // Lays the moved group against the still one: the move (turned over when the two are of opposite hand
        // now, and made larger or smaller by up to MaxScale when they differ in UV0 density) that takes every
        // edge they share onto its other side. before: where the group's vertices were, to put them back.
        // False, with nothing moved, when no such move fits every edge.
        static bool Move(Vector2[] uv, List<(int vertex, int onto, bool cut)> pairs, Group still, Group moved, out Vector2[] before,
            out double scale)
        {
            before = null;
            scale = 1;
            bool flip = still.sign != moved.sign;
            double fx = 0, fy = 0, tx = 0, ty = 0;
            foreach (var (vertex, onto, _) in pairs)
            {
                fx += uv[vertex].x; fy += Mirror(uv[vertex].y, flip);
                tx += uv[onto].x; ty += uv[onto].y;
            }
            fx /= pairs.Count; fy /= pairs.Count; tx /= pairs.Count; ty /= pairs.Count;
            double dot = 0, cross = 0, spread = 0;
            foreach (var (vertex, onto, _) in pairs)
            {
                double px = uv[vertex].x - fx, py = Mirror(uv[vertex].y, flip) - fy, qx = uv[onto].x - tx, qy = uv[onto].y - ty;
                dot += px * qx + py * qy;
                cross += px * qy - py * qx;
                spread += px * px + py * py;
            }
            double length = Math.Sqrt(dot * dot + cross * cross);
            if (!(length > 0) || !(spread > 0))
                return false;
            // The least-squares similarity: the shared edges are as long in the moved group as in the still one.
            double size = length / spread;
            if (!(size <= MaxScale && size >= 1 / MaxScale))
                return false;
            double cos = size * dot / length, sin = size * cross / length;
            Vector2 Placed(Vector2 p)
            {
                double x = p.x - fx, y = Mirror(p.y, flip) - fy;
                return new Vector2((float)(cos * x - sin * y + tx), (float)(sin * x + cos * y + ty));
            }

            var min = new Vector2(float.MaxValue, float.MaxValue);
            var max = new Vector2(float.MinValue, float.MinValue);
            foreach (int v in moved.vertices)
            {
                min = Vector2.Min(min, uv[v]);
                max = Vector2.Max(max, uv[v]);
            }
            double tolerance = (max - min).magnitude * SeamTolerance;
            if (pairs.Any(pair => (Placed(uv[pair.vertex]) - uv[pair.onto]).magnitude > tolerance))
                return false;
            before = moved.vertices.Select(v => uv[v]).ToArray();
            scale = size;
            foreach (int v in moved.vertices)
                uv[v] = Placed(uv[v]);
            // The shared edges lie on the still group's exactly: their vertices become one.
            foreach (var (vertex, onto, _) in pairs)
                uv[vertex] = uv[onto];
            return true;
        }

        static double Mirror(double y, bool flip) => flip ? -y : y;

        // The box a face's UVs lie in.
        static void Box(Vector2[] uv, int[] triangles, int face, out Vector2 min, out Vector2 max)
        {
            Vector2 a = uv[triangles[face * 3]], b = uv[triangles[face * 3 + 1]], c = uv[triangles[face * 3 + 2]];
            min = Vector2.Min(a, Vector2.Min(b, c));
            max = Vector2.Max(a, Vector2.Max(b, c));
        }

        static void Measure(Piece piece, Vector2[] uv, int[] triangles)
        {
            piece.min = new Vector2(float.MaxValue, float.MaxValue);
            piece.max = new Vector2(float.MinValue, float.MinValue);
            foreach (int f in piece.faces)
            {
                Box(uv, triangles, f, out var min, out var max);
                piece.min = Vector2.Min(piece.min, min);
                piece.max = Vector2.Max(piece.max, max);
            }
        }

        static bool Meet(Vector2 minA, Vector2 maxA, Vector2 minB, Vector2 maxB) =>
            minA.x <= maxB.x && minB.x <= maxA.x && minA.y <= maxB.y && minB.y <= maxA.y;

        // Whether a face of the moved group lies over a face of the still one (edges and corners that only touch do
        // not count). Of the still group, which grows with every join, only what is near the moved one is looked at.
        static bool Overlap(Vector2[] uv, State state, Group still, Group moved)
        {
            var triangles = state.triangles;
            var boxes = new List<(Vector2 min, Vector2 max, int face)>(moved.faces);
            var low = new Vector2(float.MaxValue, float.MaxValue);
            var high = new Vector2(float.MinValue, float.MinValue);
            foreach (int f in moved.pieces.SelectMany(piece => piece.faces))
            {
                Box(uv, triangles, f, out var min, out var max);
                boxes.Add((min, max, f));
                low = Vector2.Min(low, min);
                high = Vector2.Max(high, max);
            }
            var near = new List<(Vector2 min, Vector2 max, int face)>();
            foreach (int f in still.pieces.Where(piece => Meet(piece.min, piece.max, low, high)).SelectMany(piece => piece.faces))
            {
                Box(uv, triangles, f, out var min, out var max);
                if (Meet(min, max, low, high))
                    near.Add((min, max, f));
            }
            near.Sort((a, b) => a.min.x.CompareTo(b.min.x));
            var geometry = new RemeshNative.Geometry { uv = uv, indices = triangles };
            foreach (var box in boxes)
                for (int i = 0; i < near.Count && near[i].min.x <= box.max.x; ++i)
                    if (Meet(near[i].min, near[i].max, box.min, box.max) && state.test.OverlapsInAtlas(geometry, near[i].face, box.face))
                        return true;
            return false;
        }

        /// <summary>
        /// A copy of <paramref name="source"/> with the shells <paramref name="joins"/> asks for welded along
        /// the edges they are joined at, and the UV0 the repack packs it from, in the metric given; null when
        /// nothing is joined. The copy's own UV0 is the source's (at a cut, one of the two).
        /// <paramref name="cutJunctions"/>: narrow junctions are cut in the joined layout, which is where a
        /// surface sewn from its pieces shows them (a wall around a door is a frame only once it is one island).
        /// <paramref name="useAsync"/>: the shells are matched on a worker, where the operation's Cancel stops them;
        /// the meshes are read and made on the calling thread. Without it the task is over when the call returns.
        /// </summary>
        internal static async Task<Unfolded> CopyForRepack(Mesh source, Vector2 metric, Joins joins, bool cutJunctions, bool useAsync,
            CancellationToken token = default)
        {
            // A skinned mesh's vertices are not compared by their weights here, and a one-component UV0 has no layout to unfold.
            if (MeshAccess.IsDeformed(source) || source.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.TexCoord0) < 2)
                return null;
            // Lines and points have no faces, and no copy carries them. Quads (Keep Quads) are joined as their triangles.
            var topology = SubmeshTopology.Capture(source);
            if (topology == null)
                return null;
            // A shell folded over itself has its halves on one set of vertices along the fold: they are taken apart
            // there first, each half a shell of its own, and the mirror join below makes them one vertex again.
            Mesh split = null;
            int folded = 0;
            var triangles = topology.Triangles;
            var uv = source.uv;
            var parts = (joins & Joins.Mirrored) != 0 && uv.Length == source.vertexCount
                ? await ReverseUvTransfer.RunForwardCpuWork(_ => FoldParts(uv, triangles, out folded), useAsync, token) : null;
            if (parts != null)
            {
                split = ReverseUvMesh.Copy(source, triangles, triangles.Select((_, i) => new Vector2(parts[i / 3], 0)).ToArray(), topology);
                split.name = source.name;
            }
            try
            {
                return await Joined(split ? split : source, topology, metric, joins, cutJunctions, folded, useAsync, token);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(split);
            }
        }

        /// <summary>
        /// Per face, the part of its shell it belongs to (the smallest face of the part): faces of one UV hand
        /// joined through the edges they share. A shell mirrored onto itself (a table top whose two halves lie on
        /// the same UV0 and share the vertices of the mirror line) is two parts. Null when no shell is folded;
        /// <paramref name="folded"/>: the shells that are.
        /// </summary>
        internal static int[] FoldParts(Vector2[] uv, int[] triangles, out int folded)
        {
            int faceCount = triangles.Length / 3;
            var hand = new int[faceCount];
            var shells = new DisjointSet(uv.Length);
            for (int f = 0; f < faceCount; ++f)
            {
                hand[f] = Math.Sign(MeshGeometry.DoubledUvArea(uv[triangles[f * 3]], uv[triangles[f * 3 + 1]], uv[triangles[f * 3 + 2]]));
                shells.Union(triangles[f * 3], triangles[f * 3 + 1]);
                shells.Union(triangles[f * 3], triangles[f * 3 + 2]);
            }
            var parts = new DisjointSet(faceCount);
            var first = new Dictionary<(int, int), int>();
            for (int i = 0; i < triangles.Length; ++i)
            {
                int v = triangles[i], w = triangles[i - i % 3 + (i + 1) % 3], f = i / 3;
                var edge = (Math.Min(v, w), Math.Max(v, w));
                if (!first.TryGetValue(edge, out int other))
                    first.Add(edge, f);
                // A face without UV area has no hand and stays with whichever neighbour it has.
                else if (hand[f] * hand[other] >= 0)
                    parts.Union(f, other);
            }
            var partOf = new Dictionary<int, int>();
            var foldedShells = new HashSet<int>();
            var result = new int[faceCount];
            for (int f = 0; f < faceCount; ++f)
            {
                result[f] = parts.Find(f);
                int shell = shells.Find(triangles[f * 3]);
                if (!partOf.TryGetValue(shell, out int part))
                    partOf.Add(shell, result[f]);
                else if (part != result[f])
                    foldedShells.Add(shell);
            }
            folded = foldedShells.Count;
            return folded == 0 ? null : result;
        }

        // topology: the submeshes before the fold split. A quad folded along its diagonal is two triangles in the
        // split mesh, and a quad again once the join gives both halves the same corners.
        static async Task<Unfolded> Joined(Mesh source, SubmeshTopology topology, Vector2 metric, Joins joins, bool cutJunctions, int folded, bool useAsync, CancellationToken token)
        {
            var uv = source.uv.Select(p => Vector2.Scale(p, metric)).ToArray();
            if (uv.Length != source.vertexCount)
                return null;
            var triangles = source.triangles;
            var positions = source.vertices;
            var sameVertex = SameVertex(source);
            var plan = await ReverseUvTransfer.RunForwardCpuWork(t => Find(positions, uv, triangles, sameVertex, joins, t), useAsync, token);
            if (plan.joined == 0)
            {
                // Sewing asked for and nothing sewn: say what the edges between the shells are, or the log shows nothing at all.
                if ((joins & Joins.Cut) != 0 && plan.shells > 1)
                    UvtLog.Info(UvtLog.Category.Repack, $"[SewCuts] '{source.name}': nothing sewn, {plan.shells} shells. Edges two shells share: "
                        + $"{plan.seams} in one plane on different UV0 ({plan.overlapping} pair(s) would overlap, {plan.misfit} do not fit one move), "
                        + $"{plan.bent} bent over {MaxAngle}°, {plan.sameUv} on the same UV0, {plan.unhanded} at a shell without one UV hand. "
                        + $"Edges of one face only (a border, or a neighbour not at the same positions): {plan.lone}; of more than two faces: {plan.crowded}.");
                return null;
            }
            var welded = triangles.Select(v => plan.vertex[v]).ToArray();
            var copy = ReverseUvMesh.Copy(source, welded, new Vector2[welded.Length], topology);
            copy.name = source.name;
            var corners = copy.triangles;
            var unfolded = new Vector2[copy.vertexCount];
            for (int i = 0; i < corners.Length; ++i)
                unfolded[corners[i]] = plan.uv[welded[i]];
            // Vertices welded for the pack that differ (in UV0 across a cut, in the tangent across a mirror line of an
            // imported mesh) stay two in the mesh: the copy only carries the pack. Where every join is of the same
            // vertices the copy is the mesh.
            bool standsIn = plan.vertex.Where((v, i) => v != plan.kept[i]).Any();
            Mesh kept = null;
            try
            {
                if (standsIn && plan.kept.Where((v, i) => v != i).Any())
                {
                    kept = ReverseUvMesh.Copy(source, triangles.Select(v => plan.kept[v]).ToArray(), new Vector2[triangles.Length], topology);
                    kept.name = source.name;
                }
                var junctions = cutJunctions
                    ? await ReverseUvTransfer.RunForwardCpuWork(t => UvJunctionCuts.Find(unfolded, corners, t, topology.FirstHalves()), useAsync, token) : null;
                if (junctions != null && junctions.cuts > 0)
                {
                    var tags = new Vector2[corners.Length];
                    for (int i = 0; i < tags.Length; ++i)
                        tags[i] = new Vector2(junctions.regions[i / 3], 0);
                    var cut = ReverseUvMesh.Copy(copy, corners, tags, topology);
                    cut.name = source.name;
                    var cutCorners = cut.triangles;
                    var layout = new Vector2[cut.vertexCount];
                    for (int i = 0; i < cutCorners.Length; ++i)
                        layout[cutCorners[i]] = unfolded[corners[i]];
                    // The mesh takes the cuts with the lightmap. Joined on mirror lines only, that mesh is the welded copy.
                    if (standsIn) UnityEngine.Object.DestroyImmediate(copy);
                    else kept = copy;
                    standsIn = true;
                    copy = cut;
                    unfolded = layout;
                    UvtLog.Info(UvtLog.Category.Repack, $"[JunctionCuts] '{source.name}': {junctions.originalCharts} → {junctions.charts} charts after the joins; "
                        + $"{junctions.cuts} existing-edge cuts; UV0 and donor corners preserved.");
                }
            }
            catch
            {
                if (kept != copy) UnityEngine.Object.DestroyImmediate(kept);
                UnityEngine.Object.DestroyImmediate(copy);
                throw;
            }
            string left = plan.overlapping + plan.misfit == 0 ? ""
                : $"; {plan.overlapping + plan.misfit} pair(s) left apart ({plan.overlapping} would overlap, {plan.misfit} do not fit one move)";
            if (plan.scaled > 0)
                left += $"; {plan.scaled} of the joined made larger or smaller to their neighbour's UV0 density";
            if (folded > 0)
                left += $"; {folded} shell(s) folded over themselves were taken apart along the fold first";
            UvtLog.Info(UvtLog.Category.Repack, (joins & Joins.Cut) != 0
                ? $"[SewCuts] '{source.name}': {plan.joined} shell(s) laid against the neighbour they share an edge with in one plane: "
                    + $"{plan.shells} → {plan.shells - plan.joined} shells{left}. UV0 and the mesh's vertices are kept."
                : $"[MirrorUnfold] '{source.name}': {plan.joined} mirrored shell(s) unfolded across the edge they share in one plane: "
                    + $"{plan.shells} → {plan.shells - plan.joined} shells{left}. UV0 as authored is kept.");
            return new Unfolded { mesh = copy, uv = unfolded, standsIn = standsIn, kept = kept };
        }

        /// <summary>
        /// The mesh a packed copy stood in for, with the copy's lightmap UVs: each corner takes its corner's in
        /// the copy, so the two vertices of a sewn cut lie on one lightmap point and a vertex on a junction cut
        /// becomes two. A new mesh; every other channel is <paramref name="kept"/>'s.
        /// </summary>
        internal static Mesh TakeLightmap(Mesh kept, Mesh packed)
        {
            var from = new List<Vector2>();
            packed.GetUVs(1, from);
            int[] corners = packed.triangles, own = kept.triangles;
            if (from.Count != packed.vertexCount || corners.Length != own.Length)
                throw new InvalidOperationException($"'{packed.name}' has no packed lightmap UVs for '{kept.name}' to take.");
            var mesh = ReverseUvMesh.Copy(kept, own, corners.Select(v => from[v]).ToArray());
            mesh.name = kept.name;
            return mesh;
        }

        /// <summary>
        /// A mesh that took its lightmap UVs from a sewn one (a LOD, by Transfer) has the two vertices of a cut
        /// on almost one point: each side was read from its own piece. Vertices at one position whose UVs lie
        /// within <paramref name="tolerance"/> of each other take one value, so the pieces are one island for
        /// whoever reads the layout by its coordinates (Reverse UV). Returns the vertices moved.
        /// </summary>
        internal static int CloseCuts(Vector3[] positions, Vector2[] uv, float tolerance)
        {
            var places = new Dictionary<Vector3, List<int>>(ExactVector3Comparer.Instance);
            int moved = 0;
            for (int v = 0; v < uv.Length && v < positions.Length; ++v)
            {
                if (!places.TryGetValue(positions[v], out var kept))
                {
                    kept = new List<int>(2);
                    places.Add(positions[v], kept);
                }
                int near = kept.FindIndex(k => (uv[k] - uv[v]).magnitude <= tolerance);
                if (near < 0)
                    kept.Add(v);
                else if (!uv[v].Equals(uv[kept[near]]))
                {
                    uv[v] = uv[kept[near]];
                    ++moved;
                }
            }
            return moved;
        }

        // Whether two vertices carry the same data in every channel but UV0, compared where it matters, and the
        // lightmap's, which the repack writes.
        static Func<int, int, bool> SameVertex(Mesh mesh)
        {
            var normals = mesh.normals;
            var tangents = mesh.tangents;
            var colors = mesh.colors;
            var channels = new List<List<Vector4>>();
            for (int channel = 0; channel < 8; ++channel)
            {
                if (channel < 2)
                    continue;
                var values = new List<Vector4>();
                mesh.GetUVs(channel, values);
                if (values.Count == mesh.vertexCount)
                    channels.Add(values);
            }
            return (a, b) => (normals.Length == 0 || normals[a].Equals(normals[b]))
                && (tangents.Length == 0 || tangents[a].Equals(tangents[b]))
                && (colors.Length == 0 || colors[a].Equals(colors[b]))
                && channels.All(values => values[a].Equals(values[b]));
        }
    }
}
