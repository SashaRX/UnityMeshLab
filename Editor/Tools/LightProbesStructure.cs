// LightProbesStructure.cs — the Areas step's reading of the scene's structure (ProbeSceneStructure): which objects of the
// hierarchy are rooms, by their names, how they are nested and what they hold, with nothing listed by hand; what the rooms
// keep their walls and their props under; and what is wrong with the structure for a calculation (an empty room, a room in a
// room, rooms that overlap, a room outside the calculation's volume). It changes nothing by itself: Take These Rooms adds a
// Rooms area that reads the rooms this way at every calculation.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class LightProbesTool
    {
        const string StructureHelp = "Read the open scene's hierarchy: an object is a room when Scene Rules name it, when it holds what a room "
            + "is made of (walls, floors, a shell) and stands apart from its neighbours, or when its name continues the names of the rooms beside "
            + "it. Also says what is wrong with the hierarchy for a calculation. Nothing in the scene is changed";
        const string TakeStructureHelp = "Turn on Rooms from the hierarchy (step 2): a Rooms area takes these rooms. They are read again at every calculation, so "
            + "a room added to the scene later is taken too. Switch the area off or delete it to leave them out";
        const string StructureRuleHelp = "Ticked: the area also takes every object the hierarchy shows as a room and Scene Rules do "
            + "not name. Read again at every calculation";
        const string StructureAreaName = ProbeAreaSet.StructureAreaName;
        // Problems and containers listed; the rest are counted.
        const int StructureProblemsListed = 12, StructureContainersListed = 6;

        ProbeStructureReport structure;
        ProbeSceneStructureRead structureRead;
        // What the reading was analysed with: taking the rooms analyses the same nodes again.
        ProbeStructureSettings structureSettings;
        // Where a player stands under a roof, read through the scene's colliders once a box (ProbeSceneStructureReader.PlayerSpace).
        System.Func<Bounds, float> structurePlayer;
        // The scene the structure was read in: another scene drops it.
        Scene structureOf;
        bool showStructure = true;

        void DrawStructure()
        {
            var set = Areas();
            var report = structureOf == SceneManager.GetActiveScene() ? structure : null;
            bool taken = StructureRoomsTaken(set);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button(report == null ? "Look for Rooms" : "Look Again", StructureHelp, UiRole.Check, null, GUILayout.ExpandWidth(false)))
                    Later(() => AfterAreaRead(AnalyseStructure));
                if (CanTakeStructureRooms(report, taken)
                    && UiActions.Button("Take These Rooms", TakeStructureHelp, UiRole.Apply, null, GUILayout.ExpandWidth(false)))
                    Later(TakeStructureRooms);
                GUILayout.FlexibleSpace();
                if (report != null && UiActions.Chip(ref showStructure, "Show", "Draw the boxes of the rooms read from the hierarchy in the Scene view"))
                    SceneView.RepaintAll();
            }
            if (report == null)
                return;
            if (report.Rooms.Count == 0)
                UiStatus.Line(UiState.Warning, "No rooms: no object is named as one, and none holds walls and a floor of its own.");
            else
                UiStatus.Line(UiState.Ok, StructureSummary(report, taken, set.StructureByDefaultPending));
            foreach (string note in StructureNotes(report, ProjectRules.zonePrefix))
                UiStatus.Note(note);
            DrawStructureProblems(StructureProblemsShown(report, taken || set.StructureByDefaultPending));
        }

        void DrawStructureProblems(List<ProbeStructureProblem> shown)
        {
            for (int i = 0; i < shown.Count && i < StructureProblemsListed; i++)
                DrawStructureProblem(shown[i]);
            if (shown.Count > StructureProblemsListed)
                UiStatus.Note($"and {shown.Count - StructureProblemsListed} more.");
        }

        void DrawStructureProblem(ProbeStructureProblem problem)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope())
                    UiStatus.Line(problem.severity == ProbeStructureSeverity.Warning ? UiState.Warning : UiState.NotRun, OnScreen(problem.text));
                if (problem.nodes.Count > 0 && UiActions.Row("Select", "Select the objects in the Hierarchy and frame the first", UiTheme.RowButtonWidth))
                    SelectStructureNodes(problem.nodes);
            }
        }

        internal static bool CanTakeStructureRooms(ProbeStructureReport report, bool taken) =>
            !taken && report != null && (report.Found > 0 ||
                report.ShellNodes.Count > 0 && report.Problems.Any(problem => problem.kind == ProbeStructureProblemKind.ShellContainer));

        // The problems the section lists: with the structure's rooms calculated (taken, or taken by default at the next
        // calculation) the warning that they get the open space's probes only is not so.
        internal static List<ProbeStructureProblem> StructureProblemsShown(ProbeStructureReport report, bool calculated) =>
            report.Problems.Where(problem => !calculated || problem.kind != ProbeStructureProblemKind.Unnamed
                || problem.severity != ProbeStructureSeverity.Warning).ToList();

        // Whether the rooms read from the structure are calculated: taken, taken at the next calculation, or not (the area that
        // reads them switched off or deleted).
        static string FoundRoomsWords(bool taken, bool takenAtCalculation)
        {
            if (taken)
                return "";
            if (takenAtCalculation)
                return " (calculated as rooms from the next calculation)";
            return " (not calculated: Rooms from the hierarchy is off in step 2)";
        }

        // The rooms in a line: how many, who names them, and what holds them.
        internal static string StructureSummary(ProbeStructureReport report, bool taken, bool takenAtCalculation = false)
        {
            var parts = new List<string>();
            if (report.Named > 0)
                parts.Add($"{report.Named} named by Scene Rules and the areas");
            if (report.Found > 0)
                parts.Add($"{report.Found} read from the hierarchy" + FoundRoomsWords(taken, takenAtCalculation));
            string text = $"{RoomCount(report.Rooms.Count)}: {string.Join(", ", parts)}.";
            if (report.Groups.Count > 0)
                text += $" {MeshValidation.Plural(report.Groups.Count, "object holds", "objects hold")} rooms (a level, a building, a floor).";
            if (report.OpenGround.Count > 0)
                text += $" Open ground: {MeshValidation.Plural(report.OpenGround.Count, "object", "objects")}.";
            return text;
        }

        // What the structure says beside the rooms: the name they share against the project's prefix, and what they keep
        // their contents under.
        internal static List<string> StructureNotes(ProbeStructureReport report, string zonePrefix)
        {
            var notes = new List<string>();
            if (!string.IsNullOrEmpty(report.Prefix) && report.Prefix != zonePrefix)
                notes.Add($"Most rooms' names start with \"{report.Prefix}\"; the Room Name Prefix is "
                    + (string.IsNullOrEmpty(zonePrefix) ? "empty" : $"\"{zonePrefix}\"") + " (Scene Rules).");
            if (report.Containers.Count > 0)
            {
                var listed = report.Containers.Take(StructureContainersListed)
                    .Select(container => $"{container.name} ({ContentName(container.content)}, in {RoomCount(container.rooms)})");
                notes.Add("Under the rooms: " + string.Join(", ", listed)
                    + (report.Containers.Count > StructureContainersListed ? $" and {report.Containers.Count - StructureContainersListed} more" : "") + ".");
            }
            return notes;
        }

        static string RoomCount(int count) => MeshValidation.Plural(count, "room", "rooms");

        static string ContentName(ProbeStructureContent content)
        {
            switch (content)
            {
                case ProbeStructureContent.Shell: return "walls and floors";
                case ProbeStructureContent.Moving: return "nothing baked";
                default: return "props";
            }
        }

        // The report the section shows: the active scene's, null before its first analysis (another scene's report is not it).
        internal ProbeStructureReport StructureReport => structureOf == SceneManager.GetActiveScene() ? structure : null;

        // The analysis as the tab's job: the areas and the hierarchy read on the main thread an object a step, the analysis on a
        // worker, the player's space read through the physics a box a step between its passes (ProbeSceneStructureReader
        // .AnalyseSteps). The report replaces the one on screen when it is over, in the scene it was read in.
        internal void AnalyseStructure()
        {
            var scene = SceneManager.GetActiveScene();
            var set = Areas();
            int version = set.version;
            ProbeAreaScope listed = null;
            ProbeSceneStructureReading reading = null;
            ProbeStructureSettings settings = null;
            System.Func<Bounds, float> player = null;
            ProbeStructureReport report = null;
            // The rules with the areas as listed, less the rooms an area reads from the structure: the reading shows them as its
            // own, taken or not.
            var job = new UiJob(ToolName)
                .InSlices("Reading the areas", () => set.Resolving(scene, false, true, scope => listed = scope))
                .InSlices("Reading the hierarchy", () =>
                {
                    reading = new ProbeSceneStructureReading(scene, ProjectRules.WithAreas(listed));
                    return reading.Steps();
                })
                .InSlices("Reading the hierarchy for rooms", () => Analysis());
            job.Then((outcome, error) =>
            {
                if (outcome == UiJobOutcome.Failed)
                    SetStatus("Rooms from the hierarchy: " + error?.Message, true);
                // Another scene opened meanwhile: the report is not of the scene on screen.
                if (outcome != UiJobOutcome.Done || report == null || scene != SceneManager.GetActiveScene())
                    return;
                // The areas edited meanwhile: the report is of the areas as they were.
                if (!ReferenceEquals(set, areas) || set.version != version)
                {
                    SetStatus("The areas changed meanwhile: look for the rooms again.", false);
                    return;
                }
                // An object read was deleted, moved or renamed meanwhile: the report would be of the hierarchy as it was.
                if (!reading.Result.StillAsRead())
                {
                    SetStatus("The hierarchy changed meanwhile: look for the rooms again.", false);
                    return;
                }
                structureRead = reading.Result;
                structureSettings = settings;
                structurePlayer = player;
                structure = report;
                structureOf = scene;
                int warnings = structure.Problems.Count(problem => problem.severity == ProbeStructureSeverity.Warning);
                SetStatus($"The hierarchy shows {RoomCount(structure.Rooms.Count)}, "
                    + $"{MeshValidation.Plural(warnings, "problem", "problems")} to look at.", false);
                RequestRepaint?.Invoke();
            });
            if (!Run(job))
                SetStatus(JobBlockedBy ?? "The hierarchy could not be read now.", true);

            IEnumerator<float> Analysis()
            {
                var rules = ProjectRules.WithAreas(listed);
                settings = ProbeSceneStructureReader.SettingsFor(rules);
                player = ProbeSceneStructureReader.PlayerSpace(scene, rules, settings);
                yield return 0f;
                // Each disposed with this iterator (a job's Cancel), so the analysis's worker wait is cancelled and left behind.
                using (var steps = ProbeSceneStructureReader.AnalyseSteps(reading.Result.Nodes, settings, player, true, analysed => report = analysed))
                {
                    while (steps.MoveNext())
                        yield return .5f * steps.Current;
                }
                if (!StructureRoomsTaken(Areas()))
                    yield break;
                using (var taken = AsTakenSteps(reading.Result, report, settings, player, analysed => report = analysed))
                {
                    while (taken.MoveNext())
                        yield return .5f + .5f * taken.Current;
                }
            }
        }

        // With the rooms taken by structure, what holds their walls and floors is read as the shell: not a problem any more.
        // The nodes are the ones already read: nothing in the scene is read again, the analysis runs on a worker.
        static IEnumerator<float> AsTakenSteps(ProbeSceneStructureRead read, ProbeStructureReport report, ProbeStructureSettings settings,
            System.Func<Bounds, float> player, System.Action<ProbeStructureReport> take)
        {
            foreach (int node in report.ShellNodes)
                read.Nodes[node].shellContainer = true;
            return ProbeSceneStructureReader.AnalyseSteps(read.Nodes, settings, player, true, take);
        }

        // The report on screen analysed again as taken, as the tab's job; then gets whether it was.
        void AnalyseStructureAsTaken(System.Action<bool> then)
        {
            var read = structureRead;
            var shown = structure;
            // The areas and the scene as the analysis starts: the report follows them only while they stand.
            var set = Areas();
            int version = set.version;
            var scene = SceneManager.GetActiveScene();
            ProbeStructureReport report = null;
            var job = new UiJob(ToolName).InSlices("Reading the hierarchy for rooms",
                () => AsTakenSteps(read, shown, structureSettings, structurePlayer, analysed => report = analysed));
            job.Then((outcome, error) =>
            {
                // Analysed again or dropped meanwhile: this one is not on screen any more.
                bool done = outcome == UiJobOutcome.Done && report != null && ReferenceEquals(structure, shown)
                    && ReferenceEquals(set, areas) && set.version == version && scene == SceneManager.GetActiveScene()
                    && read.StillAsRead();
                if (done)
                    structure = report;
                then(done);
                // The rooms stay taken either way; the status says the report did not follow.
                if (outcome == UiJobOutcome.Failed)
                    SetStatus("The rooms read from the hierarchy are taken; looking at them again failed: " + error?.Message, true);
                else if (!done)
                    SetStatus("The rooms read from the hierarchy are taken; what is listed is out of date: look for the rooms again.", false);
                RequestRepaint?.Invoke();
            });
            if (Run(job))
                return;
            // Not analysed as taken: the report on screen would show the walls' container as a problem it no longer is.
            structure = null;
            then(false);
            SetStatus("The rooms read from the hierarchy are taken; " + (JobBlockedBy ?? "they could not be looked at again now."), false);
        }

        internal static bool StructureRoomsTaken(ProbeAreaSet set) =>
            set.areas.Any(area => area.enabled && area.kind == ProbeAreaKind.Rooms && area.structure);

        // The Calculate step's switch Rooms from the hierarchy: the Rooms area that reads them put in or switched on; switched
        // off, an area that takes something else as well keeps that and only stops reading the hierarchy.
        internal void TakeRoomsFromHierarchy(bool take)
        {
            var set = Areas();
            // Asked for once, on or off: the first calculation does not decide it again.
            set.TakeStructureByDefault();
            var reading = set.areas.Where(area => area.kind == ProbeAreaKind.Rooms && area.structure).ToList();
            if (take && reading.Count == 0)
                set.areas.Add(new ProbeArea { kind = ProbeAreaKind.Rooms, name = StructureAreaName, structure = true });
            else if (take)
                reading[0].enabled = true;
            else
                foreach (var area in reading)
                {
                    if (area.objects.Count > 0 || area.boxes.Count > 0 || area.HasRule)
                        area.structure = false;
                    else
                        area.enabled = false;
                }
            areaRows = null;
            AreasChanged(take ? "Take the rooms read from the hierarchy" : "Leave out the rooms read from the hierarchy");
        }

        // One Rooms area that reads the rooms from the structure; the areas already there are kept.
        internal void TakeStructureRooms()
        {
            var set = Areas();
            if (StructureRoomsTaken(set))
                return;
            int existing = set.areas.FindIndex(area => area.kind == ProbeAreaKind.Rooms && area.structure);
            if (existing < 0)
            {
                set.areas.Add(new ProbeArea { kind = ProbeAreaKind.Rooms, name = StructureAreaName, structure = true });
                existing = set.areas.Count - 1;
            }
            else
                set.areas[existing].enabled = true;
            ChooseArea(existing);
            AreasChanged("Take the rooms read from the hierarchy");
            int taken = set.version;
            // The report on screen was read before the rooms were taken: it goes on as the next analysis would give it. The
            // count is read after that: with the walls' container read as the shell, taking can find rooms the report had not.
            if (structure != null && structureRead != null && structureSettings != null && structureOf == SceneManager.GetActiveScene())
                AfterAreaRead(() =>
                {
                    // The areas edited again while the start waited (the structure area switched off, say): taken no longer.
                    if (!ReferenceEquals(set, areas) || set.version != taken || !StructureRoomsTaken(set))
                    {
                        SetStatus("The areas changed before the list could follow: look for the rooms again.", false);
                        return;
                    }
                    AnalyseStructureAsTaken(done =>
                    {
                        if (done)
                            SayTaken();
                    });
                });
            else
                SayTaken();
        }

        void SayTaken()
        {
            int found = StructureReport?.Found ?? 0;
            SetStatus($"The rooms read from the hierarchy are taken: {RoomCount(found)} more in the Calculate step's room list.", false);
        }

        // The rooms the structure reads and no rule names, as boxes with their names: what Take These Rooms would add.
        void DrawStructureScene()
        {
            if (structure == null || !showStructure || (Step)state.step != Step.Areas || structureOf != SceneManager.GetActiveScene()
                || Event.current.type != EventType.Repaint)
                return;
            int index = 0;
            foreach (var room in structure.Rooms)
            {
                if (room.reason == ProbeStructureReason.Named)
                    continue;
                Handles.color = ProbePalette.FoundRoom(index++);
                Handles.DrawWireCube(room.bounds.center, room.bounds.size);
                Handles.Label(room.bounds.center + Vector3.up * room.bounds.extents.y, structureRead.Nodes[room.node].name, EditorStyles.miniLabel);
            }
        }

        void SelectStructureNodes(List<int> nodes)
        {
            if (structureRead == null)
                return;
            var objects = nodes.Where(node => node >= 0 && node < structureRead.Objects.Count).Select(node => structureRead.Objects[node])
                .Where(transform => transform != null).Select(transform => (Object)transform.gameObject).ToArray();
            if (objects.Length == 0)
            {
                SetStatus("The objects are no longer in the scene: look for the rooms again.", true);
                return;
            }
            Selection.objects = objects;
            Frame(((GameObject)objects[0]).transform.position);
        }
    }
}
