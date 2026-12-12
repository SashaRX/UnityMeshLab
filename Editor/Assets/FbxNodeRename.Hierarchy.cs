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
        // Simulate the draft against the imported model without changing any Unity object. Every surviving node
        // keeps its original identity even when a sibling is removed, an ancestor moves, or its path changes.
        sealed class HierarchyNode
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

            internal string Path()
            {
                var parts = new List<string>();
                for (var node = this; node.parent != null; node = node.parent)
                {
                    int ordinal = 0;
                    foreach (var sibling in node.parent.children)
                    {
                        if (sibling == node) break;
                        if (sibling.name == node.name) ordinal++;
                    }
                    parts.Add(CollisionHierarchyAnalyzer.PathPart(node.name, ordinal));
                }
                parts.Reverse();
                return parts.Count == 0 ? "." : string.Join("/", parts);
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

        /// <summary>Apply a complete hierarchy draft to one FBX document. A refused step refuses the whole draft;
        /// the original IDs are rebound directly to the final IDs after the final import.</summary>
        internal static Outcome ApplyHierarchy(string modelPath, IReadOnlyList<PivotHierarchyDraft.Step> steps,
            IReadOnlyList<string> expectedPaths = null)
        {
            var outcome = new Outcome();
            if (steps == null || steps.Count == 0) { outcome.refusal = "no hierarchy edit"; return outcome; }
            outcome.refusal = ModelRefusal(modelPath, null);
            if (!outcome.Done) return outcome;
            var plan = new Plan { modelPath = modelPath, model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath), hierarchySteps = steps };
            var modelRoot = plan.model.transform;
            var root = HierarchyNode.Read(modelRoot);
            if (expectedPaths != null && !root.Walk().Select(n => n.Path()).SequenceEqual(expectedPaths))
            {
                outcome.refusal = "the model's hierarchy changed since it was read; refresh the draft";
                return outcome;
            }
            var removed = new HashSet<Transform>();
            var placed = new HashSet<Transform>();
            foreach (var step in steps)
            {
                outcome.refusal = SimulateHierarchyStep(root, step, removed, placed);
                if (!outcome.Done) return outcome;
            }

            outcome.refusal = OpenWorkRefusal(modelPath);
            if (!outcome.Done) return outcome;
            // A single saved-project read for all of the draft's delete and move checks. In particular a mesh
            // shared by two deleted nodes is not considered retained just because the other delete comes later.
            if (removed.Count > 0) outcome.refusal = RemovalRefusal(plan, removed.ToArray(), "the removed nodes");
            else if (placed.Count > 0) SaveAssets();
            if (outcome.Done && placed.Count > 0)
            {
                var ids = new List<long>();
                foreach (var transform in placed)
                    if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(transform, out _, out long id)) ids.Add(id);
                var files = FileIdRebind.PlacementOverrides(AssetDatabase.AssetPathToGUID(modelPath), ids);
                if (files.Count > 0)
                    outcome.refusal = $"{files.Count} scene/prefab file(s) override the place of nodes affected by the hierarchy moves ({string.Join(", ", files.Take(3))}); revert those overrides first";
            }
            if (!outcome.Done) return outcome;

            foreach (var node in root.Walk().Skip(1).Where(n => n.source != null))
            {
                var item = new Node
                {
                    transform = node.source, oldName = node.source.name, newName = node.name,
                    oldPath = CollisionHierarchyAnalyzer.RelativePath(modelRoot, node.source), newPath = node.Path()
                };
                plan.nodes.Add(item);
                plan.paths[item.oldPath] = item.newPath;
                if (item.oldName != item.newName) plan.changed.Add(item);
            }
            plan.inputs = string.Join("\n", steps.Select(s => s.ToString())) + "\n" +
                string.Join("\n", plan.nodes.Select(n => n.oldPath + " -> " + n.newPath));
            plan.removedWords = $"hierarchy changed ({steps.Count} step(s))";
            return Run(plan, outcome);
        }

        static string SimulateHierarchyStep(HierarchyNode root, PivotHierarchyDraft.Step step,
            HashSet<Transform> removed, HashSet<Transform> placed)
        {
            HierarchyNode Find(string path) => root.Walk().FirstOrDefault(n => n.Path() == path);
            switch (step.kind)
            {
                case PivotHierarchyDraft.StepKind.AddEmpty:
                {
                    var parent = Find(step.parentPath);
                    if (parent == null) return $"'{step.parentPath}' is not a node of the model";
                    string problem = NameProblem(step.name);
                    if (problem != null) return problem;
                    parent.children.Add(new HierarchyNode { name = step.name, parent = parent });
                    return null;
                }
                case PivotHierarchyDraft.StepKind.Move:
                {
                    var node = Find(step.path);
                    var parent = Find(step.parentPath);
                    if (node == null || node == root || parent == null || parent.Ancestors().Contains(node) || node.parent == parent)
                        return $"cannot move '{step.path}' under '{step.parentPath}'";
                    // Only the two chains below the shared ancestor affect where the instance puts the moved
                    // node. A new empty node in either chain has no existing override to look for.
                    var common = node.parent.Ancestors().First(a => parent.Ancestors().Contains(a));
                    foreach (var at in node.Ancestors().TakeWhile(a => a != common)
                        .Concat(parent.Ancestors().TakeWhile(a => a != common)))
                        if (at.source != null) placed.Add(at.source);
                    node.parent.children.Remove(node);
                    node.parent = parent;
                    parent.children.Add(node);
                    return null;
                }
                case PivotHierarchyDraft.StepKind.Remove:
                {
                    var node = Find(step.path);
                    if (node == null || node == root) return $"cannot remove '{step.path}'";
                    foreach (var below in node.Walk())
                        if (below.source != null) removed.Add(below.source);
                    node.parent.children.Remove(node);
                    return null;
                }
                case PivotHierarchyDraft.StepKind.Rename:
                {
                    var names = new Dictionary<HierarchyNode, string>();
                    foreach (var (path, name) in step.renames)
                    {
                        var node = Find(path);
                        if (node == null || node == root) return $"cannot rename '{path}'";
                        string problem = NameProblem(name);
                        if (problem != null) return problem;
                        if (names.ContainsKey(node)) return $"'{path}' is renamed twice";
                        names.Add(node, name);
                    }
                    foreach (var pair in names) pair.Key.name = pair.Value;
                    foreach (var parent in names.Keys.Select(n => n.parent).Distinct())
                    {
                        var clash = parent.children.GroupBy(n => n.name, StringComparer.Ordinal)
                            .FirstOrDefault(g => g.Count() > 1 && g.Any(names.ContainsKey));
                        if (clash != null) return $"'{parent.name}' would have two children named '{clash.Key}'";
                    }
                    return null;
                }
                default: return "unknown hierarchy edit";
            }
        }

        // All steps are applied to the same worker-owned SDK document. Nothing is imported between them.
        static void EditHierarchy(FbxSourceDocument document, FbxNode root, Plan plan)
        {
            FbxNode At(string path)
                => (path == "." ? root : FbxNodeAt(root, path))
                    ?? throw new FbxStructureRefusalException($"'{path}' was not found in the FBX at the place the import shows it");
            // Confirm the final path of each surviving source node (rather than trusting a name shared by two nodes).
            var existing = plan.nodes.Select(n => (node: FbxNodeAt(root, n.oldPath), path: n.newPath))
                .Where(n => n.node != null).ToList();
            foreach (var step in plan.hierarchySteps)
            {
                switch (step.kind)
                {
                    case PivotHierarchyDraft.StepKind.AddEmpty:
                    {
                        var parent = At(step.parentPath);
                        if (parent == document.Scene.GetRootNode() && !plan.preserveHierarchy && parent.GetChildCount() == 1)
                            throw new FbxStructureRefusalException("a node beside the file's only top node would change which node Unity imports as the model's root");
                        parent.AddChild(FbxNode.Create(document.Scene, step.name));
                        break;
                    }
                    case PivotHierarchyDraft.StepKind.Move:
                        MoveNode(document, At(step.path), At(step.parentPath), plan.preserveHierarchy);
                        break;
                    case PivotHierarchyDraft.StepKind.Remove:
                    {
                        var node = At(step.path);
                        var parent = node.GetParent();
                        if (parent == document.Scene.GetRootNode() && !plan.preserveHierarchy && parent.GetChildCount() == 2)
                            throw new FbxStructureRefusalException("the removal would leave one top node in the file, which Unity would import as the model's root");
                        FbxStructureEdit.RemoveSubtree(node);
                        break;
                    }
                    case PivotHierarchyDraft.StepKind.Rename:
                    {
                        // Resolve every old path before changing any name (including the path's ancestors).
                        var found = step.renames.Select(r => (node: At(r.path), name: r.name)).ToList();
                        foreach (var (node, name) in found)
                        {
                            var mesh = node.GetMesh();
                            if (mesh != null && mesh.GetName() == node.GetName() && mesh.GetNodeCount() == 1) mesh.SetName(name);
                            node.SetName(name);
                        }
                        break;
                    }
                }
            }
            foreach (var item in existing)
                if (FbxNodeAt(root, item.path) != item.node)
                    throw new FbxStructureRefusalException($"the final FBX node at '{item.path}' does not match the planned node; the hierarchy was not written");
        }
    }
}
#endif
