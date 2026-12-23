// PivotTool.Meshes.cs — what reStruct writes into the FBX at once: a mesh split into its elements, meshes merged, a scale
// baked, a leaning part made straight.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class PivotTool
    {
        const string SplitTooltip =
            "Splits the picked node's mesh into its elements (the pieces whose polygons share no point) in the FBX, up to 64 of them: each becomes a mesh of its " +
            "own on a new child named {name}_Part{N}, at the node's place, with its materials and its polygons, UVs, normals and colours as the " +
            "file has them. The node stays as the parts' container, without a mesh. What used the node's mesh, renderer or filter in scenes " +
            "and prefabs is named in the result. The file cannot be undone.";

        string SplitBlockedBy(PivotHierarchyDraft.Item item)
        {
            if (item.source < 0 || !item.hasMesh) return "Pick a node that shows a mesh";
            if (item.source == 0)
                return "The model's root shows this mesh: with parts below it Unity would take another node as the root. Put the mesh on a child node first";
            if (draft.Changed) return "Apply or revert the hierarchy edits first: one change of the file at a time";
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (JobBlockedBy != null) return JobBlockedBy;
            if (ReadingBlockedBy != null) return ReadingBlockedBy;
            if (EditBlockedBy is string editBlock) return editBlock;
            if (CopyBlockedBy(new[] { item.source }) is string copyBlock) return copyBlock;
            if (!PivotMove.IsNoMove(pivot, Bounds)) return "Apply or reset the pivot first: one change of the file at a time";
            return null;
#else
            return "Writing into an FBX needs the FBX Exporter package (com.unity.formats.fbx)";
#endif
        }

        void StartSplit(int source)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (target == null || draft == null || source < 0 || source >= target.nodes.Count) return;
            var item = draft.Items.FirstOrDefault(i => i.source == source);
            if (item == null || SplitBlockedBy(item) != null) return;
            string modelPath = target.fbxPath;
            // The file's path of the node (escaped names with their ordinals), as the FBX writes look nodes up.
            string path = CollisionHierarchyAnalyzer.RelativePath(target.nodes[0].model, target.nodes[source].model);
            string name = target.nodes[source].name;
            FbxNodeRename.Outcome outcome = null;
            Run(FbxNodeRename.Stages(new UiJob("reStruct"), modelPath, $"Splitting '{name}' into its elements in {System.IO.Path.GetFileName(modelPath)}",
                    () => FbxNodeRename.SplitElements(modelPath, path), took => outcome = took)
                .Then((_, error) =>
                {
                    if (error is OperationCanceledException) { resultState = UiState.NotRun; resultLine = "Stopped: the file was not changed"; }
                    else if (error != null)
                    {
                        resultState = UiState.Error;
                        resultLine = $"'{name}' was not split: {error.Message}";
                        UvtLog.Error("[Pivot] " + error);
                    }
                    else if (outcome == null) { resultState = UiState.NotRun; resultLine = "Cancelled: nothing changed"; }
                    else if (!outcome.Done) { resultState = UiState.Error; resultLine = $"'{name}' was not split: {outcome.refusal}"; }
                    else
                    {
                        resultState = outcome.warnings.Count > 0 ? UiState.Warning : UiState.Ok;
                        resultLine = $"'{name}' split into {outcome.renamed} element(s); {outcome.rebound.Count} scene/prefab file(s) rebound"
                            + (outcome.warnings.Count > 0 ? "; " + string.Join("; ", outcome.warnings) : "");
                        Context?.RefreshShown();
                    }
                    draft = null;
                    stale = true;
                    Repaint();
                    SceneView.RepaintAll();
                }));
#endif
        }

        const string AlignTooltip =
            "Turns the picked node onto the least box of its own mesh, in the FBX: the node's rotation takes the box's turn and the mesh's " +
            "points, normals and tangents turn back, so the mesh stands square with its node. Nothing moves in the scene: its children " +
            "keep their places. Refused for a skinned, shared or animated mesh, a node scaled differently along its axes, and where a scene " +
            "or prefab sets, adds to or places what the turn would move.";

        const string TurnTooltip =
            "Turns the picked part itself so that it stands square with the model's axes, in the FBX: its mesh is made square with the " +
            "least box of its own mesh, and its node takes the model's axes, so the part turns in the scene (by the least turn), its " +
            "children with it. Refused for a LOD level (it would part from its other levels), a mirrored node, and where a scene or " +
            "prefab places the node itself.";

        string AlignBlockedBy(bool toWorld)
        {
            if (edited <= 0) return "Pick a part of the model: its root stands for the file";
            if (!Node.hasMesh) return $"'{Node.name}' shows no mesh of its own";
            if (!toWorld && leastBox is MeshGeometry.OrientedBounds box && !MinimalBox.IsTurned(box))
                return $"The least box is along the axes of '{Node.name}' already: nothing to turn";
            if (draft != null && draft.Changed) return "Apply or revert the hierarchy edits first: one change of the file at a time";
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (JobBlockedBy != null) return JobBlockedBy;
            if (ReadingBlockedBy != null) return ReadingBlockedBy;
            if (EditBlockedBy is string editBlock) return editBlock;
            if (CopyBlockedBy(new[] { edited }) is string copyBlock) return copyBlock;
            if (!PivotMove.IsNoMove(pivot, Bounds)) return "Apply or reset the pivot first: one change of the file at a time";
            return null;
#else
            return "Writing into an FBX needs the FBX Exporter package (com.unity.formats.fbx)";
#endif
        }

        void StartAlign(bool toWorld)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (target == null || edited <= 0 || edited >= target.nodes.Count || AlignBlockedBy(toWorld) != null) return;
            string modelPath = target.fbxPath, name = Node.name;
            string path = CollisionHierarchyAnalyzer.RelativePath(target.nodes[0].model, Node.model);
            string verb = toWorld ? "turned to the model's axes" : "aligned to its least box";
            FbxNodeRename.Outcome outcome = null;
            Run(FbxNodeRename.Stages(new UiJob("reStruct"), modelPath, $"Turning '{name}' in {System.IO.Path.GetFileName(modelPath)}",
                    () => FbxNodeRename.AlignToBox(modelPath, path, toWorld), took => outcome = took)
                .Then((_, error) =>
                {
                    if (error != null)
                    {
                        resultState = UiState.Error;
                        resultLine = $"'{name}' was not {verb}: {error.Message}";
                        UvtLog.Error("[Pivot] " + error);
                    }
                    else if (outcome == null) { resultState = UiState.NotRun; resultLine = "Cancelled: nothing changed"; }
                    else if (!outcome.Done) { resultState = UiState.Error; resultLine = $"'{name}' was not {verb}: {outcome.refusal}"; }
                    else
                    {
                        resultState = outcome.warnings.Count > 0 ? UiState.Warning : UiState.Ok;
                        resultLine = $"'{name}' {verb}; {outcome.rebound.Count} scene/prefab file(s) rebound"
                            + (outcome.warnings.Count > 0 ? "; " + string.Join("; ", outcome.warnings) : "");
                        Context?.RefreshShown();
                    }
                    leastBox = null;
                    draft = null;
                    stale = true;
                    Repaint();
                    SceneView.RepaintAll();
                }));
#endif
        }

        const string BakeScaleTooltip =
            "Bakes the picked node's scaling into its mesh, in the FBX: the node's scale becomes 1 and its mesh's points, normals and " +
            "tangents take the size instead, so the part looks as it did; its children keep their places. Refused for the root, a node " +
            "at scale 1 or mirrored, a skinned, shared or animated mesh, a parent scaled differently along its axes, and where a scene or " +
            "prefab sets, adds to or places what the bake would change.\n\n" +
            "On the root: bakes the scale the prefab (or the scene) gives the model into the FBX. The model's points and its nodes' " +
            "positions grow by it, the prefab holds the model at scale 1 again, and what the prefab added to it (child objects, " +
            "box/sphere/capsule colliders, a LODGroup) is resized to stand as before. Where the scene, or a prefab nesting the prefab, " +
            "scales it again, that scale stays there divided by the one baked, in every scene and prefab, so every instance looks as " +
            "before (a prefab at scale 1 under a scaled scene instance: the instance's scale is baked and the prefab takes its inverse). " +
            "Refused for a baked scale that differs along its axes, a model used by another prefab or scene, skinned meshes and sidecar data.";

        string BakeScaleBlockedBy(PivotHierarchyDraft.Item item)
        {
            if (item.source < 0) return "Pick a node of the model";
            var node = item.source == 0 ? target.instance : target.nodes[item.source].model;
            if (node == null) return "Pick a node of the model";
            var scale = item.source == 0 ? Vector3.Scale(node.localScale, Inverse(target.nodes[0].model.localScale)) : node.localScale;
            if (Mathf.Approximately(scale.x, 1) && Mathf.Approximately(scale.y, 1) && Mathf.Approximately(scale.z, 1))
                return $"'{node.name}' is at scale 1 already: nothing to bake";
            if (draft.Changed) return "Apply or revert the hierarchy edits first: one change of the file at a time";
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (JobBlockedBy != null) return JobBlockedBy;
            if (ReadingBlockedBy != null) return ReadingBlockedBy;
            if (EditBlockedBy is string editBlock) return editBlock;
            if (CopyBlockedBy(new[] { item.source }) is string copyBlock) return copyBlock;
            if (!PivotMove.IsNoMove(pivot, Bounds)) return "Apply or reset the pivot first: one change of the file at a time";
            return null;
#else
            return "Writing into an FBX needs the FBX Exporter package (com.unity.formats.fbx)";
#endif
        }

        static Vector3 Inverse(Vector3 scale) => new Vector3(1 / scale.x, 1 / scale.y, 1 / scale.z);

        void StartBakeScale(int source)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (target == null || draft == null || source < 0 || source >= target.nodes.Count) return;
            var item = draft.Items.FirstOrDefault(i => i.source == source);
            if (item == null || BakeScaleBlockedBy(item) != null) return;
            string modelPath = target.fbxPath, name = target.nodes[source].name;
            string path = CollisionHierarchyAnalyzer.RelativePath(target.nodes[0].model, target.nodes[source].model);
            var instance = target.instance;
            FbxNodeRename.Outcome outcome = null;
            Run(FbxNodeRename.Stages(new UiJob("reStruct"), modelPath, $"Baking the scale of '{name}' in {System.IO.Path.GetFileName(modelPath)}",
                    () => source == 0 ? FbxNodeRename.BakeModelScale(modelPath, instance) : FbxNodeRename.BakeScale(modelPath, path), took => outcome = took,
                    source == 0 ? FbxNodeRename.BakeModelScaleAhead(modelPath, instance) : null)
                .Then((_, error) =>
                {
                    if (error != null)
                    {
                        resultState = UiState.Error;
                        resultLine = $"The scale of '{name}' was not baked: {error.Message}";
                        UvtLog.Error("[Pivot] " + error);
                    }
                    else if (outcome == null) { resultState = UiState.NotRun; resultLine = "Cancelled: nothing changed"; }
                    else if (!outcome.Done) { resultState = UiState.Error; resultLine = $"The scale of '{name}' was not baked: {outcome.refusal}"; }
                    else
                    {
                        resultState = outcome.warnings.Count > 0 ? UiState.Warning : UiState.Ok;
                        resultLine = (source == 0 ? $"The scale of '{name}' baked into the FBX; {outcome.rebound.Count} scene/prefab file(s) updated to show it as before"
                            : $"The scale of '{name}' baked into its mesh; {outcome.rebound.Count} scene/prefab file(s) rebound")
                            + (outcome.warnings.Count > 0 ? "; " + string.Join("; ", outcome.warnings) : "");
                        Context?.RefreshShown();
                    }
                    leastBox = null;
                    draft = null;
                    stale = true;
                    Repaint();
                    SceneView.RepaintAll();
                }));
#endif
        }

        const string MergeTooltip =
            "Puts the meshes of the rows picked with Ctrl / Cmd + click into the mesh of the picked node, in the FBX: their polygons with " +
            "their UVs, normals and colours, where the file shows them, each on its own material (the picked node takes the materials it " +
            "lacks). The picked node and its mesh keep their names and IDs; the other nodes leave the file. Refused for nodes with children " +
            "(move them out first), skinned or shared meshes, LOD levels mixed, and where a scene or prefab refers to what leaves.";

        string MergeBlockedBy(PivotHierarchyDraft.Item item)
        {
            if (item.source <= 0 || !item.hasMesh) return "Pick the node to keep: one below the root that shows a mesh";
            if (mergePicked.Count == 0) return "Ctrl / Cmd + click the other mesh nodes whose meshes go into the picked one";
            var notMesh = mergePicked.Select(id => draft.Items[id]).FirstOrDefault(i => i.source < 0 || !i.hasMesh);
            if (notMesh != null) return $"'{notMesh.name}' shows no mesh of the model";
            if (draft.Changed) return "Apply or revert the hierarchy edits first: one change of the file at a time";
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (JobBlockedBy != null) return JobBlockedBy;
            if (ReadingBlockedBy != null) return ReadingBlockedBy;
            if (EditBlockedBy is string editBlock) return editBlock;
            if (CopyBlockedBy(mergePicked.Select(id => draft.Items[id].source).Prepend(item.source)) is string copyBlock) return copyBlock;
            if (!PivotMove.IsNoMove(pivot, Bounds)) return "Apply or reset the pivot first: one change of the file at a time";
            return null;
#else
            return "Writing into an FBX needs the FBX Exporter package (com.unity.formats.fbx)";
#endif
        }

        void StartMerge(int kept, List<int> others)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (target == null || draft == null || ReadingBlockedBy != null || JobBlockedBy != null || kept <= 0 || kept >= target.nodes.Count || others.Any(o => o <= 0 || o >= target.nodes.Count)) return;
            var root = target.nodes[0].model;
            string modelPath = target.fbxPath, name = target.nodes[kept].name;
            string keptPath = CollisionHierarchyAnalyzer.RelativePath(root, target.nodes[kept].model);
            var otherPaths = others.Select(o => CollisionHierarchyAnalyzer.RelativePath(root, target.nodes[o].model)).ToList();
            FbxNodeRename.Outcome outcome = null;
            Run(FbxNodeRename.Stages(new UiJob("reStruct"), modelPath, $"Merging {otherPaths.Count} mesh(es) into '{name}' in {System.IO.Path.GetFileName(modelPath)}",
                    () => FbxNodeRename.MergeNodes(modelPath, keptPath, otherPaths), took => outcome = took)
                .Then((_, error) =>
                {
                    if (error != null)
                    {
                        resultState = UiState.Error;
                        resultLine = $"Nothing merged into '{name}': {error.Message}";
                        UvtLog.Error("[Pivot] " + error);
                    }
                    else if (outcome == null) { resultState = UiState.NotRun; resultLine = "Cancelled: nothing changed"; }
                    else if (!outcome.Done) { resultState = UiState.Error; resultLine = $"Nothing merged into '{name}': {outcome.refusal}"; }
                    else
                    {
                        resultState = outcome.warnings.Count > 0 ? UiState.Warning : UiState.Ok;
                        resultLine = $"{otherPaths.Count} mesh(es) merged into '{name}'; {outcome.rebound.Count} scene/prefab file(s) rebound"
                            + (outcome.warnings.Count > 0 ? "; " + string.Join("; ", outcome.warnings) : "");
                        Context?.RefreshShown();
                    }
                    draft = null;
                    mergePicked.Clear();
                    stale = true;
                    Repaint();
                    SceneView.RepaintAll();
                }));
#endif
        }
    }
}
