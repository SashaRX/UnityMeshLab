// LightProbesPrediction.cs — After a Bake: how well the baked probes tell each other's light (ProbeBakedPrediction). Each
// baked probe is taken out and its light interpolated from the others; where the error is large the light changes faster than
// the probes follow, and the edges from such a probe to a neighbour lit very differently, not through a wall, are gaps where a
// probe is missing. Where the error is small the probe is redundant. The scene is not changed; the draft is, by the two
// buttons alone: the redundant probes that can go at once taken out, a probe added at each gap, for the user to write and bake.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class LightProbesTool
    {
        const int GapsShown = 15;
        // The most metres from a gap's middle down to a floor: a player's height and a little.
        const float GapReach = 2.6f;

        ProbeBakedPrediction.Measurement prediction;
        HashSet<int> predictionDark;
        List<ProbeBakedPrediction.Gap> gaps;
        float predictionJudgedUndersampled = -1f, predictionJudgedRedundant = -1f, predictionJudgedLength = -1f;
        BakedProbeCheck.Room? gapRoom;
        // The draft's probe at each baked probe (-1: none), for the draft's version it was read at.
        int[] predictionDraft;
        ProbeDraft predictionDraftOf;
        int predictionDraftVersion = -1;

        void DrawPredictionPanel()
        {
            EditorGUILayout.Space(8f);
            EditorGUILayout.LabelField("Interpolation", EditorStyles.boldLabel);
            var probes = LightmapSettings.lightProbes;
            bool baked = probes != null && probes.count > 0;
            bool stale = baked && WrittenSinceBake.Keys.Any(IsOpen);
            int inGroups = Object.FindObjectsByType<LightProbeGroup>(FindObjectsSortMode.None).Where(group => group.isActiveAndEnabled).Sum(group => group.probePositions.Length);
            if (stale)
                EditorGUILayout.HelpBox("Probes were written to a group after the last bake: the baked light is of the probes from before. Bake again to measure the probes as they are.",
                    MessageType.Warning);
            else if (baked && inGroups != probes.count)
                EditorGUILayout.HelpBox($"The groups that are on hold {inGroups} probes, the bake {probes.count}: the bake may be of other probes. Bake again if the groups changed.",
                    MessageType.Warning);
            using (new EditorGUI.DisabledScope(!baked || stale))
            {
                if (GUILayout.Button(new GUIContent(baked ? $"Measure Interpolation of {probes.count} baked" : "Measure Interpolation (the open scenes have no baked probes)",
                        "Takes each baked probe out and interpolates its light from the others, as Unity does for a moving object there. A large error: the light "
                        + "changes faster than the probes follow and a probe is missing next to it. A small one: the probe is redundant. Reads the baked data; the scene is not changed.")))
                    MeasurePrediction(probes);
            }
            if (prediction == null)
                return;

            using (new EditorGUILayout.HorizontalScope())
            {
                state.predictUndersampled = EditorGUILayout.Slider(new GUIContent("Missing a probe over",
                    "A probe whose light the others predict worse than this (root mean square over the sphere, relative to how bright the place is) is in "
                    + "light that changes faster than the probes follow."), state.predictUndersampled, .2f, 3f);
                if (GUILayout.Button(new GUIContent("Clear", "Forget the measurement and take its marks off the Scene view"), EditorStyles.miniButton, GUILayout.Width(50)))
                {
                    prediction = null;
                    gaps = null;
                    SceneView.RepaintAll();
                    return;
                }
            }
            state.predictRedundant = EditorGUILayout.Slider(new GUIContent("Redundant under",
                "A probe the others predict better than this gives no light they do not give already."), state.predictRedundant, .005f, .3f);
            state.predictGapLength = EditorGUILayout.Slider(new GUIContent("Gaps longer than, m",
                "An edge shorter than this smears a change of light over less than a step of the player: no probe is missing on it. Gaps nearer than half this to a worse one are the same place."),
                state.predictGapLength, .5f, 12f);
            if (gaps == null || !Mathf.Approximately(predictionJudgedUndersampled, state.predictUndersampled) || !Mathf.Approximately(predictionJudgedRedundant, state.predictRedundant)
                || !Mathf.Approximately(predictionJudgedLength, state.predictGapLength))
                JudgePrediction();

            var verdicts = prediction.probes.GroupBy(probe => probe.verdict).ToDictionary(group => group.Key, group => group.Count());
            int Count(ProbeBakedPrediction.Verdict verdict) => verdicts.TryGetValue(verdict, out int count) ? count : 0;
            EditorGUILayout.HelpBox($"Prediction error of {prediction.probes.Count} probes: half under {ProbeBakedPrediction.Percentile(prediction, .5f):0.000}, "
                + $"90% under {ProbeBakedPrediction.Percentile(prediction, .9f):0.000}, 99% under {ProbeBakedPrediction.Percentile(prediction, .99f):0.000}.\n"
                + $"Missing a probe next to {Count(ProbeBakedPrediction.Verdict.Undersampled)} (red), redundant {Count(ProbeBakedPrediction.Verdict.Redundant)} (grey), "
                + $"kept {Count(ProbeBakedPrediction.Verdict.Kept)}, on the hull {Count(ProbeBakedPrediction.Verdict.Edge)}, dark {Count(ProbeBakedPrediction.Verdict.Dark)}.\n"
                + (prediction.hasOcclusion ? "Probe occlusion (Shadowmask from Mixed lights) is measured too." : "No varying probe occlusion was found: only the light in the probes is measured.")
                + $"\n{MeshValidation.Plural(gaps.Count, "gap", "gaps")} where a probe is missing (green), {gaps.Count(gap => gap.shadowmask)} across Shadowmask "
                + $"({gaps.Count(gap => gap.sun)} confirmed as the sun's shadow): "
                + $"an edge between probes lit very differently, no wall between them, its middle at most {GapReach:0.#} m over a floor; the most smeared first.",
                MessageType.Info);

            // Every room a measured probe or a gap is in, each with its gaps: a room with none may still have probes to take out.
            var gapsIn = gaps.GroupBy(gap => gap.room.id).ToDictionary(group => group.Key, group => group.Count());
            var rooms = prediction.probes.Select(probe => probe.room).Concat(gaps.Select(gap => gap.room)).GroupBy(room => room.id)
                .Select(group => (room: group.First(), count: gapsIn.TryGetValue(group.Key, out int count) ? count : 0))
                .OrderByDescending(row => row.count).ThenBy(row => row.room.label, System.StringComparer.Ordinal).ToList();
            int picked = rooms.FindIndex(row => row.room.id == gapRoom?.id) + 1;
            if (picked == 0)
                gapRoom = null;
            var labels = new[] { $"Every room ({gaps.Count})" }.Concat(rooms.Select(row => $"{row.room.label} ({row.count})")).ToArray();
            using (new EditorGUILayout.HorizontalScope())
            {
                int chosen = EditorGUILayout.Popup(new GUIContent("Room", "Narrow the list and the Scene view's marks to the gaps in one room's box"), picked, labels);
                if (chosen != picked)
                {
                    gapRoom = chosen == 0 ? null : rooms[chosen - 1].room;
                    SceneView.RepaintAll();
                }
                bool show = GUILayout.Toggle(state.showPrediction, new GUIContent("Mark", "Mark the probes and the gaps in the Scene view"), EditorStyles.miniButton, GUILayout.Width(50));
                if (show != state.showPrediction)
                {
                    state.showPrediction = show;
                    SceneView.RepaintAll();
                }
            }
            var shown = ShownGaps().ToList();
            DrawPredictionDraftEdits(shown);
            foreach (var gap in shown.Take(GapsShown))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    string room = gapRoom == null ? gap.room.label + ", " : "";
                    EditorGUILayout.LabelField(new GUIContent($"{room}{gap.Source} smeared over {gap.length:0.0} m, {gap.difference:0.00} apart",
                        $"Probes #{gap.from} and #{gap.to} of the bake; RMS light difference over the sphere divided by the mean brightness of both probes "
                        + $"(at least {ProbeBakedPrediction.Floor:0.##}), or the largest Shadowmask channel difference scaled by the light threshold / "
                        + $"{ProbeBakedPrediction.UndersampledOcclusion:0.##}, whichever is larger."), EditorStyles.miniLabel);
                    if (GUILayout.Button("Show", EditorStyles.miniButton, GUILayout.Width(50)))
                        Frame(gap.at);
                }
            }
            if (shown.Count > GapsShown)
                EditorGUILayout.LabelField($"and {shown.Count - GapsShown} more{(state.showPrediction ? ", all marked in the Scene view" : "")}", EditorStyles.miniLabel);
        }

        void MeasurePrediction(LightProbes probes)
        {
            var positions = probes.positions;
            var baked = probes.bakedProbes;
            var light = new SphericalHarmonicsL2[positions.Length];
            var occlusion = new Vector4[positions.Length];
            // At a probe's own place the interpolation is the probe: its probe occlusion, which the baked data does not hand out.
            LightProbes.CalculateInterpolatedLightAndOcclusionProbes(positions, light, occlusion);
            int sunChannel = BakedProbeCheck.SunOcclusionChannel(RenderSettings.sun,
                Object.FindObjectsByType<Light>(FindObjectsInactive.Include, FindObjectsSortMode.None));
            predictionDark = new HashSet<int>(BakedProbeCheck.Run(positions, baked, Lightmapping.Tetrahedralize).Select(finding => finding.index));
            try
            {
                prediction = ProbeBakedPrediction.Measure(positions, baked, occlusion, predictionDark, Lightmapping.Tetrahedralize, (index, count) =>
                {
                    EditorUtility.DisplayProgressBar("Light probes", $"Interpolation: probes taken out, set {index + 1} of {count}", (float)index / count);
                }, sunOcclusionChannel: sunChannel);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            var zoneBoxes = DarkZoneBoxes();
            foreach (var probe in prediction.probes)
                probe.room = BakedProbeCheck.RoomAt(probe.position, zoneBoxes);
            gaps = null;
            gapRoom = null;
            predictionDraftVersion = -1;
            state.showPrediction = true;
            // The measurement is this bake's: the next one drops it.
            Bakes(OnBaked, true);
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
            var zoneBoxes = DarkZoneBoxes();
            foreach (var gap in gaps)
                gap.room = BakedProbeCheck.RoomAt(gap.at, zoneBoxes);
            predictionJudgedUndersampled = state.predictUndersampled;
            predictionJudgedRedundant = state.predictRedundant;
            predictionJudgedLength = state.predictGapLength;
            SceneView.RepaintAll();
        }

        // The measurement into the draft: the redundant probes that can go at once (the room chosen, not pinned) deleted, so a
        // recalculation does not put them back, and a probe added at each gap shown. What is done is the draft's record (Undo
        // and Redo take it with the probes): another room may follow, never the same probes or gaps twice.
        void DrawPredictionDraftEdits(List<ProbeBakedPrediction.Gap> shown)
        {
            if (draft == null)
            {
                EditorGUILayout.LabelField("Take a result into the draft or open a group in it to change it from here.", EditorStyles.miniLabel);
                return;
            }
            if (predictionDraft == null || predictionDraftOf != draft || predictionDraftVersion != draft.version)
            {
                predictionDraft = draft.IndicesAt(prediction.probes.Select(probe => probe.position).ToList());
                predictionDraftOf = draft;
                predictionDraftVersion = draft.version;
            }
            // What the draft already took from this measurement, by the draft's own record (Undo and Redo restore it with the
            // probes): a probe taken out and its neighbours stay, so the probes taken out over several rooms still share no
            // tetrahedron; a gap given a probe gets none again.
            bool same = draft.predictionId == prediction.id;
            var takeOut = ProbeBakedPrediction.TakeOut(prediction, index => predictionDraft[index] < 0 || draft.probes[predictionDraft[index]].pinned
                || gapRoom != null && prediction.probes[index].room.id != gapRoom.Value.id, same ? draft.predictionTakenOut : null);
            var given = same ? new HashSet<long>(draft.predictionAddedGaps) : new HashSet<long>();
            var toAdd = shown.Where(gap => !given.Contains(GapKey(gap))).ToList();
            int missing = predictionDraft.Count(index => index < 0);
            if (missing > 0)
                EditorGUILayout.LabelField($"{MeshValidation.Plural(missing, "baked probe is", "baked probes are")} not in the draft: left as they are.", EditorStyles.miniLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(takeOut.Count == 0))
                    if (GUILayout.Button(new GUIContent($"Take {takeOut.Count} Redundant Out of the Draft",
                            "The redundant probes no two of which share a tetrahedron: each was measured with the probes around it in place, so they can go together. "
                            + "Deleted from the draft (a recalculation leaves their places empty); pinned probes stay. Write the draft and bake, then measure again for the next ones."),
                            EditorStyles.miniButton))
                    {
                        Undo.RecordObject(draft, "Take redundant probes out of the draft");
                        draft.Delete(takeOut.Select(index => predictionDraft[index]));
                        PredictionDone().predictionTakenOut.AddRange(takeOut);
                        DraftChanged();
                        SetDraftMessage($"{MeshValidation.Plural(takeOut.Count, "redundant probe", "redundant probes")} taken out of the draft. Write it and bake to see the light.", false);
                    }
                using (new EditorGUI.DisabledScope(toAdd.Count == 0))
                    if (GUILayout.Button(new GUIContent($"Add {toAdd.Count} at the Gaps to the Draft",
                            "A probe in the middle of each gap listed (the room chosen), pinned, in the room of the probe the gap starts at. "
                            + "Gaps nearer than half the length set are one: write the draft and bake, then measure again for what is left."),
                            EditorStyles.miniButton))
                    {
                        Undo.RecordObject(draft, "Add probes at the gaps");
                        PredictionDone().predictionAddedGaps.AddRange(toAdd.Select(GapKey));
                        foreach (var gap in toAdd)
                        {
                            int from = predictionDraft[gap.from];
                            int added = draft.Add(gap.at, from >= 0 ? draft.probes[from].zone : null);
                            draft.probes[added].reason = gap.AdditionReason;
                        }
                        DraftChanged();
                        SetDraftMessage($"{MeshValidation.Plural(toAdd.Count, "probe", "probes")} added at the gaps. Write the draft and bake to see the light.", false);
                    }
            }
        }

        long GapKey(ProbeBakedPrediction.Gap gap) => (long)gap.from * prediction.probes.Count + gap.to;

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

        IEnumerable<ProbeBakedPrediction.Gap> ShownGaps() => gaps.Where(gap => gapRoom == null || gap.room.id == gapRoom.Value.id);

        void DrawPredictionScene()
        {
            if (prediction == null || gaps == null || !state.showPrediction || Event.current.type != EventType.Repaint)
                return;
            foreach (var probe in prediction.probes)
            {
                if (gapRoom != null && probe.room.id != gapRoom.Value.id)
                    continue;
                if (probe.verdict == ProbeBakedPrediction.Verdict.Undersampled)
                {
                    Handles.color = new Color(1f, .2f, .2f);
                    Handles.SphereHandleCap(0, probe.position, Quaternion.identity, HandleUtility.GetHandleSize(probe.position) * .1f, EventType.Repaint);
                }
                else if (probe.verdict == ProbeBakedPrediction.Verdict.Redundant)
                {
                    Handles.color = new Color(.6f, .6f, .6f, .8f);
                    Handles.SphereHandleCap(0, probe.position, Quaternion.identity, HandleUtility.GetHandleSize(probe.position) * .06f, EventType.Repaint);
                }
            }
            Handles.color = new Color(.2f, 1f, .3f);
            foreach (var gap in ShownGaps())
            {
                Handles.DrawDottedLine(prediction.probes[gap.from].position, prediction.probes[gap.to].position, 3f);
                Handles.SphereHandleCap(0, gap.at, Quaternion.identity, HandleUtility.GetHandleSize(gap.at) * .12f, EventType.Repaint);
            }
        }
    }
}
