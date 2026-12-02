// LightProbesRooms.cs — the room list of the Light Probes tab as a working view: each room says how many probes it has in what
// the Scene view shows and how many problem places, a click selects its probes, the eye hides them in the Scene view, filters
// keep the rooms that need a look, and a right click calculates, selects or clears one room. A room is the object in the
// Hierarchy, not its name: two buildings may each hold a room of one name.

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
        // The rooms by their path in the room tree (ProbeZoneNode.path), from the last reading of the room list.
        Dictionary<string, ProbeRoomEntry> roomsByPath = new Dictionary<string, ProbeRoomEntry>();
        // Rooms whose result probes are marked in the Scene view after a click (the result has no multi-selection of its own).
        readonly HashSet<string> markedRooms = new HashSet<string>();
        Dictionary<string, ProbeRoomStat> roomStats;
        (object draft, int draftVersion, object result, object problems, object draftProblems) roomStatsKey;

        static readonly Color[] HealthColors =
        {
            new Color(.6f, .6f, .6f), // not calculated
            new Color(1f, .45f, .35f), // empty
            new Color(1f, .7f, .2f), // problems
            new Color(.35f, .85f, .45f), // fine
        };

        void ReadRooms(List<(Transform zone, Bounds bounds)> boxes, List<IReadOnlyList<(string name, string identity)>> chains, List<string> keys)
        {
            var entries = new List<(string path, Transform room, Bounds box, string key)>();
            for (int i = 0; i < boxes.Count; i++)
                entries.Add((string.Join("/", chains[i].Select(part => ProbeZoneTree.Escape(part.identity))), boxes[i].zone, boxes[i].bounds, keys[i]));
            roomsByPath = ProbeRoomEntry.Index(entries);
            roomStats = null;
            reboundDraft = null;
        }

        // A tick saved before rooms had keys names a room: it ticked every room of that name, and so it ticks each of them.
        internal static void RebindTicks(List<string> ticks, ICollection<string> keys)
        {
            for (int i = ticks.Count - 1; i >= 0; i--)
            {
                string ticked = ticks[i];
                if (keys.Contains(ticked))
                    continue;
                string name = ProbeZoneKeys.NameOf(ticked);
                var named = keys.Where(key => ProbeZoneKeys.NameOf(key) == name).OrderBy(key => key, StringComparer.Ordinal).ToList();
                if (named.Count == 0)
                    continue;
                ticks.RemoveAt(i);
                foreach (string key in named.Where(key => !ticks.Contains(key)))
                    ticks.Add(key);
            }
        }

        // The draft and room list the draft's rooms were last filed against (RebindDraftRooms).
        (ProbeDraft draft, Dictionary<string, ProbeRoomEntry> rooms)? reboundDraft;
        readonly HashSet<ProbeDraft> toldUndecided = new HashSet<ProbeDraft>();

        // Files the draft's probes under the rooms' keys once per draft and room list: a draft of an earlier version names its
        // rooms, and a renamed building changes its rooms' keys. The file is copied aside before the first change.
        void RebindDraftRooms()
        {
            if (draft == null || zones == null || zonesScene != SceneManager.GetActiveScene())
                return;
            if (reboundDraft.HasValue && reboundDraft.Value.draft == draft && reboundDraft.Value.rooms == roomsByPath)
                return;
            reboundDraft = (draft, roomsByPath);
            var rooms = roomsByPath.Values.Select(room => (room.Key, room.Box)).ToList();
            if (!ProbeDraft.NeedsRebind(draft.probes, rooms))
                return;
            string copy = draft.KeepCopy(".before-room-keys");
            Undo.RecordObject(draft, "File the draft's probes under their rooms");
            int changed = draft.RebindZones(rooms, out int undecided);
            if (changed > 0)
                DraftChanged();
            var message = new List<string>();
            if (changed > 0)
                message.Add($"{MeshValidation.Plural(changed, Probe, Probes)} of the draft filed under their rooms by place"
                    + (copy != null ? $" (the draft before: {copy})" : ""));
            // The probes left undecided are told once per draft, not at every reading of the room list.
            if (undecided > 0 && toldUndecided.Add(draft))
                message.Add($"{MeshValidation.Plural(undecided, Probe, Probes)} stand between rooms of one name or under a room the scene does not have: "
                    + "they keep their room's name and count in the room whose box holds them");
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

        void DrawRoomFilters()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("Click a name", GUILayout.Width(74f));
                if (GUILayout.Toggle(!state.clickSelectsProbes, new GUIContent("Ticks the room", "A click on a room's name ticks it for Calculate, like its tick"),
                        EditorStyles.miniButtonLeft))
                    state.clickSelectsProbes = false;
                if (GUILayout.Toggle(state.clickSelectsProbes, new GUIContent("Selects its probes", "A click on a room's name selects its probes in the draft (or marks "
                        + "them in the result) and frames them; Shift+click adds the room. The tick still ticks it for Calculate."), EditorStyles.miniButtonRight))
                    state.clickSelectsProbes = true;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("Show only", GUILayout.Width(64f));
                state.filterEmpty = GUILayout.Toggle(state.filterEmpty, new GUIContent("Without probes", "Rooms the calculation took that have no probe"), EditorStyles.miniButtonLeft);
                state.filterProblems = GUILayout.Toggle(state.filterProblems, new GUIContent("With problems", "Rooms with places outside the probes or with light from behind a wall"),
                    EditorStyles.miniButtonMid);
                state.filterNotCalculated = GUILayout.Toggle(state.filterNotCalculated, new GUIContent("Not calculated", "Rooms the last calculation did not take"),
                    EditorStyles.miniButtonRight);
            }
        }

        // A room's row: the eye, the tick (the room's own, or drawTick for a room that holds rooms), the name (a click selects its
        // probes, Shift adds) and its numbers; a right click opens the room's menu.
        void DrawRoomRow(Rect row, ProbeZoneNode node, Action<Rect> drawTick)
        {
            string zone = node.zone;
            roomsByPath.TryGetValue(node.path, out var room);
            var eye = new Rect(row.x, row.y, 18f, row.height);
            var tick = new Rect(eye.xMax, row.y, 18f, row.height);
            var badge = new Rect(row.xMax - 92f, row.y, 92f, row.height);
            var name = new Rect(tick.xMax, row.y, Mathf.Max(0f, badge.x - tick.xMax - 4f), row.height);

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
                {
                    if (ticked) state.zones.Remove(zone);
                    else state.zones.Add(zone);
                }
            }

            int reference = zoneReference != null && zoneReference.TryGetValue(zone, out int count) ? count : 0;
            // A room whose name another room shares says where it is.
            string where = room != null && !room.Unique && room.Key.Contains("/") ? room.Key.Substring(0, room.Key.LastIndexOf('/')) : null;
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
            var color = GUI.contentColor;
            GUI.contentColor = HealthColors[(int)health];
            GUI.Label(badge, new GUIContent(text, BadgeTooltip(health)), EditorStyles.miniLabel);
            GUI.contentColor = color;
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
            {
                if (all) state.zones.Remove(zone);
                else if (!state.zones.Contains(zone)) state.zones.Add(zone);
            }
        }

        void ToggleHidden(string path)
        {
            if (!state.hiddenZones.Remove(path))
                state.hiddenZones.Add(path);
            SceneView.RepaintAll();
        }

        GenericMenu RoomMenu(string path, ProbeRoomEntry room)
        {
            var menu = new GenericMenu();
            string zone = room.Key;
            bool canRun = run == null && ProbeRun.Blocked() == null;
            // A run finds a room by its key: of two rooms of one name, the one clicked.
            if (canRun)
                menu.AddItem(new GUIContent("Calculate Only This Room"), false, () => Later(() => StartRun(new[] { zone })));
            else
                menu.AddDisabledItem(new GUIContent("Calculate Only This Room"));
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
