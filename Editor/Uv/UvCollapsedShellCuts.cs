using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// Cuts a shell whose UV0 is collapsed (no UV area: its faces on one texel of a trim sheet),
    /// or whose faces collapsed in UV0 hold most of its 3D area, and whose faces do not face one
    /// way into pieces that each do, before the repack. The
    /// repack has no UV0 shape to start such a shell from: ARAP fails and the shell is projected
    /// onto one plane (<see cref="XatlasRepack.ProjectCollapsedShell"/>), where the faces across
    /// it (the walls of a hole: a tube) fall to lines. Each piece holds faces within
    /// <see cref="MaxAngle"/> of the normal of the face it grew from, so its projection keeps them.
    /// A shell that has UV area keeps it, but the collapsed strips extruded from it (faces on its
    /// edge with no UV area, out to vertices no healthy face of the shell holds: the lip of a door
    /// frame) are cut off it the same way: developed from the edge, two strips that meet at a
    /// corner lay over each other. A collapsed bevel between healthy faces stays for
    /// <see cref="BevelUvRecovery"/>, which develops it from both sides.
    /// </summary>
    internal static class UvCollapsedShellCuts
    {
        /// <summary>The widest angle between a piece's faces and the normal of the face it grew from.</summary>
        internal const float MaxAngle = 45f;

        internal sealed class Plan
        {
            /// <summary>Per face: its piece; faces of the same shell and piece share an id.</summary>
            internal int[] regions;
            internal int cuts, shells;
            /// <summary>Collapsed strips cut off shells that have UV area, and the pieces they were cut into.</summary>
            internal int strips, stripPieces;
        }

        /// <summary>
        /// The pieces of the mesh's collapsed shells that face more than one way, and of the
        /// collapsed strips extruded from the other shells; the rest of every shell is one piece.
        /// </summary>
        /// <param name="halves">Per face the other half of its quad (<see cref="SubmeshTopology.OtherHalves"/>):
        /// a quad goes into one piece, unless it is folded along its diagonal so far that no piece holds both halves.</param>
        internal static Plan Find(Vector2[] uv, int[] triangles, Vector3[] positions, int[] halves = null, CancellationToken token = default)
        {
            int faceCount = triangles.Length / 3;
            var plan = new Plan { regions = new int[faceCount] };
            var shells = UvShellExtractor.Extract(uv, triangles);
            var uvFlat = new float[uv.Length * 2];
            for (int v = 0; v < uv.Length; ++v) { uvFlat[v * 2] = uv[v].x; uvFlat[v * 2 + 1] = uv[v].y; }
            var sides = new Sides(triangles, positions, halves);
            int next = 0;
            foreach (var shell in shells)
            {
                token.ThrowIfCancellationRequested();
                int first = next;
                if (shell.faceIndices.Count > 1 && XatlasRepack.IsCollapsed(shell, triangles, positions, uvFlat))
                    next = Grow(shell.faceIndices, triangles, positions, sides, plan.regions, next, token);
                // A shell mostly collapsed that faces one way keeps its UV area: its strips are cut as any shell's.
                else if (!(shell.faceIndices.Count > 1 && MostlyCollapsed(shell.faceIndices, uv, triangles, positions, sides)
                    && FacesMoreThanOneWay(shell.faceIndices, triangles, positions, sides, plan.regions, ref next, token)))
                {
                    foreach (int f in shell.faceIndices) plan.regions[f] = next;
                    next = CutStrips(shell.faceIndices, uv, triangles, positions, sides, plan, next + 1, token);
                }
                if (next - first > 1) { plan.cuts += next - first - 1; ++plan.shells; }
            }
            return plan;
        }

        // The way every face faces, and the quads that go into pieces whole.
        sealed class Sides
        {
            static readonly float CosMax = Mathf.Cos(MaxAngle * Mathf.Deg2Rad);

            /// <summary>Per face its own normal, zero without 3D area and for a half next to nothing of its quad.</summary>
            internal readonly Vector3[] normals;
            readonly Vector3[] seeds;
            readonly int[] halves;

            // A quad goes whole while both its halves are within the angle of the way it faces between them; one
            // folded further goes as two triangles.
            internal Sides(int[] triangles, Vector3[] positions, int[] otherHalves)
            {
                normals = seeds = MeshGeometry.FaceNormals(positions, triangles);
                if (otherHalves == null) return;
                halves = (int[])otherHalves.Clone();
                seeds = new Vector3[normals.Length];
                for (int f = 0; f < halves.Length; ++f)
                {
                    int half = halves[f];
                    if (half < 0) seeds[f] = normals[f];
                    if (half < f) continue;
                    // The halves are a b c and a c d.
                    Vector3 a = positions[triangles[f * 3]], b = positions[triangles[f * 3 + 1]], c = positions[triangles[f * 3 + 2]], d = positions[triangles[half * 3 + 2]];
                    var (first, second) = MeshGeometry.HalvesWithSay(a, b, c, d);
                    if (!first) normals[f] = Vector3.zero;
                    if (!second) normals[half] = Vector3.zero;
                    seeds[f] = normals[f]; seeds[half] = normals[half];
                    var between = Vector3.Cross(c - a, d - b);
                    float length = between.magnitude;
                    if (length > 0 && Within(normals[f], between / length) && Within(normals[half], between / length))
                        seeds[f] = seeds[half] = between / length;
                    else if (normals[f] != Vector3.zero && normals[half] != Vector3.zero) halves[f] = halves[half] = -1;
                }
            }

            /// <summary>The other half of a face's quad, -1 for a triangle and for a quad that goes as two.</summary>
            internal int Half(int face) => halves == null ? -1 : halves[face];

            /// <summary>The normal of a piece grown from a face: the face's, or its quad's.</summary>
            internal Vector3 Seed(int face) => seeds[face];

            /// <summary>Whether a face, with its quad, faces within the angle of a piece's normal.</summary>
            internal bool Fits(int face, Vector3 seedNormal)
                => Within(normals[face], seedNormal) && (Half(face) < 0 || Within(normals[Half(face)], seedNormal));

            // A face without a normal (no area) goes with its neighbour.
            static bool Within(Vector3 normal, Vector3 seedNormal)
                => normal == Vector3.zero || seedNormal == Vector3.zero || Vector3.Dot(normal, seedNormal) >= CosMax;
        }

        // Whether the faces collapsed in UV0 hold most of a shell's 3D area. Its UV0 then
        // describes the least of it, whatever the rest's shape: a shell on a speck of a trim
        // sheet (Univer_Interior_Core: 66 faces in 0.00023 x 0.000057 of UV0, 78 % of the area
        // on faces with no UV area, the rest stretched 20 to 800 times) is cut like a collapsed
        // one. Kept whole, the faces left between its collapsed bevels faced seven ways and no
        // projection or ARAP could give it a shape: it stayed 200 times under the density.
        static bool MostlyCollapsed(List<int> faces, Vector2[] uv, int[] triangles, Vector3[] positions, Sides sides)
        {
            var collapsed = new List<int>();
            Classify(faces, uv, triangles, positions, sides, collapsed, new HashSet<int>());
            if (collapsed.Count == 0) return false;
            double collapsedArea = collapsed.Sum(f => FaceArea(f, triangles, positions));
            double total = faces.Sum(f => FaceArea(f, triangles, positions));
            return collapsedArea > total * .5;
        }

        // Grows a shell's pieces and keeps them when there is more than one; otherwise leaves next as it was.
        static bool FacesMoreThanOneWay(List<int> faces, int[] triangles, Vector3[] positions, Sides sides, int[] regions, ref int next,
            CancellationToken token)
        {
            int grown = Grow(faces, triangles, positions, sides, regions, next, token);
            if (grown - next < 2) return false;
            next = grown;
            return true;
        }

        // Grows pieces across shared edges from the largest unassigned face, each keeping the
        // faces within the angle of that face's normal; returns the next free piece id.
        static int Grow(List<int> faces, int[] triangles, Vector3[] positions, Sides sides, int[] regions, int next, CancellationToken token)
        {
            var byEdge = FacesByEdge(faces, triangles);
            var assigned = new HashSet<int>();
            foreach (int seed in faces.OrderByDescending(f => FaceArea(f, triangles, positions)).ThenBy(f => f))
            {
                token.ThrowIfCancellationRequested();
                if (assigned.Contains(seed)) continue;
                GrowPiece(seed, next++, triangles, sides, byEdge, assigned, regions);
            }
            return next;
        }

        // The piece of one seed: every face reached across shared edges that faces within the angle of the seed,
        // a quad with both its halves.
        static void GrowPiece(int seed, int piece, int[] triangles, Sides sides,
            Dictionary<(int, int), List<int>> byEdge, HashSet<int> assigned, int[] regions)
        {
            var seedNormal = sides.Seed(seed);
            var open = new Queue<int>();
            Take(seed);
            while (open.Count > 0)
            {
                int f = open.Dequeue();
                for (int e = 0; e < 3; ++e)
                    foreach (int g in byEdge[EdgeKey(triangles, f, e)])
                        if (!assigned.Contains(g) && sides.Fits(g, seedNormal)) Take(g);
            }

            void Take(int f)
            {
                assigned.Add(f);
                regions[f] = piece;
                open.Enqueue(f);
                int half = sides.Half(f);
                if (half >= 0 && !assigned.Contains(half)) Take(half);
            }
        }

        // Cuts the collapsed strips off a shell that has UV area into pieces of their own;
        // returns the next free piece id.
        static int CutStrips(List<int> faces, Vector2[] uv, int[] triangles, Vector3[] positions, Sides sides, Plan plan, int next,
            CancellationToken token)
        {
            var collapsed = new List<int>();
            var healthy = new HashSet<int>();
            Classify(faces, uv, triangles, positions, sides, collapsed, healthy);
            if (collapsed.Count == 0 || healthy.Count == 0) return next;
            foreach (var component in Components(collapsed, triangles))
            {
                if (component.TrueForAll(f => OnHealthyFaces(f, triangles, healthy))) continue;
                int before = next;
                next = Grow(component, triangles, positions, sides, plan.regions, next, token);
                ++plan.strips;
                plan.stripPieces += next - before;
            }
            return next;
        }

        // Splits a shell's faces into collapsed ones (UV0 anisotropy past BevelUvRecovery's limit)
        // and the vertices of the healthy ones; a face without 3D area is neither, and stays with the shell.
        // A quad is collapsed with either half: cut off alone, that half would part the quad.
        static void Classify(List<int> faces, Vector2[] uv, int[] triangles, Vector3[] positions, Sides sides,
            List<int> collapsed, HashSet<int> healthy)
        {
            foreach (int f in faces)
            {
                if (Collapsed(f) || sides.Half(f) >= 0 && Collapsed(sides.Half(f))) collapsed.Add(f);
                else if (sides.normals[f] != Vector3.zero)
                    for (int k = 0; k < 3; ++k) healthy.Add(triangles[f * 3 + k]);
            }

            bool Collapsed(int f)
            {
                if (sides.normals[f] == Vector3.zero) return false;
                int a = triangles[f * 3], b = triangles[f * 3 + 1], c = triangles[f * 3 + 2];
                double metric = ReverseUvTransfer.TriangleAnisotropy(positions[a], positions[b], positions[c], uv[a], uv[b], uv[c]);
                return !double.IsFinite(metric) || metric > BevelUvRecovery.CollapsedAnisotropy;
            }
        }

        // A bevel between healthy faces has every vertex on one of them; a strip extruded from
        // the shell reaches out to a vertex none holds.
        static bool OnHealthyFaces(int face, int[] triangles, HashSet<int> healthy)
            => healthy.Contains(triangles[face * 3]) && healthy.Contains(triangles[face * 3 + 1]) && healthy.Contains(triangles[face * 3 + 2]);

        // The faces joined across shared edges, in the order of their first face.
        static IEnumerable<List<int>> Components(List<int> faces, int[] triangles)
        {
            var slot = new Dictionary<int, int>(faces.Count);
            for (int i = 0; i < faces.Count; ++i) slot.Add(faces[i], i);
            var sets = new DisjointSet(faces.Count);
            foreach (var shared in FacesByEdge(faces, triangles).Values)
                for (int i = 1; i < shared.Count; ++i) sets.Union(slot[shared[0]], slot[shared[i]]);
            return faces.GroupBy(f => sets.Find(slot[f])).Select(g => g.ToList());
        }

        static Dictionary<(int, int), List<int>> FacesByEdge(List<int> faces, int[] triangles)
        {
            var byEdge = new Dictionary<(int, int), List<int>>();
            foreach (int f in faces)
                for (int e = 0; e < 3; ++e)
                {
                    var key = EdgeKey(triangles, f, e);
                    if (!byEdge.TryGetValue(key, out var list))
                    {
                        list = new List<int>(2);
                        byEdge.Add(key, list);
                    }
                    list.Add(f);
                }
            return byEdge;
        }

        static (int, int) EdgeKey(int[] triangles, int face, int edge)
        {
            int a = triangles[face * 3 + edge], b = triangles[face * 3 + (edge + 1) % 3];
            return a < b ? (a, b) : (b, a);
        }

        static double FaceArea(int face, int[] triangles, Vector3[] positions)
            => Vector3.Cross(positions[triangles[face * 3 + 1]] - positions[triangles[face * 3]],
                positions[triangles[face * 3 + 2]] - positions[triangles[face * 3]]).magnitude;

        /// <summary>
        /// A copy of <paramref name="source"/> with each cut piece on vertices of its own, for the
        /// repack (vertices split along the cuts, every channel kept, a Quads submesh kept as quads
        /// where no cut parts a quad's two triangles); null when nothing is cut, or when a submesh is
        /// lines or points, which no copy carries.
        /// </summary>
        internal static Mesh CopyForRepack(Mesh source)
            => Read(source, out var uv, out var triangles, out var positions, out var halves) ? Cut(source, triangles, Find(uv, triangles, positions, halves)) : null;

        /// <summary>
        /// The same copy, with <paramref name="useAsync"/> the pieces found on a worker, where the operation's
        /// Cancel stops it: the calling thread reads the mesh and makes the copy.
        /// </summary>
        internal static async Task<Mesh> CopyForRepackAsync(Mesh source, bool useAsync, CancellationToken token = default)
        {
            if (!Read(source, out var uv, out var triangles, out var positions, out var halves)) return null;
            var plan = await ReverseUvTransfer.RunForwardCpuWork(t => Find(uv, triangles, positions, halves, t), useAsync, token);
            return Cut(source, triangles, plan);
        }

        // What the pieces are found from; false for a mesh without a UV0, which has no shells, or with lines or points.
        static bool Read(Mesh source, out Vector2[] uv, out int[] triangles, out Vector3[] positions, out int[] halves)
        {
            uv = source.uv;
            triangles = null;
            positions = null;
            halves = null;
            if (uv == null || uv.Length != source.vertexCount || !SubmeshTopology.OnlyFaces(source)) return false;
            triangles = source.triangles;
            positions = source.vertices;
            halves = SubmeshTopology.OtherHalves(source);
            return true;
        }

        static Mesh Cut(Mesh source, int[] triangles, Plan plan)
        {
            if (plan.cuts == 0) return null;
            var tags = new Vector2[triangles.Length];
            for (int i = 0; i < tags.Length; ++i) tags[i] = new Vector2(plan.regions[i / 3], 0);
            var copy = ReverseUvMesh.Copy(source, triangles, tags);
            copy.name = source.name;
            UvtLog.Info(UvtLog.Category.Repack,
                $"[CollapsedCuts] '{source.name}': {plan.shells} shell(s) cut into {plan.shells + plan.cuts} piece(s): collapsed shells facing more than one way, " +
                $"and {plan.strips} collapsed strip(s) extruded from shells with a UV0 ({plan.stripPieces} piece(s)); each collapsed piece within {MaxAngle:0}° of one normal.");
            return copy;
        }
    }
}
