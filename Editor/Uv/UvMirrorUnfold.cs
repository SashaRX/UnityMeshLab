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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class UvMirrorUnfold
    {
        /// <summary>The widest angle between the two faces across an edge that is joined: one plane.</summary>
        internal const float MaxAngle = 5f;

        /// <summary>How far an edge shared by two groups may miss after the move, as a share of the moved group's UV diagonal.</summary>
        const double SeamTolerance = 1e-4;

        internal sealed class Plan
        {
            /// <summary>Per vertex: its UV with the mirrored halves unfolded.</summary>
            internal Vector2[] uv;
            /// <summary>Per vertex: the vertex it is welded to (itself where nothing is joined).</summary>
            internal int[] vertex;
            /// <summary>Shells turned over and joined; shells before; pairs left apart because the halves would overlap or do not fit.</summary>
            internal int joined, shells, overlapping, misfit;
        }

        /// <summary>The unfolded copy of a mesh and its UV0 for the pack (in the metric the plan was made in).</summary>
        internal sealed class Unfolded
        {
            internal Mesh mesh;
            internal Vector2[] uv;
        }

        struct Seam
        {
            // The same edge of the model in two shells: a0-a1 in one, b0-b1 in the other (a0 and b0 at one position).
            public int a0, a1, b0, b1;
            public float length;
        }

        sealed class Group
        {
            public List<int> faces = new List<int>();
            public List<int> vertices = new List<int>();
            public int sign;
        }

        /// <summary>
        /// Which shells are turned over and joined. <paramref name="sameVertex"/>: two vertices at one
        /// position carry the same data in every channel, so one can stand for both.
        /// </summary>
        internal static Plan Find(Vector3[] positions, Vector2[] uv, int[] triangles, Func<int, int, bool> sameVertex,
            CancellationToken token = default)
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
            var seams = Seams(positions, uv, triangles, shells, groups, sameVertex, token);
            if (seams.Count == 0)
                return plan;

            var weld = new DisjointSet(uv.Length);
            var refused = new HashSet<(int, int)>();
            var test = new UvAtlasDiagnostics.IntersectionTest();
            bool progress = true;
            while (progress)
            {
                progress = false;
                foreach (var seam in seams)
                {
                    token.ThrowIfCancellationRequested();
                    int a = shells.Find(seam.a0), b = shells.Find(seam.b0);
                    if (a == b || !refused.Add((Math.Min(a, b), Math.Max(a, b))))
                        continue;
                    // The smaller group moves; of two alike, the one that comes later in the mesh.
                    bool moveB = groups[b].faces.Count < groups[a].faces.Count || groups[b].faces.Count == groups[a].faces.Count && b > a;
                    int still = moveB ? a : b, moved = moveB ? b : a;
                    var trial = Move(plan.uv, seams, shells, groups, still, moved);
                    if (trial == null)
                    {
                        plan.misfit++;
                        continue;
                    }
                    if (Overlap(trial, triangles, groups[still].faces, groups[moved].faces, test))
                    {
                        plan.overlapping++;
                        continue;
                    }
                    plan.uv = trial;
                    Join(seams, shells, weld, groups, still, moved);
                    plan.joined++;
                    progress = true;
                }
            }
            for (int v = 0; v < plan.vertex.Length; ++v)
                plan.vertex[v] = weld.Find(v);
            return plan;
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
                    groups.Add(root, group);
                }
                group.faces.Add(f);
                int sign = Math.Sign(Area(uv[triangles[f * 3]], uv[triangles[f * 3 + 1]], uv[triangles[f * 3 + 2]]));
                if (sign == 0)
                    continue;
                if (group.sign != 0 && group.sign != sign)
                    mixed.Add(root);
                group.sign = sign;
            }
            foreach (int root in mixed)
                groups[root].sign = 0;
            for (int v = 0; v < uv.Length; ++v)
                if (groups.TryGetValue(shells.Find(v), out var group))
                    group.vertices.Add(v);
            return groups;
        }

        static double Area(Vector2 a, Vector2 b, Vector2 c) =>
            ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)c.x - a.x) * ((double)b.y - a.y);

        // The edges two shells of opposite hand share in one plane, on the same vertices; the longest first.
        static List<Seam> Seams(Vector3[] positions, Vector2[] uv, int[] triangles, DisjointSet shells,
            Dictionary<int, Group> groups, Func<int, int, bool> sameVertex, CancellationToken token)
        {
            var normals = MeshGeometry.FaceNormals(positions, triangles);
            var uses = new Dictionary<(Vector3, Vector3), List<(int face, int low, int high)>>();
            for (int f = 0; f < triangles.Length / 3; ++f)
                for (int k = 0; k < 3; ++k)
                {
                    int v = triangles[f * 3 + k], w = triangles[f * 3 + (k + 1) % 3];
                    if (positions[v].Equals(positions[w]))
                        continue;
                    bool ordered = Before(positions[v], positions[w]);
                    int low = ordered ? v : w, high = ordered ? w : v;
                    var key = (positions[low], positions[high]);
                    if (!uses.TryGetValue(key, out var list))
                    {
                        list = new List<(int, int, int)>(2);
                        uses.Add(key, list);
                    }
                    list.Add((f, low, high));
                }
            float cosine = Mathf.Cos(MaxAngle * Mathf.Deg2Rad);
            var seams = new List<Seam>();
            foreach (var list in uses.Values)
            {
                token.ThrowIfCancellationRequested();
                if (list.Count != 2)
                    continue;
                var (fa, a0, a1) = list[0];
                var (fb, b0, b1) = list[1];
                int ra = shells.Find(a0), rb = shells.Find(b0);
                if (ra == rb || groups[ra].sign * groups[rb].sign != -1)
                    continue;
                if (Vector3.Dot(normals[fa], normals[fb]) < cosine || !sameVertex(a0, b0) || !sameVertex(a1, b1))
                    continue;
                if (!uv[a0].Equals(uv[b0]) || !uv[a1].Equals(uv[b1]))
                    continue;
                seams.Add(new Seam { a0 = a0, a1 = a1, b0 = b0, b1 = b1, length = Vector3.Distance(positions[a0], positions[a1]) });
            }
            return seams.OrderByDescending(seam => seam.length).ThenBy(seam => Math.Min(seam.a0, seam.b0)).ToList();
        }

        static bool Before(Vector3 a, Vector3 b)
        {
            if (!a.x.Equals(b.x)) return a.x < b.x;
            if (!a.y.Equals(b.y)) return a.y < b.y;
            return a.z < b.z;
        }

        // The UVs with the moved group laid against the still one: the rigid move (turned over when the two are of
        // opposite hand now) that takes every edge they share onto its other side. Null when no such move fits them all.
        static Vector2[] Move(Vector2[] uv, List<Seam> seams, DisjointSet shells, Dictionary<int, Group> groups, int still, int moved)
        {
            var from = new List<Vector2>();
            var to = new List<Vector2>();
            var snap = new List<(int vertex, int onto)>();
            foreach (var seam in seams)
            {
                int a = shells.Find(seam.a0), b = shells.Find(seam.b0);
                bool forward = a == still && b == moved;
                if (!forward && !(a == moved && b == still))
                    continue;
                snap.Add(forward ? (seam.b0, seam.a0) : (seam.a0, seam.b0));
                snap.Add(forward ? (seam.b1, seam.a1) : (seam.a1, seam.b1));
            }
            foreach (var (vertex, onto) in snap)
            {
                from.Add(uv[vertex]);
                to.Add(uv[onto]);
            }
            bool flip = groups[still].sign != groups[moved].sign;
            double fx = 0, fy = 0, tx = 0, ty = 0;
            for (int i = 0; i < from.Count; ++i)
            {
                fx += from[i].x; fy += Mirror(from[i].y, flip);
                tx += to[i].x; ty += to[i].y;
            }
            fx /= from.Count; fy /= from.Count; tx /= from.Count; ty /= from.Count;
            double dot = 0, cross = 0;
            for (int i = 0; i < from.Count; ++i)
            {
                double px = from[i].x - fx, py = Mirror(from[i].y, flip) - fy, qx = to[i].x - tx, qy = to[i].y - ty;
                dot += px * qx + py * qy;
                cross += px * qy - py * qx;
            }
            double length = Math.Sqrt(dot * dot + cross * cross);
            if (!(length > 0))
                return null;
            double cos = dot / length, sin = cross / length;
            Vector2 Placed(Vector2 p)
            {
                double x = p.x - fx, y = Mirror(p.y, flip) - fy;
                return new Vector2((float)(cos * x - sin * y + tx), (float)(sin * x + cos * y + ty));
            }

            var min = new Vector2(float.MaxValue, float.MaxValue);
            var max = new Vector2(float.MinValue, float.MinValue);
            foreach (int v in groups[moved].vertices)
            {
                min = Vector2.Min(min, uv[v]);
                max = Vector2.Max(max, uv[v]);
            }
            double tolerance = (max - min).magnitude * SeamTolerance;
            for (int i = 0; i < from.Count; ++i)
                if ((Placed(from[i]) - to[i]).magnitude > tolerance)
                    return null;
            var trial = (Vector2[])uv.Clone();
            foreach (int v in groups[moved].vertices)
                trial[v] = Placed(uv[v]);
            // The shared edges lie on the still group's exactly: their vertices become one.
            foreach (var (vertex, onto) in snap)
                trial[vertex] = uv[onto];
            return trial;
        }

        static double Mirror(double y, bool flip) => flip ? -y : y;

        // Whether a face of one group lies over a face of the other (edges and corners that only touch do not count).
        static bool Overlap(Vector2[] uv, int[] triangles, List<int> still, List<int> moved, UvAtlasDiagnostics.IntersectionTest test)
        {
            var geometry = new RemeshNative.Geometry { uv = uv, indices = triangles };
            (float min, float max, int face)[] Spans(List<int> faces) => faces.Select(f =>
            {
                float a = uv[triangles[f * 3]].x, b = uv[triangles[f * 3 + 1]].x, c = uv[triangles[f * 3 + 2]].x;
                return (Mathf.Min(a, Mathf.Min(b, c)), Mathf.Max(a, Mathf.Max(b, c)), f);
            }).OrderBy(span => span.Item1).ToArray();

            var first = Spans(still);
            foreach (var span in Spans(moved))
                for (int i = 0; i < first.Length && first[i].min <= span.max; ++i)
                    if (first[i].max >= span.min && test.OverlapsInAtlas(geometry, first[i].face, span.face))
                        return true;
            return false;
        }

        static void Join(List<Seam> seams, DisjointSet shells, DisjointSet weld, Dictionary<int, Group> groups, int still, int moved)
        {
            foreach (var seam in seams)
            {
                int a = shells.Find(seam.a0), b = shells.Find(seam.b0);
                if (!(a == still && b == moved) && !(a == moved && b == still))
                    continue;
                weld.Union(seam.a0, seam.b0);
                weld.Union(seam.a1, seam.b1);
            }
            var into = groups[still];
            var from = groups[moved];
            shells.Union(still, moved);
            into.faces.AddRange(from.faces);
            into.vertices.AddRange(from.vertices);
            groups.Remove(still);
            groups.Remove(moved);
            groups.Add(shells.Find(still), into);
        }

        /// <summary>
        /// A copy of <paramref name="source"/> with its mirrored halves welded along the edges they
        /// are joined at, and the UV0 the repack packs it from, in the metric given; null when
        /// nothing is joined. The copy's own UV0 is the source's.
        /// </summary>
        internal static Unfolded CopyForRepack(Mesh source, Vector2 metric, CancellationToken token = default)
        {
            // A skinned mesh's vertices are not compared by their weights here, and a one-component UV0 has no layout to unfold.
            if (MeshAccess.IsDeformed(source) || source.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.TexCoord0) < 2)
                return null;
            for (int sub = 0; sub < source.subMeshCount; ++sub)
                if (source.GetTopology(sub) != MeshTopology.Triangles)
                    return null;
            var uv = source.uv.Select(p => Vector2.Scale(p, metric)).ToArray();
            if (uv.Length != source.vertexCount)
                return null;
            var triangles = source.triangles;
            var plan = Find(source.vertices, uv, triangles, SameVertex(source), token);
            if (plan.joined == 0)
                return null;
            var welded = triangles.Select(v => plan.vertex[v]).ToArray();
            var copy = ReverseUvMesh.Copy(source, welded, new Vector2[welded.Length]);
            copy.name = source.name;
            var corners = copy.triangles;
            var unfolded = new Vector2[copy.vertexCount];
            for (int i = 0; i < corners.Length; ++i)
                unfolded[corners[i]] = plan.uv[welded[i]];
            string left = plan.overlapping + plan.misfit == 0 ? ""
                : $"; {plan.overlapping + plan.misfit} pair(s) left apart ({plan.overlapping} would overlap, {plan.misfit} do not fit one move)";
            UvtLog.Info(UvtLog.Category.Repack,
                $"[MirrorUnfold] '{source.name}': {plan.joined} mirrored shell(s) unfolded across the edge they share in one plane: "
                + $"{plan.shells} → {plan.shells - plan.joined} shells{left}. UV0 as authored is kept.");
            return new Unfolded { mesh = copy, uv = unfolded };
        }

        // Whether two vertices carry the same data in every channel but the lightmap's, which the repack writes.
        static Func<int, int, bool> SameVertex(Mesh mesh)
        {
            var normals = mesh.normals;
            var tangents = mesh.tangents;
            var colors = mesh.colors;
            var channels = new List<List<Vector4>>();
            for (int channel = 0; channel < 8; ++channel)
            {
                if (channel == 1)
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
