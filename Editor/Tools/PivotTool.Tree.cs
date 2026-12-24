// PivotTool.Tree.cs — reStruct's tree: the model's nodes like the Hierarchy, edited as a draft (names, parents, empty
// nodes, deletions) and written into the FBX by one button.
//
// The tree stands over every part of the tab: the row picked in it is what they work on. An edit of it (a drag, a new
// name, a deletion) shows the part Names & Tree, where its message and its Apply stand. Several rows picked together go
// together in a drag and a deletion, and into each other in Merge Meshes (PivotTool.Meshes.cs). Each edit is kept for the
// session (PivotDraftStore) and can be taken back (Undo Edit).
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

        List<(string name, int parent, bool hasMesh)> DraftNodes() => target.nodes.Select(n => (n.name, n.parent, n.hasMesh)).ToList();

        // The draft for the model's tree as read: kept while the model reads the same, else the edits kept for this model
        // (another was shown meanwhile, the scripts recompiled, the window was closed), else a draft with nothing edited.
        void ReadDraft()
        {
            if (draft != null && ReferenceEquals(draftOf, target)) return;
            string tree = PivotDraftStore.Signature(target.nodes.Select(n => (n.name, n.parent)));
            string signature = target.fbxPath + "|" + tree;
            draftOf = target;
            if (draft != null && draftFor == signature) return;
            var nodes = DraftNodes();
            draft = PivotDraftStore.Take(target.fbxPath, tree, nodes, out int dropped) ?? new PivotHierarchyDraft(nodes);
            draftFor = signature;
            folded.Clear();
            ForgetPicks();
            // The edits came back with the way back through them: Undo Edit goes on where it was.
            history.Clear();
            history.AddRange(PivotDraftStore.Before(target.fbxPath));
            if (dropped > 0)
                Say(Place.Tree, UiState.Warning, $"'{System.IO.Path.GetFileName(target.fbxPath)}' changed since its tree was edited here: {Edits(dropped)} no longer {(dropped == 1 ? "fits and is" : "fit and are")} gone");
        }

        // Another tree: nothing picked in the old one has a place in it.
        void ForgetPicks()
        {
            picked.Clear();
            picked.Add(0);
            selectedItem = pickedFrom = 0;
            singleOnUp = -1;
            renaming = revealItem = -1;
        }

        // The draft's node standing for the picked model node.
        void SelectSource(int source)
        {
            if (draft == null) return;
            var item = draft.Items.FirstOrDefault(i => i.source == source && (i.parent >= 0 || i.id == 0));
            if (item == null) return;
            // The row picked last in the tree keeps the others picked with it; a node picked elsewhere (its object in the
            // Hierarchy, its pivot in a view) is picked alone.
            if (selectedItem == item.id && picked.Contains(item.id)) return;
            picked.Clear();
            picked.Add(item.id);
            selectedItem = pickedFrom = item.id;
        }

        // ── An edit of the draft ──

        // The model whose tree is being written: an edit of it made now would be taken for a part of the write.
        string writingPath;
        bool WritingTree => writingPath != null && target != null && target.fbxPath == writingPath;
        const string TreeWaits = "The tree is being written into the FBX: edit it again once that is over";

        /// <summary>
        /// One edit of the tree: done whole or not at all, kept for the session, to be taken back by Undo Edit; the part that
        /// writes it is shown, with <paramref name="said"/> or the refusal.
        /// </summary>
        bool ChangeTree(Func<string> change, Func<string> said)
        {
            if (draft == null || target == null) return false;
            ShowPart(Part.Tree);
            if (WritingTree)
            {
                Say(Place.Tree, UiState.Warning, TreeWaits);
                return false;
            }
            var before = draft.Save();
            string refusal = change();
            if (refusal != null)
            {
                // Several nodes may have been moved before the one refused.
                draft = PivotHierarchyDraft.Load(DraftNodes(), before);
                Say(Place.Tree, UiState.Error, refusal);
                return false;
            }
            Remember(before);
            KeepDraft();
            // An edit done as asked is no warning, though it waits for its write.
            Say(Place.Tree, UiState.NotRun, said());
            return true;
        }

        void Remember(PivotHierarchyDraft.Saved before)
        {
            history.Add(before);
            if (history.Count > UndoSteps) history.RemoveAt(0);
        }

        const int UndoSteps = 100;

        // The draft as it stands now, for the session; a row that left the tree is picked no more.
        void KeepDraft()
        {
            picked.RemoveWhere(id => !InTree(id));
            if (InTree(selectedItem)) picked.Add(selectedItem);
            else PickRow(draft.Items.FirstOrDefault(i => i.source == edited && InTree(i.id))?.id ?? 0);
            PivotDraftStore.Keep(target.fbxPath, PivotDraftStore.Signature(target.nodes.Select(n => (n.name, n.parent))),
                target.instance != null ? target.instance.gameObject.GetInstanceID() : 0, draft, history);
        }

        bool InTree(int id) => id == 0 || (id > 0 && id < draft.Items.Count && draft.Items[id].parent >= 0);

        void UndoEdit()
        {
            if (history.Count == 0 || WritingTree) return;
            var before = PivotHierarchyDraft.Load(DraftNodes(), history[history.Count - 1]);
            history.RemoveAt(history.Count - 1);
            if (before == null) return;
            draft = before;
            renaming = -1;
            KeepDraft();
            resultLine = null;
            Repaint();
        }

        void Revert()
        {
            if (draft == null || !draft.Changed || WritingTree) return;
            Remember(draft.Save());
            draft = new PivotHierarchyDraft(DraftNodes());
            renaming = -1;
            KeepDraft();
            Say(Place.Tree, UiState.NotRun, "The tree is as the FBX has it. Undo Edit brings the edits back");
        }

        // ── The edits waiting for another model ──

        // Each model whose tree was edited and not written, with the way back to it: they are kept, but not seen here.
        void DrawWaiting(string shown)
        {
            foreach (var kept in PivotDraftStore.Waiting(shown).ToList())
                using (new EditorGUILayout.HorizontalScope())
                {
                    string file = System.IO.Path.GetFileName(kept.path);
                    UiStatus.Line(UiState.Stale, $"{Edits(kept.changes)} of the tree of '{file}' {(kept.changes == 1 ? "is" : "are")} not written yet", kept.path);
                    if (UiActions.Row("Select It", "Selects the object whose tree you were editing, with the edits as you left them. They stay kept until Unity is closed.", UiTheme.RowWideButtonWidth))
                    {
                        var back = kept;
                        Later(() => SelectKept(back));
                    }
                    if (UiActions.Row("Drop", $"Forgets the edits of '{file}'. The file was not changed by them.", UiTheme.RowButtonWidth, UiRole.Danger))
                    {
                        PivotDraftStore.Forget(kept.path);
                        Repaint();
                    }
                }
        }

        void SelectKept(PivotDraftStore.Kept kept)
        {
            var at = EditorUtility.InstanceIDToObject(kept.instance) as GameObject;
            ShowPart(Part.Tree);
            if (at != null)
            {
                Selection.activeGameObject = at;
                return;
            }
            EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(kept.path));
            Say(Place.Tree, UiState.Warning, $"The object the edits of '{System.IO.Path.GetFileName(kept.path)}' were made on is not in the open scenes any more: " +
                "select any other copy of the model, or drag it into a scene, and they are there again");
        }

        // ── The tree ──

        const string TreeTooltip =
            "Click a row to work on that node; Ctrl / Cmd or Shift + click picks several. Drag a row onto another to put it under it, " +
            "F2 renames, Delete removes, right click for more: these edits wait for Apply Names & Hierarchy. The eye hides a node with all " +
            "below it in the Scene view and the 3D view (Alt + click: the node alone). A double click frames it.\n\n" +
            "Keys as in Unity's Hierarchy: Up / Down, Left / Right close or open (Alt: the whole branch), Home / End, F frames.";

        void DrawTree()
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
            // The tree is what Names & Tree works in; the other parts pick a row in it, and leave their own fields in view.
            float most = part == Part.Tree ? UiTheme.StackedListHeight : UiTheme.StackedListHeight * .5f;
            float height = Mathf.Min(treeRows.Count * UiTheme.RowHeight + UiTheme.RowGap, most);
            // Only at a layout: the rows drawn after it are the ones it laid out.
            if (revealItem >= 0 && Event.current.type == EventType.Layout)
                UiKeys.Reveal(ref treeScroll, height, treeRows.FindIndex(r => r.id == revealItem));
            treeScroll = EditorGUILayout.BeginScrollView(treeScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUI.skin.scrollView, GUILayout.Height(height));
            UiList.InView(treeScroll.y, height, treeRows.Count, out int first, out int last);
            GUILayout.Space(first * UiTheme.RowHeight);
            int hoverBefore = hoverItem;
            if (Event.current.type == EventType.MouseMove) hoverItem = -1;
            bool focused = EditorWindow.focusedWindow is UvToolHub;
            for (int r = first; r < last; r++) DrawNodeRow(treeRows[r].id, treeRows[r].depth, focused);
            GUILayout.Space((treeRows.Count - last) * UiTheme.RowHeight);
            EditorGUILayout.EndScrollView();
            if (revealItem >= 0 && Event.current.type == EventType.Repaint)
            {
                // The sidebar follows too: the buttons that start a rename stand under the tree.
                int shown = treeRows.FindIndex(r => r.id == revealItem);
                var view = GUILayoutUtility.GetLastRect();
                if (shown >= 0) GUI.ScrollTo(new Rect(view.x, view.y + shown * UiTheme.RowHeight - treeScroll.y, view.width, UiTheme.RowHeight));
                revealItem = -1;
                Repaint();
            }
            TreeKeys(height);
            if (hoverItem != hoverBefore) Repaint();
            if (Event.current.type == EventType.DragExited) dropTarget = -1;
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
                    StartRenaming(id);
                    UiKeys.Use(TreeKeysName);
                    return;
                case UiKey.Delete when id > 0 || picked.Count > 1:
                    Later(() => DeletePicked(false));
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
                PickRow(treeRows[move.pick].id);
                UiKeys.Reveal(ref treeScroll, viewHeight, move.pick);
            }
            UiKeys.Use(TreeKeysName);
            Repaint();
        }

        // The row picked alone: what every part works on.
        void PickRow(int id)
        {
            picked.Clear();
            pickedFrom = id;
            PickBeside(id);
        }

        // The row picked with those picked before: it is the one the parts work on, the others go with it.
        void PickBeside(int id)
        {
            picked.Add(id);
            selectedItem = id;
            int source = draft.Items[id].source;
            if (source >= 0 && source != edited) Later(() => { if (selectedItem == id) PickNode(source); });
        }

        // Ctrl / Cmd + click: the row joins those picked, or leaves them. The root stands for the file and goes with none.
        void ToggleRow(int id)
        {
            if (id == 0) return;
            picked.Remove(0);
            pickedFrom = id;
            if (!picked.Contains(id)) { PickBeside(id); return; }
            if (picked.Count == 1) return;
            picked.Remove(id);
            if (id == selectedItem) PickBeside(treeRows.Select(r => r.id).Where(picked.Contains).DefaultIfEmpty(picked.Min()).Last());
        }

        // Shift + click: every row from the one picked first to this one.
        void PickRange(int id)
        {
            int from = treeRows.FindIndex(r => r.id == pickedFrom), to = treeRows.FindIndex(r => r.id == id);
            if (from < 0 || to < 0 || id == 0) { PickRow(id); return; }
            picked.Clear();
            for (int r = Mathf.Min(from, to); r <= Mathf.Max(from, to); r++)
                if (treeRows[r].id != 0) picked.Add(treeRows[r].id);
            PickBeside(id);
        }

        // The rows an edit takes: those picked, without the root and without one that goes with a picked row above it; in the tree's order.
        List<int> TopPicked()
            => draft.Walk().Select(w => w.item).Where(i => i.id > 0 && picked.Contains(i.id) && !PickedAbove(i)).Select(i => i.id).ToList();

        bool PickedAbove(PivotHierarchyDraft.Item item)
        {
            for (int at = item.parent; at > 0; at = draft.Items[at].parent)
                if (picked.Contains(at)) return true;
            return false;
        }

        void DrawNodeRow(int id, int depth, bool focused)
        {
            var item = draft.Items[id];
            var row = GUILayoutUtility.GetRect(0f, UiTheme.RowHeight, GUILayout.ExpandWidth(true));
            var parts = UiTree.Layout(row, depth);
            var e = Event.current;
            if (e.type == EventType.MouseMove && row.Contains(e.mousePosition)) hoverItem = id;
            bool hovered = hoverItem == id;
            bool lit = picked.Contains(id);

            UiTree.Band(parts, lit, hovered, focused);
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
            // Merge Meshes takes the rows picked together: which one stays is seen before it is pressed.
            if (part == Part.Meshes && lit && picked.Count > 1) change += id == selectedItem ? "  stays" : $"  goes into '{Short(draft.Items[selectedItem].name)}'";
            var content = new GUIContent(item.name, id == 0
                ? "The model's root: it stands for the file, and its pivot is the model's. Drop a node here to put it at the top."
                : item.source < 0 ? "A new empty node: it is made in the FBX by Apply Names & Hierarchy. Drag nodes onto it to group them."
                : $"'{target.nodes[item.source].path}' ({kind}): click to work on it, F2 to rename, drag onto another node to move it under that one, double click to frame it, right click for its menu.");
            var label = parts;
            if (changed && e.type == EventType.Repaint)
            {
                UiStatus.Icon(new Rect(row.xMax - UiTheme.RowHeight, row.y, UiTheme.RowHeight, row.height), UiState.Stale);
                label.label.width = Mathf.Max(0f, label.label.width - UiTheme.RowHeight);
            }
            UiTree.Label(label, UiTree.Icon(id == 0 ? "PrefabModel Icon" : item.hasMesh ? "MeshFilter Icon" : "GameObject Icon"),
                content, change, lit, focused, id == selectedItem);

            switch (e.type)
            {
                case EventType.MouseDown when e.button == 0 && row.Contains(e.mousePosition):
                    UiKeys.Claim(TreeKeysName);
                    singleOnUp = -1;
                    if (EditorGUI.actionKey) ToggleRow(id);
                    else if (e.shift) PickRange(id);
                    else
                    {
                        // One of several picked rows: a drag takes them all; a click alone picks it once the button is up.
                        if (picked.Count > 1 && picked.Contains(id)) singleOnUp = id;
                        else PickRow(id);
                        dragCandidate = id;
                        dragFrom = e.mousePosition;
                        // A double click frames the node's object, as on every list's row.
                        if (e.clickCount == 2) Later(() => FrameItem(id));
                    }
                    e.Use();
                    Repaint();
                    break;
                case EventType.ContextClick when row.Contains(e.mousePosition):
                    UiKeys.Claim(TreeKeysName);
                    if (!picked.Contains(id)) PickRow(id);
                    else PickBeside(id);
                    RowMenu(id).ShowAsContext();
                    e.Use();
                    break;
                case EventType.MouseDrag when dragCandidate == id && id > 0 && (e.mousePosition - dragFrom).magnitude > UiTheme.RowGap * 2:
                    var taken = TopPicked();
                    singleOnUp = -1;
                    dragCandidate = -1;
                    if (taken.Count == 0) break;
                    DragAndDrop.PrepareStartDrag();
                    DragAndDrop.SetGenericData(DragKey, taken);
                    DragAndDrop.objectReferences = Array.Empty<UnityEngine.Object>();
                    DragAndDrop.StartDrag(taken.Count == 1 ? draft.Items[taken[0]].name : $"{taken.Count} nodes");
                    e.Use();
                    break;
                case EventType.MouseUp:
                    dragCandidate = -1;
                    if (!row.Contains(e.mousePosition)) break;
                    if (singleOnUp == id)
                    {
                        PickRow(id);
                        // Used: the boxes after the tree go by the picked row, and were laid out for the one picked before.
                        e.Use();
                        Repaint();
                    }
                    singleOnUp = -1;
                    break;
                case EventType.DragUpdated when row.Contains(e.mousePosition) && DragAndDrop.GetGenericData(DragKey) is List<int> dragged:
                    bool fits = dragged.All(d => InTree(d) && draft.MoveProblem(d, id) == null) && dragged.Any(d => draft.Items[d].parent != id);
                    DragAndDrop.visualMode = fits ? DragAndDropVisualMode.Move : DragAndDropVisualMode.Rejected;
                    if (dropTarget != (fits ? id : -1)) { dropTarget = fits ? id : -1; Repaint(); }
                    e.Use();
                    break;
                case EventType.DragPerform when row.Contains(e.mousePosition) && DragAndDrop.GetGenericData(DragKey) is List<int> moved:
                    DragAndDrop.AcceptDrag();
                    dropTarget = -1;
                    if (ChangeTree(() => moved.Select(m => InTree(m) ? draft.Move(m, id) : "the tree changed while the node was dragged").FirstOrDefault(why => why != null),
                        () => $"{Named(moved)} {(moved.Count == 1 ? "goes" : "go")} under '{draft.Items[id].name}' with Apply Names & Hierarchy"))
                        folded.Remove(id);
                    e.Use();
                    Repaint();
                    break;
            }
        }

        string Named(IReadOnlyList<int> ids) => ids.Count == 1 ? $"'{draft.Items[ids[0]].name}'" : $"{ids.Count} nodes";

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
            int several = TopPicked().Count;
            if (several > 0)
            {
                menu.AddItem(new GUIContent(several > 1 ? $"Delete {several} Nodes  (Del)" : "Delete  (Del)"), false, () => DeletePicked(false));
                if (several == 1 && item.children.Count > 0) menu.AddItem(new GUIContent("Delete, Keep Children"), false, () => DeletePicked(true));
            }
            menu.AddSeparator("");
            WritingItem(menu, SplitLabel, SplitProblem(item), item.source, StartSplit);
            WritingItem(menu, "Bake Scale", BakeScaleProblem(item), item.source, StartBakeScale);
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Frame  (double click)"), false, () => FrameItem(id));
            return menu;
        }

        // A menu's item that writes the FBX at once: off, it says why, in the words the button's note has.
        void WritingItem(GenericMenu menu, string label, string problem, int source, Action<int> start)
        {
            string why = problem ?? WriteNowBlockedBy(source);
            if (why == null) menu.AddItem(new GUIContent(label + "  (writes the FBX at once)"), false, () => Later(() => { ShowPart(Part.Meshes); start(source); }));
            // A slash would open a submenu, and a menu line holds a sentence at most.
            else menu.AddDisabledItem(new GUIContent($"{label}  ({Short(why.Replace('/', '\u2215'), 70)})"));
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
            int added = -1;
            if (!ChangeTree(() => { added = draft.AddEmpty(parent); return null; },
                () => $"A new empty node under '{draft.Items[parent].name}': name it, then drag nodes onto it. It is made with Apply Names & Hierarchy")) return;
            PickRow(added);
            StartRenaming(added);
        }

        void DeletePicked(bool keepChildren)
        {
            if (draft == null) return;
            var ids = TopPicked();
            if (ids.Count == 0)
            {
                ShowPart(Part.Tree);
                Say(Place.Tree, UiState.Error, "The model's root stands for the file: it cannot be deleted");
                return;
            }
            // The model's nodes among the picked ones leave the FBX; a new empty node was never in it, and gives back the model's nodes in it.
            var leaving = ids.Where(id => !PivotHierarchyDraft.IsNew(draft.Items[id])).ToList();
            var gone = ids.Except(leaving).ToList();
            string named = leaving.Count > 0 ? Named(leaving) : null;
            string namedGone = gone.Count == 0 ? null : gone.Count == 1 ? $"The new empty node {Named(gone)} is gone" : $"{gone.Count} new empty nodes are gone";
            bool heldNodes = gone.Any(draft.HoldsModelNodes);
            int before = draft.DeletedCount, above = draft.Items[ids[0]].parent;
            ChangeTree(() =>
            {
                string why = ids.Select(id => draft.Delete(id, keepChildren)).FirstOrDefault(refusal => refusal != null);
                // What stood over them is picked next, as in the Hierarchy.
                if (why == null) PickRow(InTree(above) ? above : 0);
                return why;
            }, () =>
            {
                int below = draft.DeletedCount - before - leaving.Count;
                string left = named == null ? null
                    : $"{named}{(below > 0 ? $" and {MeshValidation.Plural(below, "node", "nodes")} below" : keepChildren ? " (its children kept)" : "")} " +
                      $"{(leaving.Count == 1 && below == 0 ? "leaves" : "leave")} the FBX with Apply Names & Hierarchy";
                string taken = namedGone == null ? null
                    : namedGone + (heldNodes ? $"; the model's nodes in {(gone.Count == 1 ? "it" : "them")} went back up" : "");
                return string.Join(". ", new[] { left, taken }.Where(said => said != null));
            });
        }

        // The name is typed on the node's own row, and only a row in view is drawn: the tree's box is opened, the nodes over
        // the row unfolded, and the tree scrolled to it, or there would be a rename with no field to type in or to end.
        void StartRenaming(int id)
        {
            if (draft == null || id <= 0 || !InTree(id)) return;
            ShowPart(Part.Tree);
            if (WritingTree)
            {
                Say(Place.Tree, UiState.Warning, TreeWaits);
                return;
            }
            UiFolds.Set(ModelFold, true);
            for (int over = draft.Items[id].parent; over >= 0; over = draft.Items[over].parent) folded.Remove(over);
            revealItem = id;
            renameFocus = true;
            Repaint();
            // Its name is being typed already: what is typed stays.
            if (renaming == id && !renameTaken) return;
            if (renaming >= 0) EndRenaming(true);
            renaming = id;
            renameTaken = false;
            renameText = draft.Items[id].name;
        }

        // The name typed in place: Enter or a click away keeps it, Escape leaves the name as it was.
        void DrawRenameField(Rect rect)
        {
            const string control = "PivotNodeRename";
            var e = Event.current;
            renameDrawn = true;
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
            else if (renameTaken)
            {
                // No button is held any more: the field may go.
                if (e.rawType == EventType.MouseUp || e.rawType == EventType.MouseMove) EndRenaming(true);
            }
            else if (e.rawType == EventType.MouseDown && !rect.Contains(e.mousePosition)) TakeName(true);
        }

        void EndRenaming(bool keep)
        {
            if (!renameTaken) TakeName(keep);
            renaming = -1;
            renameTaken = false;
            Repaint();
        }

        // The name leaves the field, which a click away keeps on screen until the mouse button is up: Unity numbers the
        // controls as they are drawn, and with the field gone between the two halves of a click the button pressed
        // (Revert, Apply) would have another number and never hear that it was let go.
        void TakeName(bool keep)
        {
            bool typed = keep && NameTyped;
            int id = renaming;
            renameTaken = true;
            // None outside an event of the window (the row's menu starts another rename): the new field takes the keyboard then.
            if (Event.current != null) GUI.FocusControl(null);
            if (typed)
            {
                // After this event: the click that ended the name is still drawn to its end, and the message would come into it.
                string of = draftFor, was = draft.Items[id].name, name = renameText;
                nameEnded = true;
                Later(() =>
                {
                    nameEnded = false;
                    if (draft != null && draftFor == of && InTree(id) && draft.Items[id].name == was)
                        nameRefused = !ChangeTree(() => draft.Rename(id, name), () => $"'{name}' is written with Apply Names & Hierarchy");
                });
            }
            Repaint();
        }

        // Another name than the node's stands in the open field.
        bool NameTyped => renaming > 0 && !renameTaken && InTree(renaming) && draft.Items[renaming].name != renameText;

        // A press anywhere in the window: the name it ends may be refused (EndRenaming), and one whose field is not drawn now,
        // its row scrolled away or the tree's box closed, is ended here as the field itself would end it.
        void PressedAnywhere()
        {
            var type = Event.current.rawType;
            // The field that waited for the mouse button was scrolled out of view meanwhile (the tree's scrollbar was dragged).
            if (renameTaken && !renameDrawn && (type == EventType.MouseUp || type == EventType.MouseMove)) EndRenaming(true);
            if (type != EventType.MouseDown) return;
            nameRefused = false;
            if (renaming >= 0 && !renameDrawn) EndRenaming(true);
        }

        // The click on Apply also ended the name being typed, and that edit went before this one. A name refused then stops
        // the write: the refusal is what the user has to see, and the tree would be written without the name.
        void ApplyTree()
        {
            if (nameRefused) return;
            StartHierarchyWrite();
        }

        // What changes the draft, and the one write that takes it into the FBX.
        void DrawTreePart()
        {
            var item = PickedRow ?? draft.Root;
            UiSection.Draw("Edit the tree", () =>
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (UiActions.Button("Create Empty", $"A new empty node under '{item.name}', at its place: drag nodes onto it to group them."))
                        CreateEmpty(item.id);
                    if (UiActions.Button("Rename", "Renames the picked node (F2). Its mesh takes the name too where it is the node's own and named after it.",
                        UiRole.Neutral, item.id == 0 ? "The model's root takes the file's name: rename the file instead" : null))
                    {
                        // After a name the same click ended (TakeName), as Undo Edit and Revert below: each works on the tree with it.
                        int id = item.id;
                        Later(() => StartRenaming(id));
                    }
                    int several = TopPicked().Count;
                    if (UiActions.Button(several > 1 ? $"Delete ({several})" : "Delete", DeleteTooltip, UiRole.Danger, several == 0 ? "The model's root stands for the file" : null))
                        DeletePicked(false);
                    GUILayout.FlexibleSpace();
                }
                DrawDeleted();
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (UiActions.Button("Undo Edit", "Takes back the last edit of the tree. (Ctrl+Z is Unity's own Undo: it takes back changes of the scene, not these.)",
                        UiRole.Neutral, UndoEditBlockedBy))
                        Later(UndoEdit);
                    if (UiActions.Button("Revert", "Drops every edit of the tree not yet written: it is as the FBX has it again.", UiRole.Danger,
                        draft.Changed ? WritingTreeBlock : "Nothing edited"))
                        Later(Revert);
                    GUILayout.FlexibleSpace();
                }
                UiStatus.Note(draft.Changed ? "The edits are kept while you select other objects, until Unity is closed." : "No edit waits.");
            }, "Changes of the tree above. They are only noted until Apply Names & Hierarchy writes them all together.");
            UiSection.Gap();
            int count = draft.ChangeCount;
            if (UiActions.Primary(count > 0 ? $"Apply Names & Hierarchy ({count})" : "Apply Names & Hierarchy", HierarchyTooltip, HierarchyBlockedBy()))
                Later(ApplyTree);
            DrawResult(Place.Tree);
        }

        string WritingTreeBlock => WritingTree ? "The tree is being written into the FBX" : null;

        string UndoEditBlockedBy
        {
            get
            {
                if (history.Count > 0) return WritingTreeBlock;
                return NoStepLeft(draft.Changed, draft.Items.Count);
            }
        }

        // Why Undo Edit has no step to go back to, in a tree of so many nodes.
        internal static string NoStepLeft(bool changed, int nodes)
        {
            if (!changed) return "No edit to take back";
            return nodes > PivotDraftStore.KeptNodes
                ? $"A model of more than {UiNumber.Count(PivotDraftStore.KeptNodes)} nodes keeps no steps "
                    + "after another model was shown, the window was closed or scripts compiled: Revert drops all the edits"
                : "The edits left are too far back to be taken back one by one: Revert drops them all";
        }

        const string DeleteTooltip =
            "Takes the picked nodes and everything below them out of the tree (Delete key). They leave the FBX with Apply Names & Hierarchy, together with " +
            "what scenes and prefabs added to them or set on them; the result names those files. A new empty node is simply gone, and the model's nodes in it " +
            "go back up. The row's menu (right click) can keep the children.";

        // The nodes deleted, each to be put back; what goes with them is said before the write.
        void DrawDeleted()
        {
            var deleted = draft.Deleted();
            if (deleted.Count == 0) return;
            UiStatus.Line(UiState.Warning, $"{(draft.DeletedCount == 1 ? "1 node leaves" : draft.DeletedCount + " nodes leave")} the FBX with Apply Names & Hierarchy. What scenes and prefabs added to them or set on them goes too.");
            foreach (var (gone, count) in deleted.Take(DeletedListed))
                using (UiList.Row())
                {
                    GUILayout.Label(UiContent.Temp(gone.name + (count > 1 ? $" and {count - 1} below" : ""), target.nodes[gone.source].path), EditorStyles.label);
                    if (UiActions.Row("Restore", "Puts it back where it stood, with what was deleted below it.", UiTheme.RowWideButtonWidth))
                    {
                        int id = gone.id;
                        Later(() => ChangeTree(() => draft.Restore(id), () => $"'{draft.Items[id].name}' is back"));
                    }
                }
            if (deleted.Count > DeletedListed) UiStatus.Note($"and {deleted.Count - DeletedListed} more (Undo Edit takes them back one by one)");
        }

        const int DeletedListed = 6;

        const string HierarchyTooltip =
            "Writes every edit of the tree into the FBX together: new empty nodes, moves, deletions and names. A moved node keeps its place in the scene, " +
            "and the scenes and prefabs that use the model are changed to fit, those not open too. What they set on a deleted node or added to it goes with it, " +
            "and so do its UV2 and collision made in Mesh Lab; the result names the files.\n\n" +
            "Open scenes that hold the model and have unsaved changes are saved first. When something is in the way, nothing is written at all. " +
            "Undo does not take the write back: every file it changes is kept as it was (Show Backup).";

        string HierarchyBlockedBy()
        {
            // A name being typed is an edit too: the click on Apply ends it and writes it with the others.
            if (!draft.Changed && !NameTyped && !nameEnded) return "Edit the tree first: drag a node, rename one or add an empty node";
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (JobBlockedBy != null) return JobBlockedBy;
            if (ReadingBlockedBy != null) return ReadingBlockedBy;
            if (EditBlockedBy is string editBlock) return editBlock;
            draft.Steps(out string refusal);
            return refusal;
#else
            return NoExporter;
#endif
        }

        static string StepsKey(IReadOnlyList<PivotHierarchyDraft.Step> steps)
            => steps == null ? null : string.Join("\n", steps.Select(s => s.ToString()));

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // What saving the scenes for a write came to: the ones saved, and the one that could not be.
        internal sealed class SceneSaves
        {
            internal readonly List<string> saved = new List<string>();
            internal string failed;
        }

        // Whether the draft still holds the steps that were refused for unsaved scenes, on the same model.
        bool StillWanted(string stepsKey, string modelPath)
            => draft != null && target != null && string.Equals(target.fbxPath, modelPath, StringComparison.Ordinal)
                && StepsKey(draft.Steps(out _)) == stepsKey;

        // The model as it stands now. Saving a scene makes Unity tell of a changed hierarchy, by which the tab takes what it
        // read as out of date until it is drawn again: the write after the save was refused for that, with nothing changed.
        void ReadUpToDate()
        {
            if (maybeStale && !stale) Recheck();
            if (stale || pending) ReadTarget();
        }

        // Why the write did not start after the scenes were saved for it.
        string WriteNotStarted()
        {
            if (renaming >= 0) return "a name is being typed in the tree";
            return HierarchyBlockedBy() ?? "another operation is running";
        }

        void EndCarriedBackup()
        {
            if (carriedBackup == null) return;
            FileBackup.EndCarry(carriedBackup);
            carriedBackup = null;
        }

        // The open scenes holding the model with unsaved changes, copied as their files are on a worker (a level's scene is
        // large), then saved as Ctrl+S saves them, one scene a step, and the write run again.
        void BackUpAndSaveScenes(List<string> scenes, string stepsKey, string modelPath, FbxNodeRename.Outcome refused)
        {
            int queuedIn = lifetime;
            var backup = FileBackup.Detached($"scenes saved before a reStruct write of '{modelPath}'", modelPath);
            var saves = new SceneSaves();
            var job = new UiJob("reStruct")
                .OnWorker("Keeping the scenes' files before saving them", worker =>
                {
                    foreach (string path in scenes)
                    {
                        worker.Token.ThrowIfCancellationRequested();
                        backup.Add(path);
                    }
                })
                .InSlices("Saving the open scenes that hold the model", () => SavingScenes(scenes, stepsKey, modelPath, backup, saves));
            bool started = Run(job.Then((how, error) => Later(() =>
            {
                bool saved = how == UiJobOutcome.Done && queuedIn == lifetime && saves.failed == null;
                if (saved) ReadUpToDate();
                bool goesOn = saved && StillWanted(stepsKey, modelPath);
                if (goesOn) WriteAfterScenes(saves.saved, modelPath, backup);
                else NotWrittenAfterScenes(how, error, queuedIn == lifetime, saves, modelPath, backup, refused);
            })));
            if (!started)
            {
                backup.Discard();
                RefusedHierarchy(refused);
            }
        }

        // Each of the scenes still open with unsaved changes, saved: one call of Unity's that cannot be split, a scene a step.
        // Its file as it was before this save is in the backup already, and the save is said in the log, the result and the
        // backup's README: the scene's unsaved changes go to its file, and can be taken back from there.
        IEnumerator<float> SavingScenes(List<string> paths, string stepsKey, string modelPath, FileBackup backup, SceneSaves saves)
        {
            for (int i = 0; i < paths.Count; i++)
            {
                // Another model picked or the tree edited meanwhile: the write they are saved for does not come.
                if (!StillWanted(stepsKey, modelPath)) yield break;
                string path = paths[i];
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(path);
                if (!scene.IsValid() || !scene.isLoaded || !scene.isDirty) continue;
                // Copied on the worker; a scene not copied there (a failure noted in the backup) is copied now.
                backup.Add(path);
                UiJob.UnityCall($"saving the scene '{scene.name}'");
                bool done = UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene);
                UiJob.Doing("the save noted");
                if (!done)
                {
                    saves.failed = scene.name;
                    yield break;
                }
                saves.saved.Add(path);
                backup.AddNote($"'{path}' was saved with its unsaved changes so that the write could rebind it; the copy here is its file before that save");
                UvtLog.Warn($"[reStruct] Saved the scene '{path}' with its unsaved changes before writing the hierarchy of '{modelPath}', since the write " +
                    $"rebinds its file. Its file as it was before this save: '{backup.Folder}'");
                yield return (i + 1f) / paths.Count;
            }
        }

        // The scenes are saved: the same write again. One that does not start says why itself: what refused it before, the
        // scenes' unsaved changes, is settled, and said again it would send the user to save them once more.
        void WriteAfterScenes(List<string> saved, string modelPath, FileBackup backup)
        {
            bool any = saved.Count > 0;
            if (any)
            {
                savedScenes = saved;
                // One backup for the saves and the write after them: the write goes on in this folder, and its README says both.
                carriedBackup = backup;
                FileBackup.Carry(backup);
            }
            else backup.Discard();
            if (StartHierarchyWrite(true)) return;
            string why = WriteNotStarted();
            Say(Place.Tree, UiState.Error, $"Nothing written: {why}. The edits still wait: press Apply Names & Hierarchy again"
                + (any ? SavedWords(saved) : ""), true);
            UvtLog.Warn(LogTag + resultLine + (any ? $" in '{backup.Folder}'" : ""));
            if (!any) return;
            EndCarriedBackup();
            TookBackup(backup.Folder, SavedFor(modelPath));
            savedScenes = null;
        }

        static string SavedWords(List<string> saved)
            => $"; saved before it with their unsaved changes: {string.Join(", ", saved)} (their files before that save are kept: Show Backup)";

        static string SavedFor(string modelPath) => $"scenes saved for the tree of '{System.IO.Path.GetFileName(modelPath)}'";

        // The write does not come after all: said (to a window still open) with the scenes saved before it stopped, whose
        // files as they were stay kept.
        void NotWrittenAfterScenes(UiJobOutcome how, Exception error, bool open, SceneSaves saves, string modelPath, FileBackup backup,
            FbxNodeRename.Outcome refused)
        {
            bool any = saves.saved.Count > 0;
            if (any) backup.Dispose();
            else backup.Discard();
            if (!open) return;
            string saved = any ? SavedWords(saves.saved) : "";
            bool elsewhere = how == UiJobOutcome.Done && saves.failed == null
                && (target == null || !string.Equals(target.fbxPath, modelPath, StringComparison.Ordinal));
            if (how == UiJobOutcome.Cancelled)
                Say(Place.Tree, UiState.NotRun, (any ? "Cancelled: the FBX is not written" : "Cancelled before the scenes were saved: nothing written") + saved, true);
            else if (how != UiJobOutcome.Done)
                Say(Place.Tree, UiState.Error, $"Nothing written: the scenes could not be saved, or their files not kept before it ({error?.Message}){saved}", true);
            else if (saves.failed != null)
                Say(Place.Tree, UiState.Error, $"Nothing written: the scene '{saves.failed}' holds the model, has unsaved changes and could not be saved{saved}", true);
            else if (elsewhere)
                Say(Place.Tree, UiState.Error, $"Nothing written: another object was selected before '{System.IO.Path.GetFileName(modelPath)}' could be written. " +
                    $"Its edits still wait: select it and press Apply Names & Hierarchy again{saved}", true);
            else if (any)
                Say(Place.Tree, UiState.Error, $"Nothing written: the tree changed while the scenes were saved for it{saved}", true);
            else if (resultState == UiState.Running) RefusedHierarchy(refused);
            if (!any && saves.failed == null && !elsewhere) return;
            if (any) TookBackup(backup.Folder, SavedFor(modelPath));
            UvtLog.Warn(LogTag + resultLine + (any ? $" in '{backup.Folder}'" : ""));
        }

#endif

        void StartHierarchyWrite() => StartHierarchyWrite(false);

        // Whether the write was started. scenesSaved: this is the write again after the scenes that refused it were saved.
        bool StartHierarchyWrite(bool scenesSaved)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            // A rename opened meanwhile would lose what is typed in it: the tree is read anew after the write.
            if (target == null || draft == null || renaming >= 0 || HierarchyBlockedBy() != null) return false;
            var steps = draft.Steps(out _);
            if (steps == null || steps.Count == 0) return false;
            string stepsKey = StepsKey(steps);
            var submittedDraft = draft;
            string modelPath = target.fbxPath, file = System.IO.Path.GetFileName(modelPath);
            var expected = target.nodes.Select(n => FbxNodeRename.HierarchyStamp(n.parent < 0 ? "." :
                CollisionHierarchyAnalyzer.RelativePath(target.nodes[0].model, n.model), n.model)).ToList();
            FbxNodeRename.Outcome outcome = null;
            var job = FbxNodeRename.Stages(new UiJob("reStruct"), modelPath,
                $"Applying {MeshValidation.Plural(steps.Count, "hierarchy step", "hierarchy steps")} in {file}",
                // What scenes and prefabs set on the removed nodes is taken out of them with the write (named in the
                // result), never a reason to write nothing.
                () => FbxNodeRename.ApplyHierarchy(modelPath, steps, expected, dropUses: true), took => outcome = took);
            string backupBefore = FileBackup.Last;
            bool started = Run(job.Then((_, error) =>
            {
                TookHierarchy(outcome, error, scenesSaved, stepsKey, modelPath, submittedDraft);
                if (FileBackup.Last != backupBefore) TookBackup(FileBackup.Last, $"names and hierarchy of '{file}'");
            }));
            if (started) writingPath = modelPath;
            return started;
#else
            return false;
#endif
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // What a write came to beside its own change: the scenes and prefabs changed to fit, and what it warns of.
        static string Updated(FbxNodeRename.Outcome outcome) => outcome.rebound.Count > 0 ? $"; {MeshValidation.Plural(outcome.rebound.Count, "scene or prefab", "scenes and prefabs")} updated to fit" : "";
        static string Warned(FbxNodeRename.Outcome outcome) => outcome.warnings.Count > 0 ? "; " + string.Join("; ", outcome.warnings) : "";

        // The hierarchy write's end: its result in words; refused for unsaved scenes alone, those saved and the write run again.
        void TookHierarchy(FbxNodeRename.Outcome outcome, Exception error, bool scenesSaved, string stepsKey, string modelPath,
            PivotHierarchyDraft submittedDraft)
        {
            writingPath = null;
            if (error is OperationCanceledException || (error == null && outcome == null))
                Say(Place.Tree, UiState.NotRun, "Cancelled: nothing was written, the edits still wait", true);
            else if (error != null)
            {
                Say(Place.Tree, UiState.Error, FbxNodeRename.WrittenBefore(error)
                    ? $"The FBX is written, but bringing it back into Unity failed: {error.Message}. See the Console"
                    : $"Nothing written: {error.Message}. The FBX is as it was, the edits still wait", true);
                UvtLog.Error(LogTag + error);
            }
            else if (!outcome.Done)
            {
                // Refused only for open scenes with unsaved changes that hold the model: they are saved and the write runs
                // again, once (another scene that changes meanwhile is said, not saved in a loop).
                if (!scenesSaved && outcome.unsavedScenes.Count > 0 && ReferenceEquals(draft, submittedDraft))
                {
                    var scenes = outcome.unsavedScenes.ToList();
                    int queuedIn = lifetime;
                    Say(Place.Tree, UiState.Running, "Saving the open scenes that hold the model (their files are kept first), then writing the tree");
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
                Say(Place.Tree, outcome.warnings.Count > 0 || savedScenes != null ? UiState.Warning : UiState.Ok,
                    $"The tree of '{System.IO.Path.GetFileName(modelPath)}' is written ({MeshValidation.Plural(outcome.renamed, "change", "changes")})" + Updated(outcome)
                    + (savedScenes != null ? $"; saved with their unsaved changes first: {string.Join(", ", savedScenes)} (their files before that save are kept)" : "")
                    + Warned(outcome), true);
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
            if (written || FbxNodeRename.WrittenBefore(error))
            {
                placedAtWrite = Placed && string.Equals(target.fbxPath, modelPath, StringComparison.Ordinal) ? modelPath : null;
                PivotDraftStore.Forget(modelPath);
                if (ReferenceEquals(draft, submittedDraft)) draft = null;
            }
            stale = true;
            Repaint();
            SceneView.RepaintAll();
        }

        void RefusedHierarchy(FbxNodeRename.Outcome outcome)
        {
            // "Save it first" of a scene saved a moment ago for this very write would send the user round in a circle.
            var again = savedScenes == null ? null : outcome.unsavedScenes.Where(savedScenes.Contains).ToList();
            Say(Place.Tree, UiState.Error, again == null || again.Count == 0 ? "Nothing written: " + outcome.refusal
                : $"Nothing written: {string.Join(", ", again)} was saved for this write and has unsaved changes again (an edit of yours, or a script of the project " +
                    "that changes the scene when it is saved). The edits of the tree still wait: press Apply Names & Hierarchy again. If a script changes the scene " +
                    "after every save, turn that script off first", true);
            UvtLog.Warn(LogTag + resultLine);
        }
#endif
    }
}
