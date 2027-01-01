// LightProbesPrediction.cs — After a Bake: the missing and the unneeded probes, by how well the baked probes tell each other's
// light (ProbeBakedPrediction). Each baked probe is taken out and its light interpolated from the others; where the error is
// large the light changes faster than the probes follow, and the edges from such a probe to a neighbour lit very differently,
// not through a wall, are gaps where a probe is missing. Where the error is small the probe is redundant: unneeded, in the
// words on screen. The scene is not changed; the draft is, by the two buttons here (the redundant probes that can go at once
// taken out, a probe added at each gap) or by the refinement that does both with the dark probes in one step
// (LightProbesRefine.cs), for the user to write and bake.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab
{
    internal sealed partial class LightProbesTool
    {
        const string LightFormat = "0.000";
        const int GapsShown = 15;
        // The most metres from a gap's middle down to a floor: a player's height and a little.
        const float GapReach = 2.6f;

        ProbeBakedPrediction.Measurement prediction;
        // The rooms the measurement's probes were filed under, as its job read them: the gaps are filed under the same ones at
        // every judgement, however often a threshold is dragged.
        List<(BakedProbeCheck.Room room, Bounds bounds)> predictionRooms = new List<(BakedProbeCheck.Room room, Bounds bounds)>();
        HashSet<int> predictionDark;
        // The same probes with their kind: the refinement moves the black ones and leaves the ones in a shadow.
        Dictionary<int, BakedProbeCheck.Darkness> predictionDarkKinds;
        List<ProbeBakedPrediction.Gap> gaps;
        float predictionJudgedUndersampled = -1f, predictionJudgedRedundant = -1f, predictionJudgedLength = -1f;
        BakedProbeCheck.Room? gapRoom;
        // The draft's probe at each baked probe (-1: none), for the draft's version it was read at.
        int[] predictionDraft;
        ProbeDraft predictionDraftOf;
        int predictionDraftVersion = -1;
        // Clear and a new bake invalidate work already in flight, including its later completion callback.
        int predictionGeneration;
        // The measurement going by its own button, if any: Clear stops it.
        UiJob predictionJob;

        // What the draft can take from the measurement, read once per layout: the redundant probes that can go at once and
        // the gaps shown that have no probe yet.
        List<int> predictionTakeOut = new List<int>();
        List<ProbeBakedPrediction.Gap> predictionToAdd = new List<ProbeBakedPrediction.Gap>();
        int predictionMissing;
        // The measurement in the tab's words, made when it is judged.
        string predictionErrors, predictionVerdicts, predictionValues;
        // The probes by what they hold, for the room and the order chosen: made when either changes, not per event.
        List<ProbeBakedPrediction.Probe> valueList;
        object valueListFor;
        bool valueListMostFirst;
        int valueListRoom;
        const int ValuesShown = 8;
        int predictionUndersampled, predictionRedundant;

        bool PredictionThresholdsChanged => !Mathf.Approximately(predictionJudgedUndersampled, state.predictUndersampled)
            || !Mathf.Approximately(predictionJudgedRedundant, state.predictRedundant) || !Mathf.Approximately(predictionJudgedLength, state.predictGapLength);

        // ── The settings column ──

        void DrawPredictionSettings(string noBake)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Find Missing and Unneeded Probes", "Takes each baked probe out and works out its light from the others, as Unity does for a "
                        + "moving object there. Reads the baked data; the scene is not changed.", UiRole.Check,
                        noBake ?? (WrittenAfterBake ? WrittenAfterBakeReason : JobBlockedBy)))
                    Later(MeasurePrediction);
                if (UiActions.Button("Clear", "Forget what was found and take its marks off the Scene view", UiRole.Neutral,
                        prediction == null ? "Nothing was looked for yet." : null, GUILayout.ExpandWidth(false)))
                    ClearPrediction();
            }
        }

        void ClearPrediction()
        {
            RefinementInputsChanged();
            predictionGeneration++;
            // A measurement still going would be dropped when it ends: it is asked to stop now. Only the measurement: a
            // refinement that changed the draft ends by its own checks.
            if (predictionJob != null && predictionJob.IsRunning)
                predictionJob.Cancel();
            predictionJob = null;
            prediction = null;
            predictionRooms = new List<(BakedProbeCheck.Room room, Bounds bounds)>();
            predictionDark = null;
            predictionDarkKinds = null;
            gaps = null;
            gapRoom = null;
            valueList = null;
            valueListFor = null;
            predictionDraft = null;
            predictionDraftOf = null;
            predictionDraftVersion = -1;
            ForgetRefinement();
            SceneView.RepaintAll();
        }

        // ── The pane ──

        // What the closed fold says.
        string PredictionSummary() => $"{gaps.Count} missing, {predictionRedundant} unneeded of {prediction.probes.Count} baked";

        void DrawPrediction()
        {
            UiStatus.Note(predictionVerdicts);
            UiStatus.Note(prediction.hasOcclusion ? "The shadows of Mixed lights the probes hold (Shadowmask) are compared too."
                : "The probes hold no shadows of Mixed lights: only their light is compared.");
            UiStatus.Line(gaps.Count > 0 ? UiState.Warning : UiState.Ok, GapsLine(),
                $"Between two probes lit very differently, with no wall between them and the middle at most {UiNumber.Of(GapReach, "0.#")} m over a floor.");
            DrawPredictionMarks();
            DrawGapRoom();
            var shown = ShownGapList();
            DrawPredictionDraftEdits(shown);
            foreach (var gap in shown.Take(GapsShown))
                DrawGapRow(gap);
            if (shown.Count > GapsShown)
                UiStatus.Note($"and {shown.Count - GapsShown} more{(state.showPrediction ? ", all marked in the Scene view" : "")}");
            DrawProbeValues();
        }

        // The probes by what they hold: the least first (what a budget takes out first) or the most (what the light of the
        // place hangs on), a few rows of the room chosen.
        void DrawProbeValues()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(new GUIContent("Probes by value", "What a probe holds that the others do not predict, 0 to 1: its light, its probe "
                    + "occlusion and its light's colour, each against its threshold, the largest of the three. A probe at the outer edge or a dark one has none."),
                    EditorStyles.miniBoldLabel);
                UiActions.Chip(ref state.valueMostFirst, "Most first", "Off: the probes that hold the least first. On: the ones that hold the most.");
                GUILayout.FlexibleSpace();
            }
            var list = ValueList();
            foreach (var probe in list.Take(ValuesShown))
                DrawValueRow(probe);
            if (list.Count > ValuesShown)
                UiStatus.Note($"and {list.Count - ValuesShown} more{(state.showPrediction && state.showProbeValue ? ", all coloured in the Scene view" : "")}");
        }

        List<ProbeBakedPrediction.Probe> ValueList()
        {
            int room = gapRoom?.id ?? -1;
            if (valueList == null || !ReferenceEquals(valueListFor, gaps) || valueListMostFirst != state.valueMostFirst || valueListRoom != room)
            {
                valueList = ProbeBakedPrediction.ByValue(prediction, state.valueMostFirst, probe => gapRoom == null || probe.room.id == gapRoom.Value.id);
                valueListFor = gaps;
                valueListMostFirst = state.valueMostFirst;
                valueListRoom = room;
            }
            return valueList;
        }

        void DrawValueRow(ProbeBakedPrediction.Probe probe)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                string room = gapRoom == null ? probe.room.label + ", " : "";
                EditorGUILayout.LabelField(new GUIContent($"{room}probe #{probe.index}: value {UiNumber.Of(probe.Value, "0.00")}",
                    $"Light the others miss {UiNumber.Of(probe.error, LightFormat)} (of {UiNumber.Of(ProbeBakedPrediction.UndersampledError, "0.##")}), probe occlusion {UiNumber.Of(probe.occlusionError, "0.00")} "
                    + $"(of {UiNumber.Of(ProbeBakedPrediction.UndersampledOcclusion, "0.##")}), colour {UiNumber.Of(probe.colourError, LightFormat)} (of {UiNumber.Of(ProbeBakedPrediction.ColourLimit, "0.##")})."),
                    EditorStyles.miniLabel);
                if (UiActions.Row("Show", "Frame the probe in the Scene view", UiTheme.RowButtonWidth))
                    Frame(probe.position);
            }
        }

        // The marks of the measurement in the Scene view: the switch, and while it is on what each colour stands for.
        void DrawPredictionMarks()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Chip(ref state.showPrediction, "Mark", "Mark the probes and the places a probe is missing at in the Scene view"))
                    SceneView.RepaintAll();
                if (!state.showPrediction)
                {
                    GUILayout.FlexibleSpace();
                    return;
                }
                if (UiActions.Chip(ref state.showProbeValue, "By value", "Colour every probe by what it holds that the others do not predict, in place of the verdicts"))
                    SceneView.RepaintAll();
                if (state.showProbeValue)
                {
                    UiStatus.Swatch(ProbePalette.ValueLow, "holds little", "A probe the others predict: its light, probe occlusion and colour are theirs");
                    UiStatus.Swatch(ProbePalette.ValueHigh, "holds much", "A probe that holds light, a shadow's edge or a colour the others do not give");
                    UiStatus.Swatch(ProbePalette.Gap, $"a probe is missing {gaps.Count}", "Halfway between two probes lit very differently");
                    GUILayout.FlexibleSpace();
                    return;
                }
                UiStatus.Swatch(ProbePalette.Undersampled, $"one is missing next to it {predictionUndersampled}", "Its light is far from what the others give there: the light "
                    + "changes faster than the probes follow");
                UiStatus.Swatch(ProbePalette.Redundant, $"unneeded {predictionRedundant}", "The others give the same light there already");
                UiStatus.Swatch(ProbePalette.Gap, $"a probe is missing {gaps.Count}", "Halfway between two probes lit very differently");
                GUILayout.FlexibleSpace();
            }
        }

        // Every room a measured probe or a gap is in, each with its gaps: a room with none may still have probes to take out.
        // Made once per judgement (each makes a new list of gaps, the probes' rooms set before it), not per event over every probe.
        List<(BakedProbeCheck.Room room, int count)> gapRooms;
        string[] gapRoomLabels;
        object gapRoomsFor;

        void DrawGapRoom()
        {
            if (gapRoomsFor != gaps)
            {
                var gapsIn = gaps.GroupBy(gap => gap.room.id).ToDictionary(group => group.Key, group => group.Count());
                gapRooms = prediction.probes.Select(probe => probe.room).Concat(gaps.Select(gap => gap.room)).GroupBy(room => room.id)
                    .Select(group => (room: group.First(), count: gapsIn.TryGetValue(group.Key, out int count) ? count : 0))
                    .OrderByDescending(row => row.count).ThenBy(row => row.room.label, System.StringComparer.Ordinal).ToList();
                gapRoomLabels = new[] { $"Every room ({gaps.Count})" }.Concat(gapRooms.Select(row => $"{row.room.label} ({row.count})")).ToArray();
                gapRoomsFor = gaps;
            }
            var rooms = gapRooms;
            int picked = rooms.FindIndex(row => row.room.id == gapRoom?.id) + 1;
            if (picked == 0)
                gapRoom = null;
            var labels = gapRoomLabels;
            int chosen = UiFields.Popup("Room", "Narrow the list, the Scene view's marks and what the draft takes to one room's box. Refine the Draft from the Bake "
                + "then changes that room's probes only", picked, labels);
            if (chosen == picked)
                return;
            gapRoom = chosen == 0 ? (BakedProbeCheck.Room?)null : rooms[chosen - 1].room;
            SceneView.RepaintAll();
        }

        void DrawGapRow(ProbeBakedPrediction.Gap gap)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                string room = gapRoom == null ? gap.room.label + ", " : "";
                EditorGUILayout.LabelField(new GUIContent($"{room}{gap.Source} smeared over {UiNumber.Of(gap.length, "0.0")} m, {UiNumber.Of(gap.difference * 100f, "0")} % apart",
                    $"Between probes #{gap.from} and #{gap.to} of the bake: how far apart their light is, 100 % being as much as the two are bright, or their "
                    + "baked shadows, whichever is further apart"), EditorStyles.miniLabel);
                if (UiActions.Row("Show", "Frame the place in the Scene view", UiTheme.RowButtonWidth))
                    Frame(gap.at);
            }
        }

        // ── The measurement ──

        // What a measurement of the baked probes gives as its job goes: the dark probes with their kind, the measurement, then
        // the rooms its probes are filed under.
        sealed class PredictionRun
        {
            public int generation;
            public Dictionary<int, BakedProbeCheck.Darkness> dark;
            public ProbeBakedPrediction.Measuring measuring;
            public List<(BakedProbeCheck.Room room, Bounds bounds)> rooms = new List<(BakedProbeCheck.Room room, Bounds bounds)>();
        }

        // The baked probes are read in one call (an indivisible editor call), tetrahedralized in a step, their dark ones found on a
        // worker, then a colour of probes is taken out per step of the tab's job, and the scenes' rooms are read a few objects a
        // step: the window stays live, and a bake that ends meanwhile stops it (OnBaked).
        void MeasurePrediction()
        {
            var probes = LightmapSettings.lightProbes;
            if (probes == null || probes.count == 0)
                return;
            bakedError = null;
            var job = new UiJob(ToolName);
            var predictionRun = AddPredictionPhases(job, probes);
            job.Then((outcome, error) => PredictionMeasured(predictionRun, outcome, error));
            StartBakeCheck(job, "The measurement could not start.");
            if (job.IsRunning)
                predictionJob = job;
        }

        // The measurement's phases at the end of a job: the measurement alone, or the refinement of the draft that starts with it.
        PredictionRun AddPredictionPhases(UiJob job, LightProbes probes)
        {
            var positions = probes.positions;
            var baked = probes.bakedProbes;
            var predictionRun = new PredictionRun { generation = predictionGeneration };
            Vector4[] occlusion = null;
            int sunChannel = -1;
            int[] indices = null;
            Vector3[] output = null;
            job.AtOnce("Missing and unneeded: reading the baked probes", () =>
                {
                    var light = new SphericalHarmonicsL2[positions.Length];
                    occlusion = new Vector4[positions.Length];
                    // At a probe's own place the interpolation is the probe: its probe occlusion, which the baked data does not hand out.
                    LightProbes.CalculateInterpolatedLightAndOcclusionProbes(positions, light, occlusion);
                    sunChannel = BakedProbeCheck.SunOcclusionChannel(RenderSettings.sun,
                        Object.FindObjectsByType<Light>(FindObjectsInactive.Include, FindObjectsSortMode.None));
                })
                .InSlices("Missing and unneeded: Unity joins the baked probes", () => Tetrahedralize(positions, t => (indices, output) = t))
                .OnWorker("Missing and unneeded: finding the dark probes", worker =>
                {
                    var neighbours = BakedProbeCheck.Neighbours(positions, BakedProbeCheck.Given(indices, output));
                    predictionRun.dark = BakedProbeCheck.Judge(BakedProbeCheck.Measure(positions, baked, neighbours)).ToDictionary(finding => finding.index, finding => finding.kind);
                    predictionRun.measuring = new ProbeBakedPrediction.Measuring(positions, baked, occlusion, new HashSet<int>(predictionRun.dark.Keys), Lightmapping.Tetrahedralize,
                        sunChannel, neighbours);
                })
                .InSlices("Missing and unneeded: each probe against the others", () => predictionRun.measuring.Steps())
                .InSlices("Missing and unneeded: reading the rooms", () => BakedRoomsSteps(read => predictionRun.rooms = read))
                .OnWorker("Missing and unneeded: the probes by room", worker =>
                {
                    foreach (var probe in predictionRun.measuring.Result.probes)
                        probe.room = BakedProbeCheck.RoomAt(probe.position, predictionRun.rooms);
                });
            return predictionRun;
        }

        void PredictionMeasured(PredictionRun run, UiJobOutcome outcome, System.Exception error)
        {
            if (run.generation != predictionGeneration)
                return;
            if (outcome == UiJobOutcome.Failed)
                bakedError = "Missing and unneeded probes: " + error.Message;
            // Shown or behind another tab, a measurement that ran through gives its findings: a bake since would have stopped it.
            if (outcome != UiJobOutcome.Done || run.measuring?.Result == null)
                return;
            TakePrediction(run);
        }

        void TakePrediction(PredictionRun run)
        {
            if (run.generation != predictionGeneration || run.measuring?.Result == null)
                return;
            RefinementInputsChanged();
            prediction = run.measuring.Result;
            predictionDarkKinds = run.dark;
            predictionDark = new HashSet<int>(run.dark.Keys);
            predictionRooms = run.rooms;
            gaps = null;
            gapRoom = null;
            predictionDraftVersion = -1;
            state.showPrediction = true;
            SceneView.RepaintAll();
        }

        void JudgePrediction()
        {
            ProbeBakedPrediction.Judge(prediction, predictionDark, state.predictRedundant, state.predictUndersampled);
            // A wall between two probes: a probe in the middle would not mend the leak. Colliders stand for the walls, as in the inspector.
            // A gap counts where a player can be: a floor (a collider facing up) at most GapReach under its middle. Probes over the
            // roofs are joined by long edges across the sun's shadow nobody walks through.
            gaps = ProbeBakedPrediction.Gaps(prediction, state.predictGapLength,
                (from, to) => Physics.Linecast(from, to, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore), state.predictUndersampled,
                reached: at => Physics.Raycast(at + Vector3.up * .05f, Vector3.down, out var floor, GapReach, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                    && floor.normal.y > .7f);
            foreach (var gap in gaps)
                gap.room = BakedProbeCheck.RoomAt(gap.at, predictionRooms);
            predictionJudgedUndersampled = state.predictUndersampled;
            predictionJudgedRedundant = state.predictRedundant;
            predictionJudgedLength = state.predictGapLength;
            DescribePrediction();
            SceneView.RepaintAll();
        }

        // The measurement in the tab's words, once per judgement and not per frame.
        void DescribePrediction()
        {
            var verdicts = prediction.probes.GroupBy(probe => probe.verdict).ToDictionary(group => group.Key, group => group.Count());
            int Count(ProbeBakedPrediction.Verdict verdict) => verdicts.TryGetValue(verdict, out int count) ? count : 0;
            predictionUndersampled = Count(ProbeBakedPrediction.Verdict.Undersampled);
            predictionRedundant = Count(ProbeBakedPrediction.Verdict.Redundant);
            predictionErrors = $"How far the light without a probe is off, {MeshValidation.Plural(prediction.probes.Count, Probe, Probes)}: half under "
                + $"{UiNumber.Of(ProbeBakedPrediction.Percentile(prediction, .5f), LightFormat)}, 90% under {UiNumber.Of(ProbeBakedPrediction.Percentile(prediction, .9f), LightFormat)}, "
                + $"99% under {UiNumber.Of(ProbeBakedPrediction.Percentile(prediction, .99f), LightFormat)}.";
            predictionValues = $"Value of the probes (what each holds that the others do not give, 0 to 1): half under "
                + $"{UiNumber.Of(ProbeBakedPrediction.ValuePercentile(prediction, .5f), "0.00")}, 90% under {UiNumber.Of(ProbeBakedPrediction.ValuePercentile(prediction, .9f), "0.00")}.";
            valueList = null;
            predictionVerdicts = $"Of {MeshValidation.Plural(prediction.probes.Count, "baked probe", "baked probes")}: {predictionRedundant} unneeded, {predictionUndersampled} with one "
                + $"missing next to them, {Count(ProbeBakedPrediction.Verdict.Kept)} fine, {Count(ProbeBakedPrediction.Verdict.Edge)} at the outer edge (always kept), "
                + $"{Count(ProbeBakedPrediction.Verdict.Dark)} dark.";
        }

        // The measurement into the draft: the redundant probes that can go at once (the room chosen, not pinned) deleted, so a
        // recalculation does not put them back, and a probe added at each gap shown. What is done is the draft's record (Undo
        // and Redo take it with the probes): another room may follow, never the same probes or gaps twice.
        void DrawPredictionDraftEdits(List<ProbeBakedPrediction.Gap> shown)
        {
            if (draft == null)
            {
                UiStatus.Note("Take a result into the draft or open a group in it to change it from here.");
                return;
            }
            // Read once per layout, so a frame is drawn against one set of them.
            if (Event.current.type == EventType.Layout || predictionDraft == null)
                ReadPredictionDraft(shown);
            // Not in the draft: these buttons leave them alone, but a write to their group replaces them (the draft is what is written).
            if (predictionMissing > 0)
                UiStatus.Message(UiState.Warning, $"{MeshValidation.Plural(predictionMissing, "baked probe is", "baked probes are")} not in the draft. "
                    + "Taking out and adding here leave them alone, but writing the draft to their group replaces them: select the group in the "
                    + "Hierarchy and Load it into the draft first to keep them, or write the draft as a new group.");
            // Side by side where the pane holds both, one under the other in a narrow one; never stretched across the pane.
            if (UiFlow.Joined(UiColumns.ResultWidth, UiTheme.ToolbarJoinWidth))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    DrawTakeRedundantOut();
                    DrawAddAtGaps();
                    GUILayout.FlexibleSpace();
                }
                return;
            }
            DrawTakeRedundantOut();
            DrawAddAtGaps();
        }

        void DrawTakeRedundantOut()
        {
            if (UiActions.Button($"Take {predictionTakeOut.Count} Unneeded Out of the Draft",
                    "The unneeded probes no two of which are neighbours: each was measured with the probes around it in place, so they can go together. "
                    + "Deleted from the draft (a recalculation leaves their places empty); pinned probes stay. Write the draft and bake, then measure again for the next ones.",
                    UiRole.Neutral, predictionTakeOut.Count == 0 ? "No unneeded probe of the draft can go now: none here, pinned, or taken out already." : null,
                    GUILayout.ExpandWidth(false)))
                Later(TakeRedundantOut);
        }

        void DrawAddAtGaps()
        {
            if (UiActions.Button($"Add {predictionToAdd.Count} Missing to the Draft",
                    "A probe, pinned, at each place listed (the room chosen), in the room of the probe beside it. "
                    + "Write the draft and bake, then look again for what is left.",
                    UiRole.Neutral, predictionToAdd.Count == 0 ? "Every place listed has got its probe." : DraftNotBaked(), GUILayout.ExpandWidth(false)))
                Later(AddAtGaps);
        }

        // What the draft already took from this measurement, by the draft's own record (Undo and Redo restore it with the
        // probes): a probe taken out and its neighbours stay, so the probes taken out over several rooms still share no
        // tetrahedron; a gap given a probe gets none again.
        void ReadPredictionDraft(List<ProbeBakedPrediction.Gap> shown)
        {
            if (predictionDraft == null || predictionDraftOf != draft || predictionDraftVersion != draft.version)
            {
                predictionDraft = draft.IndicesAt(prediction.probes.Select(probe => probe.position).ToList());
                predictionDraftOf = draft;
                predictionDraftVersion = draft.version;
            }
            bool same = draft.predictionId == prediction.id;
            predictionTakeOut = ProbeBakedPrediction.TakeOut(prediction, index => predictionDraft[index] < 0 || draft.probes[predictionDraft[index]].pinned
                || gapRoom != null && prediction.probes[index].room.id != gapRoom.Value.id, same ? draft.predictionTakenOut : null);
            var given = same ? new HashSet<long>(draft.predictionAddedGaps) : new HashSet<long>();
            predictionToAdd = shown.Where(gap => !given.Contains(GapKey(gap))).ToList();
            predictionMissing = predictionDraft.Count(index => index < 0);
        }

        void TakeRedundantOut()
        {
            if (draft == null || prediction == null || predictionDraft == null || predictionDraftOf != draft || predictionDraftVersion != draft.version)
                return;
            var takeOut = predictionTakeOut;
            Undo.RecordObject(draft, "Take unneeded probes out of the draft");
            draft.Delete(takeOut.Select(index => predictionDraft[index]));
            PredictionDone().predictionTakenOut.AddRange(takeOut);
            DraftChanged();
            SetDraftMessage($"{MeshValidation.Plural(takeOut.Count, "unneeded probe", "unneeded probes")} taken out of the draft. Write it and bake to see the light.", false);
        }

        void AddAtGaps()
        {
            if (draft == null || prediction == null || predictionDraft == null || predictionDraftOf != draft || predictionDraftVersion != draft.version)
                return;
            var toAdd = predictionToAdd;
            Undo.RecordObject(draft, "Add the missing probes");
            PredictionDone().predictionAddedGaps.AddRange(toAdd.Select(GapKey));
            foreach (var gap in toAdd)
            {
                int from = predictionDraft[gap.from];
                int added = draft.Add(gap.at, from >= 0 ? draft.probes[from].zone : null);
                draft.probes[added].reason = gap.AdditionReason;
            }
            DraftChanged();
            SetDraftMessage($"{MeshValidation.Plural(toAdd.Count, "probe", "probes")} added where one was missing. Write the draft and bake to see the light.", false);
        }

        long GapKey(ProbeBakedPrediction.Gap gap) => ProbeBakedRefine.GapKey(prediction, gap);

        // The draft's record of what it took from the measurement, started afresh for a new one (inside the caller's Undo step).
        ProbeDraft PredictionDone()
        {
            if (draft.predictionId != prediction.id)
            {
                draft.predictionId = prediction.id;
                draft.predictionTakenOut.Clear();
                draft.predictionAddedGaps.Clear();
            }
            return draft;
        }

        // The gaps' line and the gaps of the room chosen, made once per list of gaps (a judgement makes a new one, nothing changes
        // it in place) and room, not on every event the panel draws.
        string gapsLine;
        object gapsLineFor;
        List<ProbeBakedPrediction.Gap> shownGapList;
        (object gaps, BakedProbeCheck.Room? room) shownGapListFor;

        string GapsLine()
        {
            if (gapsLineFor != gaps)
            {
                int shadows = gaps.Count(gap => gap.shadowmask);
                gapsLine = gaps.Count == 0 ? "No probe is missing anywhere."
                    : $"A probe is missing at {MeshValidation.Plural(gaps.Count, "place", "places")}"
                        + (shadows > 0 ? $", {shadows} of them across a baked shadow ({gaps.Count(gap => gap.sun)} the sun's)" : "") + "; the most visible first.";
                gapsLineFor = gaps;
            }
            return gapsLine;
        }

        List<ProbeBakedPrediction.Gap> ShownGapList()
        {
            if (shownGapList == null || shownGapListFor.gaps != gaps || shownGapListFor.room?.id != gapRoom?.id)
            {
                shownGapList = ShownGaps().ToList();
                shownGapListFor = (gaps, gapRoom);
            }
            return shownGapList;
        }

        // A probe by what it holds: the colour and the size grow with its value; one with no value (on the hull, dark) is not drawn.
        static void DrawValueMark(ProbeBakedPrediction.Probe probe, InView view)
        {
            if (!ProbeBakedPrediction.HasValue(probe))
                return;
            float value = probe.Value;
            Handles.color = ProbePalette.Value(value);
            DrawSphere(probe.position, Mathf.Lerp(.06f, .12f, value), view);
        }

        IEnumerable<ProbeBakedPrediction.Gap> ShownGaps() => gaps.Where(gap => gapRoom == null || gap.room.id == gapRoom.Value.id);

        void DrawPredictionScene(SceneView sv)
        {
            if (prediction == null || gaps == null || !state.showPrediction || Event.current.type != EventType.Repaint)
                return;
            var view = InView.Of(sv);
            foreach (var probe in prediction.probes)
            {
                if (gapRoom != null && probe.room.id != gapRoom.Value.id)
                    continue;
                if (state.showProbeValue)
                    DrawValueMark(probe, view);
                else if (probe.verdict == ProbeBakedPrediction.Verdict.Undersampled)
                {
                    Handles.color = ProbePalette.Undersampled;
                    DrawSphere(probe.position, .1f, view);
                }
                else if (probe.verdict == ProbeBakedPrediction.Verdict.Redundant)
                {
                    Handles.color = ProbePalette.Redundant;
                    DrawSphere(probe.position, .06f, view);
                }
            }
            // What the list's Show flies to: seen through what stands in front of it, as a dark probe's mark is.
            DrawOverSurfaces(tint =>
            {
                Handles.color = tint(ProbePalette.Gap);
                foreach (var gap in ShownGaps())
                {
                    // The line whole: it may cross the view with both its ends outside.
                    Handles.DrawDottedLine(prediction.probes[gap.from].position, prediction.probes[gap.to].position, 3f);
                    DrawSphere(gap.at, .12f, view);
                }
            });
        }
    }
}
