// FbxNodeRename.cs — renames objects and dummies (nodes) of a model's FBX, and keeps what uses
// the model in step: the meshes keep their IDs through the importer's name table, the scenes and
// prefabs that override or extend the model's objects are rebound to the objects' new IDs (Unity
// numbers a model's objects by their place in its hierarchy, so a rename moves a node and all
// below it), and the sidecar's names and paths follow. The one rename every tool uses (Prefab
// Builder among them): never rename a node in a tool's own FBX write. A node is moved under another
// parent (ApplyHierarchy) the same way: it keeps its place in the scene, and what uses the model is rebound.

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Autodesk.Fbx;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    internal static partial class FbxNodeRename
    {
        /// <summary>Whether <paramref name="error"/> came after the FBX was replaced.</summary>
        internal static bool WrittenBefore(Exception error) => error is FbxExport.PostCommitException
            || error is AggregateException all && all.InnerExceptions.Any(e => e is FbxExport.PostCommitException);

        const int MeshClass = 43;
        const string MeshKind = "Mesh";
        const string First = "first", Second = "second";

        /// <summary>A node to rename: its path below the model root, as <see cref="CollisionHierarchyAnalyzer.RelativePath"/> writes it, and its new name.</summary>
        internal readonly struct Change
        {
            internal readonly string path;
            internal readonly string name;
            internal Change(string path, string name) { this.path = path; this.name = name; }
        }

        /// <summary>What a rename did: the refusal when it did not happen, else the files rebound to the moved objects and what could not follow.</summary>
        internal sealed class Outcome
        {
            internal string refusal;
            internal int renamed;
            internal readonly List<string> rebound = new List<string>();
            internal readonly List<string> warnings = new List<string>();
            /// <summary>Refused only because these open scenes, saved before, hold the model with unsaved changes: saving them lets it go on.</summary>
            internal readonly List<string> unsavedScenes = new List<string>();
            /// <summary>Refused only because scenes or prefabs set something on the removed nodes: those files. The same
            /// change with what they set dropped (<c>dropUses</c>) goes through.</summary>
            internal readonly List<string> droppable = new List<string>();
            /// <summary>The folder of the backup of the files the write changed, as they were before it; null when nothing was written.</summary>
            internal string backup;
            internal bool Done => refusal == null;
        }

        // A node of the model as the rename changes it.
        sealed class Node
        {
            internal Transform transform;
            internal string oldPath, newPath, oldName, newName;
        }

        // The model, its nodes old and new, and the meshes that take a node's new name.
        sealed class Plan
        {
            internal string modelPath;
            internal GameObject model;
            internal readonly List<Node> nodes = new List<Node>();
            internal readonly List<Node> changed = new List<Node>();
            /// <summary>The meshes the import named otherwise, old name to new (told by the first import).</summary>
            internal readonly Dictionary<string, string> meshNames = new Dictionary<string, string>(StringComparer.Ordinal);
            internal readonly Dictionary<string, string> paths = new Dictionary<string, string>(StringComparer.Ordinal);
            /// <summary>The node whose mesh is split into its elements (SplitElements); null otherwise.</summary>
            internal Transform split;
            /// <summary>The element nodes the split made, as the write names them.</summary>
            internal readonly List<string> splitParts = new List<string>();
            /// <summary>The nodes whose picked elements go to a new child each (DetachElements), the child's name per node.</summary>
            internal readonly List<(Transform node, ElementPick pick, string partName)> detached = new List<(Transform, ElementPick, string)>();
            /// <summary>The node the parts of LOD nodes go in together, beside them ({base}_Part{N}), so that the import makes
            /// the parts one object with a LODGroup of their own; null for a mesh with no LOD suffix, whose part stands beside it.</summary>
            internal string detachedGroup;
            /// <summary>Each FBX corner's place in its Unity mesh, by Unity mesh name (a tagged import): how a pick finds its polygons.</summary>
            internal Dictionary<string, FbxChannelWrite.Tagged> tags;
            /// <summary>The node whose mesh takes the others' polygons (MergeNodes), and the nodes that leave with theirs; null otherwise.</summary>
            internal Transform mergeInto;
            internal readonly List<Transform> mergedAway = new List<Transform>();
            /// <summary>What the write did, in words read before the reimport destroys the nodes that left.</summary>
            internal string removedWords;
            /// <summary>Whether what scenes and prefabs set on the removed nodes is dropped from them rather than refusing the write.</summary>
            internal bool dropUses;
            /// <summary>The IDs of the removed objects whose uses the rebind drops (with <see cref="dropUses"/>).</summary>
            internal readonly HashSet<long> dropped = new HashSet<long>();
            /// <summary>By the ID of a removed renderer: the kept ones a LODGroup may show in its place, the first best (<see cref="StandIns"/>).</summary>
            internal readonly Dictionary<long, long[]> standIns = new Dictionary<long, long[]>();
            /// <summary>By the ID of a removed renderer: the one that stands at its path after the write (<see cref="StandIns"/>).</summary>
            internal readonly Dictionary<long, long> followedBy = new Dictionary<long, long>();
            /// <summary>The objects that leave with the removed nodes, as the rebind takes them.</summary>
            internal FileIdRebind.Removal Removal => new FileIdRebind.Removal(dropped, standIns, followedBy);
            /// <summary>The files that set something on the removed objects (filled by the removal check).</summary>
            internal readonly List<string> usersOfRemoved = new List<string>();
            /// <summary>The meshes of the removed nodes whose UV2 or collision the sidecar keeps: taken out of it with the
            /// write (with <see cref="dropUses"/>) instead of refusing it.</summary>
            internal readonly HashSet<string> sidecarDropped = new HashSet<string>(StringComparer.Ordinal);
            internal IReadOnlyList<PivotHierarchyDraft.Step> hierarchySteps;
            /// <summary>The node turned onto its mesh's least box (AlignToBox), and whether it turns to the model's axes; null otherwise.</summary>
            internal Transform aligned;
            internal bool alignToWorld;
            /// <summary>Why the aligned node's mesh cannot turn inside the node, in words (what a scene or prefab placed beside it);
            /// null when it can.</summary>
            internal string besideMesh;
            /// <summary>The node whose scaling is baked into its mesh (BakeScale); null otherwise.</summary>
            internal Transform scaled;
            /// <summary>The factor the whole model grows by in its file (BakeModelScale); 0 otherwise.</summary>
            internal double modelScale;

            /// <summary>What follows the write and its imports when they went through (BakeModelScale); null otherwise.</summary>
            internal Action afterImport;
            /// <summary>What else the write and <see cref="afterImport"/> were planned on, in words (BakeModelScale: the holder and its scale;
            /// AlignToBox: <see cref="besideMesh"/>).</summary>
            internal string inputs;

            /// <summary>
            /// The change as one string, every node by its path: two plans with the same signature write the same file. Main
            /// thread. A staged write plans again before its commit and refuses when the signature changed meanwhile.
            /// </summary>
            internal string Signature()
            {
                var at = PathsOf(IndexModel(model.transform));
                string At(Transform t) => t == null ? "-" : at.TryGetValue(t, out string path) ? path : null;
                var text = new System.Text.StringBuilder(modelPath);
                foreach (var node in changed) text.Append('|').Append(node.oldPath).Append('>').Append(node.newPath);
                text.Append("|split ").Append(At(split)).Append(':').Append(string.Join(",", splitParts))
                    .Append("|merge ").Append(At(mergeInto)).Append('<').Append(string.Join(",", mergedAway.Select(At)))
                    .Append("|aligned ").Append(At(aligned)).Append(alignToWorld ? " world" : "")
                    .Append("|scaled ").Append(At(scaled))
                    .Append("|detached ").Append(string.Join(",", detached.Select(x => $"{At(x.node)}:{x.pick.meshName}:{x.partName}:{PlacesKey(x.pick.positions)}"))).Append('/').Append(detachedGroup)
                    .Append("|model ").Append(modelScale.ToString("R", System.Globalization.CultureInfo.InvariantCulture))
                    .Append("|").Append(inputs)
                    // How the import reads the file's top: a node's place in the file depends on it (ImportRoot).
                    .Append("|preserve ").Append((AssetImporter.GetAtPath(modelPath) as ModelImporter)?.preserveHierarchy);
                return text.ToString();
            }

            // What the write reads of Unity, taken on the main thread by Take() before it: the write itself
            // touches no Unity object, so it may run on a worker. A node is looked up by reference only.
            internal string physicalPath;
            internal bool preserveHierarchy;
            readonly Dictionary<Transform, (string path, string name)> taken = new Dictionary<Transform, (string path, string name)>(SameNode.Instance);
            string modelGuid;
            List<string> pathsBefore;

            internal void Take()
            {
                var importer = (ModelImporter)AssetImporter.GetAtPath(modelPath);
                preserveHierarchy = importer.preserveHierarchy;
                physicalPath = AssetFilePath.Physical(modelPath);
                modelGuid = AssetDatabase.AssetPathToGUID(modelPath);
                var at = PathsOf(IndexModel(model.transform));
                pathsBefore = at.Values.ToList();
                foreach (var t in new[] { split, mergeInto, aligned, scaled }.Concat(mergedAway).Concat(detached.Select(x => x.node)))
                    if (t != null) taken[t] = (at.TryGetValue(t, out string path) ? path : null, t.name);
            }

            /// <summary>The clips the model's users play that name a node by a path the change takes away, in words; null when
            /// none does. After <see cref="Take"/>, on any thread: the reference index read for the change answers.</summary>
            internal string ClipWarning(CancellationToken token)
            {
                var moved = new ClipPaths.Moved(pathsBefore, paths);
                return moved.Any ? ClipPaths.Warning(ClipPaths.Of(modelGuid), moved, token) : null;
            }

            // The picked places in a few characters: a pick of other elements is another change.
            static string PlacesKey(Vector3[] positions)
            {
                unchecked
                {
                    int hash = positions?.Length ?? 0;
                    if (positions != null)
                        foreach (var p in positions) hash = hash * 31 + p.GetHashCode();
                    return hash.ToString("x8");
                }
            }

            /// <summary>The node's path below the model's root, as taken before the write.</summary>
            internal string PathOf(Transform t) => taken[t].path;

            /// <summary>The node's name, as taken before the write.</summary>
            internal string NameOf(Transform t) => taken[t].name;
        }

        // Nodes compared as references: UnityEngine.Object's own equality asks the engine, which only the main thread may.
        sealed class SameNode : IEqualityComparer<Transform>
        {
            internal static readonly SameNode Instance = new SameNode();
            public bool Equals(Transform a, Transform b) => ReferenceEquals(a, b);
            public int GetHashCode(Transform t) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(t);
        }

        // Every node of the model with the name and the path it keeps: the change is inside the nodes.
        static void KeepEveryNode(Plan plan)
        {
            foreach (var (t, path) in IndexModel(plan.model.transform).Entries.Skip(1))
            {
                plan.nodes.Add(new Node { transform = t, oldName = t.name, newName = t.name, oldPath = path, newPath = path });
                plan.paths[path] = path;
            }
        }

        /// <summary>Why <paramref name="name"/> cannot name a node; null when it can.</summary>
        internal static string NameProblem(string name) => PivotHierarchyDraft.NameProblem(name);

        /// <summary>
        /// Renames the nodes of the model at <paramref name="modelPath"/> that <paramref name="changes"/>
        /// name, in its FBX, and rebinds the project's uses of the model to the renamed objects.
        /// </summary>
        internal static Outcome Apply(string modelPath, IReadOnlyList<Change> changes)
        {
            var outcome = new Outcome();
            var plan = MakePlan(modelPath, changes, out outcome.refusal);
            outcome.refusal ??= OpenWorkRefusal(modelPath);
            if (!outcome.Done || plan.changed.Count == 0) return outcome;
            return Run(plan, outcome);
        }

        /// <summary>
        /// Splits the mesh of the node at <paramref name="path"/> into its elements (the pieces whose
        /// polygons share no point): each becomes a mesh of its own on a new child of the node, named
        /// <c>{name}_Part{N}</c> (a LOD suffix kept last), at the node's place with the node's materials,
        /// its polygons, corners and every layer copied as the file has them. The node stays, without
        /// its mesh, as the parts' container, so the model's other nodes keep their paths; what used the
        /// node's mesh, renderer or filter is named in the warnings. Refused for a mesh of one element,
        /// one shown by several nodes, a skinned one, one the sidecar keeps data for, or one with concave
        /// polygons of more than four corners (the copy would cut them otherwise than Unity's import).
        /// </summary>
        internal static Outcome SplitElements(string modelPath, string path)
        {
            var outcome = new Outcome();
            var plan = new Plan { modelPath = modelPath };
            outcome.refusal = ModelRefusal(modelPath, null);
            if (outcome.Done)
            {
                plan.model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
                var root = plan.model.transform;
                var node = string.IsNullOrEmpty(path) ? null : CollisionHierarchyAnalyzer.Find(root, path);
                var mesh = node != null && node.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                outcome.refusal = node == null ? $"'{CollisionHierarchyAnalyzer.NodeName(path)}' is not a node of the model"
                    : node.GetComponent<SkinnedMeshRenderer>() != null ? $"'{node.name}' is skinned: its pieces share its bones"
                    : mesh == null ? $"'{node.name}' shows no mesh"
                    : SidecarStore.KeptFor(SidecarStore.Load(modelPath), new[] { mesh.name });
                plan.split = node;
                if (outcome.Done) KeepEveryNode(plan);
            }
            outcome.refusal ??= OpenWorkRefusal(modelPath);
            if (!outcome.Done) return outcome;
            return Run(plan, outcome);
        }

        /// <summary>The elements of one node's mesh to take out: the node's path, its Unity mesh's name, and the places of
        /// the picked elements' vertices in that mesh's own space.</summary>
        internal sealed class ElementPick
        {
            public string path;
            public string meshName;
            public Vector3[] positions;
            /// <summary>The places of the mesh's vertices not picked: a corner as near to one of these as to a picked one is
            /// refused, never guessed.</summary>
            public Vector3[] others;
        }

        /// <summary>
        /// Takes picked elements out of the meshes of the model at <paramref name="modelPath"/>: per pick, the polygons of
        /// the picked elements go to a new node beside it, <c>{name}_Part{N}</c> (a LOD suffix kept last, one N for every
        /// pick: beside LOD siblings the parts are a LOD chain of their own, which Unity's import puts in the same LOD
        /// levels), placed where they were, with the node's materials; the node keeps the rest
        /// in its mesh, under the mesh's own name (its ID kept). The polygons are found through a tagged import: each FBX
        /// corner's place in the Unity mesh, matched to the picked places. Refused as Split into Pieces is, and where a pick
        /// is none or all of a mesh's elements.
        /// </summary>
        internal static Outcome DetachElements(string modelPath, IReadOnlyList<ElementPick> picks)
        {
            var outcome = new Outcome();
            var plan = new Plan { modelPath = modelPath };
            outcome.refusal = ModelRefusal(modelPath, null)
                ?? (picks == null || picks.Count == 0 || picks.All(p => p.positions == null || p.positions.Length == 0) ? "nothing is picked" : null);
            if (outcome.Done)
            {
                plan.model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
                var root = plan.model.transform;
                var data = SidecarStore.Load(modelPath);
                var nodes = new List<(Transform node, ElementPick pick)>();
                foreach (var pick in picks)
                {
                    if (pick.positions == null || pick.positions.Length == 0) continue;
                    var node = string.IsNullOrEmpty(pick.path) || pick.path == "." ? null : CollisionHierarchyAnalyzer.Find(root, pick.path);
                    var mesh = node != null && node.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                    outcome.refusal = PickRefusal(node, mesh, pick, data);
                    if (!outcome.Done) return outcome;
                    nodes.Add((node, pick));
                }
                outcome.refusal = DetachRefusal(modelPath, nodes.Select(x => x.node).ToList());
                if (!outcome.Done) return outcome;
                outcome.refusal = nodes.Any(x => x.node.parent != nodes[0].node.parent)
                    ? "the picked meshes stand under different parents: pick the LODs of one group" : null;
                if (!outcome.Done) return outcome;
                // One part number for every node: LOD0's part and LOD1's are one LOD chain, in one node for the group.
                bool lodded = nodes.Any(x => MeshNaming.LodIndex(x.node.name) >= 0);
                var siblings = nodes[0].node.parent.Cast<Transform>().Select(c => c.name).ToList();
                int n = 1;
                while (siblings.Contains(lodded ? GroupName(nodes[0].node.name, n) : PartName(nodes[0].node.name, n))) n++;
                plan.detachedGroup = lodded ? GroupName(nodes[0].node.name, n) : null;
                for (int i = 0; i < nodes.Count; i++) plan.detached.Add((nodes[i].node, nodes[i].pick, PartName(nodes[i].node.name, n)));
                KeepEveryNode(plan);
            }
            outcome.refusal ??= OpenWorkRefusal(modelPath);
            if (!outcome.Done) return outcome;
            // The corners' places come from a trial import, made once by the read before the edit (Running.Read), not here:
            // the change is planned again before its commit, which must not import the model a second time.
            return Run(plan, outcome);
        }

        // Why a pick's node cannot give up elements, read on the model as imported; null when it can.
        static string PickRefusal(Transform node, Mesh mesh, ElementPick pick, Uv2DataAsset data)
        {
            if (node == null) return $"'{CollisionHierarchyAnalyzer.NodeName(pick.path)}' is not a node below the model's root";
            if (node.GetComponent<SkinnedMeshRenderer>() != null) return $"'{node.name}' is skinned: its pieces share its bones";
            if (mesh == null) return $"'{node.name}' shows no mesh";
            if (mesh.name != pick.meshName) return $"'{node.name}' shows '{mesh.name}' now, not the picked '{pick.meshName}': pick again";
            return SidecarStore.KeptFor(data, new[] { mesh.name });
        }

        // What an instance does to a node whose elements leave it, and the new node beside it would not do alike: the part
        // takes the file's placement and the node's materials as the file has them, nothing an instance set on the node.
        static string DetachRefusal(string modelPath, IReadOnlyList<Transform> nodes)
        {
            // The files are read as saved.
            SaveAssets();
            string guid = AssetDatabase.AssetPathToGUID(modelPath);
            var placedIds = new List<long>();
            foreach (var t in nodes)
                if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(t, out _, out long id)) placedIds.Add(id);
            var placed = FileIdRebind.PlacementOverrides(guid, placedIds);
            if (placed.Count > 0)
                return $"{placed.Count} scene/prefab file(s) override the place of '{string.Join("', '", nodes.Select(t => t.name))}' " +
                    $"({string.Join(", ", placed.Take(3))}): the part beside it would stand where the file puts it there. Revert those overrides first";
            // The node's object, renderer, filter and mesh as scenes and prefabs have them: overridden (off, other materials,
            // another mesh, …), removed, added to or referred to (a MeshCollider elsewhere using the mesh would lose the part).
            // The part beside it is a new object with a new mesh, which none of that reaches.
            var lookIds = new List<long>();
            foreach (var t in nodes)
                foreach (var obj in new UnityEngine.Object[] { t.gameObject, t.GetComponent<MeshFilter>(), t.GetComponent<MeshRenderer>(),
                    t.TryGetComponent<MeshFilter>(out var shows) ? shows.sharedMesh : null })
                    if (obj != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out _, out long id)) lookIds.Add(id);
            var looks = FileIdRebind.References(guid, lookIds);
            if (looks.Count > 0)
                return $"{looks.Count} scene/prefab file(s) override, remove, add to or refer to the object, renderer, filter or mesh of " +
                    $"'{string.Join("', '", nodes.Select(t => t.name))}' ({string.Join(", ", looks.Take(3))}): the part beside it would not " +
                    "take any of that. Revert or move those first";
            return null;
        }

        // The node a LOD chain's parts go in: the node's name without its LOD suffix, with _Part{n}.
        static string GroupName(string nodeName, int n) => $"{MeshNaming.SplitLodSuffix(nodeName, out _)}_Part{n}";

        // A part's name: the node's name with _Part{n} before its LOD suffix.
        static string PartName(string nodeName, int n)
        {
            string baseName = MeshNaming.SplitLodSuffix(nodeName, out string lodSuffix);
            return $"{baseName}_Part{n}{lodSuffix}";
        }

        /// <summary>
        /// Puts the meshes of the nodes at <paramref name="otherPaths"/> into the mesh of the node at
        /// <paramref name="keptPath"/>, in the FBX of the model at <paramref name="modelPath"/>: their polygons
        /// with all their values, placed in the kept node's space where the file shows them, each on its own
        /// material (the kept node takes the materials it lacks). The kept node and its mesh keep their names
        /// and IDs; the other nodes leave the file. Refused for the root, a node with children among the others
        /// (move them out first), a skinned or shared mesh, LOD levels mixed, and where a scene or prefab
        /// refers to what leaves or the sidecar keeps data for any of the meshes.
        /// </summary>
        internal static Outcome MergeNodes(string modelPath, string keptPath, IReadOnlyList<string> otherPaths)
        {
            var outcome = new Outcome();
            var plan = new Plan { modelPath = modelPath };
            outcome.refusal = ModelRefusal(modelPath, null);
            if (outcome.Done)
            {
                plan.model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
                var root = plan.model.transform;
                Transform At(string path) => string.IsNullOrEmpty(path) || path == "." ? null : CollisionHierarchyAnalyzer.Find(root, path);
                plan.mergeInto = At(keptPath);
                foreach (string path in otherPaths ?? Array.Empty<string>())
                {
                    var t = At(path);
                    if (t == null) { outcome.refusal = $"'{CollisionHierarchyAnalyzer.NodeName(path)}' is not a node below the model's root"; break; }
                    if (t != plan.mergeInto && !plan.mergedAway.Contains(t)) plan.mergedAway.Add(t);
                }
                outcome.refusal ??= plan.mergeInto == null ? "pick a node below the model's root to keep: the root stands for the file"
                    : plan.mergedAway.Count == 0 ? "pick at least one more node whose mesh goes into it"
                    : MergeRefusal(plan);
                if (outcome.Done)
                {
                    plan.removedWords = $"{string.Join(", ", plan.mergedAway.Select(t => $"'{t.name}'"))} merged into '{plan.mergeInto.name}'";
                    var gone = new HashSet<Transform>(plan.mergedAway);
                    var before = PathsOf(IndexModel(root));
                    foreach (var (t, newPath) in IndexModel(root, t => t.name, t => !gone.Contains(t)).Entries.Skip(1))
                    {
                        string oldPath = before[t];
                        plan.nodes.Add(new Node { transform = t, oldName = t.name, newName = t.name, oldPath = oldPath, newPath = newPath });
                        plan.paths[oldPath] = newPath;
                    }
                }
            }
            outcome.refusal ??= OpenWorkRefusal(modelPath);
            if (!outcome.Done) return outcome;
            return Run(plan, outcome);
        }

        // Why the merge cannot be made: what the nodes show, and what would be lost with the nodes that leave.
        static string MergeRefusal(Plan plan)
        {
            var all = new List<Transform> { plan.mergeInto };
            all.AddRange(plan.mergedAway);
            var meshes = new List<Mesh>();
            foreach (var t in all)
            {
                if (t.GetComponent<SkinnedMeshRenderer>() != null) return $"'{t.name}' is skinned: its mesh follows its bones";
                var mesh = t.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                if (mesh == null) return $"'{t.name}' shows no mesh";
                if (meshes.Contains(mesh)) return $"'{t.name}' shows the mesh of another picked node";
                meshes.Add(mesh);
            }
            int lod = MeshNaming.LodIndex(plan.mergeInto.name);
            var other = plan.mergedAway.FirstOrDefault(t => MeshNaming.LodIndex(t.name) != lod);
            if (other != null) return $"'{other.name}' and '{plan.mergeInto.name}' are of different LOD levels";
            var parent = plan.mergedAway.FirstOrDefault(t => t.childCount > 0);
            if (parent != null) return $"'{parent.name}' has children, which would leave with it: move them out first";
            if (SidecarStore.KeptFor(SidecarStore.Load(plan.modelPath), meshes.Select(m => m.name).ToList()) is string kept) return kept;
            // An instance that places one branch otherwise than the file would put the merged polygons elsewhere there.
            var placed = new HashSet<Transform>();
            foreach (var t in plan.mergedAway)
            {
                var common = t.parent;
                while (common != null && !plan.mergeInto.IsChildOf(common)) common = common.parent;
                for (var at = t.parent; at != null && at != common; at = at.parent) placed.Add(at);
                for (var at = plan.mergeInto; at != null && at != common; at = at.parent) placed.Add(at);
            }
            SaveAssets();
            var placedIds = new List<long>();
            foreach (var t in placed)
                if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(t, out _, out long id)) placedIds.Add(id);
            var overridden = FileIdRebind.PlacementOverrides(AssetDatabase.AssetPathToGUID(plan.modelPath), placedIds);
            if (overridden.Count > 0)
                return $"{overridden.Count} scene/prefab file(s) override the place of '{string.Join("', '", placed.Select(t => t.name))}' " +
                    $"({string.Join(", ", overridden.Take(3))}): the merged polygons would stand elsewhere there. Revert those overrides first";
            // An instance that sets the kept node's mesh or materials itself would not show the merged mesh as the file has it.
            var drawn = new List<long>();
            foreach (var component in new Component[] { plan.mergeInto.GetComponent<MeshFilter>(), plan.mergeInto.GetComponent<MeshRenderer>() })
                if (component != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(component, out _, out long id)) drawn.Add(id);
            var redrawn = FileIdRebind.References(AssetDatabase.AssetPathToGUID(plan.modelPath), drawn);
            if (redrawn.Count > 0)
                return $"{redrawn.Count} scene/prefab file(s) override or refer to the mesh or renderer of '{plan.mergeInto.name}' " +
                    $"({string.Join(", ", redrawn.Take(3))}): they would not show the merged mesh. Revert those first";
            return RemovalRefusal(plan, plan.mergedAway.ToArray(),
                plan.mergedAway.Count == 1 ? $"'{plan.mergedAway[0].name}'" : $"the {plan.mergedAway.Count} nodes merged away");
        }

        // What would be lost with the removed objects: what scenes and prefabs did to them, and the sidecar's data for their meshes.
        static string RemovalRefusal(Plan plan, Transform[] removed, string what)
        {
            // A mesh another node still shows stays in the file (RemoveSubtree keeps it): it is no loss.
            var gone = new HashSet<Transform>(removed);
            var kept = new HashSet<Mesh>(plan.model.GetComponentsInChildren<MeshFilter>(true)
                .Where(f => !gone.Contains(f.transform) && f.sharedMesh != null).Select(f => f.sharedMesh)
                .Concat(plan.model.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                    .Where(r => !gone.Contains(r.transform) && r.sharedMesh != null).Select(r => r.sharedMesh)));
            Mesh MeshOf(Transform t) => t.TryGetComponent<MeshFilter>(out var f) ? f.sharedMesh
                : t.TryGetComponent<SkinnedMeshRenderer>(out var r) ? r.sharedMesh : null;
            var meshes = new HashSet<string>(removed.Select(t => MeshOf(t) is Mesh m && !kept.Contains(m) ? m.name : null)
                .Where(n => n != null), StringComparer.Ordinal);
            var data = SidecarStore.Load(plan.modelPath);
            if (data != null && (data.entries.Any(e => meshes.Contains(e.meshName)) || data.collisionEntries.Any(e => meshes.Contains(e.sourceMeshName))))
            {
                // Asked for: the sidecar's data of those meshes leaves with them (DropFromSidecar, at the write).
                if (!plan.dropUses) return $"the sidecar keeps UV2 or collision of a mesh of {what}; it would be left behind";
                plan.sidecarDropped.UnionWith(meshes);
            }
            // The files are read as saved: unsaved references would be written by Run's save after this check.
            SaveAssets();
            var ids = new List<long>();
            foreach (var t in removed)
                foreach (var (_, obj) in Objects(t))
                    if (!(obj is Mesh shared && kept.Contains(shared)) && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out _, out long id)) ids.Add(id);
            var files = FileIdRebind.References(AssetDatabase.AssetPathToGUID(plan.modelPath), ids);
            if (files.Count == 0) return null;
            plan.usersOfRemoved.Clear();
            plan.usersOfRemoved.AddRange(files);
            // Asked for: what those files set on the removed objects leaves them with the write (FileIdRebind.Drop).
            if (plan.dropUses)
            {
                plan.dropped.UnionWith(ids);
                return null;
            }
            return
                $"{files.Count} scene/prefab file(s) override, add to or refer to {what} " +
                  $"({string.Join(", ", files.Take(3))}); that would be lost. Revert or remove those first";
        }

        static Outcome Run(Plan plan, Outcome outcome)
        {
            // Inside Stages: the plan is handed to the job, which runs it in its stages.
            if (planning != null)
            {
                planning.plan = plan;
                planning.outcome = outcome;
                return outcome;
            }
            using (var running = new Running(plan, outcome))
            {
                UiJob.RunToEnd(running.Read());
                running.Edit(default);
                running.Commit();
            }
            return outcome;
        }

        [ThreadStatic] static Running planning;

        /// <summary>
        /// Adds to <paramref name="job"/> the stages of one change of a model's FBX made by <paramref name="change"/> (one of
        /// this class's operations, called as it is), holding the editor no longer than Unity makes it: the change is planned
        /// and what it reads of the model taken on the main thread, the FBX is loaded and edited through the FBX SDK on a
        /// worker (the long part; Cancel stops it and nothing is written), then the file is saved, imported and what uses it
        /// rebound in one main-thread call, which cannot be split: Unity's import holds the editor while it runs.
        /// <paramref name="took"/> gets the outcome once the change is over or refused; not after a Cancel before the write.
        /// </summary>
        internal static UiJob Stages(UiJob job, string modelPath, string what, Func<Outcome> change, Action<Outcome> took, IAhead ahead = null, Func<bool> shouldRun = null)
        {
            var staged = new Staged(modelPath, change, took, ahead, true, shouldRun);
            return job
                .InSlices(what + ": saving the project", staged.Saving)
                // Every scene, prefab and asset file that may use the model, read on a worker: the checks and the rebind
                // read these instead of the whole project on the main thread.
                .OnWorker(what + ": reading the project's files", worker => staged.ReadFiles(worker.Token, (f, line) => worker.Report(f, line)))
                // What the binary files depend on, from the asset database a few files a step (once per project: kept in
                // Library/ until a file changes): the checks ask the index instead of every binary file in one step.
                .InSlices(what + ": reading the binary files' dependencies", () => staged.BinaryNames(true))
                .InSlices(what + ": checking the open scenes", staged.CheckScenes)
                // What the change reads ahead of its plan (BakeModelScale: the holder's file a few ms a step, then what the
                // files using the model say of it on a worker): the plan takes it instead of reading it in one step.
                .InSlices(what + ": checking what holds the model", staged.Gather)
                .OnWorker(what + ": reading what the scenes and prefabs set on the model", worker => staged.Scan(worker.Token))
                .InSlices(what + ": reading the model", staged.Reading)
                // One FBX SDK edit gives no sign of life while it runs (a split of a large mesh takes minutes): no stall
                // limit. Cancel ends the job at once; the edit is left behind, its document disposed and nothing written.
                .OnWorker(what + ": editing the FBX", worker => staged.Edit(worker.Token), stallSeconds: 0)
                // What changed in the open scenes meanwhile is read in slices, then the last step writes: no frame between
                // them for an edit the slices did not see, and no scene walked whole inside the write.
                .InSlices(what + ": writing the FBX and importing it", staged.Writing)
                .Then((_, __) => staged.Dispose());
        }

        /// <summary>
        /// The same change as <see cref="Stages"/> in the steps of the caller's own job (<paramref name="sliced"/>: the
        /// project's files read and the FBX edited on workers, the editor drawing meanwhile), or in the call that drains them.
        /// The last step writes the file and imports it. <paramref name="took"/> gets the outcome once the change is over or
        /// refused; not when the steps are stopped first, and the file is then as it was. <paramref name="stop"/>, for a caller
        /// whose job holds its Cancel meanwhile, is asked between two steps until the file is replaced: true ends them there.
        /// </summary>
        internal static IEnumerator<float> Steps(string modelPath, string what, Func<Outcome> change, Action<Outcome> took, bool sliced,
            Func<bool> stop = null)
        {
            using var staged = new Staged(modelPath, change, took, null, sliced);
            using var steps = StepsOf(staged, what, sliced);
            while (steps.MoveNext())
            {
                yield return steps.Current;
                if (stop != null && !staged.Replaced && stop()) yield break;
            }
        }

        static IEnumerator<float> StepsOf(Staged staged, string what, bool sliced)
        {
            using (var saving = staged.Saving())
                while (saving.MoveNext())
                    if (sliced) yield return .05f;
            using (var files = UiJob.WaitIf(sliced, what + ": reading the project's files", token => staged.ReadFiles(token, null), .1f))
                while (files.MoveNext()) yield return files.Current;
            using (var binary = staged.BinaryNames(sliced))
                while (binary.MoveNext())
                    if (sliced) yield return .1f;
            using (var scenes = staged.CheckScenes())
                while (scenes.MoveNext())
                    if (sliced) yield return .1f + .2f * scenes.Current;
            using (var reading = staged.Reading())
                while (reading.MoveNext())
                    if (sliced) yield return .3f + .2f * reading.Current;
            using (var edit = UiJob.WaitIf(sliced, what + ": editing the FBX", staged.Edit, .5f))
                while (edit.MoveNext()) yield return edit.Current;
            if (sliced) yield return .9f;
            using (var writing = staged.Writing())
                while (writing.MoveNext())
                    if (sliced && writing.Current < 1f) yield return .9f + .09f * writing.Current;
        }

        // One change's state between its stages: the project read ahead, the plan, the edit made on a worker.
        sealed class Staged : IDisposable
        {
            readonly string modelPath;
            readonly Func<Outcome> change;
            readonly Action<Outcome> took;
            readonly Project project;
            readonly IAhead ahead;
            Running running;
            readonly Func<bool> shouldRun;
            bool skipped;

            /// <summary>The model's file is the changed one from here on: what uses it must follow.</summary>
            internal bool Replaced => running?.Replaced == true;

            internal Staged(string modelPath, Func<Outcome> change, Action<Outcome> took, IAhead ahead, bool sliced, Func<bool> shouldRun = null)
            {
                this.modelPath = modelPath;
                this.change = change;
                this.took = took;
                this.ahead = ahead;
                this.shouldRun = shouldRun;
                project = new Project(modelPath) { sliced = sliced };
            }

            internal IEnumerator<float> Gather()
            {
                if (!skipped && ahead != null)
                {
                    project.ahead = ahead;
                    using var gather = ahead.Gather();
                    while (true)
                    {
                        bool more;
                        using (project.Use()) more = gather.MoveNext();
                        if (!more) break;
                        yield return gather.Current;
                    }
                }
                yield return 1f;
            }

            internal void Scan(CancellationToken token)
            {
                if (project.files == null) return;
                // What the project's files name, worked out here rather than by the plan's checks on the main thread.
                project.files.WorkOutNames(token);
                if (ahead == null) return;
                using (FileIdRebind.Use(project.files)) ahead.Scan(project.files, token);
            }

            internal IEnumerator<float> Saving()
            {
                // Earlier hierarchy steps may have refused. Do not save or scan the project for a skipped step.
                skipped = shouldRun != null && !shouldRun();
                if (skipped) yield break;
                // The files are read as saved: an asset's unsaved edits go to its file first.
                SaveAssets();
                project.guid = AssetDatabase.AssetPathToGUID(modelPath);
                yield return 1f;
            }

            internal void ReadFiles(CancellationToken token, Action<float, string> report)
                => project.files = string.IsNullOrEmpty(project.guid) ? null : FileIdRebind.ProjectFiles.Read(project.guid, report, token);

            internal IEnumerator<float> CheckScenes()
                => skipped ? Enumerable.Empty<float>().GetEnumerator() : project.CheckScenes();

            internal IEnumerator<float> BinaryNames(bool sliced)
                => project.files == null ? Enumerable.Empty<float>().GetEnumerator() : FileIdRebind.ReadBinaryNames(project.files, WalkStepSeconds, sliced);

            internal IEnumerator<float> Reading()
            {
                if (skipped) yield break;
                // New scenes and structural changes need a walk; property changes need only their changed objects.
                // Drain both in slices before planning. A scene still changing after these attempts is checked by the
                // plan itself, without discarding a completed walk just because many properties changed.
                using (var again = project.LookAgain())
                    while (again.MoveNext()) yield return 0.25f * again.Current;
                var at = new Running(null, null);
                planning = at;
                Outcome outcome;
                try
                {
                    using (project.Use()) outcome = change();
                }
                finally { planning = null; }
                // Refused, or nothing to write: told now, the stages after it have nothing to do.
                if (at.plan == null)
                {
                    took(outcome);
                    yield break;
                }
                running = at;
                yield return 0.25f;
                using (var read = running.Read())
                    while (true)
                    {
                        bool more;
                        using (project.Use()) more = read.MoveNext();
                        if (!more) break;
                        yield return 0.25f + 0.75f * read.Current;
                    }
            }

            internal void Edit(CancellationToken token) => running?.Edit(token);

            // What changed in the open scenes while the worker edited, read in slices before the write: the commit plans
            // the change again and asks the scenes once more, and must find their answers, not walk a scene in its step.
            // The scenes read again a few ms a step, then the write: the last look at them and the write are one step, so
            // no editor frame between them can bring an edit the slices did not see.
            internal IEnumerator<float> Writing()
            {
                if (running == null) yield break;
                if (!skipped && running.outcome.Done)
                    using (var again = project.LookAgain())
                        while (again.MoveNext()) yield return .9f * again.Current;
                IEnumerator<float> writing;
                using (project.Use()) writing = Planned();
                using (writing)
                    while (true)
                    {
                        bool more;
                        using (project.Use()) more = writing.MoveNext();
                        if (!more) break;
                        yield return .9f + .1f * writing.Current;
                    }
            }

            // The change planned again against the project as it is now, then written in steps (Running.Committing).
            IEnumerator<float> Planned()
            {
                // An edited file still to be written out has frames of the editor in that: the change is planned again after
                // them, in the step that puts the file in place.
                if (!running.WritesOutInSteps && PlannedAgain() is string refusal) running.Refuse(refusal);
                using (var committing = running.Committing(project.LookAgain, PlannedAgain))
                    while (committing.MoveNext()) yield return committing.Current;
                took(running.outcome);
            }

            // Why the edited file may not be written over the model any more, or null: then the edit is of what is there now.
            string PlannedAgain()
            {
                // Saved first, and the files changed since they were read read again (one listing of Assets/).
                project.whole = true;
                SaveAssets();
                // The editor was the user's while the worker edited: what the plan's checks refused (a reference to a
                // node that leaves, an override, unsaved work, a holder gone) may have come since. The change is planned
                // again, its checks with it, against the project as it is now; refused, the file is left as it was.
                var again = new Running(null, null);
                planning = again;
                Outcome now;
                try { now = change(); }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    // What the plan read is gone (a scene closed with the instance it holds): no write over it.
                    now = new Outcome { refusal = ex.Message };
                }
                finally { planning = null; }
                if (now != null && !now.Done)
                {
                    // What the caller can get past (scenes to save, uses to drop) goes with the late refusal too.
                    running.outcome.unsavedScenes.AddRange(now.unsavedScenes);
                    running.outcome.droppable.AddRange(now.droppable);
                    return now.refusal + "; the FBX is left as it was";
                }
                // The same change planned on what is there now: the edit made on the worker is of an earlier plan (a holder's
                // scale saved meanwhile, a node renamed): it is not written, the user runs it again.
                if (again.plan == null || again.plan.Signature() != running.signature)
                    return "the model or what holds it changed while the FBX was edited; run it again. The FBX is left as it was";
                // What scenes and prefabs set on the removed nodes as they are now (one saved meanwhile): the rebind drops that.
                running.plan.dropped.UnionWith(again.plan.dropped);
                foreach (var pair in again.plan.standIns) running.plan.standIns[pair.Key] = pair.Value;
                foreach (var pair in again.plan.followedBy) running.plan.followedBy[pair.Key] = pair.Value;
                // The sidecar's data of a removed mesh saved meanwhile leaves with it too.
                running.plan.sidecarDropped.UnionWith(again.plan.sidecarDropped);
                return null;
            }

            public void Dispose()
            {
                running?.Dispose();
                project.Dispose();
            }
        }

        // What one staged change read of the project ahead of its plan, on a worker and in slices: the files that may use
        // the model, and which open scenes with unsaved changes hold it. The plan's checks and the rebind take these
        // through Use() instead of reading the whole project and the scenes in one call.
        sealed class Project : IDisposable
        {
            internal readonly string modelPath;
            internal string guid;
            internal FileIdRebind.ProjectFiles files;
            // Each open scene with unsaved changes checked ahead, by its handle: whether it held the model then.
            internal readonly Dictionary<int, bool> scenes = new Dictionary<int, bool>();
            // A positive walk stops at its first use. Keep that object so a removed reference cannot leave a sticky true.
            readonly Dictionary<int, Transform> witnesses = new Dictionary<int, Transform>();
            // Counts whole-scene walks, not incremental checks (also used by the regression tests).
            internal int SceneWalks { get; private set; }
            SceneWalk checking;

            internal Project(string modelPath) { this.modelPath = modelPath; }

            bool watching;
            // Counts the object changes seen: a scene's check that saw one while it ran keeps no answer.
            internal int changes;
            // The changes seen in each scene, by its handle, besides those counted for all of them.
            readonly Dictionary<int, int> changedIn = new Dictionary<int, int>();
            // Set for the commit: its saves bring the whole reference index up to date, not only the users read.
            internal bool whole;
            // The change's steps are a job's, with frames between them: its work without Unity objects goes to a worker.
            internal bool sliced;
            // What the change read ahead of its plan (BakeModelScale's holder and the files that use the model), or null.
            internal object ahead;

            // A change of the objects of one scene (one created, destroyed, moved, a component added) drops that scene's
            // answer alone: while any change dropped them all, a level whose objects kept changing never kept one, and
            // the plan then walked it whole in one main-thread step. A change of an asset, or of a kind not known here,
            // drops them all.
            void Changed(ref ObjectChangeEventStream stream)
            {
                if (stream.length == 0) return;
                for (int i = 0; i < stream.length; i++)
                {
                    // Property edits can add or remove model references. Revisit their objects, without throwing away
                    // the rest of the scene. If this component is being read across slices, retire its old iterator.
                    if (stream.GetEventType(i) == ObjectChangeKind.ChangeGameObjectOrComponentProperties)
                    {
                        stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var properties);
                        Touched(properties.scene, properties.SessionId());
                        continue;
                    }
                    var scene = SceneOf(ref stream, i, out var other);
                    if (!scene.HasValue)
                    {
                        Invalidate();
                        return;
                    }
                    Touch(scene.Value);
                    if (other.HasValue) Touch(other.Value);
                }
            }

            // Deduplicate property edits for this job. A large batch is still a batch of changed objects, not a reason
            // to invalidate the entire scene (ordinary editor updates can touch more than 256 objects every frame).
            readonly Dictionary<int, HashSet<int>> touched = new Dictionary<int, HashSet<int>>();

            void Touched(Scene scene, int instanceId)
            {
                if (!scene.IsValid()) { Invalidate(); return; }
                if (!touched.TryGetValue(scene.SessionId(), out var ids)) touched[scene.SessionId()] = ids = new HashSet<int>();
                ids.Add(instanceId);
                checking?.PropertyChanged(instanceId);
            }

            // ObjectChangeEvents is published once per editor frame. Observe recorded property edits as they are
            // flushed too, so a reference assigned in the commit's frame is not hidden behind yesterday's answer.
            UndoPropertyModification[] Modified(UndoPropertyModification[] modifications)
            {
                foreach (var modification in modifications)
                {
                    Modified(modification.currentValue?.target);
                    if (modification.previousValue?.target != modification.currentValue?.target)
                        Modified(modification.previousValue?.target);
                }
                return modifications;
            }

            void Modified(UnityEngine.Object obj)
            {
                // A changed asset can alter a scene's indirect use of the model. Match the global invalidation of
                // ChangeAssetObjectProperties even when that frame's ObjectChangeEvents has not been delivered yet.
                if (obj != null && EditorUtility.IsPersistent(obj)) { Invalidate(); return; }
                var go = obj is Component component ? component.gameObject : obj as GameObject;
                if (go != null && go.scene.IsValid()) Touched(go.scene, obj.SessionId());
            }

            void Invalidate()
            {
                // Preserve the local counters: advancing the global generation must cancel every in-flight walk.
                changes++;
                scenes.Clear();
                witnesses.Clear();
                touched.Clear();
            }

            /// <summary>A fresh answer from a completed walk and its property edits; null if it needs a first walk.</summary>
            internal bool? Answer(Scene scene)
            {
                if (!scenes.TryGetValue(scene.SessionId(), out bool held)) return null;
                if (!held && !touched.ContainsKey(scene.SessionId())) return false;
                return ReadNow(scene);
            }

            // In one call: only the objects changed since the scene's answer and its witness are read, never the whole
            // scene (the stages before read that in slices). A scene that would need a whole walk now counts as holding
            // the model: its unsaved changes are then saved before the write, which reads it no more.
            internal bool ReadNow(Scene scene)
            {
                using var check = CheckScene(scene, false, false);
                while (check.MoveNext())
                {
                    // Unsliced: each step reads on until the changed objects are read; only the end result is wanted here.
                }
                return !scenes.TryGetValue(scene.SessionId(), out bool held) || held;
            }

            static Transform TransformOf(UnityEngine.Object obj)
            {
                if (obj is Component c) return c.transform;
                return obj is GameObject go ? go.transform : null;
            }

            List<Transform> ChangedObjects(Scene scene, bool held)
            {
                var objects = new List<Transform>();
                if (touched.TryGetValue(scene.SessionId(), out var ids))
                {
                    // Edits during this read go to a new set, to be checked before the answer is used.
                    touched.Remove(scene.SessionId());
                    foreach (int id in ids)
                    {
                        var t = TransformOf(SessionIds.ToObject(id));
                        if (t != null && t.gameObject.scene.handle == scene.handle) objects.Add(t);
                    }
                }
                if (held && witnesses.TryGetValue(scene.SessionId(), out var witness) && witness != null
                    && witness.gameObject.scene.handle == scene.handle) objects.Add(witness);
                return objects;
            }

            void Touch(Scene scene)
            {
                int handle = scene.SessionId();
                scenes.Remove(handle);
                witnesses.Remove(handle);
                touched.Remove(handle);
                changedIn.TryGetValue(handle, out int count);
                changedIn[handle] = count + 1;
            }

            // The scene an object change happened in (and, for a move between scenes, the other one); null for a change
            // of an asset or of a kind not known here.
            static Scene? SceneOf(ref ObjectChangeEventStream stream, int i, out Scene? other)
            {
                other = null;
                switch (stream.GetEventType(i))
                {
                    case ObjectChangeKind.ChangeScene:
                        stream.GetChangeSceneEvent(i, out var changeScene); return changeScene.scene;
                    case ObjectChangeKind.CreateGameObjectHierarchy:
                        stream.GetCreateGameObjectHierarchyEvent(i, out var created); return created.scene;
                    case ObjectChangeKind.ChangeGameObjectStructureHierarchy:
                        stream.GetChangeGameObjectStructureHierarchyEvent(i, out var hierarchy); return hierarchy.scene;
                    case ObjectChangeKind.ChangeGameObjectStructure:
                        stream.GetChangeGameObjectStructureEvent(i, out var structure); return structure.scene;
                    case ObjectChangeKind.ChangeGameObjectParent:
                        stream.GetChangeGameObjectParentEvent(i, out var parent);
                        if (parent.previousScene != parent.newScene) other = parent.previousScene;
                        return parent.newScene;
                    case ObjectChangeKind.DestroyGameObjectHierarchy:
                        stream.GetDestroyGameObjectHierarchyEvent(i, out var destroyed); return destroyed.scene;
                    case ObjectChangeKind.UpdatePrefabInstances:
                        stream.GetUpdatePrefabInstancesEvent(i, out var instances); return instances.scene;
                    default: return null;
                }
            }

            // The changes seen in the scene: every change of all scenes and those of this one.
            int ChangesIn(Scene scene) => changes + (changedIn.TryGetValue(scene.SessionId(), out int count) ? count : 0);

            // Include pending property edits, so Reading drains them in slices instead of in the plan's one step.
            internal bool ScenesUnanswered()
            {
                // An edit recorded but not yet flushed drops the answers only when it is: flushed here, before they count.
                Undo.FlushUndoRecordObjects();
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var scene = SceneManager.GetSceneAt(i);
                    if (scene.isLoaded && (scene.isDirty || string.IsNullOrEmpty(scene.path))
                        && (!scenes.ContainsKey(scene.SessionId()) || touched.ContainsKey(scene.SessionId()))) return true;
                }
                return false;
            }

            /// <summary>
            /// What is known of the open scenes brought up to date a few ms a step, before a step that asks it. A scene that
            /// still changes after <see cref="SceneLooks"/> looks is left to that step.
            /// </summary>
            internal IEnumerator<float> LookAgain()
            {
                for (int attempt = 0; attempt < SceneLooks && ScenesUnanswered(); attempt++)
                    using (var again = CheckScenes())
                        while (again.MoveNext()) yield return again.Current;
            }

            public void Dispose()
            {
                if (!watching) return;
                watching = false;
                Watch(this, false);
            }

            // The editor's notices of object changes, recorded property edits and Undo/Redo, taken or given back.
            static void Watch(Project project, bool on)
            {
                if (on)
                {
                    ObjectChangeEvents.changesPublished += project.Changed;
                    Undo.postprocessModifications += project.Modified;
                    Undo.undoRedoPerformed += project.Invalidate;
                }
                else
                {
                    ObjectChangeEvents.changesPublished -= project.Changed;
                    Undo.postprocessModifications -= project.Modified;
                    Undo.undoRedoPerformed -= project.Invalidate;
                }
            }

            internal IDisposable Use() => new Scope(this);

            sealed class Scope : IDisposable
            {
                readonly Project before;
                readonly IDisposable read;
                internal Scope(Project project)
                {
                    before = current;
                    current = project;
                    read = project.files != null ? FileIdRebind.Use(project.files) : null;
                }
                public void Dispose()
                {
                    read?.Dispose();
                    current = before;
                }
            }

            // Each open scene with unsaved changes, walked a few ms a step.
            internal IEnumerator<float> CheckScenes()
            {
                if (!watching)
                {
                    watching = true;
                    Watch(this, true);
                }
                Undo.FlushUndoRecordObjects();
                int count = SceneManager.sceneCount;
                for (int i = 0; i < count && i < SceneManager.sceneCount; i++)
                {
                    var scene = SceneManager.GetSceneAt(i);
                    if (!scene.isLoaded || !(scene.isDirty || string.IsNullOrEmpty(scene.path))) continue;
                    if (scenes.TryGetValue(scene.SessionId(), out bool held) && !held && !touched.ContainsKey(scene.SessionId())) continue;
                    using var check = CheckScene(scene);
                    while (check.MoveNext()) yield return (i + check.Current) / count;
                }
                yield return 1f;
            }

            // A negative baseline needs only its changed objects. A positive baseline must still have a live witness;
            // only when that last known use disappears do we need to finish the previously short-circuited scene.
            IEnumerator<float> CheckScene(Scene scene, bool sliced = true, bool walkWhole = true)
            {
                int before = ChangesIn(scene);
                if (scenes.TryGetValue(scene.SessionId(), out bool held))
                {
                    using var changed = new SceneWalk(ChangedObjects(scene, held).Distinct(), modelPath);
                    using (var read = Read(scene, changed, before, sliced))
                        while (read.MoveNext()) yield return read.Current;
                    if (!Unchanged(scene, before)) yield break;
                    if (changed.holds || !held)
                    {
                        Remember(scene, changed);
                        yield break;
                    }
                    // An edit can retire the witness's serialized iterator mid-slice. That is an unfinished recheck,
                    // not proof that its reference was removed: retry the queued objects before considering a full walk.
                    if (sliced && touched.ContainsKey(scene.SessionId())) yield break;
                    // The witness is gone: what is left needs a whole walk, which is never made in one call.
                    if (!walkWhole) yield break;
                    scenes.Remove(scene.SessionId());
                    witnesses.Remove(scene.SessionId());
                }
                // A first walk, structural change, or the loss of the only known use. No repeat walk for property noise.
                if (!walkWhole) yield break;
                touched.Remove(scene.SessionId());
                SceneWalks++;
                using var walk = new SceneWalk(scene, modelPath);
                using (var read = Read(scene, walk, before, sliced))
                    while (read.MoveNext()) yield return read.Current;
                if (Unchanged(scene, before)) Remember(scene, walk);
            }

            bool Unchanged(Scene scene, int before)
                => scene.IsValid() && scene.isLoaded && ChangesIn(scene) == before;

            void Remember(Scene scene, SceneWalk walk)
            {
                scenes[scene.SessionId()] = walk.holds;
                if (walk.holds) witnesses[scene.SessionId()] = walk.witness;
                else witnesses.Remove(scene.SessionId());
            }

            IEnumerator<float> Read(Scene scene, SceneWalk walk, int before, bool sliced)
            {
                var clock = sliced ? System.Diagnostics.Stopwatch.StartNew() : null;
                checking = walk;
                try
                {
                    while (Unchanged(scene, before))
                    {
                        Undo.FlushUndoRecordObjects();
                        if (!Unchanged(scene, before)) break;
                        bool more;
                        using (Use()) more = walk.Step(clock, WalkStepSeconds);
                        if (!more) break;
                        yield return walk.Progress;
                        clock?.Restart();
                    }
                }
                finally { checking = null; }
            }
        }

        const double WalkStepSeconds = 0.008;

        /// <summary>Whether <paramref name="scene"/> uses the model at <paramref name="modelPath"/>: an instance of it or of an
        /// asset using it, or a component referring to such an asset. The whole scene in one call.</summary>
        internal static bool SceneUses(Scene scene, string modelPath) => SceneWalk.Holds(scene, modelPath);

        /// <summary><see cref="SceneUses"/> a few ms a step (<see cref="WalkStepSeconds"/>), stopping at the first use:
        /// <paramref name="done"/> gets whether the scene uses the model, or null when the scene was closed meanwhile. The
        /// caller stops between steps on an object change (the walk can hold a SerializedObject between them).</summary>
        internal static IEnumerator<float> SceneUsesSteps(Scene scene, string modelPath, Action<bool?> done)
        {
            using var walk = new SceneWalk(scene, modelPath);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                if (!scene.IsValid() || !scene.isLoaded) { done(null); yield break; }
                if (!walk.Step(clock, WalkStepSeconds)) break;
                yield return walk.Progress;
                clock.Restart();
            }
            done(walk.holds);
        }

        // Whether a scene uses the model, read object by object so a caller can stop between objects: a prefab instance
        // whose asset is the model or uses it, or a component referring to such an asset (a mesh, a material, a prefab).
        sealed class SceneWalk : IDisposable
        {
            readonly string modelPath;
            readonly Stack<Transform> pending = new Stack<Transform>();
            readonly Dictionary<string, bool> known = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            readonly List<Component> components = new List<Component>();
            int seen;
            internal bool holds;
            internal Transform witness;
            Transform visiting;
            Component reading;
            // The objects whose properties changed while one of their components was read: that iterator is not resumed.
            readonly HashSet<int> changedWhileRead = new HashSet<int>();
            IEnumerator<bool> scan;

            internal SceneWalk(Scene scene, string modelPath)
            {
                this.modelPath = modelPath;
                if (!scene.IsValid() || !scene.isLoaded) return;
                foreach (var root in scene.GetRootGameObjects())
                    if (root != null) pending.Push(root.transform);
            }

            // These objects alone, without what is below them: the ones whose properties changed after a scene's walk.
            internal SceneWalk(IEnumerable<Transform> objects, string modelPath)
            {
                this.modelPath = modelPath;
                below = false;
                foreach (var t in objects)
                    if (t != null) pending.Push(t);
            }

            readonly bool below = true;

            internal float Progress => seen == 0 ? 0f : Math.Min(0.99f, seen / (float)(seen + pending.Count + 1));

            // Walks until the scene is known to hold the model, the walk is over (false), or clock passed seconds (true:
            // more to walk). Without a clock it walks to the end.
            internal bool Step(System.Diagnostics.Stopwatch clock, double seconds)
            {
                scan ??= Walk();
                while (scan.MoveNext())
                {
                    if (scan.Current) { holds = true; witness = visiting; Dispose(); return false; }
                    if (clock != null && clock.Elapsed.TotalSeconds > seconds) return true;
                }
                Dispose();
                return false;
            }

            public void Dispose()
            {
                scan?.Dispose();
                scan = null;
            }

            // A serialized array can be resized between slices. Retire only the active component's iterator; Project
            // has queued its object for a fresh read. Other objects' property changes do not restart this component.
            internal void PropertyChanged(int instanceId)
            {
                if (reading != null && (reading.SessionId() == instanceId || reading.gameObject.SessionId() == instanceId))
                    changedWhileRead.Add(instanceId);
            }

            // A single GameObject can have a large hierarchy or a serialized array of references. Yield within it,
            // not just between objects, so the clock can stop the walk before inspecting another property.
            IEnumerator<bool> Walk()
            {
                while (pending.Count > 0)
                {
                    var t = pending.Pop();
                    if (t == null) continue;
                    visiting = t;
                    for (int c = below ? t.childCount - 1 : -1; c >= 0; c--)
                    {
                        pending.Push(t.GetChild(c));
                        yield return false;
                    }
                    var go = t.gameObject;
                    yield return PrefabUtility.IsAnyPrefabInstanceRoot(go)
                        && Uses(AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromSource(go)), modelPath, known);
                    go.GetComponents(components);
                    foreach (var component in components)
                    {
                        reading = component;
                        changedWhileRead.Clear();
                        try
                        {
                            using var references = Refers(component);
                            while (references.MoveNext())
                            {
                                yield return references.Current;
                                // Before MoveNext resumes Refers (including its saved SerializedProperty).
                                if (changedWhileRead.Count > 0) break;
                            }
                        }
                        finally { reading = null; }
                    }
                    seen++;
                    yield return false;
                }
            }

            IEnumerator<bool> Refers(Component component)
            {
                switch (component)
                {
                    case null:
                    case Transform _:
                    case LODGroup _:
                        yield break;
                    case MeshFilter filter: yield return Named(filter.sharedMesh); yield break;
                    case SkinnedMeshRenderer skinned: yield return Named(skinned.sharedMesh) || skinned.sharedMaterials.Any(Named); yield break;
                    // Any other renderer (a particle system's meshes) falls to its serialized references below.
                    case MeshRenderer renderer: yield return renderer.sharedMaterials.Any(Named) || Named(renderer.additionalVertexStreams); yield break;
                    case MeshCollider collider: yield return Named(collider.sharedMesh) || Named(collider.sharedMaterial); yield break;
                    case Collider collider: yield return Named(collider.sharedMaterial); yield break;
                }
                using (var serialized = new SerializedObject(component))
                using (var property = serialized.GetIterator())
                {
                    bool enter = true;
                    while (property.Next(enter))
                    {
                        yield return property.propertyType == SerializedPropertyType.ObjectReference && Named(property.objectReferenceValue);
                        // An array whose elements hold no object reference is stepped over whole: a component's large data (a
                        // pathfinding graph's bytes, a point cloud) walked element by element held the editor in one object.
                        enter = !SerializedReferences.NoneIn(property);
                    }
                }
            }

            // An asset referred to that is the model or uses it (a scene object referred to is walked in its own place).
            bool Named(UnityEngine.Object obj)
                => obj != null && EditorUtility.IsPersistent(obj) && Uses(AssetDatabase.GetAssetPath(obj), modelPath, known);

            // The whole scene in one call: a plan outside a staged change, or one whose checks ahead an object change dropped.
            internal static bool Holds(Scene scene, string modelPath)
            {
                using var walk = new SceneWalk(scene, modelPath);
                walk.Step(null, 0);
                return walk.holds;
            }
        }

        [ThreadStatic] static Project current;

        // How often the open scenes that changed are read again in slices before a step takes what is known of them.
        const int SceneLooks = 4;

        /// <summary>
        /// What one change reads ahead of its plan in <see cref="Stages"/>, so that the plan finds it read instead of reading
        /// it in one main-thread step: <see cref="Gather"/> on the main thread a few ms a step, then <see cref="Scan"/> on a
        /// worker over the project's files (no Unity object). The plan takes what it finds only while nothing changed since.
        /// </summary>
        internal interface IAhead
        {
            IEnumerator<float> Gather();
            void Scan(FileIdRebind.ProjectFiles files, CancellationToken token);
        }

        // Every save of this class: the assets' unsaved edits to their files, then the project's files as a staged change
        // read them brought up to date, so its checks and rebind read what was just saved.
        // Between a change's stages only the users are looked at again (no listing of the project on the main thread);
        // the commit, which plans the change again before it writes, brings the whole index up to date, once however many
        // of its checks save first and find nothing to save.
        static void SaveAssets()
        {
            // One call of Unity's: it writes what is unsaved and asks every asset for it, a second on a large project.
            UiJob.UnityCall("AssetDatabase.SaveAssets");
            AssetDatabase.SaveAssets();
            UiJob.Doing("looking again at the files that use the model");
            var files = current?.files;
            if (files != null)
            {
                if (current.whole) files.Refresh();
                else files.RefreshUsers();
            }
            UiJob.Doing("the change's own checks");
        }

        // One change of the file in its three parts: Read (main thread, in steps), Edit (any thread, no Unity object)
        // and Commit (main thread: the save, the imports and the rebind, which must not stop half way).
        sealed class Running : IDisposable
        {
            internal Plan plan;
            internal Outcome outcome;
            Dictionary<(string path, string kind), long> oldIds;
            Dictionary<string, (long id, string name)> oldMeshes;
            FbxSourceDocument document;
            // The edited file as the worker wrote it out, beside the one it replaces, and the maps it names; null when the
            // commit writes the document itself.
            string writtenOut;
            List<string> namedMaps;
            // What the project saves an FBX as, read for the worker; null when the edit is not on one.
            FbxWriteSettings? saved;
            volatile bool disposed;
            // Held while the worker hands its edit over, and while the change is given up: one of the two drops the edit.
            readonly object handover = new object();
            internal string signature;
            (long length, long written) source;

            // The file as it was read: a save from elsewhere meanwhile (a DCC tool) changes one of the two.
            static (long length, long written) Fingerprint(string path)
            {
                var file = new System.IO.FileInfo(path);
                return file.Exists ? (file.Length, file.LastWriteTimeUtc.Ticks) : (-1, 0);
            }

            internal Running(Plan plan, Outcome outcome)
            {
                this.plan = plan;
                this.outcome = outcome;
            }

            internal IEnumerator<float> Read()
            {
                // The rebind rewrites the saved files and reimports them: an asset's unsaved edits go
                // to its file first, or the reimport would drop them (scenes and Prefab Mode are refused above).
                SaveAssets();
                yield return 0.4f;
                oldIds = ObjectIds(plan);
                yield return 0.7f;
                var newPaths = plan.nodes.ToDictionary(n => n.transform, n => n.newPath, SameNode.Instance);
                oldMeshes = NodeMeshes(plan.model, t => newPaths.TryGetValue(t, out string p) ? p : null);
                if (plan.detached.Count > 0 && plan.tags == null)
                {
                    var importer = AssetImporter.GetAtPath(plan.modelPath) as ModelImporter;
                    // A trial import of the model, which Unity runs in one call.
                    try { plan.tags = FbxChannelWrite.ImportTagged(plan.modelPath, importer != null && importer.swapUVChannels, out _); }
                    catch (InvalidOperationException error)
                    {
                        outcome.refusal ??= "the model's corners could not be read back from a trial import: " + error.Message;
                    }
                    yield return 0.85f;
                }
                plan.Take();
                signature = plan.Signature();
                source = Fingerprint(plan.physicalPath);
                if (current != null && current.sliced) saved = FbxWriteSettings.FromProject();
                yield return 1f;
            }

            internal void Edit(System.Threading.CancellationToken token)
            {
                if (!outcome.Done) return;
                FbxSourceDocument edited = null;
                string file = null;
                var maps = new List<string>();
                bool kept = false;
                try
                {
                    edited = EditFile(plan, token);
                    if (CanWriteOut(edited))
                    {
                        file = plan.physicalPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        edited.SaveForImport(file, maps.AddRange);
                        token.ThrowIfCancellationRequested();
                    }
                    lock (handover)
                    {
                        // Cancelled and left behind meanwhile: the job is over, nobody saves this.
                        if (disposed) return;
                        document = edited;
                        writtenOut = file;
                        namedMaps = maps;
                        kept = true;
                    }
                    if (plan.ClipWarning(token) is string clips) outcome.warnings.Add(clips);
                }
                catch (Exception ex) when (ex is FbxStructureRefusalException || ex is InvalidOperationException || ex is System.IO.IOException)
                {
                    outcome.refusal = ex.Message;
                }
                finally
                {
                    if (!kept)
                    {
                        edited?.Dispose();
                        DropWrittenOut(file);
                    }
                }
            }

            // Whether the worker can write the file: the document is written as the container it was read from, so only where
            // the project saves as that one, and not where maps leave the file with the save (they become assets, on the
            // main thread).
            bool CanWriteOut(FbxSourceDocument edited)
                => saved.HasValue && edited.Binary == saved.Value.Binary && !edited.EmbedsMedia;

            /// <summary>
            /// Whether the write has frames of the editor before the file is replaced: in a job, an edit the worker could not write
            /// out (<see cref="CanWriteOut"/>) is written out by the steps of its save.
            /// </summary>
            internal bool WritesOutInSteps => outcome.Done && document != null && writtenOut == null && current != null && current.sliced;

            // The file with the edit in it takes the place of the model's, in the last step, right after lastLook (an exception
            // of it leaves the model as it was). The maps it names are imported before it, as in any other save, so that a map
            // that fails its import leaves the model as it was. lookAgain, when the write has frames before that step, brings
            // what lastLook asks up to date a few ms a step.
            IEnumerator<float> SavingEdited(Func<IEnumerator<float>> lookAgain, Action lastLook)
            {
                if (writtenOut == null)
                {
                    bool inSteps = WritesOutInSteps;
                    if (inSteps) document.BeforeReplaceSteps = lookAgain;
                    document.BeforeReplace = lastLook;
                    using var save = document.SaveAtomicSteps(plan.physicalPath, null, inSteps);
                    while (save.MoveNext()) yield return save.Current;
                    yield break;
                }
                lastLook();
                FbxExternalMedia.ImportMedia(namedMaps);
                FbxExport.ReplaceAtomically(plan.physicalPath, temporary => System.IO.File.Move(writtenOut, temporary));
            }

            static void DropWrittenOut(string file)
            {
                if (file == null) return;
                try { System.IO.File.Delete(file); }
                catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
                {
                    UvtLog.Warn($"[FBX Rename] The temporary file '{file}' could not be removed ({ex.Message}); it can be deleted by hand");
                }
            }

            internal void Refuse(string why)
            {
                outcome.refusal ??= why;
                Dispose();
            }

            internal void Commit()
            {
                UiJob.RunToEnd(Committing());
            }

            // How long each step of the write held the editor, for one line at its end: which of Unity's calls to look at next.
            readonly List<(string what, long ms)> commitTimes = new List<(string, long)>();
            System.Diagnostics.Stopwatch commitClock;

            void Timed(string what)
            {
                commitTimes.Add((what, commitClock.ElapsedMilliseconds));
                commitClock.Restart();
            }

            // Why the file may not be replaced as things stand now, or null.
            string LateRefusal()
            {
                // Saving assets can run editor callbacks which edit scene references. Check after those callbacks too.
                SaveAssets();
                // The editor was the user's while the worker edited: a scene holding the model may have unsaved changes
                // now, or a prefab using it be open, which the reimport and the scene reload would drop. Asked again here.
                string late = OpenWorkRefusal(plan.modelPath, outcome.unsavedScenes);
                if (late != null) return late + "; the FBX is left as it was";
                // The FBX saved from elsewhere since it was read: the edit is of the older file, and would replace the newer one.
                return Fingerprint(plan.physicalPath) == source ? null
                    : $"'{plan.modelPath}' was saved by another program while it was edited; run it again. The FBX is left as it was";
            }

            // The files the write changes as they were before it, from the step that replaces the FBX on; and what of the
            // replacement's own work was left undone (the file is the new one all the same).
            FileBackup filesBefore;
            FbxExport.PostCommitException unfinished;

            /// <summary>The edited file took the model's place (the backup is made in that step), or an error of that step refused it.</summary>
            internal bool Replaced => filesBefore != null;

            // The last checks and the edited file put in the model's place, in the last step. Refused, or stopped before that
            // step, the model is as it was and no backup is kept.
            IEnumerator<float> Replacing(Func<IEnumerator<float>> lookAgain, Func<string> plannedAgain)
            {
                bool inSteps = WritesOutInSteps, replaced = false;
                string refused = null;
                void LastLook()
                {
                    // Frames of the editor have passed since the checks before: everything is asked once more.
                    if (inSteps) refused = plannedAgain?.Invoke() ?? LateRefusal();
                    if (refused != null) throw new FbxStructureRefusalException(refused);
                    // Every file the write changes is copied as it was the moment before it is written: the FBX with its .meta
                    // (the mesh IDs) and the sidecar here, each scene and prefab the rebind rewrites as it writes it. Undo
                    // cannot bring files back; the backup can (Library/MeshLab/Backups, its README says how).
                    filesBefore = FileBackup.Begin($"reStruct write of '{plan.modelPath}'", plan.modelPath);
                    filesBefore.Add(plan.physicalPath);
                    filesBefore.Add(SidecarStore.PathFor(plan.modelPath));
                }
                try
                {
                    refused = LateRefusal();
                    if (refused != null)
                    {
                        outcome.refusal = refused;
                        yield break;
                    }
                    using var save = SavingEdited(lookAgain, LastLook);
                    while (true)
                    {
                        bool more = false;
                        commitClock.Start();
                        try { more = save.MoveNext(); }
                        catch (FbxExport.PostCommitException ex) { unfinished = ex; }
                        catch (Exception ex) when (refused != null || ex is FbxStructureRefusalException || ex is InvalidOperationException || ex is System.IO.IOException)
                        {
                            outcome.refusal = refused ?? ex.Message;
                            // A map taken out of the file for this write that could not be removed again is named in the error.
                            if (outcome.refusal != ex.Message) UvtLog.Warn($"[FBX Rename] '{plan.modelPath}': {ex.Message}");
                            // Nothing was written: no backup to keep.
                            filesBefore?.Discard();
                            yield break;
                        }
                        // Only the steps' own time is counted, not the editor's frames between them.
                        commitClock.Stop();
                        if (!more) break;
                        yield return save.Current;
                    }
                    replaced = true;
                }
                finally
                {
                    Dispose();
                    if (!replaced) filesBefore?.Dispose();
                }
            }

            /// <summary>
            /// The write in steps, the editor drawing between them: the last checks and the FBX saved, the model imported (and
            /// once more when a mesh took another name than foreseen), each file using the model rebound, each rewritten file imported, each
            /// scene opened again. Each of Unity's own calls (an import, a scene opened) holds the editor while it runs and
            /// cannot be split; no two are in one step. Past the save, Cancel waits for the end: the file is changed, and
            /// what uses it must follow.
            /// <para>
            /// An edited file still to be written out (<see cref="WritesOutInSteps"/>) is written on a worker, the editor the
            /// user's meanwhile: then the open scenes are read again (<paramref name="lookAgain"/>), and the change is planned
            /// again (<paramref name="plannedAgain"/> says why it may not be written, or null) and every check made once more in
            /// the step that puts the file in place.
            /// </para>
            /// </summary>
            internal IEnumerator<float> Committing(Func<IEnumerator<float>> lookAgain = null, Func<string> plannedAgain = null)
            {
                if (!outcome.Done || document == null) yield break;
                commitClock = System.Diagnostics.Stopwatch.StartNew();
                using (var replacing = Replacing(lookAgain, plannedAgain))
                    while (replacing.MoveNext()) yield return .1f * replacing.Current;
                if (!outcome.Done) yield break;
                using var backup = filesBefore;
                Timed("checks and the FBX saved");
                // The file is replaced: what fails from here on fails with the FBX already changed, and a Cancel waits.
                using var hold = UiJob.HoldCancel();
                commitClock.Stop();
                yield return .1f;
                using (var after = AfterSave(backup, unfinished))
                    while (true)
                    {
                        bool more;
                        commitClock.Start();
                        try { more = after.MoveNext(); }
                        catch (Exception ex) when (!(ex is OperationCanceledException) && !(ex is OutOfMemoryException))
                        {
                            backup.AddNote("The write failed after the FBX was replaced: " + ex.Message);
                            outcome.backup = backup.Folder;
                            throw new FbxExport.PostCommitException(ex.Message, ex);
                        }
                        commitClock.Stop();
                        if (!more) break;
                        yield return .1f + .9f * after.Current;
                    }
                foreach (string file in outcome.rebound) backup.AddNote($"'{file}' rewritten (references to the model's objects rebound)");
                foreach (string warning in outcome.warnings) backup.AddNote(warning);
                outcome.backup = backup.Folder;
                foreach (string failure in backup.CopyFailures()) outcome.warnings.Add($"backup: {failure}");
                long total = commitTimes.Sum(t => t.ms);
                if (total > 50)
                    UvtLog.Info($"[FBX Rename] '{plan.modelPath}': the write's steps held the editor {total} ms: " +
                        string.Join(", ", commitTimes.Select(t => $"{t.what} {t.ms} ms")));
            }

            // The importer's name table and the sidecar take the meshes' names, each mesh keeping its ID under its new one.
            // The sidecar's go from what they were before the write: a mesh foreseen under the name another one bears cannot
            // be told from that one by it.
            void NameMeshes(ModelImporter importer, SidecarMeshNames before, Dictionary<long, (string oldName, string newName)> foreseen,
                Dictionary<long, (string oldName, string newName)> otherwise = null)
            {
                var meshes = otherwise ?? foreseen;
                if (meshes.Count == 0) return;
                plan.meshNames.Clear();
                foreach (var (id, name) in oldMeshes.Values)
                {
                    if (otherwise != null && otherwise.TryGetValue(id, out var now)) plan.meshNames[name] = now.newName;
                    else if (foreseen.TryGetValue(id, out var names)) plan.meshNames[name] = names.newName;
                }
                var data = SidecarStore.Load(plan.modelPath);
                if (data != null && before.Take(data, plan.meshNames)) SidecarStore.Save(data);
                KeepMeshIds(importer, meshes);
            }

            // After the FBX is saved: the import, the rebind and the reloads, one Unity call a step.
            IEnumerator<float> AfterSave(FileBackup backup, FbxExport.PostCommitException unfinished)
            {
                string modelPath = plan.modelPath;
                outcome.renamed = plan.hierarchySteps?.Count ?? (plan.changed.Count + (!(plan.mergeInto is null)
                    || !(plan.aligned is null) || !(plan.scaled is null) || plan.modelScale > 0 ? 1 : 0) + plan.splitParts.Count);
                // The sidecar's node paths are read by the import (collision placed at the root): they follow first.
                DropFromSidecar(plan, outcome.warnings);
                RenameInSidecar(plan, null);
                // The file is written, but not all that goes with it is done: the import waits until what the message names is
                // done by hand. Without its .meta the model would take a new GUID.
                if (unfinished != null) throw unfinished;
                var importer = (ModelImporter)AssetImporter.GetAtPath(modelPath);
                // The meshes of the renamed nodes keep their IDs through the name table, set before the one import.
                var foreseen = MeshesToRename(plan, oldMeshes);
                var namesBefore = new SidecarMeshNames(SidecarStore.Load(modelPath));
                NameMeshes(importer, namesBefore, foreseen);
                Reimport(importer);
                Timed("the model's import");
                yield return .3f;
                // Unity names a mesh after a node that shows it, so the import has the last word: a mesh it named otherwise
                // than foreseen (several nodes show it), or gave another ID, gets its ID under that name in one more import.
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
                var shownAt = PathsOf(IndexModel(model.transform));
                var otherwise = MeshesNamedOtherwise(oldMeshes, NodeMeshes(model, t => shownAt[t]), foreseen);
                if (otherwise.Count > 0)
                {
                    NameMeshes(importer, namesBefore, foreseen, otherwise);
                    Reimport(importer);
                    Timed("the import again for the mesh IDs");
                    yield return .45f;
                }

                // What the rebind makes of the files that use the model, worked out on a worker: the last step, which no edit
                // may come into, then only writes it (Apply goes over a file that changed since again).
                if (current != null && current.sliced && current.files != null)
                    using (var rebind = FileIdRebind.ApplyAhead(current.files, AssetDatabase.AssetPathToGUID(modelPath),
                        MovedIds(modelPath, oldIds, new List<string>()), plan.Removal, .45f))
                        while (rebind.MoveNext()) yield return rebind.Current;
                // An asset changed in the frames above drops what is known of the open scenes: they are read again a few ms a
                // step, so that only a scene that holds the model is saved below. From the last look on it is one step.
                if (current != null)
                    using (var again = current.LookAgain())
                        while (again.MoveNext()) yield return .5f;
                // A scene the user changed since the last look (the frames of the steps above) would lose that change when
                // its file is rebound and it is opened again: saved now, its file as it was kept in the backup.
                // An asset edited in the frames since the save (a prefab, a ScriptableObject) goes to its file first: the rebind
                // then rewrites that file and its import keeps the edit.
                SaveAssets();
                // Every loaded scene that changed and holds the model or whose file names it, gathered here on its own (not
                // through OpenWorkRefusal, which stops at an untitled scene or an open prefab and gives no list then).
                Undo.FlushUndoRecordObjects();
                var changed = new List<(string path, bool unread)>();
                var known = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var scene = SceneManager.GetSceneAt(i);
                    if (!scene.isLoaded || !scene.isDirty) continue;
                    bool untitled = string.IsNullOrEmpty(scene.path);
                    if (!Holds(scene, modelPath) && (untitled || !Uses(scene.path, modelPath, known))) continue;
                    // Changed at each look above: counted as holding the model, and the result says that it was not read.
                    bool unread = current != null && !current.scenes.ContainsKey(scene.SessionId());
                    // An untitled scene has no file the rebind rewrites or reloads: nothing of it is lost, its objects keep what
                    // the import gives them, and the result says so.
                    if (untitled)
                    {
                        outcome.warnings.Add((unread ? "an untitled scene kept changing while the FBX was written, so it could not be checked for the model"
                                : "an untitled scene holding the model changed while the FBX was written") +
                            ": it has no file to rebind, so its objects of the model follow the import alone; check its instances of the model");
                        continue;
                    }
                    changed.Add((scene.path, unread));
                }
                foreach (var (path, unread) in changed)
                {
                    var scene = SceneManager.GetSceneByPath(path);
                    if (!scene.IsValid() || !scene.isLoaded || !scene.isDirty) continue;
                    backup.Add(path);
                    // Not saved, its change would be lost to the rebind and the reload: the rebind stops here, the backup
                    // holds the FBX and every file as it was, and the error says so (FbxExport.PostCommitException).
                    if (!EditorSceneManager.SaveScene(scene))
                        throw new InvalidOperationException($"the scene '{path}' changed while the FBX was written and could not be saved, so its file was not rebound; " +
                            "save it, then put the FBX back from the backup or run the change again");
                    outcome.warnings.Add($"the scene '{path}' {(unread ? "kept changing while the FBX was written, so it could not be checked for the model" : "changed while the FBX was written")}: " +
                        "it was saved before its file was rebound (the backup holds its file as it was before the write)");
                }
                if (changed.Count > 0) Timed("scenes changed meanwhile saved");

                UiJob.Doing("rebinding the scenes and prefabs");
                var moved = MovedIds(modelPath, oldIds, outcome.warnings);
                outcome.rebound.AddRange(FileIdRebind.Apply(AssetDatabase.AssetPathToGUID(modelPath), moved, outcome.warnings,
                    plan.Removal, outcome.warnings));
                Timed($"{outcome.rebound.Count} file(s) rebound");
                // Every rewritten file imported and every loaded scene among them opened again in this same step: an edit of
                // one of them in a frame between the rewrite and its import or reload (a scene, a ScriptableObject held in
                // memory) would be lost to it.
                ImportRewritten(outcome.rebound, outcome.warnings);
                if (outcome.rebound.Count > 0) Timed("the rebound files' imports and their scenes opened again");
                // Names as taken before the write: the import has replaced the model's objects since.
                string what = plan.removedWords != null ? plan.removedWords
                    : plan.detached.Count > 0 ? $"picked pieces taken out to {(plan.detachedGroup != null ? $"'{plan.detachedGroup}': " : "")}{string.Join(", ", plan.splitParts)}"
                    : !(plan.split is null) ? $"'{plan.NameOf(plan.split)}' split into {plan.splitParts.Count} piece(s): {string.Join(", ", plan.splitParts)}"
                    : string.Join(", ", plan.changed.Select(n => $"'{n.oldName}' -> '{n.newName}'"));
                UvtLog.Info($"[FBX Rename] '{modelPath}': {what}; {outcome.rebound.Count} scene/prefab file(s) rebound");
                foreach (string warning in outcome.warnings) UvtLog.Warn($"[FBX Rename] '{modelPath}': {warning}");
                plan.afterImport?.Invoke();
                yield return 1f;
            }

            public void Dispose()
            {
                lock (handover)
                {
                    disposed = true;
                    document?.Dispose();
                    document = null;
                    DropWrittenOut(writtenOut);
                    writtenOut = null;
                }
            }
        }

        // ── Plan ──

        static Plan MakePlan(string modelPath, IReadOnlyList<Change> changes, out string refusal)
        {
            var plan = new Plan { modelPath = modelPath };
            refusal = ModelRefusal(modelPath, changes);
            if (refusal != null) return plan;
            plan.model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            var names = new Dictionary<Transform, string>();
            foreach (var change in changes)
            {
                refusal = ChangeRefusal(plan.model.transform, change, names);
                if (refusal != null) return plan;
            }
            string Named(Transform t) => names.TryGetValue(t, out string n) ? n : t.name;
            var before = PathsOf(IndexModel(plan.model.transform));
            foreach (var (t, newPath) in IndexModel(plan.model.transform, Named, _ => true).Entries.Skip(1))
            {
                var node = new Node { transform = t, oldName = t.name, newName = Named(t), oldPath = before[t], newPath = newPath };
                plan.nodes.Add(node);
                plan.paths[node.oldPath] = node.newPath;
                if (node.newName == node.oldName) continue;
                plan.changed.Add(node);
            }
            refusal = SiblingRefusal(names);
            return plan;
        }

        static string ModelRefusal(string modelPath, IReadOnlyList<Change> changes)
        {
            if (changes != null && changes.Count == 0) return "no node to rename";
            if (string.IsNullOrEmpty(modelPath) || !modelPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
                return $"'{modelPath}' is not an FBX";
            if (!(AssetImporter.GetAtPath(modelPath) is ModelImporter) || AssetDatabase.LoadAssetAtPath<GameObject>(modelPath) == null)
                return $"'{modelPath}' is not an imported model";
            if (!modelPath.StartsWith("Assets/", StringComparison.Ordinal)) return $"'{modelPath}' is not in the project's Assets folder";
            if (!FileIdRebind.ProjectIsText)
                return "the project does not save its assets as text (Project Settings > Editor > Asset Serialization: Force Text), " +
                    "so the scenes and prefabs that use the model could not follow the rename";
            // A scene's baked lighting (LightingData.asset, binary by design) is made again by the next light bake.
            var dependents = FileIdRebind.BinaryDependents(modelPath);
            var binary = dependents.Where(f => !FileIdRebind.RemadeByUnity(f)).ToList();
            NoteBakedLighting(modelPath, dependents.Where(FileIdRebind.RemadeByUnity).ToList());
            if (binary.Count > 0)
                return $"{binary.Count} scene/prefab file(s) that use the model are saved as binary ({string.Join(", ", binary.Take(3))}); " +
                    "they could not follow the rename. Reserialize them as text first";
            return null;
        }

        static readonly HashSet<string> lightingNoted = new HashSet<string>(StringComparer.Ordinal);

        // Baked lighting that uses the model keeps what it baked for the model's objects as they were: said once a session
        // per model and scenes, since only a light bake writes it again (it is binary by design, never rewritten here).
        static void NoteBakedLighting(string modelPath, List<string> lighting)
        {
            if (lighting.Count == 0 || !lightingNoted.Add(modelPath + "|" + string.Join("|", lighting))) return;
            UvtLog.Warn($"[reStruct] '{System.IO.Path.GetFileName(modelPath)}' is used by the baked lighting of {lighting.Count} scene(s) " +
                $"({string.Join(", ", lighting.Take(3))}): after this change their lightmaps may not match the model until the lighting is baked again.");
        }

        static string ChangeRefusal(Transform root, Change change, Dictionary<Transform, string> names)
        {
            if (string.IsNullOrEmpty(change.path) || change.path == ".")
                return "the model's root takes the file's name; rename the file instead";
            var node = CollisionHierarchyAnalyzer.Find(root, change.path);
            if (node == null) return $"'{CollisionHierarchyAnalyzer.NodeName(change.path)}' is not a node of the model";
            if (names.ContainsKey(node)) return $"'{node.name}' is renamed twice";
            string problem = NameProblem(change.name);
            if (problem != null) return problem;
            names[node] = change.name;
            return null;
        }

        // Two children of one parent named alike could not be told apart by their path.
        static string SiblingRefusal(Dictionary<Transform, string> names)
        {
            foreach (var parent in names.Keys.Select(t => t.parent).Distinct())
            {
                var clash = parent.Cast<Transform>()
                    .GroupBy(c => names.TryGetValue(c, out string n) ? n : c.name, StringComparer.Ordinal)
                    .FirstOrDefault(g => g.Count() > 1 && g.Any(names.ContainsKey));
                if (clash != null) return $"'{parent.name}' would have two children named '{clash.Key}'";
            }
            return null;
        }

        // A scene or prefab that holds the model and is open with unsaved changes would lose its
        // overrides of the renamed objects: its file is rebound, but what is open is not.
        static string OpenWorkRefusal(string modelPath) => OpenWorkRefusal(modelPath, null);

        // As above; unsaved takes the paths of the saved scenes whose unsaved changes alone refuse it (none when an untitled
        // scene or an open prefab does): saving them lets the change go on.
        static string OpenWorkRefusal(string modelPath, List<string> unsaved)
        {
            // A property edit and commit can occur before the next changesPublished event. The staged project's Undo
            // callback observes these pending records now, before any cached scene answer is trusted.
            Undo.FlushUndoRecordObjects();
            string refusal = null;
            var known = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || !(scene.isDirty || string.IsNullOrEmpty(scene.path))) continue;
                // What is open no longer holding the model is not enough: while its saved file still names the model, the
                // rebind may rewrite that file and the reload after it would drop the unsaved edits. Saved first, then.
                if (!Holds(scene, modelPath) && (string.IsNullOrEmpty(scene.path) || !Uses(scene.path, modelPath, known))) continue;
                if (string.IsNullOrEmpty(scene.path))
                {
                    unsaved?.Clear();
                    return "an unsaved scene holds the model; save it first";
                }
                refusal ??= $"the scene '{scene.name}' holds the model and has unsaved changes; save it first";
                if (unsaved == null) return refusal;
                unsaved.Add(scene.path);
            }
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            // Through the project's files a staged change read (no dependency walk of the asset); else its dependencies.
            string prefab = stage != null && Uses(stage.assetPath, modelPath, new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase))
                ? $"the prefab '{System.IO.Path.GetFileNameWithoutExtension(stage.assetPath)}' that uses the model is open; close it first"
                : null;
            if (refusal == null) return prefab;
            // Saving the scenes would not be enough while the prefab stays open: no offer to save them, both said.
            if (prefab != null)
            {
                unsaved.Clear();
                refusal += "; and " + prefab;
            }
            return refusal;
        }

        // A staged change keeps its negative baseline and revisits changed objects; a positive answer needs its witness
        // to still hold the model. A late structural change needs one new walk, whose answer is kept for the next check.
        static bool Holds(Scene scene, string modelPath)
        {
            var project = current;
            if (project != null && string.Equals(project.modelPath, modelPath, StringComparison.OrdinalIgnoreCase))
                return project.Answer(scene) ?? project.ReadNow(scene);
            return SceneWalk.Holds(scene, modelPath);
        }

        // Whether an asset uses the model: is it, or a file that names it, or names one that does. The project's files
        // as a staged change read them when it has them, else the asset's dependencies.
        static bool Uses(string asset, string modelPath, Dictionary<string, bool> known)
        {
            if (string.IsNullOrEmpty(asset)) return false;
            if (string.Equals(asset, modelPath, StringComparison.OrdinalIgnoreCase)) return true;
            if (known.TryGetValue(asset, out bool uses)) return uses;
            var project = current;
            var files = project != null && string.Equals(project.modelPath, modelPath, StringComparison.OrdinalIgnoreCase) ? project.files : null;
            string g = files != null ? AssetDatabase.AssetPathToGUID(asset) : null;
            // An asset the index does not list (a package's), one whose chain passes through a package's prefab or asset, or
            // a binary one whose dependencies it has not read, is asked about by itself.
            // A positive index answer needs no traversal of every other dependency of the asset.
            uses = files != null && !string.IsNullOrEmpty(g) && files.Covers(g);
            if (!uses && !(files != null && !string.IsNullOrEmpty(g) && !files.BinaryUnread.Contains(asset)
                && FileIdRebind.IndexAnswers(asset)))
                uses = AssetDatabase.GetDependencies(asset, true).Contains(modelPath, StringComparer.OrdinalIgnoreCase);
            known[asset] = uses;
            return uses;
        }

        // ── IDs ──

        // Each object of the model by its node's new path and its kind, with its ID now.
        static Dictionary<(string path, string kind), long> ObjectIds(Plan plan)
        {
            var ids = new Dictionary<(string, string), long>();
            foreach (var node in plan.nodes)
                foreach (var (kind, obj) in Objects(node.transform))
                    if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out _, out long id)) ids[(node.newPath, kind)] = id;
            return ids;
        }

        // A node's GameObject and components, each by its type and its place among the components of that type.
        static IEnumerable<(string kind, UnityEngine.Object obj)> Objects(Transform node)
        {
            yield return ("GameObject", node.gameObject);
            var mesh = node.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh
                : node.TryGetComponent<SkinnedMeshRenderer>(out var skinned) ? skinned.sharedMesh : null;
            if (mesh != null && EditorUtility.IsPersistent(mesh)) yield return (MeshKind, mesh);
            var seen = new Dictionary<Type, int>();
            foreach (var component in node.GetComponents<Component>())
            {
                if (component == null) continue;
                var type = component.GetType();
                seen.TryGetValue(type, out int index);
                seen[type] = index + 1;
                yield return ($"{type.FullName}#{index}", component);
            }
        }

        // The name of each mesh the nodes show, by its ID.
        // Each mesh a node shows, by the node's path: its ID and name.
        static Dictionary<string, (long id, string name)> NodeMeshes(GameObject model, Func<Transform, string> pathOf)
        {
            var meshes = new Dictionary<string, (long, string)>(StringComparer.Ordinal);
            foreach (var t in model.GetComponentsInChildren<Transform>(true).Where(t => t != model.transform))
            {
                var mesh = Objects(t).Where(o => o.kind == MeshKind).Select(o => o.obj).FirstOrDefault();
                string path = pathOf(t);
                if (path != null && mesh != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out _, out long id)) meshes[path] = (id, mesh.name);
            }
            return meshes;
        }

        // The model's objects whose IDs the import changed, old ID to new.
        static Dictionary<long, long> MovedIds(string modelPath, Dictionary<(string path, string kind), long> oldIds, List<string> warnings)
        {
            var moved = new Dictionary<long, long>();
            var now = CurrentIds(AssetDatabase.LoadAssetAtPath<GameObject>(modelPath));
            foreach (var pair in oldIds)
            {
                if (!now.TryGetValue(pair.Key, out long id))
                    warnings.Add($"'{CollisionHierarchyAnalyzer.NodeName(pair.Key.path)}' ({pair.Key.kind.Split('#')[0]}) is not in the import any more; what used it is left as it was");
                else if (id != pair.Value) moved[pair.Value] = id;
            }
            return moved;
        }

        // The meshes the import will name after their renamed node, by their ID: their old and new names. Unity names a mesh
        // after a node that shows it, and a mesh named after this one is taken to be so again: only the import can tell
        // where several nodes show it.
        static Dictionary<long, (string oldName, string newName)> MeshesToRename(Plan plan, Dictionary<string, (long id, string name)> meshes)
        {
            var renamed = new Dictionary<long, (string, string)>();
            foreach (var node in plan.changed)
                if (meshes.TryGetValue(node.newPath, out var mesh) && mesh.name == node.oldName)
                    renamed[mesh.id] = (mesh.name, node.newName);
            return renamed;
        }

        // The meshes the import named otherwise than foreseen, or gave another ID under the name foreseen, by the ID they had:
        // the name foreseen (the one a mesh had, where no other was) and the import's.
        static Dictionary<long, (string oldName, string newName)> MeshesNamedOtherwise(Dictionary<string, (long id, string name)> before,
            Dictionary<string, (long id, string name)> after, Dictionary<long, (string oldName, string newName)> foreseen)
        {
            var otherwise = new Dictionary<long, (string, string)>();
            foreach (var pair in before)
            {
                var (id, name) = pair.Value;
                if (!after.TryGetValue(pair.Key, out var now) || otherwise.ContainsKey(id)) continue;
                bool renamed = foreseen.TryGetValue(id, out var names);
                string wanted = renamed ? names.newName : name;
                if (now.name != wanted || (renamed && now.id != id)) otherwise[id] = (wanted, now.name);
            }
            return otherwise;
        }

        // Each object of the model by its node's path and its kind, with its ID.
        static Dictionary<(string path, string kind), long> CurrentIds(GameObject model)
        {
            var ids = new Dictionary<(string, string), long>();
            foreach (var (t, path) in IndexModel(model.transform).Entries.Skip(1))
                foreach (var (kind, obj) in Objects(t))
                    if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out _, out long id)) ids[(path, kind)] = id;
            return ids;
        }

        // The importer gives a mesh the ID its name table holds for the mesh's name: the renamed
        // meshes keep theirs, and everything that uses one (also in binary assets) keeps it.
        static void KeepMeshIds(ModelImporter importer, Dictionary<long, (string oldName, string newName)> meshes)
        {
            var table = new SerializedObject(importer).FindProperty("m_InternalIDToNameTable");
            if (table == null) return;
            foreach (var pair in meshes)
            {
                for (int i = table.arraySize - 1; i >= 0; i--)
                {
                    var entry = table.GetArrayElementAtIndex(i);
                    var key = entry.FindPropertyRelative(First);
                    if (key.FindPropertyRelative(First).intValue == MeshClass &&
                        (key.FindPropertyRelative(Second).longValue == pair.Key || entry.FindPropertyRelative(Second).stringValue == pair.Value.newName))
                        table.DeleteArrayElementAtIndex(i);
                }
                table.arraySize++;
                var added = table.GetArrayElementAtIndex(table.arraySize - 1);
                added.FindPropertyRelative(First).FindPropertyRelative(First).intValue = MeshClass;
                added.FindPropertyRelative(First).FindPropertyRelative(Second).longValue = pair.Key;
                added.FindPropertyRelative(Second).stringValue = pair.Value.newName;
            }
            table.serializedObject.ApplyModifiedPropertiesWithoutUndo();
        }

        // ── The file ──

        // The file loaded and edited as the plan says, not saved. No Unity object is touched (Plan.Take ran
        // before), so this runs on a worker; Running.Committing puts the file in place on the main thread.
        static FbxSourceDocument EditFile(Plan plan, System.Threading.CancellationToken token)
        {
            var document = FbxSourceDocument.Load(plan.physicalPath);
            try
            {
                token.ThrowIfCancellationRequested();
                EditDocument(document, plan);
                token.ThrowIfCancellationRequested();
                return document;
            }
            catch
            {
                document.Dispose();
                throw;
            }
        }

        static void EditDocument(FbxSourceDocument document, Plan plan)
        {
            var root = ImportRoot(document.Scene, plan.preserveHierarchy);
            if (plan.hierarchySteps != null) { EditHierarchy(document, root, plan); return; }
            // Read before any node is renamed: a path names the nodes above it as the import shows them now.
            var nodes = IndexAsImported(root);
            var found = plan.changed.Select(n => (node: n, fbx: nodes.Find(n.oldPath)
                ?? throw new FbxStructureRefusalException($"'{n.oldName}' was not found in the FBX at the place the import shows it"))).ToList();
            // Of same-named siblings the import numbers all but the first: one renamed or taken out would have the others
            // numbered anew, and what uses them would lose them. They take the names they are seen under into the file.
            var leaving = found.Select(f => f.fbx).Concat(plan.mergedAway.Select(t => NodeOf(nodes, plan, t))).ToLookup(n => n.GetParent(), n => n.GetName());
            foreach (var names in leaving) NameChildrenAsImported(names.Key, new HashSet<string>(names, StringComparer.Ordinal));
            foreach (var (node, fbx) in found)
            {
                var mesh = fbx.GetMesh();
                // The mesh takes the new name only where it is this node's own and named after it.
                if (mesh != null && mesh.GetName() == node.oldName && mesh.GetNodeCount() == 1)
                    mesh.SetName(node.newName);
                fbx.SetName(node.newName);
            }
            if (!(plan.split is null)) SplitNode(document, nodes, plan);
            if (plan.detached.Count > 0) DetachNodes(document, nodes, plan);
            if (!(plan.mergeInto is null)) MergeNodes(document, nodes, plan, plan.preserveHierarchy);
            if (!(plan.aligned is null)) AlignNode(nodes, plan);
            if (!(plan.scaled is null)) ScaleNode(nodes, plan);
            if (plan.modelScale > 0) ScaleModel(root, plan);
        }

        // The file's node for one of the plan's, by the path it had when the file was read.
        static FbxNode NodeOf(HierarchyPaths<FbxNode> nodes, Plan plan, Transform t)
        {
            string path = plan.PathOf(t);
            return (path == "." ? null : nodes.Find(path))
                ?? throw new FbxStructureRefusalException($"'{plan.NameOf(t)}' was not found in the FBX at the place the import shows it");
        }

        // The kept node's mesh replaced by one holding its polygons and the others', placed in its space;
        // the others leave the file. The new mesh takes the old one's name, so Unity keeps its ID.
        static void MergeNodes(FbxSourceDocument document, HierarchyPaths<FbxNode> nodes, Plan plan, bool preserveHierarchy)
        {
            var kept = NodeOf(nodes, plan, plan.mergeInto);
            var others = plan.mergedAway.Select(t => NodeOf(nodes, plan, t)).ToList();
            foreach (var node in others.Prepend(kept))
            {
                string name = node.GetName();
                var mesh = node.GetMesh() ?? throw new FbxStructureRefusalException($"'{name}' shows no mesh in the FBX");
                if (mesh.GetNodeCount() != 1) throw new FbxStructureRefusalException($"the mesh of '{name}' is shown by {mesh.GetNodeCount()} nodes");
                if (FbxStructureEdit.HasDeformers(mesh)) throw new FbxStructureRefusalException($"'{name}' is skinned or deformed");
                if (FbxLayerChannels.NormalElement(mesh) == null && document.HasSmoothing(mesh.GetName()) == true)
                    throw new FbxStructureRefusalException($"'{name}' is shaded by smoothing groups alone, which a copy of its polygons cannot keep; export it with normals first");
                if (FbxPolygonChecks.Concave(mesh, minCorners: 5) > 0)
                    throw new FbxStructureRefusalException($"'{name}' has concave polygons of more than four corners, which the merge could not cut as Unity's import does; triangulate them first");
            }
            // The copy places the others where the file shows them now: a motion between them and the kept node would be lost.
            var keptChain = Chain(kept);
            foreach (var node in others)
            {
                var animated = Chain(node).Where(n => !keptChain.Contains(n)).Concat(keptChain.Where(n => !Chain(node).Contains(n)))
                    .FirstOrDefault(FbxStructureEdit.HasTransformAnimation);
                if (animated != null)
                    throw new FbxStructureRefusalException($"'{animated.GetName()}' is animated: '{node.GetName()}' moves against '{kept.GetName()}', which one mesh cannot keep");
            }
            // Unity takes the file's only top-level node as the model's root: going down to one would change it.
            var top = document.Scene.GetRootNode();
            int leavingTop = others.Count(n => n.GetParent() == top);
            if (!preserveHierarchy && leavingTop > 0 && top.GetChildCount() - leavingTop == 1)
                throw new FbxStructureRefusalException("the merge would leave one top node in the file, which Unity would import as the model's root");

            // A node without materials shows Unity's default one: next to a node with materials, its polygons would take one of those.
            var all = others.Prepend(kept).ToList();
            var bare = all.FirstOrDefault(n => n.GetMaterialCount() == 0);
            var dressed = all.FirstOrDefault(n => n.GetMaterialCount() > 0);
            if (bare != null && dressed != null)
                throw new FbxStructureRefusalException($"'{bare.GetName()}' has no material while '{dressed.GetName()}' has: its polygons would take another's material. Give it one first");
            // The kept node's materials, then each other one the others use, once.
            var materials = Enumerable.Range(0, kept.GetMaterialCount()).Select(kept.GetMaterial).ToList();
            int SlotOf(FbxSurfaceMaterial material)
            {
                if (material == null) return 0;
                int at = materials.FindIndex(m => m != null && material != null && m.Equals(material));
                if (at >= 0) return at;
                materials.Add(material);
                kept.AddMaterial(material);
                return materials.Count - 1;
            }
            var keptMesh = kept.GetMesh();
            var pieces = new List<FbxPolygonCopy.Piece>
            {
                new FbxPolygonCopy.Piece { mesh = keptMesh, uvNames = document.UvSetNames(keptMesh.GetName()) },
            };
            FbxPolygonCopy.Affine toKept;
            try { toKept = FbxPolygonCopy.Affine.Placement(kept).Inverse(); }
            catch (System.IO.InvalidDataException error) { throw new FbxStructureRefusalException($"'{kept.GetName()}': {error.Message}"); }
            foreach (var node in others)
            {
                var mesh = node.GetMesh();
                var map = Enumerable.Range(0, node.GetMaterialCount()).Select(i => SlotOf(node.GetMaterial(i))).ToList();
                pieces.Add(new FbxPolygonCopy.Piece
                {
                    mesh = mesh, uvNames = document.UvSetNames(mesh.GetName()), materialMap = map,
                    place = FbxPolygonCopy.Affine.Then(FbxPolygonCopy.Affine.Placement(node), toKept),
                });
            }
            if (materials.Count > 0) kept.SetShadingMode(FbxNode.EShadingMode.eTextureShading);
            FbxMesh made;
            try { made = FbxPolygonCopy.Build(document.Scene, keptMesh.GetName(), pieces, FbxPolygonCopy.KeepMaterials); }
            catch (System.IO.InvalidDataException error) { throw new FbxStructureRefusalException($"'{kept.GetName()}': {error.Message}"); }
            FbxStructureEdit.ReplaceMesh(keptMesh, made);
            foreach (var node in others) FbxStructureEdit.RemoveSubtree(node);
            // The copy carries the file's normals but no smoothing: it takes smoothing that follows them.
            document.RefreshMeshes();
            document.SmoothFromNormals(new List<FbxMesh> { made });
        }

        // A node and every node above it, up to the scene's root.
        static List<FbxNode> Chain(FbxNode node)
        {
            var chain = new List<FbxNode>();
            for (var at = node; at != null; at = at.GetParent()) chain.Add(at);
            return chain;
        }

        /// <summary>The most parts Split into Pieces makes of one mesh.</summary>
        internal const int MaxSplitParts = 64;

        // The split node's mesh as one mesh per element on new children; the node keeps no mesh.
        static void SplitNode(FbxSourceDocument document, HierarchyPaths<FbxNode> nodes, Plan plan)
        {
            string name = plan.NameOf(plan.split);
            var source = SplittableMesh(document, nodes, plan, plan.split, "split one that only it shows", "the split");
            var (node, mesh, groups, count) = (source.node, source.mesh, source.groups, source.count);
            if (count < 2) throw new FbxStructureRefusalException($"'{name}' is one piece: there is nothing to split");
            // A detailed model (bolts, rivets, handles) has hundreds of elements: as many nodes and meshes would hold the
            // editor for minutes and leave a hierarchy no one can work in.
            if (count > MaxSplitParts)
                throw new FbxStructureRefusalException($"'{name}' has {count} pieces, and Split into Pieces makes {MaxSplitParts} parts at most. " +
                    "Split a mesh with fewer pieces");
            var byGroup = new List<int>[count];
            for (int g = 0; g < count; g++) byGroup[g] = new List<int>();
            for (int p = 0; p < groups.Length; p++) byGroup[groups[p]].Add(p);
            string baseName = MeshNaming.SplitLodSuffix(name, out string lodSuffix);
            var taken = new HashSet<string>(Enumerable.Range(0, node.GetChildCount()).Select(i => node.GetChild(i).GetName()), StringComparer.Ordinal);
            var materials = Enumerable.Range(0, node.GetMaterialCount()).ToList();
            var made = new List<FbxMesh>();
            // The source mesh's topology and layers are read once for all its parts, not once a part.
            using var reads = FbxPolygonCopy.ShareReads();
            for (int g = 0; g < count; g++)
            {
                // Escape held (or Cancel) stops here, the file untouched.
                UiJob.Checkpoint((float)g / count, $"part {g + 1} of {count}");
                string partName = $"{baseName}_Part{g + 1}{lodSuffix}";
                int n = 1;
                while (taken.Contains(partName))
                {
                    n++;
                    partName = $"{baseName}_Part{g + 1}_{n}{lodSuffix}";
                }
                taken.Add(partName);
                var polygons = byGroup[g];
                FbxMesh part;
                try
                {
                    part = FbxPolygonCopy.Build(document.Scene, partName,
                        new List<FbxPolygonCopy.Piece> { new FbxPolygonCopy.Piece { mesh = mesh, polygons = polygons, uvNames = document.UvSetNames(mesh.GetName()) } },
                        FbxPolygonCopy.KeepMaterials);
                }
                catch (System.IO.InvalidDataException error)
                {
                    throw new FbxStructureRefusalException($"'{name}': {error.Message}");
                }
                var child = FbxStructureEdit.AddChild(node, partName, node);
                if (materials.Count > 0) FbxStructureEdit.AddMaterials(child, node, materials);
                child.SetNodeAttribute(part);
                made.Add(part);
                plan.splitParts.Add(partName);
            }
            // A stop asked for while the last part was built: still before anything is written.
            UiJob.Checkpoint(1f, "parts built");
            // The node stays as the parts' container; its mesh leaves the file.
            mesh.Destroy();
            // The copies carry the file's normals but no smoothing: they take smoothing that follows them.
            document.RefreshMeshes();
            document.SmoothFromNormals(made);
        }

        // A node's mesh whose polygons are copied out to new ones, each polygon's corner count, and its elements: the element
        // of each polygon, and how many there are.
        sealed class SplitSource
        {
            internal FbxNode node;
            internal FbxMesh mesh;
            internal int[] sizes, groups;
            internal int count;
        }

        // The node's mesh read for its elements, refused where a copy of some of its polygons would not be what the node
        // shows. sharedAdvice says what to do about a mesh several nodes show, copyWord what the change makes of the mesh.
        static SplitSource SplittableMesh(FbxSourceDocument document, HierarchyPaths<FbxNode> nodes, Plan plan, Transform transform,
            string sharedAdvice, string copyWord)
        {
            string name = plan.NameOf(transform);
            var node = NodeOf(nodes, plan, transform);
            var mesh = node.GetMesh() ?? throw new FbxStructureRefusalException($"'{name}' shows no mesh in the FBX");
            if (mesh.GetNodeCount() != 1) throw new FbxStructureRefusalException($"the mesh of '{name}' is shown by {mesh.GetNodeCount()} nodes; {sharedAdvice}");
            if (FbxStructureEdit.HasDeformers(mesh)) throw new FbxStructureRefusalException($"'{name}' is skinned or deformed: its pieces share its deformers");
            if (FbxLayerChannels.NormalElement(mesh) == null && document.HasSmoothing(mesh.GetName()) == true)
                throw new FbxStructureRefusalException($"'{name}' is shaded by smoothing groups alone, which a copy of its polygons cannot keep; export it with normals first");
            if (FbxPolygonChecks.Concave(mesh, minCorners: 5) > 0)
                throw new FbxStructureRefusalException($"'{name}' has concave polygons of more than four corners, which {copyWord} could not cut as Unity's import does; triangulate them first");
            var sizes = new int[mesh.GetPolygonCount()];
            var corners = new List<int>();
            for (int p = 0; p < sizes.Length; p++)
            {
                sizes[p] = mesh.GetPolygonSize(p);
                for (int k = 0; k < sizes[p]; k++) corners.Add(mesh.GetPolygonVertex(p, k));
            }
            var groups = MeshElements.PolygonGroups(sizes, corners, mesh.GetControlPointsCount(), out int count);
            return new SplitSource { node = node, mesh = mesh, sizes = sizes, groups = groups, count = count };
        }

        // Each pick's polygons to a new node beside it; the node keeps the rest in its mesh, under the mesh's own name.
        static void DetachNodes(FbxSourceDocument document, HierarchyPaths<FbxNode> nodes, Plan plan)
        {
            var made = new List<FbxMesh>();
            FbxNode group = null;
            // A source mesh is read once for its part and its rest.
            using var reads = FbxPolygonCopy.ShareReads();
            for (int d = 0; d < plan.detached.Count; d++)
            {
                var (transform, pick, partName) = plan.detached[d];
                string name = plan.NameOf(transform);
                UiJob.Checkpoint((float)d / plan.detached.Count, name);
                var source = SplittableMesh(document, nodes, plan, transform, "take pieces out of one that only it shows", "the copy");
                var (node, mesh, groups) = (source.node, source.mesh, source.groups);
                if (!plan.tags.TryGetValue(pick.meshName, out var tag) || tag.ambiguous || tag.ordinal < 0 || tag.ordinal >= document.Meshes.Count
                    || document.Meshes[tag.ordinal].GetName() != mesh.GetName())
                    throw new FbxStructureRefusalException($"the import of '{name}' could not be paired with its mesh in the FBX (another mesh of the same name?)");

                // An element is picked where its corners stand at picked places of the import: all of an FBX element's corners lie
                // in one element of the import (which joins pieces at one place too), so any corner the import has tells.
                var chosen = ChooseGroups(tag, pick, source.sizes, groups, source.count, name);
                var picked = new List<int>();
                var rest = new List<int>();
                for (int p = 0; p < groups.Length; p++) (chosen[groups[p]] > 0 ? picked : rest).Add(p);
                if (picked.Count == 0) throw new FbxStructureRefusalException($"none of the picked pieces of '{name}' was found in the FBX: pick them again");
                if (rest.Count == 0) throw new FbxStructureRefusalException($"every piece of '{name}' is picked: nothing would stay on it");

                var parent = node.GetParent() ?? throw new FbxStructureRefusalException($"'{name}' has no parent in the FBX");
                // The part stands beside the node with no transform of its own: its points take the node's placement.
                if (FbxStructureEdit.HasTransformAnimation(node))
                    throw new FbxStructureRefusalException($"'{name}' is animated: a part beside it would not move with it");
                var materials = Enumerable.Range(0, node.GetMaterialCount()).ToList();
                var uvNames = document.UvSetNames(mesh.GetName());
                FbxMesh part, remaining;
                try
                {
                    var place = FbxPolygonCopy.Affine.Then(FbxPolygonCopy.Affine.Placement(node), FbxPolygonCopy.Affine.Of(parent.EvaluateGlobalTransform()).Inverse());
                    part = FbxPolygonCopy.Build(document.Scene, partName,
                        new List<FbxPolygonCopy.Piece> { new FbxPolygonCopy.Piece { mesh = mesh, polygons = picked, uvNames = uvNames, place = place } },
                        FbxPolygonCopy.KeepMaterials);
                    remaining = FbxPolygonCopy.Build(document.Scene, mesh.GetName(),
                        new List<FbxPolygonCopy.Piece> { new FbxPolygonCopy.Piece { mesh = mesh, polygons = rest, uvNames = uvNames } },
                        FbxPolygonCopy.KeepMaterials);
                }
                catch (System.IO.InvalidDataException error)
                {
                    throw new FbxStructureRefusalException($"'{name}': {error.Message}");
                }
                // The LOD parts in one node beside the LOD nodes, with no transform of its own: the import makes them one object
                // with its own LODGroup. The part's points are placed in the parent's space, the group's too.
                if (plan.detachedGroup != null && group == null) group = FbxStructureEdit.AddChild(parent, plan.detachedGroup, null);
                var beside = FbxStructureEdit.AddChild(group ?? parent, partName, null);
                if (materials.Count > 0) FbxStructureEdit.AddMaterials(beside, node, materials);
                beside.SetNodeAttribute(part);
                FbxStructureEdit.ReplaceMesh(mesh, remaining);
                made.Add(part);
                made.Add(remaining);
                plan.splitParts.Add(partName);
            }
            // A stop asked for while the last one was built: still before anything is written.
            UiJob.Checkpoint(1f, "parts built");
            document.RefreshMeshes();
            document.SmoothFromNormals(made);
        }

        // Each FBX element of a mesh: 1 picked, -1 not, 0 unknown (no corner the import tells). A corner at a picked place,
        // bit for bit, tells first; within a hair of the picked places and not of the others next; within a hair of both is
        // refused: two elements closer than the import's precision cannot be told apart.
        static int[] ChooseGroups(FbxChannelWrite.Tagged tag, ElementPick pick, int[] sizes, int[] groups, int count, string name)
        {
            var places = new MeshElements.Places(pick.positions);
            var others = new MeshElements.Places(pick.others ?? Array.Empty<Vector3>());
            var chosen = new int[count];
            for (int p = 0, c = 0; p < sizes.Length; c += sizes[p], p++)
            {
                int g = groups[p];
                for (int k = 0; k < sizes[p] && chosen[g] == 0; k++)
                {
                    int corner = c + k;
                    if (tag.cornerPositions == null || corner * 3 + 2 >= tag.cornerPositions.Length || float.IsNaN(tag.cornerPositions[corner * 3])) continue;
                    var at = new Vector3(tag.cornerPositions[corner * 3], tag.cornerPositions[corner * 3 + 1], tag.cornerPositions[corner * 3 + 2]);
                    chosen[g] = Side(places, others, at, name);
                }
            }
            return chosen;
        }

        static int Side(MeshElements.Places picked, MeshElements.Places others, Vector3 at, string name)
        {
            if (picked.ContainsExactly(at)) return 1;
            if (others.ContainsExactly(at)) return -1;
            bool near = picked.Contains(at), nearOther = others.Contains(at);
            if (near && nearOther)
                throw new FbxStructureRefusalException($"'{name}': a picked piece and another stand too close to tell apart in the FBX; pick otherwise");
            return near ? 1 : -1;
        }

        // The moved node under its new parent, its translation, rotation and scaling set so that it stands
        // where it stood: refused where its transform is more than those three (pivots, offsets, pre- or
        // post-rotation, another rotation order or inherit type) or the new parent would need a shear.
        static void MoveNode(FbxSourceDocument document, FbxNode node, FbxNode parent, bool preserveHierarchy)
        {
            string name = node.GetName();
            string parentName = parent.GetName();
            string why = PlacementRefusal(node);
            if (why != null) throw new FbxStructureRefusalException($"'{name}' {why}; it cannot be moved under another node keeping its place");
            RefuseAnimatedMove(node, parent);
            // Unity takes the file's only top-level node as the model's root: the move must not change how many there are.
            var sceneRoot = document.Scene.GetRootNode();
            int before = sceneRoot.GetChildCount();
            int after = before - (node.GetParent() == sceneRoot ? 1 : 0) + (parent == sceneRoot ? 1 : 0);
            if (!preserveHierarchy && (before == 1) != (after == 1))
                throw new FbxStructureRefusalException("the move would change which node Unity imports as the model's root");
            var parentGlobal = FbxPolygonCopy.Affine.Of(parent.EvaluateGlobalTransform());
            // The file's default inherit type (RrSs) takes the parent's scale after the node's own rotation: the
            // same as a product of matrices only where that scale is alike along every axis and mirrors nothing
            // (a mirror is a scale of -1 along one axis, which does not commute with the node's turn).
            if (node.InheritType.Get() == FbxTransform.EInheritType.eInheritRrSs
                && (!Conformal(parentGlobal.linear) || Determinant(parentGlobal.linear) <= 0))
                throw new FbxStructureRefusalException($"'{parentName}' is scaled differently along its axes or mirrored, which '{name}' would inherit otherwise than it shows");
            var local = FbxPolygonCopy.Affine.Then(FbxPolygonCopy.Affine.Of(node.EvaluateGlobalTransform()),
                Inverse(parentGlobal)
                ?? throw new FbxStructureRefusalException($"'{parentName}' is scaled to zero in the FBX"));
            if (!Decompose(local.linear, out var scaling, out var euler))
                throw new FbxStructureRefusalException($"'{name}' would need a shear under '{parentName}' (a turn inside a scale that differs along its axes)");
            var t = new FbxVector4(local.translation[0], local.translation[1], local.translation[2], 1);
            var r = new FbxVector4(euler[0], euler[1], euler[2], 0);
            var s = new FbxVector4(scaling[0], scaling[1], scaling[2], 0);
            // The SDK's own matrix for those values must be the one wanted: the rotation order and its signs are the SDK's.
            if (!Same(FbxPolygonCopy.Affine.Of(new FbxAMatrix(t, r, s)), local))
                throw new FbxStructureRefusalException($"'{name}': its place under '{parentName}' could not be written as a translation, rotation and scaling");
            RefuseRescaledMove(node, s, parentName);
            node.GetParent()?.RemoveChild(node);
            parent.AddChild(node);
            node.LclTranslation.Set(new FbxDouble3(t.X, t.Y, t.Z));
            node.LclRotation.Set(new FbxDouble3(r.X, r.Y, r.Z));
            node.LclScaling.Set(new FbxDouble3(s.X, s.Y, s.Z));
        }

        static void RefuseAnimatedMove(FbxNode node, FbxNode parent)
        {
            string name = node.GetName();
            string parentName = parent.GetName();
            for (var at = node; at != null; at = at.GetParent())
                if (FbxStructureEdit.HasTransformAnimation(at))
                    throw new FbxStructureRefusalException($"'{name}': '{at.GetName()}' is animated; an animated node keeps its place only under its own parent");
            for (var at = parent; at != null; at = at.GetParent())
                if (FbxStructureEdit.HasTransformAnimation(at))
                    throw new FbxStructureRefusalException($"'{parentName}': '{at.GetName()}' is animated; '{name}' would move with it");
        }

        static void RefuseRescaledMove(FbxNode node, FbxVector4 scaling, string parentName)
        {
            // A child that does not inherit its parent's scale (Rrs) undoes the parent's own local scaling: a
            // new scaling of the moved node would resize it. Children of the other inherit types take the
            // parent's global transform, which the move keeps.
            var oldScaling = node.LclScaling.Get();
            bool rescaled = Math.Abs(oldScaling.X - scaling.X) > 1e-9 * Math.Max(1, Math.Abs(scaling.X))
                || Math.Abs(oldScaling.Y - scaling.Y) > 1e-9 * Math.Max(1, Math.Abs(scaling.Y))
                || Math.Abs(oldScaling.Z - scaling.Z) > 1e-9 * Math.Max(1, Math.Abs(scaling.Z));
            if (rescaled)
                for (int i = 0; i < node.GetChildCount(); i++)
                    if (node.GetChild(i).InheritType.Get() == FbxTransform.EInheritType.eInheritRrs)
                        throw new FbxStructureRefusalException($"'{node.GetName()}' would take a new scaling under '{parentName}', and its child '{node.GetChild(i).GetName()}', which does not inherit its parent's scale, would change size");
        }

        // Why the node's local transform is more than a translation, an XYZ rotation and a scaling; null when it is not.
        static string PlacementRefusal(FbxNode node)
        {
            const FbxNode.EPivotSet pivot = FbxNode.EPivotSet.eSourcePivot;
            static bool Zero(FbxVector4 v) => Math.Abs(v.X) < 1e-12 && Math.Abs(v.Y) < 1e-12 && Math.Abs(v.Z) < 1e-12;
            node.GetRotationOrder(pivot, out int order);
            if (order != 0) return "has a rotation order other than XYZ";
            if (node.InheritType.Get() == FbxTransform.EInheritType.eInheritRrs) return "does not inherit its parent's scale";
            if (!Zero(node.GetRotationOffset(pivot)) || !Zero(node.GetRotationPivot(pivot)) || !Zero(node.GetScalingOffset(pivot))
                || !Zero(node.GetScalingPivot(pivot)) || !Zero(node.GetPreRotation(pivot)) || !Zero(node.GetPostRotation(pivot)))
                return "has pivots, offsets or a pre- or post-rotation";
            return FbxStructureEdit.HasTransformCurves(node) ? "has transform curves" : null;
        }

        // Whether a linear map (row by row) is a turn, maybe mirrored, times one scale: columns at right angles and of one length.
        static bool Conformal(double[] m)
        {
            double Dot(int a, int b) => m[a] * m[b] + m[3 + a] * m[3 + b] + m[6 + a] * m[6 + b];
            double size = Math.Max(Dot(0, 0), Math.Max(Dot(1, 1), Dot(2, 2)));
            if (size <= 0) return false;
            double tolerance = 1e-6 * size;
            return Math.Abs(Dot(0, 0) - Dot(1, 1)) <= tolerance && Math.Abs(Dot(0, 0) - Dot(2, 2)) <= tolerance
                && Math.Abs(Dot(0, 1)) <= tolerance && Math.Abs(Dot(0, 2)) <= tolerance && Math.Abs(Dot(1, 2)) <= tolerance;
        }

        static double Determinant(double[] m) => RowMajor3x3.Determinant(m);

        static FbxPolygonCopy.Affine Inverse(FbxPolygonCopy.Affine a)
        {
            double det = a.Determinant;
            return Math.Abs(det) < 1e-18 ? null : a.InvertedBy(det);
        }

        // Whether two placements are one, to a millionth of their size. The turn and the scale are held to their own size: a
        // node far from the origin is no less turned for that.
        internal static bool Same(FbxPolygonCopy.Affine a, FbxPolygonCopy.Affine b)
        {
            double linear = 1;
            for (int i = 0; i < 9; i++) linear = Math.Max(linear, Math.Abs(a.linear[i]));
            double reach = linear;
            for (int i = 0; i < 3; i++) reach = Math.Max(reach, Math.Abs(a.translation[i]));
            for (int i = 0; i < 9; i++) if (Math.Abs(a.linear[i] - b.linear[i]) > 1e-6 * linear) return false;
            for (int i = 0; i < 3; i++) if (Math.Abs(a.translation[i] - b.translation[i]) > 1e-6 * reach) return false;
            return true;
        }

        /// <summary>
        /// A linear map (row by row) as a rotation after a scaling along the axes: the scaling, and the rotation
        /// as XYZ Euler angles in degrees (X first, then Y, then Z: R = Rz·Ry·Rx). False where the map has a
        /// shear (no such pair gives it back) or no inverse. A mirror goes into the X scaling.
        /// </summary>
        internal static bool Decompose(double[] m, out double[] scaling, out double[] euler)
        {
            scaling = new double[3];
            euler = new double[3];
            for (int c = 0; c < 3; c++) scaling[c] = Math.Sqrt(m[c] * m[c] + m[3 + c] * m[3 + c] + m[6 + c] * m[6 + c]);
            if (scaling.Any(v => v < 1e-12)) return false;
            double det = RowMajor3x3.Determinant(m);
            if (det < 0) scaling[0] = -scaling[0];
            var r = new double[9];
            for (int row = 0; row < 3; row++)
                for (int c = 0; c < 3; c++) r[row * 3 + c] = m[row * 3 + c] / scaling[c];
            double y = Math.Asin(Math.Max(-1, Math.Min(1, -r[6])));
            double x, z;
            if (Math.Abs(Math.Cos(y)) > 1e-6)
            {
                x = Math.Atan2(r[7], r[8]);
                z = Math.Atan2(r[3], r[0]);
            }
            else
            {
                x = Math.Atan2(-r[5], r[4]);
                z = 0;
            }
            const double degrees = 180 / Math.PI;
            euler[0] = x * degrees;
            euler[1] = y * degrees;
            euler[2] = z * degrees;
            // Back again: a shear is what this pair cannot give.
            var back = Compose(scaling, x, y, z);
            double size = 1;
            foreach (double v in m) size = Math.Max(size, Math.Abs(v));
            for (int i = 0; i < 9; i++) if (Math.Abs(back[i] - m[i]) > 1e-7 * size) return false;
            return true;
        }

        static double[] Compose(double[] scaling, double x, double y, double z)
        {
            double cx = Math.Cos(x), sx = Math.Sin(x), cy = Math.Cos(y), sy = Math.Sin(y), cz = Math.Cos(z), sz = Math.Sin(z);
            var r = new[]
            {
                cz * cy, cz * sy * sx - sz * cx, cz * sy * cx + sz * sx,
                sz * cy, sz * sy * sx + cz * cx, sz * sy * cx - cz * sx,
                -sy, cy * sx, cy * cx,
            };
            var m = new double[9];
            for (int row = 0; row < 3; row++)
                for (int c = 0; c < 3; c++) m[row * 3 + c] = r[row * 3 + c] * scaling[c];
            return m;
        }

        // Unity imports the FBX's only top-level node as the model root, unless the importer keeps the hierarchy.
        internal static FbxNode ImportRoot(FbxScene scene, bool preserveHierarchy)
        {
            var root = scene.GetRootNode();
            return !preserveHierarchy && root.GetChildCount() == 1 ? root.GetChild(0) : root;
        }

        /// <summary>The node the import shows at <paramref name="path"/> below <paramref name="root"/>; null when there is none.
        /// For one node: a pass over several takes <see cref="IndexAsImported"/> once. <paramref name="fileNames"/>: the
        /// path is in the names the file holds, same-named siblings told by their number.</summary>
        internal static FbxNode FbxNodeAt(FbxNode root, string path, bool fileNames = false)
        {
            var node = root;
            foreach (string part in path.Split('/'))
            {
                FbxNode next = null;
                var seen = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var (child, name, imported, free) in ChildrenAsImported(node))
                {
                    string shown = free && !fileNames ? imported : name;
                    seen.TryGetValue(shown, out int ordinal);
                    seen[shown] = ordinal + 1;
                    if (CollisionHierarchyAnalyzer.PathPart(shown, ordinal) != part) continue;
                    next = child;
                    break;
                }
                if (next == null) return null;
                node = next;
            }
            return node;
        }

        // ── Sidecar ──

        // The sidecar names meshes by name and nodes by path: both follow, before the import reads them.
        // With meshNames, the mesh names follow (after the import told them); without, the node paths.
        // The UV2 and collision the sidecar keeps for the meshes that left with the removed nodes, taken out of it.
        static void DropFromSidecar(Plan plan, List<string> warnings)
        {
            if (plan.sidecarDropped.Count == 0) return;
            var data = SidecarStore.Load(plan.modelPath);
            if (data == null) return;
            int uv2 = data.entries.RemoveAll(e => plan.sidecarDropped.Contains(e.meshName));
            int collision = data.collisionEntries.RemoveAll(e => plan.sidecarDropped.Contains(e.sourceMeshName));
            if (uv2 + collision == 0) return;
            SidecarStore.Save(data);
            warnings.Add($"what Mesh Lab had made for the removed meshes went with them: {uv2} UV2, {collision} collision");
        }

        static bool RenameInSidecar(Plan plan, Dictionary<string, string> meshNames)
        {
            var data = SidecarStore.Load(plan.modelPath);
            if (data == null) return false;
            bool changed = meshNames != null ? RenameMeshes(data, meshNames) : RenamePaths(data, plan.paths);
            if (changed) SidecarStore.Save(data);
            return changed;
        }

        /// <summary>The meshes a sidecar's entries name, as they are now, so that a second rename starts from them again.</summary>
        internal sealed class SidecarMeshNames
        {
            readonly List<string> uv2 = new List<string>();
            readonly List<(string mesh, string group)> collision = new List<(string, string)>();
            // The names after the last Take; null before the first.
            SidecarMeshNames given;

            /// <param name="data">The sidecar; null when the model has none.</param>
            internal SidecarMeshNames(Uv2DataAsset data)
            {
                if (data == null) return;
                uv2.AddRange(data.entries.Select(e => e.meshName));
                collision.AddRange(data.collisionEntries.Select(e => (e.sourceMeshName, e.meshGroupKey)));
            }

            /// <summary>
            /// Gives the entries of <paramref name="data"/> the names read, then those <paramref name="meshNames"/> makes of
            /// them. A name that the entry of another mesh bears and keeps is not given: the import finds an entry by its
            /// mesh's name, and would take the one of the two that comes first for both. True when one is another than it was.
            /// </summary>
            internal bool Take(Uv2DataAsset data, Dictionary<string, string> meshNames)
            {
                var had = new SidecarMeshNames(data);
                var last = given ?? this;
                // The sidecar may have changed meanwhile: an entry is known by the name it was given last, wherever it
                // stands now, and one that bears none of those is renamed as it is.
                for (int i = 0; i < had.uv2.Count; i++)
                    if (Before(uv2, last.uv2, had.uv2[i], i, out string mesh)) data.entries[i].meshName = mesh;
                for (int i = 0; i < had.collision.Count; i++)
                    if (Before(collision, last.collision, had.collision[i], i, out var source))
                        (data.collisionEntries[i].sourceMeshName, data.collisionEntries[i].meshGroupKey) = source;
                var kept = new HashSet<string>(data.entries.Select(e => e.meshName).Concat(data.collisionEntries.Select(e => e.sourceMeshName))
                    .Where(name => name != null && !meshNames.ContainsKey(name)));
                var takes = new Dictionary<string, string>(meshNames);
                // A mesh that keeps its name for this keeps it from another in turn.
                while (takes.FirstOrDefault(names => kept.Contains(names.Value)).Key is string stays)
                {
                    takes.Remove(stays);
                    kept.Add(stays);
                }
                RenameMeshes(data, takes);
                var now = new SidecarMeshNames(data);
                given = now;
                return !had.uv2.SequenceEqual(now.uv2) || !had.collision.SequenceEqual(now.collision);
            }

            // What was read of the entry that was given a name last: the one at its place, else the only one given it.
            static bool Before<T>(List<T> read, List<T> last, T name, int place, out T before)
            {
                int count = Math.Min(read.Count, last.Count);
                bool Bears(int i) => EqualityComparer<T>.Default.Equals(last[i], name);
                before = default;
                if (place < count && Bears(place))
                {
                    before = read[place];
                    return true;
                }
                var could = Enumerable.Range(0, count).Where(Bears).Select(i => read[i]).Distinct().Take(2).ToList();
                if (could.Count != 1) return false;
                before = could[0];
                return true;
            }
        }

        static bool RenameMeshes(Uv2DataAsset data, Dictionary<string, string> meshNames)
        {
            bool changed = false;
            foreach (var entry in data.entries)
                changed |= Rename(ref entry.meshName, meshNames);
            foreach (var entry in data.collisionEntries)
            {
                string source = entry.sourceMeshName;
                if (!Rename(ref entry.sourceMeshName, meshNames)) continue;
                if (MeshNaming.GroupKey(source) == entry.meshGroupKey) entry.meshGroupKey = MeshNaming.GroupKey(entry.sourceMeshName);
                changed = true;
            }
            return changed;
        }

        static bool RenamePaths(Uv2DataAsset data, Dictionary<string, string> paths)
        {
            bool changed = false;
            foreach (var entry in data.collisionEntries)
            {
                changed |= Rename(ref entry.sourceHierarchyPath, paths);
                changed |= RenameDocumentPath(ref entry.sourceDocumentHierarchyPath, paths);
            }
            for (int i = 0; i < (data.collisionAtRoot?.Count ?? 0); i++)
            {
                string path = data.collisionAtRoot[i];
                if (Rename(ref path, paths)) { data.collisionAtRoot[i] = path; changed = true; }
            }
            return changed;
        }

        static bool Rename(ref string value, Dictionary<string, string> map)
        {
            if (value == null || !map.TryGetValue(value, out string renamed) || renamed == value) return false;
            value = renamed;
            return true;
        }

        // A document path may begin with the top-level node the import leaves out.
        internal static bool RenameDocumentPath(ref string path, Dictionary<string, string> paths)
        {
            if (string.IsNullOrEmpty(path)) return false;
            // A path the import knows is its own: renamed or not, it never takes the fallback below.
            if (paths.ContainsKey(path)) return Rename(ref path, paths);
            int slash = path.IndexOf('/');
            if (slash < 0) return false;
            string rest = path.Substring(slash + 1);
            if (!Rename(ref rest, paths)) return false;
            path = path.Substring(0, slash + 1) + rest;
            return true;
        }

        // ── Open scenes ──

        // Files rewritten in their text are imported together, inside the commit stage's one main-thread call (Unity's
        // import cannot be split), and a loaded scene among them opened again from its file. A scene that could not be goes
        // to warnings.
        static void ImportRewritten(List<string> rewritten, List<string> warnings)
        {
            if (rewritten.Count == 0) return;
            // Imported together (one pass with their dependents), then the scenes opened again outside the batch.
            UiJob.UnityCall("importing the rebound files");
            using (new AssetDatabase.AssetEditingScope())
                foreach (string file in rewritten) ImportOne(file);
            ReloadScenes(rewritten, warnings);
            UiJob.Doing("the write's end");
        }

        // One rewritten file imported now. The model's own imports and these are the write's only imports: each its own step.
        static void ImportOne(string file)
            => AssetDatabase.ImportAsset(file, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);

        static void Reimport(ModelImporter importer)
        {
            UiJob.UnityCall("importing the model");
            importer.SaveAndReimport();
            UiJob.Doing("reading what the import made");
        }

        // A loaded scene whose file was rebound is opened again from that file (it had no unsaved changes), in its place in
        // the Hierarchy: what it holds in memory names the model's objects by their old IDs, and its next save would write
        // those back.
        static void ReloadScenes(List<string> rebound, List<string> warnings)
        {
            var files = new HashSet<string>(rebound, StringComparer.OrdinalIgnoreCase);
            for (int i = SceneManager.sceneCount - 1; i >= 0; i--)
            {
                if (i >= SceneManager.sceneCount) continue;
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || !files.Contains(scene.path)) continue;
                string path = scene.path;
                UiJob.UnityCall($"opening the scene '{scene.name}' again");
                if (SceneManager.sceneCount == 1) { EditorSceneManager.OpenScene(path, OpenSceneMode.Single); continue; }
                if (LoadedScenes() == 1)
                {
                    // The others are listed in the Hierarchy without being loaded, and Unity does not close the last loaded
                    // scene: all are set up again as they are, which reads this one from its file.
                    EditorSceneManager.RestoreSceneManagerSetup(EditorSceneManager.GetSceneManagerSetup());
                    continue;
                }
                bool active = SceneManager.GetActiveScene() == scene;
                if (!EditorSceneManager.CloseScene(scene, true))
                {
                    warnings.Add($"the scene '{path}' could not be opened again from its rewritten file: open it again without saving it, " +
                        "or its save writes the old references to the model's objects back");
                    continue;
                }
                var opened = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                if (i < SceneManager.sceneCount - 1) EditorSceneManager.MoveSceneBefore(opened, SceneManager.GetSceneAt(i));
                if (active) SceneManager.SetActiveScene(opened);
            }
        }

        static int LoadedScenes()
        {
            int loaded = 0;
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isLoaded) loaded++;
            return loaded;
        }
    }
}
#endif
