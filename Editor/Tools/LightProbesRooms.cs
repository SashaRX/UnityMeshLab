// LightProbesRooms.cs — the room list of the Light Probes tab as a working view: the rooms as a tree like the Hierarchy, ticked
// for the calculation; each room says how many probes it has in what the Scene view shows and how many problem places, a click
// selects its probes, the eye hides them in the Scene view, the search and the chips over the list keep the rooms that need a
// look, and a right click calculates, selects or clears one room. A room is the object in the Hierarchy, not its name: two
// buildings may each hold a room of one name. The list fills its pane and draws only the rows in view (UiList).

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class LightProbesTool
    {
        // The rooms by their path in the room tree (ProbeZoneNode.path), from the last reading of the room list.
        Dictionary<string, ProbeRoomEntry> roomsByPath = new Dictionary<string, ProbeRoomEntry>();
        // Rooms whose result probes are marked in the Scene view after a click (the result has no multi-selection of its own).
        readonly HashSet<string> markedRooms = new HashSet<string>();
        ProbeZoneKeys roomKeys;
        Func<string, Vector3, string> resolveRoom;
        Dictionary<string, ProbeRoomStat> roomStats;
        (object draft, int draftVersion, object result, object problems, object draftProblems) roomStatsKey;

        // A row of the list: the indent of a level of the tree, the eye, the tick, and the room's numbers at the right.
        const float RoomEdge = 4f, RoomIndent = 14f, EyeColumn = 18f, TickColumn = 18f, BadgeColumn = 92f;
        const float TickShownWidth = 70f;

        static readonly GUIContent[] ClickLabels =
        {
            new GUIContent("Ticks the room", "A click on a room's name ticks it for Calculate, like its tick"),
            new GUIContent("Selects its probes", "A click on a room's name selects its probes in the draft (or marks them in the result) and frames them; "
                + "Shift+click adds the room. The tick still ticks it for Calculate."),
        };

        Vector2 zoneScroll;
        float zoneViewHeight;

        void ReadRooms(List<(Transform zone, Bounds bounds)> boxes, List<IReadOnlyList<(string name, string identity)>> chains, List<string> keys)
        {
            var entries = new List<(string path, Transform room, Bounds box, string key)>();
            for (int i = 0; i < boxes.Count; i++)
                entries.Add((string.Join("/", chains[i].Select(part => ProbeZoneTree.Escape(part.identity))), boxes[i].zone, boxes[i].bounds, keys[i]));
            roomsByPath = ProbeRoomEntry.Index(entries, resolveRoom);
            roomStats = null;
            reboundDraft = null;
        }

        // The draft and room list the draft's rooms were last filed against (RebindDraftRooms).
        (ProbeDraft draft, Dictionary<string, ProbeRoomEntry> rooms)? reboundDraft;
        readonly HashSet<ProbeDraft> toldUndecided = new HashSet<ProbeDraft>();

        // Files the draft's probes under the rooms' keys once per draft and room list: a draft of an earlier version names its
        // rooms, and a renamed building changes its rooms' keys. The file is copied aside before the first change.
        void RebindDraftRooms()
        {
            if (draft == null || zones == null || !AreaScopeReady || zonesScene != SceneManager.GetActiveScene())
                return;
            if (reboundDraft.HasValue && reboundDraft.Value.draft == draft && reboundDraft.Value.rooms == roomsByPath)
                return;
            // The copy kept of the file is to have the last edits: a later draw, once they are in it.
            if (draft.BeingWritten)
                return;
            reboundDraft = (draft, roomsByPath);
            if (!ProbeDraft.NeedsRebind(draft.probes, roomKeys))
                return;
            string copy = draft.KeepCopy(".before-room-keys");
            Undo.RecordObject(draft, "File the draft's probes under their rooms");
            int changed = draft.RebindZones(roomKeys, zones, out int undecided);
            if (changed > 0)
                DraftChanged();
            var message = new List<string>();
            if (changed > 0)
                message.Add($"{MeshValidation.Plural(changed, Probe, Probes)} of the draft filed under their rooms by place"
                    + (copy != null ? $" (the draft before: {copy})" : ""));
            // The probes left undecided are told once per draft, not at every reading of the room list.
            if (undecided > 0 && toldUndecided.Add(draft))
                message.Add($"{MeshValidation.Plural(undecided, Probe, Probes)} stand between rooms of one name or under a room the scene does not have: "
                    + "their stored room is kept until it can be identified");
            if (message.Count > 0)
                SetDraftMessage(string.Join("; ", message) + ".", false);
        }

        // The draft's measured problems only while they are of the draft as it is (UpdateIssues drops them later otherwise).
        List<ProbeRoomProblems> CurrentDraftProblems => draftReport != null && draft != null && issuesVersion == draft.version ? draftProblems : null;

        // The rooms' numbers for what the Scene view shows, counted again only when that changes.
        Dictionary<string, ProbeRoomStat> RoomStats()
        {
            bool showsDraft = ShowsDraft;
            var currentDraftProblems = CurrentDraftProblems;
            var key = ((object)(showsDraft ? draft : null), showsDraft ? draft.version : -1, (object)result?.Id, (object)problems, (object)currentDraftProblems);
            if (roomStats != null && roomStatsKey.Equals(key))
                return roomStats;
            roomStatsKey = key;
            var calculated = result?.Zones ?? (IEnumerable<string>)Array.Empty<string>();
            var calculatedBoxes = result?.RoomBoxes;
            var probes = showsDraft
                ? draft.probes.Select(probe => (probe.zone, probe.position))
                : result != null ? result.Accepted.Select(candidate => (candidate.zone, candidate.position)) : Enumerable.Empty<(string, Vector3)>();
            roomStats = ProbeRoomStats.Of(roomsByPath.Values, probes.ToList(), showsDraft ? currentDraftProblems : problems, calculated, calculatedBoxes);
            return roomStats;
        }

        ProbeRoomHealth HealthOf(string path) => ProbeRoomStats.HealthOf(RoomStats().TryGetValue(path, out var stat) ? stat : null);

        // A probe is hidden when it stands in a room whose eye is shut.
        bool ProbeHidden(string zone, Vector3 position) =>
            state.hiddenZones.Count > 0 && state.hiddenZones.Any(path => roomsByPath.TryGetValue(path, out var room) && room.Holds(zone, position));

        bool ProbeMarked(string zone, Vector3 position) =>
            markedRooms.Count > 0 && markedRooms.Any(path => roomsByPath.TryGetValue(path, out var room) && room.Holds(zone, position));

        // The filters over the list, by room key for the tree.
        bool PassesRoomFilters(string zone)
        {
            if (!AnyRoomFilter)
                return true;
            return roomsByPath.Where(pair => pair.Value.Key == zone).Select(pair => HealthOf(pair.Key)).Any(health =>
                state.filterEmpty && health == ProbeRoomHealth.Empty
                || state.filterProblems && health == ProbeRoomHealth.Problems
                || state.filterNotCalculated && health == ProbeRoomHealth.NotCalculated);
        }

        bool AnyRoomFilter => state.filterEmpty || state.filterProblems || state.filterNotCalculated;

        // ── The list ──

        void DrawZones()
        {
            var all = Zones();
            var rules = Rules;
            if (all.Count == 0)
            {
                if (!AreaScopeReady)
                {
                    UiStatus.Note("Reading the scene's areas and rooms.");
                    return;
                }
                DrawNoNamedRooms(rules);
                return;
            }
            float width = UiColumns.ResultWidth;
            // The count, its two buttons and the search fit the narrowest pane on one line.
            UiFlow.Toolbars(width, () => DrawRoomTicks(all, rules), () => state.zoneFilter = UiFields.Search(state.zoneFilter), UiTheme.ResultMinWidth);
            UiFlow.Toolbars(width, () => DrawRoomFilters(rules), DrawRoomClick);

            // Like the Hierarchy: each room under the objects that hold it; a search unfolds everything it keeps.
            bool filtered = !string.IsNullOrEmpty(state.zoneFilter) || state.onlyReferenceZones || AnyRoomFilter;
            var tree = filtered ? ProbeZoneTree.Filter(zoneTree, ShownZone) : zoneTree;
            var rows = ProbeZoneTree.Rows(tree, node => !filtered && state.foldedZoneGroups.Contains(node.path));
            if (rows.Count == 0)
            {
                UiEmptyState.Draw("No room matches", "Clear the search and the Show only chips to see every room.");
                return;
            }
            zoneRowsFocused = EditorWindow.focusedWindow is UvToolHub;
            UiList.Rows(ref zoneScroll, ref zoneViewHeight, rows, row => DrawZoneRow(row.node, row.depth, filtered));
            RoomKeys(rows, filtered);
        }

        // No room is in the list, and Calculate finds the rooms by itself: there is nothing to tick and nothing to set up. The
        // hierarchy's rooms come into the list with the first calculation: if none is there after it, the hierarchy has none.
        bool NoRoomNeeded => Zones().Count == 0 && AreaScopeReady && (state.roomsFromGeometry || HierarchyRoomsPending);

        // No room is named: nothing to set up while Calculate finds the rooms from the geometry or is still to read them from the
        // hierarchy; without either only the open ground is calculated, which is said as the thing to change.
        void DrawNoNamedRooms(ProbeSceneRules rules)
        {
            string prefix = string.IsNullOrEmpty(rules.zonePrefix) ? null : rules.zonePrefix;
            if (state.roomsFromGeometry || HierarchyRoomsPending)
            {
                // The two switches of the step, as its Rooms box shows them.
                string from = !state.roomsFromGeometry ? "the hierarchy" : RoomsFromHierarchy ? "the hierarchy and the geometry" : "the geometry";
                if (UiEmptyState.Draw("No named rooms, and none are needed", $"Calculate finds the rooms from {from}. To list and choose rooms here, "
                        + (prefix != null ? $"name their objects with the prefix {prefix} or change the prefix in Scene Rules." : "set a Room Name Prefix in Scene Rules."),
                        "Scene Rules", SceneRulesHelp))
                    OpenSceneRules();
                return;
            }
            UiStatus.Message(UiState.Warning, (prefix != null ? $"The open scene has no object named {prefix}* with renderers" : "Scene Rules name no rooms")
                + ", and Rooms from the geometry is off: Calculate places probes on the open ground only.");
            if (UiEmptyState.Draw("No named rooms", "Turn on Rooms from the geometry to have the rooms calculated without naming them.",
                    "Turn On Rooms from the Geometry", RoomsFromGeometryHelp))
                state.roomsFromGeometry = true;
        }

        const string RoomKeysName = "LightProbes.Rooms";
        // The row the keys move and Space ticks (a room's or a group's path); null: none yet.
        string focusedZoneRow;
        bool zoneRowsFocused;

        // The list's keys as in the Hierarchy: Up / Down the row above or below, Left / Right close or open a group, Space ticks
        // the row (a group: every room under it), Enter and F select the room's probes and frame them, as a click on its name.
        void RoomKeys(List<(ProbeZoneNode node, int depth)> rows, bool filtered)
        {
            var key = UiKeys.Read(RoomKeysName);
            if (key == UiKey.None) return;
            int at = rows.FindIndex(row => row.node.path == focusedZoneRow);
            if (key == UiKey.Toggle || key == UiKey.Enter || key == UiKey.Frame)
            {
                if (at < 0) return;
                var node = rows[at].node;
                if (key == UiKey.Toggle) ToggleTick(node, node.children.Count > 0);
                else if (node.zone != null && roomsByPath.TryGetValue(node.path, out var room)) SelectRoom(node.path, room, false);
                else return;
                UiKeys.Use(RoomKeysName);
                Repaint();
                return;
            }
            if (!UiKeys.Moves(key) && key != UiKey.Left && key != UiKey.Right) return;
            var tree = new List<UiTreeRow>(rows.Count);
            foreach (var (node, depth) in rows)
            {
                // A search unfolds everything it keeps: its groups neither open nor close meanwhile.
                bool holds = node.children.Count > 0 && !filtered;
                tree.Add(new UiTreeRow(depth, holds, !state.foldedZoneGroups.Contains(node.path)));
            }
            var move = UiKeys.Tree(key, at, tree, UiKeys.Page(zoneViewHeight));
            if (move.fold >= 0)
            {
                string path = rows[move.fold].node.path;
                if (move.open) state.foldedZoneGroups.Remove(path);
                else state.foldedZoneGroups.Add(path);
            }
            else if (move.pick >= 0)
            {
                focusedZoneRow = rows[move.pick].node.path;
                UiKeys.Reveal(ref zoneScroll, zoneViewHeight, move.pick);
            }
            UiKeys.Use(RoomKeysName);
            Repaint();
        }

        // Where the list's rooms come from; no prefix set: none by name.
        internal static string RoomCountHelp(string prefix) => (string.IsNullOrEmpty(prefix) ? "The rooms" : $"The objects named {prefix}* (Scene Rules), the rooms")
            + " of your areas and the rooms read from the hierarchy. The ticked ones are calculated.";

        // How many rooms are ticked, and the two buttons that tick the rooms shown or none.
        void DrawRoomTicks(Dictionary<string, Bounds> all, ProbeSceneRules rules)
        {
            GUILayout.Label(new GUIContent($"Rooms: {state.zones.Count(all.ContainsKey)} of {all.Count} ticked",
                RoomCountHelp(rules.zonePrefix)),
                EditorStyles.boldLabel, GUILayout.ExpandWidth(false));
            if (UiActions.Row("All shown", "Tick every room in the list below", TickShownWidth))
                foreach (string zone in Shown(all).ToList())
                    SetTick(zone, true);
            if (UiActions.Row("None", "Untick every room", UiTheme.RowButtonWidth))
            {
                state.zones.Clear();
                foreach (string zone in all.Keys)
                    SetTick(zone, false);
            }
        }

        // The user's own tick: it stands, also for a room of the structure no calculation has decided on yet.
        void SetTick(string zone, bool on)
        {
            if (!on) state.zones.Remove(zone);
            else if (!state.zones.Contains(zone)) state.zones.Add(zone);
            if (!state.seenZones.Contains(zone)) state.seenZones.Add(zone);
            if (!state.userZones.Contains(zone)) state.userZones.Add(zone);
        }

        // The rooms the list keeps: each chip in the colour of the rooms it lets through.
        void DrawRoomFilters(ProbeSceneRules rules)
        {
            GUILayout.Label(new GUIContent("Show only", "Keep the rooms that need a look; none pressed: every room"), GUILayout.ExpandWidth(false));
            // Short names: the four fit the narrowest pane on one line.
            UiActions.Chip(ref state.filterEmpty, "No probes", "Rooms the calculation took that have no probe", HealthState(ProbeRoomHealth.Empty));
            UiActions.Chip(ref state.filterProblems, "Problems", "Rooms with places outside the probes or with light from behind a wall",
                HealthState(ProbeRoomHealth.Problems));
            UiActions.Chip(ref state.filterNotCalculated, "Not calculated", "Rooms the last calculation did not take", HealthState(ProbeRoomHealth.NotCalculated));
            UiActions.Chip(ref state.onlyReferenceZones, "By hand",
                "Rooms where probes were placed by hand" + (string.IsNullOrEmpty(rules.referenceRoot) ? "" : $" (under {rules.referenceRoot})")
                + ": there the result can be compared with them");
        }

        void DrawRoomClick()
        {
            GUILayout.Label(new GUIContent("Click a name", "What a click on a room's name does"), GUILayout.ExpandWidth(false));
            state.clickSelectsProbes = UiActions.Segments(state.clickSelectsProbes ? 1 : 0, ClickLabels) == 1;
        }

        bool ShownZone(string name) =>
            (string.IsNullOrEmpty(state.zoneFilter) || name.IndexOf(state.zoneFilter, StringComparison.OrdinalIgnoreCase) >= 0)
            && (!state.onlyReferenceZones || zoneReference[name] > 0)
            && PassesRoomFilters(name);

        List<string> Shown(Dictionary<string, Bounds> all) => all.Keys
            .Where(ShownZone)
            .OrderBy(name => name, StringComparer.Ordinal).ToList();

        // One row: the fold arrow of a group, then a tick for the room, or for every room under a group.
        void DrawZoneRow(ProbeZoneNode node, int depth, bool filtered)
        {
            var row = GUILayoutUtility.GetRect(0f, UiTheme.RowHeight, GUILayout.ExpandWidth(true));
            if (UiList.Pressed(RoomKeysName, row)) focusedZoneRow = node.path;
            if (node.path == focusedZoneRow) UiList.Focus(row, zoneRowsFocused);
            float indent = RoomEdge + depth * RoomIndent;
            if (node.children.Count > 0)
                DrawGroupFold(new Rect(row.x + indent, row.y, RoomIndent, row.height), node, filtered);
            var tick = new Rect(row.x + indent + RoomIndent, row.y, Mathf.Max(0f, row.width - indent - RoomIndent), row.height);
            if (node.zone != null && node.children.Count == 0)
            {
                DrawRoomRow(new Rect(row.x + indent, row.y, Mathf.Max(0f, row.width - indent), row.height), node, null);
                return;
            }
            // A room that also holds rooms: the room's own controls, with the tick of the group.
            if (node.zone != null)
            {
                DrawRoomRow(tick, node, box => DrawGroupTick(box, node, false));
                return;
            }
            DrawGroupTick(tick, node, true);
        }

        // A group's arrow; a search unfolds everything it keeps, so the arrow is off meanwhile.
        void DrawGroupFold(Rect arrow, ProbeZoneNode node, bool filtered)
        {
            bool folded = !filtered && state.foldedZoneGroups.Contains(node.path);
            using (new EditorGUI.DisabledScope(filtered))
            {
                bool open = EditorGUI.Foldout(arrow, !folded, GUIContent.none, true);
                if (open != folded)
                    return;
                if (open) state.foldedZoneGroups.Remove(node.path);
                else state.foldedZoneGroups.Add(node.path);
            }
        }

        // A group: ticked when all its rooms are, mixed when some are. Ticking it ticks the rooms the search shows.
        void DrawGroupTick(Rect tick, ProbeZoneNode node, bool withName)
        {
            var under = ProbeZoneTree.ZonesUnder(node);
            int tickedCount = under.Count(state.zones.Contains);
            bool all = tickedCount == under.Count;
            string text = node.zone != null ? $"{node.name} (room, {tickedCount}/{under.Count})" : $"{node.name} ({tickedCount}/{under.Count})";
            EditorGUI.showMixedValue = tickedCount > 0 && !all;
            bool now = withName
                ? EditorGUI.ToggleLeft(tick, new GUIContent(text, node.label), all, EditorStyles.boldLabel)
                : EditorGUI.Toggle(tick, new GUIContent("", $"{tickedCount} of {under.Count} rooms ticked"), all);
            EditorGUI.showMixedValue = false;
            if (now == all)
                return;
            foreach (string zone in under)
                SetTick(zone, now);
        }

        // A room's row: the eye, the tick (the room's own, or drawTick for a room that holds rooms), the name (a click selects its
        // probes, Shift adds) and its numbers; a right click opens the room's menu.
        void DrawRoomRow(Rect row, ProbeZoneNode node, Action<Rect> drawTick)
        {
            string zone = node.zone;
            roomsByPath.TryGetValue(node.path, out var room);
            var eye = new Rect(row.x, row.y, EyeColumn, row.height);
            var tick = new Rect(eye.xMax, row.y, TickColumn, row.height);
            var badge = new Rect(row.xMax - BadgeColumn, row.y, BadgeColumn, row.height);
            var name = new Rect(tick.xMax, row.y, Mathf.Max(0f, badge.x - tick.xMax - RoomEdge), row.height);

            bool hidden = state.hiddenZones.Contains(node.path);
            if (GUI.Button(eye, new GUIContent(EditorGUIUtility.IconContent(hidden ? "scenevis_hidden" : "scenevis_visible").image,
                    hidden ? "Show the room's probes in the Scene view" : "Hide the room's probes in the Scene view"), GUIStyle.none))
                ToggleHidden(node.path);

            if (drawTick != null)
            {
                drawTick(tick);
            }
            else
            {
                bool ticked = state.zones.Contains(zone);
                if (EditorGUI.Toggle(tick, ticked) != ticked)
                    SetTick(zone, !ticked);
            }

            int reference = zoneReference != null && zoneReference.TryGetValue(zone, out int count) ? count : 0;
            // A room whose name another room shares says where it is.
            string where = room != null && !room.Unique && node.label.Length > node.name.Length
                ? node.label.Substring(0, node.label.Length - node.name.Length - 1) : null;
            string label = (where != null ? $"{node.name} · {where}" : node.name) + (reference > 0 ? $" ({reference} by hand)" : "");
            bool marked = markedRooms.Contains(node.path) || room != null && ShowsDraft && RoomSelected(room);
            var e = Event.current;
            string click = state.clickSelectsProbes ? "Click: select its probes; Shift+click: add them" : "Click: tick it for Calculate";
            if (GUI.Button(name, new GUIContent(label, node.label + "\n" + click + "; right click: more"),
                    marked ? EditorStyles.boldLabel : EditorStyles.label))
            {
                if (!state.clickSelectsProbes)
                    ToggleTick(node, drawTick != null);
                else if (room != null)
                    SelectRoom(node.path, room, e.shift);
            }

            DrawRoomBadge(badge, node.path);

            if (e.type == EventType.ContextClick && row.Contains(e.mousePosition) && room != null)
            {
                RoomMenu(node.path, room).ShowAsContext();
                e.Use();
            }
        }

        void DrawRoomBadge(Rect badge, string path)
        {
            var health = HealthOf(path);
            var stat = RoomStats().TryGetValue(path, out var found) ? found : null;
            string text;
            switch (health)
            {
                case ProbeRoomHealth.NotCalculated:
                    text = "not calculated";
                    break;
                case ProbeRoomHealth.Empty:
                    text = "no probes";
                    break;
                default:
                    text = stat.Problems > 0 ? $"{stat.Probes} · ⚠ {stat.Problems}" : $"{stat.Probes}";
                    break;
            }
            UiStatus.Badge(badge, HealthState(health), text, BadgeTooltip(health));
        }

        // A room's health as the state whose colour its numbers and its chip take.
        static UiState HealthState(ProbeRoomHealth health)
        {
            switch (health)
            {
                case ProbeRoomHealth.NotCalculated: return UiState.NotRun;
                case ProbeRoomHealth.Empty: return UiState.Error;
                case ProbeRoomHealth.Problems: return UiState.Warning;
                default: return UiState.Ok;
            }
        }

        static string BadgeTooltip(ProbeRoomHealth health)
        {
            switch (health)
            {
                case ProbeRoomHealth.NotCalculated: return "The last calculation did not take this room";
                case ProbeRoomHealth.Empty: return "The calculation took the room and it has no probe: see the notes of the result";
                case ProbeRoomHealth.Problems: return "Probes, and places outside them or with light from behind a wall";
                default: return "Probes, no problem places";
            }
        }

        List<int> DraftProbesOf(ProbeRoomEntry room) =>
            Enumerable.Range(0, draft.probes.Count).Where(i => room.Holds(draft.probes[i].zone, draft.probes[i].position)).ToList();

        bool RoomSelected(ProbeRoomEntry room) => draftSelection.Count > 0 && draftSelection.Any(index => index < draft.probes.Count
            && room.Holds(draft.probes[index].zone, draft.probes[index].position));

        // The room's probes in what the Scene view shows: the draft's are selected (to delete, pin or move them), the result's
        // marked; both framed.
        void SelectRoom(string path, ProbeRoomEntry room, bool add)
        {
            List<Vector3> points;
            if (ShowsDraft)
            {
                if (!add)
                    draftSelection.Clear();
                var indices = DraftProbesOf(room);
                foreach (int index in indices.Where(index => !draftSelection.Contains(index)))
                    draftSelection.Add(index);
                points = indices.Select(index => draft.probes[index].position).ToList();
            }
            else
            {
                if (!add)
                    markedRooms.Clear();
                markedRooms.Add(path);
                points = result != null
                    ? result.Accepted.Where(candidate => room.Holds(candidate.zone, candidate.position)).Select(candidate => candidate.position).ToList()
                    : new List<Vector3>();
            }
            state.hiddenZones.Remove(path);
            FrameAll(points.Count > 0 ? points : new List<Vector3> { room.Box.min, room.Box.max });
            RequestRepaint?.Invoke();
            SceneView.RepaintAll();
        }

        // The name's click in "Ticks the room" mode: the room's tick, or for a room that holds rooms the group's (every room under it).
        void ToggleTick(ProbeZoneNode node, bool group)
        {
            var ticked = group ? ProbeZoneTree.ZonesUnder(node) : new List<string> { node.zone };
            bool all = ticked.All(state.zones.Contains);
            foreach (string zone in ticked)
                SetTick(zone, !all);
        }

        void ToggleHidden(string path)
        {
            if (!state.hiddenZones.Remove(path))
                state.hiddenZones.Add(path);
            SceneView.RepaintAll();
        }

        const string CalculateOneRoom = "Calculate Only This Room";

        GenericMenu RoomMenu(string path, ProbeRoomEntry room)
        {
            var menu = new GenericMenu();
            string zone = room.Key;
            // Also while a calculation waits between its two parts: a run asked for then would not start. A menu's item has no
            // tooltip: off, it says why behind its name.
            string blocked = Calculating ? RunningReason : ProbeRun.Blocked();
            // A run finds a room by its key: of two rooms of one name, the one clicked.
            if (blocked == null)
                menu.AddItem(new GUIContent(CalculateOneRoom), false, () => Later(() => StartRun(new[] { zone })));
            else
                menu.AddDisabledItem(new GUIContent($"{CalculateOneRoom}  ({blocked.TrimEnd('.')})"));
            if (room.Room != null)
                menu.AddItem(new GUIContent("Select in Hierarchy"), false, () =>
                {
                    Selection.activeGameObject = room.Room.gameObject;
                    EditorGUIUtility.PingObject(room.Room.gameObject);
                });
            else
                menu.AddDisabledItem(new GUIContent("Select in Hierarchy"));
            menu.AddItem(new GUIContent("Select Its Probes"), false, () => SelectRoom(path, room, false));
            menu.AddItem(new GUIContent(state.hiddenZones.Contains(path) ? "Show Its Probes" : "Hide Its Probes"), false, () => ToggleHidden(path));
            int inDraft = draft != null ? DraftProbesOf(room).Count : 0;
            if (inDraft > 0)
                menu.AddItem(new GUIContent($"Remove Its {inDraft} Probes from the Draft"), false, () => RemoveRoomFromDraft(room));
            else
                menu.AddDisabledItem(new GUIContent("Remove Its Probes from the Draft"));
            return menu;
        }

        // Removed, not deleted: a recalculation puts the room's probes back (Delete would keep their places empty).
        void RemoveRoomFromDraft(ProbeRoomEntry room)
        {
            Undo.RecordObject(draft, "Remove a room's probes from the draft");
            int removed = draft.Remove(DraftProbesOf(room));
            draftSelection.Clear();
            SetDraftMessage($"{MeshValidation.Plural(removed, Probe, Probes)} of {room.Key} removed from the draft (Undo brings them back; a recalculation of the room adds "
                + "new ones).", false);
            DraftChanged();
            SceneView.RepaintAll();
        }
    }
}
