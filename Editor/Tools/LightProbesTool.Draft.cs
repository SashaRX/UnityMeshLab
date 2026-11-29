// LightProbesTool.Draft.cs — the draft half of the Light Probes tab: the probes of a result taken into a ProbeDraft, edited
// in the Scene view (click, drag, add on a surface, delete, pin; Undo works) and written to a LightProbeGroup. The draft is
// the scene's own, saved under Library/ after every change. Only Write changes the scene.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    public sealed partial class LightProbesTool
    {
        static readonly string[] OriginNames = { "from the calculation", "from the calculation, moved", "added by hand", "from a group" };

        const double SaveRetrySeconds = 2.0;

        ProbeDraft draft;
        // The scene the draft was loaded for: two unsaved scenes, one after the other, share an empty path.
        Scene draftScene;
        readonly List<int> draftSelection = new List<int>();
        // Probes with a remark (a duplicate), by index; worked out again when the draft changes.
        readonly Dictionary<int, string> draftIssues = new Dictionary<int, string>();
        int issuesVersion = -1;
        LightProbeGroup writeTarget;
        string newGroupName = "";
        List<LightProbeGroup> overlapping;
        int overlapVersion = -1;
        LightProbeGroup overlapTarget;
        string draftMessage = "";
        bool draftMessageIsError, editDraft, saveScheduled, saveFailed;
        ProbeDraft unsaved;
        double retryAt;

        // Undo's callback is a static delegate: the tab joins and leaves it here.
        static void UndoRedo(Undo.UndoRedoCallback callback, bool on)
        {
            if (on) Undo.undoRedoPerformed += callback;
            else Undo.undoRedoPerformed -= callback;
        }

        void ActivateDraft()
        {
            UndoRedo(OnUndoRedo, true);
            ReplaceDraft(SceneManager.GetActiveScene());
        }

        void DeactivateDraft()
        {
            UndoRedo(OnUndoRedo, false);
            Updates(RetrySave, false);
            unsaved = null;
            editDraft = false;
            if (draft == null)
                return;
            SaveDraft(draft);
            UnityEngine.Object.DestroyImmediate(draft);
            draft = null;
        }

        // The draft of the scene at this path; the one held is saved and let go when it is another scene's.
        void ReplaceDraft(Scene scene)
        {
            string path = scene.path;
            if (draft != null && draft.scenePath == path && draftScene == scene)
                return;
            // The unsaved scene was saved: its draft goes with it to the file of the new path.
            if (draft != null && draftScene == scene && string.IsNullOrEmpty(draft.scenePath))
            {
                draft.scenePath = path;
                SaveDraft(draft);
                return;
            }
            draftScene = scene;
            if (draft != null)
            {
                // A change waiting for its delayed save belongs to the old scene's draft: written now, before it is gone.
                SaveDraft(draft);
                UnityEngine.Object.DestroyImmediate(draft);
            }
            draft = ProbeDraft.Load(path);
            draftSelection.Clear();
            draftIssues.Clear();
            issuesVersion = -1;
            overlapVersion = -1;
            writeTarget = null;
            SetDraftMessage("", false);
        }

        void OnUndoRedo()
        {
            if (draft == null)
                return;
            draft.version++;
            DraftChanged();
        }

        void DraftChanged()
        {
            draftSelection.RemoveAll(index => index < 0 || index >= draft.probes.Count);
            // One write per editor tick, not one per drag frame.
            if (!saveScheduled)
            {
                saveScheduled = true;
                // The draft that changed, not whatever the field holds by then (another scene's after a switch).
                var changed = draft;
                Later(() =>
                {
                    saveScheduled = false;
                    SaveDraft(changed);
                });
            }
            RequestRepaint?.Invoke();
            SceneView.RepaintAll();
        }

        // A file held by another program (an antivirus, a sync client) must not lose the edit or throw out of the editor
        // loop: the draft stays in memory, the tab says so, and the write is tried again every few seconds.
        void SaveDraft(ProbeDraft changed)
        {
            if (changed == null)
                return;
            try
            {
                changed.Save();
                if (saveFailed)
                {
                    saveFailed = false;
                    SetDraftMessage("Draft saved.", false);
                }
            }
            catch (Exception error) when (error is System.IO.IOException || error is UnauthorizedAccessException)
            {
                if (!saveFailed)
                    UvtLog.Warn($"Light probes: the draft was not saved to {changed.FilePath}: {error.Message}. Trying again every {SaveRetrySeconds:0} s.");
                saveFailed = true;
                SetDraftMessage($"Draft not saved: {changed.FilePath} is in use ({error.Message}). The edits are in memory; the write is tried again every {SaveRetrySeconds:0} s.", true);
                unsaved = changed;
                retryAt = EditorApplication.timeSinceStartup + SaveRetrySeconds;
                Updates(RetrySave, true);
            }
            RequestRepaint?.Invoke();
        }

        void RetrySave()
        {
            if (EditorApplication.timeSinceStartup < retryAt)
                return;
            Updates(RetrySave, false);
            var waiting = unsaved;
            unsaved = null;
            SaveDraft(waiting);
        }

        void SetDraftMessage(string text, bool error)
        {
            draftMessage = text;
            draftMessageIsError = error;
        }

        // The draft is drawn in the Scene view instead of the result.
        bool ShowsDraft => draft != null && draft.probes.Count > 0 && (state.showDraft || result == null);

        bool CanTakeResult => run == null && result != null && draft != null && runScene == SceneManager.GetActiveScene()
            && draft.scenePath == runScene.path && result.Accepted.Any();

        void TakeResultIntoDraft()
        {
            if (!CanTakeResult)
                return;
            Undo.RecordObject(draft, "Take the result into the draft");
            int taken = draft.TakeResult(result.Accepted);
            draftSelection.Clear();
            state.showDraft = true;
            SetDraftMessage($"{MeshValidation.Plural(taken, "probe", "probes")} taken from the calculation; your edits are kept.", false);
            DraftChanged();
        }

        // ── The tab ──

        void DrawDraftPanel(bool running)
        {
            if (draft == null)
                return;
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("Draft", EditorStyles.boldLabel);
            if (draft.probes.Count == 0)
                EditorGUILayout.LabelField("The draft is empty. Take Result brings the calculated probes here; Load brings the probes of the LightProbeGroup selected in the "
                    + "Hierarchy, to edit them here and write them back.", EditorStyles.wordWrappedMiniLabel);
            else
                EditorGUILayout.LabelField($"{MeshValidation.Plural(draft.probes.Count, "probe", "probes")}: from the calculation {draft.Count(ProbeDraftOrigin.Generated)}, "
                    + $"moved {draft.Count(ProbeDraftOrigin.Moved)}, added {draft.Count(ProbeDraftOrigin.Added)}, from a group {draft.Count(ProbeDraftOrigin.Imported)}; "
                    + $"pinned {draft.probes.Count(probe => probe.pinned)}; places kept empty {draft.deleted.Count}. Kept in Library/, it survives a restart.",
                    EditorStyles.wordWrappedMiniLabel);

            DrawDraftSources(running);
            if (draft.probes.Count > 0)
            {
                DrawDraftEditing();
                DrawDraftIssues();
                DrawWrite(running);
            }
            if (!string.IsNullOrEmpty(draftMessage))
                EditorGUILayout.HelpBox(draftMessage, draftMessageIsError ? MessageType.Error : MessageType.Info);
        }

        // Where the draft's probes come from, and Clear.
        void DrawDraftSources(bool running)
        {
            var selectedGroup = Selection.activeGameObject != null ? Selection.activeGameObject.GetComponent<LightProbeGroup>() : null;
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(running || !CanTakeResult))
                {
                    if (GUILayout.Button(new GUIContent("Take Result", "The calculated probes go into the draft. Probes you added, moved or pinned stay, and a place you deleted "
                            + "a probe from stays empty.")))
                        TakeResultIntoDraft();
                }
                using (new EditorGUI.DisabledScope(selectedGroup == null || draft.WriteTargetError(selectedGroup) != null))
                {
                    if (GUILayout.Button(new GUIContent(selectedGroup != null ? $"Load {selectedGroup.name}" : "Load Group",
                            "Replace the draft with the probes of the LightProbeGroup selected in the Hierarchy, to edit them here and write them back to it.")))
                    {
                        Undo.RecordObject(draft, "Load a probe group into the draft");
                        draft.Import(selectedGroup);
                        writeTarget = selectedGroup;
                        draftSelection.Clear();
                        state.showDraft = true;
                        SetDraftMessage($"{MeshValidation.Plural(draft.probes.Count, "probe", "probes")} loaded from {selectedGroup.name}; Write puts them back into it.", false);
                        DraftChanged();
                    }
                }
                using (new EditorGUI.DisabledScope(draft.probes.Count == 0))
                {
                    if (GUILayout.Button(new GUIContent("Clear", "Remove every probe and every place kept empty from the draft (Undo brings them back)."), GUILayout.Width(60)))
                    {
                        Undo.RecordObject(draft, "Clear the probe draft");
                        draft.Clear();
                        draftSelection.Clear();
                        DraftChanged();
                    }
                }
            }
        }

        void DrawDraftEditing()
        {
            EditorGUI.BeginChangeCheck();
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(result == null))
                    state.showDraft = GUILayout.Toggle(state.showDraft || result == null, new GUIContent("Draft in Scene", "The Scene view shows the draft instead of the result."),
                        EditorStyles.miniButtonLeft);
                editDraft = GUILayout.Toggle(editDraft, new GUIContent(editDraft ? "Editing in Scene" : "Edit in Scene",
                    "The draft's probes are picked, moved, added and deleted in the Scene view."), EditorStyles.miniButtonRight);
            }
            if (EditorGUI.EndChangeCheck())
            {
                if (editDraft)
                    state.showDraft = true;
                SceneView.RepaintAll();
            }
            if (editDraft)
                EditorGUILayout.LabelField("In the Scene view: click a probe to select it, Shift+click adds to the selection; drag the arrows to move; Ctrl+click on a surface "
                    + "puts a new probe 15 cm off it; Delete removes; P pins (a pinned probe survives a recalculation); Esc clears the selection. Undo works.",
                    EditorStyles.wordWrappedMiniLabel);
            if (draftSelection.Count == 0)
                return;
            if (draftSelection.Count == 1)
            {
                int index = draftSelection[0];
                var probe = draft.probes[index];
                EditorGUILayout.HelpBox($"Selected probe: {OriginNames[(int)probe.origin]}{(probe.pinned ? ", pinned" : "")}.\n{probe.reason}"
                    + (draftIssues.TryGetValue(index, out string issue) ? "\nRemark: " + issue : ""), MessageType.None);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"Selected: {draftSelection.Count}", GUILayout.Width(90));
                if (GUILayout.Button("Delete", EditorStyles.miniButtonLeft))
                    DeleteSelection();
                if (GUILayout.Button("Pin / Unpin", EditorStyles.miniButtonMid))
                    PinSelection();
                if (GUILayout.Button("Show", EditorStyles.miniButtonMid))
                    FrameAll(draftSelection.Select(index => draft.probes[index].position));
                if (GUILayout.Button("Deselect", EditorStyles.miniButtonRight))
                {
                    draftSelection.Clear();
                    SceneView.RepaintAll();
                }
            }
        }

        void DrawDraftIssues()
        {
            UpdateIssues();
            if (draftIssues.Count == 0)
                return;
            var indices = draftIssues.Keys.OrderBy(index => index).ToList();
            StepRow("draft/duplicates", $"Duplicates: {indices.Count} (a red ring in the Scene view). A probe on top of another gives nothing; delete one of the two.",
                indices.Select(index => draft.probes[index].position).ToList());
        }

        void UpdateIssues()
        {
            if (issuesVersion == draft.version)
                return;
            issuesVersion = draft.version;
            draftIssues.Clear();
            foreach (var (_, b, distance) in ProbeAssembly.Duplicates(draft.probes.Select(probe => probe.position).ToList()))
            {
                if (!draftIssues.ContainsKey(b))
                    draftIssues.Add(b, $"a duplicate, {distance * 100f:0.#} cm from another probe");
            }
        }

        void DrawWrite(bool running)
        {
            EditorGUILayout.Space(4f);
            writeTarget = (LightProbeGroup)EditorGUILayout.ObjectField(new GUIContent("Write to", "The LightProbeGroup whose probes the draft replaces (one Undo step). "
                + "Empty: a new group at the root of the scene."), writeTarget, typeof(LightProbeGroup), true);
            if (writeTarget == null)
            {
                if (string.IsNullOrEmpty(newGroupName))
                    newGroupName = "LightProbes_" + (state.zones.Count == 1 ? state.zones[0] : "Interior");
                newGroupName = EditorGUILayout.TextField("New group's name", newGroupName);
            }

            string targetError = draft.WriteTargetError(writeTarget);
            if (targetError != null)
                EditorGUILayout.HelpBox(targetError, MessageType.Error);
            if (overlapping == null || overlapVersion != draft.version || overlapTarget != writeTarget)
            {
                overlapping = ProbeDraft.Overlapping(SceneManager.GetActiveScene(), draft.Area(), writeTarget);
                overlapVersion = draft.version;
                overlapTarget = writeTarget;
            }
            DrawOverlapping();

            using (new EditorGUI.DisabledScope(running || targetError != null))
            {
                if (GUILayout.Button(new GUIContent(writeTarget != null ? $"Write to {writeTarget.name}" : "Create a LightProbeGroup and Write",
                        "The draft's coordinates become the group's probes; what was written is read back and compared. Saving the scene is yours."), GUILayout.Height(24f)))
                    WriteDraft();
            }
        }

        // Other groups in the same place are named and left alone.
        void DrawOverlapping()
        {
            var others = overlapping.Where(group => group != null).ToList();
            if (others.Count == 0)
                return;
            EditorGUILayout.HelpBox($"There {(others.Count == 1 ? "is another probe group" : $"are {others.Count} other probe groups")} here. They stay and are blended with "
                + "the new one: switch them off or delete them yourself when they are not needed. The tab does not touch them.", MessageType.Warning);
            foreach (var group in others.Take(6))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField($"{group.name}: {MeshValidation.Plural(group.probePositions.Length, "probe", "probes")}", EditorStyles.miniLabel);
                    if (GUILayout.Button("Select", EditorStyles.miniButton, GUILayout.Width(64)))
                        Selection.activeGameObject = group.gameObject;
                }
            }
        }

        void WriteDraft()
        {
            try
            {
                SetDraftMessage(draft.Write(writeTarget, newGroupName, out var written), false);
                writeTarget = written;
                overlapVersion = -1;
                EditorGUIUtility.PingObject(written);
            }
            catch (InvalidOperationException error)
            {
                SetDraftMessage("Not written: " + error.Message, true);
                UvtLog.Error("Light probes: " + error.Message);
            }
        }

        void DeleteSelection()
        {
            if (draftSelection.Count == 0)
                return;
            Undo.RecordObject(draft, "Delete probes");
            draft.Delete(draftSelection);
            draftSelection.Clear();
            DraftChanged();
        }

        void PinSelection()
        {
            if (draftSelection.Count == 0)
                return;
            Undo.RecordObject(draft, "Pin probes");
            draft.TogglePin(draftSelection);
            DraftChanged();
        }

        static void FrameAll(IEnumerable<Vector3> points)
        {
            var list = points.ToList();
            if (list.Count == 0 || SceneView.lastActiveSceneView == null)
                return;
            var bounds = new Bounds(list[0], Vector3.one);
            foreach (var point in list)
                bounds.Encapsulate(point);
            bounds.Expand(1.5f);
            SceneView.lastActiveSceneView.Frame(bounds, false);
        }

        // ── Scene view ──

        // The draft's probes, and while editing: picking, moving, adding and deleting them.
        void DrawDraftScene(SceneView sv)
        {
            var e = Event.current;
            // While editing, a click on empty space must not select the scene object under it.
            if (editDraft && e.type == EventType.Layout)
                HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
            UpdateIssues();

            var forward = sv.camera.transform.forward;
            for (int i = 0; i < draft.probes.Count; i++)
            {
                var probe = draft.probes[i];
                float size = HandleUtility.GetHandleSize(probe.position) * .12f;
                Handles.color = RoleColors[(int)ProbeResultSummary.RoleOf(probe.purpose)];
                bool shift = e.shift;
                if (Handles.Button(probe.position, Quaternion.identity, size, size, Handles.SphereHandleCap))
                {
                    if (!shift)
                        draftSelection.Clear();
                    if (!draftSelection.Remove(i))
                        draftSelection.Add(i);
                    RequestRepaint?.Invoke();
                }
                if (e.type != EventType.Repaint)
                    continue;
                if (probe.pinned)
                {
                    Handles.color = Color.white;
                    Handles.DrawWireCube(probe.position, Vector3.one * size * 1.3f);
                }
                if (draftIssues.ContainsKey(i))
                {
                    Handles.color = Color.red;
                    Handles.DrawWireDisc(probe.position, forward, size * 1.2f, 3f);
                }
                if (draftSelection.Contains(i))
                {
                    Handles.color = Color.white;
                    Handles.DrawWireDisc(probe.position, forward, size * 1.5f, 2f);
                }
            }

            if (!editDraft)
                return;
            HandleDraftInput(e);
            if (draftSelection.Count == 0)
                return;
            var center = draftSelection.Aggregate(Vector3.zero, (sum, index) => sum + draft.probes[index].position) / draftSelection.Count;
            // Local pivot: along the walls, the way the calculation's grid was turned.
            var axes = Tools.pivotRotation == PivotRotation.Local && result?.Analysis != null ? result.Analysis.Grid.Rotation : Quaternion.identity;
            EditorGUI.BeginChangeCheck();
            var moved = Handles.PositionHandle(center, axes);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(draft, "Move probes");
                draft.Move(draftSelection, moved - center);
                DraftChanged();
            }
        }

        void HandleDraftInput(Event e)
        {
            if (e.type == EventType.MouseDown && e.button == 0 && (e.control || e.command) && !e.alt)
            {
                if (!TryHitSurface(HandleUtility.GUIPointToWorldRay(e.mousePosition), out var point, out var normal))
                    return;
                Undo.RecordObject(draft, "Add a probe");
                var at = point + normal * new ProbeCandidateSettings().Offset;
                int index = draft.Add(at, ZoneAt(at));
                draftSelection.Clear();
                draftSelection.Add(index);
                DraftChanged();
                e.Use();
            }
            else if (e.type == EventType.KeyDown && draftSelection.Count > 0)
            {
                if (e.keyCode == KeyCode.Delete || e.keyCode == KeyCode.Backspace)
                    DeleteSelection();
                else if (e.keyCode == KeyCode.P)
                    PinSelection();
                else if (e.keyCode == KeyCode.Escape)
                {
                    draftSelection.Clear();
                    RequestRepaint?.Invoke();
                }
                else
                    return;
                e.Use();
            }
            // Delete in the Scene view arrives as a command; left alone it would delete the selected GameObjects instead.
            else if ((e.type == EventType.ValidateCommand || e.type == EventType.ExecuteCommand) && draftSelection.Count > 0
                     && (e.commandName == "SoftDelete" || e.commandName == "Delete"))
            {
                if (e.type == EventType.ExecuteCommand)
                    DeleteSelection();
                e.Use();
            }
        }

        // The surface under the mouse: the calculation's triangles when there are some, else Unity's own scene pick.
        bool TryHitSurface(Ray ray, out Vector3 point, out Vector3 normal)
        {
            if (result?.Geometry != null && result.Rooms == null && result.Geometry.Ray(ray.origin, ray.direction, 1000f, out var hit))
            {
                point = hit.point;
                normal = Vector3.Dot(hit.normal, ray.direction) > 0f ? -hit.normal : hit.normal;
                return true;
            }
            if (HandleUtility.RaySnap(ray) is RaycastHit sceneHit)
            {
                point = sceneHit.point;
                normal = Vector3.Dot(sceneHit.normal, ray.direction) > 0f ? -sceneHit.normal : sceneHit.normal;
                return true;
            }
            point = normal = default;
            return false;
        }

        // The room of the calculation a point is in, when it has one.
        string ZoneAt(Vector3 position)
        {
            var analysis = result?.Analysis;
            // Rooms calculated one at a time leave only the last room's space.
            if (analysis == null || result.Rooms != null || !analysis.Grid.TryCell(position, out int cell))
                return null;
            int zone = analysis.ReachZone[cell];
            return zone >= 0 ? analysis.Zones[zone].name : null;
        }
    }
}
