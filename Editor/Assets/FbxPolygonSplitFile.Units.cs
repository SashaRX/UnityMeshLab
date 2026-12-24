// FbxPolygonSplitFile.Units.cs — an FBX's length unit read from the file's own records, and the file converted to metres
// on them (FbxUnits plans, checks and writes it). Every length the file holds is divided alike: the points of its meshes,
// shapes and curves, the places and pivots of its nodes, the skin's and the bind pose's matrices, the curves that move a
// node, the distances of its cameras and lights. Then the unit is set to metres, so an import that converts units (Unity's
// Convert Units, a 3D program's) shows the same model at the same size. Everything else, the order of the points and
// every normal, UV, name and link, is copied byte for byte. A file with lengths this does not know (a constraint's offsets, a
// point cache, a patch) is refused whole: half a conversion would tear the model. Pure: safe on a worker.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal static partial class FbxPolygonSplitFile
    {
        const string ObjectsRecord = "Objects";
        const string PropertiesRecord = "Properties70";
        const string UnitProperty = "UnitScaleFactor";
        const string GeometryRecord = "Geometry";
        const string DeformerRecord = "Deformer";
        const string AttributeRecord = "NodeAttribute";
        const string CurveNodeRecord = "AnimationCurveNode";
        const string CurveRecord = "AnimationCurve";

        /// <summary>The format's version from which objects are linked by ID, as this reads them (FBX 2011).</summary>
        const uint FirstReadVersion = 7000;

        /// <summary>A file's unit in centimetres where it names none: the format's own default.</summary>
        const double DefaultUnit = 1;

        /// <summary>One metre in the unit of <see cref="UnitProperty"/>, centimetres.</summary>
        const double Metre = 100;

        // The lengths of a node, by the names of its properties: its place, its pivots, its mesh's own offset, its limits.
        static readonly HashSet<string> NodeLengths = new HashSet<string>(StringComparer.Ordinal)
        {
            "Lcl Translation", "RotationOffset", "RotationPivot", "ScalingOffset", "ScalingPivot", "GeometricTranslation",
            "TranslationMin", "TranslationMax",
        };

        // The lengths of a camera, a light, a dummy or a bone (the size it is drawn at in a 3D program).
        // A camera's clipping planes, with the distance a camera has that says none. Unity's import counts the file's unit into them
        // twice (the number times the unit in centimetres squared, over 100), so they are divided twice to stay where they are in Unity.
        static readonly Dictionary<string, double> CameraPlanes = new Dictionary<string, double>(StringComparer.Ordinal) { ["NearPlane"] = 10, ["FarPlane"] = 4000 };

        static readonly HashSet<string> AttributeLengths = new HashSet<string>(StringComparer.Ordinal)
        {
            "Position", "InterestPosition", "FrontPlaneDistance", "BackPlaneDistance", "FocusDistance",
            "DecayStart", "NearAttenuationStart", "NearAttenuationEnd", "FarAttenuationStart", "FarAttenuationEnd", "Size",
        };

        /// <summary>The file's unit in centimetres (1: centimetres, 100: metres), as its global settings name it.</summary>
        static double UnitOf(List<Node> roots)
            => UnitRecord(roots) is Node p && Number(p.properties[4]) is double value ? value : DefaultUnit;

        static Node UnitRecord(List<Node> roots)
            => roots.FirstOrDefault(n => n.name == "GlobalSettings")?.Child(PropertiesRecord)?.children
                .FirstOrDefault(p => p.name == "P" && p.properties.Count >= 5 && StringValue(p.properties[0]) == UnitProperty);

        /// <summary>Why the file's lengths cannot all be converted; null when they can.</summary>
        static string UnitsRefusal(byte[] file, List<Node> roots)
        {
            if (BitConverter.ToUInt32(file, 23) < FirstReadVersion) return "it is saved in an FBX version before 2011";
            double unit = UnitOf(roots);
            if (!(unit > 0) || double.IsInfinity(unit)) return "its unit is no length";
            if (roots.FirstOrDefault(n => n.name == "GlobalSettings")?.Child(PropertiesRecord) == null) return "it has no global settings";
            var objects = roots.FirstOrDefault(n => n.name == ObjectsRecord);
            if (objects == null) return "it holds no objects";
            foreach (var record in objects.children)
            {
                string kind = Kind(record);
                if (record.name == "Constraint") return "it holds a constraint or a character rig, whose offsets are not converted";
                if (record.name == "Cache" || record.name == DeformerRecord && kind == "VertexCacheDeformer") return "it plays a point cache, a file of its own";
                if (record.name == GeometryRecord && PointSize(kind) == 0) return $"it holds a geometry of the type '{kind}', which is not converted";
            }
            return CurvesToConvert(roots, out _, out _);
        }

        static string Kind(Node record) => record.properties.Count > 2 ? StringValue(record.properties[2]) ?? "" : "";

        // How many numbers a point of a geometry of this type has: x y z, with a weight on a NURBS; 0 for a type not known.
        static int PointSize(string geometry)
        {
            switch (geometry)
            {
                case "Mesh": case "Shape": case "Line": return 3;
                case "NurbsCurve": case "NurbsSurface": return 4;
                default: return 0;
            }
        }

        // The curve nodes and curves that move a length. Refused (the reason) when one also moves something that is none.
        static string CurvesToConvert(List<Node> roots, out List<Node> curveNodes, out List<Node> curves)
        {
            curveNodes = new List<Node>();
            curves = new List<Node>();
            var records = new Dictionary<long, Node>();
            foreach (var record in roots.First(n => n.name == ObjectsRecord).children)
                if (Id(record) is long id && id != 0) records[id] = record;
            var links = Connections(roots).Where(c => c.kind == "OP" && records.ContainsKey(c.child) && records.ContainsKey(c.parent)).ToList();
            // Whether Unity counts the unit into a moving plane twice as well was never seen.
            if (links.Any(c => records[c.child].name == CurveNodeRecord && records[c.parent].name == AttributeRecord && CameraPlanes.ContainsKey(MovedProperty(c.record) ?? "")))
                return "it animates a camera's clipping planes, which are not converted";
            var lengths = new HashSet<long>();
            foreach (var byNode in links.Where(c => records[c.child].name == CurveNodeRecord).GroupBy(c => c.child))
            {
                var moves = byNode.Select(c => IsLength(records[c.parent], MovedProperty(c.record))).Distinct().ToList();
                if (moves.Count > 1) return "one animation curve moves a place and something else";
                if (!moves[0]) continue;
                lengths.Add(byNode.Key);
                curveNodes.Add(records[byNode.Key]);
            }
            foreach (var byCurve in links.Where(c => records[c.child].name == CurveRecord).GroupBy(c => c.child))
            {
                var moves = byCurve.Select(c => lengths.Contains(c.parent)).Distinct().ToList();
                if (moves.Count > 1) return "one animation curve moves a place and something else";
                if (!moves[0]) continue;
                var curve = records[byCurve.Key];
                if (curve.Child("KeyAttrDataFloat") is Node data && (curve.Child("KeyAttrFlags") is not Node flags
                    || !IsArray(data) || data.properties[0][0] != 'f' || !IsArray(flags) || ArrayLength(data) != 4 * ArrayLength(flags)))
                    return "an animation curve that moves a node has tangents that cannot be read";
                curves.Add(curve);
            }
            return null;
        }

        // The property a curve node's connection names.
        static string MovedProperty(Node connection) => connection.properties.Count > 3 ? StringValue(connection.properties[3]) : null;

        static int ArrayLength(Node node) => BitConverter.ToInt32(node.properties[0], 1);

        static bool IsLength(Node target, string property)
            => property != null && (target.name == ModelRecord && NodeLengths.Contains(property) || target.name == AttributeRecord && AttributeLengths.Contains(property));

        /// <summary>
        /// Writes the binary FBX at <paramref name="source"/> to <paramref name="destination"/> in metres. Throws when it cannot
        /// be converted whole, and when it holds other bytes than those hashed as <paramref name="expected"/>.
        /// </summary>
        internal static void ConvertToMetres(string source, string destination, byte[] expected = null)
        {
            var (file, wide, roots, position) = Parse(source);
            if (expected != null && !Sha256(file, 0, file.Length).SequenceEqual(expected))
                throw new IOException("the file holds other bytes than when its units were read (saved by something else since)");
            string refusal = UnitsRefusal(file, roots);
            if (refusal != null) throw new IOException(refusal);
            ConvertLengths(roots, Metre / UnitOf(roots));
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
            {
                writer.Write(file, 0, 27);
                foreach (var root in roots) WriteNode(writer, root, wide);
                writer.Write(file, position, file.Length - position);
            }
            File.WriteAllBytes(destination, stream.ToArray());
        }

        // Divided, not multiplied by a hundredth: 100 is a number a double holds exactly, 0.01 is not.
        static void ConvertLengths(List<Node> roots, double unitsPerMetre)
        {
            CurvesToConvert(roots, out var curveNodes, out var curves);
            WritePlanes(roots);
            foreach (var record in roots.First(n => n.name == ObjectsRecord).children)
            {
                switch (record.name)
                {
                    case ModelRecord: DivideProperties(record, NodeLengths, unitsPerMetre); break;
                    case AttributeRecord:
                        DivideAttribute(record, unitsPerMetre);
                        // A camera also keeps where it stands and looks as records of its own.
                        foreach (var place in record.children.Where(c => c.name == "Position" || c.name == "LookAt")) DivideValues(place, 0, unitsPerMetre);
                        break;
                    case GeometryRecord:
                        int size = PointSize(Kind(record));
                        DivideArray(record.Child(size == 3 && Kind(record) != "Line" ? "Vertices" : "Points"), unitsPerMetre, i => i % size < 3, asUnity: true);
                        DivideProperties(record, BoxLengths, unitsPerMetre);
                        break;
                    case DeformerRecord:
                        foreach (var matrix in record.children.Where(c => c.name == "Transform" || c.name == "TransformLink" || c.name == "TransformAssociateModel"))
                            DivideArray(matrix, unitsPerMetre, IsPlace);
                        break;
                    case "Pose":
                        foreach (var pose in record.children.Where(c => c.name == PoseNodeRecord)) DivideArray(pose.Child("Matrix"), unitsPerMetre, IsPlace);
                        break;
                }
            }
            foreach (var node in curveNodes)
                foreach (var p in node.Child(PropertiesRecord)?.children ?? new List<Node>())
                    if (p.name == "P" && p.properties.Count >= 5 && StringValue(p.properties[0])?.StartsWith("d|", StringComparison.Ordinal) == true) DivideValues(p, 4, unitsPerMetre);
            foreach (var curve in curves) DivideCurve(curve, unitsPerMetre);
            // What an object does not say for itself it takes from its type's template: a dummy's size, a camera's planes.
            foreach (var type in roots.FirstOrDefault(n => n.name == "Definitions")?.children.Where(n => n.name == "ObjectType") ?? Enumerable.Empty<Node>())
            {
                string of = type.properties.Count > 0 ? StringValue(type.properties[0]) : null;
                foreach (var template in type.children.Where(n => n.name == "PropertyTemplate"))
                {
                    if (of == ModelRecord) DivideProperties(template, NodeLengths, unitsPerMetre);
                    else if (of == AttributeRecord) DivideAttribute(template, unitsPerMetre);
                }
            }
            SetMetres(roots);
        }

        static void DivideAttribute(Node record, double unitsPerMetre)
        {
            DivideProperties(record, AttributeLengths, unitsPerMetre);
            DivideProperties(record, CameraPlanes.Keys, unitsPerMetre * unitsPerMetre);
        }

        // Gives a camera the planes that neither it nor its type's template says: left out, they would be the FBX's own numbers
        // in metres.
        static void WritePlanes(List<Node> roots)
        {
            var said = new HashSet<string>(roots.Where(n => n.name == "Definitions").SelectMany(n => n.children)
                .SelectMany(type => type.children).Where(t => t.name == "PropertyTemplate" && t.properties.Count > 0 && StringValue(t.properties[0]) == "FbxCamera")
                .SelectMany(PropertyNames), StringComparer.Ordinal);
            foreach (var camera in roots.First(n => n.name == ObjectsRecord).children.Where(r => r.name == AttributeRecord && Kind(r) == "Camera"))
            {
                var missing = CameraPlanes.Where(p => !said.Contains(p.Key) && !PropertyNames(camera).Contains(p.Key)).ToList();
                if (missing.Count == 0) continue;
                var properties = camera.Child(PropertiesRecord);
                if (properties == null)
                {
                    properties = new Node { name = PropertiesRecord };
                    camera.children.Add(properties);
                }
                camera.terminated = properties.terminated = true;
                foreach (var plane in missing) properties.children.Add(NumberProperty(plane.Key, "Number", "", "A", plane.Value));
            }
        }

        static IEnumerable<string> PropertyNames(Node record)
            => (record.Child(PropertiesRecord)?.children ?? new List<Node>()).Where(p => p.name == "P" && p.properties.Count >= 5).Select(p => StringValue(p.properties[0]));

        // The box a geometry may keep of itself.
        static readonly HashSet<string> BoxLengths = new HashSet<string>(StringComparer.Ordinal) { "BBoxMin", "BBoxMax" };

        // The three numbers of a 4x4 matrix, row by row, that place what it moves; the rest turns and scales it.
        static bool IsPlace(int i) => i % 16 >= 12 && i % 16 < 15;

        static void SetMetres(List<Node> roots)
        {
            var metres = NumberProperty(UnitProperty, "double", "Number", "", Metre);
            if (UnitRecord(roots) is Node unit) unit.properties[4] = metres.properties[4];
            else roots.First(n => n.name == "GlobalSettings").Child(PropertiesRecord).children.Add(metres);
        }

        static Node NumberProperty(string name, string type, string label, string flags, double value)
        {
            var property = new Node { name = "P" };
            foreach (string text in new[] { name, type, label, flags }) property.properties.Add(StringProperty(text));
            byte[] number = new byte[9];
            number[0] = (byte)'D';
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, number, 1, 8);
            property.properties.Add(number);
            return property;
        }

        static void DivideProperties(Node record, ICollection<string> names, double by)
        {
            foreach (var p in record.Child(PropertiesRecord)?.children ?? new List<Node>())
                if (p.name == "P" && p.properties.Count >= 5 && names.Contains(StringValue(p.properties[0]) ?? "")) DivideValues(p, 4, by);
        }

        // The real numbers of a record from the property at `first` on.
        static void DivideValues(Node record, int first, double by)
        {
            for (int i = first; i < record.properties.Count; i++)
            {
                var property = (byte[])record.properties[i].Clone();
                if (property[0] == 'D') Buffer.BlockCopy(BitConverter.GetBytes(BitConverter.ToDouble(property, 1) / by), 0, property, 1, 8);
                else if (property[0] == 'F') Buffer.BlockCopy(BitConverter.GetBytes((float)(BitConverter.ToSingle(property, 1) / by)), 0, property, 1, 4);
                else continue;
                record.properties[i] = property;
            }
        }

        // asUnity: a point as Unity's import works it out, the float of its number times the float of the unit. The file then
        // holds the very float the import made of it before, and the vertices are told apart and numbered as they were.
        static void DivideArray(Node node, double by, Func<int, bool> which, bool asUnity = false)
        {
            float unit = (float)(1 / by);
            if (node == null) return;
            if (!IsArray(node) || node.properties[0][0] != 'd' && node.properties[0][0] != 'f') throw new IOException("its points are no real numbers.");
            char type = (char)node.properties[0][0];
            byte[] bytes = ArrayData(node.properties[0]);
            if (type == 'd')
            {
                var values = new double[bytes.Length / 8];
                Buffer.BlockCopy(bytes, 0, values, 0, bytes.Length);
                for (int i = 0; i < values.Length; i++) if (which(i)) values[i] = asUnity ? (float)values[i] * unit : values[i] / by;
                Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            }
            else
            {
                var values = new float[bytes.Length / 4];
                Buffer.BlockCopy(bytes, 0, values, 0, bytes.Length);
                for (int i = 0; i < values.Length; i++) if (which(i)) values[i] = asUnity ? values[i] * unit : (float)(values[i] / by);
                Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            }
            node.properties[0] = ArrayProperty(type, bytes);
        }

        /// <summary>A key whose tangents are tension, continuity and bias: numbers with no length in them.</summary>
        const int TcbTangents = 0x200;

        // A curve's values and the slopes of its tangents (the first two of the four numbers a key's attributes have; the other
        // two are weights in time, packed as whole numbers).
        static void DivideCurve(Node curve, double by)
        {
            if (curve.Child("Default") is Node value) DivideValues(value, 0, by);
            DivideArray(curve.Child("KeyValueFloat"), by, _ => true);
            if (!(curve.Child("KeyAttrDataFloat") is Node data)) return;
            int[] flags = IntArray(curve.Child("KeyAttrFlags"));
            byte[] bytes = ArrayData(data.properties[0]);
            for (int key = 0; key < flags.Length; key++)
            {
                if ((flags[key] & TcbTangents) != 0) continue;
                for (int slope = 0; slope < 2; slope++)
                {
                    int at = (key * 4 + slope) * 4;
                    Buffer.BlockCopy(BitConverter.GetBytes((float)(BitConverter.ToSingle(bytes, at) / by)), 0, bytes, at, 4);
                }
            }
            data.properties[0] = ArrayProperty('f', bytes);
        }
    }
}
