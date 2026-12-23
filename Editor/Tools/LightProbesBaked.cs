// LightProbesBaked.cs — the Light Probes tab's After a Bake step: in the settings column the two checks of the baked probes,
// each with its thresholds and its button (dark probes here, the interpolation in LightProbesPrediction.cs) and the refinement
// of the draft from both (LightProbesRefine.cs), in the pane beside it what they found. The checks read the baked data as a
// job of the tab (UiJob): the window stays live, progress and Cancel are in the strip at its bottom, and a bake that ends
// meanwhile stops them. The scene is not changed.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class LightProbesTool
    {
        // The folds of the two checks' findings, kept per project.
        const string DarkFold = "LightProbes.Dark";
        const string InterpolationFold = "LightProbes.Interpolation";
        const string NoBakeReason = "The open scenes have no baked light probes: bake the lighting first.";
        const string WrittenAfterBakeReason = "Probes were written to a group after the last bake: bake again first.";
        // The probes of the groups that are on are counted again this often while the step is shown.
        const double GroupsCountSeconds = 1.0;

        // The pane beside the step's settings scrolls by itself.
        Vector2 bakedScroll;
        // Why the last check gave nothing: it could not start, or it threw.
        string bakedError;
        // The check of the baked probes that is going, for a bake that ends meanwhile to stop.
        UiJob bakeCheck;
        int probesInGroups = -1;
        double groupsCountedAt;

        static int BakedCount
        {
            get
            {
                var probes = LightmapSettings.lightProbes;
                return probes != null ? probes.count : 0;
            }
        }

        static bool WrittenAfterBake => WrittenSinceBake.Keys.Any(IsOpen);

        // ── The settings column ──

        void DrawBakedSettings()
        {
            int count = BakedCount;
            UiStatus.Note(count > 0
                ? $"Two checks of the {MeshValidation.Plural(count, "baked probe", "baked probes")} of the open scenes. They read the baked data; the scene is not changed."
                : "Two checks of a bake's light probes. They read the baked data; the scene is not changed.");
            if (count > 0)
                UiStatus.Message(UiState.Warning, BakeOutOfDate(count));
            string noBake = count > 0 ? null : NoBakeReason;
            UiSection.Draw("Dark probes", () => DrawDarkSettings(noBake), "A probe that is black (no light from any side) or many times darker than every probe Unity "
                + "blends it with usually sits inside a model, under the floor or behind a wall, and darkens characters near it.");
            UiSection.Draw("Interpolation", () => DrawPredictionSettings(noBake), "Each baked probe is taken out and its light interpolated from the others, as Unity "
                + "does for a moving object there. A large error: a probe is missing next to it. A small one: the probe is redundant.");
            UiSection.Draw("Refine the draft", () => DrawRefineSettings(noBake), "Both checks into the draft in one step: dark probes moved toward the light or taken "
                + "out, redundant probes taken out, a probe added at each gap. The draft changes (one Undo step); the scene does not until the draft is written.");
        }

        // Why the bake may not be of the probes the groups hold now; null when nothing says so.
        string BakeOutOfDate(int count)
        {
            if (WrittenAfterBake)
                return "Probes were written to a group after the last bake: the baked probes are the ones from before. A dark probe found now may have been moved or "
                    + "deleted since; bake again to check the probes as they are.";
            CountGroups();
            return probesInGroups >= 0 && probesInGroups != count
                ? $"The groups that are on hold {probesInGroups} probes, the bake {count}: the bake may be of other probes. Bake again if the groups changed."
                : null;
        }

        // Read when the tab is laid out, a second apart at most: a group may be switched or edited meanwhile.
        void CountGroups()
        {
            if (Event.current.type != EventType.Layout || probesInGroups >= 0 && EditorApplication.timeSinceStartup < groupsCountedAt + GroupsCountSeconds)
                return;
            groupsCountedAt = EditorApplication.timeSinceStartup;
            probesInGroups = UnityEngine.Object.FindObjectsByType<LightProbeGroup>(FindObjectsSortMode.None).Where(group => group.isActiveAndEnabled)
                .Sum(group => group.probePositions.Length);
        }

        void DrawDarkSettings(string noBake)
        {
            state.darkTimes = UiFields.Slider("Darker, times", "A probe this many times darker than the median of the probes Unity blends it with is dark. "
                + "A black probe (no light from any side) is dark whatever this is.", state.darkTimes, 2f, 50f);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Find Dark Probes", "Looks through the baked probes for the black ones and the ones far darker than their neighbours. "
                        + "Reads the baked data; the scene is not changed.", UiRole.Check, noBake ?? JobBlockedBy))
                    Later(FindDark);
                if (UiActions.Button("Clear", "Forget the dark probes found and take their marks off the Scene view", UiRole.Neutral,
                        measured == null ? "No dark probes were looked for yet." : null, GUILayout.ExpandWidth(false)))
                {
                    measured = null;
                    dark = null;
                    SceneView.RepaintAll();
                }
            }
        }

        // The baked probes are measured and matched to their groups and rooms as a job: the window stays live meanwhile.
        void FindDark()
        {
            var probes = LightmapSettings.lightProbes;
            if (probes == null || probes.count == 0)
                return;
            var positions = probes.positions;
            var baked = probes.bakedProbes;
            List<BakedProbeCheck.Finding> found = null;
            int[] indices = null;
            Vector3[] output = null;
            bakedError = null;
            // Unity's tetrahedralization is one editor call, a step of its own; the measure over it runs on a worker, and the
            // groups are matched a group a step.
            var job = new UiJob(ToolName)
                .InSlices("Dark probes: tetrahedralizing the baked probes", () => Tetrahedralize(positions, t => (indices, output) = t))
                .OnWorker("Dark probes: measuring the baked probes", worker =>
                    found = BakedProbeCheck.Measure(positions, baked, BakedProbeCheck.Given(indices, output)))
                .InSlices("Dark probes: finding their groups", () => BakedProbeCheck.MapToGroupsSteps(found))
                .InSlices("Dark probes: finding their rooms", () => MapToRooms(found))
                .Then((outcome, error) => DarkFound(found, outcome, error));
            StartBakeCheck(job, "The check could not start.");
        }

        static IEnumerator<float> Tetrahedralize(Vector3[] positions, Action<(int[] indices, Vector3[] output)> take)
        {
            int[] indices = Array.Empty<int>();
            Vector3[] output = Array.Empty<Vector3>();
            if (positions.Length >= 4)
            {
                // One call of Unity's over every baked probe: nothing in it is ours to split.
                UiJob.UnityCall("Lightmapping.Tetrahedralize");
                Lightmapping.Tetrahedralize(positions, out indices, out output);
                UiJob.Doing("the tetrahedra taken");
            }
            take((indices, output));
            yield return 1f;
        }

        IEnumerator<float> MapToRooms(List<BakedProbeCheck.Finding> found)
        {
            BakedProbeCheck.MapToZones(found, DarkZoneBoxes());
            yield return 1f;
        }

        // The findings are this bake's: the next one drops them, and stops the check if it is still going (OnBaked).
        internal void StartBakeCheck(UiJob job, string notStarted)
        {
            Bakes(OnBaked, true);
            if (Run(job))
                bakeCheck = job;
            else
                bakedError = JobBlockedBy ?? notStarted;
        }

        /// <summary>Something a check of the baked probes found is held: dark probes, the interpolation, its gaps.</summary>
        internal bool HasBakedFindings => measured != null || dark != null || prediction != null || gaps != null;

        // What the checks found is of one bake of one scene: another bake or another scene drops all of it. A check still
        // going reads what is gone, so it stops too. Only the check: another job of the tab is not theirs to stop.
        void ForgetBakedFindings()
        {
            dark = null;
            measured = null;
            ClearPrediction();
            StopBakeCheck();
        }

        // The check going, if any, is asked to stop and what it finds is not taken.
        void StopBakeCheck()
        {
            if (bakeCheck != null && bakeCheck.IsRunning)
                bakeCheck.Cancel();
            bakeCheck = null;
        }

        void DarkFound(List<BakedProbeCheck.Finding> found, UiJobOutcome outcome, Exception error)
        {
            if (outcome == UiJobOutcome.Failed)
                bakedError = "Dark probes: " + error.Message;
            // Shown or behind another tab, a check that ran through gives its findings: a bake since would have stopped it.
            if (outcome != UiJobOutcome.Done)
                return;
            measured = found;
            dark = null;
            darkRoom = null;
            darkKind = null;
            state.showDark = true;
            SceneView.RepaintAll();
        }

        // ── The pane ──

        void DrawBakedPane()
        {
            // The findings follow the thresholds: judged once per layout, so a frame is drawn against one set of them.
            if (Event.current.type == EventType.Layout)
                JudgeBaked();
            if (dark == null && gaps == null)
            {
                if (BakedCount == 0)
                    UiEmptyState.Draw("No baked probes", "The open scenes have no baked light probes. Write the draft to a group and bake the lighting, then check the bake here.");
                else
                    UiEmptyState.Draw("Nothing checked yet", "Find Dark Probes looks for probes that came out black or far darker than their neighbours. "
                        + "Measure Interpolation finds where a probe is missing and which probes are redundant.");
                UiStatus.Message(UiState.Error, bakedError);
                return;
            }
            if (UiColumns.ResultStacked)
            {
                DrawBakedFindings();
                return;
            }
            // Up and down only: the findings' lines wrap inside the pane's width.
            bakedScroll = EditorGUILayout.BeginScrollView(bakedScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            DrawBakedFindings();
            EditorGUILayout.EndScrollView();
        }

        void JudgeBaked()
        {
            if (measured == null)
                dark = null;
            else if (dark == null || !Mathf.Approximately(darkJudgedAt, state.darkTimes))
            {
                dark = BakedProbeCheck.Judge(measured, 1f / Mathf.Max(state.darkTimes, 1.01f));
                darkJudgedAt = state.darkTimes;
                SceneView.RepaintAll();
            }
            if (prediction == null)
                gaps = null;
            else if (gaps == null || PredictionThresholdsChanged)
                JudgePrediction();
        }

        void DrawBakedFindings()
        {
            UiStatus.Message(UiState.Error, bakedError);
            if (dark != null && UiSection.Fold(DarkFold, "Dark probes", true, DarkSummary()))
                DrawDark();
            if (gaps == null)
                return;
            if (dark != null)
                UiSection.Gap();
            if (UiSection.Fold(InterpolationFold, "Interpolation", true, PredictionSummary()))
                DrawPrediction();
        }

        // What the closed fold says.
        string DarkSummary() => dark.Count == 0 ? $"none among {measured.Count}" : $"{dark.Count} of {measured.Count} baked";

        void DrawDark()
        {
            if (dark.Count == 0)
            {
                UiStatus.Line(UiState.Ok, $"No dark probes among {measured.Count}: none is 0 0 0 or black, none is more than {state.darkTimes:0.#} times darker than its "
                    + "neighbours.");
                return;
            }
            var rooms = BakedProbeCheck.ByZone(dark);
            int picked = rooms.FindIndex(row => row.room.id == darkRoom?.id) + 1;
            if (picked == 0)
                darkRoom = null;
            UiFlow.Fields(UiColumns.ResultWidth - UiTheme.SettingsChrome, () => DrawDarkRoom(rooms, picked), DrawDarkKind);
            var shown = ShownDark().ToList();
            UiStatus.Line(UiState.Warning, $"{MeshValidation.Plural(shown.Count, "dark probe", "dark probes")}{(darkRoom != null ? " in " + darkRoom.Value.label : "")} "
                + $"of {measured.Count} baked. After moving or deleting one, bake the probes again.");
            DrawDarkMarks();
            foreach (var finding in shown.Take(DarkShown).ToList())
                DrawDarkRow(finding);
            if (shown.Count > DarkShown)
                UiStatus.Note($"and {shown.Count - DarkShown} more{(state.showDark ? ", all marked in the Scene view" : "")}");
        }

        void DrawDarkRoom(List<(BakedProbeCheck.Room room, int count)> rooms, int picked)
        {
            var labels = new[] { $"Every room ({dark.Count})" }.Concat(rooms.Select(row => $"{row.room.label} ({row.count})")).ToArray();
            int chosen = UiFields.Popup("Room", "Narrow the list and the Scene view's marks to the dark probes in one room's box", picked, labels);
            if (chosen == picked)
                return;
            darkRoom = chosen == 0 ? (BakedProbeCheck.Room?)null : rooms[chosen - 1].room;
            SceneView.RepaintAll();
        }

        void DrawDarkKind()
        {
            int zero = dark.Count(finding => finding.kind == BakedProbeCheck.Darkness.Zero), black = dark.Count(finding => finding.kind == BakedProbeCheck.Darkness.Black);
            var kinds = new BakedProbeCheck.Darkness?[] { null, BakedProbeCheck.Darkness.Zero, BakedProbeCheck.Darkness.Black, BakedProbeCheck.Darkness.Darker };
            var kindLabels = new[] { "Every kind", $"Exactly 0 0 0 ({zero})", $"Black ({black})", $"Darker than neighbours ({dark.Count - zero - black})" };
            int kindPicked = Array.IndexOf(kinds, darkKind);
            int kindChosen = UiFields.Popup("Kind", "Exactly 0 0 0: every coefficient is zero, nothing reached the probe or it was never baked. "
                + "Black: almost no light. Darker: lit, but many times darker than the probes around it.", kindPicked, kindLabels);
            if (kindChosen == kindPicked)
                return;
            darkKind = kinds[kindChosen];
            SceneView.RepaintAll();
        }

        // The marks of the dark probes in the Scene view: the switch, and while it is on the ring of each kind.
        void DrawDarkMarks()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Chip(ref state.showDark, "Mark", "Mark the dark probes in the Scene view: black spheres with a ring in the colour of their kind"))
                    SceneView.RepaintAll();
                if (!state.showDark)
                {
                    GUILayout.FlexibleSpace();
                    return;
                }
                UiStatus.Swatch(ProbePalette.Dark(BakedProbeCheck.Darkness.Zero), "exactly 0 0 0", "Every coefficient is zero: nothing reached the probe or it was never baked");
                UiStatus.Swatch(ProbePalette.Dark(BakedProbeCheck.Darkness.Black), "black", "Almost no light from any side");
                UiStatus.Swatch(ProbePalette.Dark(BakedProbeCheck.Darkness.Darker), "darker than its neighbours", "Lit, but many times darker than the probes around it");
                GUILayout.FlexibleSpace();
            }
        }

        // The dark probe framed with its mark on, and selected where the draft holds it: a selected probe is drawn over the
        // geometry and takes a click, so it can be moved right there.
        void ShowDark(BakedProbeCheck.Finding finding)
        {
            state.showInScene = state.showDark = true;
            int own = draft != null ? DraftIndexAt(finding.position) : -1;
            if (own >= 0)
            {
                draftSelection.Clear();
                draftSelection.Add(own);
                state.showDraft = true;
            }
            Frame(finding.position);
        }

        void DrawDarkRow(BakedProbeCheck.Finding finding)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                string owner = finding.group == null ? "no group of the scene has this probe (removed after the bake?)"
                    : $"{finding.group.name} #{finding.groupIndex}" + (finding.shift > .001f ? $", moved {finding.shift * 1000f:0} mm since the bake" : "");
                string room = darkRoom == null ? finding.room.label + ", " : "";
                EditorGUILayout.LabelField(new GUIContent($"{room}{finding.reason}: {owner}", $"Luminance {finding.luminance:0.0000}, median of the neighbours {finding.neighbours:0.0000}"),
                    EditorStyles.miniLabel);
                if (UiActions.Row("Show", "Frame the probe in the Scene view: its mark is drawn over the model it is in. A probe the draft holds is selected in it.",
                        UiTheme.RowButtonWidth))
                    ShowDark(finding);
                if (UiActions.Row("To Draft", "Select the probe in the draft, to move or delete it and write the group back. A draft that does not hold the probe "
                        + "is replaced by the probe's group (asked first).",
                        UiTheme.RowWideButtonWidth, UiRole.Neutral, CanTakeFinding(finding) ? null : "The probe's group cannot be opened in the draft: it is gone, "
                        + "in another scene than the draft's, or the probe is no longer in it."))
                    Later(() =>
                    {
                        // The scene or the group may have changed before this runs.
                        if (CanTakeFinding(finding))
                            TakeFinding(finding);
                    });
            }
        }
    }
}
