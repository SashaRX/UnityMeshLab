using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using static SashaRX.UnityMeshLab.FiniteValues;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// For LODs that share the LOD0 lightmap: a face reads the light of the LOD0
    /// surface its UV2 lies on. A target shell whose UV2 collapsed to a point or a
    /// line (a rejected shell stays at (0,0)) reads one texel or one row of them,
    /// whatever lies there. Each of its faces takes instead the UV2 of the LOD0
    /// surface under it, within one LOD0 chart, and may overlap other faces lying
    /// on that surface: under a shared lightmap they read the same light. So does a
    /// face stretched from one LOD0 chart to another, which reads whatever is packed
    /// between them, and a face lying on a LOD0 face that faces the other way (the
    /// underside of a board whose UV0 the LOD mirrors onto its top), which reads
    /// the light of the other side, a face lying on LOD0 surface farther from it
    /// than its own size (another board of a shelf), and a single face squashed to no UV2 area
    /// inside a shell that kept its size.
    /// </summary>
    internal static class SharedLightmapFallback
    {
        /// <summary>What the fallback did, for the log.</summary>
        internal sealed class Report
        {
            /// <summary>Target shells with 3D area whose UV2 collapsed to a point or a line.</summary>
            public int shells;
            /// <summary>Their faces with 3D area.</summary>
            public int faces;
            /// <summary>Faces of other shells with an edge stretched from one LOD0 chart to another.</summary>
            public int across;
            /// <summary>Faces of other shells lying in UV2 on a LOD0 face that faces the other way.</summary>
            public int otherSide;
            /// <summary>Faces of other shells squashed to no UV2 area.</summary>
            public int squashed;
            /// <summary>Faces of other shells lying in UV2 on LOD0 surface farther from them than their own size, given the surface under them.</summary>
            public int farAway;
            /// <summary>Such faces left as they were: the surface under them gave them one point only.</summary>
            public int farAwayKept;
            /// <summary>Faces given the UV2 of the LOD0 surface under them.</summary>
            public int placed;
            /// <summary>Placed faces whose corners met at one point of their chart: they take the one point under their centre.</summary>
            public int atPoint;
            /// <summary>Placed faces made smaller about the point under their centre until they lay on one chart.</summary>
            public int shrunk;
            /// <summary>Faces with no LOD0 face facing their way.</summary>
            public int withoutSurface;
            /// <summary>Placed faces that read a LOD0 surface facing away, none facing their way (Reverse UV only).</summary>
            public int facingAway;
            /// <summary>The farthest LOD0 surface a placed face took its UV2 from, in model units.</summary>
            public float farthest;

            /// <summary>Adds what placing one face came to, a face of <paramref name="triangles"/> triangles.</summary>
            internal void Take(Report face, int triangles)
            {
                placed += face.placed * triangles; atPoint += face.atPoint * triangles; shrunk += face.shrunk * triangles;
                facingAway += face.facingAway * triangles; farthest = Mathf.Max(farthest, face.farthest);
            }

            public override string ToString()
            {
                string text;
                if (across == 0 && otherSide == 0 && squashed == 0 && farAway == 0 && faces == 0)
                    text = "no face took the UV2 of the LOD0 surface under it";
                else if (across == 0 && otherSide == 0 && squashed == 0 && farAway == 0)
                    text = $"{placed} of {faces} face(s) of {shells} shell(s) collapsed to a point or a line take the UV2 of the LOD0 surface under them";
                else
                {
                    var kinds = new List<string>();
                    if (faces > 0) kinds.Add($"{faces} face(s) of {shells} shell(s) collapsed to a point or a line");
                    if (across > 0) kinds.Add($"{across} stretched from one LOD0 chart to another");
                    if (otherSide > 0) kinds.Add($"{otherSide} on a LOD0 face that faces the other way");
                    if (squashed > 0) kinds.Add($"{squashed} squashed to no area in a shell that kept its size");
                    if (farAway > 0) kinds.Add($"{farAway} on LOD0 surface farther away than their own size");
                    text = $"{placed} of {faces + across + otherSide + squashed + farAway} face(s) ({string.Join(", ", kinds)}) take the UV2 of the LOD0 surface under them";
                }
                if (placed > 0)
                    text += $" (farthest {farthest:G3}" + (shrunk > 0 ? $"; {shrunk} made smaller to lie on one LOD0 chart" : "")
                        + (atPoint > 0 ? $"; {atPoint} at the one point under their centre)" : ")");
                if (farAwayKept > 0) text += $", {farAwayKept} more on LOD0 surface far away left as they were (the surface under them gives one point)";
                if (withoutSurface > 0) text += $", {withoutSurface} without a LOD0 face facing their way";
                return text;
            }
        }

        /// <summary>
        /// The target with the faces of its collapsed shells placed on the LOD0 surface,
        /// and each new vertex's source shell (the source's UV0 shell, as the transfer
        /// records it); default when no face was placed, or when the target has a submesh of
        /// lines or points, which the placed copy would lose.
        /// </summary>
        internal static (Mesh mesh, int[] sources) Apply(Mesh source, Mesh target, Vector2[] uv2, int[] vertexSources, Report report)
            => SubmeshTopology.OnlyFaces(target)
                ? Find(new Lod0(source), target.vertices, target.triangles, SubmeshTopology.OtherHalves(target), uv2, vertexSources, report)
                    ?.ToMesh(target) ?? default
                : default;

        /// <summary>
        /// A LOD0 mesh as the targets search it. The mesh is read here, on the main thread; the surface is made of its arrays
        /// where it is first asked for, and parts of it as they are needed, on any thread but one at a time.
        /// </summary>
        internal sealed class Lod0
        {
            readonly Vector3[] positions;
            readonly int[] triangles;
            readonly Vector2[] uv2, uv0;
            Surface surface;

            internal Lod0(Mesh mesh) { positions = mesh.vertices; triangles = mesh.triangles; uv2 = mesh.uv2; uv0 = mesh.uv; }

            internal int Faces => triangles.Length / 3;

            /// <summary>Null for a mesh without a UV2.</summary>
            internal Surface Searched()
                => uv2.Length != positions.Length ? null : surface ??= new Surface(positions, triangles, uv2, uv0);
        }

        /// <summary>The corners of a target with some of its faces placed on the LOD0 surface.</summary>
        internal sealed class Placement
        {
            readonly Vector2[] cornerUv;
            readonly int[] cornerSources;

            /// <summary>What <see cref="CollapsedFaceCount(int[], Vector3[], Vector2[])"/> says of the target before.</summary>
            internal readonly int collapsedBefore;

            internal Placement(Vector2[] cornerUv, int[] cornerSources, int collapsedBefore)
            { this.cornerUv = cornerUv; this.cornerSources = cornerSources; this.collapsedBefore = collapsedBefore; }

            /// <summary>The target as a mesh with these corners, and each of its vertices' source shell. On the main thread.</summary>
            internal (Mesh mesh, int[] sources) ToMesh(Mesh target)
            {
                var sources = new List<int>();
                var unit = new[] {Vector3.right, Vector3.up, Vector3.forward};
                var identity = Enumerable.Range(0, cornerUv.Length).Select(i => unit[i % 3]).ToArray();
                var mesh = ReverseUvRefinedMesh.Copy(target, Enumerable.Range(0, cornerUv.Length / 3).ToArray(), identity, cornerUv,
                    (vertex, corner) => sources.Add(cornerSources[corner]));
                return (mesh, sources.ToArray());
            }
        }

        /// <summary>
        /// The faces that need the LOD0 surface under them, and the UV2 it gives them; null when no face was placed. Over the
        /// arrays of both meshes: it touches no Unity object, so it may run on a worker. <paramref name="halves"/> are the
        /// target's quads (<see cref="SubmeshTopology.OtherHalves"/>), null when it has none.
        /// </summary>
        internal static Placement Find(Lod0 source, Vector3[] positions, int[] triangles, int[] halves, Vector2[] uv2, int[] vertexSources,
            Report report)
        {
            if (uv2 == null || uv2.Length != positions.Length || vertexSources == null || vertexSources.Length != positions.Length) return null;
            var faces = CollapsedShellFaces(triangles, positions, uv2, report);

            var surface = source.Searched();
            if (surface == null) return null;
            if (surface.faces.Length == 0) { report.withoutSurface = faces.Count; return null; }
            var across = FacesAcrossCharts(triangles, positions, uv2, surface).Except(faces).ToList();
            report.across = across.Count;
            if (across.Count > 0) { faces.AddRange(across); faces.Sort(); }
            var otherSide = FacesOnTheOtherSide(triangles, positions, uv2, surface).Except(faces).ToList();
            report.otherSide = otherSide.Count;
            if (otherSide.Count > 0) { faces.AddRange(otherSide); faces.Sort(); }
            var squashed = SquashedFaces(triangles, positions, uv2, surface.Density).Except(faces).ToList();
            report.squashed = squashed.Count;
            if (squashed.Count > 0) { faces.AddRange(squashed); faces.Sort(); }
            var farAway = new HashSet<int>(FacesFarFromTheirSurface(triangles, positions, uv2, surface).Except(faces));
            if (farAway.Count > 0) { faces.AddRange(farAway); faces.Sort(); }
            if (faces.Count == 0) return null;

            var cornerUv = triangles.Select(v => uv2[v]).ToArray();
            var cornerSources = triangles.Select(v => vertexSources[v]).ToArray();
            var found = new HashSet<int>(faces);
            var placedWhole = new HashSet<int>();
            foreach (int f in faces)
            {
                if (placedWhole.Contains(f)) continue;
                if (halves != null && halves[f] >= 0 && PlaceQuad(System.Math.Min(f, halves[f]))) { placedWhole.Add(halves[f]); continue; }
                var corners = new[] {positions[triangles[f * 3]], positions[triangles[f * 3 + 1]], positions[triangles[f * 3 + 2]]};
                bool far = farAway.Contains(f);
                var own = new Report();
                if (!surface.Place(corners, own, out var placedUv, out int shell))
                {
                    // A face found only for lying far away had a layout: it is not counted as lost.
                    if (!far) ++report.withoutSurface;
                    continue;
                }
                if (far && own.atPoint > 0)
                {
                    // It has an area where it lies; one point of the right surface is not better.
                    ++report.farAwayKept;
                    continue;
                }
                report.Take(own, 1);
                if (far) ++report.farAway;
                for (int k = 0; k < 3; ++k) { cornerUv[f * 3 + k] = placedUv[k]; cornerSources[f * 3 + k] = shell; }
            }
            if (report.placed == 0) return null;
            return new Placement(cornerUv, cornerSources, CollapsedFaceCount(triangles, positions, uv2));

            // A quad with a face to place is placed whole, as one face on one chart: its halves placed one by one part
            // along its diagonal. A half alone goes by itself where the quad finds no area, or only part of its own, and
            // the other half has a layout of its own to lose (one next to nothing of the quad has none).
            bool PlaceQuad(int first)
            {
                int start = first * 3;
                var slots = new[] {start, start + 1, start + 2, start + 5}; // the halves are a b c and a c d
                int count = (found.Contains(first) ? 1 : 0) + (found.Contains(first + 1) ? 1 : 0);
                int far = (farAway.Contains(first) ? 1 : 0) + (farAway.Contains(first + 1) ? 1 : 0);
                var corners = System.Array.ConvertAll(slots, slot => positions[triangles[slot]]);
                var (one, other) = MeshGeometry.HalvesWithSay(corners[0], corners[1], corners[2], corners[3]);
                bool loses = one && !found.Contains(first) || other && !found.Contains(first + 1);
                var whole = new Report();
                if (!surface.PlaceQuad(corners, whole, out var placedUv, out int shell)) return false;
                if (loses && whole.shrunk > 0 || whole.atPoint > 0 && (loses || far > 0)) return false;
                for (int k = 0; k < 4; ++k) cornerUv[slots[k]] = placedUv[k];
                cornerUv[start + 3] = placedUv[0]; cornerUv[start + 4] = placedUv[2];
                for (int c = start; c < start + 6; ++c) cornerSources[c] = shell;
                report.Take(whole, count);
                report.farAway += far;
                return true;
            }
        }

        /// <summary>The squared UV2 distance within which a point counts as on a chart: far below a texel.</summary>
        const float OnChart = 1e-12f;

        /// <summary>The cosine within which a LOD0 face counts as oriented like the target face.</summary>
        const float Facing = .5f;

        /// <summary>
        /// The faces with 3D area of the target shells (connected by shared vertices,
        /// as the transfer extracts them) whose UV2 is less than
        /// <see cref="GroupedShellTransfer.CollapsedUvExtent"/> wide or high, or whose faces
        /// with 3D area cover less UV2 than that extent squared: a line at any angle.
        /// </summary>
        internal static List<int> CollapsedShellFaces(int[] triangles, Vector3[] positions, Vector2[] uv2, Report report)
        {
            var faces = new List<int>();
            foreach (var shell in UvShellExtractor.Extract(uv2, triangles))
            {
                var withArea = shell.faceIndices.Where(f => MeshGeometry.HasArea(positions[triangles[f * 3]],
                    positions[triangles[f * 3 + 1]], positions[triangles[f * 3 + 2]])).ToList();
                if (withArea.Count == 0) continue;
                var size = shell.boundsMax - shell.boundsMin;
                const double extent = GroupedShellTransfer.CollapsedUvExtent;
                bool thin = size.x < extent || size.y < extent;
                if (!thin && withArea.Sum(f => System.Math.Abs(ForwardUvReference.Area(uv2[triangles[f * 3]],
                    uv2[triangles[f * 3 + 1]], uv2[triangles[f * 3 + 2]]))) * .5 >= extent * extent) continue;
                ++report.shells;
                report.faces += withArea.Count;
                faces.AddRange(withArea);
            }
            faces.Sort();
            return faces;
        }

        /// <summary>How many times the LOD0 texel density an edge is stretched before it is looked at.</summary>
        const float Stretched = 2f;

        /// <summary>The points along a stretched edge looked up on the LOD0 charts.</summary>
        const int EdgeSamples = 64;

        /// <summary>
        /// The faces with 3D area that have an edge from one LOD0 chart to another: both its
        /// ends on the LOD0 charts, a part of it between them on none, and its UV2 length over
        /// <see cref="Stretched"/> times what its 3D length takes at the LOD0 texel density. A
        /// target shell matched to several LOD0 charts (LOD0 cut where the LOD is not) has such
        /// faces between them, drawn across whatever is packed there. An edge that only leaves
        /// its chart a little (a simplified outline) is not stretched and stays.
        /// </summary>
        internal static List<int> FacesAcrossCharts(int[] triangles, Vector3[] positions, Vector2[] uv2, Surface surface)
        {
            var faces = new List<int>();
            float density = surface.Density;
            if (!(density > 0)) return faces;
            for (int f = 0; f < triangles.Length / 3; ++f)
            {
                int t = f * 3;
                if (!MeshGeometry.HasArea(positions[triangles[t]], positions[triangles[t + 1]], positions[triangles[t + 2]])) continue;
                for (int k = 0; k < 3; ++k)
                {
                    int a = triangles[t + k], b = triangles[t + (k + 1) % 3];
                    if (!((uv2[a] - uv2[b]).magnitude > Stretched * density * (positions[a] - positions[b]).magnitude)) continue;
                    if (!surface.On(uv2[a]) || !surface.On(uv2[b]) || !LeavesCharts(uv2[a], uv2[b], surface)) continue;
                    faces.Add(f);
                    break;
                }
            }
            return faces;
        }

        /// <summary>
        /// The faces with 3D area whose UV2 centre lies on a LOD0 face that faces the other way
        /// (over 90° from the face's own orientation). A LOD that lays two sides of a part on
        /// the same UV0, where LOD0 has them side by side (the underside of a board mirrored
        /// onto its top), is transferred by UV0 onto one of them: the other side then reads
        /// light that never falls on it, and the two overlap.
        /// </summary>
        internal static List<int> FacesOnTheOtherSide(int[] triangles, Vector3[] positions, Vector2[] uv2, Surface surface)
        {
            var faces = new List<int>();
            for (int f = 0; f < triangles.Length / 3; ++f)
            {
                int a = triangles[f * 3], b = triangles[f * 3 + 1], c = triangles[f * 3 + 2];
                if (!MeshGeometry.HasArea(positions[a], positions[b], positions[c])) continue;
                var normal = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                if (surface.FacesAway((uv2[a] + uv2[b] + uv2[c]) / 3f, normal)) faces.Add(f);
            }
            return faces;
        }

        /// <summary>
        /// The faces with 3D area whose UV2 centre lies on LOD0 surface farther from the face's
        /// own centre than half its shortest edge (and a twentieth of its longest): it reads
        /// the light of another place. Two LOD shells matched to one LOD0 shell (two boards of a
        /// shelf with the same UV0) lie on one of them; a face a little off its surface, as a
        /// simplified LOD is, stays.
        /// </summary>
        internal static List<int> FacesFarFromTheirSurface(int[] triangles, Vector3[] positions, Vector2[] uv2, Surface surface)
        {
            var faces = new List<int>();
            for (int f = 0; f < triangles.Length / 3; ++f)
            {
                Vector3 a = positions[triangles[f * 3]], b = positions[triangles[f * 3 + 1]], c = positions[triangles[f * 3 + 2]];
                if (!MeshGeometry.HasArea(a, b, c)) continue;
                float ab = (b - a).magnitude, bc = (c - b).magnitude, ca = (a - c).magnitude;
                float reach = Mathf.Max(Mathf.Min(ab, Mathf.Min(bc, ca)) * .5f, Mathf.Max(ab, Mathf.Max(bc, ca)) * .05f);
                var uv = (uv2[triangles[f * 3]] + uv2[triangles[f * 3 + 1]] + uv2[triangles[f * 3 + 2]]) / 3f;
                if (surface.PointAt(uv, out var point) && (point - (a + b + c) / 3f).magnitude > reach) faces.Add(f);
            }
            return faces;
        }

        /// <summary>The share of the UV2 area a face takes at the LOD0 texel density under which it counts as squashed.</summary>
        const double Squashed = 1e-4;

        /// <summary>
        /// The faces with 3D area whose UV2 area is under <see cref="Squashed"/> of what their
        /// 3D area takes at the LOD0 texel density (a hundredth of their size each way, or a
        /// line): a face pressed onto an edge of its shell while the shell kept its size. It
        /// reads a row of texels, as a face of a collapsed shell does.
        /// </summary>
        internal static List<int> SquashedFaces(int[] triangles, Vector3[] positions, Vector2[] uv2, float density)
        {
            var faces = new List<int>();
            if (!(density > 0)) return faces;
            for (int f = 0; f < triangles.Length / 3; ++f)
            {
                int a = triangles[f * 3], b = triangles[f * 3 + 1], c = triangles[f * 3 + 2];
                if (!MeshGeometry.HasArea(positions[a], positions[b], positions[c])) continue;
                double area = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]).magnitude;
                double uvArea = System.Math.Abs(((double)uv2[b].x - uv2[a].x) * ((double)uv2[c].y - uv2[a].y)
                    - ((double)uv2[b].y - uv2[a].y) * ((double)uv2[c].x - uv2[a].x));
                if (uvArea < Squashed * area * density * density) faces.Add(f);
            }
            return faces;
        }

        static bool LeavesCharts(Vector2 from, Vector2 to, Surface surface)
        {
            for (int i = 1; i < EdgeSamples; ++i)
                if (!surface.On(Vector2.Lerp(from, to, i / (float)EdgeSamples))) return true;
            return false;
        }

        /// <summary>
        /// How many faces with 3D area of <paramref name="mesh"/> read one texel or one row in
        /// <paramref name="uv2"/>: those <see cref="CollapsedShellFaces"/> finds, and any other
        /// with no UV2 area (a face placed at one point can share a vertex with a healthy one).
        /// The count the log gives before and after the fallback: a shell thinner than the
        /// extent still has UV2 area, so a measure of faces without it alone misses them.
        /// </summary>
        internal static int CollapsedFaceCount(Mesh mesh, Vector2[] uv2) => CollapsedFaceCount(mesh.triangles, mesh.vertices, uv2);

        /// <summary>The same count over the mesh's arrays, on any thread.</summary>
        internal static int CollapsedFaceCount(int[] triangles, Vector3[] positions, Vector2[] uv2)
        {
            if (uv2 == null || uv2.Length != positions.Length) return 0;
            var faces = new HashSet<int>(CollapsedShellFaces(triangles, positions, uv2, new Report()));
            for (int f = 0; f < triangles.Length / 3; ++f)
            {
                int a = triangles[f * 3], b = triangles[f * 3 + 1], c = triangles[f * 3 + 2];
                if (ForwardUvReference.Area(uv2[a], uv2[b], uv2[c]) == 0 && MeshGeometry.HasArea(positions[a], positions[b], positions[c]))
                    faces.Add(f);
            }
            return faces.Count;
        }

        /// <summary>The LOD0 faces with 3D and UV2 area, searchable whole and per chart.</summary>
        internal sealed class Surface
        {
            internal readonly int[] faces;
            internal readonly Vector3[] normals;
            internal readonly TriangleBvh all;
            internal readonly int[] shellOf;
            readonly Vector3[] positions;
            readonly int[] triangles;
            readonly Vector2[] uv2;
            readonly Vector2[] uvA, uvB, uvC;
            readonly Dictionary<int, Chart> charts = new Dictionary<int, Chart>();
            TriangleBvh2D footprint;

            /// <summary>UV2 length per model unit over the faces: the square root of their UV2 area over their 3D area.</summary>
            internal float Density { get; }

            /// <summary>The squared UV2 distance within which a point counts as on the charts: under a tenth of a texel of an 8K atlas.</summary>
            const float OnCharts = 1e-10f;

            /// <summary>Whether a UV2 point lies on a face of any chart.</summary>
            internal bool On(Vector2 uv)
            {
                footprint ??= new TriangleBvh2D(uvA, uvB, uvC, faces);
                var hit = footprint.FindNearest(uv);
                return hit.faceIndex >= 0 && hit.distSq <= OnCharts;
            }

            /// <summary>Whether a UV2 point lies on a LOD0 face whose normal is over 90° from <paramref name="normal"/>.</summary>
            internal bool FacesAway(Vector2 uv, Vector3 normal)
            {
                footprint ??= new TriangleBvh2D(uvA, uvB, uvC, faces);
                var hit = footprint.FindNearest(uv);
                return hit.faceIndex >= 0 && hit.distSq <= OnCharts && Vector3.Dot(FaceNormal(hit.faceIndex), normal) < 0;
            }

            /// <summary>The 3D point of the LOD0 face a UV2 point lies on; false off the charts.</summary>
            internal bool PointAt(Vector2 uv, out Vector3 point)
            {
                point = default;
                footprint ??= new TriangleBvh2D(uvA, uvB, uvC, faces);
                var hit = footprint.FindNearest(uv);
                if (hit.faceIndex < 0 || hit.distSq > OnCharts) return false;
                int t = hit.faceIndex * 3;
                point = positions[triangles[t]] * hit.u + positions[triangles[t + 1]] * hit.v + positions[triangles[t + 2]] * hit.w;
                return true;
            }

            readonly Dictionary<int, List<int>> chartFaces = new Dictionary<int, List<int>>();

            internal sealed class Chart
            {
                internal int[] faces;
                internal Vector3[] normals;
                internal TriangleBvh bvh;
                internal TriangleBvh2D footprint;
                /// <summary>Endpoint pairs of the UV2 edges bounding the chart's faces.</summary>
                internal Vector2[] border;
            }

            internal Surface(Vector3[] positions, int[] triangles, Vector2[] uv2, Vector2[] uv0)
            {
                this.positions = positions; this.triangles = triangles; this.uv2 = uv2;
                // The transfer records a vertex's source as the source's UV0 shell; the
                // same vertex-connected shell is one chart of the source's UV2.
                shellOf = new int[triangles.Length / 3];
                uvA = new Vector2[shellOf.Length]; uvB = new Vector2[shellOf.Length]; uvC = new Vector2[shellOf.Length];
                for (int f = 0; f < shellOf.Length; ++f)
                { uvA[f] = uv2[triangles[f * 3]]; uvB[f] = uv2[triangles[f * 3 + 1]]; uvC[f] = uv2[triangles[f * 3 + 2]]; }
                foreach (var shell in UvShellExtractor.Extract(uv0.Length == positions.Length ? uv0 : uv2, triangles))
                    foreach (int f in shell.faceIndices) shellOf[f] = shell.shellId;
                var valid = new List<int>();
                double area = 0, uvArea = 0;
                for (int f = 0; f < shellOf.Length; ++f)
                {
                    int t = f * 3;
                    if (!MeshGeometry.HasArea(positions[triangles[t]], positions[triangles[t + 1]], positions[triangles[t + 2]])
                        || ForwardUvReference.Area(uv2[triangles[t]], uv2[triangles[t + 1]], uv2[triangles[t + 2]]) == 0) continue;
                    valid.Add(f);
                    area += Vector3.Cross(positions[triangles[t + 1]] - positions[triangles[t]], positions[triangles[t + 2]] - positions[triangles[t]]).magnitude;
                    uvArea += System.Math.Abs(Cross(uvB[f] - uvA[f], uvC[f] - uvA[f]));
                    if (!chartFaces.TryGetValue(shellOf[f], out var list))
                    {
                        list = new List<int>();
                        chartFaces.Add(shellOf[f], list);
                    }
                    list.Add(f);
                }
                faces = valid.ToArray();
                Density = area > 0 ? (float)System.Math.Sqrt(uvArea / area) : 0f;
                normals = faces.Select(FaceNormal).ToArray();
                all = new TriangleBvh(positions, Corners(faces));
            }

            static double Cross(Vector2 a, Vector2 b) => (double)a.x * b.y - (double)a.y * b.x;

            Chart ChartFor(int shell)
            {
                if (charts.TryGetValue(shell, out var chart)) return chart;
                var list = chartFaces[shell].ToArray();
                chart = new Chart { faces = list, normals = list.Select(FaceNormal).ToArray(), bvh = new TriangleBvh(positions, Corners(list)),
                    footprint = new TriangleBvh2D(uvA, uvB, uvC, list), border = Border(list) };
                charts.Add(shell, chart);
                return chart;
            }

            /// <summary>
            /// The UV2 edges of a chart's faces not lying between exactly two of them, one on
            /// either side: its outline and its holes. A fold or a vertex split inside the
            /// chart adds a border edge, which only refuses more.
            /// </summary>
            Vector2[] Border(int[] list)
            {
                var sides = new Dictionary<(Vector2, Vector2), (int count, int side)>();
                foreach (int f in list)
                {
                    int t = f * 3;
                    int sign = System.Math.Sign(ForwardUvReference.Area(uv2[triangles[t]], uv2[triangles[t + 1]], uv2[triangles[t + 2]]));
                    for (int k = 0; k < 3; ++k)
                    {
                        Vector2 p = uv2[triangles[t + k]], q = uv2[triangles[t + (k + 1) % 3]];
                        // A face wound counter-clockwise in UV2 lies left of its edge p→q.
                        int byX = p.x.CompareTo(q.x);
                        bool forward = byX < 0 || (byX == 0 && p.y < q.y);
                        var key = forward ? (p, q) : (q, p);
                        sides.TryGetValue(key, out var edge);
                        sides[key] = (edge.count + 1, edge.side + (forward ? sign : -sign));
                    }
                }
                return sides.Where(e => e.Value.count != 2 || e.Value.side != 0)
                    .SelectMany(e => new[] {e.Key.Item1, e.Key.Item2}).ToArray();
            }

            Vector2 Uv(int face, Vector3 barycentric)
                => uv2[triangles[face * 3]] * barycentric.x + uv2[triangles[face * 3 + 1]] * barycentric.y
                    + uv2[triangles[face * 3 + 2]] * barycentric.z;

            /// <summary>
            /// The UV2 of a target face from the LOD0 surface under it: the face nearest its centroid
            /// (within 60° of its orientation first, so a nearer perpendicular side does not lend it
            /// its light, then any facing its way) picks one chart, and each corner takes the UV2 of
            /// that chart's nearest point, so every corner reads light of that chart's surface. A face
            /// reaching far past its chart can press all its corners onto one point of the chart's
            /// border, and on a concave chart a face with every corner on it can still span a gap
            /// where another chart is packed, or a hole; such a face is made smaller about the
            /// point under its centre until it lies on the chart (<see cref="Shrunk"/>), or takes
            /// that one point, still on its own surface, never a place in another chart. With
            /// <paramref name="anyFacing"/>, a face with no LOD0 face facing its way reads the
            /// nearest one facing away (a sheet whose LODs are wound opposite ways).
            /// </summary>
            internal bool Place(Vector3[] corners, Report report, out Vector2[] uv, out int shell, bool anyFacing = false)
            {
                uv = null; shell = -1;
                // The triangles that lie on the chart: of a quad, its halves with a say. Where that is one of them, the
                // quad goes where that triangle would.
                var halves = corners.Length == 4 ? HalvesOf(corners) : Whole;
                var face = halves.Length == 1 ? System.Array.ConvertAll(halves[0], k => corners[k]) : corners;
                var normal = face.Length == 4 ? Normal(face[0], face[1], face[2], face[3]) : Normal(face[0], face[1], face[2]);
                var center = face.Length == 4 ? (face[0] + face[1] + face[2] + face[3]) / 4f : (face[0] + face[1] + face[2]) / 3f;
                float facing = Facing;
                var hit = all.FindNearestNormalFiltered(center, normal, normals, facing);
                if (hit.triangleIndex < 0)
                {
                    facing = 0f;
                    hit = all.FindNearestNormalFiltered(center, normal, normals, facing);
                }
                bool away = hit.triangleIndex < 0 && anyFacing;
                if (away)
                {
                    facing = float.NegativeInfinity;
                    hit = all.FindNearestNormalFiltered(center, normal, normals, facing);
                }
                if (hit.triangleIndex < 0) { ++report.withoutSurface; return false; }
                int under = faces[hit.triangleIndex];
                var chart = ChartFor(shellOf[under]);
                var projected = new Vector2[corners.Length];
                for (int k = 0; k < projected.Length; ++k)
                {
                    var nearest = chart.bvh.FindNearestNormalFiltered(corners[k], normal, chart.normals, facing);
                    if (nearest.triangleIndex < 0) nearest = chart.bvh.FindNearest(corners[k]);
                    projected[k] = Uv(chart.faces[nearest.triangleIndex], nearest.barycentric);
                }
                bool hasArea = projected.All(Finite) && HaveArea(projected, halves);
                if (!hasArea || !Cover(chart, projected, halves))
                {
                    var point = Uv(under, hit.barycentric);
                    if (!Finite(point)) { ++report.withoutSurface; return false; }
                    var smaller = hasArea ? Shrunk(chart, projected, halves, point) : null;
                    if (smaller != null) { projected = smaller; ++report.shrunk; }
                    else
                    {
                        projected = projected.Select(_ => point).ToArray();
                        ++report.atPoint;
                    }
                }
                uv = projected; shell = shellOf[under];
                report.farthest = Mathf.Max(report.farthest, Mathf.Sqrt(hit.distSq));
                ++report.placed;
                if (away) ++report.facingAway;
                return true;
            }

            /// <summary>
            /// <see cref="Place"/> for the four corners of a quad as one face, on one chart: no seam parts its halves.
            /// False also when it would give one half a point or a sliver, or make both smaller to fit the chart, while
            /// that half alone finds an area many times as large: that light is worth the seam.
            /// </summary>
            internal bool PlaceQuad(Vector3[] corners, Report report, out Vector2[] uv, out int shell, bool anyFacing = false)
            {
                if (!Place(corners, report, out uv, out shell, anyFacing)) return false;
                var halves = HalvesOf(corners);
                if (halves.Length < 2 || report.shrunk == 0 && Even(corners, uv)) return true;
                // A face is made smaller in steps of a quarter of its area: any step a half does without counts.
                double limit = report.shrunk > 0 ? 2 : Uneven;
                foreach (var half in halves)
                {
                    var alone = new Report();
                    if (Place(System.Array.ConvertAll(half, k => corners[k]), alone, out var own, out _, anyFacing) && alone.atPoint == 0
                        && UvArea(own, Whole[0]) > limit * UvArea(uv, half)) return false;
                }
                return true;
            }

            /// <summary>How many times less UV2 per area one half of a quad may get than the other, or than it finds alone.</summary>
            const double Uneven = 4;

            // The halves of a quad that count (MeshGeometry.HalvesWithSay).
            static int[][] HalvesOf(Vector3[] corners)
            {
                var (first, second) = MeshGeometry.HalvesWithSay(corners[0], corners[1], corners[2], corners[3]);
                return first && second ? Halves : first ? new[] {Halves[0]} : second ? new[] {Halves[1]} : new int[0][];
            }

            // Whether both halves of a placed quad got about the same UV2 for their area.
            static bool Even(Vector3[] corners, Vector2[] uv)
            {
                double least = double.MaxValue, most = 0;
                foreach (var half in Halves)
                {
                    Vector3 a = corners[half[0]], b = corners[half[1]], c = corners[half[2]];
                    double density = UvArea(uv, half) / Vector3.Cross(b - a, c - a).magnitude;
                    least = System.Math.Min(least, density); most = System.Math.Max(most, density);
                }
                return least > 0 && most <= Uneven * least;
            }

            static double UvArea(Vector2[] uv, int[] face) => System.Math.Abs(ForwardUvReference.Area(uv[face[0]], uv[face[1]], uv[face[2]]));

            static readonly int[][] Whole = {new[] {0, 1, 2}}, Halves = {new[] {0, 1, 2}, new[] {0, 2, 3}};

            static bool HaveArea(Vector2[] uv, int[][] halves)
                => halves.Length > 0 && halves.All(h => ForwardUvReference.Area(uv[h[0]], uv[h[1]], uv[h[2]]) != 0);

            static bool Cover(Chart chart, Vector2[] uv, int[][] halves)
                => halves.All(h => Covers(chart, new[] {uv[h[0]], uv[h[1]], uv[h[2]]}));

            /// <summary>
            /// A face that does not lie on its chart whole, made smaller about the point under its
            /// centre: half, a quarter, down to a 32nd, the first that lies on the chart. It keeps
            /// an area and a shape on its own surface, inside the place the whole face would take,
            /// so it meets no other face's. Null when none fits (the point is on the chart's border).
            /// </summary>
            static Vector2[] Shrunk(Chart chart, Vector2[] projected, int[][] halves, Vector2 point)
            {
                for (float scale = .5f; scale >= 1f / 32f; scale *= .5f)
                {
                    var smaller = System.Array.ConvertAll(projected, p => point + (p - point) * scale);
                    if (HaveArea(smaller, halves) && Cover(chart, smaller, halves)) return smaller;
                }
                return null;
            }

            /// <summary>
            /// The share of a corner's reach from the face's centre by which <see cref="Covers"/>
            /// pulls it in: a corner pressed onto the chart's border sits on it, and a border
            /// reaching no further into the face leaves far less than a texel of it off the chart.
            /// </summary>
            const double Margin = 1e-4;

            /// <summary>
            /// Whether a UV2 triangle lies on its chart: its centre is on the chart's faces and
            /// no border edge of the chart meets it with its corners pulled in by
            /// <see cref="Margin"/>, so no gap of a concave chart and no hole, however narrow,
            /// lies under it. The corners lie on the chart by construction.
            /// </summary>
            static bool Covers(Chart chart, Vector2[] uv)
            {
                var hit = chart.footprint.FindNearest((uv[0] + uv[1] + uv[2]) / 3f);
                if (hit.faceIndex < 0 || hit.distSq > OnChart) return false;
                double cx = ((double)uv[0].x + uv[1].x + uv[2].x) / 3, cy = ((double)uv[0].y + uv[1].y + uv[2].y) / 3;
                var x = new double[3]; var y = new double[3];
                for (int k = 0; k < 3; ++k)
                {
                    x[k] = cx + (uv[k].x - cx) * (1 - Margin);
                    y[k] = cy + (uv[k].y - cy) * (1 - Margin);
                }
                int sign = System.Math.Sign((x[1] - x[0]) * (y[2] - y[0]) - (y[1] - y[0]) * (x[2] - x[0]));
                double minX = x.Min(), maxX = x.Max(), minY = y.Min(), maxY = y.Max();
                var border = chart.border;
                for (int s = 0; s < border.Length; s += 2)
                {
                    Vector2 p = border[s], q = border[s + 1];
                    if (System.Math.Max(p.x, q.x) < minX || System.Math.Min(p.x, q.x) > maxX
                        || System.Math.Max(p.y, q.y) < minY || System.Math.Min(p.y, q.y) > maxY) continue;
                    if (Meets(x, y, sign, p, q)) return false;
                }
                return true;
            }

            /// <summary>
            /// Whether segment pq meets the closed triangle (x, y) wound by sign: clipped to the
            /// inner side of each of its edges, pq keeps a part.
            /// </summary>
            static bool Meets(double[] x, double[] y, int sign, Vector2 p, Vector2 q)
            {
                double from = 0, to = 1, dx = (double)q.x - p.x, dy = (double)q.y - p.y;
                for (int k = 0; k < 3; ++k)
                {
                    int n = (k + 1) % 3;
                    double ex = x[n] - x[k], ey = y[n] - y[k];
                    double inside = sign * (ex * (p.y - y[k]) - ey * (p.x - x[k]));
                    double rate = sign * (ex * dy - ey * dx);
                    if (rate == 0)
                    {
                        if (inside < 0) return false;
                        continue;
                    }
                    double t = -inside / rate;
                    if (rate > 0) from = System.Math.Max(from, t);
                    else to = System.Math.Min(to, t);
                    if (from > to) return false;
                }
                return true;
            }


            /// <summary>The unit normal of a face; zero when its float cross product underflows.</summary>
            static Vector3 Normal(Vector3 a, Vector3 b, Vector3 c) => Direction(Vector3.Cross(b - a, c - a));

            // Of a quad a b c d: between its halves', by their areas.
            static Vector3 Normal(Vector3 a, Vector3 b, Vector3 c, Vector3 d) => Direction(Vector3.Cross(c - a, d - b));

            static Vector3 Direction(Vector3 cross)
            {
                float length = cross.magnitude;
                return length > 0 ? cross / length : Vector3.zero;
            }

            Vector3 FaceNormal(int face)
                => Normal(positions[triangles[face * 3]], positions[triangles[face * 3 + 1]],
                    positions[triangles[face * 3 + 2]]);

            int[] Corners(int[] list)
            {
                var corners = new int[list.Length * 3];
                for (int i = 0; i < list.Length; ++i)
                    for (int k = 0; k < 3; ++k) corners[i * 3 + k] = triangles[list[i] * 3 + k];
                return corners;
            }
        }
    }
}
