// LightProbesFoundRooms.cs — the rooms the geometry of an open ground's result holds, found with no names or areas (ProbeRoomFinder):
// the places Classify read as a room, joined where the player steps and split at doorways. Listed under the result and drawn
// in the Scene view as the outline of each room's floor, with its name and area.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class LightProbesTool
    {
        const string FoundRoomsHelp = "Rooms read from the geometry alone: the places with something seen overhead, walls on most sides and little "
            + "sky, joined where the player steps and split at doorways. Only the open ground just calculated is looked at: the rooms of the "
            + "list are left to their own calculation";
        // What the Scene view shows of the found rooms, and what to do with them.
        const string FoundRoomsSceneHelp = "In the Scene view each found room is the outline of its floor in its own colour (yellow to cyan; a red and "
            + "blue fill under it is the A* graph's gizmo, not Mesh Lab's), with the name of the room of the list it lies in, or New room, and its "
            + "area. It asks nothing by itself. A New room is a covered place no room of the list holds: name its object, Save as Rooms Area, "
            + "or leave it (a stall, a truck's bed) and it stays covered open ground. A room found over several rooms of the list means there "
            + "is no wall between them";
        const string CalculateFoundHelp = "Calculate only the rooms found here that the list does not have, without the open ground: each room in as many "
            + "boxes as its shape takes, and the geometry under no room inside a box is the room's. The result replaces the one on screen; take it into the draft as a room's.";
        // Rooms listed under the result; the rest are counted.
        const int FoundRoomsListed = 12;

        List<ProbeFoundRoom> foundRooms;
        // The result the rooms were found in: another result drops them.
        ProbeRunResult foundRoomsOf;
        bool showFoundRooms = true;
        // The found room picked in the list (-1: none): on the selection's band there, drawn over the others in the Scene view.
        int foundRoomPicked = -1;
        const string FoundRoomKeys = "LightProbes.FoundRooms";
        // The scene's own rooms (zone prefix) when the rooms were found, by key with their boxes, and the one each found room lies in.
        Dictionary<string, Bounds> namedRooms;
        ProbeRoomZoneMatch[] foundRoomZones;
        // Zones whose box holds other zones (a whole level filed as one zone): not matched as rooms.
        List<string> zoneGroups;

        // The rooms of the shown result, or of the player space read for them (Look for Rooms, or Calculate) while that scene is open.
        List<ProbeFoundRoom> FoundRooms => foundRoomsOf != null && (foundRoomsOf == result || FoundInSpace) ? foundRooms : null;

        // The rooms were found in the player space read for them, not in a calculation's result.
        bool FoundInSpace => foundRoomsOf != null && foundRoomsOf == spaceRead && spaceReadScene == SceneManager.GetActiveScene();

        const string FindAutomaticallyHelp = "Read the whole scene's geometry (where the player walks, what has a ceiling and walls) "
            + "and split its covered places into rooms at thin walls, doorways and storeys, as Calculate does with Rooms from the geometry on; then each "
            + "room is named by the room of the list it lies in, so the list is checked against the geometry and the rooms it does not have stand out as "
            + "New rooms. The areas, streets and scope do not limit it. Save as Rooms Area keeps the new ones";
        const string SaveFoundHelp = "Keep the new rooms as one Rooms area, each room in as many boxes as its shape takes: the open ground gets no probe "
            + "in them. Saved again, the area of that name is replaced; when you changed it by hand, you are asked first";
        const string FoundAreaName = "Found rooms", EditedAreaName = FoundAreaName + " (edited)";

        string FindBlockedBy => Calculating ? "A calculation is running: wait for its end, or cancel it." : JobBlockedBy;

        // The Areas step's classification: the rooms found in the geometry, whatever is or is not calculated yet.
        void DrawAutomaticAreas() => DrawFoundRooms(true);

        void DrawFoundRooms() => DrawFoundRooms(false);

        void DrawFoundRooms(bool automatic)
        {
            var rooms = FoundRooms;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (automatic)
                {
                    if (UiActions.Button(rooms == null || !FoundInSpace ? "Look for Rooms" : "Look Again", FindAutomaticallyHelp, UiRole.Check, FindBlockedBy,
                            GUILayout.ExpandWidth(false)))
                        Later(FindRoomsAutomatically);
                }
                else if (UiActions.Button(rooms == null ? "Look for Rooms" : "Look Again", FoundRoomsHelp, UiRole.Check, JobBlockedBy, GUILayout.ExpandWidth(false)))
                    Later(() => FindRooms(result));
                if (rooms != null && rooms.Count > 0
                    && UiActions.Button("Calculate These Rooms", CalculateFoundHelp, UiRole.Neutral, FindBlockedBy ?? volumeProblem, GUILayout.ExpandWidth(false)))
                    Later(StartFoundRoomsRun);
                if (automatic && rooms != null && rooms.Count > 0
                    && UiActions.Button("Save as Rooms Area", SaveFoundHelp, UiRole.Apply, null, GUILayout.ExpandWidth(false)))
                    Later(SaveFoundRoomsArea);
                GUILayout.FlexibleSpace();
                if (rooms != null && UiActions.Chip(ref showFoundRooms, "Show", "Draw the outline of each room's floor in the Scene view, with its name and area"))
                    SceneView.RepaintAll();
            }
            if (rooms == null)
                return;
            if (rooms.Count == 0)
            {
                UiStatus.Line(UiState.Ok, "No rooms: no covered place with walls outside the rooms of the list.");
                return;
            }
            UiStatus.Line(UiState.Ok, $"{MeshValidation.Plural(rooms.Count, "room", "rooms")}, {UiNumber.Of(rooms.Sum(room => room.Area), "0")} m² in all.", FoundRoomsSceneHelp);
            DrawZoneSummary(rooms);
            if (foundRoomPicked >= rooms.Count)
                foundRoomPicked = -1;
            bool focused = EditorWindow.focusedWindow is UvToolHub;
            int listed = Mathf.Min(rooms.Count, Mathf.Max(FoundRoomsListed, foundRoomPicked + 1));
            for (int i = 0; i < listed; i++)
            {
                var room = rooms[i];
                using (UiList.Row(i == foundRoomPicked, focused))
                {
                    UiStatus.Swatch(ProbePalette.FoundRoom(i), "", "The outline of the room's floor in the Scene view is in this colour");
                    var words = new GUIContent($"{FoundRoomTitle(i)}: {UiNumber.Of(room.Area, "0")} m², floor at {UiNumber.Of(room.Box.min.y + new ProbeRoomFinderSettings().WallMargin, "0.0")} m",
                        "Pick the room: it is drawn over the others in the Scene view, the rest faint");
                    if (GUILayout.Button(words, EditorStyles.label, GUILayout.ExpandWidth(true)))
                    {
                        UiKeys.Claim(FoundRoomKeys);
                        PickFoundRoom(i == foundRoomPicked ? -1 : i, false);
                    }
                    if (UiActions.Row("Frame", "Pick the room and frame it in the Scene view", UiTheme.RowButtonWidth))
                    {
                        UiKeys.Claim(FoundRoomKeys);
                        PickFoundRoom(i, true);
                    }
                }
            }
            if (rooms.Count > listed)
                UiStatus.Note($"and {rooms.Count - listed} more, largest first.");
            FoundRoomListKeys(rooms.Count);
        }

        // A room picked (or none): the Scene view draws it over the others; frame: and shows it.
        void PickFoundRoom(int index, bool frame)
        {
            foundRoomPicked = index;
            var rooms = FoundRooms;
            if (frame && rooms != null && index >= 0 && index < rooms.Count)
            {
                var whole = rooms[index].Box;
                if (SceneView.lastActiveSceneView != null)
                    SceneView.lastActiveSceneView.Frame(whole, false);
            }
            SceneView.RepaintAll();
            Repaint();
        }

        // Up / Down pick the room above or below, F frames the picked one.
        // count: every room, the rows past the listed ones shown as the pick reaches them.
        void FoundRoomListKeys(int count)
        {
            var key = UiKeys.Read(FoundRoomKeys);
            if (key == UiKey.Frame && foundRoomPicked >= 0)
            {
                UiKeys.Use(FoundRoomKeys);
                Later(() => PickFoundRoom(foundRoomPicked, true));
            }
            else if (key == UiKey.Up || key == UiKey.Down)
            {
                UiKeys.Use(FoundRoomKeys);
                int next = foundRoomPicked < 0 ? 0 : foundRoomPicked + (key == UiKey.Up ? -1 : 1);
                PickFoundRoom(Mathf.Clamp(next, 0, Mathf.Max(0, count - 1)), false);
            }
        }

        // A new result, or none: the rooms of the old one go, and with them the hold on its geometry. Rooms found in the player
        // space read stay: no calculation's result replaces the read they were found in.
        void ForgetFoundRooms()
        {
            if (foundRoomsOf != null && foundRoomsOf == spaceRead)
                return;
            ForgetFoundRoomsNow();
        }

        void ForgetFoundRoomsNow()
        {
            foundRooms = null;
            foundRoomsOf = null;
            foundRoomPicked = -1;
            namedRooms = null;
            foundRoomZones = null;
            zoneGroups = null;
        }

        // The name a room is calculated and kept under.
        static string FoundRoomName(int index) => $"Found room {index + 1}";

        // A found room's name in a calculation beside the scene's rooms: never one of their names (taken), which would hand the
        // run the scene room's box and geometry in place of the found room's shape.
        internal static string FoundRoomName(int index, ICollection<string> taken)
        {
            string name = FoundRoomName(index);
            if (taken == null)
                return name;
            int again = 2;
            while (taken.Contains(name))
            {
                name = $"{FoundRoomName(index)} ({again})";
                again++;
            }
            return name;
        }

        // The name it is shown under: the scene's room it lies in (and how many more it reaches into), or New room.
        string FoundRoomTitle(int index)
        {
            var match = foundRoomZones != null && index < foundRoomZones.Length ? foundRoomZones[index] : default;
            if (match.zone == null)
                return namedRooms != null && namedRooms.Count > 0 ? $"New room {index + 1}" : FoundRoomName(index);
            return match.zones > 1 && match.share < .9f ? $"{match.zone} +{match.zones - 1}" : match.zone;
        }

        // The names Scene Rules give the rooms, in brackets after the words; nothing while no Room Name Prefix is set.
        internal static string ByPrefix(string prefix) => string.IsNullOrEmpty(prefix) ? "" : $" ({prefix}*)";

        // How the found rooms stand to the scene's own (zones): how many lie in one, how many in none, which hold no room found.
        void DrawZoneSummary(List<ProbeFoundRoom> rooms)
        {
            if (namedRooms == null || foundRoomZones == null)
                return;
            if (namedRooms.Count == 0)
            {
                UiStatus.Line(UiState.Warning, $"The scene has no named room{ByPrefix(ProjectRules.zonePrefix)}: every room here is new.");
                return;
            }
            var held = new HashSet<string>(foundRoomZones.Where(match => match.keys != null).SelectMany(match => match.keys));
            int inZones = foundRoomZones.Count(match => match.zone != null), over = foundRoomZones.Count(match => match.zone != null && match.zones > 1 && match.share < .9f);
            int fresh = rooms.Count - inZones;
            UiStatus.Line(UiState.Ok, $"In named rooms{ByPrefix(ProjectRules.zonePrefix)}: {inZones} found in {held.Count} of {namedRooms.Count - (zoneGroups?.Count ?? 0)}"
                + (over > 0 ? $", {over} of them over several." : "."),
                "Found over several named rooms: no wall stands between those (an open doorway, a stair between floors), or one's box reaches over another's");
            if (fresh > 0)
                UiStatus.Line(UiState.Warning, $"New rooms, in no named room: {fresh}, {UiNumber.Of(rooms.Where((room, i) => foundRoomZones[i].zone == null).Sum(room => room.Area), "0")} m².",
                    "Covered places with walls no named room holds: a room without a name yet, or a stall, a truck, a deep arcade");
            if (zoneGroups != null && zoneGroups.Count > 0)
                UiStatus.Note($"Taken as groups, not rooms (their box holds other named rooms): {string.Join(", ", zoneGroups)}.");
            var empty = namedRooms.Keys.Where(key => !held.Contains(key) && (zoneGroups == null || !zoneGroups.Contains(key))).OrderBy(key => key, System.StringComparer.Ordinal).ToList();
            if (empty.Count > 0)
                UiStatus.Note($"Named rooms the geometry does not show: {string.Join(", ", empty.Take(8))}{(empty.Count > 8 ? $" and {empty.Count - 8} more" : "")}. "
                    + "Open to the sky, closed to the player, or too small.");
        }

        // The open ground a result read: an open space's, or the one calculated after the rooms.
        static ProbeOutdoorSurface SurfaceOf(ProbeRunResult of) => (of?.Outdoor ?? of?.OpenSpace?.Outdoor)?.Surface;

        // The scene's player space read with no rooms named (ProbeRun.PlayerSpace): where the player can be and what kind of place each
        // is. Kept apart from the result: it holds no probe, so it is never shown, taken or saved as a placement; only its rooms are.
        ProbeRunResult spaceRead;
        Scene spaceReadScene;

        void ForgetSpaceRead()
        {
            if (foundRoomsOf != null && foundRoomsOf == spaceRead)
                ForgetFoundRoomsNow();
            spaceRead = null;
        }

        // A read of its own over the whole scene with no rooms named, whatever areas, streets or scope the tab holds (an Open
        // Space result of the tab's own scope leaves out the rooms it names); its rooms found as soon as it ends. Read again
        // each time: the scene may have changed since.
        void FindRoomsAutomatically() => StartSpaceRun();

        // The player space read for Look for Rooms or for Calculate: the rooms are found in it, the result on screen is left as it was.
        // Read as Calculate's first part, the rooms found are matched with the calculation's own zones and the calculation
        // starts with those no name holds (CalculateWithFoundRooms); a read that fails or is cancelled starts nothing.
        void SpaceOutcome(Scene scene, ProbeRunResult value, double seconds, bool cancelled, string error)
        {
            bool calculate = calculateAfterSpace;
            calculateAfterSpace = false;
            // Changed during the read, also one that failed: nothing of it is kept and no calculation starts from it.
            if (spaceChangedInRead && !(error == null && cancelled))
            {
                ForgetSpaceRead();
                SetStatus("The scene changed while where the player can be was read: nothing is kept. " + (calculate ? "Calculate again." : "Look for the rooms again."), false);
            }
            else if (error == null && cancelled)
                SetStatus("Cancelled.", false);
            else if (error != null || value == null || SurfaceOf(value) == null)
            {
                string why = error ?? "the read of where the player can be gave nothing to look for rooms in";
                if (calculate)
                    CalculateWithoutFoundRooms(scene, why);
                else
                    SetStatus(error != null ? "Rooms: " + error : "The read of where the player can be gave nothing to look for rooms in.", error != null);
            }
            else
            {
                ForgetSpaceRead();
                spaceRead = value;
                spaceReadScene = scene;
                if (calculate)
                {
                    SetStatus($"Where the player can be: read in {UiNumber.Of(seconds, "0.0")} s. Now the rooms the list does not have are looked for, then all are calculated.", false);
                    var calculated = calculatedRooms;
                    calculateWaits = true;
                    Later(() => FindRoomsThenCalculate(calculated));
                }
                else
                {
                    SetStatus($"Where the player can be: read in {UiNumber.Of(seconds, "0.0")} s. Now the rooms are looked for in it. No probe was placed.", false);
                    state.step = (int)Step.Areas;
                    calculateWaits = true;
                    Later(() => FindRoomsThenCalculate(null));
                }
            }
            RequestRepaint?.Invoke();
            SceneView.RepaintAll();
        }

        // The second part of Calculate, and of Look for Rooms (calculated null: nothing is calculated after it), a job in the
        // strip. Another tab may have started its own while the first part ran: this one waits for the end of that one, looking
        // again every editor update, until its Cancel or the window's end.
        void FindRoomsThenCalculate(Dictionary<string, Bounds> calculated)
        {
            if (!calculateWaits)
                return;
            if (spaceRead != null && JobBlockedBy != null)
            {
                Later(() => FindRoomsThenCalculate(calculated));
                return;
            }
            calculateWaits = false;
            RequestRepaint?.Invoke();
            if (calculated == null)
            {
                // An edit of the scene drops the read, another scene has other rooms to match them with.
                if (spaceRead != null && spaceReadScene == SceneManager.GetActiveScene())
                    FindRooms(spaceRead);
                else
                    SetStatus("The scene changed before the rooms could be looked for: look for them again.", false);
                return;
            }
            if (spaceRead == null)
            {
                SetStatus(ChangedBeforeStart, false);
                return;
            }
            var scene = spaceReadScene;
            FindRooms(spaceRead, calculated, CalculateWithFoundRooms, why => CalculateWithoutFoundRooms(scene, why));
        }

        // Finding rooms is Calculate's own help, not its condition: a scene where the read of where the player can be fails
        // (no ground the player's colliders give) or finds nothing still has its named rooms calculated, as without the read.
        void CalculateWithoutFoundRooms(Scene scene, string why)
        {
            if (scene != SceneManager.GetActiveScene())
            {
                SetStatus(ChangedBeforeStart, false);
                return;
            }
            UvtLog.Warn("Light probes: no rooms found to calculate (" + why + "); the named rooms are calculated without them.");
            Later(() => WithRoomsRead(scene, () => StartCalculationWith(null)));
        }

        // The found rooms as one Rooms area, a room in as many boxes as its shape takes, replacing the area saved before under that name.
        void SaveFoundRoomsArea()
        {
            var rooms = FoundRooms;
            if (rooms == null || rooms.Count == 0)
                return;
            if (!AskOfEditedFoundArea())
                return;
            // The zones and the areas read in steps first: which rooms the zones hold is never asked of a scene read at once.
            RefreshBeforeRun(SaveFoundRoomsAreaNow);
        }

        static bool IsFoundArea(ProbeArea area) => area.kind == ProbeAreaKind.Rooms && area.name == FoundAreaName;

        // The save takes the place of the area it made before. One the user has changed since holds their work: asked first, and
        // kept beside the new one under another name when they say so. False: nothing is to be saved.
        bool AskOfEditedFoundArea()
        {
            var edited = Areas().areas.Where(area => IsFoundArea(area) && !area.IsAsMade).ToList();
            if (edited.Count == 0)
                return true;
            int answer = UiDialogs.Choose("Save as Rooms Area",
                $"The rooms found now take the place of the area \"{FoundAreaName}\", and that area may hold changes you made by hand. "
                    + $"Keep Both leaves it in the list as \"{EditedAreaName}\".",
                "Replace", "Cancel", "Keep Both");
            const int cancel = 1, keepBoth = 2;
            if (answer == cancel)
                return false;
            if (answer == keepBoth)
            {
                foreach (var area in edited)
                    area.name = EditedAreaName;
                AreasChanged("Rename the edited found rooms' area");
            }
            return true;
        }

        void SaveFoundRoomsAreaNow()
        {
            var rooms = FoundRooms;
            if (closed || rooms == null || rooms.Count == 0)
                return;
            // Only the rooms the scene's zones do not hold already: a zone's room kept again would be calculated twice.
            var fresh = UnnamedFoundRooms(false);
            // By the zones the rooms were just named beside: the change of the areas below forgets them, and asking again here
            // would read the whole scene at once.
            List<(bool inZone, bool kept)> saved = null;
            if (fresh.Count > 0)
            {
                var names = Zones().Keys;
                var kept = new HashSet<string>(fresh.Select(piece => piece.room));
                saved = foundRoomZones.Select((match, i) => (match.zone != null, kept.Contains(FoundRoomName(i, names)))).ToList();
            }
            var set = Areas();
            // The area kept before goes in either case: rooms the zones have taken since must not stay in it.
            int removed = set.areas.RemoveAll(IsFoundArea);
            if (fresh.Count == 0)
            {
                if (removed > 0)
                {
                    ChooseArea(-1);
                    AreasChanged("Remove the found rooms' area");
                }
                SetStatus("Every room found is already in the list: no area kept"
                    + (removed > 0 ? $", the area \"{FoundAreaName}\" kept before removed." : "."), false);
                return;
            }
            var made = new ProbeArea
            {
                kind = ProbeAreaKind.Rooms,
                name = FoundAreaName,
                // Each room in its shape: an L-shaped room's boxes do not reach over its neighbour.
                boxes = fresh.Select(piece => new ProbeAreaBox { center = piece.box.center, size = piece.box.size, yaw = piece.box.yaw }).ToList(),
            };
            made.RememberAsMade();
            set.areas.Add(made);
            ChooseArea(set.areas.Count - 1);
            AreasChanged("Save the found rooms as an area");
            SetStatus(SavedRoomsWords(saved, fresh.Count), false);
        }

        // What Save as Rooms Area kept, in the numbers the list of found rooms has (In named rooms, New rooms): each found room by
        // whether a zone names it and whether any of it is kept.
        internal static string SavedRoomsWords(IReadOnlyList<(bool inZone, bool kept)> rooms, int boxes)
        {
            int kept = rooms.Count(room => room.kept), parts = rooms.Count(room => room.kept && room.inZone);
            int inZones = rooms.Count(room => !room.kept && room.inZone), held = rooms.Count(room => !room.kept && !room.inZone);
            string text = $"{MeshValidation.Plural(kept, "room", "rooms")} kept as the area \"{FoundAreaName}\" in {MeshValidation.Plural(boxes, "box", "boxes")}";
            if (parts > 0)
                text += $", {parts} of them the part of a room outside its named room";
            if (inZones + held > 0)
                text += $"; left out: {inZones} already in the list";
            // A group zone's or a structure room's box holds it: the geometry there is that room's already.
            if (held > 0)
                text += $", {MeshValidation.Plural(held, "new room", "new rooms")} in the box of a group, or of a room your areas or the hierarchy name";
            return text + ".";
        }

        // ProbeSceneCapture.Zones in the short steps of a job's sliced stage: the zones' boxes, then their keys.
        static IEnumerator<float> NamedZonesSteps(Scene scene, ProbeSceneRules rules, System.Action<Dictionary<string, Bounds>> take)
        {
            List<(Transform zone, Bounds bounds)> boxes = null;
            List<Transform> objects = null;
            using (var steps = ProbeSceneCapture.ZoneBoxesSteps(scene, rules, read => boxes = read))
            {
                while (steps.MoveNext())
                    yield return .5f * steps.Current;
            }
            using (var steps = ProbeZoneKeys.ZoneObjectsSteps(scene, rules, read => objects = read))
            {
                while (steps.MoveNext())
                    yield return .5f + .5f * steps.Current;
            }
            yield return 1f;
            UiJob.Doing("the rooms' keys");
            // An object destroyed during the later steps is no room, nor one the second walk no longer read as a room.
            objects.RemoveAll(zone => zone == null);
            var rooms = new HashSet<Transform>(objects);
            var keyed = rules.WithZoneKeys(ProbeZoneKeys.Of(objects));
            var zones = new Dictionary<string, Bounds>();
            foreach (var (zone, bounds) in boxes)
                if (zone != null && rooms.Contains(zone))
                    zones[keyed.KeyOf(zone)] = bounds;
            take(zones);
        }

        // The finder over the places of a result or of the player space read, on a worker, the places read out of the surface there too.
        // matchWith: the rooms they are matched with (null: the scene's zones by its names alone); then: called once they are found,
        // for a calculation that waits for them; failed: called instead, with the reason, when they could not be looked for.
        void FindRooms(ProbeRunResult of, Dictionary<string, Bounds> matchWith = null, System.Action then = null, System.Action<string> failed = null)
        {
            var surface = SurfaceOf(of);
            if (closed || surface == null)
                return;
            float column = surface.ColumnSize;
            List<ProbeFoundRoom> found = null;
            var named = matchWith;
            ProbeRoomZoneMatch[] matches = null;
            var groups = new List<string>();
            var job = new UiJob(ToolName);
            // The scene's zones are read on the main thread (scene objects), a few hundred objects a step: the walk over a
            // level's transforms at once held the editor half a second.
            if (named == null)
            {
                var scene = SceneManager.GetActiveScene();
                var rules = ProjectRules;
                job.InSlices("Rooms: the scene's named rooms", () => NamedZonesSteps(scene, rules, read => named = read));
            }
            job.OnWorker("Rooms: joined and split at doorways", worker =>
                {
                    worker.Report(-1f, "the places read as inside");
                    var cells = surface.RoomCells(out var origin);
                    worker.ThrowIfCancelled();
                    found = ProbeRoomFinder.Find(cells, column, origin, new ProbeRoomFinderSettings(), worker.Token);
                    found.Sort((a, b) => b.Area.CompareTo(a.Area));
                    matches = ProbeRoomFinder.MatchZones(found, cells, column, origin, named, groups);
                }, stallSeconds: 0) // reads its token but gives no sign of life yet: no stall limit until it does
                .Then((outcome, error) =>
                {
                    if (outcome == UiJobOutcome.Failed && failed != null)
                        failed(error.Message);
                    else if (outcome == UiJobOutcome.Failed)
                        SetStatus("Rooms: " + error.Message, true);
                    // Said, or the status would go on promising the rooms, and with them a calculation that does not come.
                    else if (outcome == UiJobOutcome.Cancelled)
                        SetStatus("Cancelled.", false);
                    // A result or a player space read replaced meanwhile: its rooms are not the shown one's.
                    if (outcome != UiJobOutcome.Done || found == null || (of != result && of != spaceRead))
                    {
                        // The calculation that waited for them does not come: said, or the status would go on promising it.
                        if (outcome == UiJobOutcome.Done && then != null)
                            SetStatus(ChangedBeforeStart, false);
                        return;
                    }
                    foundRooms = found;
                    // A pick is a place in the old list: another room may stand there now.
                    foundRoomPicked = -1;
                    foundRoomsOf = of;
                    namedRooms = named;
                    foundRoomZones = matches;
                    zoneGroups = groups;
                    showFoundRooms = true;
                    SceneView.RepaintAll();
                    Repaint();
                    if (then != null)
                        Later(() => then());
                });
            if (Run(job))
                return;
            if (failed != null)
                failed(JobBlockedBy ?? "another job is running");
            else
                SetStatus(JobBlockedBy ?? "The rooms could not be looked for now.", true);
        }

        // The found rooms calculated as rooms, each by the boxes of its shape (ProbeRun's boxRooms): the open space's result gives
        // way to theirs.
        void StartFoundRoomsRun()
        {
            var rooms = FoundRooms;
            if (rooms == null || rooms.Count == 0)
                return;
            // Only the rooms the scene's zones do not hold already (each zone is its own room to calculate), asked once the zones
            // and the areas are read in steps.
            // Rooms found with no rooms named are calculated the same way: the scene's named rooms do not keep their geometry.
            StartBoxRoomsRun(() => UnnamedFoundRooms(false), FoundInSpace ? ProjectRules.WithoutRooms() : null,
                "Every room found is already in the list: tick it to calculate it.");
        }

        static GUIStyle foundRoomLabel;
        static GUIStyle FoundRoomLabel => foundRoomLabel ??= new GUIStyle(EditorStyles.helpBox) { fontSize = 11, richText = false };

        // Each room as the outline of its floor, thick, in a colour of its own (none red or blue, which the A* graph's gizmo
        // and the problem marks use), and its name and area over its largest piece's floor: not the box around it, which may
        // reach over a neighbour, and nothing at the ceiling, which under a tent's or a ruin's roof hangs in the air in pieces.
        void DrawFoundRoomsScene()
        {
            var rooms = FoundRooms;
            if (rooms == null || !showFoundRooms || Event.current.type != EventType.Repaint)
                return;
            var lift = new Vector3(0f, ProbeRoomFinder.OutlineLift, 0f);
            // The picked room last, over the others, which stay faint while one is picked.
            bool anyPicked = foundRoomPicked >= 0 && foundRoomPicked < rooms.Count;
            var order = Enumerable.Range(0, rooms.Count).Where(i => i != foundRoomPicked).ToList();
            if (anyPicked)
                order.Add(foundRoomPicked);
            foreach (int i in order)
            {
                var room = rooms[i];
                bool picked = i == foundRoomPicked;
                var color = ProbePalette.FoundRoom(i);
                if (anyPicked && !picked)
                    color.a *= .25f;
                // The floor under its pieces, faint: where the room is, also from above.
                foreach (var box in room.Boxes)
                {
                    float y = box.center.y - box.size.y * .5f + new ProbeRoomFinderSettings().WallMargin + lift.y;
                    Handles.DrawSolidRectangleWithOutline(box.Footprint(y), ProbePalette.FoundRoomFloor(color, picked), Color.clear);
                }
                Handles.color = color;
                for (int p = 0; p + 1 < room.Outline.Length; p += 2)
                    Handles.DrawLine(room.Outline[p], room.Outline[p + 1], picked ? 6f : 3f);
                // The picked room's boxes as wire boxes: its volume, from its floor to its ceiling.
                if (picked)
                    foreach (var box in room.Boxes)
                        using (new Handles.DrawingScope(color, box.Matrix))
                            Handles.DrawWireCube(Vector3.zero, box.size);
                if (anyPicked && !picked)
                    continue;
                var labelled = room.Boxes.Count > 0 ? room.Boxes.OrderByDescending(box => box.size.x * box.size.z).First() : room.Box;
                var at = new Vector3(labelled.center.x, labelled.center.y - labelled.size.y * .5f + new ProbeRoomFinderSettings().WallMargin + 1f, labelled.center.z);
                Handles.Label(at, $"{FoundRoomTitle(i)} · {UiNumber.Of(room.Area, "0")} m²", FoundRoomLabel);
            }
        }
    }
}
