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

        void DrawFoundRooms()
        {
            var rooms = FoundRooms;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button(rooms == null ? "Find Rooms" : "Find Again", FoundRoomsHelp, UiRole.Check, JobBlockedBy, GUILayout.ExpandWidth(false)))
                    Later(FindRooms);
                if (rooms != null && rooms.Count > 0
                    && UiActions.Button("Calculate These Rooms", CalculateFoundHelp, UiRole.Neutral, JobBlockedBy, GUILayout.ExpandWidth(false)))
                    Later(StartFoundRoomsRun);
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
                "Each room's box reaches past its places to the walls and up to its ceiling");
            for (int i = 0; i < rooms.Count && i < FoundRoomsListed; i++)
            {
                var room = rooms[i];
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiStatus.Swatch(ProbePalette.Group(i), "", "The room's colour in the Scene view");
                    GUILayout.Label($"{FoundRoomName(i)}: {room.Area:0} m², floor at {room.Box.min.y + new ProbeRoomFinderSettings().WallMargin:0.0} m",
                        GUILayout.ExpandWidth(true));
                    if (UiActions.Row("Frame", "Frame the room in the Scene view", UiTheme.RowButtonWidth))
                        Frame(room.Box.center);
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
        }

        static string FoundRoomName(int index) => $"Found room {index + 1}";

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
                })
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

        // The found rooms calculated as rooms, each by its box (ProbeRun's boxRooms): the open space's result gives way to theirs.
        void StartFoundRoomsRun()
        {
            var rooms = FoundRooms;
            if (rooms == null || rooms.Count == 0)
                return;
            var boxes = new Dictionary<string, Bounds>();
            for (int i = 0; i < rooms.Count; i++)
                boxes[FoundRoomName(i)] = rooms[i].Box;
            StartBoxRoomsRun(boxes);
        }

        void DrawFoundRoomsScene()
        {
            var rooms = FoundRooms;
            if (rooms == null || !showFoundRooms || Event.current.type != EventType.Repaint)
                return;
            for (int i = 0; i < rooms.Count; i++)
            {
                var box = rooms[i].Box;
                Handles.color = ProbePalette.Group(i);
                Handles.DrawWireCube(box.center, box.size);
                Handles.Label(box.center + Vector3.up * box.size.y * .5f, FoundRoomName(i), EditorStyles.miniLabel);
            }
        }
    }
}
