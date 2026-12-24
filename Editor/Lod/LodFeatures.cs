using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>What the lightmap UVs of a generated level are for.</summary>
    internal enum LodUv2Seams
    {
        /// <summary>The level keeps the source's lightmap UVs: a chart's border is protected like a texture seam.</summary>
        Keep,
        /// <summary>The UV2 Transfer tab gives the level its lightmap UVs afterwards: the source's charts do not hold the reduction.</summary>
        Free
    }

    /// <summary>
    /// The edges and seams a reduction keeps, read once from a <see cref="LodSurface"/>: a
    /// shape edge (faces meeting at more than the shape angle, an open border, two materials
    /// meeting, more than two faces on an edge), a texture (UV0) seam, a lightmap (UV2) seam,
    /// a seam where the vertex colour changes. The answer is one flag byte per vertex of the
    /// reduction's own vertex list, as meshoptimizer's vertex flags take it. That list is the
    /// source's render vertices with two changes: a vertex two submeshes use is split, so a
    /// material's border is a seam the reducer sees; the vertices at one point that differ
    /// only in what is not kept (normals less than the shape angle apart, colours within the
    /// threshold, the lightmap UVs when they are free) are one, with their normals averaged.
    /// A split in the normals alone, at a smaller angle, therefore holds nothing.
    /// </summary>
    internal sealed class LodFeatures
    {
        [Flags]
        internal enum Edges : byte
        {
            None = 0,
            Border = 1,
            NonManifold = 2,
            Material = 4,
            Crease = 8,
            Uv0Seam = 16,
            Uv2Seam = 32,
            NormalSeam = 64,
            ColorSeam = 128,
            Shape = Border | NonManifold | Material | Crease
        }

        /// <summary>What holds a vertex, as a report names it.</summary>
        [Flags]
        internal enum Holds : byte
        {
            None = 0,
            ShapeEdge = 1,
            Uv0Seam = 2,
            Uv2Seam = 4,
            ColorSeam = 8,
            MaterialBorder = 16,
            Corner = 32,
            /// <summary>An open border: meshoptimizer moves its vertices only along it already.</summary>
            Border = 64
        }

        internal struct Settings
        {
            /// <summary>Faces meeting at more than this many degrees make a shape edge.</summary>
            public float shapeAngle;
            /// <summary>Colours that differ by more than this in a channel (0..1) make a seam.</summary>
            public float colorThreshold;
            public LodUv2Seams uv2Seams;

            internal static Settings Default => new Settings { shapeAngle = 35f, colorThreshold = .02f, uv2Seams = LodUv2Seams.Keep };
        }

        internal readonly LodSurface surface;
        internal readonly Settings settings;
        /// <summary>The source vertex of each of the reduction's vertices (the first of those merged into it).</summary>
        internal readonly int[] workSource;
        /// <summary>Each reduction vertex's normal: the average of the source normals merged into it; null without normals.</summary>
        internal readonly Vector3[] workNormals;
        /// <summary>The submesh each of the reduction's vertices belongs to: the first of its material (<see cref="LodSurface.materialOf"/>).</summary>
        internal readonly int[] workSubmesh;
        /// <summary>Every submesh's triangles over the reduction's vertices, submesh after submesh.</summary>
        internal readonly uint[] workIndices;
        /// <summary>Per triangle of <see cref="workIndices"/>, whether it and the next one are the halves of a quad.</summary>
        internal readonly bool[] firstHalf;
        /// <summary>The welded position of each reduction vertex.</summary>
        internal readonly int[] workSlot;
        internal readonly int slotCount;
        /// <summary>What holds each welded position.</summary>
        internal readonly Holds[] slotHold;
        /// <summary>The edges, by welded positions, that are shape edges.</summary>
        internal readonly List<(int a, int b)> shapeEdges = new List<(int a, int b)>();
        internal readonly int corners, uv0SeamEdges, uv2SeamEdges, colorSeamEdges, materialEdges, normalOnlySeams;
        internal readonly Vector3[] slotPositions;

        internal LodFeatures(LodSurface surface, Settings settings, CancellationToken cancel = default)
        {
            this.surface = surface;
            this.settings = settings;
            var weld = MeshGeometry.WeldPositions(surface.positions, out slotCount);
            firstHalf = new bool[surface.TriangleCount];
            BuildWorkVertices(weld, out workSource, out workSubmesh, out workIndices, out workNormals);
            workSlot = new int[workSource.Length];
            for (int w = 0; w < workSource.Length; w++) workSlot[w] = weld[workSource[w]];
            slotPositions = new Vector3[slotCount];
            for (int i = 0; i < surface.positions.Length; i++) slotPositions[weld[i]] = surface.positions[i];
            slotHold = new Holds[slotCount];
            cancel.ThrowIfCancellationRequested();

            var faceNormals = FaceNormals();
            var edges = CollectEdges(cancel);
            var shapeDegree = new int[slotCount];
            float creaseCos = Mathf.Cos(Mathf.Clamp(settings.shapeAngle, 0, 180) * Mathf.Deg2Rad);
            foreach (var pair in edges)
            {
                var kind = Classify(pair.Value, faceNormals, creaseCos);
                if (kind == Edges.None) continue;
                int a = (int)(pair.Key >> 32), b = (int)(pair.Key & 0xffffffff);
                if ((kind & Edges.Shape) != 0)
                {
                    shapeEdges.Add((a, b));
                    shapeDegree[a]++; shapeDegree[b]++;
                    // A border holds itself: protected, a seam that ends on it would lock its end.
                    Mark(a, b, kind == Edges.Border ? Holds.Border : Holds.ShapeEdge);
                }
                if ((kind & Edges.Material) != 0) { materialEdges++; Mark(a, b, Holds.MaterialBorder); }
                if ((kind & Edges.Uv0Seam) != 0) { uv0SeamEdges++; Mark(a, b, Holds.Uv0Seam); }
                if ((kind & Edges.Uv2Seam) != 0) { uv2SeamEdges++; Mark(a, b, Holds.Uv2Seam); }
                if ((kind & Edges.ColorSeam) != 0) { colorSeamEdges++; Mark(a, b, Holds.ColorSeam); }
                if ((kind & (Edges.NormalSeam | Edges.Shape | Edges.Uv0Seam | Edges.Uv2Seam | Edges.ColorSeam)) == Edges.NormalSeam) normalOnlySeams++;
            }
            shapeEdges.Sort((x, y) => x.a != y.a ? x.a.CompareTo(y.a) : x.b.CompareTo(y.b));
            corners = MarkCorners(shapeDegree, creaseCos);
        }

        void Mark(int a, int b, Holds hold) { slotHold[a] |= hold; slotHold[b] |= hold; }

        /// <summary>
        /// One flag byte per reduction vertex: Protect where a kept seam or a shape edge
        /// runs (the vertex moves only along it), Lock at a corner when
        /// <paramref name="lockCorners"/>.
        /// </summary>
        internal byte[] VertexFlags(bool lockCorners, bool keepShapeEdges = true) =>
            VertexFlags(lockCorners, keepShapeEdges ? Holds.None : Holds.ShapeEdge);

        /// <summary>The same, with the holds in <paramref name="release"/> not protected: what a level would be without them.</summary>
        internal byte[] VertexFlags(bool lockCorners, Holds release)
        {
            var protect = Holds.Uv0Seam | Holds.ColorSeam | Holds.MaterialBorder | Holds.ShapeEdge;
            if (settings.uv2Seams == LodUv2Seams.Keep) protect |= Holds.Uv2Seam;
            protect &= ~release;
            var flags = new byte[workSource.Length];
            for (int w = 0; w < flags.Length; w++)
            {
                var hold = slotHold[workSlot[w]];
                byte flag = 0;
                if ((hold & protect) != 0) flag |= MeshoptNative.VertexProtect;
                if (lockCorners && (hold & Holds.Corner) != 0) flag |= MeshoptNative.VertexLock;
                flags[w] = flag;
            }
            return flags;
        }

        /// <summary>
        /// The reduction's vertices: per material, the source vertices at each welded point,
        /// those that differ only in what is not kept made one (a union of every compatible
        /// pair, the smallest source index standing for the set).
        /// </summary>
        void BuildWorkVertices(int[] weld, out int[] source, out int[] submesh, out uint[] indices, out Vector3[] normals)
        {
            var s = surface;
            var sources = new List<int>(s.positions.Length);
            var owners = new List<int>(s.positions.Length);
            var normalSums = s.normals != null ? new List<Vector3>(s.positions.Length) : null;
            indices = new uint[s.TriangleCount * 3];
            var merged = new DisjointSet(s.positions.Length);
            var local = new int[s.positions.Length];
            var counted = new bool[s.positions.Length];
            var atSlot = new Dictionary<int, List<int>>();
            var clusters = new List<List<int>>();
            float normalCos = Mathf.Cos(Mathf.Clamp(settings.shapeAngle, 0, 180) * Mathf.Deg2Rad);
            int at = 0;
            for (int sub = 0; sub < s.submeshes.Length; sub++)
            {
                if (s.materialOf[sub] != sub) continue;
                atSlot.Clear();
                for (int i = 0; i < local.Length; i++) { local[i] = -1; counted[i] = false; }
                foreach (int vertex in OfMaterial(sub))
                {
                    if (!atSlot.TryGetValue(weld[vertex], out var group))
                    {
                        group = new List<int>(2);
                        atSlot.Add(weld[vertex], group);
                    }
                    if (!group.Contains(vertex)) group.Add(vertex);
                }
                foreach (var group in atSlot.Values) MergeCompatible(group, merged, clusters, normalCos);
                foreach (int vertex in OfMaterial(sub))
                {
                    int root = merged.Find(vertex);
                    if (local[root] < 0)
                    {
                        local[root] = sources.Count;
                        sources.Add(root);
                        owners.Add(sub);
                        normalSums?.Add(Vector3.zero);
                    }
                    if (!counted[vertex])
                    {
                        counted[vertex] = true;
                        if (normalSums != null) normalSums[local[root]] += s.normals[vertex];
                    }
                    indices[at++] = (uint)local[root];
                }
                // The next submesh makes its own vertices: every set of this one is taken apart.
                foreach (var group in atSlot.Values)
                    foreach (int vertex in group) merged.Detach(vertex);
            }

            // Every submesh of the material, one after another, the halves of its quads noted at their triangles.
            IEnumerable<int> OfMaterial(int first)
            {
                int face = at / 3;
                for (int sub = first; sub < s.submeshes.Length; sub++)
                {
                    if (s.materialOf[sub] != first) continue;
                    var triangles = s.submeshes[sub];
                    if (s.quads[sub]) for (int t = 0; t < triangles.Length / 3; t += 2) firstHalf[face + t] = true;
                    face += triangles.Length / 3;
                    foreach (int vertex in triangles) yield return vertex;
                }
            }
            source = sources.ToArray();
            submesh = owners.ToArray();
            normals = null;
            if (normalSums == null) return;
            normals = new Vector3[normalSums.Count];
            for (int w = 0; w < normals.Length; w++)
            {
                var n = normalSums[w];
                normals[w] = n.sqrMagnitude > 1e-20f ? n.normalized : s.normals[source[w]];
            }
        }

        /// <summary>
        /// The vertices of one point in one submesh made one where they are alike: a vertex joins
        /// the first set it is alike with every member of, so a chain of small differences never
        /// joins two vertices that differ past the thresholds.
        /// </summary>
        void MergeCompatible(List<int> group, DisjointSet merged, List<List<int>> clusters, float normalCos)
        {
            clusters.Clear();
            foreach (int vertex in group)
            {
                List<int> home = null;
                foreach (var cluster in clusters)
                {
                    bool alike = true;
                    foreach (int member in cluster)
                        if (!Compatible(member, vertex, normalCos)) { alike = false; break; }
                    if (alike) { home = cluster; break; }
                }
                if (home == null) clusters.Add(new List<int>(2) { vertex });
                else { merged.Union(home[0], vertex); home.Add(vertex); }
            }
        }

        /// <summary>Whether two vertices at one point differ only in what the reduction does not keep.</summary>
        bool Compatible(int a, int b, float normalCos)
        {
            var s = surface;
            if (s.uv0 != null && (s.uv0[a] - s.uv0[b]).sqrMagnitude > 1e-12f) return false;
            if (s.uv2 != null && settings.uv2Seams == LodUv2Seams.Keep && (s.uv2[a] - s.uv2[b]).sqrMagnitude > 1e-12f) return false;
            if (s.colors != null && ColorDistance(s.colors[a], s.colors[b]) > settings.colorThreshold) return false;
            if (s.extra != null && s.extra[a] != s.extra[b]) return false;
            return s.normals == null || Vector3.Dot(s.normals[a], s.normals[b]) >= normalCos;
        }

        Vector3[] FaceNormals()
        {
            var normals = new Vector3[workIndices.Length / 3];
            var p = surface.positions;
            for (int t = 0; t < normals.Length; t++)
            {
                var a = p[workSource[workIndices[t * 3]]];
                var b = p[workSource[workIndices[t * 3 + 1]]];
                var c = p[workSource[workIndices[t * 3 + 2]]];
                var n = Vector3.Cross(b - a, c - a);
                normals[t] = n;
            }
            // A quad that is not flat faces one way, the mean of its halves: what is hard is the edge between two
            // quads, not between the halves that happen to meet at it.
            for (int t = 0; t + 1 < normals.Length; t++)
                if (firstHalf[t]) normals[t] = normals[t + 1] = normals[t] + normals[t + 1];
            for (int t = 0; t < normals.Length; t++)
            {
                float length = normals[t].magnitude;
                normals[t] = length > 1e-12f ? normals[t] / length : Vector3.zero;
            }
            return normals;
        }

        /// <summary>The faces on an edge: the first two, and how many there are.</summary>
        struct EdgeFaces { public int first, second, count; }

        Dictionary<long, EdgeFaces> CollectEdges(CancellationToken cancel)
        {
            var edges = new Dictionary<long, EdgeFaces>(workIndices.Length, PackedKeyComparer.Instance);
            int triangles = workIndices.Length / 3;
            for (int t = 0; t < triangles; t++)
            {
                if ((t & 4095) == 0) cancel.ThrowIfCancellationRequested();
                for (int k = 0; k < 3; k++)
                {
                    int a = workSlot[workIndices[t * 3 + k]], b = workSlot[workIndices[t * 3 + (k + 1) % 3]];
                    if (a == b) continue;
                    long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                    edges.TryGetValue(key, out var faces);
                    if (faces.count == 0) faces.first = t;
                    else if (faces.count == 1) faces.second = t;
                    faces.count++;
                    edges[key] = faces;
                }
            }
            return edges;
        }

        Edges Classify(EdgeFaces faces, Vector3[] faceNormals, float creaseCos)
        {
            if (faces.count == 1) return Edges.Border;
            if (faces.count > 2) return Edges.NonManifold;
            var kind = Edges.None;
            int f = faces.first, g = faces.second;
            if (workSubmesh[workIndices[f * 3]] != workSubmesh[workIndices[g * 3]]) kind |= Edges.Material;
            Vector3 n = faceNormals[f], m = faceNormals[g];
            // The diagonal of a quad that is not flat is no hard edge, however far it is bent.
            if (!Halves(f, g) && n != Vector3.zero && m != Vector3.zero && Vector3.Dot(n, m) < creaseCos) kind |= Edges.Crease;
            return kind | Seams(f, g);
        }

        /// <summary>Whether two triangles are the halves of one quad.</summary>
        bool Halves(int f, int g) => f < g ? g == f + 1 && firstHalf[f] : f == g + 1 && firstHalf[g];

        /// <summary>The attribute seams along the edge two faces share: compared at both of its ends.</summary>
        Edges Seams(int f, int g)
        {
            var seams = Edges.None;
            for (int k = 0; k < 3; k++)
            {
                int corner = (int)workIndices[f * 3 + k];
                int other = CornerAt(g, workSlot[corner]);
                if (other < 0 || other == corner) continue;
                seams |= Differences(corner, other);
            }
            return seams;
        }

        int CornerAt(int face, int slot)
        {
            for (int k = 0; k < 3; k++)
                if (workSlot[workIndices[face * 3 + k]] == slot) return (int)workIndices[face * 3 + k];
            return -1;
        }

        /// <summary>What differs between two reduction vertices at one point.</summary>
        Edges Differences(int x, int y)
        {
            var s = surface;
            int a = workSource[x], b = workSource[y];
            var seams = Edges.None;
            if (s.uv0 != null && (s.uv0[a] - s.uv0[b]).sqrMagnitude > 1e-12f) seams |= Edges.Uv0Seam;
            // Other UV data a level copies is held like a texture seam.
            if (s.extra != null && s.extra[a] != s.extra[b]) seams |= Edges.Uv0Seam;
            if (s.uv2 != null && (s.uv2[a] - s.uv2[b]).sqrMagnitude > 1e-12f) seams |= Edges.Uv2Seam;
            if (workNormals != null && Vector3.Dot(workNormals[x], workNormals[y]) < .99999f) seams |= Edges.NormalSeam;
            if (s.colors != null && ColorDistance(s.colors[a], s.colors[b]) > settings.colorThreshold) seams |= Edges.ColorSeam;
            return seams;
        }

        static float ColorDistance(Color a, Color b) =>
            Mathf.Max(Mathf.Max(Mathf.Abs(a.r - b.r), Mathf.Abs(a.g - b.g)), Mathf.Max(Mathf.Abs(a.b - b.b), Mathf.Abs(a.a - b.a)));

        /// <summary>
        /// A corner is where shape edges end or branch (one, or three and more, meet), or
        /// where the two that meet turn by more than the shape angle.
        /// </summary>
        int MarkCorners(int[] shapeDegree, float creaseCos)
        {
            var turn = new Vector3[slotCount];
            var firstDirection = new Vector3[slotCount];
            var seen = new bool[slotCount];
            foreach (var (a, b) in shapeEdges)
            {
                var d = (slotPositions[b] - slotPositions[a]).normalized;
                Remember(a, d); Remember(b, -d);
            }
            int count = 0;
            for (int slot = 0; slot < slotCount; slot++)
            {
                int degree = shapeDegree[slot];
                bool corner = degree == 1 || degree > 2 || (degree == 2 && Vector3.Dot(firstDirection[slot], turn[slot]) > -creaseCos);
                if (!corner) continue;
                slotHold[slot] |= Holds.Corner;
                count++;
            }
            return count;

            void Remember(int slot, Vector3 outward)
            {
                if (!seen[slot]) { firstDirection[slot] = outward; seen[slot] = true; }
                else turn[slot] = outward;
            }
        }
    }
}
