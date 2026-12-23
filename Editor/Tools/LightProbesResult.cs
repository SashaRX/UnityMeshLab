// LightProbesResult.cs — the Light Probes tab's result of a calculation, as the pane beside the settings shows it: how many
// probes and what they are for (the key to the Scene view's colours), what the Scene view draws over them, the way on into the
// draft, the places to look at room by room, and what the calculation says about itself.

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
        // The folds of the result, kept per project. The places to look at start open: a fold nobody opened hides what the
        // calculation found. Its notes start open where the result has the pane to itself (the open space), and closed over
        // the room list, which they would push out of sight.
        const string ProblemsFold = "LightProbes.Problems", NotesFold = "LightProbes.Notes", OutdoorNotesFold = "LightProbes.OpenSpaceNotes",
            ResultRoomsFold = "LightProbes.ResultRooms";

        void DrawResultPanel()
        {
            if (sceneChanged)
                UiStatus.Message(UiState.Stale, "The scene was changed during or after this calculation: the result and the checks of the draft go by the "
                    + "geometry as it was. Calculate again before taking the result into the draft.");
            // Count and colours in one line where the pane holds both, the colours under the count in a narrow one; a class's full
            // name is its tooltip.
            bool oneLine = UiFlow.Joined(UiColumns.ResultWidth, UiTheme.ToolbarJoinWidth);
            using (new EditorGUILayout.HorizontalScope())
            {
                string count = $"Result: {MeshValidation.Plural(classCounts.Sum(), Probe, Probes)}";
                GUILayout.Label(count, EditorStyles.boldLabel, GUILayout.ExpandWidth(false));
                UiLandmarks.TextLast(count, EditorStyles.boldLabel);
                if (oneLine)
                {
                    GUILayout.Space(UiTheme.SectionGap);
                    DrawClassLegend();
                }
                GUILayout.FlexibleSpace();
            }
            if (!oneLine)
                using (new EditorGUILayout.HorizontalScope())
                {
                    DrawClassLegend();
                    GUILayout.FlexibleSpace();
                }
            DrawShown();
            if (hierarchyRooms != null)
                UiStatus.Line(UiState.Ok, hierarchyRooms, "Rooms no name and no area lists: the hierarchy shows them, by what they hold and how they are nested");
            if (hierarchyRoomsLeft != null)
                UiStatus.Line(UiState.Skipped, hierarchyRoomsLeft);
            UiFlow.Toolbars(UiColumns.ResultWidth, DrawResultActions, DrawResultLayers);
            // An addition for a calculation made without Rooms from the geometry (a street alone, the switch off): with it on,
            // Calculate looked for these rooms before it started.
            if (SurfaceOf(result) != null && !state.roomsFromGeometry)
                UiSection.FoldBox(ResultRoomsFold, "Rooms in this open ground (optional)", () => FoundRooms != null ? RoomCount(FoundRooms.Count) : "not looked at",
                    DrawFoundRooms, openByDefault: false);
            UiSection.Gap();
            DrawQuality();
            DrawProblems();
            DrawNotes();
            if (DebugUi.Enabled)
                DrawDebugPanel();
            DrawSelectedProbe();
        }

        // The result's probes by what they are for: a swatch of the colour they have in the Scene view, the class and its count.
        void DrawClassLegend() => DrawClassFilter(classCounts);

        // The probes by what they are for, each class a switch: a swatch of its colour in the Scene view, its name and count;
        // switched off, the Scene view leaves that class out (of the result and of the draft alike), so one kind is looked at
        // alone. Only shows and hides: the calculation, the draft and what is written stay whole.
        void DrawClassFilter(int[] counts)
        {
            bool changed = false;
            for (int probeClass = 0; probeClass < counts.Length; probeClass++)
            {
                // A class no calculation of rooms gives is named only when the set has it.
                if (probeClass >= (int)ProbeClass.Manual && counts[probeClass] == 0)
                    continue;
                bool hidden = (state.hiddenClasses & 1 << probeClass) != 0, shown = !hidden;
                UiStatus.Swatch(hidden ? ProbePalette.Dimmed(ProbePalette.Classes[probeClass]) : ProbePalette.Classes[probeClass], "", ClassNames[probeClass]);
                if (UiActions.Chip(ref shown, $"{ClassShort[probeClass]} {counts[probeClass]}",
                        ClassNames[probeClass] + ". Click to show or hide these probes in the Scene view."))
                {
                    state.hiddenClasses = shown ? state.hiddenClasses & ~(1 << probeClass) : state.hiddenClasses | 1 << probeClass;
                    changed = true;
                }
                GUILayout.Space(UiTheme.RowGap);
            }
            if (state.hiddenClasses != 0 && UiActions.Row("All", "Show the probes of every kind in the Scene view again", UiTheme.RowButtonWidth))
            {
                state.hiddenClasses = 0;
                changed = true;
            }
            if (changed)
            {
                SaveWindowPreferences();
                SceneView.RepaintAll();
            }
        }

        bool ClassHidden(ProbeClass probeClass) => (state.hiddenClasses & 1 << (int)probeClass) != 0;

        // The draft's probes by class, counted again only when the draft changed.
        int[] draftClassCounts;
        int draftClassVersion = -1;
        ProbeDraft draftClassOf;

        void DrawDraftClassFilter()
        {
            if (draft == null)
                return;
            if (draftClassCounts == null || draftClassVersion != draft.version || !ReferenceEquals(draftClassOf, draft))
            {
                draftClassCounts = new int[ProbeResultSummary.ClassCount];
                foreach (var probe in draft.probes)
                    draftClassCounts[(int)ProbeResultSummary.ClassOf(probe.purpose, probe.reason)]++;
                draftClassVersion = draft.version;
                draftClassOf = draft;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                DrawClassFilter(draftClassCounts);
                GUILayout.FlexibleSpace();
            }
        }

        // What follows a calculation: its probes into the draft, or the whole of it into a file.
        void DrawResultActions()
        {
            if (UiActions.Button("Take Result", "The calculated probes go into the draft, where they are edited and written to a Light Probe Group, and the Draft "
                    + "step opens. Your edits in the draft are kept.", UiRole.Neutral, TakeBlockedBy(), GUILayout.ExpandWidth(false)))
                Later(TakeResultIntoDraft);
            if (UiActions.Button("Save Report", "Write the calculation as a text file under Library/: what was asked for, the numbers, the places a room is "
                    + "not enclosed with the objects next to them, the openings the player cannot pass, every probe with its reason",
                    UiRole.Neutral, JobBlockedBy, GUILayout.ExpandWidth(false)))
                SaveReport();
        }

        // Why the result cannot go into the draft now; null when it can.
        string TakeBlockedBy()
        {
            if (CanTakeResult)
                return null;
            if (Calculating)
                return RunningReason;
            if (result == null)
                return "No calculation yet: Calculate in step 2.";
            if (sceneChanged)
                return "The scene changed after this calculation: calculate again first.";
            if (runScene != SceneManager.GetActiveScene())
                return "This result is of another scene than the active one.";
            if (result.Outdoor == null && result.OpenSpace == null && !classCounts.Any(count => count > 0))
                return "The calculation gave no probes.";
            return "The draft of this scene is not ready yet.";
        }

        // What the Scene view draws over the result's probes.
        void DrawResultLayers()
        {
            bool changed = UiActions.Chip(ref state.showLinks, "Links", "Yellow lines: the probes Unity blends light between, as a Light Probe Group shows them");
            var reference = result.Reference;
            using (new EditorGUI.DisabledScope(reference.InScope == 0))
                changed |= UiActions.Chip(ref state.compareReference,
                    reference.InScope == 0 ? "Hand-placed: none" : $"Hand-placed: {reference.WithinFar} of {reference.InScope} matched",
                    $"Compare with the probes placed by hand: circles are theirs, a cross is one with no probe of the result within {ProbeReferenceMatch.Far} m");
            if (changed)
                SceneView.RepaintAll();
        }

        // The result as a text file, shown in the file browser: what one sends along with a question about a room. A job of
        // the tab: the scene around the unenclosed places read in steps, the thousands of lines made and written on a worker
        // (a level's report is tens of thousands of lines), the file whole or not at all.
        void SaveReport()
        {
            var of = result;
            var settings = runSettings;
            var scene = runScene;
            // Whether the scene was changed since the run is asked when the scene's read ends, on the main thread: a change
            // made while the renderers were read is in what was read, and the report says so.
            bool stale = sceneChanged;
            // The project's folder is asked here: the worker gets a path.
            string path = ProbeRunReport.PathOf(of);
            ProbeRunReport.Near near = null;
            bool written = false;
            var job = new UiJob(ToolName)
                .InSlices("The report: what stands around the unenclosed places", () => ProbeRunReport.ReadNear(of, scene, read =>
                {
                    near = read;
                    stale = sceneChanged;
                }))
                .OnWorker("The report: its lines written to the file", worker =>
                {
                    var lines = ProbeRunReport.LinesWith(of, settings, near, stale, worker.Alive);
                    // Cancel is looked at once the lines stand in the temporary file: one asked before leaves the report
                    // that was there. Past it only the swap is left, and a report that took the file's place is said
                    // to be saved whatever the job ends as.
                    WholeFile.WriteAllLines(path, lines, worker.Token);
                    written = true;
                });
            job.Then((outcome, error) =>
            {
                if (outcome == UiJobOutcome.Failed)
                {
                    UvtLog.Error($"Light Probes: the report was not written. {error?.Message}");
                    SetStatus($"The report was not written: {error?.Message}", true);
                }
                if (!written)
                    return;
                SetStatus($"Report saved: {path}", false);
                EditorUtility.RevealInFinder(path);
            });
            if (!Run(job))
                SetStatus(JobBlockedBy ?? "The report could not be saved now.", true);
        }

        // The whole set by the common measure (ProbeQuality): the numbers one calculation is compared with another by.
        void DrawQuality()
        {
            if (result.Quality == null)
                return;
            UiStatus.Line(ProbeResultSummary.QualityClean(result.Quality) ? UiState.Ok : UiState.Warning, ProbeResultSummary.Quality(result.Quality),
                "One measure for every way of placing the probes: the probes of the rooms and of the open ground together, joined as Unity will, "
                + "against the places of the player in the calculated rooms and on the open ground and the objects lit by the probes. Save Report "
                + "lists the places room by room and the objects.");
        }

        // The marks of the problem places in the scene. They are squares, small ones: the balls beside them are probes, and
        // those of the corners are orange too.
        const string ProblemPointsKey = "Small orange squares in the scene are outside the probes (an object there is lit worse), "
            + "red ones have light from behind a wall mixed in.";

        // Problem places by room: a line per room and one button that walks the camera through its places.
        void DrawProblems()
        {
            // What the check leaves out is said first; the places it measured follow, the open space's too.
            UiStatus.Note(OnScreen(ProbeResultSummary.Unchecked(result)));
            if (result.Outdoor != null && result.Layout.Points.Count == 0)
                return;
            if (problems.Count == 0 && roomNotes.Count == 0)
            {
                UiStatus.Line(UiState.Ok, "No problems: every place the player can be at is inside the probes and no light from behind a wall is mixed in.");
                return;
            }
            if (!UiSection.Fold(ProblemsFold, "Places to look at", true, ProblemsSummary()))
                return;
            UiStatus.Note(ProblemPointsKey);
            foreach (var (room, note, at) in roomNotes)
            {
                string words = OnScreen($"{room}: {note}");
                if (at.HasValue) StepRow("remark/" + words, words, new[] { at.Value }, state: UiState.Warning);
                else UiStatus.Line(UiState.Warning, words, OnScreen(note));
            }
            foreach (var room in problems)
            {
                var parts = new List<string>();
                if (room.Outside > 0)
                    parts.Add($"outside the probes {room.Outside}");
                if (room.Leaking > 0)
                    parts.Add($"light from behind a wall {room.Leaking} (up to {UiNumber.Of(room.MaxLeak, "0.00")})");
                StepRow("problem/" + room.Room, $"{OnScreen(room.Room)}: {string.Join(", ", parts)}", room.Places);
            }
        }

        // What the closed fold says: how many places in how many rooms, and the rooms with a remark.
        string ProblemsSummary()
        {
            int places = problems.Sum(room => room.Places.Count);
            string summary = places > 0 ? $"{places} in {MeshValidation.Plural(problems.Count, "room", "rooms")}" : "none";
            return roomNotes.Count > 0 ? summary + $"; remarks on {MeshValidation.Plural(roomNotes.Count, "room", "rooms")}" : summary;
        }

        // The calculation and its report file say "open space"; on screen the ground outside the rooms has one name.
        internal static string OnScreen(string words) => words?.Replace("Open space", "Open ground").Replace("Open Space", "the open ground").Replace("open space", "open ground");

        // What the layout says about the run in words (the lines come from the calculation).
        void DrawNotes()
        {
            var notes = result.Layout.Notes;
            if (notes == null || notes.Count == 0)
                return;
            bool outdoor = result.Outdoor != null;
            if (!UiSection.Fold(outdoor ? OutdoorNotesFold : NotesFold, "Notes of the calculation", outdoor, notes.Count.ToString()))
                return;
            foreach (string note in notes)
                UiStatus.Note(OnScreen(note));
        }

        // The probe clicked in the Scene view: what it is for, why it stands there and what checked it.
        void DrawSelectedProbe()
        {
            if (selected < 0 || selected >= result.Candidates.Count)
                return;
            var probe = result.Candidates[selected];
            UiSection.Draw("Selected probe", () =>
            {
                var probeClass = ProbeResultSummary.ClassOf(probe.purpose, probe.reason);
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiStatus.Swatch(ProbePalette.Class(probeClass), ClassNames[(int)probeClass]);
                    GUILayout.FlexibleSpace();
                }
                UiStatus.Note(probe.reason);
                UiStatus.Note($"Check: {probe.check}");
            }, "The probe clicked in the Scene view");
        }

        // The words and one button that walks through the places: each press shows the next one. The words take as many lines
        // as they need: what to do about the places stands at their end. A line with a state has its icon before them.
        void StepRow(string key, string text, IReadOnlyList<Vector3> places, Action<int> shown = null, UiState? state = null)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (state.HasValue) UiStatus.Line(state.Value, text, text);
                else UiStatus.Note(text, text);
                cursor.TryGetValue(key, out int at);
                if (UiActions.Row("Show ›", places.Count > 1 ? $"Next place: {at % places.Count + 1} of {places.Count}" : "Frame it in the Scene view",
                        UiTheme.RowButtonWidth))
                {
                    shown?.Invoke(at % places.Count);
                    Frame(places[at % places.Count]);
                    cursor[key] = at + 1;
                }
            }
        }
    }
}
