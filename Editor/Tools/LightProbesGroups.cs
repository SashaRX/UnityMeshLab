// LightProbesGroups.cs — the Groups step of the Light Probes tab: every LightProbeGroup of the open scene in one list, with its
// probes, the rooms they stand in and the probes it shares with another group; each is shown in the Scene view and opened in
// the draft to be edited and written back. Drawn through the shared layer: a note, the search, the list (UiList: only the rows
// in view), and under it the rooms and remarks of the group a click on its name marked.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    internal sealed partial class LightProbesTool
    {
        List<ProbeGroupInfo> groupInfos;
        Scene groupsScene;
        bool groupsStale;
        double groupsReadAt;
        int groupsVersion = -1;
        string groupFilter = "";
        LightProbeGroup focusedGroup;
        // The copies among the active groups, found when the groups are read.
        Dictionary<ProbeGroupInfo, List<int>> groupCopies = new Dictionary<ProbeGroupInfo, List<int>>();
        Vector2 groupScroll;
        float groupViewHeight;

        // The list's columns: the group's colour and its switch, what it is in a few words, its three buttons.
        const float GroupMarkColumn = UiTheme.SwatchSize + UiTheme.CheckWidth + 2f * UiTheme.RowGap;
        const float GroupStateColumn = 2f * UiTheme.RowLabelWidth;
        // The count of probes: a number's width and room for the mark of what the list is ordered by.
        const float GroupCountColumn = UiTheme.NumberWidth + UiTheme.StateIconWidth;
        // The list's columns by their titles: what the list is ordered by is kept under them.
        const string GroupTitle = "Group", RoomsTitle = "Rooms", ProbesTitle = "Probes", StateTitle = "State";
        const float GroupActionsColumn = 2f * UiTheme.RowButtonWidth + UiTheme.RowWideButtonWidth + 3f * UiTheme.RowGap;
        // The pane's width from which a row holds the rooms a group stands in beside a name of one width, its buttons still in view.
        internal const float GroupWideWidth = GroupMarkColumn + UiTheme.FieldMaxWidth + UiTheme.FieldWidth + GroupCountColumn + GroupStateColumn
            + GroupActionsColumn + UiTheme.SettingsChrome;
        // Read again like the room list: after hierarchy changes or a new Undo step, at most once per ZonesRereadSeconds while the
        // step is drawn. A frame asks for the read and draws the list it has meanwhile: the read is the tab's job, started after the
        // GUI event (ReadGroupsInSteps).
        internal List<ProbeGroupInfo> Groups(double now) => ReadGroups(now, Event.current != null);

        // inGui: a frame asks, the job reads; else read in one call (tests, a caller outside a GUI event).
        internal List<ProbeGroupInfo> ReadGroups(double now, bool inGui)
        {
            var scene = SceneManager.GetActiveScene();
            bool cached = groupInfos != null && groupsScene == scene;
            // A group's probes are edited with Undo (its own inspector, a Write): a new Undo step may have moved them.
            bool stale = groupsStale || groupsVersion != Undo.GetCurrentGroup();
            // Read when the tab is laid out: a frame is drawn against one list.
            if (cached && Event.current != null && Event.current.type != EventType.Layout)
                return groupInfos;
            // A read in flight brings the list: none is asked for beside it. A read the user cancelled is not asked for again by
            // the next frame: Refresh, a return to the tab or another scene asks for one.
            if (GroupsReading || inGui && DeclinesGroupsOf(scene))
                return cached ? groupInfos : new List<ProbeGroupInfo>();
            if (!ZonesNeedReading(cached, stale, now, groupsReadAt))
                return groupInfos;
            // The rooms the groups are filed under are read as they are now, not as the room list last saw them.
            if (zonesStale)
                zones = null;
            var roomBoxes = Zones();
            if (!AreaScopeReady)
                return cached && groupInfos != null ? groupInfos : new List<ProbeGroupInfo>();
            groupsStale = false;
            groupsReadAt = now;
            groupsVersion = Undo.GetCurrentGroup();
            var rooms = roomBoxes.Select(pair => (room: pair.Key, box: (ProbeTurnedBox)pair.Value)).ToList();
            if (inGui)
            {
                groupsQueued = rooms;
                groupsQueuedScene = scene;
                AfterGui(ReadGroupsAfterGui, true);
                return cached ? groupInfos : new List<ProbeGroupInfo>();
            }
            var read = ProbeGroupsOverview.Read(scene, rooms);
            TakeGroups(scene, read, ProbeGroupsOverview.Duplicates(read));
            return groupInfos;
        }

        // The rooms a frame asked the groups' read for, until the read starts; the job reading them; one whose answer is not taken
        // (the tab left, the rooms forgotten) until it is over; the user cancelled the last read.
        List<(string room, ProbeTurnedBox box)> groupsQueued;
        Scene groupsQueuedScene;
        UiJob groupsJob, groupsDropped;
        bool groupsDeclined;

        bool GroupsReading => groupsQueued != null || groupsJob != null && groupsJob.IsRunning;

        // A cancelled read is declined for its scene only, until a read of the groups is taken: a list taken (another scene's
        // read, a Refresh) is read again on its own after Undo steps and hierarchy changes.
        internal bool DeclinesGroupsOf(Scene scene) => groupsDeclined && groupsScene == scene;

        internal void TakeGroups(Scene scene, List<ProbeGroupInfo> read, Dictionary<ProbeGroupInfo, List<int>> copies)
        {
            groupsDeclined = false;
            groupsScene = scene;
            groupInfos = read;
            groupCopies = copies;
            FollowInspectedGroups();
            SceneView.RepaintAll();
            RequestRepaint?.Invoke();
        }

        // The delayed calls are the editor's, shared: the tab joins and leaves them here, once at most.
        static void AfterGui(EditorApplication.CallbackFunction call, bool on)
        {
            if (on)
                UiLater.RunOnce(call);
            else
                UiLater.Cancel(call);
        }

        // The read a frame asked for, after its GUI event. With the strip held by another job, the next tick asks again.
        void ReadGroupsAfterGui()
        {
            AfterGui(ReadGroupsAfterGui, false);
            var rooms = groupsQueued;
            if (rooms == null)
                return;
            // The tab left, or another scene opened since the frame asked: its rooms are not that scene's.
            if (!IsActive || groupsQueuedScene != SceneManager.GetActiveScene())
            {
                DropGroupsRead();
                return;
            }
            if (!ReadGroupsInSteps(rooms))
                AfterGui(ReadGroupsAfterGui, true);
        }

        // The groups read as the tab's job: their components and probes a few a step on the main thread, the rooms they stand in
        // and the probes they share on a worker. What it read is taken only in the scene it read and while no read in one call
        // or leaving the tab dropped it. False when another job holds the strip.
        bool ReadGroupsInSteps(List<(string room, ProbeTurnedBox box)> rooms)
        {
            var scene = groupsQueuedScene;
            List<ProbeGroupInfo> read = null;
            Dictionary<ProbeGroupInfo, List<int>> copies = null;
            var job = new UiJob(ToolName)
                .InSlices("Reading the probe groups", () => ProbeGroupsOverview.GroupsSteps(scene, groups => read = groups))
                .OnWorker("Comparing the probe groups", worker =>
                {
                    ProbeGroupsOverview.Describe(read, rooms);
                    worker.ThrowIfCancelled();
                    copies = ProbeGroupsOverview.Duplicates(read);
                });
            job.Then((outcome, error) =>
            {
                if (ReferenceEquals(groupsJob, job))
                    groupsJob = null;
                if (ReferenceEquals(groupsDropped, job))
                {
                    groupsDropped = null;
                    return;
                }
                if (outcome == UiJobOutcome.Done && read != null && copies != null && scene == SceneManager.GetActiveScene())
                    TakeGroupsRead(scene, read, copies);
                else
                    GroupsReadNotTaken(outcome, error, scene);
                RequestRepaint?.Invoke();
            });
            groupsJob = job;
            groupsQueued = null;
            if (Run(job))
                return true;
            groupsJob = null;
            groupsQueued = rooms;
            return false;
        }

        // A read that ended in its scene, still the active one. A group moved to another scene while it was compared was
        // counted by the comparison: the list is read again.
        void TakeGroupsRead(Scene scene, List<ProbeGroupInfo> read, Dictionary<ProbeGroupInfo, List<int>> copies)
        {
            if (ProbeGroupsOverview.StillIn(scene, read))
                TakeGroups(scene, read, copies);
            else
                RefreshGroups();
        }

        // A read cancelled (declined until Refresh or a return to the tab), failed, or of a scene no longer active.
        internal void GroupsReadNotTaken(UiJobOutcome outcome, Exception error, Scene scene)
        {
            if (outcome == UiJobOutcome.Cancelled)
            {
                // Another scene's list is not shown as this one's.
                if (groupsScene != scene)
                    groupInfos = null;
                groupsDeclined = true;
                groupsScene = scene;
            }
            else if (outcome == UiJobOutcome.Failed)
                SetStatus("Reading the probe groups: " + error?.Message, true);
        }

        // Refresh: the groups read again, a cancelled read too.
        void RefreshGroups()
        {
            groupsDeclined = false;
            groupsStale = true;
            groupsReadAt = double.NegativeInfinity;
        }

        // Leaving the tab, the rooms forgotten: the read asked for or in flight is not the tab's any more.
        void DropGroupsRead()
        {
            AfterGui(ReadGroupsAfterGui, false);
            // What was asked for is read again by the next frame that shows the step.
            if (groupsQueued != null || groupsJob != null && groupsJob.IsRunning)
            {
                groupsStale = true;
                groupsReadAt = double.NegativeInfinity;
            }
            groupsQueued = null;
            var job = groupsJob;
            if (job == null || !job.IsRunning)
                return;
            // Kept as the read in flight until it is over: a start waits for its end (AfterAreaRead).
            groupsDropped = job;
            job.Cancel();
        }

        void DrawGroupsPane(bool running, float width)
        {
            var groups = Groups(EditorApplication.timeSinceStartup);
            UiStatus.Note("Every Light Probe Group of the open scene. A click on a name marks the group in the Scene view and shows its rooms and remarks under the "
                + "list; Edit opens it in the draft, where Write puts the probes back into it. While this step is shown the Scene view draws every active group in "
                + "its own colour.");
            if (groups.Count == 0)
            {
                if (!AreaScopeReady)
                {
                    UiStatus.Note("Reading the scene's areas and rooms.");
                    return;
                }
                if (GroupsReading || groupInfos == null && !groupsDeclined)
                {
                    UiStatus.Note("Reading the scene's probe groups.");
                    return;
                }
                if (groupsDeclined && groupInfos == null)
                {
                    if (UiEmptyState.Draw("The probe groups were not read", "Reading them was cancelled.", "Read", "Read the scene's probe groups"))
                        RefreshGroups();
                    return;
                }
                if (UiEmptyState.Draw("No Light Probe Group in the scene", "The Draft step's Write creates one.", "Refresh", "Read the groups again"))
                    RefreshGroups();
                return;
            }
            UiStatus.Note(GroupsSummary(groups));
            DrawDuplicates(running);
            using (new EditorGUILayout.HorizontalScope())
            {
                groupFilter = UiFields.Search(groupFilter);
                if (UiActions.Row("Refresh", "Read the groups again", UiTheme.RowWideButtonWidth))
                {
                    RefreshGroups();
                    SceneView.RepaintAll();
                }
                GUILayout.FlexibleSpace();
            }
            var shown = new List<(ProbeGroupInfo info, int index)>();
            for (int i = 0; i < groups.Count; i++)
            {
                if (groups[i].group != null && GroupShown(groups[i]))
                    shown.Add((groups[i], i));
            }
            if (shown.Count == 0)
            {
                UiEmptyState.Draw("No group matches", "Clear the search to see every group.");
                return;
            }
            // A wide pane has room for the rooms a group stands in: the names keep one width and the rooms take the rest.
            bool wide = width >= GroupWideWidth;
            if (DrawGroupsHeader(wide))
            {
                SaveWindowPreferences();
                Repaint();
            }
            UiSort sort = state.groupSort;
            if (sort.Active)
                shown.Sort((a, b) => CompareGroups(a, b, sort));
            groupRowsFocused = EditorWindow.focusedWindow is UvToolHub;
            UiList.Rows(ref groupScroll, ref groupViewHeight, shown, row => DrawGroupRow(row.info, row.index, running, wide));
            GroupKeys(shown);
            DrawFocusedGroup(groups);
        }

        // The titles over the list; a click on one orders the list by it. True when the order changed.
        bool DrawGroupsHeader(bool wide)
        {
            if (wide)
                return UiList.Header(ref state.groupSort, (null, GroupMarkColumn, false), (GroupTitle, UiTheme.FieldMaxWidth, true), (RoomsTitle, 0f, true),
                    (ProbesTitle, GroupCountColumn, true), (StateTitle, GroupStateColumn, true), (null, GroupActionsColumn, false));
            return UiList.Header(ref state.groupSort, (null, GroupMarkColumn, false), (GroupTitle, 0f, true), (ProbesTitle, GroupCountColumn, true),
                (StateTitle, GroupStateColumn, true), (null, GroupActionsColumn, false));
        }

        static int ByGroupColumn(ProbeGroupInfo a, ProbeGroupInfo b, string column)
        {
            switch (column)
            {
                case GroupTitle: return string.Compare(a.group.name, b.group.name, StringComparison.OrdinalIgnoreCase);
                case RoomsTitle: return string.Compare(FirstRoom(a), FirstRoom(b), StringComparison.OrdinalIgnoreCase);
                case ProbesTitle: return a.Count.CompareTo(b.Count);
                case StateTitle: return GroupStateOrder(a, b);
                default: return 0;
            }
        }

        // The room most of a group's probes stand in: what the Rooms column begins with.
        static string FirstRoom(ProbeGroupInfo info) => info.rooms.Count == 0 ? "" : info.rooms[0].room;

        // By how much a group's state asks for a look, then by its words.
        static int GroupStateOrder(ProbeGroupInfo a, ProbeGroupInfo b)
        {
            var (stateA, wordsA, _) = GroupState(a);
            var (stateB, wordsB, _) = GroupState(b);
            int c = UiStatus.Rank(stateA).CompareTo(UiStatus.Rank(stateB));
            return c != 0 ? c : string.Compare(wordsA, wordsB, StringComparison.Ordinal);
        }

        /// <summary>Two rows of the list by the column the user ordered it by; rows equal in it stay as the scene has them.</summary>
        internal static int CompareGroups((ProbeGroupInfo info, int index) a, (ProbeGroupInfo info, int index) b, UiSort sort)
        {
            int c = sort.Active ? sort.Order(ByGroupColumn(a.info, b.info, sort.by)) : 0;
            return c != 0 ? c : a.index.CompareTo(b.index);
        }

        static string GroupsSummary(List<ProbeGroupInfo> groups)
        {
            var on = groups.Where(info => info.active).ToList();
            int probes = on.Sum(info => info.Count);
            int shared = on.Sum(info => info.sharedWithOthers);
            string sharedText = shared > 0 ? $"; {shared} of them stand on top of another group's probe (closer than {UiNumber.Of(ProbeGroupsOverview.DuplicateDistance, "0.##")} m)" : "";
            return $"{MeshValidation.Plural(groups.Count, "group", "groups")}, on {on.Count}: {MeshValidation.Plural(probes, Probe, Probes)}{sharedText}.";
        }

        // The copies of the active groups (a probe closer than the duplicate distance to an earlier one) and a button that takes
        // them out of their groups, Undo puts them back.
        void DrawDuplicates(bool running)
        {
            var copies = StandingCopies(groupCopies);
            int count = copies.Sum(copy => copy.count);
            if (count == 0)
                return;
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Line(UiState.Warning, $"Duplicates: {MeshValidation.Plural(count, Probe, Probes)} stand on an earlier probe closer than "
                    + $"{UiNumber.Of(ProbeGroupsOverview.DuplicateDistance, "0.##")} m ({string.Join(", ", copies.Select(copy => $"{copy.name} {copy.count}").Take(5))}"
                    + $"{(copies.Count > 5 ? ", …" : "")}). They add nothing to the bake.");
                if (UiActions.Button("Remove Duplicates", "Take the copies out of their groups; Undo puts them back", UiRole.Danger,
                        running ? RunningReason : null, GUILayout.ExpandWidth(false)))
                    Later(() => RemoveDuplicates(count, copies.Count));
            }
        }

        // The groups that hold copies and how many: a group deleted since the list was read has none any more.
        internal static List<(string name, int count)> StandingCopies(Dictionary<ProbeGroupInfo, List<int>> copies) =>
            copies.Where(pair => pair.Key.group != null).Select(pair => (pair.Key.name, pair.Value.Count)).ToList();

        // Asked once the frame is drawn: a dialog never opens in the middle of a row.
        void RemoveDuplicates(int count, int inGroups)
        {
            if (!UiDialogs.Ask("Remove duplicate probes", $"{MeshValidation.Plural(count, Probe, Probes)} are taken out of "
                    + $"{inGroups} groups; the first probe of each place stays. Undo puts them back.", "Remove", "Cancel"))
                return;
            // Read afresh: the cached list may be a second and a half old (a group just switched off). The groups' probes alone:
            // a copy is one in whatever room it stands, and the scene's rooms are a walk of their own.
            List<ProbeGroupInfo> read = null;
            ProbeSceneStructureReader.RunToEnd(ProbeGroupsOverview.GroupsSteps(SceneManager.GetActiveScene(), groups => read = groups));
            int removed = ProbeGroupsOverview.RemoveDuplicates(read);
            // The tab's own writes: a result still describes the scene.
            foreach (var info in read.Where(info => info.group != null && info.group.probePositions.Length < info.Count))
                ProbeSceneChanges.Remember(info.group);
            if (removed > 0)
                CountUndoStep("Remove duplicate light probes");
            SetStatus($"Duplicates taken out of the groups: {removed}. Undo puts them back.", false);
            groupInfos = null;
            SceneView.RepaintAll();
        }

        // The filter matches the group's path or a room it stands in.
        bool GroupShown(ProbeGroupInfo info) =>
            string.IsNullOrEmpty(groupFilter) || info.path.IndexOf(groupFilter, StringComparison.OrdinalIgnoreCase) >= 0
            || info.rooms.Any(room => room.room.IndexOf(groupFilter, StringComparison.OrdinalIgnoreCase) >= 0);

        const string GroupKeysName = "LightProbes.Groups";
        bool groupRowsFocused;

        // Up / Down mark the group above or below (as a click on its name), Space switches it on or off, Enter and F frame its probes.
        void GroupKeys(List<(ProbeGroupInfo info, int index)> shown)
        {
            var key = UiList.Keys(GroupKeysName, ref groupScroll, groupViewHeight, shown.Count,
                () => shown.FindIndex(row => row.info.group == focusedGroup), out int at);
            if (at < 0 || key == UiKey.None) return;
            var info = shown[at].info;
            if (UiKeys.Moves(key))
            {
                focusedGroup = info.group;
                SceneView.RepaintAll();
                Repaint();
                return;
            }
            switch (key)
            {
                case UiKey.Toggle when !ParentInactive(info.group):
                    var group = info.group;
                    bool on = !ProbeGroupsOverview.IsActive(group);
                    Later(() => SetGroupActive(group, on));
                    break;
                case UiKey.Enter when info.Count > 0:
                case UiKey.Frame when info.Count > 0:
                    FrameAll(info.positions);
                    break;
                default:
                    return;
            }
            UiKeys.Use(GroupKeysName);
            Repaint();
        }

        void DrawGroupRow(ProbeGroupInfo info, int index, bool running, bool wide)
        {
            bool focused = info.group == focusedGroup;
            using (var scope = UiList.Row(focused, groupRowsFocused))
            {
                // The name's own click marks the group (or unmarks it): the press only gives the list the keys.
                UiList.Pressed(GroupKeysName, scope.rect);
                UiStatus.Swatch(info.active ? ProbePalette.Group(index) : ProbePalette.GroupOff, "",
                    info.active ? "The group's colour in the Scene view while this step is shown" : "Off: not drawn in the Scene view");
                DrawGroupSwitch(info);
                if (GUILayout.Button(new GUIContent(info.group.name, info.path + "\nClick: mark it in the Scene view and show its rooms and remarks under the list"),
                        focused ? EditorStyles.boldLabel : EditorStyles.label, wide ? GUILayout.Width(UiTheme.FieldMaxWidth) : GUILayout.MinWidth(UiTheme.NumberWidth),
                        GUILayout.ExpandWidth(!wide)))
                {
                    focusedGroup = focused ? null : info.group;
                    SceneView.RepaintAll();
                }
                if (wide)
                    GUILayout.Label(new GUIContent(RoomsText(info), "The rooms the group's probes stand in, most probes first"), EditorStyles.miniLabel,
                        GUILayout.MinWidth(UiTheme.FieldWidth), GUILayout.ExpandWidth(true));
                GUILayout.Label(UiNumber.Count(info.Count), GUILayout.Width(GroupCountColumn));
                var (grade, words, why) = GroupState(info);
                UiStatus.Text(grade, words, GroupStateColumn, why, focused);
                DrawGroupButtons(info, running);
            }
        }

        // A group in a few words, in the colour of its state; the tooltip says it in full.
        static (UiState state, string words, string why) GroupState(ProbeGroupInfo info)
        {
            if (!info.active)
                return (UiState.Skipped, "off", "Off: not baked, not compared with the others.");
            if (info.sharedWithOthers > 0)
                return (UiState.Warning, $"{info.sharedWithOthers} on another group's", SharedText(info));
            if (info.duplicatesInside > 0)
                return (UiState.Warning, $"{info.duplicatesInside} twins of its own", TwinsText(info));
            if (info.Count == 0)
                return (UiState.NotRun, "no probes", "The group holds no probe.");
            return (UiState.Ok, "baked with the scene", "On: a bake reads its probes.");
        }

        static string SharedText(ProbeGroupInfo info) =>
            $"{info.sharedWithOthers} of its probes stand on top of probes of {string.Join(", ", info.overlapsWith)}: two sets in one place. "
            + "Switch one group off or remove the copies.";

        static string TwinsText(ProbeGroupInfo info) =>
            $"{info.duplicatesInside} of its probes have a twin of its own closer than {UiNumber.Of(ProbeGroupsOverview.DuplicateDistance, "0.##")} m.";

        // Under the list: the group a click on its name marked, with where it is, the rooms it stands in and what is wrong with it.
        void DrawFocusedGroup(List<ProbeGroupInfo> groups)
        {
            var info = groups.FirstOrDefault(found => found.group != null && found.group == focusedGroup);
            if (info == null)
                return;
            UiSection.Draw($"{info.group.name}: {MeshValidation.Plural(info.Count, Probe, Probes)}", () => DrawGroupNotes(info), info.path, "LightProbes.FocusedGroup");
        }

        // On is what a bake reads: the component and its GameObject. A parent that is off keeps the group off whatever the switch.
        void DrawGroupSwitch(ProbeGroupInfo info)
        {
            var group = info.group;
            bool parentOff = ParentInactive(group);
            using (new EditorGUI.DisabledScope(parentOff))
            {
                bool on = ProbeGroupsOverview.IsActive(group);
                bool chosen = GUILayout.Toggle(on, new GUIContent("", parentOff ? "A parent of the group is off: switch it on in the Hierarchy" : "Baked with the scene"),
                    GUILayout.Width(UiTheme.CheckWidth));
                if (chosen != on)
                    SetGroupActive(group, chosen);
            }
        }

        static bool ParentInactive(LightProbeGroup group) =>
            group.transform.parent != null && !group.transform.parent.gameObject.activeInHierarchy;

        internal void SetGroupActive(LightProbeGroup group, bool on)
        {
            if (ParentInactive(group) || ProbeGroupsOverview.IsActive(group) == on)
                return;
            var gameObject = group.gameObject;
            string step = on ? "Switch a probe group on" : "Switch a probe group off";
            Undo.RecordObjects(new UnityEngine.Object[] { group, gameObject }, step);
            CountUndoStep(step);
            group.enabled = on;
            // Off is the component only: the GameObject may hold other components and children. On also wakes a GameObject left off.
            if (on)
                gameObject.SetActive(true);
            if (PrefabUtility.IsPartOfPrefabInstance(gameObject))
                PrefabUtility.RecordPrefabInstancePropertyModifications(gameObject);
            if (PrefabUtility.IsPartOfPrefabInstance(group))
                PrefabUtility.RecordPrefabInstancePropertyModifications(group);
            groupsStale = true;
            SceneView.RepaintAll();
        }

        void DrawGroupButtons(ProbeGroupInfo info, bool running)
        {
            if (UiActions.Row("Show", "Frame the group's probes in the Scene view", UiTheme.RowButtonWidth, UiRole.Neutral,
                    info.Count == 0 ? "The group holds no probe." : null))
            {
                focusedGroup = info.group;
                FrameAll(info.positions);
            }
            if (UiActions.Row("Select", "Select the group in the Hierarchy", UiTheme.RowWideButtonWidth))
            {
                Selection.activeGameObject = info.group.gameObject;
                EditorGUIUtility.PingObject(info.group.gameObject);
            }
            if (UiActions.Row("Edit", "Open the group in the draft (it replaces the draft's probes) and edit it in the Scene view; "
                    + "Write puts the probes back into this group", UiTheme.RowButtonWidth, UiRole.Neutral, EditBlockedBy(info, running)))
                Later(() => EditGroup(info, UiDialogs.Ask));
        }

        // Why the group cannot be opened in the draft now; null when it can.
        string EditBlockedBy(ProbeGroupInfo info, bool running)
        {
            if (running)
                return RunningReason;
            return draft == null ? "The draft of this scene is not ready yet." : TargetError(info.group);
        }

        // The rooms a group's probes stand in, most probes first.
        static string RoomsText(ProbeGroupInfo info)
        {
            string rooms = info.rooms.Count == 0 ? "no room" : string.Join(", ", info.rooms.Take(4).Select(room => $"{room.room} {room.count}"));
            if (info.rooms.Count > 4)
                rooms += $", +{info.rooms.Count - 4} more";
            if (info.outsideRooms > 0 && info.rooms.Count > 0)
                rooms += $"; outside rooms {info.outsideRooms}";
            return rooms;
        }

        static void DrawGroupNotes(ProbeGroupInfo info)
        {
            UiStatus.Note(info.path);
            UiStatus.Note("Rooms: " + RoomsText(info));
            if (!info.active)
                UiStatus.Note("Off: not baked, not compared with the others.");
            if (info.sharedWithOthers > 0)
                UiStatus.Line(UiState.Warning, SharedText(info));
            if (info.duplicatesInside > 0)
                UiStatus.Line(UiState.Warning, TwinsText(info));
        }

        internal void EditGroup(ProbeGroupInfo info, Func<string, string, string, string, bool> confirm)
        {
            if (info.group == null)
                return;
            if (DraftHoldsWork && !confirm("Open the group in the draft", ReplacedByGroup(info.group), "Open", "Cancel"))
                return;
            LoadGroup(info.group);
            editDraft = true;
            focusedGroup = info.group;
            state.step = (int)Step.Draft;
            if (info.Count > 0)
                FrameAll(info.positions);
        }

        // Every active group's probes in its colour, the focused one larger with its box and name; while the Groups step is shown.
        void DrawGroupsScene(SceneView sv)
        {
            if ((Step)state.step != Step.Groups || Event.current.type != EventType.Repaint || groupInfos == null)
                return;
            var view = InView.Of(sv);
            for (int i = 0; i < groupInfos.Count; i++)
            {
                var info = groupInfos[i];
                if (info.group != null && info.active)
                    DrawGroupMarks(info, ProbePalette.Group(i), view);
            }
        }

        void DrawGroupMarks(ProbeGroupInfo info, Color color, InView view)
        {
            bool focused = info.group == focusedGroup;
            Handles.color = focusedGroup == null || focused ? color : ProbePalette.Dimmed(color);
            float scale = focused ? .1f : .06f;
            foreach (var position in info.positions)
                DrawSphere(position, scale, view);
            if (!focused || info.Count == 0)
                return;
            Handles.DrawWireCube(info.bounds.center, info.bounds.size);
            Handles.Label(info.bounds.center + Vector3.up * info.bounds.extents.y, $"{info.group.name} ({info.Count})", EditorStyles.boldLabel);
        }
    }
}
