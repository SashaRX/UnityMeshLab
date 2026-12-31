// LightProbesDraftPanel.cs — the Light Probes tab's Draft step: in the settings column where the draft's probes come from and
// the group they are written to (the step's one action), in the pane beside it the draft itself: how many probes of what
// origin, what the Scene view shows and edits, the selection, what the checks found and the coverage measured.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    internal sealed partial class LightProbesTool
    {
        // The fold of the places the measured coverage leaves outside, kept per project; Measure opens it.
        const string DraftCoverageFold = "LightProbes.DraftCoverage";
        const string EmptyDraftReason = "The draft is empty.";

        // The pane beside the Draft step's settings scrolls by itself.
        Vector2 draftScroll;

        // How many of the write target's probes the draft does not hold, for the draft's version and the target it was counted
        // for (-1: not counted); counted again with the other groups' overlap, every OverlapSeconds.
        int writeLoss = -1, writeLossOf;
        int writeLossVersion = -1;
        LightProbeGroup writeLossTarget;

        // ── The settings column ──

        void DrawDraftSettings(bool running)
        {
            UiStatus.Note("The probes between a calculation and a Light Probe Group. Take a result or load a group, edit the probes in the Scene view, "
                + "then write them to a group in one Undo step.");
            if (draft == null)
                return;
            UiSection.Draw("Probes from", () => DrawDraftSources(running), "Where the draft's probes come from");
            if (draft.probes.Count == 0)
                return;
            UiSection.Draw("Write to", DrawWriteTarget, "The Light Probe Group the draft's probes go to");
            UiSection.Gap();
            var target = draft.writeTarget;
            if (UiActions.Primary(target != null ? $"Write to {target.name}" : "Create a Light Probe Group and Write",
                    "The draft's probes replace the group's (one Undo step); they are read back and compared. Save the scene after it (Ctrl+S), then bake: "
                    + "the probes hold no light until a bake.",
                    running ? RunningReason : TargetError(target), landmark: "Create a Light Probe Group and Write"))
                Later(WriteDraft);
        }

        // Where the draft's probes come from, and Clear.
        void DrawDraftSources(bool running)
        {
            var selectedGroup = Selection.activeGameObject != null ? Selection.activeGameObject.GetComponent<LightProbeGroup>() : null;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Take Result", "The calculated probes go into the draft. Probes you added, moved or pinned stay, and a place you deleted "
                        + "a probe from stays empty.", UiRole.Neutral, running ? RunningReason : TakeBlockedBy()))
                    Later(TakeResultIntoDraft);
                if (UiActions.Button(selectedGroup != null ? $"Load {selectedGroup.name}" : "Load Group",
                        "Replace the draft with the probes of the Light Probe Group selected in the Hierarchy, to edit them here and write them back to it.",
                        UiRole.Neutral, selectedGroup == null ? "Select a Light Probe Group in the Hierarchy first." : TargetError(selectedGroup)))
                    Later(() => LoadGroupAsked(selectedGroup, UiDialogs.Ask));
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Pin All", "Pin every probe of the draft: a later Take Result keeps them all, also those loaded from a group, and adds its own only "
                        + "where none of them stands. P in the Scene view unpins the selected ones.", UiRole.Neutral,
                        draft.probes.Count == 0 ? EmptyDraftReason : AllPinned() ? "Every probe of the draft is pinned." : null))
                    PinAll();
                if (UiActions.Button("Clear", "Remove every probe and every place kept empty from the draft (Undo, Ctrl+Z, brings them back until "
                        + "the scene or this window is closed, Play starts or scripts compile).", UiRole.Neutral,
                        draft.probes.Count == 0 && draft.deleted.Count == 0 ? EmptyDraftReason : null, GUILayout.ExpandWidth(false)))
                {
                    Undo.RecordObject(draft, "Clear the probe draft");
                    draft.Clear();
                    draftSelection.Clear();
                    DraftChanged();
                }
            }
        }

        // Whether nothing is left to pin, counted once a change of the draft.
        bool allPinned;
        (ProbeDraft draft, int version) allPinnedFor;

        bool AllPinned()
        {
            var asked = (draft, draft.version);
            if (!allPinnedFor.Equals(asked))
            {
                allPinnedFor = asked;
                allPinned = draft.probes.All(probe => probe.pinned);
            }
            return allPinned;
        }

        // The group the draft is written to, or the name of a new one; the other groups standing in the same place.
        void DrawWriteTarget()
        {
            var writeTarget = UiFields.Object("Group", "The Light Probe Group whose probes the draft replaces (one Undo step). Empty: a new group at the root "
                + "of the scene.", draft.writeTarget);
            if (writeTarget != draft.writeTarget)
            {
                Undo.RecordObject(draft, "Choose a probe group to write to");
                draft.writeTarget = writeTarget;
                DraftChanged();
            }
            if (writeTarget == null)
            {
                if (string.IsNullOrEmpty(newGroupName))
                    newGroupName = DefaultGroupName();
                newGroupName = UiFields.Text("New group's name", "The name of the group created at the root of the scene", newGroupName);
            }
            if (Event.current.type == EventType.Layout)
                CompareWithGroups(writeTarget);
            DrawWriteLoss(writeLossTarget);
            DrawOverlapping();
        }

        // What stands under the group's field: the other groups in the draft's place and what a write takes out of its target.
        // Another group may be moved or switched on meanwhile: compared again every second, not only when the draft changes. A
        // probe dragged by its handle changes the draft with every move of the mouse: compared once it is let go.
        void CompareWithGroups(LightProbeGroup writeTarget)
        {
            if (GUIUtility.hotControl != 0)
                return;
            AskForSceneGroups();
            bool stale = EditorApplication.timeSinceStartup > overlapAt + OverlapSeconds;
            if (overlapVersion != draft.version || overlapTarget != writeTarget || stale)
            {
                overlapAt = EditorApplication.timeSinceStartup;
                overlapping = ProbeDraft.Overlapping(sceneGroups, draft.Area(), writeTarget);
                overlapVersion = draft.version;
                overlapTarget = writeTarget;
            }
            if (writeLoss < 0 || writeLossVersion != draft.version || writeLossTarget != writeTarget || stale)
            {
                writeLoss = draft.NotHeldOf(writeTarget);
                writeLossOf = writeTarget != null ? writeTarget.probePositions.Length : 0;
                writeLossVersion = draft.version;
                writeLossTarget = writeTarget;
            }
        }

        // The scene's probe groups, on or off, as the last look through it found them; the look is a walk over every object of the
        // level, so it goes a few milliseconds a tick of the editor (LookForGroups), never in the drawing.
        List<LightProbeGroup> sceneGroups = new List<LightProbeGroup>();
        Scene sceneGroupsOf;
        // Since the last look the hierarchy changed; the Undo step it was made at: a group added to an object is such a step.
        bool sceneGroupsStale;
        int sceneGroupsVersion = -1;
        double sceneGroupsAt;
        IEnumerator<float> groupsLook;

        const double GroupsLookSeconds = .004;

        // Looks again after such a change, at most once per ZonesRereadSeconds, like the Groups step's list.
        void AskForSceneGroups()
        {
            var scene = SceneManager.GetActiveScene();
            bool ofScene = sceneGroupsOf == scene;
            if (!ofScene)
            {
                DropGroupsLook();
                sceneGroups = new List<LightProbeGroup>();
            }
            double now = EditorApplication.timeSinceStartup;
            int version = Undo.GetCurrentGroup();
            if (groupsLook != null || !ZonesNeedReading(ofScene, sceneGroupsStale || sceneGroupsVersion != version, now, sceneGroupsAt))
                return;
            sceneGroupsOf = scene;
            sceneGroupsStale = false;
            sceneGroupsVersion = version;
            sceneGroupsAt = now;
            groupsLook = ProbeGroupsOverview.GroupsSteps(scene, found =>
            {
                sceneGroups = found.Select(info => info.group).ToList();
                // Compared at the next layout.
                overlapVersion = -1;
            });
            Updates(LookForGroups, true);
        }

        void LookForGroups()
        {
            double until = EditorApplication.timeSinceStartup + GroupsLookSeconds;
            while (groupsLook != null && groupsLook.MoveNext())
                if (EditorApplication.timeSinceStartup > until)
                    return;
            EndGroupsLook();
            RequestRepaint?.Invoke();
        }

        void EndGroupsLook()
        {
            Updates(LookForGroups, false);
            groupsLook?.Dispose();
            groupsLook = null;
        }

        // The tab left, or another scene: the next look is made from the start, since nobody follows the hierarchy meanwhile.
        void DropGroupsLook()
        {
            if (groupsLook != null)
                EndGroupsLook();
            sceneGroupsOf = default;
        }

        // A write replaces the group's probes: the ones the draft does not hold are said before, with the two ways to keep them.
        void DrawWriteLoss(LightProbeGroup writeTarget)
        {
            if (writeTarget == null || writeLoss <= 0)
                return;
            UiStatus.Message(UiState.Warning,
                $"Writing replaces the {MeshValidation.Plural(writeLossOf, Probe, Probes)} of {writeTarget.name}: {writeLoss} of them "
                + $"{(writeLoss == 1 ? "is" : "are")} not in the draft and will be gone. To keep them, select {writeTarget.name} in the Hierarchy "
                + "and Load it into the draft before taking a result or adding missing probes, or empty Group to write the draft as a new group "
                + "at the root of the scene, blended with this one.");
        }

        // A new group is named after the one ticked room, when there is one.
        string DefaultGroupName()
        {
            if (state.zones.Count != 1)
                return "LightProbes";
            Zones();
            return "LightProbes_" + (AreaScopeReady ? roomKeys?.NameOf(state.zones[0]) ?? "Interior" : "Interior");
        }

        // Other groups in the same place are named and left alone: the Groups step switches them off.
        void DrawOverlapping()
        {
            var others = overlapping.Where(group => group != null).ToList();
            if (others.Count == 0)
                return;
            UiStatus.Message(UiState.Warning, (others.Count == 1 ? "There is another probe group here. It stays and is" : $"There are {others.Count} other probe groups here. They stay and are")
                + " blended with the new one. Untick a group you do not need in the Groups step: a bake then leaves it out. A write never changes other groups.");
            foreach (var group in others.Take(6))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField($"{group.name}: {MeshValidation.Plural(group.probePositions.Length, Probe, Probes)}", EditorStyles.miniLabel);
                    if (UiActions.Row("Select", "Select the group in the Hierarchy", UiTheme.RowButtonWidth))
                        Selection.activeGameObject = group.gameObject;
                }
            }
        }

        // ── The pane ──

        void DrawDraftPane()
        {
            if (draft == null)
            {
                UiEmptyState.Draw("No draft yet", "The draft of the active scene is read when the tab is shown.");
                return;
            }
            if (draft.probes.Count == 0 && !editDraft)
            {
                UiEmptyState.Draw("The draft is empty", "Take Result brings the calculated probes here; Load Group brings the probes of the Light Probe Group selected in "
                    + "the Hierarchy, to edit them here and write them back.");
                DrawDraftMessage();
                return;
            }
            if (UiColumns.ResultStacked)
            {
                DrawDraft();
                return;
            }
            // Up and down only: the draft's lines wrap inside the pane's width.
            draftScroll = EditorGUILayout.BeginScrollView(draftScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            DrawDraft();
            EditorGUILayout.EndScrollView();
        }

        // The draft's probes counted by origin and pin, once per edit (every edit bumps its version), not five passes per event.
        string draftCounts;
        object draftCountsOf;
        int draftCountsVersion = -1, draftCountsTotal = -1;

        string DraftCounts()
        {
            if (draftCountsOf != draft || draftCountsVersion != draft.version || draftCountsTotal != draft.probes.Count)
            {
                draftCounts = $"From the calculation {draft.Count(ProbeDraftOrigin.Generated)}, moved {draft.Count(ProbeDraftOrigin.Moved)}, "
                    + $"added {draft.Count(ProbeDraftOrigin.Added)}, from a group {draft.Count(ProbeDraftOrigin.Imported)}; "
                    + $"pinned {draft.probes.Count(probe => probe.pinned)}; ";
                draftCountsOf = draft;
                draftCountsVersion = draft.version;
                draftCountsTotal = draft.probes.Count;
            }
            return draftCounts;
        }

        void DrawDraft()
        {
            GUILayout.Label($"Draft: {MeshValidation.Plural(draft.probes.Count, Probe, Probes)}", EditorStyles.boldLabel);
            if (draft.probes.Count > 0)
                UiStatus.Note(DraftCounts() + $"places kept empty {draft.deleted.Count}. "
                    + (string.IsNullOrEmpty(draft.scenePath) ? "The scene is not saved yet: the draft is in memory only, save the scene to keep it."
                        : "Saved on this computer only (Library folder). Write puts the probes into the scene."));
            if (ResultNotTaken)
                UiStatus.Message(UiState.Warning, "The draft does not include the latest calculation. Take Result applies it (probes you added, moved or pinned stay).");
            DrawDraftEditing();
            if (draft.probes.Count > 0)
            {
                UiSection.Gap();
                DrawDraftIssues();
            }
            DrawDraftMessage();
        }

        // What the last action on the draft answered: a write, a load, a take.
        void DrawDraftMessage()
        {
            UiStatus.Message(draftMessageIsError ? UiState.Error : UiState.Ok, draftMessage);
        }

        void DrawDraftEditing()
        {
            // Without a result the Scene view has only the draft to show.
            bool shown = state.showDraft || result == null;
            bool changed;
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(result == null))
                    changed = UiActions.Chip(ref shown, "Draft in Scene", "The Scene view shows the draft instead of the result.");
                changed |= UiActions.Chip(ref editDraft, editDraft ? "Editing in Scene" : "Edit in Scene",
                    "The draft's probes are picked, moved, added and deleted in the Scene view.");
                GUILayout.FlexibleSpace();
            }
            if (changed)
            {
                state.showDraft = shown || editDraft;
                SceneView.RepaintAll();
            }
            DrawDraftClassFilter();
            DrawShown();
            if (editDraft)
                UiStatus.Note("In the Scene view: click a probe to select it, Shift+click adds to the selection; drag the arrows to move; Ctrl+click on a "
                    + "surface puts a new probe 15 cm off it; Delete removes; P pins (a pinned probe survives a recalculation); Esc clears the selection. "
                    + "Undo works.");
            if (draftSelection.Count == 0)
                return;
            if (draftSelection.Count == 1)
                DrawSelectedDraftProbe(draftSelection[0]);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"Selected: {draftSelection.Count}", GUILayout.ExpandWidth(false));
                if (UiActions.Row("Delete", "Remove the selected probes; their places stay empty at the next Take Result", UiTheme.RowWideButtonWidth))
                    DeleteSelection();
                if (UiActions.Row("Pin / Unpin", "A pinned probe survives a recalculation", UiTheme.RowLabelWidth))
                    PinSelection();
                if (UiActions.Row("Show", "Frame the selected probes in the Scene view", UiTheme.RowButtonWidth))
                    FrameAll(draftSelection.Select(index => draft.probes[index].position));
                if (UiActions.Row("Deselect", "Clear the selection", UiTheme.RowWideButtonWidth))
                {
                    draftSelection.Clear();
                    SceneView.RepaintAll();
                }
                GUILayout.FlexibleSpace();
            }
        }

        // The one probe selected: where it came from, why it stands there and what the checks say of it.
        void DrawSelectedDraftProbe(int index)
        {
            if (index < 0 || index >= draft.probes.Count)
                return;
            var probe = draft.probes[index];
            UiSection.Draw("Selected probe", () =>
            {
                UiStatus.Note($"{OriginNames[(int)probe.origin]}{(probe.pinned ? ", pinned" : "")}.");
                UiStatus.Note(probe.reason);
                if (draftIssues.TryGetValue(index, out var issue))
                    UiStatus.Line(UiState.Warning, issue.text);
            }, "The probe selected in the Scene view");
        }

        // The draft's issues by kind, as the rows list them: grouped, ordered and worded once for the issues and probes as they
        // stand, not on every event the panel draws (a draft holds thousands of probes).
        sealed class IssueGroup
        {
            internal ProbeDraftIssueKind kind;
            internal List<int> indices;
            internal List<Vector3> places;
            internal string text;
        }
        List<IssueGroup> issueGroups;
        (Dictionary<int, ProbeDraftIssue> issues, int count, int version) issueGroupsFor;

        List<IssueGroup> IssueGroups()
        {
            var key = (draftIssues, draftIssues.Count, draft.version);
            if (issueGroups != null && issueGroupsFor.issues == key.draftIssues && issueGroupsFor.count == key.Count
                && issueGroupsFor.version == key.version)
                return issueGroups;
            issueGroupsFor = key;
            issueGroups = new List<IssueGroup>();
            foreach (var kind in draftIssues.GroupBy(pair => pair.Value.kind).OrderBy(group => group.Key))
            {
                var indices = kind.Select(pair => pair.Key).OrderBy(index => index).ToList();
                issueGroups.Add(new IssueGroup
                {
                    kind = kind.Key,
                    indices = indices,
                    places = indices.Select(index => draft.probes[index].position).ToList(),
                    text = $"{IssueWords(kind.Key, indices.Count)} (a red ring in the Scene view). {ProbeDraftChecks.KindAdvice[(int)kind.Key]}",
                });
            }
            return issueGroups;
        }

        // How many probes have the fault: "1 duplicate", "3 duplicates", "2 inside a model".
        internal static string IssueWords(ProbeDraftIssueKind kind, int count) => kind == ProbeDraftIssueKind.Duplicate
            ? MeshValidation.Plural(count, "duplicate", "duplicates")
            : $"{count} {ProbeDraftChecks.KindNames[(int)kind]}";

        void DrawDraftIssues()
        {
            // The checks follow the draft's version: a probe deleted or a group loaded by a button above, in this same event,
            // is checked again before its indices are read.
            UpdateIssues();
            string whole = QualityHasRun ? " The draft as a whole can be measured below, against the places and the objects of the last Calculate." : "";
            if (!ChecksHaveRun)
                UiStatus.Note(result != null && result.Rooms != null && runScene == draftScene
                    ? "The rooms were calculated one at a time: only duplicates are looked for in the draft. The other checks need the rooms calculated together." + whole
                    : "Only duplicates are looked for now. After Calculate for these rooms the draft is also checked for probes inside a model, too close to a "
                      + "surface and where the player cannot be, and its coverage can be measured.");
            if (draftIssues.Count == 0)
                UiStatus.Line(UiState.Ok, "The draft's probes: no problems found.");
            foreach (var group in IssueGroups())
            {
                var indices = group.indices;
                StepRow("draft/" + group.kind, group.text, group.places, at =>
                    {
                        draftSelection.Clear();
                        draftSelection.Add(indices[at]);
                        state.showDraft = true;
                    });
            }
            if (!ChecksHaveRun && !QualityHasRun)
                return;
            UiSection.Gap();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Measure the Draft's Coverage", "As in the calculation: is every place the player can be at inside the probes, and is "
                        + "light from behind a wall mixed in. Measured against the geometry of the last Calculate; nothing is added or removed. After a "
                        + "Calculate with the open ground, the draft is also measured as a whole by the common measure: the same places of the player, "
                        + "objects and walls as the calculation's own set, so the two compare.",
                        UiRole.Check, JobBlockedBy, GUILayout.ExpandWidth(false)))
                    Later(MeasureDraft);
                GUILayout.FlexibleSpace();
            }
            DrawDraftCoverage();
        }

        // What Measure found: every place inside the probes, or the places outside them and lit from behind a wall, room by room.
        void DrawDraftCoverage()
        {
            DrawDraftQuality();
            if (draftReport == null)
                return;
            if (draftProblems.Count == 0)
            {
                UiStatus.Line(UiState.Ok, $"Coverage: all {draftReport.Points.Count} places the player can be at are inside the probes, no light from behind a wall.");
                return;
            }
            if (!UiSection.Fold(DraftCoverageFold, "Coverage", true,
                    $"outside the probes {draftReport.Outside}, light from behind a wall {draftReport.Leaking}, of {draftReport.Points.Count} places"))
                return;
            UiStatus.Line(UiState.Warning, $"Outside the probes {draftReport.Outside}, light from behind a wall {draftReport.Leaking}, of {draftReport.Points.Count} places.",
                ProblemPointsKey);
            foreach (var room in draftProblems)
            {
                var parts = new List<string>();
                if (room.Outside > 0)
                    parts.Add($"outside the probes {room.Outside}");
                if (room.Leaking > 0)
                    parts.Add($"light from behind a wall {room.Leaking} (up to {UiNumber.Of(room.MaxLeak, "0.00")})");
                StepRow("draft/problem/" + room.Room, $"{room.Room}: {string.Join(", ", parts)}", room.Places, _ => state.showDraft = true);
            }
        }

        // The draft by the common measure, with the calculation's own set under it: the same places, objects and walls.
        void DrawDraftQuality()
        {
            if (draftQuality == null)
                return;
            UiStatus.Line(ProbeResultSummary.QualityClean(draftQuality) ? UiState.Ok : UiState.Warning,
                ProbeResultSummary.Quality(draftQuality, ProbeResultSummary.DraftSet),
                "Measured against the places of the player, the objects and the walls of the last Calculate, with the probes joined as Unity will.");
            if (result != null && result.Quality != null)
                UiStatus.Note(ProbeResultSummary.Quality(result.Quality, ProbeResultSummary.CalculatedSet));
        }
    }
}
