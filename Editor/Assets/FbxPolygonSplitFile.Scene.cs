// FbxPolygonSplitFile.Scene.cs — a scene cleanup (FbxSceneCleanup) read from and made on the
// file's own records: models (nodes) left out with what only they use (their attribute,
// geometry, skin, materials, the curves that move them), the animation takes left out, the
// embedded content of the media left out. Every other record is copied as it is, byte for byte:
// no geometry is read or written, so no polygon, layer or value changes.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SashaRX.MeshLab
{
    /// <summary>One model (node) of an FBX file as its records hold it.</summary>
    internal sealed class FbxSceneNode
    {
        public long id;
        public string name;
        /// <summary>The model's type in the file: Mesh, Null, Camera, Light, LimbNode, Root, …</summary>
        public string type;
        /// <summary>The class of its node attribute (Camera, Light, Null, …); null when it has none.</summary>
        public string attribute;
        /// <summary>It shows a geometry (a mesh, a curve, a patch).</summary>
        public bool geometry;
        /// <summary>The id of its parent model; 0 for a node at the top of the file.</summary>
        public long parent;
        public readonly List<long> children = new List<long>();
        /// <summary>The file hides it: its Visibility is 0 or its Show is off.</summary>
        public bool hidden;
        /// <summary>A skin is bound to it (a cluster's link), a bind pose holds it, or it is a skeleton node.</summary>
        public bool bound;
        /// <summary>An animation curve moves it or changes its attribute: the curve goes with it when it is left out.</summary>
        public bool animated;
        /// <summary>The models whose objects (constraints, look-at targets, attributes) name this one.</summary>
        public readonly List<long> users = new List<long>();
        /// <summary>Another kind of object names it that is no model's (a character, a selection set).</summary>
        public bool usedElsewhere;

        public bool IsCameraOrLight => type == "Camera" || type == "Light" || attribute == "Camera" || attribute == "Light";

        /// <summary>A dummy: a Null with no geometry.</summary>
        public bool IsDummy => type == "Null" && !geometry && (attribute == null || attribute == "Null");
    }

    /// <summary>A medium (a texture's image) whose content the file holds, with the file names it keeps.</summary>
    internal sealed class FbxSceneMedium
    {
        public long id;
        /// <summary>Its file name alone, as the report names it.</summary>
        public string name;
        /// <summary>The paths the file keeps for it: absolute and relative to the file; either may be empty.</summary>
        public string filename, relative;
        /// <summary>The embedded image's length and SHA-256: a map file stands for it only with the same bytes.</summary>
        public long contentLength;
        public byte[] contentHash;
        /// <summary>A map file with the embedded bytes (FbxSceneCleanup.Read looks for it); null when none was found.</summary>
        public string mapFile;
        /// <summary>That file's length and last write time when it was compared: a later change voids the comparison.</summary>
        public (long length, long written) mapStamp;
    }

    /// <summary>The scene of an FBX file: its models, its animation and its embedded media.</summary>
    internal sealed class FbxSceneGraph
    {
        public readonly List<FbxSceneNode> nodes = new List<FbxSceneNode>();
        readonly Dictionary<long, FbxSceneNode> byId = new Dictionary<long, FbxSceneNode>();
        /// <summary>The animation takes (stacks) and the curves they hold.</summary>
        public int animationStacks, animationCurves;
        /// <summary>The media whose content the file holds (embedded).</summary>
        public readonly List<FbxSceneMedium> embedded = new List<FbxSceneMedium>();
        /// <summary>The file's length and last write time as it was read: a save from elsewhere since changes one of the two.</summary>
        public (long length, long written) source;
        /// <summary>The SHA-256 of the bytes the scene was read from: a write takes the model's place only over these bytes
        /// (a save that keeps the length and the write time is still another file).</summary>
        public byte[] contentHash;
        /// <summary>The file's unit in centimetres: 1 for centimetres, 100 for metres.</summary>
        public double unit;
        /// <summary>Why the file's lengths cannot be converted to metres (FbxUnits); null when they can.</summary>
        public string unitsRefusal;

        public FbxSceneNode Node(long id) => byId.TryGetValue(id, out var node) ? node : null;

        public FbxSceneNode Add(FbxSceneNode node)
        {
            nodes.Add(node);
            byId[node.id] = node;
            return node;
        }

        /// <summary>The names from the top of the file down to <paramref name="node"/>.</summary>
        public List<string> PathOf(FbxSceneNode node)
        {
            var path = new List<string>();
            for (var at = node; at != null; at = at.parent == 0 ? null : Node(at.parent))
            {
                path.Add(at.name);
                if (path.Count > nodes.Count) throw new IOException("FBX models form a cycle.");
            }
            path.Reverse();
            return path;
        }

        /// <summary><paramref name="node"/> and every model under it.</summary>
        public IEnumerable<FbxSceneNode> Subtree(FbxSceneNode node)
        {
            var pending = new Stack<FbxSceneNode>();
            pending.Push(node);
            var seen = new HashSet<long>();
            while (pending.Count > 0)
            {
                var at = pending.Pop();
                if (!seen.Add(at.id)) continue;
                yield return at;
                foreach (long child in at.children)
                    if (Node(child) is FbxSceneNode next) pending.Push(next);
            }
        }
    }

    /// <summary>What a scene cleanup changes in the file's records.</summary>
    internal sealed class FbxSceneEdit
    {
        /// <summary>The models left out, each with every model under it.</summary>
        public readonly HashSet<long> models = new HashSet<long>();
        /// <summary>The animation takes, layers and curves are left out.</summary>
        public bool animation;
        /// <summary>The media whose embedded content is left out; they keep their file names.</summary>
        public readonly HashSet<long> media = new HashSet<long>();
        public bool Changes => models.Count > 0 || animation || media.Count > 0;
    }

    internal static partial class FbxPolygonSplitFile
    {
        const string ModelRecord = "Model";
        const string PoseNodeRecord = "PoseNode";
        const string ContentRecord = "Content";

        static readonly HashSet<string> AnimationRecords = new HashSet<string>(StringComparer.Ordinal)
            { "AnimationStack", "AnimationLayer", "AnimationCurveNode", "AnimationCurve" };

        /// <summary>Whether the file at <paramref name="path"/> is a binary FBX, the only kind a scene cleanup reads.</summary>
        internal static bool IsBinaryFbx(string path)
        {
            var head = new byte[18];
            using var stream = File.OpenRead(path);
            return stream.Read(head, 0, head.Length) == head.Length && System.Text.Encoding.ASCII.GetString(head) == "Kaydara FBX Binary";
        }

        /// <summary>The scene of the binary FBX at <paramref name="path"/>.</summary>
        internal static FbxSceneGraph ReadScene(string path)
        {
            var source = SourceFingerprint(path);
            var (file, _, roots, _) = Parse(path);
            var graph = ReadScene(roots);
            graph.source = source;
            graph.contentHash = Sha256(file, 0, file.Length);
            graph.unit = UnitOf(roots);
            graph.unitsRefusal = UnitsRefusal(file, roots);
            return graph;
        }

        /// <summary>The SHA-256 of the file at <paramref name="path"/>, read whole. Pure: safe on a worker.</summary>
        internal static byte[] ContentHashOf(string path)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            using var stream = File.OpenRead(path);
            return sha.ComputeHash(stream);
        }

        static byte[] Sha256(byte[] bytes, int offset, int count)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            return sha.ComputeHash(bytes, offset, count);
        }

        /// <summary>The length and last write time of the file at <paramref name="path"/>; (-1, 0) when there is none.</summary>
        internal static (long length, long written) SourceFingerprint(string path)
        {
            var file = new FileInfo(path);
            return file.Exists ? (file.Length, file.LastWriteTimeUtc.Ticks) : (-1, 0);
        }

        static long Id(Node node) => node.properties.Count > 0 && node.properties[0][0] == 'L' ? BitConverter.ToInt64(node.properties[0], 1) : 0;

        static FbxSceneGraph ReadScene(List<Node> roots)
        {
            var graph = new FbxSceneGraph();
            var objects = roots.FirstOrDefault(n => n.name == "Objects") ?? throw new IOException("FBX has no Objects record.");
            var records = new Dictionary<long, Node>();
            var posed = new HashSet<long>();
            foreach (var record in objects.children)
            {
                long id = Id(record);
                if (id == 0) continue;
                records[id] = record;
                switch (record.name)
                {
                    case ModelRecord:
                        string type = record.properties.Count > 2 ? StringValue(record.properties[2]) ?? "" : "";
                        graph.Add(new FbxSceneNode
                        {
                            id = id, name = record.properties.Count > 1 ? GeometryName(record.properties[1]) ?? "" : "", type = type,
                            hidden = Hidden(record), bound = type == "LimbNode" || type == "Root" || type == "Skeleton",
                        });
                        break;
                    case "AnimationStack": graph.animationStacks++; break;
                    case "AnimationCurve": graph.animationCurves++; break;
                    case "Video":
                        if (HasContent(record))
                            graph.embedded.Add(new FbxSceneMedium
                            {
                                id = id, name = MediaName(record),
                                filename = (record.Child("Filename") ?? record.Child("FileName"))?.Text ?? "",
                                relative = record.Child("RelativeFilename")?.Text ?? "",
                                contentLength = BitConverter.ToInt32(record.Child(ContentRecord).properties[0], 1),
                                contentHash = ContentHash(record.Child(ContentRecord).properties[0]),
                            });
                        break;
                    case "Pose":
                        foreach (var pose in record.children.Where(c => c.name == PoseNodeRecord))
                            if (pose.Child("Node") is Node target && target.properties.Count > 0 && target.properties[0][0] == 'L')
                                posed.Add(BitConverter.ToInt64(target.properties[0], 1));
                        break;
                }
            }
            var connections = Connections(roots);
            // An object's owner model: the model a node attribute or a geometry is connected to.
            var owner = new Dictionary<long, long>();
            foreach (var (kind, child, parent, _) in connections)
            {
                if (kind != "OO" || graph.Node(child) != null || !(graph.Node(parent) is FbxSceneNode model) || !records.TryGetValue(child, out var record)) continue;
                if (record.name == "NodeAttribute")
                {
                    owner[child] = parent;
                    model.attribute = record.properties.Count > 2 ? StringValue(record.properties[2]) : null;
                }
                else if (record.name == "Geometry")
                {
                    owner[child] = parent;
                    model.geometry = true;
                }
            }
            // The curve nodes that hold a curve: exporters also write some without, for objects that never move.
            var curved = new HashSet<long>(connections.Where(c => c.kind == "OP" && records.TryGetValue(c.child, out var curve) && curve.name == CurveRecord)
                .Select(c => c.parent));
            foreach (var (kind, child, parent, _) in connections)
            {
                if (kind == "OP" && curved.Contains(child))
                {
                    var target = graph.Node(parent);
                    if (target == null && owner.TryGetValue(parent, out long ownerId)) target = graph.Node(ownerId);
                    if (target != null) target.animated = true;
                }
                if (!(graph.Node(child) is FbxSceneNode node)) continue;
                if (kind == "OO" && parent == 0) { node.parent = 0; continue; }
                if (kind == "OO" && graph.Node(parent) is FbxSceneNode up)
                {
                    node.parent = parent;
                    up.children.Add(child);
                    continue;
                }
                if (!records.TryGetValue(parent, out var by)) continue;
                // A cluster's link is the bone it binds the skin to.
                if (by.name == "Deformer") node.bound = true;
                else if (by.name == "AnimationCurveNode" || by.name == "AnimationLayer" || by.name == "AnimationStack") { /* curves only move it: no use */ }
                else if (graph.Node(parent) is FbxSceneNode user) node.users.Add(user.id);
                else if (owner.TryGetValue(parent, out long model)) node.users.Add(model);
                else node.usedElsewhere = true;
            }
            foreach (long id in posed)
                if (graph.Node(id) is FbxSceneNode node) node.bound = true;
            return graph;
        }

        static List<(string kind, long child, long parent, Node record)> Connections(List<Node> roots)
        {
            var list = new List<(string, long, long, Node)>();
            var connections = roots.FirstOrDefault(n => n.name == "Connections");
            if (connections == null) return list;
            foreach (var c in connections.children)
            {
                if (c.name != "C" || c.properties.Count < 3 || c.properties[1][0] != 'L' || c.properties[2][0] != 'L') continue;
                list.Add((StringValue(c.properties[0]), BitConverter.ToInt64(c.properties[1], 1), BitConverter.ToInt64(c.properties[2], 1), c));
            }
            return list;
        }

        // Visibility 0 (the animatable value the file keeps) or Show off.
        static bool Hidden(Node model)
        {
            var properties = model.Child("Properties70");
            if (properties == null) return false;
            foreach (var p in properties.children)
            {
                if (p.name != "P" || p.properties.Count < 5) continue;
                string name = StringValue(p.properties[0]);
                if ((name == "Visibility" || name == "Show") && Number(p.properties[4]) is double value && value == 0) return true;
            }
            return false;
        }

        static double? Number(byte[] property)
        {
            switch ((char)property[0])
            {
                case 'D': return BitConverter.ToDouble(property, 1);
                case 'F': return BitConverter.ToSingle(property, 1);
                case 'I': return BitConverter.ToInt32(property, 1);
                case 'L': return BitConverter.ToInt64(property, 1);
                case 'Y': return BitConverter.ToInt16(property, 1);
                case 'C': return property[1];
                default: return null;
            }
        }

        static bool HasContent(Node video)
        {
            var content = video.Child(ContentRecord);
            return content != null && content.properties.Count > 0 && content.properties[0][0] == 'R' && BitConverter.ToInt32(content.properties[0], 1) > 0;
        }

        static byte[] ContentHash(byte[] property) => Sha256(property, 5, BitConverter.ToInt32(property, 1));

        static string MediaName(Node video)
        {
            string file = (video.Child("RelativeFilename") ?? video.Child("Filename") ?? video.Child("FileName"))?.Text;
            if (!string.IsNullOrEmpty(file)) return Path.GetFileName(file.Replace('\\', '/'));
            return video.properties.Count > 1 ? GeometryName(video.properties[1]) ?? "" : "";
        }

        /// <summary>
        /// Writes the binary FBX at <paramref name="source"/> to <paramref name="destination"/> with <paramref name="edit"/>
        /// made: the models it names left out with what only they use, the animation and the embedded content left out
        /// when it says so. Throws when a model left out holds one that stays, and, given <paramref name="expected"/> (the
        /// SHA-256 of the bytes the edit was planned on), when the file read now holds other bytes.
        /// </summary>
        internal static void ApplyScene(string source, string destination, FbxSceneEdit edit, byte[] expected = null)
        {
            var (file, wide, roots, position) = Parse(source);
            if (expected != null && !Sha256(file, 0, file.Length).SequenceEqual(expected))
                throw new IOException("the file holds other bytes than when its scene was read (saved by something else since)");
            EditScene(roots, edit);
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
            {
                writer.Write(file, 0, 27);
                foreach (var root in roots) WriteNode(writer, root, wide);
                writer.Write(file, position, file.Length - position);
            }
            File.WriteAllBytes(destination, stream.ToArray());
        }

        static void EditScene(List<Node> roots, FbxSceneEdit edit)
        {
            var objects = roots.FirstOrDefault(n => n.name == "Objects") ?? throw new IOException("FBX has no Objects record.");
            var connections = Connections(roots);
            var records = new Dictionary<long, Node>();
            foreach (var record in objects.children)
                if (Id(record) is long id && id != 0) records[id] = record;
            foreach (long id in edit.models)
                if (!records.TryGetValue(id, out var model) || model.name != ModelRecord) throw new IOException("FBX scene cleanup names a model the file does not have.");
            var removed = new HashSet<long>(edit.models);
            if (edit.animation)
                foreach (var pair in records)
                    if (AnimationRecords.Contains(pair.Value.name)) removed.Add(pair.Key);

            // A model's parent left out: the plan leaves out whole subtrees, so this is a broken plan.
            foreach (var (kind, child, parent, _) in connections)
                if (kind == "OO" && removed.Contains(parent) && records.TryGetValue(child, out var record) && record.name == ModelRecord && !removed.Contains(child))
                    throw new IOException("FBX scene cleanup would leave a model without its parent.");

            // What only removed objects use goes with them: an object all of whose owners left (a model's attribute and
            // geometry, a geometry's skin and its clusters, a material and its textures and media), and a curve node all
            // of whose targets left (it moved only them), then its curves.
            var owners = new Dictionary<long, List<(string kind, long parent)>>();
            foreach (var (kind, child, parent, _) in connections)
            {
                if (!owners.TryGetValue(child, out var list)) owners[child] = list = new List<(string, long)>();
                list.Add((kind, parent));
            }
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (var pair in records)
                {
                    if (pair.Value.name == ModelRecord || removed.Contains(pair.Key) || !owners.TryGetValue(pair.Key, out var list)) continue;
                    var held = pair.Value.name == "AnimationCurveNode" ? list.Where(o => o.kind == "OP").ToList() : list;
                    if (held.Count == 0 || held.Any(o => o.parent == 0 || !removed.Contains(o.parent))) continue;
                    removed.Add(pair.Key);
                    changed = true;
                }
            }

            var removedByRecord = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (long id in removed)
            {
                string name = records[id].name;
                removedByRecord.TryGetValue(name, out int count);
                removedByRecord[name] = count + 1;
            }
            objects.children.RemoveAll(record => removed.Contains(Id(record)));
            var connectionRecords = roots.FirstOrDefault(n => n.name == "Connections");
            var dropped = new HashSet<Node>(connections.Where(c => removed.Contains(c.child) || removed.Contains(c.parent)).Select(c => c.record));
            connectionRecords?.children.RemoveAll(dropped.Contains);
            KeepPoses(objects, removed, removedByRecord);

            if (edit.animation)
            {
                var takes = roots.FirstOrDefault(n => n.name == "Takes");
                if (takes != null)
                {
                    takes.children.RemoveAll(n => n.name == "Take");
                    if (takes.Child("Current") is Node current) current.properties[0] = StringProperty("");
                }
                foreach (var document in roots.FirstOrDefault(n => n.name == "Documents")?.children.Where(n => n.name == "Document") ?? Enumerable.Empty<Node>())
                    foreach (var p in document.Child("Properties70")?.children ?? new List<Node>())
                        if (p.name == "P" && p.properties.Count >= 5 && StringValue(p.properties[0]) == "ActiveAnimStackName" && p.properties[4][0] == 'S')
                            p.properties[4] = StringProperty("");
            }
            foreach (var video in objects.children.Where(n => n.name == "Video"))
                if (edit.media.Contains(Id(video)) && HasContent(video)) video.Child(ContentRecord).properties[0] = new byte[] { (byte)'R', 0, 0, 0, 0 };
            CountDefinitions(roots, removedByRecord);
        }

        // A bind pose keeps the entries of the models that stay; a pose left with none goes.
        static void KeepPoses(Node objects, HashSet<long> removed, Dictionary<string, int> removedByRecord)
        {
            var empty = new List<Node>();
            foreach (var pose in objects.children.Where(n => n.name == "Pose"))
            {
                int before = pose.children.Count(c => c.name == PoseNodeRecord);
                pose.children.RemoveAll(c => c.name == PoseNodeRecord && c.Child("Node") is Node target && target.properties.Count > 0
                    && target.properties[0][0] == 'L' && removed.Contains(BitConverter.ToInt64(target.properties[0], 1)));
                int after = pose.children.Count(c => c.name == PoseNodeRecord);
                if (after == before) continue;
                if (after == 0) { empty.Add(pose); continue; }
                if (pose.Child("NbPoseNodes") is Node count && count.properties.Count > 0 && count.properties[0][0] == 'I')
                    count.properties[0] = IntProperty(after);
            }
            foreach (var pose in empty) objects.children.Remove(pose);
            if (empty.Count > 0)
            {
                removedByRecord.TryGetValue("Pose", out int count);
                removedByRecord["Pose"] = count + empty.Count;
            }
        }

        // Each object type's count in Definitions less the objects of that record left out; a type left with none goes.
        static void CountDefinitions(List<Node> roots, Dictionary<string, int> removedByRecord)
        {
            var definitions = roots.FirstOrDefault(n => n.name == "Definitions");
            if (definitions == null || removedByRecord.Count == 0) return;
            var gone = new List<Node>();
            int total = 0;
            foreach (var type in definitions.children.Where(n => n.name == "ObjectType"))
            {
                var count = type.Child("Count");
                if (count == null || count.properties.Count == 0 || count.properties[0][0] != 'I') continue;
                int value = BitConverter.ToInt32(count.properties[0], 1);
                if (type.properties.Count > 0 && StringValue(type.properties[0]) is string name && removedByRecord.TryGetValue(name, out int removed))
                {
                    value = Math.Max(0, value - removed);
                    count.properties[0] = IntProperty(value);
                    if (value == 0) { gone.Add(type); continue; }
                }
                total += value;
            }
            foreach (var type in gone) definitions.children.Remove(type);
            if (definitions.Child("Count") is Node all && all.properties.Count > 0 && all.properties[0][0] == 'I') all.properties[0] = IntProperty(total);
        }
    }
}
