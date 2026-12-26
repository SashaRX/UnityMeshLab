// MeshValidation.cs — the checks of one mesh against ModelRequirements: finite values,
// degenerate faces, the vertex limit, unused vertices, non-manifold edges, flipped
// normals, tiny faces and short edges (below a threshold), the required channels and a
// lightmap UV inside [0,1]; and the concavity test FbxPolygonChecks runs on the FBX's polygons. The counting helpers read plain arrays; Check
// reads a readable mesh (the caller supplies a readable copy and destroys it), or takes what was read of it
// (MeshReading), which a worker can check (ModelChecksAhead).

using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab
{
    internal static class MeshValidation
    {
        /// <summary>A face is flat when its height is at most this share of its longest edge.</summary>
        internal const double FlatRatio = 1e-6;

        /// <summary>How far outside [0,1] a lightmap UV may lie: rounding (the atlas audit's bound).</summary>
        internal const float LightmapTolerance = 1e-4f;

        /// <summary>
        /// Faces with no area: a repeated or missing vertex, or a height at most
        /// <see cref="FlatRatio"/> of the longest edge; <c>zeroEdge</c> counts those among them
        /// with an edge that short (two corners at one point).
        /// </summary>
        internal static (int faces, int zeroEdge) DegenerateFaces(Vector3[] positions, int[] triangles)
        {
            int faces = 0, zeroEdge = 0;
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                if (!Degenerate(positions, triangles, t)) continue;
                ++faces;
                if (HasZeroEdge(positions, triangles, t)) ++zeroEdge;
            }
            return (faces, zeroEdge);
        }

        /// <summary>Edges, by vertex position, that more than two faces share. Faces with a repeated position are left out.</summary>
        internal static int NonManifoldEdges(Vector3[] positions, int[] triangles)
            => NonManifoldEdgeList(positions, triangles).Count;

        /// <summary>The edges <see cref="NonManifoldEdges"/> counts, each as the two vertices of one of its faces.</summary>
        internal static List<(int a, int b)> NonManifoldEdgeList(Vector3[] positions, int[] triangles)
        {
            var slots = MeshGeometry.WeldPositions(positions, out _);
            // An edge's face count and its first face's two vertices in one entry, room for every edge at once.
            var edges = new Dictionary<long, (int count, int a, int b)>(triangles.Length / 2 + 1, PackedKeyComparer.Instance);
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int i0 = triangles[t], i1 = triangles[t + 1], i2 = triangles[t + 2];
                if (!InRange(i0, positions) || !InRange(i1, positions) || !InRange(i2, positions)) continue;
                int a = slots[i0], b = slots[i1], c = slots[i2];
                if (a == b || b == c || a == c) continue;
                Count(edges, a, b, i0, i1); Count(edges, b, c, i1, i2); Count(edges, c, a, i2, i0);
            }
            var result = new List<(int a, int b)>();
            foreach (var e in edges.Values)
                if (e.count > 2) result.Add((e.a, e.b));
            return result;
        }

        /// <summary>Faces with area whose three vertex normals all point against the winding's normal.</summary>
        internal static int FlippedFaces(Vector3[] positions, Vector3[] normals, int[] triangles)
            => FlippedFaceMask(positions, normals, triangles).Count(flipped => flipped);

        /// <summary>The faces (in triangle order) <see cref="FlippedFaces"/> counts; none without normals.</summary>
        internal static bool[] FlippedFaceMask(Vector3[] positions, Vector3[] normals, int[] triangles)
        {
            var mask = new bool[triangles.Length / 3];
            if (normals == null || normals.Length != positions.Length) return mask;
            for (int f = 0; f < mask.Length; ++f)
            {
                int i0 = triangles[f * 3], i1 = triangles[f * 3 + 1], i2 = triangles[f * 3 + 2];
                if (!InRange(i0, positions) || !InRange(i1, positions) || !InRange(i2, positions)) continue;
                Vector3 face = Vector3.Cross(positions[i1] - positions[i0], positions[i2] - positions[i0]);
                if (!(face.sqrMagnitude > 0f)) continue;
                mask[f] = Vector3.Dot(face, normals[i0]) < 0f && Vector3.Dot(face, normals[i1]) < 0f && Vector3.Dot(face, normals[i2]) < 0f;
            }
            return mask;
        }

        /// <summary>Vertices no face uses.</summary>
        internal static int UnusedVertices(int[] triangles, int vertexCount)
            => vertexCount - MeshGeometry.FaceVertexCount(triangles, vertexCount);

        /// <summary>UVs farther than <paramref name="tolerance"/> outside [0,1], and the bounds of all of them.</summary>
        internal static (int outside, Vector2 min, Vector2 max) OutsideUnit(IReadOnlyList<Vector2> uv, float tolerance)
        {
            int outside = 0;
            var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
            foreach (var value in uv)
            {
                min = Vector2.Min(min, value); max = Vector2.Max(max, value);
                if (XatlasRepack.UnitOvershoot(value) > tolerance) ++outside;
            }
            return (outside, min, max);
        }

        /// <summary>
        /// Checks <paramref name="mesh"/> (readable) into <paramref name="report"/>. A collision
        /// mesh is held to finite values and degenerate faces only: it needs no channels and
        /// PhysX takes any edge sharing and winding.
        /// </summary>
        internal static void Check(Mesh mesh, string subject, bool collision, ModelRequirements requirements, PrepareReport report)
            => Check(new MeshReading(mesh, collision, requirements), subject, requirements, report);

        /// <summary>The same checks over what was read of a mesh for these requirements: no Unity object is touched.</summary>
        internal static void Check(MeshReading mesh, string subject, ModelRequirements requirements, PrepareReport report)
        {
            var positions = mesh.positions;
            var triangles = mesh.triangles;
            var normals = mesh.normals;

            if (requirements.finiteValues != RequirementLevel.Off)
            {
                var (bad, streams) = NonFiniteVertices(mesh, positions, normals);
                int vertices = MeshDefects.CountTrue(bad);
                if (vertices > 0)
                    report.Add(requirements.finiteValues, subject, ModelRequirements.FiniteValuesCheck,
                        $"{Plural(vertices, "vertex", "vertices")} with NaN or infinite values ({string.Join(", ", streams)})");
            }

            if (requirements.degenerateFaces != RequirementLevel.Off)
            {
                var (faces, zeroEdge) = DegenerateFaces(positions, triangles);
                if (faces > 0)
                    report.Add(requirements.degenerateFaces, subject, ModelRequirements.DegenerateFacesCheck,
                        $"{Plural(faces, "face", "faces")} without area ({zeroEdge} with a zero-length edge); they break lightmap UVs, tangents and collision");
            }

            if (mesh.collision) return;

            if (requirements.maxVertices > 0 && positions.Length > requirements.maxVertices)
                report.Add(requirements.vertexLimit, subject, ModelRequirements.VertexLimitCheck,
                    $"{positions.Length} vertices, over the limit of {requirements.maxVertices}");

            if (requirements.unusedVertices != RequirementLevel.Off)
            {
                int unused = UnusedVertices(triangles, positions.Length);
                if (unused > 0)
                    report.Add(requirements.unusedVertices, subject, ModelRequirements.UnusedVerticesCheck, $"{Plural(unused, "vertex", "vertices")} in no face");
            }

            if (requirements.nonManifoldEdges != RequirementLevel.Off)
            {
                int edges = NonManifoldEdges(positions, triangles);
                if (edges > 0)
                    report.Add(requirements.nonManifoldEdges, subject, ModelRequirements.NonManifoldEdgesCheck, $"{Plural(edges, "edge", "edges")} shared by more than two faces");
            }

            CheckSmallGeometry(positions, triangles, subject, requirements, report);

            if (requirements.flippedNormals != RequirementLevel.Off && normals != null)
            {
                int flipped = FlippedFaces(positions, normals, triangles);
                if (flipped > 0)
                    report.Add(requirements.flippedNormals, subject, ModelRequirements.FlippedNormalsCheck,
                        $"{Plural(flipped, "face", "faces")} whose vertex normals point against the face winding");
            }

            CheckChannels(mesh, subject, requirements, report);
            CheckLightmap(mesh, subject, requirements, report);
        }

        // Faces with a real but tiny area and edges shorter than the thresholds (Zero Area Faces /
        // Zero Length Edges); faces without any area are the degenerate check's.
        static void CheckSmallGeometry(Vector3[] positions, int[] triangles, string subject, ModelRequirements requirements, PrepareReport report)
        {
            if (requirements.smallFaces != RequirementLevel.Off)
            {
                var small = SmallFaceMask(positions, triangles, requirements.maxFaceArea);
                int count = 0;
                for (int f = 0; f < small.Length; ++f)
                    if (small[f] && !Degenerate(positions, triangles, f * 3)) ++count;
                if (count > 0)
                    report.Add(requirements.smallFaces, subject, ModelRequirements.TinyFacesCheck,
                        $"{Plural(count, "face", "faces")} with an area of at most {Number(requirements.maxFaceArea, "G3")} m²");
            }
            if (requirements.shortEdges != RequirementLevel.Off)
            {
                var (edges, zero, _) = ShortEdges(positions, triangles, requirements.maxEdgeLength);
                if (edges > 0)
                    report.Add(requirements.shortEdges, subject, ModelRequirements.ShortEdgesCheck,
                        $"{Plural(edges, "edge", "edges")} at most {Number(requirements.maxEdgeLength, "G3")} m long ({zero} of zero length)");
            }
        }

        /// <summary>The faces (in triangle order) with an area of at most <paramref name="maxArea"/> square metres, faces without area included.</summary>
        internal static bool[] SmallFaceMask(Vector3[] positions, int[] triangles, double maxArea)
        {
            var mask = new bool[triangles.Length / 3];
            for (int f = 0; f < mask.Length; ++f)
            {
                int i0 = triangles[f * 3], i1 = triangles[f * 3 + 1], i2 = triangles[f * 3 + 2];
                mask[f] = !InRange(i0, positions) || !InRange(i1, positions) || !InRange(i2, positions)
                    || DoubleArea(positions[i0], positions[i1], positions[i2]) * 0.5 <= maxArea;
            }
            return mask;
        }

        /// <summary>The faces (in triangle order) <see cref="DegenerateFaces"/> counts: no area for their size.</summary>
        internal static bool[] DegenerateFaceMask(Vector3[] positions, int[] triangles)
        {
            var mask = new bool[triangles.Length / 3];
            for (int f = 0; f < mask.Length; ++f) mask[f] = Degenerate(positions, triangles, f * 3);
            return mask;
        }

        /// <summary>
        /// The faces (in triangle order) that repeat an earlier one: the same three positions
        /// in the same winding (a back face on the same points is another face, not a copy).
        /// Two copies of a face show one surface and take the same place in every UV layout.
        /// </summary>
        internal static bool[] DuplicateFaceMask(Vector3[] positions, int[] triangles)
        {
            var mask = new bool[triangles.Length / 3];
            var slots = MeshGeometry.WeldPositions(positions, out _);
            var seen = new HashSet<(int, int, int)>(mask.Length);
            for (int f = 0; f < mask.Length; ++f)
            {
                int i0 = triangles[f * 3], i1 = triangles[f * 3 + 1], i2 = triangles[f * 3 + 2];
                if (!InRange(i0, positions) || !InRange(i1, positions) || !InRange(i2, positions)) continue;
                int a = slots[i0], b = slots[i1], c = slots[i2];
                if (a == b || b == c || c == a) continue;   // no area: the degenerate check's
                // The winding from its smallest corner, so a b c, b c a and c a b are one face.
                var key = a < b && a < c ? (a, b, c) : b < c ? (b, c, a) : (c, a, b);
                mask[f] = !seen.Add(key);
            }
            return mask;
        }

        /// <summary>
        /// The quads that repeat an earlier one: the same four positions in the same order round,
        /// whichever corner each starts from and so whichever diagonal Unity splits it along.
        /// </summary>
        internal static bool[] DuplicateQuadMask(Vector3[] positions, int[] quads)
        {
            var mask = new bool[quads.Length / 4];
            var slots = MeshGeometry.WeldPositions(positions, out _);
            var seen = new HashSet<(int, int, int, int)>();
            for (int q = 0; q < mask.Length; ++q)
            {
                int start = q * 4, least = 0;
                bool face = true;
                for (int k = 0; k < 4 && face; ++k) face = InRange(quads[start + k], positions);
                if (!face) continue;
                int Corner(int k) => slots[quads[start + (k & 3)]];
                for (int k = 0; k < 4; ++k)
                {
                    face &= Corner(k) != Corner(k + 1) && Corner(k) != Corner(k + 2);   // no quad: the degenerate check's
                    if (Corner(k) < Corner(least)) least = k;
                }
                if (face) mask[q] = !seen.Add((Corner(least), Corner(least + 1), Corner(least + 2), Corner(least + 3)));
            }
            return mask;
        }

        /// <summary>
        /// The edges (by position, each once) at most <paramref name="maxLength"/> metres long,
        /// how many of them have zero length, and the vertices on them.
        /// </summary>
        internal static (int edges, int zero, bool[] vertices) ShortEdges(Vector3[] positions, int[] triangles, double maxLength)
        {
            var slots = MeshGeometry.WeldPositions(positions, out _);
            var seen = new HashSet<long>(triangles.Length / 2 + 1, PackedKeyComparer.Instance);
            var on = new bool[positions.Length];
            int edges = 0, zero = 0;
            double max2 = maxLength * maxLength;
            for (int t = 0; t + 2 < triangles.Length; t += 3)
                for (int k = 0; k < 3; ++k)
                {
                    int a = triangles[t + k], b = triangles[t + (k + 1) % 3];
                    if (!InRange(a, positions) || !InRange(b, positions)) continue;
                    int sa = slots[a], sb = slots[b];
                    long key = sa < sb ? ((long)sa << 32) | (uint)sb : ((long)sb << 32) | (uint)sa;
                    double length2 = SquaredLength(positions[a], positions[b]);
                    if (length2 > max2) continue;
                    on[a] = on[b] = true;   // every copy of the edge: a seam's other side too
                    if (!seen.Add(key)) continue;
                    ++edges;
                    if (length2 == 0) ++zero;
                }
            return (edges, zero, on);
        }

        /// <summary>
        /// Whether a polygon (its corners in order, four or more) is concave: a corner turns
        /// against the polygon's normal (Newell's). Collinear corners and triangles are not.
        /// </summary>
        internal static bool IsConcave(IReadOnlyList<Vector3> corners)
        {
            int n = corners.Count;
            if (n < 4) return false;
            double nx = 0, ny = 0, nz = 0;
            for (int i = 0; i < n; ++i)
            {
                Vector3 c = corners[i], d = corners[(i + 1) % n];
                nx += ((double)c.y - d.y) * ((double)c.z + d.z);
                ny += ((double)c.z - d.z) * ((double)c.x + d.x);
                nz += ((double)c.x - d.x) * ((double)c.y + d.y);
            }
            double length = System.Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (!(length > 0)) return false;
            for (int i = 0; i < n; ++i)
            {
                Vector3 a = corners[(i + n - 1) % n], b = corners[i], c = corners[(i + 1) % n];
                double ux = (double)b.x - a.x, uy = (double)b.y - a.y, uz = (double)b.z - a.z;
                double vx = (double)c.x - b.x, vy = (double)c.y - b.y, vz = (double)c.z - b.z;
                double turn = ((uy * vz - uz * vy) * nx + (uz * vx - ux * vz) * ny + (ux * vy - uy * vx) * nz) / length;
                double scale = System.Math.Sqrt((ux * ux + uy * uy + uz * uz) * (vx * vx + vy * vy + vz * vz));
                if (turn < -1e-6 * scale) return true;
            }
            return false;
        }

        /// <summary>
        /// Whether a polygon (its corners in order, five or more) crosses itself: two of its
        /// edges that share no corner cross in the polygon's plane (Newell's). Unity's import
        /// discards such a polygon ("is self-intersecting and has been discarded"), so its
        /// corners have no vertex in the imported mesh. A quad is split along a diagonal
        /// without that test and is never reported.
        /// </summary>
        internal static bool SelfIntersects(IReadOnlyList<(double x, double y, double z)> corners)
        {
            int n = corners.Count;
            if (n < 5) return false;
            double nx = 0, ny = 0, nz = 0;
            for (int i = 0; i < n; ++i)
            {
                var c = corners[i]; var d = corners[(i + 1) % n];
                nx += (c.y - d.y) * (c.z + d.z);
                ny += (c.z - d.z) * (c.x + d.x);
                nz += (c.x - d.x) * (c.y + d.y);
            }
            double length = System.Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (!(length > 0)) return false;
            nx /= length; ny /= length; nz /= length;
            // Two axes of the plane: the first from the world axis the normal leans on least.
            double ax, ay, az;
            if (System.Math.Abs(nx) <= System.Math.Abs(ny) && System.Math.Abs(nx) <= System.Math.Abs(nz)) { ax = 0; ay = -nz; az = ny; }
            else if (System.Math.Abs(ny) <= System.Math.Abs(nz)) { ax = nz; ay = 0; az = -nx; }
            else { ax = -ny; ay = nx; az = 0; }
            double bx = ny * az - nz * ay, by = nz * ax - nx * az, bz = nx * ay - ny * ax;
            var u = new double[n]; var v = new double[n];
            for (int i = 0; i < n; ++i)
            {
                var c = corners[i];
                u[i] = c.x * ax + c.y * ay + c.z * az;
                v[i] = c.x * bx + c.y * by + c.z * bz;
            }
            double Side(int a, int b, int c) => (u[b] - u[a]) * (v[c] - v[a]) - (v[b] - v[a]) * (u[c] - u[a]);
            for (int i = 0; i < n; ++i)
                for (int j = i + 2; j < n; ++j)
                {
                    int i1 = (i + 1) % n, j1 = (j + 1) % n;
                    if (j1 == i) continue;
                    double s1 = Side(i, i1, j), s2 = Side(i, i1, j1), s3 = Side(j, j1, i), s4 = Side(j, j1, i1);
                    if (s1 * s2 < 0 && s3 * s4 < 0) return true;
                }
            return false;
        }

        static bool Degenerate(Vector3[] positions, int[] triangles, int t)
        {
            if (!HasThreeCorners(positions, triangles, t)) return true;
            Vector3 a = positions[triangles[t]], b = positions[triangles[t + 1]], c = positions[triangles[t + 2]];
            double longest = System.Math.Max(SquaredLength(a, b), System.Math.Max(SquaredLength(b, c), SquaredLength(c, a)));
            // 2 × area / longest² is the face's height over its longest edge.
            return !(longest > 0) || DoubleArea(a, b, c) <= FlatRatio * longest;
        }

        // Whether two corners of the face stand at one point for its size, or a corner is repeated or missing.
        static bool HasZeroEdge(Vector3[] positions, int[] triangles, int t)
        {
            if (!HasThreeCorners(positions, triangles, t)) return true;
            Vector3 a = positions[triangles[t]], b = positions[triangles[t + 1]], c = positions[triangles[t + 2]];
            double ab = SquaredLength(a, b), bc = SquaredLength(b, c), ca = SquaredLength(c, a);
            double longest = System.Math.Max(ab, System.Math.Max(bc, ca));
            double shortest = System.Math.Min(ab, System.Math.Min(bc, ca));
            return !(shortest > FlatRatio * FlatRatio * longest);
        }

        // Whether the face names three different vertices the mesh has.
        static bool HasThreeCorners(Vector3[] positions, int[] triangles, int t)
        {
            int i0 = triangles[t], i1 = triangles[t + 1], i2 = triangles[t + 2];
            return i0 != i1 && i0 != i2 && i1 != i2 && InRange(i0, positions) && InRange(i1, positions) && InRange(i2, positions);
        }

        static void CheckChannels(MeshReading mesh, string subject, ModelRequirements requirements, PrepareReport report)
        {
            if (requirements.channels == RequirementLevel.Off) return;
            var missing = new List<string>();
            if (requirements.requireUv0 && !mesh.hasUv0) missing.Add("UV0");
            if (requirements.requireNormals && mesh.normals == null) missing.Add("normals");
            if (requirements.requireTangents && !mesh.hasTangents) missing.Add("tangents");
            if (missing.Count > 0) report.Add(requirements.channels, subject, ModelRequirements.ChannelsCheck, $"missing {string.Join(", ", missing)}");
        }

        static void CheckLightmap(MeshReading mesh, string subject, ModelRequirements requirements, PrepareReport report)
        {
            if (!mesh.hasLightmapUv)
            {
                if (requirements.requireLightmapUv)
                    report.Add(requirements.missingLightmapUv, subject, ModelRequirements.NoLightmapUvCheck, "no lightmap UV (UV2 in Mesh Lab, channel UV1 of the mesh)");
                return;
            }
            if (requirements.lightmapInsideUnit == RequirementLevel.Off) return;
            var (outside, min, max) = OutsideUnit(mesh.lightmapUv, LightmapTolerance);
            if (outside > 0)
                report.Add(requirements.lightmapInsideUnit, subject, ModelRequirements.LightmapUvCheck,
                    $"{Plural(outside, "vertex of the lightmap UV lies", "vertices of the lightmap UV lie")} outside [0,1] (U {Number(min.x, "F3")}..{Number(max.x, "F3")}, V {Number(min.y, "F3")}..{Number(max.y, "F3")}); they take other objects' light");
        }

        /// <summary>Vertices with a non-finite value in any stream, and the streams that have one.</summary>
        static (bool[] bad, List<string> streams) NonFiniteVertices(MeshReading mesh, Vector3[] positions, Vector3[] normals)
            => MeshDefects.NonFiniteVertices(positions, normals, mesh.tangents, channel => mesh.uvs[channel]);

        /// <summary>
        /// The triangle indices of every triangle and quad submesh, in submesh order: a quad
        /// submesh (Keep Quads) is read triangulated, two triangles per quad, as
        /// <see cref="SubmeshTopology"/> reads it. Line and point submeshes have no faces.
        /// </summary>
        internal static int[] Triangles(Mesh mesh)
        {
            var all = new List<int>();
            for (int sub = 0; sub < mesh.subMeshCount; ++sub)
            {
                var topology = mesh.GetTopology(sub);
                if (topology == MeshTopology.Triangles || topology == MeshTopology.Quads) all.AddRange(mesh.GetTriangles(sub));
            }
            return all.ToArray();
        }

        // One more face on the edge of slots a, b; its first face's own vertices are kept to draw it by.
        static void Count(Dictionary<long, (int count, int a, int b)> edges, int a, int b, int va, int vb)
        {
            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            if (edges.TryGetValue(key, out var e)) edges[key] = (e.count + 1, e.a, e.b);
            else edges.Add(key, (1, va, vb));
        }

        static bool InRange(int index, Vector3[] positions) => index >= 0 && index < positions.Length;

        static double SquaredLength(Vector3 a, Vector3 b)
        {
            double x = (double)b.x - a.x, y = (double)b.y - a.y, z = (double)b.z - a.z;
            return x * x + y * y + z * z;
        }

        static double DoubleArea(Vector3 a, Vector3 b, Vector3 c)
        {
            double abx = (double)b.x - a.x, aby = (double)b.y - a.y, abz = (double)b.z - a.z;
            double acx = (double)c.x - a.x, acy = (double)c.y - a.y, acz = (double)c.z - a.z;
            double x = aby * acz - abz * acy, y = abz * acx - abx * acz, z = abx * acy - aby * acx;
            return System.Math.Sqrt(x * x + y * y + z * z);
        }


        internal static string Plural(int count, string one, string many) => $"{UiNumber.Count(count)} {(count == 1 ? one : many)}";

        // A report reads the same on every machine: a decimal point whatever the system's culture
        // (a decimal comma next to the commas of a list reads as more values).
        static string Number(float value, string format) => value.ToString(format, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// What the checks of a mesh read of it for some requirements, copied from a readable mesh on the main thread, so that a
    /// worker can make them. A stream the mesh does not have, or that no check that is on reads, is null. Without requirements
    /// only what every check reads is copied; the lightmap UV is, whatever its check, when it is asked for (Fix counts on it).
    /// </summary>
    internal sealed class MeshReading
    {
        /// <summary>Whether the mesh only collides: it is held to the geometry checks alone.</summary>
        internal readonly bool collision;
        internal readonly Vector3[] positions;
        internal readonly int[] triangles;
        internal readonly Vector3[] normals;
        internal readonly Vector4[] tangents;
        internal readonly List<Vector4>[] uvs = new List<Vector4>[8];
        internal readonly List<Vector2> lightmapUv;
        internal readonly bool hasUv0, hasLightmapUv, hasTangents;

        internal MeshReading(Mesh mesh, bool collision, ModelRequirements requirements, bool withLightmapUv = false)
        {
            this.collision = collision;
            positions = mesh.vertices;
            triangles = MeshValidation.Triangles(mesh);
            if (mesh.HasVertexAttribute(VertexAttribute.Normal)) normals = mesh.normals;
            hasTangents = mesh.HasVertexAttribute(VertexAttribute.Tangent);
            hasUv0 = mesh.HasVertexAttribute(VertexAttribute.TexCoord0);
            hasLightmapUv = mesh.HasVertexAttribute(VertexAttribute.TexCoord1);
            if (requirements != null && requirements.finiteValues != RequirementLevel.Off)
            {
                if (hasTangents) tangents = mesh.tangents;
                for (int channel = 0; channel < uvs.Length; ++channel)
                {
                    if (!mesh.HasVertexAttribute(VertexAttribute.TexCoord0 + channel)) continue;
                    uvs[channel] = new List<Vector4>(positions.Length);
                    mesh.GetUVs(channel, uvs[channel]);
                }
            }
            bool checksLightmap = requirements != null && requirements.lightmapInsideUnit != RequirementLevel.Off;
            if (collision || !hasLightmapUv || !(checksLightmap || withLightmapUv)) return;
            lightmapUv = new List<Vector2>(positions.Length);
            mesh.GetUVs(1, lightmapUv);
        }

        /// <summary>How many vertices and indices it holds.</summary>
        internal int Size => positions.Length + triangles.Length;
    }
}
