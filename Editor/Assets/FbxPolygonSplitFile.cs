// Surgical topology edits in an SDK-written binary scratch document. Opaque properties,
// connections, deformers and unsupported layers are copied verbatim. Only indexed data
// affected by the local polygon split is remapped; an unsupported mapping fails closed.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace SashaRX.MeshLab
{
    internal sealed class FbxUvPointSplit
    {
        internal int[] sources, corners;
    }

    internal static partial class FbxPolygonSplitFile
    {
        const string IndexName = "Index";
        const string SmoothingLayerName = "LayerElementSmoothing";
        const string PolygonIndexName = "PolygonVertexIndex";
        const string EdgesName = "Edges";
        const string MappingTypeName = "MappingInformationType";
        const string ByEdgeMapping = "ByEdge";
        const string DirectReference = "Direct";
        const string ReferenceTypeName = "ReferenceInformationType";
        const string LayerElementPrefix = "LayerElement";
        const string IndexToDirectReference = "IndexToDirect";

        sealed class Node
        {
            public string name;
            public readonly List<byte[]> properties = new List<byte[]>();
            public readonly List<Node> children = new List<Node>();
            public bool terminated;
            public HashSet<(long child, long parent)> parentConnections;
            public Node Child(string key) => children.SingleOrDefault(n => n.name == key);
            public string Text => properties.Count == 1 && properties[0][0] == 'S'
                ? Encoding.UTF8.GetString(properties[0], 5, BitConverter.ToInt32(properties[0], 1)) : null;
        }

        public static void Apply(string path, IReadOnlyDictionary<string, FbxPolygonSplit> plans)
            => Rewrite(path, (objects, meshes) => {
                foreach (var pair in plans) Split(meshes(pair.Key), pair.Value);
            });

        internal static void ApplyUvPoints(string path, IReadOnlyDictionary<string, FbxUvPointSplit> plans)
            => Rewrite(path, (objects, meshes) => {
                foreach (var pair in plans) SplitPoints(objects, meshes(pair.Key), pair.Value);
            });

        /// <summary>
        /// Gives each named mesh without smoothing an edge smoothing layer that follows its
        /// normals: an edge is smooth when each of its two ends keeps one normal across the
        /// polygons that share it. A mesh written whole from Unity's triangles carries normals
        /// but no smoothing, and a DCC needs smoothing to keep its hard edges once it is edited.
        /// </summary>
        internal static void ApplyNormalSmoothing(string path, IReadOnlyDictionary<string, bool> meshes)
            => Rewrite(path, (objects, find) => {
                foreach (var name in meshes.Keys) SmoothFromNormals(find(name));
            });

        static void SmoothFromNormals(Node mesh)
        {
            if (mesh.children.Any(n => n.name == SmoothingLayerName)) return;
            var polygonNode = mesh.Child(PolygonIndexName);
            var normalLayer = mesh.children.FirstOrDefault(n => n.name == "LayerElementNormal");
            var layer = mesh.children.FirstOrDefault(n => n.name == "Layer" && n.properties.Count > 0 && n.properties[0][0] == 'I'
                && BitConverter.ToInt32(n.properties[0], 1) == 0);
            if (polygonNode == null || normalLayer == null || layer == null) return;
            var (points, next, _) = ReadPolygons(polygonNode);
            var normals = CornerNormals(normalLayer, points);
            if (normals == null) return;

            var edgesNode = mesh.Child(EdgesName);
            int[] edges;
            if (edgesNode != null) edges = IntArray(edgesNode);
            else
            {
                var seen = new HashSet<(int, int)>(); var first = new List<int>();
                for (int c = 0; c < points.Length; ++c) if (seen.Add(Edge(points[c], points[next[c]]))) first.Add(c);
                edges = first.ToArray();
                edgesNode = new Node { name = EdgesName }; edgesNode.properties.Add(IntsProperty(edges));
                mesh.children.Insert(mesh.children.IndexOf(polygonNode) + 1, edgesNode);
            }
            var sides = new Dictionary<(int, int), List<int>>();
            for (int c = 0; c < points.Length; ++c)
            {
                var key = Edge(points[c], points[next[c]]);
                if (!sides.TryGetValue(key, out var corners)) sides[key] = corners = new List<int>(2);
                corners.Add(c);
            }
            var smoothing = new int[edges.Length];
            for (int e = 0; e < edges.Length; ++e)
            {
                int c = edges[e];
                if (c < 0 || c >= points.Length) throw new IOException("FBX has an invalid edge index.");
                var key = Edge(points[c], points[next[c]]);
                smoothing[e] = KeepsNormals(sides[key], key.Item1, points, next, normals)
                    && KeepsNormals(sides[key], key.Item2, points, next, normals) ? 1 : 0;
            }

            var element = Parent(SmoothingLayerName, IntProperty(0),
                Leaf("Version", IntProperty(102)), Leaf("Name", StringProperty("")),
                Leaf(MappingTypeName, StringProperty(ByEdgeMapping)),
                Leaf(ReferenceTypeName, StringProperty(DirectReference)),
                Leaf("Smoothing", IntsProperty(smoothing)));
            int lastElement = mesh.children.FindLastIndex(n => n.name.StartsWith(LayerElementPrefix, StringComparison.Ordinal));
            mesh.children.Insert(lastElement + 1, element);
            layer.children.Add(Parent(LayerElementPrefix, null,
                Leaf("Type", StringProperty(SmoothingLayerName)), Leaf("TypedIndex", IntProperty(0))));
        }

        // Whether every polygon sharing the edge has the same normal at its end `point`.
        static bool KeepsNormals(List<int> corners, int point, int[] points, int[] next, double[] normals)
        {
            int first = -1;
            foreach (int c in corners)
            {
                int at = points[c] == point ? c : next[c];
                if (first < 0) first = at;
                else if (!SameNormal(normals, first, at)) return false;
            }
            return true;
        }

        static bool SameNormal(double[] normals, int a, int b)
        {
            double ax = normals[a * 3], ay = normals[a * 3 + 1], az = normals[a * 3 + 2];
            double bx = normals[b * 3], by = normals[b * 3 + 1], bz = normals[b * 3 + 2];
            double la = Math.Sqrt(ax * ax + ay * ay + az * az), lb = Math.Sqrt(bx * bx + by * by + bz * bz);
            // A missing normal has no direction to disagree with.
            if (!(la > 1e-12) || !(lb > 1e-12)) return true;
            return (ax * bx + ay * by + az * bz) / (la * lb) > 1 - 1e-6;
        }

        // xyz per corner, or null when the layer's mapping does not give one.
        static double[] CornerNormals(Node layer, int[] points)
        {
            string mapping = layer.Child(MappingTypeName)?.Text;
            string reference = layer.Child(ReferenceTypeName)?.Text;
            var data = layer.Child("Normals");
            if (data == null || !IsArray(data)) return null;
            var values = Doubles(data);
            int[] index = null;
            if (reference == IndexToDirectReference || reference == IndexName)
            {
                var indexNode = layer.Child("NormalsIndex");
                if (indexNode == null) return null;
                index = IntArray(indexNode);
            }
            else if (reference != DirectReference) return null;
            bool perCorner = mapping == "ByPolygonVertex";
            if (!perCorner && mapping != "ByVertice" && mapping != "ByControlPoint") return null;
            var result = new double[points.Length * 3];
            for (int c = 0; c < points.Length; ++c)
            {
                int item = perCorner ? c : points[c];
                if (index != null) item = item < index.Length ? index[item] : -1;
                if (item < 0 || item * 3 + 2 >= values.Length) return null;
                Array.Copy(values, item * 3, result, c * 3, 3);
            }
            return result;
        }

        static double[] Doubles(Node node)
        {
            char type = (char)node.properties[0][0];
            byte[] bytes = ArrayData(node.properties[0]);
            if (type == 'd') { var d = new double[bytes.Length / 8]; Buffer.BlockCopy(bytes, 0, d, 0, bytes.Length); return d; }
            if (type == 'f') { var f = new float[bytes.Length / 4]; Buffer.BlockCopy(bytes, 0, f, 0, bytes.Length); return Array.ConvertAll(f, v => (double)v); }
            throw new IOException("FBX normals are not a floating-point array.");
        }

        static Node Leaf(string name, byte[] property)
        {
            var node = new Node { name = name }; node.properties.Add(property); return node;
        }

        static Node Parent(string name, byte[] property, params Node[] children)
        {
            var node = new Node { name = name, terminated = true };
            if (property != null) node.properties.Add(property);
            node.children.AddRange(children);
            return node;
        }

        static byte[] IntProperty(int value)
        {
            var bytes = new byte[5]; bytes[0] = (byte)'I'; Buffer.BlockCopy(BitConverter.GetBytes(value), 0, bytes, 1, 4); return bytes;
        }

        static byte[] StringProperty(string value)
        {
            byte[] text = Encoding.UTF8.GetBytes(value);
            var bytes = new byte[5 + text.Length]; bytes[0] = (byte)'S';
            Buffer.BlockCopy(BitConverter.GetBytes(text.Length), 0, bytes, 1, 4); Buffer.BlockCopy(text, 0, bytes, 5, text.Length);
            return bytes;
        }

        static byte[] IntsProperty(int[] values)
        {
            var bytes = new byte[values.Length * 4]; Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            return ArrayProperty('i', bytes);
        }

        /// <summary>The named mesh's edge smoothing in a binary file, by control-point pair; null when it has none.</summary>
        internal static Dictionary<(int, int), int> ReadEdgeSmoothing(string path, string meshName)
        {
            var (_, _, roots, _) = Parse(path);
            var mesh = roots.Single(n => n.name == "Objects").children.Single(n => n.name == "Geometry"
                && n.properties.Count >= 3 && GeometryName(n.properties[1]) == meshName);
            var layer = mesh.children.FirstOrDefault(n => n.name == SmoothingLayerName);
            if (layer == null || layer.Child(MappingTypeName)?.Text != ByEdgeMapping) return null;
            var (points, next, _) = ReadPolygons(mesh.Child(PolygonIndexName));
            var edges = IntArray(mesh.Child(EdgesName));
            var values = IntArray(layer.Child("Smoothing"));
            var result = new Dictionary<(int, int), int>();
            for (int e = 0; e < edges.Length; ++e) result[Edge(points[edges[e]], points[next[edges[e]]])] = values[e];
            return result;
        }

        static (byte[] file, bool wide, List<Node> roots, int end) Parse(string path)
        {
            byte[] file = File.ReadAllBytes(path);
            if (file.Length < 27 || Encoding.ASCII.GetString(file, 0, 18) != "Kaydara FBX Binary")
                throw new IOException("FBX polygon split requires a binary scratch document.");
            bool wide = BitConverter.ToUInt32(file, 23) >= 7500;
            int position = 27;
            var roots = ReadNodes(file, ref position, file.Length, wide);
            return (file, wide, roots, position);
        }

        static void Rewrite(string path, Action<Node, Func<string, Node>> edit)
        {
            var (file, wide, roots, position) = Parse(path);
            var objects = roots.Single(n => n.name == "Objects");
            objects.parentConnections = roots.Single(n => n.name == "Connections").children
                .Where(n => n.name == "C" && n.properties.Count >= 3 && StringValue(n.properties[0]) == "OO")
                .Select(n => (BitConverter.ToInt64(n.properties[1],1), BitConverter.ToInt64(n.properties[2],1))).ToHashSet();
            Node Mesh(string name) {
                var meshes = objects.children.Where(n => n.name == "Geometry" && n.properties.Count >= 3
                    && StringValue(n.properties[2]) == "Mesh" && GeometryName(n.properties[1]) == name).ToArray();
                if (meshes.Length != 1) throw new InvalidOperationException($"FBX split cannot uniquely find '{name}'.");
                return meshes[0];
            }
            edit(objects, Mesh);
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(file, 0, 27);
            foreach (var root in roots) WriteNode(writer, root, wide);
            writer.Write(file, position, file.Length - position);
            File.WriteAllBytes(path, stream.ToArray());
        }

        static string StringValue(byte[] property) => property[0] == 'S'
            ? Encoding.UTF8.GetString(property, 5, BitConverter.ToInt32(property, 1)) : null;

        static string GeometryName(byte[] property)
        {
            string name = StringValue(property);
            int separator = name?.IndexOf("\0\u0001", StringComparison.Ordinal) ?? -1;
            return separator >= 0 ? name.Substring(0, separator) : name;
        }

        static void SplitPoints(Node objects, Node mesh, FbxUvPointSplit plan)
        {
            var vertices = mesh.Child("Vertices") ?? throw new IOException("FBX has no control points.");
            int oldCount = BitConverter.ToInt32(vertices.properties[0], 1)/3;
            RemapArray(vertices, plan.sources, oldCount, false);
            var polygons = mesh.Child(PolygonIndexName);
            var original = IntArray(polygons);
            if (original.Length != plan.corners.Length) throw new IOException("FBX UV point split changed the polygon count.");
            SetInts(polygons, original.Select((v,c) => v < 0 ? ~plan.corners[c] : plan.corners[c]).ToArray());
            SplitPointEdges(mesh, original, plan.corners);
            foreach (var layer in mesh.children.Where(n => n.name.StartsWith(LayerElementPrefix, StringComparison.Ordinal)))
                SplitPointLayer(layer, plan.sources, oldCount);
            SplitPointBindings(objects, BitConverter.ToInt64(mesh.properties[0], 1), plan, oldCount);
        }

        /// <summary>
        /// Joins, in each named mesh, the control points at one position (within the Weld's
        /// tolerance) whose per-point values agree: Unity's import (welding off) keeps vertices
        /// apart only across separate points, so a Weld's merged vertices need their points joined.
        /// Polygons, their corners and every per-corner layer stay as they are, so the import
        /// still splits a joined point where its corners' UVs or normals differ. The points, the
        /// per-point layers and the edge table follow the joined points. Two sides the join makes
        /// one keep both edge values only if they agree; otherwise the mesh keeps its points, or,
        /// with <paramref name="mergeEdges"/>, the side takes the hard edge and the larger crease.
        /// A mesh with clusters or shapes on its points is refused; one with a layer this cannot
        /// compare is left as it is. Two points of one polygon (a polygon without area) stay
        /// apart, as the polygon would lose a side; the mesh's other points are joined.
        /// Returns the points joined, and those of each mesh in <paramref name="joinedByMesh"/>.
        /// </summary>
        internal static int ApplyPointJoins(string path, IEnumerable<string> meshNames, bool mergeEdges = false,
            IDictionary<string, int> joinedByMesh = null, IReadOnlyDictionary<string, double> fileUnitsPerUnityUnit = null)
        {
            int joined = 0;
            Rewrite(path, (objects, meshes) => {
                foreach (string name in meshNames)
                {
                    double units = 1;
                    if (fileUnitsPerUnityUnit != null && fileUnitsPerUnityUnit.TryGetValue(name, out double given)) units = given;
                    int points = JoinPoints(objects, meshes(name), mergeEdges, JoinReach(units));
                    if (joinedByMesh != null) joinedByMesh[name] = points;
                    joined += points;
                }
            });
            return joined;
        }

        /// <summary>
        /// The Weld's position tolerance in the file's own units. The Weld compares positions in
        /// Unity's units; a file in centimetres holds the same two points a hundred times
        /// farther apart, and its floats cannot even tell 1e-6 apart at that size. Never less
        /// than the tolerance itself: a file in Unity's units, or of an unknown unit, joins as before.
        /// </summary>
        internal static float JoinReach(double fileUnitsPerUnityUnit)
            => double.IsNaN(fileUnitsPerUnityUnit) || double.IsInfinity(fileUnitsPerUnityUnit) || fileUnitsPerUnityUnit <= 1
                ? JoinPositionTolerance
                : (float)(JoinPositionTolerance * fileUnitsPerUnityUnit);

        static int JoinPoints(Node objects, Node mesh, bool mergeEdges, float reach)
        {
            long meshId = BitConverter.ToInt64(mesh.properties[0], 1);
            if (BoundPointNodes(objects, meshId).Any())
                throw new IOException("FBX mesh has deformers on its points; a Weld cannot join them in the file.");
            var vertices = mesh.Child("Vertices") ?? throw new IOException("FBX has no control points.");
            var polygonNode = mesh.Child(PolygonIndexName) ?? throw new IOException("FBX has no polygon indices.");
            var positions = Floats(vertices);
            if (positions == null || positions.Length % 3 != 0) return 0;
            int pointCount = positions.Length / 3;
            var encoded = IntArray(polygonNode);
            var (points, next, _) = ReadPolygons(polygonNode);
            var layers = JoinLayers(mesh, pointCount);
            if (layers == null) return 0;
            var target = JoinTargets(positions, layers, points, next, pointCount, reach, out int[] sources);
            if (sources.Length == pointCount) return 0;
            var edgeJoin = PlanEdgeJoin(mesh, points, next, target);
            var mergedEdgeLayers = EdgeLayersToMerge(mesh, edgeJoin, mergeEdges);
            if (mergedEdgeLayers == null) return 0;
            foreach (var layer in mergedEdgeLayers) MergeEdgeValues(layer, edgeJoin);

            RemapArray(vertices, sources, pointCount, false);
            SetInts(polygonNode, encoded.Select(v => v < 0 ? ~target[~v] : target[v]).ToArray());
            JoinPointEdges(mesh, edgeJoin, points.Length);
            foreach (var layer in mesh.children.Where(n => n.name.StartsWith(LayerElementPrefix, StringComparison.Ordinal)))
                SplitPointLayer(layer, sources, pointCount);
            return pointCount - sources.Length;
        }

        // The per-point and per-corner layers a vertex is compared by; null if one cannot be read.
        static List<JoinLayer> JoinLayers(Node mesh, int pointCount)
        {
            var layers = new List<JoinLayer>();
            foreach (var layer in mesh.children.Where(n => n.name.StartsWith(LayerElementPrefix, StringComparison.Ordinal)))
            {
                // Per-corner values stay on their corners, so the import splits joined points where
                // they differ: a Weld's UVs and normals come back as the channels write them. Only a
                // per-point value is lost by a join, so only those keep points apart.
                string mapping = layer.Child(MappingTypeName)?.Text;
                if (mapping != "ByVertice" && mapping != "ByControlPoint") continue;
                if (!TryJoinLayers(layer, true, pointCount, layers)) return null;
            }
            return layers;
        }

        static readonly (long, long, long)[] JoinNeighbours = Enumerable.Range(0, 27)
            .Select(i => ((long)(i % 3 - 1), (long)(i / 3 % 3 - 1), (long)(i / 9 - 1))).ToArray();

        // A point joins the first earlier point it matches within the Weld's tolerances, and only
        // a point that joined none is matched against: as in the Weld itself, a chain of nearby
        // points does not carry a join past the tolerance. Kept points are bucketed on a grid
        // wider than the position tolerance. Points no corner uses stay as they are, and so does
        // a point whose join would put a point twice in a polygon. Returns each point's new
        // index; sources lists the old point each new one keeps.
        static int[] JoinTargets(float[] positions, List<JoinLayer> layers, int[] points, int[] next, int pointCount, float reach, out int[] sources)
        {
            var joinable = new bool[pointCount];
            foreach (int point in points) joinable[point] = true;
            while (true)
            {
                var target = JoinTargets(positions, layers, joinable, pointCount, reach, out sources);
                if (!KeepApartPointsOfOnePolygon(points, next, target, joinable)) return target;
            }
        }

        static int[] JoinTargets(float[] positions, List<JoinLayer> layers, bool[] joinable, int pointCount, float reach, out int[] sources)
        {
            var cells = new Dictionary<(long, long, long), List<int>>();
            var target = new int[pointCount];
            var kept = new List<int>();
            for (int point = 0; point < pointCount; ++point)
            {
                int match = joinable[point] ? KeptMatch(positions, layers, cells, point, reach) : -1;
                if (match >= 0) { target[point] = target[match]; continue; }
                target[point] = kept.Count;
                kept.Add(point);
                if (!joinable[point]) continue;
                var cell = JoinCell(positions, point, reach);
                if (!cells.TryGetValue(cell, out var list))
                {
                    list = new List<int>();
                    cells.Add(cell, list);
                }
                list.Add(point);
            }
            sources = kept.ToArray();
            return target;
        }

        // Takes out of the join the later of two points of one polygon the join would make one.
        // A point the file itself has twice in a polygon is the file's own. True if any was taken out.
        static bool KeepApartPointsOfOnePolygon(int[] points, int[] next, int[] target, bool[] joinable)
        {
            bool any = false;
            for (int c = 0; c < points.Length; ++c)
                for (int d = next[c]; d != c; d = next[d])
                {
                    if (points[d] == points[c] || target[points[d]] != target[points[c]]) continue;
                    int later = Math.Max(points[c], points[d]);
                    any |= joinable[later];
                    joinable[later] = false;
                }
            return any;
        }

        // The first kept point (lowest index) the point matches, or -1.
        static int KeptMatch(float[] positions, List<JoinLayer> layers, Dictionary<(long, long, long), List<int>> cells, int point, float reach)
        {
            var (x, y, z) = JoinCell(positions, point, reach);
            int match = -1;
            foreach (var (dx, dy, dz) in JoinNeighbours)
            {
                if (!cells.TryGetValue((x + dx, y + dy, z + dz), out var others)) continue;
                foreach (int other in others)
                    if ((match < 0 || other < match) && SameVertex(positions, layers, other, point, reach)) match = other;
            }
            return match;
        }

        // One layer's values, compared corner by corner (or point by point) within its tolerance.
        sealed class JoinLayer
        {
            internal bool perPoint;
            internal double[] values;
            internal int arity;
            internal int[] index;
            internal float tolerance;

            int Item(int slot)
            {
                int item = slot;
                if (index != null) item = slot < index.Length ? index[slot] : -1;
                return item < 0 || (item + 1) * arity > values.Length ? -1 : item;
            }

            internal bool Same(int slotA, int slotB)
            {
                int a = Item(slotA), b = Item(slotB);
                if (a < 0 || b < 0) return false;
                for (int k = 0; k < arity; ++k)
                    if (Math.Abs(values[a * arity + k] - values[b * arity + k]) > tolerance) return false;
                return true;
            }
        }

        // The Weld's tolerances (Uv0Analyzer): position and UVs 1e-6, normals, tangents and colours 1e-4.
        const float JoinPositionTolerance = 1e-6f;
        const float JoinUvTolerance = 1e-6f;
        const float JoinValueTolerance = 1e-4f;
        // The grid cell is a hundred reaches wide: points within reach are in neighbouring cells.
        const float JoinCellsPerReach = 100f;

        static (long, long, long) JoinCell(float[] positions, int point, float reach)
            => ((long)Math.Floor(positions[point * 3] / (reach * JoinCellsPerReach)),
                (long)Math.Floor(positions[point * 3 + 1] / (reach * JoinCellsPerReach)),
                (long)Math.Floor(positions[point * 3 + 2] / (reach * JoinCellsPerReach)));

        static bool SameVertex(float[] positions, List<JoinLayer> layers, int pointA, int pointB, float reach)
        {
            for (int k = 0; k < 3; ++k)
                if (Math.Abs(positions[pointA * 3 + k] - positions[pointB * 3 + k]) > reach) return false;
            return layers.All(layer => layer.Same(pointA, pointB));
        }

        static bool TryJoinLayers(Node layer, bool perPoint, int slots, List<JoinLayer> output)
        {
            string reference = layer.Child(ReferenceTypeName)?.Text;
            bool indexed = reference == IndexToDirectReference || reference == IndexName;
            if (!indexed && reference != DirectReference) return false;
            var arrays = LayerArrays(layer).ToList();
            var indexArray = indexed ? arrays.FirstOrDefault(IsIndexArray) : null;
            if (indexed && indexArray == null) return false;
            int[] index = indexArray != null ? IntArray(indexArray) : null;
            if (index != null && index.Length != slots) return false;
            foreach (var data in arrays.Where(a => !IsIndexArray(a)))
            {
                var values = LayerValues(data);
                if (values == null) return false;
                int arity = index != null ? ValueArity(data.name) : DirectArity(values.Length, slots);
                if (arity <= 0) return false;
                float tolerance = layer.name == "LayerElementUV" ? JoinUvTolerance : JoinValueTolerance;
                output.Add(new JoinLayer { perPoint = perPoint, values = values, arity = arity, index = index, tolerance = tolerance });
            }
            return true;
        }

        // Values per slot of a direct array: its length over the slots, 0 if it does not divide.
        static int DirectArity(int length, int slots) => slots > 0 && length % slots == 0 ? length / slots : 0;

        static bool IsIndexArray(Node data) => data.name.EndsWith(IndexName, StringComparison.Ordinal) || data.name.EndsWith("Indices", StringComparison.Ordinal);

        // Values per item of an indexed layer's direct array, by its name.
        static int ValueArity(string name)
        {
            if (name.EndsWith("W", StringComparison.Ordinal)) return 1;
            switch (name)
            {
                case "UV": return 2;
                case "Colors": return 4;
                case "Normals": case "Tangents": case "Binormals": return 3;
                default: return 0;
            }
        }

        // A numeric array as floats (Unity compares vertices in float); null for other types.
        static float[] Floats(Node node)
        {
            if (!IsArray(node)) return null;
            char type = (char)node.properties[0][0];
            byte[] bytes = ArrayData(node.properties[0]);
            switch (type)
            {
                case 'f': { var f = new float[bytes.Length / 4]; Buffer.BlockCopy(bytes, 0, f, 0, bytes.Length); return f; }
                case 'd': { var d = new double[bytes.Length / 8]; Buffer.BlockCopy(bytes, 0, d, 0, bytes.Length); return Array.ConvertAll(d, v => (float)v); }
                case 'i': { var i = new int[bytes.Length / 4]; Buffer.BlockCopy(bytes, 0, i, 0, bytes.Length); return Array.ConvertAll(i, v => (float)v); }
                default: return null;
            }
        }

        // A layer's values for comparison: reals as the floats Unity compares, integers exact
        // (a float holds them only up to 2^24, past which different values would look the same).
        static double[] LayerValues(Node node)
        {
            if (IsArray(node) && (char)node.properties[0][0] == 'i') return Array.ConvertAll(IntArray(node), v => (double)v);
            // A flag per item (edge visibility is an array of bytes).
            if (IsArray(node) && "bc".IndexOf((char)node.properties[0][0]) >= 0)
                return Array.ConvertAll(ArrayData(node.properties[0]), v => (double)v);
            var floats = Floats(node);
            return floats == null ? null : Array.ConvertAll(floats, v => (double)v);
        }

        // The edge table after a join: the entries kept, the old entry each came from, and for
        // each entry dropped (a side two joined points made one) the kept entry of that side.
        sealed class EdgeJoin
        {
            internal Node edgesNode;
            internal int oldCount;
            internal readonly List<int> edges = new List<int>();
            internal readonly List<int> sources = new List<int>();
            internal readonly List<(int dropped, int kept)> merged = new List<(int, int)>();
        }

        static Node[] EdgeLayers(Node mesh) => mesh.children.Where(n => n.name.StartsWith(LayerElementPrefix, StringComparison.Ordinal)
            && n.Child(MappingTypeName)?.Text == ByEdgeMapping).ToArray();

        // The edge table keeps its first entry for each side; a side two joined points made one
        // drops its later entries. A side the file lists more than once keeps its entries.
        static EdgeJoin PlanEdgeJoin(Node mesh, int[] points, int[] next, int[] target)
        {
            var edgesNode = mesh.Child(EdgesName);
            if (edgesNode == null)
            {
                if (EdgeLayers(mesh).Length > 0) throw new IOException("FBX edge-mapped data has no edge table.");
                return null;
            }
            var oldEdges = IntArray(edgesNode);
            var join = new EdgeJoin { edgesNode = edgesNode, oldCount = oldEdges.Length };
            var listed = new HashSet<(int, int)>();
            var keptBySide = new Dictionary<(int, int), int>();
            for (int e = 0; e < oldEdges.Length; ++e)
            {
                int c = oldEdges[e];
                if (c < 0 || c >= points.Length) throw new IOException("FBX has an invalid edge index.");
                bool repeat = !listed.Add(Edge(points[c], points[next[c]]));
                var side = Edge(target[points[c]], target[points[next[c]]]);
                if (!repeat && keptBySide.TryGetValue(side, out int kept))
                {
                    join.merged.Add((e, kept));
                    continue;
                }
                keptBySide.TryAdd(side, e);
                join.edges.Add(c); join.sources.Add(e);
            }
            return join;
        }

        // The edge-mapped layers (smoothing, crease, visibility) whose values differ between two
        // sides the join makes one. Strict, any such layer but visibility keeps the points apart (null); merging,
        // they are listed for MergeEdgeValues, and null only for a layer that cannot be merged.
        static List<Node> EdgeLayersToMerge(Node mesh, EdgeJoin join, bool merge)
        {
            var differing = new List<Node>();
            if (join == null || join.merged.Count == 0) return differing;
            foreach (var layer in EdgeLayers(mesh))
            {
                var values = new List<JoinLayer>();
                if (!TryJoinLayers(layer, false, join.oldCount, values)) return null;
                if (!join.merged.Any(m => values.Any(v => !v.Same(m.dropped, m.kept)))) continue;
                // Edge visibility is a DCC's display flag (a quad's hidden diagonal): it never
                // keeps points apart, the side stays visible if either was.
                bool mergeable = merge || layer.name == "LayerElementVisibility";
                if (!mergeable || !CanMergeEdgeValues(layer, join.oldCount)) return null;
                differing.Add(layer);
            }
            return differing;
        }

        static bool CanMergeEdgeValues(Node layer, int edgeCount)
            => layer.Child(ReferenceTypeName)?.Text == DirectReference
            && LayerArrays(layer).All(a => "idfbc".IndexOf((char)a.properties[0][0]) >= 0
                && BitConverter.ToInt32(a.properties[0], 1) == edgeCount);

        // The side kept takes both sides' value: a hard edge wins (smoothing 0), and of a crease,
        // a visibility or another edge value, the larger.
        static void MergeEdgeValues(Node layer, EdgeJoin join)
        {
            bool smoothing = layer.name == "LayerElementSmoothing";
            foreach (var data in LayerArrays(layer))
            {
                char type = (char)data.properties[0][0];
                byte[] bytes = ArrayData(data.properties[0]);
                foreach (var (dropped, kept) in join.merged)
                {
                    double a = EdgeValue(bytes, type, kept), b = EdgeValue(bytes, type, dropped);
                    SetEdgeValue(bytes, type, kept, smoothing ? Math.Min(a, b) : Math.Max(a, b));
                }
                data.properties[0] = ArrayProperty(type, bytes);
            }
        }

        static double EdgeValue(byte[] bytes, char type, int item)
        {
            switch (type)
            {
                case 'i': return BitConverter.ToInt32(bytes, item * 4);
                case 'f': return BitConverter.ToSingle(bytes, item * 4);
                case 'b': case 'c': return bytes[item];
                default: return BitConverter.ToDouble(bytes, item * 8);
            }
        }

        static void SetEdgeValue(byte[] bytes, char type, int item, double value)
        {
            byte[] encoded;
            switch (type)
            {
                case 'i': encoded = BitConverter.GetBytes((int)value); break;
                case 'f': encoded = BitConverter.GetBytes((float)value); break;
                case 'b': case 'c': encoded = new[] { (byte)value }; break;
                default: encoded = BitConverter.GetBytes(value); break;
            }
            Buffer.BlockCopy(encoded, 0, bytes, item * encoded.Length, encoded.Length);
        }

        static void JoinPointEdges(Node mesh, EdgeJoin join, int cornerCount)
        {
            if (join == null) return;
            var plan = new FbxPolygonSplit();
            var sources = join.sources.ToArray();
            foreach (var layer in EdgeLayers(mesh)) RemapLayer(layer, plan, cornerCount, 0, sources, join.oldCount);
            SetInts(join.edgesNode, join.edges.ToArray());
        }

        static void SplitPointLayer(Node layer, int[] sources, int oldCount)
        {
            string mapping = layer.Child(MappingTypeName)?.Text;
            if (mapping != "ByVertice" && mapping != "ByControlPoint") return;
            string reference = layer.Child(ReferenceTypeName)?.Text;
            if (reference != DirectReference && reference != IndexToDirectReference && reference != IndexName)
                throw new IOException($"FBX UV point split cannot preserve {layer.name} reference '{reference}'.");
            bool indexed = reference == IndexToDirectReference || reference == IndexName;
            bool remapped = false;
            foreach (var data in LayerArrays(layer)) {
                bool index = data.name.EndsWith(IndexName, StringComparison.Ordinal) || data.name.EndsWith("Indices", StringComparison.Ordinal);
                if (indexed && !index) continue;
                RemapArray(data, sources, oldCount, false); remapped = true;
            }
            if (!remapped) throw new IOException($"FBX UV point split cannot preserve {layer.name}.");
        }

        // Bindings follow new point identities. Refuse unsupported caches before
        // replacing scratch documents rather than losing their data.
        static void SplitPointBindings(Node objects, long meshId, FbxUvPointSplit plan, int oldCount)
            => WalkPointBindings(objects, meshId, child => SplitPointBinding(child, plan, oldCount));

        // Each deformer and shape bound to the mesh's points, over the ones between, once.
        static void WalkPointBindings(Node objects, long meshId, Action<Node> bound)
        {
            var pending = new Queue<long>(); pending.Enqueue(meshId);
            var seen = new HashSet<long> { meshId };
            while (pending.Count > 0) {
                long parent = pending.Dequeue();
                foreach (var child in BoundPointNodes(objects, parent)) {
                    long id = BitConverter.ToInt64(child.properties[0],1); if (!seen.Add(id)) continue;
                    pending.Enqueue(id);
                    bound(child);
                }
            }
        }

        static IEnumerable<Node> BoundPointNodes(Node objects, long parent) => objects.children.Where(n => n.properties.Count >= 3 &&
            (n.name == "Deformer" || n.name == "Geometry") && objects.parentConnections.Contains((BitConverter.ToInt64(n.properties[0],1), parent)));

        static void SplitPointBinding(Node child, FbxUvPointSplit plan, int oldCount)
        {
            string kind = StringValue(child.properties[2]);
            if (kind == "BlendShape" || kind == "BlendShapeChannel") return;
            if (kind != "Cluster" && kind != "Shape" && kind != "Skin") throw new IOException($"FBX UV point split cannot preserve '{kind}' deformer.");
            var indexNode = child.Child("Indexes"); if (indexNode == null) return;
            var indices = IntArray(indexNode);
            if (indices.Length == 0) return;
            var map = Enumerable.Range(0, indices.Length).ToList();
            // A point may be listed more than once: its new point takes every entry it has.
            var newIndices = indices.ToList(); var slots = Enumerable.Range(0, indices.Length).ToLookup(i => indices[i]);
            for (int point = oldCount; point < plan.sources.Length; ++point)
                foreach (int slot in slots[plan.sources[point]]) { newIndices.Add(point); map.Add(slot); }
            foreach (string field in PointFields(kind)) {
                var array = child.Child(field); if (array != null) RemapArray(array, map.ToArray(), indices.Length, false);
            }
            SetInts(indexNode, newIndices.ToArray());
        }

        // The arrays with an entry per point of a deformer's Indexes. A skin's own hold its blend weights (linear against
        // dual quaternion).
        static string[] PointFields(string kind)
        {
            switch (kind)
            {
                case "Cluster": return new[] { "Weights" };
                case "Skin": return new[] { "BlendWeights" };
                default: return new[] { "Vertices", "Normals" };
            }
        }

        static void SplitPointEdges(Node mesh, int[] original, int[] points)
        {
            var edgesNode = mesh.Child(EdgesName);
            var layers = mesh.children.Where(n => n.name.StartsWith(LayerElementPrefix, StringComparison.Ordinal)
                && n.Child(MappingTypeName)?.Text == ByEdgeMapping).ToArray();
            if (edgesNode == null) {
                if (layers.Length > 0) throw new IOException("FBX edge-mapped data has no edge table.");
                return;
            }
            var next = PointCornerSuccessors(original);
            var oldEdges = IntArray(edgesNode);
            var (oldSlots, used, edges, sources) = OriginalPointEdges(oldEdges, original, points, next);
            for (int c = 0; c < points.Length; ++c) {
                if (!used.Add(Edge(points[c], points[next[c]]))) continue;
                if (!oldSlots.TryGetValue(Edge(original[c], original[next[c]]), out int source))
                    throw new IOException("FBX point split has no source edge for a seam.");
                edges.Add(c); sources.Add(source);
            }
            var plan = new FbxPolygonSplit();
            foreach (var layer in layers) RemapLayer(layer, plan, original.Length, 0, sources.ToArray(), oldEdges.Length);
            SetInts(edgesNode, edges.ToArray());
        }

        static int[] PointCornerSuccessors(int[] original)
        {
            var next = new int[original.Length]; int start = 0;
            for (int c = 0; c < original.Length; ++c) {
                bool end = original[c] < 0; next[c] = end ? start : c+1;
                original[c] = end ? ~original[c] : original[c]; if (end) start = c+1;
            }
            return next;
        }

        // Corners keep their indices in a point split, so every source edge keeps its own corner,
        // repeated point pairs included. A seam's new edge takes the first source edge on its pair.
        static (Dictionary<(int,int),int> slots, HashSet<(int,int)> used, List<int> edges, List<int> sources)
            OriginalPointEdges(int[] oldEdges, int[] original, int[] points, int[] next)
        {
            var slots = new Dictionary<(int,int),int>(); var used = new HashSet<(int,int)>();
            var edges = new List<int>(); var sources = new List<int>();
            for (int e = 0; e < oldEdges.Length; ++e) {
                int c = oldEdges[e];
                if (c < 0 || c >= original.Length) throw new IOException("FBX has an invalid edge index.");
                slots.TryAdd(Edge(original[c], original[next[c]]), e);
                used.Add(Edge(points[c], points[next[c]]));
                edges.Add(c); sources.Add(e);
            }
            return (slots, used, edges, sources);
        }

        static void Split(Node mesh, FbxPolygonSplit plan)
        {
            var polygonNode = mesh.Child(PolygonIndexName) ?? throw new IOException("FBX has no polygon indices.");
            var (oldPoints, next, polygonCount) = ReadPolygons(polygonNode);
            var points = plan.corners.Select(c => oldPoints[c]).ToArray();
            var newNext = CornerSuccessors(plan.sizes, points.Length);
            var edges = RemapEdges(mesh.Child(EdgesName), oldPoints, next, plan.corners, points, newNext);
            WritePolygons(mesh, plan, points, oldPoints.Length, polygonCount, edges);
        }

        // The plan's polygons on their points, and every layer on the corners, polygons and edges that are left.
        // edges: for each new edge the one it takes its values from, and how many there were.
        static void WritePolygons(Node mesh, FbxPolygonSplit plan, int[] points, int oldCorners, int oldPolygons, (int[] map, int count) edges)
        {
            foreach (var layer in mesh.children.Where(n => n.name.StartsWith(LayerElementPrefix, StringComparison.Ordinal)))
                RemapLayer(layer, plan, oldCorners, oldPolygons, edges.map, edges.count);
            int at = 0;
            foreach (int size in plan.sizes) { at += size; points[at - 1] = ~points[at - 1]; }
            SetInts(mesh.Child(PolygonIndexName), points);
        }

        static (int[] points, int[] next, int count) ReadPolygons(Node polygonNode)
        {
            var points = IntArray(polygonNode);
            var next = new int[points.Length];
            int start = 0, count = 0;
            for (int c = 0; c < points.Length; ++c)
            {
                bool last = points[c] < 0;
                points[c] = last ? ~points[c] : points[c];
                next[c] = last ? start : c + 1;
                if (last) { start = c + 1; ++count; }
            }
            if (start != points.Length) throw new IOException("FBX polygon split indices are incomplete.");
            return (points, next, count);
        }

        static int[] CornerSuccessors(int[] sizes, int count)
        {
            var next = new int[count];
            int at = 0;
            foreach (int size in sizes)
            {
                for (int k = 0; k < size; ++k) next[at + k] = at + (k + 1) % size;
                at += size;
            }
            if (at != count) throw new IOException("FBX polygon split indices are incomplete.");
            return next;
        }

        // A source edge follows its own corner: the split keeps every polygon side in exactly one
        // new polygon, so an edge table that names one point pair more than once (an exporter can
        // list a shared side once for each polygon along it) keeps every entry. Only the new
        // diagonals get new entries.
        static (int[] map, int count) RemapEdges(Node node, int[] oldPoints, int[] oldNext, int[] corners, int[] points, int[] next)
        {
            if (node == null) return (null, 0);
            var oldEdges = IntArray(node);
            var sides = new Dictionary<(int, int), int>();
            for (int c = 0; c < corners.Length; ++c) sides.TryAdd((corners[c], corners[next[c]]), c);
            var newEdges = new List<int>();
            var originals = new List<int>();
            var used = new HashSet<(int, int)>();
            for (int e = 0; e < oldEdges.Length; ++e)
            {
                int corner = oldEdges[e];
                if (corner < 0 || corner >= oldPoints.Length) throw new IOException("FBX has an invalid edge index.");
                if (!sides.TryGetValue((corner, oldNext[corner]), out int representative))
                    throw new IOException("FBX split cannot preserve the source edge table.");
                used.Add(Edge(oldPoints[corner], oldPoints[oldNext[corner]]));
                newEdges.Add(representative); originals.Add(e);
            }
            for (int c = 0; c < points.Length; ++c)
                if (used.Add(Edge(points[c], points[next[c]]))) { newEdges.Add(c); originals.Add(-1); }
            SetInts(node, newEdges.ToArray());
            return (originals.ToArray(), oldEdges.Length);
        }

        static (int, int) Edge(int a, int b) => a < b ? (a, b) : (b, a);

        static void RemapLayer(Node layer, FbxPolygonSplit plan, int corners, int polygons, int[] edges, int edgeCount)
        {
            string mapping = layer.Child(MappingTypeName)?.Text;
            if (mapping == "ByVertice" || mapping == "ByControlPoint" || mapping == "AllSame" || mapping == "None") return;
            var (map, count) = LayerMap(layer, mapping, plan, corners, polygons, edges, edgeCount);
            string reference = layer.Child(ReferenceTypeName)?.Text;
            bool indexed = reference == IndexToDirectReference || reference == IndexName;
            if (!indexed && reference != DirectReference) throw new IOException($"FBX split does not support '{reference}' references.");
            bool remapped = false;
            foreach (var data in LayerArrays(layer))
                remapped |= RemapLayerArray(layer, data, mapping, indexed, map, count);
            if (!remapped) throw new IOException($"FBX split found no safely remappable data for {layer.name}.");
        }

        static (int[] map, int count) LayerMap(Node layer, string mapping, FbxPolygonSplit plan,
            int corners, int polygons, int[] edges, int edgeCount)
        {
            switch (mapping)
            {
                case "ByPolygonVertex": return (plan.corners, corners);
                case "ByPolygon": return (plan.polygons, polygons);
                case ByEdgeMapping:
                    if (edges == null) throw new IOException("FBX edge-mapped data has no edge table.");
                    if (layer.name != SmoothingLayerName && layer.name != "LayerElementVisibility" && layer.name != "LayerElementEdgeCrease")
                        throw new IOException($"FBX split cannot invent diagonal values for {layer.name}.");
                    return (edges, edgeCount);
                default: throw new IOException($"FBX split does not support {layer.name} mapping '{mapping}'.");
            }
        }

        static bool RemapLayerArray(Node layer, Node data, string mapping, bool indexed, int[] map, int count)
        {
            bool index = data.name.EndsWith(IndexName, StringComparison.Ordinal) || data.name.EndsWith("Indices", StringComparison.Ordinal)
                || layer.name == "LayerElementMaterial" || layer.name == "LayerElementTexture";
            if (indexed && !index) return false;
            if (mapping == ByEdgeMapping && indexed && map.Any(e => e < 0))
                throw new IOException($"FBX split cannot invent indexed diagonal values for {layer.name}.");
            RemapArray(data, map, count, layer.name == SmoothingLayerName);
            return true;
        }

        static bool IsArray(Node node) => node.properties.Count == 1 && "fdlibc".IndexOf((char)node.properties[0][0]) >= 0;

        // A layer's data arrays, wherever they sit: LayerElementUserData keeps one array per
        // attribute inside its own UserDataArray record instead of directly under the layer.
        static IEnumerable<Node> LayerArrays(Node layer)
            => layer.children.SelectMany(child => IsArray(child) ? new[] { child } : LayerArrays(child));

        static void RemapArray(Node node, int[] map, int oldCount, bool smoothDiagonal)
        {
            byte[] property = node.properties[0];
            int length = BitConverter.ToInt32(property, 1), itemBytes = ItemBytes((char)property[0]);
            if (oldCount <= 0 || length % oldCount != 0) throw new IOException($"FBX split array '{node.name}' has an unexpected size.");
            int stride = length / oldCount * itemBytes;
            byte[] original = ArrayData(property);
            var result = new byte[checked(map.Length * stride)];
            for (int i = 0; i < map.Length; ++i)
                CopyMappedValue(property[0], original, result, map[i], i, stride, itemBytes, smoothDiagonal);
            node.properties[0] = ArrayProperty((char)property[0], result);
        }

        static void CopyMappedValue(byte type, byte[] original, byte[] result, int source, int target,
            int stride, int itemBytes, bool smoothDiagonal)
        {
            if (source >= 0) { Buffer.BlockCopy(original, source * stride, result, target * stride, stride); return; }
            if (!smoothDiagonal) return;
            if (stride != itemBytes) throw new IOException("FBX smoothing must have one value per edge.");
            byte[] value;
            if (type == 'd') value = BitConverter.GetBytes(1d);
            else if (type == 'f') value = BitConverter.GetBytes(1f);
            else { value = new byte[itemBytes]; value[0] = 1; }
            Buffer.BlockCopy(value, 0, result, target * stride, stride);
        }

        static int ItemBytes(char type)
        {
            switch (type)
            {
                case 'd': case 'l': return 8;
                case 'f': case 'i': return 4;
                case 'b': case 'c': return 1;
                default: throw new IOException("Unsupported FBX array type.");
            }
        }

        static byte[] ArrayData(byte[] property)
        {
            int expected = checked(BitConverter.ToInt32(property, 1) * ItemBytes((char)property[0]));
            int encoding = BitConverter.ToInt32(property, 5), size = BitConverter.ToInt32(property, 9);
            byte[] result;
            if (encoding == 0) result = property.Skip(13).ToArray();
            else if (encoding == 1 && size >= 6)
            {
                // FBX stores a zlib stream; DeflateStream reads its payload after the two-byte header.
                using var input = new MemoryStream(property, 15, size - 6);
                using var deflate = new DeflateStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                deflate.CopyTo(output); result = output.ToArray();
            }
            else throw new IOException("Unsupported FBX array encoding.");
            if (result.Length != expected) throw new IOException("FBX array data length differs from its declaration.");
            return result;
        }

        static byte[] ArrayProperty(char type, byte[] values)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write((byte)type); writer.Write(values.Length / ItemBytes(type)); writer.Write(0); writer.Write(values.Length); writer.Write(values);
            return stream.ToArray();
        }

        static int[] IntArray(Node node)
        {
            if (node.properties.Count != 1 || node.properties[0][0] != 'i') throw new IOException("FBX topology is not an integer array.");
            byte[] bytes = ArrayData(node.properties[0]);
            var values = new int[bytes.Length / 4]; Buffer.BlockCopy(bytes, 0, values, 0, bytes.Length); return values;
        }

        static void SetInts(Node node, int[] values) => node.properties[0] = IntsProperty(values);

        static List<Node> ReadNodes(byte[] file, ref int at, int limit, bool wide)
        {
            var nodes = new List<Node>();
            int header = wide ? 25 : 13;
            while (at + header <= limit)
            {
                long end = wide ? BitConverter.ToInt64(file, at) : BitConverter.ToUInt32(file, at);
                if (end == 0) break;
                nodes.Add(ReadNode(file, ref at, limit, wide, end, header));
            }
            return nodes;
        }

        static Node ReadNode(byte[] file, ref int at, int limit, bool wide, long end, int header)
        {
            long count = wide ? BitConverter.ToInt64(file, at + 8) : BitConverter.ToUInt32(file, at + 4);
            long bytes = wide ? BitConverter.ToInt64(file, at + 16) : BitConverter.ToUInt32(file, at + 8);
            int nameLength = file[at + header - 1];
            if (end > limit || end <= at || count > int.MaxValue || bytes > int.MaxValue) throw new IOException("Malformed FBX record.");
            var node = new Node { name = Encoding.UTF8.GetString(file, at + header, nameLength) };
            at += header + nameLength;
            ReadProperties(file, ref at, node, (int)count, (int)bytes, end);
            node.children.AddRange(ReadNodes(file, ref at, (int)end, wide));
            node.terminated = at < end;
            at = (int)end;
            return node;
        }

        static void ReadProperties(byte[] file, ref int at, Node node, int count, int bytes, long end)
        {
            int propertyEnd = checked(at + bytes);
            if (propertyEnd > end) throw new IOException("FBX properties extend beyond their record.");
            for (int p = 0; p < count; ++p)
            {
                int size = PropertySize(file, at);
                if (at + size > propertyEnd) throw new IOException("Malformed FBX property.");
                var property = new byte[size]; Buffer.BlockCopy(file, at, property, 0, size);
                node.properties.Add(property); at += size;
            }
            if (at != propertyEnd) throw new IOException("FBX property count differs from its byte count.");
        }

        static int PropertySize(byte[] file, int at)
        {
            switch ((char)file[at])
            {
                case 'Y': return 3;
                case 'C': return 2;
                case 'I': case 'F': return 5;
                case 'D': case 'L': return 9;
                case 'S': case 'R': return checked(5 + BitConverter.ToInt32(file, at + 1));
                case 'f': case 'd': case 'l': case 'i': case 'b': case 'c': return checked(13 + BitConverter.ToInt32(file, at + 9));
                default: throw new IOException("Unknown FBX property type.");
            }
        }

        static void WriteNode(BinaryWriter writer, Node node, bool wide)
        {
            long start = writer.BaseStream.Position;
            byte[] name = Encoding.UTF8.GetBytes(node.name);
            int bytes = node.properties.Sum(p => p.Length);
            WriteHeader(writer, 0, node.properties.Count, bytes, name.Length, wide);
            writer.Write(name);
            foreach (var property in node.properties) writer.Write(property);
            foreach (var child in node.children) WriteNode(writer, child, wide);
            if (node.terminated) writer.Write(new byte[wide ? 25 : 13]);
            long end = writer.BaseStream.Position;
            writer.BaseStream.Position = start;
            WriteHeader(writer, end, node.properties.Count, bytes, name.Length, wide);
            writer.BaseStream.Position = end;
        }

        static void WriteHeader(BinaryWriter writer, long end, int count, int bytes, int nameLength, bool wide)
        {
            if (wide) { writer.Write(end); writer.Write((long)count); writer.Write((long)bytes); }
            else { writer.Write(checked((uint)end)); writer.Write((uint)count); writer.Write((uint)bytes); }
            writer.Write(checked((byte)nameLength));
        }
    }
}
