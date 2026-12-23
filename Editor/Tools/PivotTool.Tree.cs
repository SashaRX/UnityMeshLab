// PivotTool.Tree.cs — reStruct's tree: the model's nodes like the Hierarchy, edited as a draft (names, parents, empty
// nodes, deletions) and written into the FBX by one button.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class PivotTool
    {
        // ── The hierarchy: the model's nodes like the Hierarchy, edited as a draft until Apply ──

        const string DragKey = "SashaRX.UnityMeshLab.PivotNode";

        // The draft for the model's tree as read: kept while the model reads the same, built anew otherwise.
        void ReadDraft()
        {
            string signature = target.fbxPath + "|" + string.Join("|", target.nodes.Select(n => $"{n.parent}:{n.name}"));
            if (draft != null && draftFor == signature) return;
            draft = new PivotHierarchyDraft(target.nodes.Select(n => (n.name, n.parent, n.hasMesh)).ToList());
            draftFor = signature;
            folded.Clear();
            mergePicked.Clear();
            selectedItem = 0;
            renaming = -1;
        }

        // The draft's node standing for the picked model node.
        void SelectSource(int source)
        {
            if (draft == null) return;
            var item = draft.Items.FirstOrDefault(i => i.source == source && (i.parent >= 0 || i.id == 0));
            if (item != null) selectedItem = item.id;
        }

        void DrawHierarchy()
        {
            ReadDraft();
            UiSection.Draw("Hierarchy", () =>
            {
                treeRows.Clear();
                int hiddenBelow = int.MaxValue;
                foreach (var (item, depth) in draft.Walk())
                {
                    if (depth > hiddenBelow) continue;
                    hiddenBelow = int.MaxValue;
                    treeRows.Add((item.id, depth));
                    if (item.children.Count > 0 && folded.Contains(item.id)) hiddenBelow = depth;
                }
                float height = Mathf.Min(treeRows.Count * UiTheme.RowHeight + UiTheme.RowGap, UiTheme.StackedListHeight);
                treeScroll = EditorGUILayout.BeginScrollView(treeScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUI.skin.scrollView, GUILayout.Height(height));
                UiList.InView(treeScroll.y, height, treeRows.Count, out int first, out int last);
                GUILayout.Space(first * UiTheme.RowHeight);
                int hoverBefore = hoverItem;
                if (Event.current.type == EventType.MouseMove) hoverItem = -1;
                bool focused = EditorWindow.focusedWindow is UvToolHub;
                for (int r = first; r < last; r++) DrawNodeRow(treeRows[r].id, treeRows[r].depth, focused);
                GUILayout.Space((treeRows.Count - last) * UiTheme.RowHeight);
                EditorGUILayout.EndScrollView();
                TreeKeys(height);
                if (hoverItem != hoverBefore) Repaint();
                if (Event.current.type == EventType.DragExited) dropTarget = -1;
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiStatus.Swatch(PivotPalette.Node, "Node pivots", "Every node's pivot, joined to its parent's: click one to pick it.", true);
                    GUILayout.FlexibleSpace();
                }
                DrawTreeActions();
            }, "The model's nodes. Pick one (here, in the 3D view or the Scene view, or its object in the Hierarchy) to place its pivot. " +
               "The eye at the left hides a node with all below it in the Scene view and the 3D view (Alt + click: the node alone). " +
               "Drag a node onto another to put it under it, rename it (F2), add empty nodes (right click for the row's menu): the edits " +
               "wait for Apply Names & Hierarchy. A double click frames the node's object. " +
               "Keys as in the Hierarchy: Up / Down pick the node above or below, Left / Right close or open it (Alt: the whole branch), " +
               "Home / End the first and the last, F frames, F2 renames, Delete removes.");
        }

        const string TreeKeysName = "reStruct.Tree";

        // The tree's keys, read after its rows were drawn: the picked node moves as in the Hierarchy, F frames, F2 renames, Delete removes.
        void TreeKeys(float viewHeight)
        {
            var key = UiKeys.Read(TreeKeysName);
            if (key == UiKey.None || renaming >= 0 || draft == null) return;
            int id = selectedItem;
            switch (key)
            {
                case UiKey.Rename when id > 0:
                {
                    // The rename field stands on the row: a row scrolled out of view (or under a closed fold) is not
                    // drawn, so it is brought into view first, or the rename does not start.
                    int shown = treeRows.FindIndex(r => r.id == id);
                    if (shown < 0) return;
                    UiKeys.Reveal(ref treeScroll, viewHeight, shown);
                    StartRenaming(id);
                    UiKeys.Use(TreeKeysName);
                    return;
                }
                case UiKey.Delete when id > 0:
                    Later(() => DeleteItem(id, false));
                    UiKeys.Use(TreeKeysName);
                    return;
                case UiKey.Frame when id >= 0 && id < draft.Items.Count:
                    Later(() => FrameItem(id));
                    UiKeys.Use(TreeKeysName);
                    return;
                case UiKey.Rename:
                case UiKey.Delete:
                case UiKey.Frame:
                case UiKey.Enter:
                case UiKey.None:
                    return;
            }

            var rows = new List<UiTreeRow>(treeRows.Count);
            int at = -1;
            for (int r = 0; r < treeRows.Count; r++)
            {
                var item = draft.Items[treeRows[r].id];
                rows.Add(new UiTreeRow(treeRows[r].depth, item.children.Count > 0, !folded.Contains(item.id)));
                if (item.id == id) at = r;
            }
            var move = UiKeys.Tree(key, at, rows, UiKeys.Page(viewHeight));
            if (move.fold >= 0)
            {
                var (foldId, foldDepth) = treeRows[move.fold];
                // Alt opens or closes everything below it too, as in the Hierarchy.
                foreach (var (below, _) in Event.current.alt ? draft.Walk(foldId) : new[] { (draft.Items[foldId], foldDepth) })
                {
                    if (move.open) folded.Remove(below.id);
                    else if (below.children.Count > 0) folded.Add(below.id);
                }
            }
            else if (move.pick >= 0 && move.pick != at)
            {
                int picked = treeRows[move.pick].id;
                mergePicked.Clear();
                selectedItem = picked;
                var source = draft.Items[picked].source;
                if (source >= 0 && source != edited) Later(() => PickNode(source));
                UiKeys.Reveal(ref treeScroll, viewHeight, move.pick);
            }
            UiKeys.Use(TreeKeysName);
            Repaint();
        }

        void DrawNodeRow(int id, int depth, bool focused)
        {
            var item = draft.Items[id];
            var row = GUILayoutUtility.GetRect(0f, UiTheme.RowHeight, GUILayout.ExpandWidth(true));
            var parts = UiTree.Layout(row, depth);
            var e = Event.current;
            if (e.type == EventType.MouseMove && row.Contains(e.mousePosition)) hoverItem = id;
            bool hovered = hoverItem == id;
            bool picked = id == selectedItem || mergePicked.Contains(id);

            UiTree.Band(parts, picked, hovered, focused);
            if (dropTarget == id && e.type == EventType.Repaint) EditorGUI.DrawRect(parts.band, UiTheme.DropZoneHover);

            // The eye: Unity's own scene visibility of the node's object (none for a new empty node, which has no object yet).
            var shownAt = ShownAt(item);
            if (UiTree.Eye(parts.eye, UiTree.VisibilityOf(shownAt), hovered))
            {
                UiTree.ToggleHidden(shownAt, e.alt);
                Repaint();
            }

            if (item.children.Count > 0)
            {
                bool open = !folded.Contains(id);
                bool now = UiTree.Foldout(parts.fold, open);
                if (now != open)
                {
                    // Alt opens or closes everything below it too, as in the Hierarchy.
                    foreach (var (below, _) in e.alt ? draft.Walk(id) : new[] { (item, depth) })
                    {
                        if (now) folded.Remove(below.id);
                        else if (below.children.Count > 0) folded.Add(below.id);
                    }
                }
            }

            if (id == renaming)
            {
                DrawRenameField(parts.label);
                return;
            }

            string kind = id == 0 ? "the model's root" : item.source < 0 ? "a new empty node" : item.hasMesh ? "a node with a mesh" : "a node without a mesh";
            string change = PivotHierarchyDraft.IsNew(item) ? "  new"
                : draft.IsRenamed(item) ? $"  was '{target.nodes[item.source].name}'" + (draft.IsMoved(item) ? ", moved" : "")
                : draft.IsMoved(item) ? "  moved" : "";
            bool changed = change.Length > 0;
            if (mergePicked.Contains(id)) change += "  + merge";
            var content = new GUIContent(item.name, id == 0
                ? "The model's root: its pivot is the model's. Moving it moves every mesh of the file. Drop a node here to put it at the top."
                : item.source < 0 ? "A new empty node: it is made in the FBX by Apply Names & Hierarchy. Drag nodes onto it to group them."
                : $"'{target.nodes[item.source].path}' ({kind}): click to place its pivot, F2 to rename, drag onto another node to move it under that one, double click to frame it, right click for its menu.");
            var label = parts;
            if (changed && e.type == EventType.Repaint)
            {
                UiStatus.Icon(new Rect(row.xMax - UiTheme.RowHeight, row.y, UiTheme.RowHeight, row.height), UiState.Stale);
                label.label.width = Mathf.Max(0f, label.label.width - UiTheme.RowHeight);
            }
            UiTree.Label(label, UiTree.Icon(id == 0 ? "PrefabModel Icon" : item.hasMesh ? "MeshFilter Icon" : "GameObject Icon"),
                content, change, picked, focused, id == selectedItem);

            switch (e.type)
            {
                case EventType.MouseDown when e.button == 0 && row.Contains(e.mousePosition) && EditorGUI.actionKey:
                    // Ctrl / Cmd adds a row to the merge or takes it back; the picked row stays the one kept.
                    UiKeys.Claim(TreeKeysName);
                    if (id != selectedItem && id > 0 && !mergePicked.Remove(id)) mergePicked.Add(id);
                    e.Use();
                    Repaint();
                    break;
                case EventType.MouseDown when e.button == 0 && row.Contains(e.mousePosition):
                    UiKeys.Claim(TreeKeysName);
                    if (id != selectedItem) mergePicked.Clear();
                    selectedItem = id;
                    dragCandidate = id;
                    dragFrom = e.mousePosition;
                    if (item.source >= 0 && item.source != edited) { int source = item.source; Later(() => PickNode(source)); }
                    // A double click frames the node's object, as on every list's row.
                    if (e.clickCount == 2) Later(() => FrameItem(id));
                    e.Use();
                    Repaint();
                    break;
                case EventType.ContextClick when row.Contains(e.mousePosition):
                    UiKeys.Claim(TreeKeysName);
                    selectedItem = id;
                    if (item.source >= 0 && item.source != edited) { int source = item.source; Later(() => PickNode(source)); }
                    RowMenu(id).ShowAsContext();
                    e.Use();
                    break;
                case EventType.MouseDrag when dragCandidate == id && id > 0 && (e.mousePosition - dragFrom).magnitude > UiTheme.RowGap * 2:
                    DragAndDrop.PrepareStartDrag();
                    DragAndDrop.SetGenericData(DragKey, id);
                    DragAndDrop.objectReferences = Array.Empty<UnityEngine.Object>();
                    DragAndDrop.StartDrag(item.name);
                    dragCandidate = -1;
                    e.Use();
                    break;
                case EventType.MouseUp:
                    dragCandidate = -1;
                    break;
                case EventType.DragUpdated when row.Contains(e.mousePosition) && DragAndDrop.GetGenericData(DragKey) is int dragged:
                    bool fits = draft.MoveProblem(dragged, id) == null && draft.Items[dragged].parent != id;
                    DragAndDrop.visualMode = fits ? DragAndDropVisualMode.Move : DragAndDropVisualMode.Rejected;
                    if (dropTarget != (fits ? id : -1)) { dropTarget = fits ? id : -1; Repaint(); }
                    e.Use();
                    break;
                case EventType.DragPerform when row.Contains(e.mousePosition) && DragAndDrop.GetGenericData(DragKey) is int moved:
                    DragAndDrop.AcceptDrag();
                    dropTarget = -1;
                    string refusal = draft.Move(moved, id);
                    resultState = refusal == null ? UiState.Stale : UiState.Error;
                    resultLine = refusal ?? $"'{draft.Items[moved].name}' goes under '{item.name}' with Apply Names & Hierarchy";
                    folded.Remove(id);
                    e.Use();
                    Repaint();
                    break;
            }
        }

        // The object a draft node stands for in the scene (the instance's), or null for a new empty node or a node the instance lacks.
        GameObject ShownAt(PivotHierarchyDraft.Item item)
        {
            if (item.source < 0 || target == null || item.source >= target.nodes.Count) return null;
            var at = target.nodes[item.source].shownAt;
            return at != null ? at.gameObject : null;
        }

        // The row's menu: what the buttons under the tree do, for this node.
        GenericMenu RowMenu(int id)
        {
            var item = draft.Items[id];
            var menu = new GenericMenu();
            var shownAt = ShownAt(item);
            if (shownAt != null)
            {
                bool hidden = SceneVisibilityManager.instance.IsHidden(shownAt);
                menu.AddItem(new GUIContent(hidden ? "Show  (eye)" : "Hide  (eye)"), false, () => UiTree.ToggleHidden(shownAt, false));
                var root = ShownAt(draft.Items[0]);
                if (root != null) menu.AddItem(new GUIContent("Show All"), false, () => SceneVisibilityManager.instance.Show(root, true));
                menu.AddSeparator("");
            }
            if (id > 0) menu.AddItem(new GUIContent("Rename  (F2)"), false, () => StartRenaming(id));
            else menu.AddDisabledItem(new GUIContent("Rename  (the root takes the file's name)"));
            menu.AddItem(new GUIContent("Create Empty Under It"), false, () => CreateEmpty(id));
            if (PivotHierarchyDraft.IsNew(item)) menu.AddItem(new GUIContent("Remove Empty"), false, () => RemoveEmpty(id));
            if (SplitBlockedBy(item) == null) menu.AddItem(new GUIContent("Split Elements (writes the FBX)"), false, () => { int source = item.source; Later(() => StartSplit(source)); });
            else menu.AddDisabledItem(new GUIContent("Split Elements"));
            if (BakeScaleBlockedBy(item) == null) menu.AddItem(new GUIContent("Bake Scale (writes the FBX)"), false, () => { int source = item.source; Later(() => StartBakeScale(source)); });
            else menu.AddDisabledItem(new GUIContent("Bake Scale"));
            if (id > 0)
            {
                menu.AddItem(new GUIContent("Delete  (Del)"), false, () => DeleteItem(id, false));
                if (item.children.Count > 0) menu.AddItem(new GUIContent("Delete, Keep Children"), false, () => DeleteItem(id, true));
            }
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Frame  (double click)"), false, () => FrameItem(id));
            return menu;
        }

        // The node's object in the Scene view: a new empty node's parent stands for it.
        void FrameItem(int id)
        {
            for (var item = draft.Items[id]; item != null; item = item.parent >= 0 ? draft.Items[item.parent] : null)
            {
                if (item.source < 0) continue;
                var at = target.nodes[item.source].shownAt;
                if (at == null) return;
                Selection.activeTransform = at;
                SceneView.lastActiveSceneView?.FrameSelected();
                return;
            }
        }

        void CreateEmpty(int parent)
        {
            int added = draft.AddEmpty(parent);
            folded.Remove(parent);
            selectedItem = added;
            StartRenaming(added);
        }

        void DeleteItem(int id, bool keepChildren)
        {
            if (draft == null || id <= 0 || id >= draft.Items.Count) return;
            string name = draft.Items[id].name;
            string refusal = draft.Delete(id, keepChildren);
            resultState = refusal == null ? UiState.Stale : UiState.Error;
            resultLine = refusal ?? $"'{name}'" + (keepChildren ? " (its children kept)" : " and all below it") + " leave the file with Apply Names & Hierarchy";
            if (refusal == null) selectedItem = 0;
            Repaint();
        }

        void RemoveEmpty(int id)
        {
            string refusal = draft.Remove(id);
            if (refusal != null) { resultState = UiState.Error; resultLine = refusal; }
            else selectedItem = 0;
            Repaint();
        }

        void StartRenaming(int id)
        {
            renaming = id;
            renameText = draft.Items[id].name;
            renameFocus = true;
            Repaint();
        }

        // The name typed in place: Enter or a click away keeps it, Escape leaves the name as it was.
        void DrawRenameField(Rect rect)
        {
            const string control = "PivotNodeRename";
            var e = Event.current;
            if (e.type == EventType.KeyDown && GUI.GetNameOfFocusedControl() == control)
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { EndRenaming(true); e.Use(); return; }
                if (e.keyCode == KeyCode.Escape) { EndRenaming(false); e.Use(); return; }
            }
            GUI.SetNextControlName(control);
            renameText = EditorGUI.TextField(rect, renameText);
            if (renameFocus)
            {
                EditorGUI.FocusTextInControl(control);
                renameFocus = false;
            }
            else if (e.rawType == EventType.MouseDown && !rect.Contains(e.mousePosition)) EndRenaming(true);
        }

        void EndRenaming(bool keep)
        {
            int id = renaming;
            renaming = -1;
            GUI.FocusControl(null);
            if (keep && id > 0 && draft.Items[id].name != renameText)
            {
                string refusal = draft.Rename(id, renameText);
                resultState = refusal == null ? UiState.Stale : UiState.Error;
                resultLine = refusal ?? $"'{renameText}' is written with Apply Names & Hierarchy";
            }
            Repaint();
        }

        // What changes the draft, and the one write that takes it into the FBX.
        void DrawTreeActions()
        {
            var item = selectedItem >= 0 && selectedItem < draft.Items.Count ? draft.Items[selectedItem] : draft.Root;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Create Empty", $"A new empty node under '{item.name}', at its place. Drag nodes onto it to group them; " +
                    "it is made in the FBX by Apply Names & Hierarchy. Also in the row's menu (right click)."))
                    CreateEmpty(item.id);
                if (UiActions.Button("Rename", "Renames the picked node (F2, or the row's menu). Its mesh, where the mesh is the node's own " +
                    "and named after it, takes the name too.", UiRole.Neutral, item.id == 0 ? "The model's root takes the file's name" : null))
                    StartRenaming(item.id);
                if (UiActions.Button("Delete", "Takes the picked node and everything below it out of the tree (Del, or the row's menu, which " +
                    "also deletes a node keeping its children). A node of the model leaves the FBX with Apply Names & Hierarchy, refused " +
                    "where a scene or prefab overrides, adds to or refers to it; a new empty node is simply gone.", UiRole.Danger,
                    item.id == 0 ? "The model's root stands for the file" : null))
                    DeleteItem(item.id, false);
                GUILayout.FlexibleSpace();
            }
            if (draft.DeletedCount > 0)
                UiStatus.Line(UiState.Warning, $"{draft.DeletedCount} node(s) of the model deleted: they leave the FBX with Apply Names & Hierarchy");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Split Elements", SplitTooltip, UiRole.Overwrite, SplitBlockedBy(item)))
                {
                    int source = item.source;
                    Later(() => StartSplit(source));
                }
                mergePicked.RemoveWhere(id => id >= draft.Items.Count || draft.Items[id].parent < 0 || id == item.id);
                if (UiActions.Button(mergePicked.Count > 0 ? $"Merge Meshes ({mergePicked.Count + 1})" : "Merge Meshes", MergeTooltip,
                    UiRole.Overwrite, MergeBlockedBy(item)))
                {
                    int kept = item.source;
                    var others = mergePicked.Select(id => draft.Items[id].source).ToList();
                    Later(() => StartMerge(kept, others));
                }
                if (UiActions.Button("Bake Scale", BakeScaleTooltip, UiRole.Overwrite, BakeScaleBlockedBy(item)))
                {
                    int source = item.source;
                    Later(() => StartBakeScale(source));
                }
                GUILayout.FlexibleSpace();
            }
            int count = draft.ChangeCount;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button(count > 0 ? $"Apply Names & Hierarchy ({count})" : "Apply Names & Hierarchy",
                    HierarchyTooltip, UiRole.Overwrite, HierarchyBlockedBy()))
                    Later(StartHierarchyWrite);
                if (UiActions.Button("Revert", "Drops every edit of the hierarchy not yet applied.", UiRole.Danger,
                    draft.Changed ? null : "Nothing edited"))
                {
                    draft = null;
                    ReadDraft();
                    SelectSource(edited);
                    resultLine = null;
                }
                GUILayout.FlexibleSpace();
            }
        }

        const string HierarchyTooltip =
            "Writes the complete edited hierarchy into the FBX as one transaction: new empty nodes, moves, removals and renames. A moved node keeps its " +
            "place in the scene (its translation, rotation and scaling are set for its new parent), a renamed node's mesh takes its name where " +
            "it is the node's own, and the scenes and prefabs that use the model are rebound to the final objects. The model is imported once after " +
            "all edits succeed; preserving a renamed mesh's ID may need one additional final import. What scenes and prefabs set on a removed node " +
            "(overrides, components and children added to it, references to it) leaves them with it, and the sidecar's UV2 and collision of its " +
            "mesh too; the result names each file. Open scenes with unsaved changes that hold the model are saved first, and said so. A step refused before writing leaves the whole " +
            "FBX unchanged; an error after the write (in the import or the rebind) is reported as such, the FBX already changed. Undo cannot take the write back: " +
            "every file it changes (the FBX and its .meta, the sidecar, each scene and prefab rewritten or saved) is kept as it was just before, under " +
            "Library/MeshLab/Backups (Show Backup; its README says how to put the files back).";

        string HierarchyBlockedBy()
        {
            if (!draft.Changed) return "Edit the hierarchy first: drag a node, rename one or add an empty node";
            if (renaming >= 0) return "Finish the name being typed";
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (JobBlockedBy != null) return JobBlockedBy;
            if (ReadingBlockedBy != null) return ReadingBlockedBy;
            if (EditBlockedBy is string editBlock) return editBlock;
            if (!PivotMove.IsNoMove(pivot, Bounds)) return "Apply or reset the pivot first: one change of the file at a time";
            draft.Steps(out string refusal);
            return refusal;
#else
            return "Writing into an FBX needs the FBX Exporter package (com.unity.formats.fbx)";
#endif
        }

        static string StepsKey(IReadOnlyList<PivotHierarchyDraft.Step> steps)
            => steps == null ? null : string.Join("\n", steps.Select(s => s.ToString()));

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // The scenes named, if still open with unsaved changes, saved as Ctrl+S saves them; then the same write again, if
        // the draft still holds the steps that were refused for them. False when a scene could not be saved. Each scene's
        // file as it was before this save is in the backup already (copied on a worker), and the save is said in the log,
        // the result and the backup's README: the scene's unsaved changes go to its file, and can be taken back from there.
        bool SaveScenesAndWriteAgain(List<string> paths, string stepsKey, string modelPath, FileBackup backup)
        {
            if (draft == null || target == null || !string.Equals(target.fbxPath, modelPath, StringComparison.Ordinal)
                || StepsKey(draft.Steps(out _)) != stepsKey)
            {
                backup.Discard();
                return false;
            }
            var saved = new List<string>();
            foreach (string path in paths)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(path);
                if (!scene.IsValid() || !scene.isLoaded || !scene.isDirty) continue;
                // Copied on the worker; a scene not copied there (a failure noted in the backup) is copied now.
                backup.Add(path);
                if (!UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene))
                {
                    // The scenes saved before this one stay saved: said, with the backup of their files before the save.
                    backup.Dispose();
                    resultState = UiState.Error;
                    resultLine = $"Nothing written: the scene '{scene.name}' holds the model, has unsaved changes and could not be saved"
                        + (saved.Count > 0 ? $"; saved before it with their unsaved changes: {string.Join(", ", saved)} (their files before that save are kept: Show Backup)" : "");
                    UvtLog.Warn("[reStruct] " + resultLine + (saved.Count > 0 ? $" in '{backup.Folder}'" : ""));
                    Repaint();
                    return false;
                }
                saved.Add(path);
                backup.AddNote($"'{path}' was saved with its unsaved changes so that the write could rebind it; the copy here is its file before that save");
                UvtLog.Warn($"[reStruct] Saved the scene '{path}' with its unsaved changes before writing the hierarchy of '{modelPath}', since the write " +
                    $"rebinds its file. Its file as it was before this save: '{backup.Folder}'");
            }
            if (saved.Count == 0)
            {
                backup.Discard();
                return StartHierarchyWrite(true);
            }
            savedScenes = saved;
            // One backup for the saves and the write after them: the write goes on in this folder, and its README says both.
            carriedBackup = backup;
            FileBackup.Carry(backup);
            if (StartHierarchyWrite(true)) return true;
            EndCarriedBackup();
            savedScenes = null;
            return false;
        }

        void EndCarriedBackup()
        {
            if (carriedBackup == null) return;
            FileBackup.EndCarry(carriedBackup);
            carriedBackup = null;
        }

        // The open scenes holding the model with unsaved changes, copied as their files are on a worker (a level's scene is
        // large), then saved and the write run again.
        void BackUpAndSaveScenes(List<string> scenes, string stepsKey, string modelPath, FbxNodeRename.Outcome refused)
        {
            int queuedIn = lifetime;
            var backup = FileBackup.Detached($"scenes saved before a reStruct write of '{modelPath}'", modelPath);
            var job = new UiJob("reStruct").OnWorker("Keeping the scenes' files before saving them", worker =>
            {
                foreach (string path in scenes)
                {
                    worker.Token.ThrowIfCancellationRequested();
                    backup.Add(path);
                }
            });
            bool started = Run(job.Then((how, error) => Later(() =>
            {
                // The window closed meanwhile, the copy was cancelled or failed: nothing is saved or written after it.
                if (queuedIn != lifetime || how != UiJobOutcome.Done)
                {
                    backup.Discard();
                    if (queuedIn != lifetime) return;
                    resultState = how == UiJobOutcome.Cancelled ? UiState.NotRun : UiState.Error;
                    resultLine = how == UiJobOutcome.Cancelled ? "Cancelled before the scenes were saved: nothing written"
                        : $"Nothing written: the scenes' files could not be kept before saving them ({error?.Message})";
                    Repaint();
                    return;
                }
                if (!SaveScenesAndWriteAgain(scenes, stepsKey, modelPath, backup) && resultState == UiState.NotRun)
                    RefusedHierarchy(refused);
            })));
            if (!started)
            {
                backup.Discard();
                RefusedHierarchy(refused);
            }
        }

#endif

        void StartHierarchyWrite() => StartHierarchyWrite(false);

        // Whether the write was started. scenesSaved: this is the write again after the scenes that refused it were saved.
        bool StartHierarchyWrite(bool scenesSaved)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (target == null || draft == null || HierarchyBlockedBy() != null) return false;
            var steps = draft.Steps(out _);
            if (steps == null || steps.Count == 0) return false;
            string stepsKey = StepsKey(steps);
            var submittedDraft = draft;
            string modelPath = target.fbxPath, file = System.IO.Path.GetFileName(modelPath);
            var expected = target.nodes.Select(n => FbxNodeRename.HierarchyStamp(n.parent < 0 ? "." :
                CollisionHierarchyAnalyzer.RelativePath(target.nodes[0].model, n.model), n.model)).ToList();
            FbxNodeRename.Outcome outcome = null;
            var job = FbxNodeRename.Stages(new UiJob("reStruct"), modelPath,
                $"Applying {steps.Count} hierarchy step(s) in {file}",
                // What scenes and prefabs set on the removed nodes is taken out of them with the write (named in the
                // result), never a reason to write nothing.
                () => FbxNodeRename.ApplyHierarchy(modelPath, steps, expected, dropUses: true), took => outcome = took);
            Run(job.Then((_, error) => TookHierarchy(outcome, error, scenesSaved, stepsKey, modelPath, submittedDraft)));
            return true;
#else
            return false;
#endif
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // The hierarchy write's end: its result in words; refused for unsaved scenes alone, those saved and the write run again.
        void TookHierarchy(FbxNodeRename.Outcome outcome, Exception error, bool scenesSaved, string stepsKey, string modelPath,
            PivotHierarchyDraft submittedDraft)
        {
            if (error is OperationCanceledException || (error == null && outcome == null))
            {
                resultState = UiState.NotRun;
                resultLine = "Cancelled before the hierarchy write";
            }
            else if (error != null)
            {
                resultState = UiState.Error;
                resultLine = FbxNodeRename.WrittenBefore(error)
                    ? $"FBX written, but its import or rebind failed: {error.Message}; check the import status"
                    : $"Hierarchy save failed: {error.Message}; the FBX is unchanged";
                UvtLog.Error("[reStruct] " + error);
            }
            else if (!outcome.Done)
            {
                // Refused only for open scenes with unsaved changes that hold the model: they are saved and the write runs
                // again, once (a scene that changes again meanwhile is said, not saved in a loop).
                if (!scenesSaved && outcome.unsavedScenes.Count > 0 && ReferenceEquals(draft, submittedDraft))
                {
                    var scenes = outcome.unsavedScenes.ToList();
                    int queuedIn = lifetime;
                    resultState = UiState.NotRun;
                    resultLine = "Keeping the scenes' files, saving the scenes that hold the model, then writing the hierarchy";
                    Later(() =>
                    {
                        // The window closed meanwhile: its work was stopped, nothing is saved or written after it.
                        if (queuedIn != lifetime) return;
                        BackUpAndSaveScenes(scenes, stepsKey, modelPath, outcome);
                    });
                    Repaint();
                    return;
                }
                RefusedHierarchy(outcome);
            }
            else
            {
                resultState = outcome.warnings.Count > 0 || savedScenes != null ? UiState.Warning : UiState.Ok;
                resultLine = $"Names and hierarchy written ({outcome.renamed} step(s)); scene/prefab files rebound: {outcome.rebound.Count}"
                    + (savedScenes != null ? $"; saved with their unsaved changes first: {string.Join(", ", savedScenes)} (their files before that save are kept)" : "")
                    + (outcome.warnings.Count > 0 ? "; " + string.Join("; ", outcome.warnings) : "")
                    + (outcome.backup != null ? ". Every file changed is kept as it was before: Show Backup" : "");
            }
            // Not written after the scenes were saved for it: the saves stand, and are said with the backup of their files.
            if (savedScenes != null && outcome?.Done != true)
                resultLine += $"; the scenes {string.Join(", ", savedScenes)} were saved with their unsaved changes for it (their files before that save are kept: Show Backup)";
            // The write is over (or refused before writing): the backup of the scenes it saved is closed as it is.
            EndCarriedBackup();
            savedScenes = null;
            bool written = outcome?.Done == true;
            if (written || error != null) Context?.RefreshShown();
            // With the FBX unchanged (cancelled, refused, failed before the write) the draft stays for another try:
            // ReadDraft keeps it while the model reads as it did, and builds it anew if the model changed meanwhile.
            if (ReferenceEquals(draft, submittedDraft) && (written || FbxNodeRename.WrittenBefore(error))) draft = null;
            stale = true;
            Repaint();
            SceneView.RepaintAll();
        }

        void RefusedHierarchy(FbxNodeRename.Outcome outcome)
        {
            resultState = UiState.Error;
            resultLine = "Nothing written: " + outcome.refusal;
            UvtLog.Warn("[reStruct] " + resultLine);
        }
#endif
    }
}
