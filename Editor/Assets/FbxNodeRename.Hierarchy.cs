#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Fbx;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static partial class FbxNodeRename
    {
        // Paths are a snapshot of one hierarchy state. Count same-named siblings once per parent,
        // rather than walking every node's ancestors and preceding siblings for every lookup.
        // The same index is used for the imported draft and for the worker-owned SDK document.
        internal sealed class HierarchyPaths<T> where T : class
        {
            readonly Dictionary<string, T> byPath = new Dictionary<string, T>(StringComparer.Ordinal);
            readonly List<(T node, string path)> entries = new List<(T, string)>();
            internal T Root { get; }
            internal IReadOnlyList<(T node, string path)> Entries => entries;

            internal HierarchyPaths(T root, Func<T, string> nameOf, Func<T, IEnumerable<T>> childrenOf)
                : this(root, node => childrenOf(node).Select(child => (child, nameOf(child)))) { }

            /// <summary>As above, each child with the name its path takes.</summary>
            internal HierarchyPaths(T root, Func<T, IEnumerable<(T node, string name)>> childrenOf)
            {
                Root = root;
                Visit(root, ".", childrenOf);
            }

            internal T Find(string path) => path != null && byPath.TryGetValue(path, out var node) ? node : null;

            void Visit(T node, string path, Func<T, IEnumerable<(T node, string name)>> childrenOf)
            {
                byPath.Add(path, node);
                entries.Add((node, path));
                var seen = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var (child, name) in childrenOf(node))
                {
                    seen.TryGetValue(name, out int ordinal);
                    seen[name] = ordinal + 1;
                    string part = CollisionHierarchyAnalyzer.PathPart(name, ordinal);
                    Visit(child, path == "." ? part : string.Join("/", path, part), childrenOf);
                }
            }
        }

        // Simulate the draft without changing any Unity object. Every surviving node keeps its
        // original identity even when a sibling is removed, an ancestor moves, or its path changes.
        internal sealed class HierarchyNode
        {
            internal Transform source;
            internal string name;
            internal HierarchyNode parent;
            internal readonly List<HierarchyNode> children = new List<HierarchyNode>();

            internal static HierarchyNode Read(Transform source, HierarchyNode parent = null)
            {
                var node = new HierarchyNode { source = source, parent = parent, name = source.name };
                foreach (Transform child in source) node.children.Add(Read(child, node));
                return node;
            }

            internal IEnumerable<HierarchyNode> Walk()
            {
                yield return this;
                foreach (var child in children)
                    foreach (var below in child.Walk()) yield return below;
            }

            internal IEnumerable<HierarchyNode> Ancestors()
            {
                for (var node = this; node != null; node = node.parent) yield return node;
            }
        }

        /// <summary>The imported model's nodes with the paths CollisionHierarchyAnalyzer.RelativePath gives them, for a pass over
        /// all of them: that call goes over a node's earlier siblings at each level, which grows with their number squared.</summary>
        internal static HierarchyPaths<Transform> IndexModel(Transform root) => IndexModel(root, t => t.name, _ => true);

        // The same as the change leaves it: the nodes by their new names, without the ones that leave.
        static HierarchyPaths<Transform> IndexModel(Transform root, Func<Transform, string> nameOf, Func<Transform, bool> stays)
            => new HierarchyPaths<Transform>(root, nameOf, t => t.Cast<Transform>().Where(stays));

        // The path of each node of the model, by the node.
        static Dictionary<Transform, string> PathsOf(HierarchyPaths<Transform> model)
            => model.Entries.ToDictionary(e => e.node, e => e.path, SameNode.Instance);

        internal static HierarchyPaths<HierarchyNode> IndexHierarchy(HierarchyNode root)
            => new HierarchyPaths<HierarchyNode>(root, n => n.name, n => n.children);

        /// <summary>Apply a complete hierarchy draft to one FBX document. A refused step refuses the whole draft;
        /// the original IDs are rebound directly to the final IDs after the final import. With <paramref name="dropUses"/>,
        /// what scenes and prefabs set on the removed nodes (overrides, added components and objects, references) is taken
        /// out of them with the write instead of refusing it; the outcome's <see cref="Outcome.droppable"/> names those files
        /// when the write is refused for them alone.</summary>
        internal static Outcome ApplyHierarchy(string modelPath, IReadOnlyList<PivotHierarchyDraft.Step> steps,
            IReadOnlyList<string> expectedPaths = null, bool dropUses = false)
        {
            var outcome = new Outcome();
            if (steps == null || steps.Count == 0) { outcome.refusal = "no hierarchy edit"; return outcome; }
            var timings = new PlanTimings($"Applying {steps.Count} hierarchy step(s)");
            try { return PlanHierarchy(modelPath, steps, expectedPaths, dropUses, outcome, timings); }
            finally { timings.Report(modelPath); }
        }

        static Outcome PlanHierarchy(string modelPath, IReadOnlyList<PivotHierarchyDraft.Step> steps,
            IReadOnlyList<string> expectedPaths, bool dropUses, Outcome outcome, PlanTimings timings)
        {
            outcome.refusal = ModelRefusal(modelPath, null);
            timings.Lap("the model's file and its binary users");
            if (!outcome.Done) return outcome;
            var plan = new Plan { modelPath = modelPath, model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath), hierarchySteps = steps, dropUses = dropUses };
            var paths = IndexHierarchy(HierarchyNode.Read(plan.model.transform));
            if (expectedPaths != null && !paths.Entries.Select(e => HierarchyStamp(e.path, e.node.source)).SequenceEqual(expectedPaths))
            {
                outcome.refusal = "the model changed since you started. Press Revert and make the edits again";
                return outcome;
            }
            var originalPaths = paths.Entries.ToDictionary(e => e.node, e => e.path);
            var removed = new HashSet<Transform>();
            var placed = new HashSet<Transform>();
            foreach (var step in steps)
            {
                outcome.refusal = SimulateHierarchyStep(paths, step, removed, placed);
                if (!outcome.Done) return outcome;
                paths = IndexHierarchy(paths.Root);
            }
            timings.Lap("the draft's steps");

            outcome.refusal = HierarchyReferenceRefusal(plan, removed, placed, outcome.unsavedScenes, outcome.warnings, timings, out bool forUses);
            if (forUses) outcome.droppable.AddRange(plan.usersOfRemoved);
            if (!outcome.Done) return outcome;
            StandIns(plan, removed, originalPaths, paths);
            PlanHierarchyNodes(plan, paths, originalPaths);
            plan.inputs = string.Join("\n", steps.Select(s => s.ToString())) + "\n" +
                string.Join("\n", plan.nodes.Select(n => n.oldPath + " -> " + n.newPath));
            plan.removedWords = $"hierarchy changed ({steps.Count} step(s))";
            timings.Lap("the plan");
            return Run(plan, outcome);
        }

        /// <summary>A node as the draft read it: its path, and what tells two same-named siblings apart (their place
        /// and mesh), so a draft read before such siblings changed order is refused rather than applied to the other.</summary>
        internal static string HierarchyStamp(string path, Transform node)
        {
            if (node == null) return path;
            var mesh = node.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
            var p = node.localPosition; var r = node.localRotation; var sc = node.localScale;
            return FormattableString.Invariant(
                $"{path}|{p.x:R},{p.y:R},{p.z:R}|{r.x:R},{r.y:R},{r.z:R},{r.w:R}|{sc.x:R},{sc.y:R},{sc.z:R}|{node.childCount}|{(mesh != null ? mesh.vertexCount : -1)}");
        }

        /// <summary>Every node of the model as the draft read it (<see cref="HierarchyStamp"/>), the root first. The paths come from
        /// one walk of the model as it stands now; a node that left the model since has none.</summary>
        internal static List<string> HierarchyStamps(IReadOnlyList<Transform> nodes)
        {
            bool stands = nodes.Count > 0 && nodes[0] != null;
            var pathOf = stands ? PathsOf(IndexModel(nodes[0])) : new Dictionary<Transform, string>(SameNode.Instance);
            return nodes.Select(n => HierarchyStamp(n != null && pathOf.TryGetValue(n, out string path) ? path : null, n)).ToList();
        }

        static string HierarchyReferenceRefusal(Plan plan, HashSet<Transform> removed, HashSet<Transform> placed,
            List<string> unsaved, List<string> warnings, PlanTimings timings, out bool forUses)
        {
            forUses = false;
            string refusal = OpenWorkRefusal(plan.modelPath, unsaved);
            timings.Lap("open scenes and Prefab Mode");
            if (refusal != null) return refusal;
            // A single saved-project read for all of the draft's delete and move checks. A mesh shared
            // by two deleted nodes is not retained just because the other delete comes later.
            if (removed.Count > 0)
            {
                refusal = RemovalRefusal(plan, removed.ToArray(), "the removed nodes");
                forUses = refusal != null && plan.usersOfRemoved.Count > 0;
                timings.Lap("what scenes and prefabs set on the removed nodes");
            }
            else if (placed.Count > 0) SaveAssets();
            // A removed node's own placement is no move: it leaves, with what was set on it.
            placed.ExceptWith(removed);
            if ((refusal != null && !forUses) || placed.Count == 0) return refusal;
            string moves = PlacementRefusal(plan, placed);
            timings.Lap("placement overrides of the moved nodes");
            if (moves == null) return refusal;
            // Asked to go on (dropUses): the overrides stay, kept by the rebind on the same objects, and are named, since
            // under the new parent an overridden local place may put the node elsewhere in those files.
            if (plan.dropUses && refusal == null)
            {
                warnings.Add(moves.Replace("; revert those overrides first", "; they were kept: check where those nodes stand"));
                return refusal;
            }
            // Dropping the uses would not be enough while the moves are refused too: no offer, both said.
            forUses = false;
            return refusal == null ? moves : refusal + "; and " + moves;
        }

        static string PlacementRefusal(Plan plan, HashSet<Transform> placed)
        {
            var ids = new List<long>();
            foreach (var transform in placed)
                if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(transform, out _, out long id)) ids.Add(id);
            var files = FileIdRebind.PlacementOverrides(AssetDatabase.AssetPathToGUID(plan.modelPath), ids);
            return files.Count == 0 ? null :
                $"{files.Count} scene/prefab file(s) override the place of nodes affected by the hierarchy moves ({string.Join(", ", files.Take(3))}); revert those overrides first";
        }

        static void PlanHierarchyNodes(Plan plan, HierarchyPaths<HierarchyNode> paths,
            Dictionary<HierarchyNode, string> originalPaths)
        {
            foreach (var entry in paths.Entries.Skip(1).Where(e => e.node.source != null))
            {
                var node = entry.node;
                var item = new Node
                {
                    transform = node.source, oldName = node.source.name, newName = node.name,
                    oldPath = originalPaths[node], newPath = entry.path
                };
                plan.nodes.Add(item);
                plan.paths[item.oldPath] = item.newPath;
                if (item.oldName != item.newName) plan.changed.Add(item);
            }
        }

        internal static string SimulateHierarchyStep(HierarchyPaths<HierarchyNode> paths, PivotHierarchyDraft.Step step,
            HashSet<Transform> removed, HashSet<Transform> placed)
            => step.kind switch
            {
                PivotHierarchyDraft.StepKind.AddEmpty => SimulateHierarchyAdd(paths, step),
                PivotHierarchyDraft.StepKind.Move => SimulateHierarchyMove(paths, step, placed),
                PivotHierarchyDraft.StepKind.Remove => SimulateHierarchyRemove(paths, step, removed),
                PivotHierarchyDraft.StepKind.Rename => SimulateHierarchyRename(paths, step),
                _ => "unknown hierarchy edit"
            };

        static string SiblingNameRefusal(HierarchyNode parent, string name)
            => parent.children.Any(n => string.Equals(n.name, name, StringComparison.Ordinal))
                ? $"'{parent.name}' would have two children named '{name}'" : null;

        static string SimulateHierarchyAdd(HierarchyPaths<HierarchyNode> paths, PivotHierarchyDraft.Step step)
        {
            var parent = paths.Find(step.parentPath);
            if (parent == null) return $"'{step.parentPath}' is not a node of the model";
            string problem = NameProblem(step.name) ?? SiblingNameRefusal(parent, step.name);
            if (problem != null) return problem;
            parent.children.Add(new HierarchyNode { name = step.name, parent = parent });
            return null;
        }

        static string SimulateHierarchyMove(HierarchyPaths<HierarchyNode> paths, PivotHierarchyDraft.Step step,
            HashSet<Transform> placed)
        {
            var node = paths.Find(step.path);
            var parent = paths.Find(step.parentPath);
            if (node == null || node == paths.Root || parent == null || node.parent == parent)
                return $"cannot move '{step.path}' under '{step.parentPath}'";
            var ancestors = new HashSet<HierarchyNode>(parent.Ancestors());
            if (ancestors.Contains(node)) return $"cannot move '{step.path}' under '{step.parentPath}'";
            string problem = SiblingNameRefusal(parent, node.name);
            if (problem != null) return problem;
            // Only the two chains below the shared ancestor affect where an instance puts the moved
            // node. A new empty node in either chain has no existing override to look for.
            var common = node.parent.Ancestors().First(ancestors.Contains);
            placed.UnionWith(node.Ancestors().TakeWhile(a => a != common)
                .Concat(parent.Ancestors().TakeWhile(a => a != common))
                .Select(n => n.source).Where(t => t != null));
            node.parent.children.Remove(node);
            node.parent = parent;
            parent.children.Add(node);
            return null;
        }

        static string SimulateHierarchyRemove(HierarchyPaths<HierarchyNode> paths, PivotHierarchyDraft.Step step,
            HashSet<Transform> removed)
        {
            var node = paths.Find(step.path);
            if (node == null || node == paths.Root) return $"cannot remove '{step.path}'";
            removed.UnionWith(node.Walk().Select(n => n.source).Where(t => t != null));
            node.parent.children.Remove(node);
            return null;
        }

        static string SimulateHierarchyRename(HierarchyPaths<HierarchyNode> paths, PivotHierarchyDraft.Step step)
        {
            var names = new Dictionary<HierarchyNode, string>();
            foreach (var (path, name) in step.renames)
            {
                var node = paths.Find(path);
                if (node == null || node == paths.Root) return $"cannot rename '{path}'";
                string problem = NameProblem(name);
                if (problem != null) return problem;
                if (names.ContainsKey(node)) return $"'{path}' is renamed twice";
                names.Add(node, name);
            }
            string clash = HierarchyRenameRefusal(names);
            if (clash != null) return clash;
            foreach (var pair in names) pair.Key.name = pair.Value;
            return null;
        }

        static string HierarchyRenameRefusal(Dictionary<HierarchyNode, string> names)
        {
            foreach (var parent in names.Keys.Select(n => n.parent).Distinct())
            {
                var clash = parent.children.GroupBy(n => names.TryGetValue(n, out var name) ? name : n.name, StringComparer.Ordinal)
                    .FirstOrDefault(g => g.Count() > 1 && g.Any(names.ContainsKey));
                if (clash != null) return $"'{parent.name}' would have two children named '{clash.Key}'";
            }
            return null;
        }

        static IEnumerable<FbxNode> FbxHierarchyChildren(FbxNode node)
        {
            for (int i = 0; i < node.GetChildCount(); i++) yield return node.GetChild(i);
        }

        // Unity imports the second and later of same-named siblings as "<name> 1", "<name> 2", … (seen on 6000.0), and
        // the draft, the paths and the objects' IDs all go by those names. Each child with the name in the file and the one
        // the import gives it; free is false where another sibling already holds that one, and the import's own naming is
        // then not known.
        static List<(FbxNode node, string name, string imported, bool free)> ChildrenAsImported(FbxNode node)
        {
            var children = FbxHierarchyChildren(node).Select(c => (node: c, name: c.GetName())).ToList();
            var taken = new HashSet<string>(children.Select(c => c.name), StringComparer.Ordinal);
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            var named = new List<(FbxNode, string, string, bool)>(children.Count);
            foreach (var (child, name) in children)
            {
                seen.TryGetValue(name, out int earlier);
                seen[name] = earlier + 1;
                string imported = earlier == 0 ? name : name + " " + earlier;
                named.Add((child, name, imported, earlier == 0 || taken.Add(imported)));
            }
            return named;
        }

        // The written file takes the names its nodes are imported under, so a node keeps the name and the place it is seen
        // under, whatever the edits do to its namesakes. Refused where those are not known. With only, just the children
        // that have one of these names, in the file or as imported: the others are left as they are, known or not.
        static void NameChildrenAsImported(FbxNode node, HashSet<string> only = null)
        {
            foreach (var (child, name, imported, free) in ChildrenAsImported(node))
            {
                if (only != null && !only.Contains(name) && !only.Contains(imported)) continue;
                if (!free)
                    throw new FbxStructureRefusalException(
                        $"'{node.GetName()}' has several children named '{name}' and one named '{imported}' in the FBX; rename one in the source first");
                if (imported != name) child.SetName(imported);
            }
        }

        static void NameAsUnityImports(FbxNode node)
        {
            NameChildrenAsImported(node);
            foreach (var child in FbxHierarchyChildren(node)) NameAsUnityImports(child);
        }

        // The file's nodes by the paths the import shows them at, the file as it is.
        static HierarchyPaths<FbxNode> IndexAsImported(FbxNode root)
            => new HierarchyPaths<FbxNode>(root, node => ChildrenAsImported(node).Select(c => (c.node, c.free ? c.imported : c.name)));

        static HierarchyPaths<FbxNode> IndexFbxHierarchy(FbxNode root)
            => new HierarchyPaths<FbxNode>(root, n => n.GetName(), FbxHierarchyChildren);

        static FbxNode RequiredHierarchyNode(HierarchyPaths<FbxNode> paths, string path)
            => paths.Find(path) ?? throw new FbxStructureRefusalException($"'{path}' was not found in the FBX at the place the import shows it");

        // All steps are applied to the same worker-owned SDK document. Nothing is imported between them.
        static void EditHierarchy(FbxSourceDocument document, FbxNode root, Plan plan)
        {
            NameAsUnityImports(root);
            var paths = IndexFbxHierarchy(root);
            // Resolve original identities once, before an edit can change a sibling ordinal or ancestor path. A node the
            // import adds itself (an OnPostprocessMeshHierarchy) is not in the file: one the draft leaves where it was is
            // made again by the next import, so only a node whose path the draft changes must be found.
            var existing = plan.nodes.Select(n => CaptureHierarchyNode(paths, n)).Where(e => e.node != null).ToList();
            // Unity takes the file's only top node as the model's root: the draft as a whole must not change whether there
            // is one. The steps between may pass through either, as nothing is written or imported until all are done.
            var sceneRoot = document.Scene.GetRootNode();
            bool oneTop = sceneRoot.GetChildCount() == 1;
            foreach (var step in plan.hierarchySteps)
            {
                EditHierarchyStep(document, paths, preserveHierarchy: true, step);
                paths = IndexFbxHierarchy(root);
            }
            if (!plan.preserveHierarchy && oneTop != (sceneRoot.GetChildCount() == 1))
                throw new FbxStructureRefusalException("the hierarchy would change which node Unity imports as the model's root");
            foreach (var item in existing)
                if (paths.Find(item.path) != item.node)
                    throw new FbxStructureRefusalException($"the final FBX node at '{item.path}' does not match the planned node; the hierarchy was not written");
            // Temporary node names must not change which mesh belongs to a node. A shared mesh may
            // become owned by one surviving node only after another node is removed later in the draft.
            foreach (var item in existing.Where(e => e.mesh != null && e.mesh.GetNodeCount() == 1))
                item.mesh.SetName(item.node.GetName());
        }

        static (FbxNode node, string path, FbxMesh mesh) CaptureHierarchyNode(HierarchyPaths<FbxNode> paths, Node planned)
        {
            var node = planned.oldPath == planned.newPath && planned.oldName == planned.newName
                ? paths.Find(planned.oldPath) : RequiredHierarchyNode(paths, planned.oldPath);
            if (node == null) return (null, planned.newPath, null);
            var mesh = node.GetMesh();
            return (node, planned.newPath, mesh != null && mesh.GetName() == node.GetName() ? mesh : null);
        }

        static void EditHierarchyStep(FbxSourceDocument document, HierarchyPaths<FbxNode> paths,
            bool preserveHierarchy, PivotHierarchyDraft.Step step)
        {
            switch (step.kind)
            {
                case PivotHierarchyDraft.StepKind.AddEmpty:
                    AddHierarchyNode(document, RequiredHierarchyNode(paths, step.parentPath), preserveHierarchy, step.name);
                    break;
                case PivotHierarchyDraft.StepKind.Move:
                    MoveNode(document, RequiredHierarchyNode(paths, step.path), RequiredHierarchyNode(paths, step.parentPath), preserveHierarchy);
                    break;
                case PivotHierarchyDraft.StepKind.Remove:
                    RemoveHierarchyNode(document, RequiredHierarchyNode(paths, step.path), preserveHierarchy);
                    break;
                case PivotHierarchyDraft.StepKind.Rename:
                    RenameHierarchyNodes(paths, step.renames);
                    break;
            }
        }

        static void AddHierarchyNode(FbxSourceDocument document, FbxNode parent, bool preserveHierarchy, string name)
        {
            if (parent == document.Scene.GetRootNode() && !preserveHierarchy && parent.GetChildCount() == 1)
                throw new FbxStructureRefusalException("a node beside the file's only top node would change which node Unity imports as the model's root");
            parent.AddChild(FbxNode.Create(document.Scene, name));
        }

        static void RemoveHierarchyNode(FbxSourceDocument document, FbxNode node, bool preserveHierarchy)
        {
            var parent = node.GetParent();
            if (parent == document.Scene.GetRootNode() && !preserveHierarchy && parent.GetChildCount() == 2)
                throw new FbxStructureRefusalException("the removal would leave one top node in the file, which Unity would import as the model's root");
            FbxStructureEdit.RemoveSubtree(node);
        }

        static void RenameHierarchyNodes(HierarchyPaths<FbxNode> paths, IEnumerable<(string path, string name)> renames)
        {
            // Resolve every old path before changing any name (including the path's ancestors).
            var found = renames.Select(r => (node: RequiredHierarchyNode(paths, r.path), name: r.name)).ToList();
            foreach (var (node, name) in found) node.SetName(name);
        }
    }
}
#endif
