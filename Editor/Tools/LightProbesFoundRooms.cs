// LightProbesFoundRooms.cs — the rooms an Open Space result's geometry holds, found with no names or areas (ProbeRoomFinder):
// the places Classify read as a room, joined where the player steps and split at doorways. Listed under the result and drawn
// in the Scene view as boxes.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class LightProbesTool
    {
        const string FoundRoomsHelp = "Rooms read from the geometry alone, with no zone prefix and no areas: the places with a ceiling, walls on most "
            + "sides and little sky, joined where the player steps and split at doorways. Only the open space's places are looked at: rooms the "
            + "scene already names are left to their own calculation";
        const string CalculateFoundHelp = "Calculate the rooms found here as the Rooms step calculates the scene's rooms: each room is its box, and the "
            + "geometry under no room inside a box is the room's. The result replaces the open space's; take it into the draft as a room's.";
        // Rooms listed under the result; the rest are counted.
        const int FoundRoomsListed = 12;

        List<ProbeFoundRoom> foundRooms;
        // The result the rooms were found in: another result drops them.
        ProbeRunResult foundRoomsOf;
        bool showFoundRooms = true;

        List<ProbeFoundRoom> FoundRooms => foundRoomsOf == result ? foundRooms : null;

        const string FindAutomaticallyHelp = "Classify the whole scene with no zone prefix and no areas: its open space is read first, with no room "
            + "named (where the player walks, what has a ceiling and walls), then its places are split into rooms at thin walls, doorways and "
            + "storeys. The tab's areas, streets and scope do not limit it. Save as Rooms Area keeps them in the list above";
        const string SaveFoundHelp = "Keep the found rooms as one Rooms area, a box per room: the open space puts no probe in them. Saved again, the "
            + "area of that name is replaced";
        const string FoundAreaName = "Found rooms";

        // Open Space first when there is no result of it, the rooms found as soon as it ends (SetRunOutcome).
        bool findRoomsWhenDone;

        string FindBlockedBy => run != null ? "A calculation is running: the rooms are found when it ends." : JobBlockedBy;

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
                    if (UiActions.Button(rooms == null ? "Find Rooms Automatically" : "Find Again", FindAutomaticallyHelp, UiRole.Check, FindBlockedBy,
                            GUILayout.ExpandWidth(false)))
                        Later(FindRoomsAutomatically);
                }
                else if (UiActions.Button(rooms == null ? "Find Rooms" : "Find Again", FoundRoomsHelp, UiRole.Check, JobBlockedBy, GUILayout.ExpandWidth(false)))
                    Later(FindRooms);
                if (rooms != null && rooms.Count > 0
                    && UiActions.Button("Calculate These Rooms", CalculateFoundHelp, UiRole.Neutral, FindBlockedBy, GUILayout.ExpandWidth(false)))
                    Later(StartFoundRoomsRun);
                if (automatic && rooms != null && rooms.Count > 0
                    && UiActions.Button("Save as Rooms Area", SaveFoundHelp, UiRole.Apply, null, GUILayout.ExpandWidth(false)))
                    Later(SaveFoundRoomsArea);
                GUILayout.FlexibleSpace();
                if (rooms != null && UiActions.Chip(ref showFoundRooms, "Show", "Draw the rooms' boxes in the Scene view"))
                    SceneView.RepaintAll();
            }
            if (rooms == null)
                return;
            if (rooms.Count == 0)
            {
                UiStatus.Line(UiState.Ok, "No rooms in the open space's places.");
                return;
            }
            UiStatus.Line(UiState.Ok, $"{MeshValidation.Plural(rooms.Count, "room", "rooms")}, {rooms.Sum(room => room.Area):0} m² in all.",
                "Each room in its own shape (an L, U or T shaped room in several boxes), past its places to the walls and up to its ceiling");
            for (int i = 0; i < rooms.Count && i < FoundRoomsListed; i++)
            {
                var room = rooms[i];
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiStatus.Swatch(ProbePalette.Group(i), "", "The room's colour in the Scene view");
                    GUILayout.Label($"{FoundRoomName(i)}: {room.Area:0} m², floor at {room.Box.min.y + new ProbeRoomFinderSettings().WallMargin:0.0} m",
                        GUILayout.ExpandWidth(true));
                    if (UiActions.Row("Frame", "Frame the room in the Scene view", UiTheme.RowButtonWidth))
                        Frame((room.Boxes.Count > 0 ? room.Boxes.OrderByDescending(box => box.size.x * box.size.z).First() : room.Box).center);
                }
            }
            if (rooms.Count > FoundRoomsListed)
                UiStatus.Note($"and {rooms.Count - FoundRoomsListed} more, largest first.");
        }

        // A new result, or none: the rooms of the old one go, and with them the hold on its geometry.
        void ForgetFoundRooms()
        {
            foundRooms = null;
            foundRoomsOf = null;
            classifiedResult = null;
        }

        static string FoundRoomName(int index) => $"Found room {index + 1}";

        // The result whose open space was read with no rooms named: its found rooms are calculated by the same rules.
        ProbeRunResult classifiedResult;

        bool FoundRoomsClassified => result != null && classifiedResult == result;

        // A run of its own over the whole scene with no rooms named, whatever areas, streets or scope the tab holds (an Open
        // Space result of the tab's own scope leaves out the rooms it names); its rooms found as soon as it ends.
        void FindRoomsAutomatically()
        {
            if (FoundRoomsClassified && result?.Outdoor?.Surface != null)
            {
                FindRooms();
                return;
            }
            findRoomsWhenDone = true;
            StartClassifyRun();
            if (run == null)
                findRoomsWhenDone = false;
        }

        // An Open Space run started by Find Rooms Automatically has ended: the rooms are found in its result, and the tab stays on
        // the Areas step.
        void FoundRoomsAfterRun()
        {
            if (!findRoomsWhenDone)
                return;
            findRoomsWhenDone = false;
            if (result?.Outdoor?.Surface == null)
                return;
            classifiedResult = result;
            state.step = (int)Step.Areas;
            Later(FindRooms);
        }

        // The found rooms as one Rooms area, a room in as many boxes as its shape takes, replacing the area saved before under that name.
        void SaveFoundRoomsArea()
        {
            var rooms = FoundRooms;
            if (rooms == null || rooms.Count == 0)
                return;
            var set = Areas();
            set.areas.RemoveAll(area => area.kind == ProbeAreaKind.Rooms && area.name == FoundAreaName);
            set.areas.Add(new ProbeArea
            {
                kind = ProbeAreaKind.Rooms,
                name = FoundAreaName,
                // Each room in its shape: an L-shaped room's boxes do not reach over its neighbour.
                boxes = rooms.SelectMany(room => room.Boxes).Select(box => new ProbeAreaBox { center = box.center, size = box.size }).ToList(),
            });
            ChooseArea(set.areas.Count - 1);
            AreasChanged();
            SetStatus($"{MeshValidation.Plural(rooms.Count, "room", "rooms")} kept as the area \"{FoundAreaName}\".", false);
        }

        // The finder over the result's places, on a worker: the places are copied out of the surface first.
        void FindRooms()
        {
            var of = result;
            var surface = of?.Outdoor?.Surface;
            if (surface == null)
                return;
            List<ProbeRoomCell> cells = null;
            Vector3 origin = default;
            float column = surface.ColumnSize;
            List<ProbeFoundRoom> found = null;
            var job = new UiJob(ToolName)
                .AtOnce("Rooms: the places read as inside", () => cells = surface.RoomCells(out origin))
                .OnWorker("Rooms: joined and split at doorways", worker =>
                {
                    found = ProbeRoomFinder.Find(cells, column, origin, new ProbeRoomFinderSettings(), worker.Token);
                    found.Sort((a, b) => b.Area.CompareTo(a.Area));
                }, stallSeconds: 0) // reads its token but gives no sign of life yet: no stall limit until it does
                .Then((outcome, error) =>
                {
                    if (outcome == UiJobOutcome.Failed)
                        SetStatus("Rooms: " + error.Message, true);
                    // A result replaced meanwhile: its rooms are not the shown result's.
                    if (outcome != UiJobOutcome.Done || found == null || of != result)
                        return;
                    foundRooms = found;
                    foundRoomsOf = of;
                    showFoundRooms = true;
                    SceneView.RepaintAll();
                    Repaint();
                });
            if (!Run(job))
                SetStatus(JobBlockedBy ?? "The rooms could not be looked for now.", true);
        }

        // The found rooms calculated as rooms, each by the boxes of its shape (ProbeRun's boxRooms): the open space's result gives
        // way to theirs.
        void StartFoundRoomsRun()
        {
            var rooms = FoundRooms;
            if (rooms == null || rooms.Count == 0)
                return;
            var boxes = new List<(string room, Bounds box)>();
            for (int i = 0; i < rooms.Count; i++)
                boxes.AddRange(rooms[i].Boxes.Select(box => (FoundRoomName(i), box)));
            // Rooms found with no rooms named are calculated the same way: the scene's named rooms do not keep their geometry.
            StartBoxRoomsRun(boxes, FoundRoomsClassified ? ProjectRules.WithoutRooms() : null);
        }

        void DrawFoundRoomsScene()
        {
            var rooms = FoundRooms;
            if (rooms == null || !showFoundRooms || Event.current.type != EventType.Repaint)
                return;
            for (int i = 0; i < rooms.Count; i++)
            {
                // The room's own shape, at its floor and its ceiling: not the box around it, which may reach over a neighbour.
                var room = rooms[i];
                Handles.color = ProbePalette.Group(i);
                if (room.Outline.Length > 0)
                    Handles.DrawLines(room.Outline);
                var labelled = room.Boxes.Count > 0 ? room.Boxes.OrderByDescending(box => box.size.x * box.size.z).First() : room.Box;
                Handles.Label(labelled.center + Vector3.up * labelled.size.y * .5f, FoundRoomName(i), EditorStyles.miniLabel);
            }
        }
    }
}
