// UvToolHub.Model.cs — which model the window works on: the object selected in the
// Hierarchy, until a tab holds work on it that is not saved.
//
// A click on another object used to drop a bake of minutes without a word. Now the model
// stays while any tab holds unsaved work on it (IUvToolUnsaved), and a line under the tabs
// says so, with the two ways on: work on what is selected (the work is dropped), or go
// back to the model.
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    public partial class UvToolHub
    {
        // A selection change that arrived while a tool's operation was in flight; taken when it ends.
        bool selectionChangePending;
        // The object selected while the model shown is kept for the work on it; null when the window shows what is selected.
        GameObject heldBack;
        string heldWords;
        // The object selected last, where it only holds meshes below it and has no LODGroup: the window shows none of them.
        GameObject onlyMeshesBelow;

        void OnSelectionChange()
        {
            if (ctx == null) return;
            // Selecting another model while a pipeline awaits its native pack used to refresh the
            // context: the run then published its meshes onto entries nothing releases any more.
            if (ToolBusy()) { selectionChangePending = true; return; }
            selectionChangePending = false;

            var selected = Selection.activeGameObject;
            heldWords = OtherModel(selected) ? HeldWords(tools, selected) : null;
            heldBack = heldWords == null ? null : selected;
            if (heldBack == null) ShowModel(selected);

            UpdateSelectedSidecar();
            Repaint();
        }

        // An object with a mesh that is no part of the model shown: a click on a light or a camera, or on a part of the
        // model, changes nothing. A character is one too, so that the tabs can say that its meshes move with bones.
        bool OtherModel(GameObject go)
        {
            if (go == null) return false;
            var group = go.GetComponentInParent<LODGroup>();
            if (group != null) return group != ctx.LodGroup;
            if (ctx.ShowsStandalone(go)) return false;
            return SingleMesh(go) != null
                || MeshBelow(go)
                || go.GetComponentInChildren<SkinnedMeshRenderer>() != null
                || LodGroupUtility.FindLodSiblings(go) != null;
        }

        static bool MeshBelow(GameObject go) =>
            go.GetComponentInChildren<MeshFilter>() != null || go.GetComponentInChildren<MeshRenderer>() != null;

        static MeshRenderer SingleMesh(GameObject go)
        {
            var renderer = go.GetComponent<MeshRenderer>();
            var filter = go.GetComponent<MeshFilter>();
            return renderer != null && filter != null && filter.sharedMesh != null ? renderer : null;
        }

        // Takes the selected object as the model, where it is another one with a mesh.
        void ShowModel(GameObject go)
        {
            if (!OtherModel(go)) return;
            // The context tells of the change as it begins (BeforeRefresh), and the old model is handed over there, once:
            // told twice in one click, a tab behind takes the second time for a change of the model its work is on.
            var group = go.GetComponentInParent<LODGroup>();
            var mesh = group == null ? SingleMesh(go) : null;
            if (group != null)
            {
                ctx.Refresh(group);
                _cachedLodCount = ctx.LodCount;
                _cachedRendererCount = CountValidRenderers(group);
                ctx.PreviewLod = Mathf.Clamp(ctx.PreviewLod, 0, Mathf.Max(0, ctx.LodCount - 1));
            }
            else if (mesh != null)
            {
                ctx.RefreshStandalone(mesh);
                _cachedLodCount = 1;
                _cachedRendererCount = 1;
            }
            else
            {
                ctx.Refresh(null);
                _cachedLodCount = 0;
                _cachedRendererCount = 0;
                shownGroupRoot = 0;
            }
            // No mesh of a character brings the save buttons: a click on one is not offered.
            onlyMeshesBelow = group == null && mesh == null && MeshBelow(go) ? go : null;
            ActiveTool?.OnRefresh(); InvalidateViewportCaches();
        }

        /// <summary>
        /// What the tabs hold of the model that is not saved, in one line: "the new lightmap UVs (UV2 Transfer), the baked
        /// occlusion (Baking)". Null when nothing would be lost with the model.
        /// </summary>
        internal static string HeldWords(IReadOnlyList<IUvTool> tools) => HeldWords(tools, null);

        // As above, without the work of a tab that goes on where the selection went: a part of the object it works on.
        static string HeldWords(IReadOnlyList<IUvTool> tools, GameObject selected) => HeldWhere(tools, tool => !WorksOn(tool, selected));

        static string HeldWhere(IReadOnlyList<IUvTool> tools, Predicate<IUvTool> goes)
        {
            string words = null;
            for (int i = 0; i < (tools?.Count ?? 0); i++)
                if (HeldBy(tools[i]) is string held && goes(tools[i])) words = Named(words, held, tools[i]);
            return words;
        }

        /// <summary>
        /// The work of <see cref="HeldWords(IReadOnlyList{IUvTool})"/> that may go when the shown model is read again: not
        /// that of a tab that works on another object, nor work that outlives what it was made from, nor that of a tab that
        /// goes on where <paramref name="next"/> takes the model's place.
        /// </summary>
        internal static string HeldOnModel(IReadOnlyList<IUvTool> tools, GameObject shown, GameObject next = null) =>
            HeldWhere(tools, tool => GoesWithModel(tool, shown, next));

        /// <summary>
        /// The work that may go when FBX files of the shown model are imported again: that of <see cref="HeldOnModel"/>, and
        /// that of a tab whose own object shows a mesh of them (<paramref name="showsThem"/>), another instance of the model.
        /// </summary>
        internal static string HeldOnImport(IReadOnlyList<IUvTool> tools, GameObject shown, Predicate<GameObject> showsThem) =>
            HeldWhere(tools, tool => GoesWithModel(tool, shown, null)
                || tool is IUvToolWorkRoot { OutlivesRoot: false } worker && worker.WorkRoot != null && showsThem(worker.WorkRoot));

        static bool GoesWithModel(IUvTool tool, GameObject shown, GameObject next) => !StaysWithoutModel(tool, shown) && !WorksOn(tool, next);

        static bool StaysWithoutModel(IUvTool tool, GameObject shown)
        {
            if (!(tool is IUvToolWorkRoot worker)) return false;
            if (worker.OutlivesRoot) return true;
            var root = worker.WorkRoot;
            return root != null && shown != null && !root.transform.IsChildOf(shown.transform) && !shown.transform.IsChildOf(root.transform);
        }

        // One tab's work that is not saved; null for none.
        static string HeldBy(IUvTool tool) => tool is IUvToolUnsaved holder && !string.IsNullOrEmpty(holder.Unsaved) ? holder.Unsaved : null;

        static string Named(string words, string held, IUvTool tool) => (words == null ? "" : words + ", ") + held + " (" + tool.ToolName + ")";

        // The tab's work is on a root of its own and the object is that root or a part of it.
        static bool WorksOn(IUvTool tool, GameObject go)
        {
            if (go == null || !(tool is IUvToolWorkRoot worker)) return false;
            var root = worker.WorkRoot;
            return root != null && go.transform.IsChildOf(root.transform);
        }

        // Read on the layout pass, so that the event after it lays out the same: the work was saved or dropped, or the
        // object that waits is gone, and the window follows the selection again.
        void FollowHeldModel()
        {
            TellUnityWhatIsNotSaved();
            if (heldWords != null && !ToolBusy())
            {
                string words = heldBack == null || heldBack != Selection.activeGameObject ? null : HeldWords(tools, heldBack);
                if (words != null) heldWords = words;
                else OnSelectionChange();
            }
        }

        // The line's own words set how tall it stands: measured with the interface's styles, so inside OnGUI only.
        void MeasureHeldStrip()
        {
            heldStripHeight = heldWords == null ? 0f : Mathf.Max(UiTheme.ActionHeight, UiStatus.LineHeight(HeldMessage,
                BodyWidth - HeldButtonWidth - UiTheme.RowWideButtonWidth - UiTheme.SettingsChrome)) + 2f * UiTheme.RowGap;
        }

        // ── Closing the window ──

        const double UnsavedLookSeconds = 1.0;
        double unsavedLookDue;

        // A window that stands behind another one of its dock is not laid out, and a run of a tab may end there: Unity is
        // told from the editor's update then.
        void LookBehindOtherWindows()
        {
            if (EditorApplication.timeSinceStartup >= unsavedLookDue) TellUnityWhatIsNotSaved();
        }

        // Unity asks before it closes a window with unsaved changes, and marks its tab with a star. The words are the
        // tabs' own, read on the layout pass.
        void TellUnityWhatIsNotSaved()
        {
            unsavedLookDue = EditorApplication.timeSinceStartup + UnsavedLookSeconds;
            string words = HeldWords(tools);
            if (words != null) saveChangesMessage = UnsavedMessage(words, ShownModelName);
            if (hasUnsavedChanges != (words != null)) hasUnsavedChanges = words != null;
        }

        internal static string UnsavedMessage(string words, string model) =>
            $"Mesh Lab holds work on '{model}' that is in no file yet: {words}.\n\n" +
            "Save keeps the window open and shows the tab with that work: save it there.\nDiscard closes the window, and the work is lost.";

        /// <summary>
        /// Save in Unity's question. A save asks which file, and runs as a job after this call: the window stays (the
        /// flag stands, which is how Unity is told to keep it) and turns to the first tab with work to save.
        /// </summary>
        public override void SaveChanges()
        {
            var holder = tools?.Find(tool => !string.IsNullOrEmpty((tool as IUvToolUnsaved)?.Unsaved));
            if (holder == null) { base.SaveChanges(); return; }
            SelectToolById(holder.ToolId);
            ShowNotification(new GUIContent("Not saved yet: " + ((IUvToolUnsaved)holder).Unsaved));
            Focus();
        }

        // For the button of a tab that makes the model anew (Add LODGroup): it would take the meshes away under the work.
        string WhyModelIsKept()
        {
            if (ToolBusy()) return "Work on this model is in flight: wait for it or cancel it.";
            string words = HeldOnModel(tools, ShownModel);
            return words == null ? null : $"Not saved yet: {words}. Save it, or drop it in its tab: this reads the model again, and it would be lost.";
        }

        // Whether the step just undone was a tab's own settings. Every tab is asked: each takes back what is its own.
        internal static bool TabTookUndo(IReadOnlyList<IUvTool> tools)
        {
            bool took = false;
            for (int i = 0; i < (tools?.Count ?? 0); i++)
                took |= tools[i] is IUvToolUndo undo && undo.TakeUndo();
            return took;
        }

        // The object of the LODGroup last shown, by its ID: an Undo destroys the component, and a Redo may make the object
        // anew. 0 once another model is shown.
        int shownGroupRoot;
        // The model shown without a LODGroup before one was made on it or above it: its root, or its one mesh.
        GameObject modelWithoutGroup;
        bool modelWithoutGroupIsRoot;

        // Before another model is read. A LODGroup read again leaves the note of what stood there before it.
        void NoteModelWithoutGroup()
        {
            if (ctx.MeshEntries.Count == 0) modelWithoutGroup = null;
            if (!ctx.StandaloneMesh) return;
            modelWithoutGroup = ctx.ShownRoot;
            modelWithoutGroupIsRoot = ctx.StandaloneRoot;
        }

        // Once it was read.
        void FollowGroupRoot()
        {
            if (ctx.LodGroup)
            {
                shownGroupRoot = ctx.LodGroup.gameObject.SessionId();
                if (!PartOf(modelWithoutGroup, ctx.LodGroup.gameObject)) modelWithoutGroup = null;
            }
            else if (!PartOf(ctx.ShownRoot, GroupRoot)) shownGroupRoot = 0;
        }

        GameObject GroupRoot => SessionIds.ToObject(shownGroupRoot) as GameObject;

        static bool PartOf(GameObject go, GameObject root) => go && root && go.transform.IsChildOf(root.transform);

        // The shown model's LODGroup as an Undo or a Redo left it. A step that made the component anew (LodGroupUtility.Rebuild:
        // Generate, Create LODGroup) takes the one shown away when it is undone and puts the one before it back: the same model.
        // Only on the same object: the LODGroups that Create LODGroup replaced below its root come back as models of their own.
        LODGroup GroupPutBack()
        {
            var root = GroupRoot;
            return root ? root.GetComponent<LODGroup>() : null;
        }

        // An Undo took the LODGroup shown and none stands in its place: the model is shown as it was before it was made. False
        // where nothing was, or where its meshes belong to the LODGroups the undone one had replaced.
        bool ShowWithoutGroup()
        {
            if (!modelWithoutGroup || modelWithoutGroup.GetComponentInParent<LODGroup>() != null) return false;
            if (modelWithoutGroupIsRoot) ctx.RefreshStandaloneHierarchy(modelWithoutGroup);
            else ctx.RefreshStandalone(modelWithoutGroup.GetComponent<MeshRenderer>());
            return ctx.StandaloneMesh;
        }

        // The levels hold the renderers they held when the model was read, and every mesh listed still has its object.
        bool ModelStandsAsRead()
        {
            if (LodRendererKey(ctx.LodGroup) != cachedLodRendererKey) return false;
            foreach (var entry in ctx.MeshEntries)
                if (entry == null || !entry.renderer || !entry.meshFilter) return false;
            return true;
        }

        // An Undo or Redo reads the model again, and what a tab had made of it and not saved goes: said, never in silence.
        // before: WorkByTab before the model was read again.
        void SayUndoDropped(IReadOnlyList<string> before)
        {
            string gone = GoneSince(tools, before);
            if (gone == null) return;
            string words = "Undo read the model again: work that was not saved is gone: " + gone + ".";
            UvtLog.Warn(words);
            ShowNotification(new GUIContent(words));
        }

        // What each tab holds that is not saved, in the order of the tabs.
        internal static List<string> WorkByTab(IReadOnlyList<IUvTool> tools)
        {
            var work = new List<string>();
            for (int i = 0; i < (tools?.Count ?? 0); i++) work.Add(HeldBy(tools[i]));
            return work;
        }

        // The work of the tabs that hold it no more, named as in HeldWords; null when every tab kept its own.
        internal static string GoneSince(IReadOnlyList<IUvTool> tools, IReadOnlyList<string> before)
        {
            string gone = null;
            for (int i = 0; i < before.Count; i++)
                if (before[i] != null && HeldBy(tools[i]) == null) gone = Named(gone, before[i], tools[i]);
            return gone;
        }

        // The line's words wrap in a narrow window: the strip is as tall as they need, read once for a layout and its event.
        float heldStripHeight;

        string HeldMessage => $"Not saved: {heldWords}. '{ShownModelName}' stays until you decide.";

        void DrawHeldStrip(float top)
        {
            if (heldWords == null || heldBack == null) return;
            var rect = new Rect(0, top, BodyWidth, heldStripHeight);
            UiLandmarks.Column(rect);
            GUILayout.BeginArea(rect, EditorStyles.toolbar);
            GUILayout.Space(UiTheme.RowGap);
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Line(UiState.Warning, HeldMessage,
                    "The window follows the object selected in the Hierarchy. This model holds work that is only in memory: it would be lost with the model.");
                if (UiActions.Row($"Work on '{Short(heldBack.name)}'", $"Drop what is not saved of '{ShownModelName}' and work on the selected object.",
                        HeldButtonWidth, UiRole.Danger, ToolBusy() ? "Work on this model is in flight: wait for it or cancel it." : null)) DropHeldModel();
                if (UiActions.Row("Go Back", $"Select '{ShownModelName}' again. Nothing is lost.", UiTheme.RowWideButtonWidth,
                        blockedBy: HeldModel ? null : "The model is no longer in the scene. Its work can still be saved in its tab.")) SelectShownModel();
            }
            GUILayout.EndArea();
        }

        const float HeldButtonWidth = 150f;
        const int HeldNameLength = 16;

        static string Short(string name) => name.Length <= HeldNameLength ? name : name.Substring(0, HeldNameLength - 1) + "…";

        GameObject ShownModel
        {
            get
            {
                if (ctx.LodGroup != null) return ctx.LodGroup.gameObject;
                if (ctx.StandaloneRoot) return ctx.StandaloneRoot;
                var entry = ctx.MeshEntries?.Find(e => e != null && e.renderer);
                return entry?.renderer.gameObject;
            }
        }

        // What the work kept is on: the model shown, or the root a tab works on where only such work is held.
        GameObject HeldModel
        {
            get
            {
                GameObject held = null;
                foreach (var tool in tools)
                {
                    if (string.IsNullOrEmpty((tool as IUvToolUnsaved)?.Unsaved)) continue;
                    var root = (tool as IUvToolWorkRoot)?.WorkRoot;
                    if (root == null) return ShownModel;
                    if (held == null) held = root;
                }
                return held != null ? held : ShownModel;
            }
        }

        string ShownModelName => HeldModel is GameObject model && model ? model.name : "The model";

        void DropHeldModel()
        {
            // The work in flight was started on the meshes about to go.
            if (ToolBusy()) return;
            DropUnsaved(heldBack);
            var next = heldBack;
            heldBack = null;
            heldWords = null;
            ShowModel(next);
            UpdateSelectedSidecar();
            GUIUtility.ExitGUI();
        }

        void SelectShownModel()
        {
            var model = HeldModel;
            // Deleted meanwhile, it is nothing to go back to. What was made of it may still be saved (a remeshed model): only
            // the other button drops it.
            if (!model) return;
            Selection.activeGameObject = model;
            EditorGUIUtility.PingObject(model);
        }
    }
}
