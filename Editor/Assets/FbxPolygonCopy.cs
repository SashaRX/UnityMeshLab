// FbxPolygonCopy.cs — a new FBX mesh made of polygons of the file's own meshes, value for
// value: the polygons in their order with their corner counts (triangles and quads stay; a
// polygon of more than four corners is cut into the triangles Unity's import cut it into, the
// one change of topology a save makes), the corners in their winding, the control points renumbered in the order the copy first uses
// them, and every layer element (normals, tangents, binormals, colours, every UV set) copied
// with the source's values: an indexed element keeps its indices shared as they were,
// gathered and never welded by value. What a Split by Material and a Merge Same-Material
// write into the file, instead of Unity's triangles (the idea of the MaterialSplit core of
// MaxModelBatch's patch_fbx, on the wrapper Unity's FBX package offers).
//
// Each piece is a mesh and the polygons taken from it, placed in the new mesh's space by an
// affine map or as they are. A piece moved by a map has its points, normals and tangent frame
// moved with it (normals by the inverse transpose), and a mirroring map reverses its corners.
// Pieces without an element the others have take a neutral value there (UV 0, white, the
// polygon's own normal); a tangent frame only some pieces have is left out (Unity calculates it).
//
// The wrapper reads no smoothing element: the save gives a mesh written whole edge smoothing
// that follows its normals (FbxSourceDocument.SmoothFromNormals), which the copied normals carry.
// An element mapped by edge cannot be followed through the wrapper either: the copy refuses it.

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Fbx;

namespace SashaRX.UnityMeshLab
{
    internal static class FbxPolygonCopy
    {
        /// <summary>As the material of <see cref="Build"/>: each polygon keeps its source polygon's node material.</summary>
        internal const int KeepMaterials = -2;

        internal sealed class Piece
        {
            public FbxMesh mesh;
            /// <summary>The source polygons the piece takes, in this order; null takes them all.</summary>
            public IReadOnlyList<int> polygons;
            /// <summary>From the source mesh's space into the new mesh's; null keeps the values as they are.</summary>
            public Affine place;
            /// <summary>The source's UV set names in Unity order; null when they are unknown.</summary>
            public IReadOnlyList<string> uvNames;
            /// <summary>
            /// The triangles (source corners) a polygon of more than four corners becomes, as Unity's
            /// import cut it; null or an empty list cuts it as a fan from its first corner.
            /// </summary>
            public Func<int, IReadOnlyList<int[]>> ngon;
            /// <summary>Only the shape: the piece's UV sets and vertex colours are left out (a collision mesh).</summary>
            public bool shapeOnly;
            /// <summary>
            /// A point of this piece where an earlier piece has one becomes that point: faces written
            /// beside the file's polygons share their corners instead of opening a seam. Where the
            /// file keeps several points apart at one place, a corner takes the one whose edge its
            /// face fills, never one only its distance names (see <c>Welding</c>).
            /// </summary>
            public bool weld;
            /// <summary>
            /// With <see cref="KeepMaterials"/>: the new mesh's node material slot for each of the source's slots
            /// (pieces of nodes with different material lists); null keeps the source's slot.
            /// </summary>
            public IReadOnlyList<int> materialMap;
        }

        /// <summary>An affine map of doubles: x' = L x + t, L row by row.</summary>
        internal sealed class Affine
        {
            internal readonly double[] linear = new double[9];
            internal readonly double[] translation = new double[3];

            internal static Affine Identity()
            {
                var a = new Affine();
                a.linear[0] = a.linear[4] = a.linear[8] = 1;
                return a;
            }

            /// <summary>The map an FBX matrix applies to a point (read through MultT, whatever its storage order).</summary>
            internal static Affine Of(FbxAMatrix matrix)
            {
                var a = new Affine();
                var origin = matrix.MultT(new FbxVector4(0, 0, 0, 1));
                a.translation[0] = origin.X; a.translation[1] = origin.Y; a.translation[2] = origin.Z;
                for (int axis = 0; axis < 3; axis++)
                {
                    var unit = new FbxVector4(axis == 0 ? 1 : 0, axis == 1 ? 1 : 0, axis == 2 ? 1 : 0, 1);
                    var image = matrix.MultT(unit);
                    a.linear[axis] = image.X - origin.X;
                    a.linear[3 + axis] = image.Y - origin.Y;
                    a.linear[6 + axis] = image.Z - origin.Z;
                }
                return a;
            }

            /// <summary>Where a node puts its mesh's points in the scene: its global transform after its geometric one.</summary>
            internal static Affine Placement(FbxNode node)
            {
                const FbxNode.EPivotSet pivot = FbxNode.EPivotSet.eSourcePivot;
                var geometric = new FbxAMatrix(node.GetGeometricTranslation(pivot), node.GetGeometricRotation(pivot), node.GetGeometricScaling(pivot));
                return Then(Of(geometric), Of(node.EvaluateGlobalTransform()));
            }

            /// <summary><paramref name="first"/>, then <paramref name="second"/>.</summary>
            internal static Affine Then(Affine first, Affine second)
            {
                var a = new Affine();
                for (int r = 0; r < 3; r++)
                {
                    for (int c = 0; c < 3; c++)
                        a.linear[r * 3 + c] = second.linear[r * 3] * first.linear[c] + second.linear[r * 3 + 1] * first.linear[3 + c] + second.linear[r * 3 + 2] * first.linear[6 + c];
                    a.translation[r] = second.linear[r * 3] * first.translation[0] + second.linear[r * 3 + 1] * first.translation[1]
                        + second.linear[r * 3 + 2] * first.translation[2] + second.translation[r];
                }
                return a;
            }

            internal double Determinant => RowMajor3x3.Determinant(linear);

            internal Affine Inverse()
            {
                double det = Determinant;
                if (Math.Abs(det) < 1e-300) throw new InvalidDataException("A node's transform has no inverse (a scale of zero).");
                return InvertedBy(det);
            }

            /// <summary>The inverse map, given the nonzero <see cref="Determinant"/>; the caller decides how small is too small.</summary>
            internal Affine InvertedBy(double det)
            {
                var a = new Affine();
                var m = a.linear;
                RowMajor3x3.Invert(linear, det, m);
                for (int r = 0; r < 3; r++)
                    a.translation[r] = -(m[r * 3] * translation[0] + m[r * 3 + 1] * translation[1] + m[r * 3 + 2] * translation[2]);
                return a;
            }

            /// <summary>Whether the map moves nothing beyond <paramref name="tolerance"/> (relative to its size).</summary>
            internal bool IsIdentity(double tolerance = 1e-12)
            {
                double scale = 1;
                foreach (double t in translation) scale = Math.Max(scale, Math.Abs(t));
                for (int i = 0; i < 9; i++)
                    if (Math.Abs(linear[i] - (i % 4 == 0 ? 1 : 0)) > tolerance) return false;
                return translation.All(t => Math.Abs(t) <= tolerance * scale);
            }

            internal void Point(double[] v)
            {
                double x = v[0], y = v[1], z = v[2];
                for (int r = 0; r < 3; r++) v[r] = linear[r * 3] * x + linear[r * 3 + 1] * y + linear[r * 3 + 2] * z + translation[r];
            }

            internal void Direction(double[] v)
            {
                double x = v[0], y = v[1], z = v[2];
                for (int r = 0; r < 3; r++) v[r] = linear[r * 3] * x + linear[r * 3 + 1] * y + linear[r * 3 + 2] * z;
                Normalize(v);
            }

            // By the inverse transpose: a normal stays square to its surface under a scale.
            internal void Normal(double[] v)
            {
                var inverse = Inverse().linear;
                double x = v[0], y = v[1], z = v[2];
                for (int r = 0; r < 3; r++) v[r] = inverse[r] * x + inverse[3 + r] * y + inverse[6 + r] * z;
                Normalize(v);
            }

            static void Normalize(double[] v)
            {
                double length = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
                if (length <= 0) return;
                v[0] /= length; v[1] /= length; v[2] /= length;
            }
        }

        enum Kind { Normal, Tangent, Binormal, Color, Uv }

        // One element of one source: how its values reach the corners.
        sealed class Source
        {
            public FbxLayerElement element;
            public int layer;
            public FbxLayerElement.EType uvType;
            public int[] slots;
            public Func<int, double[]> value;
            public bool Indexed => element.GetReferenceMode() != FbxLayerElement.EReferenceMode.eDirect;
            public FbxLayerElement.EMappingMode Mapping => element.GetMappingMode();
        }

        sealed class Read
        {
            public Piece piece;
            public FbxLayerChannels.Topology topology;
            public int[] polygonStart;
            public List<int> polygons;
            public Affine place;
            public bool mirrored;
            public readonly Dictionary<(Kind kind, int ordinal), Source> elements = new Dictionary<(Kind, int), Source>();
        }

        /// <summary>
        /// A new mesh named <paramref name="name"/> in <paramref name="scene"/> holding the pieces'
        /// polygons, each on node material <paramref name="material"/> (none when it is negative).
        /// Throws <see cref="InvalidDataException"/> for a layout the copy cannot follow.
        /// </summary>
        internal static FbxMesh Build(FbxScene scene, string name, IReadOnlyList<Piece> pieces, int material, List<string> notes = null)
        {
            var reads = pieces.Select(ReadPiece).ToList();
            var layout = Gather(reads);
            if (layout.sizes.Count == 0) throw new InvalidDataException($"'{name}' would have no polygons.");

            var mesh = FbxMesh.Create(scene, name);
            mesh.InitControlPoints(layout.points.Count);
            for (int i = 0; i < layout.points.Count; i++)
            {
                var xyzw = layout.points[i];
                mesh.SetControlPointAt(new FbxVector4(xyzw[0], xyzw[1], xyzw[2], xyzw[3]), i);
            }
            for (int p = 0, c = 0; p < layout.sizes.Count; p++)
            {
                mesh.BeginPolygon(-1, -1, -1, false);
                for (int k = 0; k < layout.sizes[p]; k++) mesh.AddPolygon(layout.cornerPoint[c++]);
                mesh.EndPolygon();
            }
            WriteElements(mesh, name, reads, layout, notes);
            if (material >= 0) FbxStructureEdit.WriteMaterials(mesh, Enumerable.Repeat(material, layout.sizes.Count).ToArray());
            else if (material == KeepMaterials) WriteSourceMaterials(mesh, reads, layout);
            return mesh;
        }

        // Each polygon on the node material slot its source polygon was on.
        static void WriteSourceMaterials(FbxMesh mesh, List<Read> reads, Layout layout)
        {
            var sourceMaterials = reads.Select(r => FbxStructureEdit.PolygonMaterials(r.piece.mesh)).ToList();
            var kept = layout.polygonSource.Select(ps =>
            {
                int slot = sourceMaterials[ps.piece][ps.polygon];
                var map = reads[ps.piece].piece.materialMap;
                return map != null && slot >= 0 && slot < map.Count ? map[slot] : slot;
            }).ToArray();
            if (Array.Exists(kept, m => m >= 0)) FbxStructureEdit.WriteMaterials(mesh, kept.Select(m => Math.Max(m, 0)).ToArray());
        }

        // Points in first use, polygons in order; each corner remembers where it came from.
        static Layout Gather(List<Read> reads)
        {
            var pointOf = new Dictionary<(int piece, int point, int target), int>();
            var points = new List<double[]>();
            var weld = reads.Exists(r => r.piece.weld) ? new Welding(reads) : null;
            var sizes = new List<int>();
            var cornerPoint = new List<int>();
            var cornerSource = new List<(int piece, int corner)>();
            var polygonSource = new List<(int piece, int polygon)>();
            for (int r = 0; r < reads.Count; r++)
            {
                var read = reads[r];
                // A mirroring map reverses the winding: the first corner stays, the others run back.
                var faces = Faces(read)
                    .Select(f => (f.polygon, corners: Enumerable.Range(0, f.corners.Length)
                        .Select(k => f.corners[read.mirrored && k > 0 ? f.corners.Length - k : k]).ToArray()))
                    .ToList();
                List<int[]> targets = null;
                if (read.piece.weld && weld != null)
                {
                    weld.Seal(reads, sizes, cornerPoint, cornerSource);
                    targets = weld.Plan(read, r, faces.Select(f => f.corners.Select(c => read.topology.cornerControlPoint[c]).ToArray()).ToList());
                }
                for (int f = 0; f < faces.Count; f++)
                {
                    var (polygon, face) = faces[f];
                    sizes.Add(face.Length);
                    polygonSource.Add((r, polygon));
                    for (int k = 0; k < face.Length; k++)
                    {
                        int target = targets != null ? targets[f][k] : -1;
                        cornerPoint.Add(PointOf(read, r, read.topology.cornerControlPoint[face[k]], target, pointOf, points, weld));
                        cornerSource.Add((r, face[k]));
                    }
                }
            }
            return new Layout(sizes, cornerPoint, cornerSource, polygonSource, points);
        }

        // Where a piece's control point lies in the new mesh's space (x, y, z, w).
        static double[] Placed(Read read, int sourcePoint)
        {
            var v = read.piece.mesh.GetControlPointAt(sourcePoint);
            var xyzw = new[] { v.X, v.Y, v.Z, v.W };
            read.place?.Point(xyzw);
            return xyzw;
        }

        // The new mesh's point for a corner on a piece's control point: the earlier piece's point
        // the welding planned for it (target), or the control point's own, added at its first use.
        static int PointOf(Read read, int piece, int sourcePoint, int target, Dictionary<(int piece, int point, int target), int> pointOf,
            List<double[]> points, Welding weld)
        {
            if (pointOf.TryGetValue((piece, sourcePoint, target), out int point)) return point;
            // Two points of a welding piece never become one: a thin face keeps its corners apart.
            if (target >= 0 && weld.Claim(piece, target, sourcePoint)) point = target;
            else if (!pointOf.TryGetValue((piece, sourcePoint, -1), out point))
            {
                var xyzw = Placed(read, sourcePoint);
                point = points.Count;
                points.Add(xyzw);
                weld?.Hold(xyzw, point, piece);
                pointOf[(piece, sourcePoint, -1)] = point;
            }
            pointOf[(piece, sourcePoint, target)] = point;
            return point;
        }

        // Which earlier point each corner of a welding piece becomes. Where the file has one point
        // at a place, the corner takes that point. Where it keeps several points apart at one
        // place (a seam, a split edge, a second surface lying on the first), the distance cannot
        // tell them apart: a corner takes one of them only when its face runs along an edge that
        // the change opened, an edge of a kept polygon that a polygon left out also had, the hole
        // the face fills. A face along the file's own open border (where the split is) or across
        // another surface's inner edges takes nothing from it. The faces of the piece pass a choice
        // on to each other across their shared edges, never along an edge whose both ends lie at
        // such places. A corner with no choice, or two, keeps its own point.
        sealed class Welding
        {
            readonly double reach;
            readonly Dictionary<(long, long, long), List<(int point, int piece)>> cells = new Dictionary<(long, long, long), List<(int point, int piece)>>();
            // The file's control points (used by a polygon) of every piece, at their places.
            readonly Dictionary<(long, long, long), List<(double[] at, int piece, int point)>> fileCells
                = new Dictionary<(long, long, long), List<(double[] at, int piece, int point)>>();
            // Per piece, the edges (source control points) of the polygons it leaves out.
            readonly HashSet<(int, int)>[] leftOut;
            // Edges of the points laid out so far that a left-out polygon also had: opened by the change.
            HashSet<(int, int)> opened = new HashSet<(int, int)>();
            readonly Dictionary<(int piece, int point), int> claimed = new Dictionary<(int piece, int point), int>();

            internal Welding(List<Read> reads)
            {
                double extent = 0;
                foreach (var mesh in reads.Select(read => read.piece.mesh))
                    for (int i = 0; i < mesh.GetControlPointsCount(); i++)
                    {
                        var v = mesh.GetControlPointAt(i);
                        extent = Math.Max(extent, Math.Max(Math.Abs(v.X), Math.Max(Math.Abs(v.Y), Math.Abs(v.Z))));
                    }
                reach = Math.Max(extent * 1e-6, 1e-9);

                leftOut = new HashSet<(int, int)>[reads.Count];
                for (int r = 0; r < reads.Count; r++)
                {
                    var read = reads[r];
                    var cornerPoint = read.topology.cornerControlPoint;
                    foreach (int point in cornerPoint.Distinct())
                    {
                        var at = Placed(read, point);
                        var cell = Cell(at);
                        if (!fileCells.TryGetValue(cell, out var list)) fileCells[cell] = list = new List<(double[], int, int)>();
                        list.Add((at, r, point));
                    }
                    leftOut[r] = new HashSet<(int, int)>();
                    var taken = new HashSet<int>(read.polygons);
                    for (int p = 0; p < read.topology.polygonSizes.Length; p++)
                    {
                        if (taken.Contains(p)) continue;
                        int start = read.polygonStart[p], size = read.topology.polygonSizes[p];
                        for (int k = 0; k < size; k++)
                            leftOut[r].Add(Edge(cornerPoint[start + k], cornerPoint[start + (k + 1) % size]));
                    }
                }
            }

            static (int, int) Edge(int a, int b) => a < b ? (a, b) : (b, a);

            (long, long, long) Cell(double[] p) => ((long)Math.Floor(p[0] / reach), (long)Math.Floor(p[1] / reach), (long)Math.Floor(p[2] / reach));

            // Whether piece may take the earlier point: false when another of its own points took it already.
            internal bool Claim(int piece, int point, int sourcePoint)
            {
                if (claimed.TryGetValue((piece, point), out int owner)) return owner == sourcePoint;
                claimed[(piece, point)] = sourcePoint;
                return true;
            }

            internal void Hold(double[] p, int point, int piece)
            {
                var cell = Cell(p);
                if (!cells.TryGetValue(cell, out var list)) cells[cell] = list = new List<(int, int)>();
                list.Add((point, piece));
                held[point] = p;
            }

            // The edges of the polygons laid out so far that the change opened.
            internal void Seal(List<Read> reads, List<int> sizes, List<int> cornerPoint, List<(int piece, int corner)> cornerSource)
            {
                opened = new HashSet<(int, int)>();
                for (int p = 0, start = 0; p < sizes.Count; start += sizes[p], p++)
                {
                    int piece = cornerSource[start].piece;
                    var sourcePoint = reads[piece].topology.cornerControlPoint;
                    for (int k = 0; k < sizes[p]; k++)
                    {
                        int a = start + k, b = start + (k + 1) % sizes[p];
                        if (leftOut[piece].Contains(Edge(sourcePoint[cornerSource[a].corner], sourcePoint[cornerSource[b].corner])))
                            opened.Add(Edge(cornerPoint[a], cornerPoint[b]));
                    }
                }
            }

            // Each corner's earlier point, or -1, for the faces (control points in winding order) of a welding piece.
            internal List<int[]> Plan(Read read, int piece, List<int[]> faces)
            {
                var near = new Dictionary<int, List<int>>();
                var split = new Dictionary<int, bool>();
                foreach (int s in faces.SelectMany(f => f).Distinct())
                {
                    var at = Placed(read, s);
                    near[s] = Near(at, piece);
                    split[s] = FilePoints(at, piece) > 1 || near[s].Count > 1;
                }

                var targets = faces.Select(f => Enumerable.Repeat(-1, f.Length).ToArray()).ToList();
                var open = new List<(int face, int k)>();
                var conflicts = new Dictionary<(int face, int k), HashSet<int>>();
                for (int f = 0; f < faces.Count; f++)
                    for (int k = 0; k < faces[f].Length; k++)
                    {
                        targets[f][k] = Choose(faces[f], k, near, split, out var along);
                        if (along == null) continue;
                        open.Add((f, k));
                        if (along.Count > 1) conflicts[(f, k)] = along;
                    }
                PassOn(faces, targets, open, conflicts, split);
                return targets;
            }

            // A corner's earlier point: the one point at a place the file does not split, else the
            // one candidate joined along an opened edge to a candidate of the corner before or
            // after it. Undecided (-1, with the candidates it was joined to in along: none, or
            // several in conflict) when the place is split and that is not one point.
            int Choose(int[] face, int k, Dictionary<int, List<int>> near, Dictionary<int, bool> split, out HashSet<int> along)
            {
                along = null;
                var candidates = near[face[k]];
                if (candidates.Count == 0) return -1;
                if (!split[face[k]]) return candidates[0];
                var joined = new HashSet<int>();
                foreach (int other in Beside(face, k))
                    joined.UnionWith(candidates.Where(a => near[other].Exists(b => b != a && opened.Contains(Edge(a, b)))));
                if (joined.Count == 1) return joined.First();
                along = joined;
                return -1;
            }

            // The control points of the corners before and after corner k.
            static int[] Beside(int[] face, int k) => new[] { face[(k + face.Length - 1) % face.Length], face[(k + 1) % face.Length] };

            // A corner left open takes the choice the piece's other faces made at its point when
            // they agree on one: the corners at one point joined across the piece's shared edges
            // whose other end is not at such a place form a group, and the group's open corners
            // take its one choice. A corner joined to two points counts both. A group with two
            // choices, or none, leaves them all open, so the outcome does not hang on the order
            // of the faces and no conflict is lost.
            static void PassOn(List<int[]> faces, List<int[]> targets, List<(int face, int k)> open,
                Dictionary<(int face, int k), HashSet<int>> conflicts, Dictionary<int, bool> split)
            {
                if (open.Count == 0) return;
                var byEdge = FacesByEdge(faces);
                var first = new int[faces.Count + 1];
                for (int f = 0; f < faces.Count; f++) first[f + 1] = first[f] + faces[f].Length;
                var groups = Groups(faces, first, byEdge, split);
                var choices = new Dictionary<int, HashSet<int>>();
                void Offer(int f, int k, IEnumerable<int> points)
                {
                    int group = groups.Find(first[f] + k);
                    if (!choices.TryGetValue(group, out var set)) choices[group] = set = new HashSet<int>();
                    set.UnionWith(points);
                }
                for (int f = 0; f < faces.Count; f++)
                    for (int k = 0; k < faces[f].Length; k++)
                        if (targets[f][k] >= 0 && split[faces[f][k]]) Offer(f, k, new[] { targets[f][k] });
                foreach (var conflict in conflicts) Offer(conflict.Key.face, conflict.Key.k, conflict.Value);
                foreach (var (f, k) in open)
                    if (choices.TryGetValue(groups.Find(first[f] + k), out var set) && set.Count == 1)
                        targets[f][k] = set.First();
            }

            // The corners (numbered from first[face]) at one split point joined across a shared
            // edge whose other end is not split.
            static DisjointSet Groups(List<int[]> faces, int[] first, Dictionary<(int, int), List<int>> byEdge, Dictionary<int, bool> split)
            {
                var groups = new DisjointSet(first[faces.Count]);
                for (int f = 0; f < faces.Count; f++)
                    for (int k = 0; k < faces[f].Length; k++)
                    {
                        int s = faces[f][k];
                        if (!split[s]) continue;
                        foreach (int other in Beside(faces[f], k).Where(o => !split[o]))
                            foreach (int g in byEdge[Edge(s, other)].Where(g => g != f))
                                groups.Union(first[f] + k, first[g] + Array.IndexOf(faces[g], s));
                    }
                return groups;
            }

            // The faces on each edge of the piece.
            static Dictionary<(int, int), List<int>> FacesByEdge(List<int[]> faces)
            {
                var byEdge = new Dictionary<(int, int), List<int>>();
                for (int f = 0; f < faces.Count; f++)
                    for (int k = 0; k < faces[f].Length; k++)
                    {
                        var edge = Edge(faces[f][k], faces[f][(k + 1) % faces[f].Length]);
                        if (!byEdge.TryGetValue(edge, out var list)) byEdge[edge] = list = new List<int>();
                        list.Add(f);
                    }
                return byEdge;
            }

            // The earlier pieces' points within reach of p.
            List<int> Near(double[] p, int piece)
            {
                var result = new List<int>();
                foreach (var cell in Around(Cell(p)))
                {
                    if (!cells.TryGetValue(cell, out var list)) continue;
                    foreach (var (point, owner) in list)
                        if (owner < piece && Within(p, Point(point)) && !result.Contains(point)) result.Add(point);
                }
                result.Sort();
                return result;
            }

            // How many control points the earlier pieces' files have within reach of p, used or left out.
            int FilePoints(double[] p, int piece)
            {
                int count = 0;
                foreach (var cell in Around(Cell(p)))
                    if (fileCells.TryGetValue(cell, out var list))
                        foreach (var (at, owner, _) in list)
                            if (owner < piece && Within(p, at)) count++;
                return count;
            }

            readonly Dictionary<int, double[]> held = new Dictionary<int, double[]>();
            double[] Point(int point) => held[point];

            static IEnumerable<(long, long, long)> Around((long x, long y, long z) c)
            {
                for (long dx = -1; dx <= 1; dx++)
                    for (long dy = -1; dy <= 1; dy++)
                        for (long dz = -1; dz <= 1; dz++)
                            yield return (c.x + dx, c.y + dy, c.z + dz);
            }

            bool Within(double[] a, double[] b)
            {
                double ex = a[0] - b[0], ey = a[1] - b[1], ez = a[2] - b[2];
                return ex * ex + ey * ey + ez * ez <= reach * reach;
            }
        }

        // Every element any piece has, in a fixed order; a tangent frame only when every piece has it.
        static void WriteElements(FbxMesh mesh, string name, List<Read> reads, Layout layout, List<string> notes)
        {
            foreach (var key in reads.SelectMany(r => r.elements.Keys).Distinct().OrderBy(k => k.kind).ThenBy(k => k.ordinal).ToList())
            {
                bool everyPiece = reads.TrueForAll(r => r.elements.ContainsKey(key));
                if (!everyPiece && (key.kind == Kind.Tangent || key.kind == Kind.Binormal))
                {
                    notes?.Add($"'{name}': the tangent frame of layer {key.ordinal} is left out, as not every piece has one (Unity calculates it)");
                    continue;
                }
                WriteElement(mesh, key.kind, key.ordinal, reads, layout);
            }
        }

        // The faces a piece puts in the new mesh, each with its source polygon: a triangle or a quad
        // as it is, a larger polygon cut into triangles (Unity's cut, or a fan).
        static IEnumerable<(int polygon, int[] corners)> Faces(Read read)
        {
            foreach (int p in read.polygons)
            {
                int size = read.topology.polygonSizes[p], start = read.polygonStart[p];
                if (size <= 4)
                {
                    yield return (p, Enumerable.Range(start, size).ToArray());
                    continue;
                }
                var cut = read.piece.ngon?.Invoke(p);
                if (cut == null || cut.Count == 0)
                {
                    for (int k = 1; k + 1 < size; k++) yield return (p, new[] { start, start + k, start + k + 1 });
                    continue;
                }
                foreach (var triangle in cut) yield return (p, Oriented(triangle, start, size));
            }
        }

        // A triangle of a polygon's corners in the polygon's own winding.
        static int[] Oriented(int[] triangle, int start, int size)
        {
            int a = triangle[0] - start, b = triangle[1] - start, c = triangle[2] - start;
            return (b - a + size) % size < (c - a + size) % size ? triangle : new[] { triangle[0], triangle[2], triangle[1] };
        }

        /// <summary>
        /// How Unity's import cut each polygon of more than four corners into triangles: the import's
        /// triangles (<paramref name="triangleCorners"/>, FBX corners three by three) whose corners all
        /// belong to that polygon.
        /// </summary>
        internal static Func<int, IReadOnlyList<int[]>> UnityCut(FbxMesh mesh, int[] triangleCorners)
        {
            if (triangleCorners == null) return null;
            var topology = new FbxLayerChannels.Topology(mesh);
            var byPolygon = new Dictionary<int, List<int[]>>();
            for (int t = 0; t + 2 < triangleCorners.Length; t += 3)
            {
                int a = triangleCorners[t], b = triangleCorners[t + 1], c = triangleCorners[t + 2];
                if (a < 0 || b < 0 || c < 0 || a >= topology.CornerCount || b >= topology.CornerCount || c >= topology.CornerCount) continue;
                int p = topology.cornerPolygon[a];
                if (topology.polygonSizes[p] <= 4 || topology.cornerPolygon[b] != p || topology.cornerPolygon[c] != p) continue;
                if (!byPolygon.TryGetValue(p, out var list)) byPolygon[p] = list = new List<int[]>();
                list.Add(new[] { a, b, c });
            }
            // A cut is used only when it covers the polygon: n - 2 triangles.
            return p => byPolygon.TryGetValue(p, out var list) && list.Count == topology.polygonSizes[p] - 2 ? list : null;
        }

        /// <summary>The polygons on node material <paramref name="material"/>, in order; <paramref name="materials"/>: the mesh's, one a polygon.</summary>
        internal static List<int> PolygonsOfMaterial(int[] materials, int material)
        {
            var result = new List<int>();
            for (int p = 0; p < materials.Length; p++)
                if (materials[p] == material || (materials[p] < 0 && material == 0)) result.Add(p);
            return result;
        }

        /// <summary>The triangles the polygons make: a polygon of n corners makes n - 2.</summary>
        internal static int Triangles(FbxMesh mesh, IEnumerable<int> polygons)
            => polygons.Sum(p => Math.Max(0, mesh.GetPolygonSize(p) - 2));

        // Inside a ShareReads scope, the meshes read so far: a piece of one of them takes its topology and layers
        // from here instead of reading the whole mesh again (a split builds one mesh per element of one source).
        [ThreadStatic] static Dictionary<(FbxMesh mesh, bool shapeOnly), Read> shared;

        sealed class SharedScope : IDisposable
        {
            readonly Dictionary<(FbxMesh, bool), Read> outer = shared;
            SharedScope() { }
            internal static SharedScope Open(Dictionary<(FbxMesh, bool), Read> meshes)
            {
                var scope = new SharedScope();
                shared = meshes;
                return scope;
            }
            public void Dispose() => shared = outer;
        }

        /// <summary>
        /// While the scope lasts, each source mesh's topology and layers are read once for all the pieces taken from it.
        /// The source meshes must not change inside the scope.
        /// </summary>
        internal static IDisposable ShareReads() => new KeptReads().Share();

        /// <summary>
        /// What one <see cref="ShareReads"/> scope read, kept for the next: for a job that builds a mesh a step, since a
        /// scope left open between two steps would serve whatever else runs on the thread meanwhile. The source meshes
        /// must not change while it is used.
        /// </summary>
        internal sealed class KeptReads
        {
            readonly Dictionary<(FbxMesh, bool), Read> meshes = new Dictionary<(FbxMesh, bool), Read>();
            internal IDisposable Share() => SharedScope.Open(meshes);
        }

        static Read ReadPiece(Piece piece)
        {
            if (shared != null && shared.TryGetValue((piece.mesh, piece.shapeOnly), out var template))
                return Placed(new Read { piece = piece, topology = template.topology, polygonStart = template.polygonStart }, template);
            var read = new Read { piece = piece, topology = new FbxLayerChannels.Topology(piece.mesh) };
            int polygons = read.topology.polygonSizes.Length;
            read.polygonStart = new int[polygons];
            for (int p = 0, c = 0; p < polygons; c += read.topology.polygonSizes[p], p++) read.polygonStart[p] = c;
            read.polygons = piece.polygons != null ? piece.polygons.ToList() : Enumerable.Range(0, polygons).ToList();
            if (read.polygons.Any(p => p < 0 || p >= polygons)) throw new InvalidDataException($"'{piece.mesh.GetName()}' has no such polygon.");
            read.place = piece.place != null && !piece.place.IsIdentity() ? piece.place : null;
            read.mirrored = read.place != null && read.place.Determinant < 0;

            var mesh = piece.mesh;
            int uv = 0;
            for (int l = 0; l < mesh.GetLayerCount(); l++)
            {
                var layer = mesh.GetLayer(l);
                if (layer != null) uv = ReadLayer(read, layer, l, uv);
            }
            if (piece.shapeOnly)
                foreach (var key in read.elements.Keys.Where(k => k.kind == Kind.Uv || k.kind == Kind.Color).ToList())
                    read.elements.Remove(key);
            if (shared != null) shared[(piece.mesh, piece.shapeOnly)] = read;
            return read;
        }

        // A piece read from a mesh read before: the mesh's layers, the piece's own polygons and placement.
        static Read Placed(Read read, Read template)
        {
            foreach (var pair in template.elements) read.elements[pair.Key] = pair.Value;
            var piece = read.piece;
            int polygons = read.topology.polygonSizes.Length;
            read.polygons = piece.polygons != null ? piece.polygons.ToList() : Enumerable.Range(0, polygons).ToList();
            if (read.polygons.Any(p => p < 0 || p >= polygons)) throw new InvalidDataException($"'{piece.mesh.GetName()}' has no such polygon.");
            read.place = piece.place != null && !piece.place.IsIdentity() ? piece.place : null;
            read.mirrored = read.place != null && read.place.Determinant < 0;
            return read;
        }

        // A layer's elements; returns the next UV ordinal.
        static int ReadLayer(Read read, FbxLayer layer, int l, int uv)
        {
            AddVector(read, Kind.Normal, l, layer.GetNormals());
            AddVector(read, Kind.Tangent, l, layer.GetTangents());
            AddVector(read, Kind.Binormal, l, layer.GetBinormals());
            var colors = layer.GetVertexColors();
            if (colors != null)
            {
                var direct = colors.GetDirectArray();
                Add(read, Kind.Color, l, l, colors, colors.GetIndexArray(), direct.GetCount(),
                    i => { var v = direct.GetAt(i); return new[] { v.mRed, v.mGreen, v.mBlue, v.mAlpha }; });
            }
            // UV sets in the order Unity numbers them (layer, then texture type): the ordinal is the Unity channel.
            foreach (var type in FbxLayerChannels.UvTypes)
            {
                var set = layer.GetUVs(type);
                if (set == null) continue;
                var direct = set.GetDirectArray();
                var source = Add(read, Kind.Uv, uv++, l, set, set.GetIndexArray(), direct.GetCount(),
                    i => { var v = direct.GetAt(i); return new[] { v.X, v.Y }; });
                source.uvType = type;
            }
            return uv;
        }

        static void AddVector(Read read, Kind kind, int layer, FbxLayerElementTemplateFbxVector4 element)
        {
            if (element == null) return;
            var direct = element.GetDirectArray();
            Add(read, kind, layer, layer, element, element.GetIndexArray(), direct.GetCount(),
                i => { var v = direct.GetAt(i); return new[] { v.X, v.Y, v.Z, v.W }; });
        }

        static Source Add(Read read, Kind kind, int ordinal, int layer, FbxLayerElement element, FbxLayerElementArrayTemplateInt index,
            int directCount, Func<int, double[]> value)
        {
            var mapping = element.GetMappingMode();
            if (mapping != FbxLayerElement.EMappingMode.eByControlPoint && mapping != FbxLayerElement.EMappingMode.eByPolygonVertex
                && mapping != FbxLayerElement.EMappingMode.eByPolygon && mapping != FbxLayerElement.EMappingMode.eAllSame)
                throw new InvalidDataException($"'{read.piece.mesh.GetName()}': its {kind} element is mapped {mapping}, which the polygon copy cannot follow");
            var source = new Source
            {
                element = element, layer = layer, value = value,
                slots = FbxLayerChannels.DirectSlots(element, index, directCount, read.topology),
            };
            read.elements[(kind, ordinal)] = source;
            return source;
        }

        sealed class Layout
        {
            public readonly List<int> sizes, cornerPoint;
            public readonly List<(int piece, int corner)> cornerSource;
            public readonly List<(int piece, int polygon)> polygonSource;
            public readonly List<double[]> points;
            public readonly int[] polygonStart, cornerPolygon, pointCorner;

            public int PointCount => points.Count;

            public Layout(List<int> sizes, List<int> cornerPoint, List<(int, int)> cornerSource, List<(int, int)> polygonSource, List<double[]> points)
            {
                this.sizes = sizes; this.cornerPoint = cornerPoint; this.cornerSource = cornerSource; this.polygonSource = polygonSource; this.points = points;
                polygonStart = new int[sizes.Count];
                cornerPolygon = new int[cornerPoint.Count];
                for (int p = 0, c = 0; p < sizes.Count; p++)
                {
                    polygonStart[p] = c;
                    for (int k = 0; k < sizes[p]; k++) cornerPolygon[c++] = p;
                }
                pointCorner = Enumerable.Repeat(-1, points.Count).ToArray();
                for (int c = 0; c < cornerPoint.Count; c++)
                    if (pointCorner[cornerPoint[c]] < 0) pointCorner[cornerPoint[c]] = c;
            }
        }

        // One element of the new mesh. Its mapping is the pieces' own when they all agree (all by
        // control point, all by polygon, all per corner, or all one value that is the same), else
        // per corner; it is indexed when any piece's is. Indexed, each value of a piece's direct
        // array becomes one entry, shared by the corners that shared it (never joined by value).
        static void WriteElement(FbxMesh mesh, Kind kind, int ordinal, List<Read> reads, Layout layout)
        {
            var sources = reads.Select(r => r.elements.TryGetValue((kind, ordinal), out var s) ? s : null).ToList();
            var first = sources.First(s => s != null);
            var mapping = MappingOf(sources, reads, first);
            bool indexed = sources.Exists(s => s != null && s.Indexed);
            var corner = UnitCorner(mapping, layout, out int units);

            var (element, add) = Create(mesh, kind, ordinal, first, reads);
            element.SetMappingMode(mapping);
            element.SetReferenceMode(indexed ? FbxLayerElement.EReferenceMode.eIndexToDirect : FbxLayerElement.EReferenceMode.eDirect);
            var index = IndexArray(element);
            if (indexed) index.SetCount(units);
            var entries = new Dictionary<(int piece, long slot), int>();
            for (int u = 0; u < units; u++)
            {
                int c = corner(u);
                int piece = layout.cornerSource[c].piece;
                var value = ValueAt(kind, sources[piece], reads[piece], layout, c, out long slot);
                if (value == null)
                {
                    // A corner its indexed set does not cover stays uncovered.
                    index.SetAt(u, -1);
                    continue;
                }
                if (!indexed) { add(value); continue; }
                if (!entries.TryGetValue((piece, slot), out int at))
                {
                    at = add(value);
                    entries[(piece, slot)] = at;
                }
                index.SetAt(u, at);
            }
        }

        static FbxLayerElement.EMappingMode MappingOf(List<Source> sources, List<Read> reads, Source first)
        {
            var mapping = sources.Select(s => s?.Mapping).Distinct().Count() == 1 ? first.Mapping : FbxLayerElement.EMappingMode.eByPolygonVertex;
            return mapping == FbxLayerElement.EMappingMode.eAllSame && !SameEverywhere(sources, reads) ? FbxLayerElement.EMappingMode.eByPolygon : mapping;
        }

        // The corner standing for each unit of the mapping.
        static Func<int, int> UnitCorner(FbxLayerElement.EMappingMode mapping, Layout layout, out int units)
        {
            switch (mapping)
            {
                case FbxLayerElement.EMappingMode.eByControlPoint: units = layout.PointCount; return u => layout.pointCorner[u];
                case FbxLayerElement.EMappingMode.eByPolygon: units = layout.sizes.Count; return u => layout.polygonStart[u];
                case FbxLayerElement.EMappingMode.eAllSame: units = 1; return u => 0;
                default: units = layout.cornerPoint.Count; return u => u;
            }
        }

        // A corner's value and the slot it shares an entry by; null where the piece's indexed set
        // leaves the corner uncovered. A piece without the element gives a neutral value, one per
        // piece (a normal per polygon).
        static double[] ValueAt(Kind kind, Source source, Read read, Layout layout, int c, out long slot)
        {
            if (source == null)
            {
                slot = kind == Kind.Normal ? -2 - (long)layout.cornerPolygon[c] : -2;
                return Neutral(kind, layout, layout.points, layout.cornerPolygon[c]);
            }
            slot = source.slots[layout.cornerSource[c].corner];
            if (slot == FbxLayerChannels.NoValue) return null;
            var value = source.value((int)slot);
            Place(kind, read.place, value);
            return value;
        }

        static bool SameEverywhere(List<Source> sources, List<Read> reads)
        {
            if (sources.Contains(null)) return false;
            double[] value = null;
            for (int i = 0; i < sources.Count; i++)
            {
                if (sources[i].slots.Length == 0) continue;
                int slot = sources[i].slots[0];
                if (slot == FbxLayerChannels.NoValue) return false;
                var v = sources[i].value(slot);
                Place(KindOf(sources[i]), reads[i].place, v);
                if (value == null) value = v;
                else if (!new FbxLayerChannels.ValueKey(value).Equals(new FbxLayerChannels.ValueKey(v))) return false;
            }
            return true;
        }

        static Kind KindOf(Source source)
            => source.element is FbxLayerElementNormal ? Kind.Normal : source.element is FbxLayerElementTangent ? Kind.Tangent
             : source.element is FbxLayerElementBinormal ? Kind.Binormal : source.element is FbxLayerElementVertexColor ? Kind.Color : Kind.Uv;

        // A value moved with its piece: a normal by the inverse transpose, a tangent frame by the map; others as they are.
        static void Place(Kind kind, Affine place, double[] value)
        {
            if (place == null) return;
            if (kind == Kind.Normal) place.Normal(value);
            else if (kind == Kind.Tangent || kind == Kind.Binormal) place.Direction(value);
        }

        static double[] Neutral(Kind kind, Layout layout, List<double[]> points, int polygon)
        {
            switch (kind)
            {
                case Kind.Uv: return new double[] { 0, 0 };
                case Kind.Color: return new double[] { 1, 1, 1, 1 };
                default:
                {
                    // Newell's normal of the polygon in the new mesh.
                    double x = 0, y = 0, z = 0;
                    int start = layout.polygonStart[polygon], size = layout.sizes[polygon];
                    for (int k = 0; k < size; k++)
                    {
                        var a = points[layout.cornerPoint[start + k]];
                        var b = points[layout.cornerPoint[start + (k + 1) % size]];
                        x += (a[1] - b[1]) * (a[2] + b[2]);
                        y += (a[2] - b[2]) * (a[0] + b[0]);
                        z += (a[0] - b[0]) * (a[1] + b[1]);
                    }
                    double length = Math.Sqrt(x * x + y * y + z * z);
                    return length > 0 ? new[] { x / length, y / length, z / length, 0 } : new double[] { 0, 0, 1, 0 };
                }
            }
        }

        // The new mesh's element of that kind, on the layer (and UV texture type) the first piece
        // holding it has, or for a UV set only later pieces have, on the layer after the last UV
        // set so far (Unity numbers sets by layer, then type: the channel stays the same).
        static (FbxLayerElement element, Func<double[], int> add) Create(FbxMesh mesh, Kind kind, int ordinal, Source first, List<Read> reads)
        {
            switch (kind)
            {
                case Kind.Normal:
                {
                    var e = FbxLayerElementNormal.Create(mesh, "Normals");
                    FbxLayerChannels.Layer(mesh, first.layer).SetNormals(e);
                    var direct = e.GetDirectArray();
                    return (e, v => direct.Add(new FbxVector4(v[0], v[1], v[2], v[3])));
                }
                case Kind.Tangent:
                {
                    var e = FbxLayerElementTangent.Create(mesh, "Tangents");
                    FbxLayerChannels.Layer(mesh, first.layer).SetTangents(e);
                    var direct = e.GetDirectArray();
                    return (e, v => direct.Add(new FbxVector4(v[0], v[1], v[2], v[3])));
                }
                case Kind.Binormal:
                {
                    var e = FbxLayerElementBinormal.Create(mesh, "Binormals");
                    FbxLayerChannels.Layer(mesh, first.layer).SetBinormals(e);
                    var direct = e.GetDirectArray();
                    return (e, v => direct.Add(new FbxVector4(v[0], v[1], v[2], v[3])));
                }
                case Kind.Color:
                {
                    var e = FbxLayerElementVertexColor.Create(mesh, "VertexColors");
                    FbxLayerChannels.Layer(mesh, first.layer).SetVertexColors(e);
                    var direct = e.GetDirectArray();
                    return (e, v => direct.Add(new FbxColor(v[0], v[1], v[2], v[3])));
                }
                default:
                {
                    int owner = reads.FindIndex(r => r.elements.ContainsKey((Kind.Uv, ordinal)));
                    var names = reads[owner].piece.uvNames;
                    string name = names != null && ordinal < names.Count && !string.IsNullOrEmpty(names[ordinal]) ? names[ordinal] : "UVChannel_" + (ordinal + 1);
                    var e = FbxLayerElementUV.Create(mesh, name);
                    if (owner == 0) FbxLayerChannels.Layer(mesh, first.layer).SetUVs(e, first.uvType);
                    else FbxLayerChannels.Layer(mesh, LastUvLayer(mesh) + 1).SetUVs(e, FbxLayerElement.EType.eTextureDiffuse);
                    var direct = e.GetDirectArray();
                    return (e, v => direct.Add(new FbxVector2(v[0], v[1])));
                }
            }
        }

        static int LastUvLayer(FbxMesh mesh)
        {
            int last = -1;
            for (int l = 0; l < mesh.GetLayerCount(); l++)
            {
                var layer = mesh.GetLayer(l);
                if (layer != null && FbxLayerChannels.UvTypes.Any(t => layer.GetUVs(t) != null)) last = l;
            }
            return last;
        }

        static FbxLayerElementArrayTemplateInt IndexArray(FbxLayerElement element)
        {
            switch (element)
            {
                case FbxLayerElementTemplateFbxVector4 vectors: return vectors.GetIndexArray();
                case FbxLayerElementVertexColor colors: return colors.GetIndexArray();
                case FbxLayerElementUV uvs: return uvs.GetIndexArray();
                default: throw new InvalidOperationException(element.GetType().Name);
            }
        }
    }
}
#endif
