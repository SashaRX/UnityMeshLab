// PivotTool.Meshes.cs — reStruct's part Meshes: what is written into the FBX the moment its button is pressed. A mesh
// split into its pieces, meshes merged, a scale baked, a leaning part straightened (and, in PivotTool.Elements.cs,
// picked pieces taken out).
//
// Every button is there for the row picked in the tree and says under itself what it does to that row, or why it cannot.
// What stops them all alike (edits of the tree that wait, Prefab Mode, a mesh with unsaved changes) is said once, on top.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class PivotTool
    {
        void DrawMeshesPart()
        {
            DrawMeshesBlock();
            UiSection.Draw("Change the meshes", () =>
            {
                var item = PickedRow ?? draft.Root;
                DrawWrite(SplitLabel, SplitTooltip, $"'{Short(item.name)}' becomes one node per piece of its mesh (a stretch of its surface that touches no other).",
                    SplitProblem(item), WriteNowBlockedBy(item.source), () => StartSplit(item.source));
                if (item.source == 0 && item.hasMesh) DrawRootMeshWay();

                var others = MergedAway();
                DrawWrite(others.Count > 0 ? $"Merge {others.Count + 1} Meshes" : "Merge Meshes", MergeTooltip,
                    $"{Listed(others.Select(id => draft.Items[id].name))} {(others.Count == 1 ? "goes" : "go")} into '{Short(item.name)}', which stays: the row clicked last.",
                    MergeProblem(item, others), WriteNowBlockedBy(others.Select(id => draft.Items[id].source).Append(item.source).ToArray()),
                    () => StartMerge(item.source, others.Select(id => draft.Items[id].source).ToList()));

                DrawWrite("Bake Scale", BakeScaleTooltip, item.source == 0
                        ? $"The scale {ScaleWords(SetScale(item))} the prefab or the scene gives the model goes into the FBX; it looks as before."
                        : $"The scale {ScaleWords(SetScale(item))} of '{Short(item.name)}' goes into its mesh; it looks as before.",
                    BakeScaleProblem(item), WriteNowBlockedBy(item.source), () => StartBakeScale(item.source));
            }, "Each button changes the FBX at once, for the row picked in the tree.", "reStruct.Meshes");
            DrawResult(Place.Meshes);
            UiSection.Gap();
            DrawStraighten();
            DrawResult(Place.Straighten);
            UiSection.Gap();
            DrawElements();
            DrawResult(Place.Elements);
        }

        // What stops every button of the part, with the way out where there is one.
        void DrawMeshesBlock()
        {
            // A job in flight is seen in the strip under the window, and ends by itself.
            if (JobBlockedBy != null || ReadingBlockedBy != null || MeshesBlockedBy is not string why) return;
            UiStatus.Line(UiState.Warning, why);
            // Written out, not put together from the part's name: the guide finds a button by the words in the code.
            if (draft.Changed && UiActions.Button("Go to Names & Tree", "Shows the edits of the tree with Apply Names & Hierarchy and Revert."))
                ShowPart(Part.Tree);
            UiSection.Gap();
        }

        // A button that writes the FBX at once, and under it what it does to the picked row, or why it cannot be pressed for it.
        void DrawWrite(string label, string tooltip, string does, string problem, string blocked, Action start)
        {
            if (UiActions.Button(label, tooltip, UiRole.Overwrite, problem ?? blocked)) Later(() => start());
            UiStatus.Note(problem ?? does);
        }

        // Names in a line, no more than fit there.
        static string Listed(IEnumerable<string> names)
        {
            var all = names.ToList();
            return string.Join(", ", all.Take(3).Select(n => $"'{Short(n)}'")) + (all.Count > 3 ? $" and {all.Count - 3} more" : "");
        }

        // Why no mesh can be changed now, whichever row is picked; null when one can.
        string MeshesBlockedBy
        {
            get
            {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
                if (JobBlockedBy != null) return JobBlockedBy;
                if (ReadingBlockedBy != null) return ReadingBlockedBy;
                if (draft != null && draft.Changed)
                    return $"{Edits(draft.ChangeCount)} of the tree {(draft.ChangeCount == 1 ? "waits: write it" : "wait: write them")} first (Apply Names & Hierarchy) or press Revert, both in {TreePart}";
                return EditBlockedBy;
#else
                return NoExporter;
#endif
            }
        }

        string WriteNowBlockedBy(params int[] nodes) => MeshesBlockedBy ?? CopyBlockedBy(nodes);

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        /// <summary>
        /// One change of the meshes, written into the FBX: <paramref name="doing"/> while it runs, then what came of it under its
        /// own box, <paramref name="failed"/> with the reason or <paramref name="done"/> with the files updated to fit.
        /// </summary>
        void RunMeshWrite(Place at, string doing, Func<FbxNodeRename.Outcome> change, string failed, Func<FbxNodeRename.Outcome, string> done, string backupOf,
            FbxNodeRename.IAhead ahead = null)
        {
            string modelPath = target.fbxPath, file = System.IO.Path.GetFileName(modelPath);
            FbxNodeRename.Outcome outcome = null;
            string backupBefore = FileBackup.Last;
            Run(FbxNodeRename.Stages(new UiJob("reStruct"), modelPath, $"{doing} in {file}", change, took => outcome = took, ahead)
                .Then((_, error) =>
                {
                    bool written = outcome?.Done == true || FbxNodeRename.WrittenBefore(error);
                    if (error is OperationCanceledException || (error == null && outcome == null)) Say(at, UiState.NotRun, "Cancelled: nothing was written", true);
                    else if (error != null)
                    {
                        Say(at, UiState.Error, written
                            ? $"The FBX is written, but bringing it back into Unity failed: {error.Message}. See the Console"
                            : $"{failed}: {error.Message}", true);
                        UvtLog.Error("[reStruct] " + error);
                    }
                    else if (!outcome.Done) Say(at, UiState.Error, $"{failed}: {outcome.refusal}", true);
                    else Say(at, outcome.warnings.Count > 0 ? UiState.Warning : UiState.Ok, done(outcome) + Updated(outcome) + Warned(outcome), true);
                    if (FileBackup.Last != backupBefore) TookBackup(FileBackup.Last, $"{backupOf} in '{file}'");
                    if (written && target != null && target.fbxPath == modelPath)
                    {
                        // The node a pivot was placed on is another now: the point would stand elsewhere on it.
                        if (Placed) resultLine += PivotDropped;
                        pivot = Vector3.zero;
                        leastBox = null;
                        draft = null;
                        DropElements();
                    }
                    if (written) Context?.RefreshShown();
                    stale = true;
                    Repaint();
                    SceneView.RepaintAll();
                }));
        }
#endif

        // The file's path of a node (escaped names with their ordinals), as the FBX writes look nodes up.
        string FilePath(int node) => CollisionHierarchyAnalyzer.RelativePath(target.nodes[0].model, target.nodes[node].model);

        // ── Split ──

        const string SplitLabel = "Split into Pieces";

        const string SplitTooltip =
            "Each piece of the mesh (a stretch of its surface that touches no other) becomes a mesh of its own on a new node {name}_Part{N} under the picked one, " +
            "at the same place, with its materials, UVs, normals and colours. The picked node stays, without a mesh. A mesh of more than 64 pieces is refused.\n\n" +
            "Scenes and prefabs that use the node's mesh themselves are named in the result. Undo does not take the file back (Show Backup).";

        static string SplitProblem(PivotHierarchyDraft.Item item)
            => item.source < 0 || !item.hasMesh ? $"'{Short(item.name)}' shows no mesh: click a node that does"
                : item.source == 0 ? RootMeshProblem : null;

        const string RootMeshProblem = "The model is a single object, so its mesh stands on the root and nothing can stand beside it.";

        // A file with one object: Unity makes that object the root. An import setting gives the file a root of its own, and the
        // mesh a node below it. It is the user's to turn on: the mesh's object is another one then, in every scene.
        void DrawRootMeshWay()
        {
            UiStatus.Note("To give the mesh a node of its own, turn on Preserve Hierarchy in the FBX's import settings (tab Model) and press Apply there. " +
                "Then look over the copies in your scenes: materials and components changed on them may have to be set again.");
            if (UiActions.Button("Open Import Settings", $"Opens the import settings of '{System.IO.Path.GetFileName(target.fbxPath)}' in a window of their own. Changes nothing."))
                EditorUtility.OpenPropertyEditor(AssetDatabase.LoadMainAssetAtPath(target.fbxPath));
        }

        void StartSplit(int source)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (target == null || draft == null || source < 0 || source >= target.nodes.Count) return;
            var item = draft.Items.FirstOrDefault(i => i.source == source);
            if (item == null || SplitProblem(item) != null || WriteNowBlockedBy(source) != null) return;
            string modelPath = target.fbxPath, path = FilePath(source), name = target.nodes[source].name;
            RunMeshWrite(Place.Meshes, $"Splitting '{name}' into its pieces", () => FbxNodeRename.SplitElements(modelPath, path),
                $"'{name}' was not split", outcome => $"'{name}' is split into {MeshValidation.Plural(outcome.renamed, "piece", "pieces")}", $"'{name}' split");
#endif
        }

        // ── Merge ──

        const string MergeTooltip =
            "Puts the meshes of the rows picked together (Ctrl / Cmd or Shift + click) into the mesh of the row clicked last: polygons with their UVs, normals " +
            "and colours, each on its own material, where they are now. That node keeps its name; the other nodes leave the FBX.\n\n" +
            "Not possible for a node with children that would go into another (the one that stays may have them), skinned meshes, a mesh several nodes show, " +
            "LODs of different levels, and where a scene or prefab uses what would leave. Undo does not take the file back (Show Backup).";

        // The rows picked beside the one that stays, in the tree's order.
        List<int> MergedAway() => draft.Walk().Select(w => w.item.id).Where(id => id != selectedItem && picked.Contains(id)).ToList();

        string MergeProblem(PivotHierarchyDraft.Item item, List<int> others)
        {
            if (others.Count == 0) return "Ctrl / Cmd + click several mesh rows: they go into the one clicked last.";
            foreach (var at in others.Select(id => draft.Items[id]).Append(item))
                if (at.source <= 0 || !at.hasMesh) return $"'{Short(at.name)}' shows no mesh to merge: Ctrl / Cmd + click it to leave it out";
            int level = MeshNaming.LodIndex(item.name);
            var otherLevel = others.Select(id => draft.Items[id]).FirstOrDefault(i => MeshNaming.LodIndex(i.name) != level);
            if (otherLevel != null) return $"'{Short(otherLevel.name)}' and '{Short(item.name)}' are of different LOD levels";
            var parent = others.Select(id => draft.Items[id]).FirstOrDefault(i => i.children.Count > 0);
            return parent != null ? $"'{Short(parent.name)}' has nodes below it, which would go with it: move them out first ({TreePart})" : null;
        }

        void StartMerge(int kept, List<int> others)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (target == null || draft == null || others.Count == 0 || others.Append(kept).Any(o => o <= 0 || o >= target.nodes.Count)
                || WriteNowBlockedBy(others.Append(kept).ToArray()) != null) return;
            string modelPath = target.fbxPath, name = target.nodes[kept].name, keptPath = FilePath(kept);
            var otherPaths = others.Select(FilePath).ToList();
            RunMeshWrite(Place.Meshes, $"Merging {MeshValidation.Plural(otherPaths.Count, "mesh", "meshes")} into '{name}'", () => FbxNodeRename.MergeNodes(modelPath, keptPath, otherPaths),
                $"Nothing merged into '{name}'", _ => $"{MeshValidation.Plural(otherPaths.Count, "mesh", "meshes")} merged into '{name}'", $"meshes merged into '{name}'");
#endif
        }

        // ── Bake Scale ──

        const string BakeScaleTooltip =
            "Gives the picked node the scale 1: its mesh takes the size instead, so it looks as before and its children keep their places.\n\n" +
            "On the root it takes the scale the prefab or the scene gives the model: the whole model takes the size in the FBX, the prefab holds it at scale 1, " +
            "and every copy in scenes and prefabs looks as before. Only for the same scale along every axis, and a model no other prefab or scene uses.\n\n" +
            "Not possible for a mirrored node, a skinned or animated mesh, a mesh several nodes show, a parent scaled differently along its axes, and where a scene " +
            "or prefab sets what would change. Undo does not take the file back (Show Backup).";

        // The scale Bake Scale takes: a node's own, the root's as the prefab or the scene sets it over the file's.
        Vector3 SetScale(PivotHierarchyDraft.Item item)
        {
            if (item.source < 0) return Vector3.one;
            if (item.source > 0) return target.nodes[item.source].model.localScale;
            return Vector3.Scale(target.instance.localScale, Inverse(target.nodes[0].model.localScale));
        }

        static bool IsOne(Vector3 scale) => Mathf.Approximately(scale.x, 1) && Mathf.Approximately(scale.y, 1) && Mathf.Approximately(scale.z, 1);

        static string ScaleWords(Vector3 scale)
            => Mathf.Approximately(scale.x, scale.y) && Mathf.Approximately(scale.y, scale.z) ? UiNumber.Of(scale.x, "0.###")
                : $"({UiNumber.Of(scale.x, "0.###")}, {UiNumber.Of(scale.y, "0.###")}, {UiNumber.Of(scale.z, "0.###")})";

        string BakeScaleProblem(PivotHierarchyDraft.Item item)
        {
            if (item.source < 0) return $"'{Short(item.name)}' is not in the FBX yet: write it first ({TreePart})";
            if (!IsOne(SetScale(item))) return null;
            // The Inspector shows the file's own scale on the root (100 from Blender): saying it is 1 would contradict it.
            var ofFile = target.nodes[0].model.localScale;
            return item.source > 0 ? $"'{Short(item.name)}' has the scale 1 already."
                : IsOne(ofFile) ? "The model has the scale 1 already."
                : $"The scale {ScaleWords(ofFile)} comes from the FBX itself. On the root, Bake Scale only takes a scale set in the prefab or the scene.";
        }

        static Vector3 Inverse(Vector3 scale) => new Vector3(1 / scale.x, 1 / scale.y, 1 / scale.z);

        void StartBakeScale(int source)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (target == null || draft == null || source < 0 || source >= target.nodes.Count) return;
            var item = draft.Items.FirstOrDefault(i => i.source == source);
            if (item == null || BakeScaleProblem(item) != null || WriteNowBlockedBy(source) != null) return;
            string modelPath = target.fbxPath, name = target.nodes[source].name, path = FilePath(source);
            var instance = target.instance;
            RunMeshWrite(Place.Meshes, $"Baking the scale of '{name}'",
                () => source == 0 ? FbxNodeRename.BakeModelScale(modelPath, instance) : FbxNodeRename.BakeScale(modelPath, path),
                $"The scale of '{name}' was not baked", _ => source == 0 ? $"The scale of '{name}' is baked into the FBX" : $"The scale of '{name}' is baked into its mesh",
                $"scale of '{name}' baked", source == 0 ? FbxNodeRename.BakeModelScaleAhead(modelPath, instance) : null);
#endif
        }

        // ── Straighten a part ──

        const string StraightenTooltip =
            "For a part that leans in its file, or whose axes do not follow its shape. The smallest box around the part shows how it leans; the part, or only its axes, " +
            "is then turned to that box.";

        const string AlignTooltip =
            "Turns the part's axes to its smallest box. The part itself does not move in the scene, and its children keep their places.\n\n" +
            "Not possible for a skinned or animated mesh, a mesh several nodes show, a node scaled differently along its axes, and where a scene or prefab sets what " +
            "would turn. Undo does not take the file back (Show Backup).";

        const string TurnTooltip =
            "Turns the part itself, with its children, by the least turn that sets it straight with the model's axes. It is seen turned in every scene.\n\n" +
            "Not possible for a LOD (it would part from its other levels), a mirrored node, and where a scene or prefab places the part itself. " +
            "Undo does not take the file back (Show Backup).";

        void DrawStraighten()
        {
            UiSection.Draw("Straighten a part", () =>
            {
                string problem = StraightenProblem;
                if (leastBox is not MeshGeometry.OrientedBounds box)
                {
                    if (UiActions.Button("Find Its Smallest Box", "Finds the smallest box around the part, at any angle, and draws it in the 3D view and the Scene view. Changes nothing.",
                        UiRole.Check, problem ?? JobBlockedBy ?? ReadingBlockedBy)) Later(() => StartLeastBox(Place.Straighten));
                    UiStatus.Note(problem ?? $"Shows how '{Short(Node.name)}' leans; then you choose what turns.");
                    return;
                }
                UiStatus.Note(LeastBoxWords(box));
                DrawWrite("Turn Only the Axes", AlignTooltip, "The part stays as it is, its axes follow its shape.",
                    problem ?? (MinimalBox.IsTurned(box) ? null : "Its axes follow its shape already."), WriteNowBlockedBy(edited), () => StartAlign(false));
                DrawWrite("Turn the Part", TurnTooltip, "The part is set straight with the model, and is seen turned in the scenes.",
                    problem ?? (MeshNaming.LodIndex(Node.name) >= 0 ? "A LOD turned alone would part from its other levels." : null), WriteNowBlockedBy(edited), () => StartAlign(true));
                if (UiActions.Button("Hide Box", "Puts the smallest box away; nothing is written.")) DropLeastBox();
            }, StraightenTooltip, "reStruct.Straighten");
        }

        string StraightenProblem
            => PickedRow != null && PivotHierarchyDraft.IsNew(PickedRow) ? $"'{Short(PickedRow.name)}' is not in the FBX yet"
                : edited <= 0 ? "Click a part in the tree: the root stands for the whole model."
                : !Node.hasMesh ? $"'{Short(Node.name)}' shows no mesh of its own: click a part that does." : null;

        void StartAlign(bool turnPart)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (target == null || edited <= 0 || edited >= target.nodes.Count || StraightenProblem != null || WriteNowBlockedBy(edited) != null) return;
            string modelPath = target.fbxPath, name = Node.name, path = FilePath(edited);
            RunMeshWrite(Place.Straighten, $"Turning '{name}'", () => FbxNodeRename.AlignToBox(modelPath, path, turnPart),
                turnPart ? $"'{name}' was not turned" : $"The axes of '{name}' were not turned",
                _ => turnPart ? $"'{name}' is set straight with the model's axes" : $"The axes of '{name}' follow its shape now",
                turnPart ? $"'{name}' turned" : $"axes of '{name}' turned");
#endif
        }
    }
}
