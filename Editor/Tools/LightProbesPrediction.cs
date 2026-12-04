// LightProbesPrediction.cs — After a Bake: how well the baked probes tell each other's light (ProbeBakedPrediction). Each
// baked probe is taken out and its light interpolated from the others; where the error is large the light changes faster than
// the probes follow, and the edges from such a probe to a neighbour lit very differently, not through a wall, are gaps where a
// probe is missing. Where the error is small the probe is redundant. Read-only: the scene and the draft are not changed.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    public sealed partial class LightProbesTool
    {
        const int GapsShown = 15;
        ProbeBakedPrediction.Measurement prediction;
        HashSet<int> predictionDark;
        List<(Scene scene, ProbeGapReachability reach)> predictionReachability;
        List<ProbeBakedPrediction.Gap> gaps;
        float predictionJudgedUndersampled = -1f, predictionJudgedRedundant = -1f, predictionJudgedLength = -1f;
        BakedProbeCheck.Room? gapRoom;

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
                    ClearPrediction();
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
                if (!JudgePrediction())
                    return;

            var verdicts = prediction.probes.GroupBy(probe => probe.verdict).ToDictionary(group => group.Key, group => group.Count());
            int Count(ProbeBakedPrediction.Verdict verdict) => verdicts.TryGetValue(verdict, out int count) ? count : 0;
            EditorGUILayout.HelpBox($"Prediction error of {prediction.probes.Count} probes: half under {ProbeBakedPrediction.Percentile(prediction, .5f):0.000}, "
                + $"90% under {ProbeBakedPrediction.Percentile(prediction, .9f):0.000}, 99% under {ProbeBakedPrediction.Percentile(prediction, .99f):0.000}.\n"
                + $"Missing a probe next to {Count(ProbeBakedPrediction.Verdict.Undersampled)} (red), redundant {Count(ProbeBakedPrediction.Verdict.Redundant)} (grey), "
                + $"kept {Count(ProbeBakedPrediction.Verdict.Kept)}, on the hull {Count(ProbeBakedPrediction.Verdict.Edge)}, dark {Count(ProbeBakedPrediction.Verdict.Dark)}.\n"
                + (prediction.hasOcclusion ? "Probe occlusion (the sun's shadow in Shadowmask) is measured too." : "The bake has no probe occlusion: only the light in the probes is measured.")
                + $"\n{MeshValidation.Plural(gaps.Count, "gap", "gaps")} where a probe is missing (green), {gaps.Count(gap => gap.sun)} of them across the sun's shadow: "
                + $"an edge between probes lit very differently, no wall between them, its middle at most {ProbeGapReachability.MaxHeight:0.#} m over a reachable floor "
                + "or near an object using spatial probes; the most smeared first.",
                MessageType.Info);

            var rooms = gaps.GroupBy(gap => gap.room.id).Select(group => (room: group.First().room, count: group.Count()))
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
            foreach (var gap in shown.Take(GapsShown))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    string room = gapRoom == null ? gap.room.label + ", " : "";
                    EditorGUILayout.LabelField(new GUIContent($"{room}{(gap.sun ? "sun's shadow" : "light")} smeared over {gap.length:0.0} m, {gap.difference:0.00} apart",
                        $"Probes #{gap.from} and #{gap.to} of the bake; the difference of their light relative to the brighter one."), EditorStyles.miniLabel);
                    if (GUILayout.Button("Show", EditorStyles.miniButton, GUILayout.Width(50)))
                        Frame(gap.at);
                }
            }
            if (shown.Count > GapsShown)
                EditorGUILayout.LabelField($"and {shown.Count - GapsShown} more{(state.showPrediction ? ", all marked in the Scene view" : "")}", EditorStyles.miniLabel);
        }

        void MeasurePrediction(LightProbes probes)
        {
            RefreshBeforeRun();
            ClearPrediction();
            var positions = probes.positions;
            var baked = probes.bakedProbes;
            var light = new SphericalHarmonicsL2[positions.Length];
            var occlusion = new Vector4[positions.Length];
            // At a probe's own place the interpolation is the probe: its probe occlusion, which the baked data does not hand out.
            LightProbes.CalculateInterpolatedLightAndOcclusionProbes(positions, light, occlusion);
            predictionDark = new HashSet<int>(BakedProbeCheck.Run(positions, baked, Lightmapping.Tetrahedralize).Select(finding => finding.index));
            try
            {
                prediction = ProbeBakedPrediction.Measure(positions, baked, occlusion, predictionDark, Lightmapping.Tetrahedralize, (index, count) =>
                {
                    EditorUtility.DisplayProgressBar("Light probes", $"Interpolation: probes taken out, set {index + 1} of {count}", (float)index / count);
                });
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            var zoneBoxes = DarkZoneBoxes();
            foreach (var probe in prediction.probes)
                probe.room = BakedProbeCheck.RoomAt(probe.position, zoneBoxes);
            try
            {
                predictionReachability = new List<(Scene, ProbeGapReachability)>();
                var activeScene = SceneManager.GetActiveScene();
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var scene = SceneManager.GetSceneAt(i);
                    if (!scene.isLoaded)
                        continue;
                    EditorUtility.DisplayProgressBar("Light probes", $"Reachable floors and objects: {scene.name}", (float)i / SceneManager.sceneCount);
                    var rules = scene == activeScene ? Rules : ProjectRules.WithAreas(ProbeAreaSet.Load(scene.path).Resolve(scene));
                    predictionReachability.Add((scene, ProbeGapReachability.Capture(scene, rules)));
                }
            }
            catch (System.InvalidOperationException error)
            {
                ClearPrediction();
                SetStatus($"Interpolation reachability could not be captured: {error.Message}", true);
                return;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            gaps = null;
            gapRoom = null;
            state.showPrediction = true;
            // The measurement is this bake's: the next one drops it.
            Bakes(OnBaked, true);
        }

        bool JudgePrediction()
        {
            ProbeBakedPrediction.Judge(prediction, predictionDark, state.predictRedundant, state.predictUndersampled);
            // A wall between two probes: a probe in the middle would not mend the leak. Colliders stand for the walls, as in the inspector.
            // Use the same connected floors as placement and the real player capsule. Actual spatial-probe users also need
            // diagnostics outside the NavMesh and above the player's height. This only filters gaps; it deletes no probes.
            try
            {
                gaps = ProbeBakedPrediction.Gaps(prediction, state.predictGapLength,
                    (from, to) => Physics.Linecast(from, to, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore), state.predictUndersampled,
                    reached: at => predictionReachability != null && predictionReachability.Any(scene => scene.reach.Reached(at)));
            }
            catch (System.InvalidOperationException error)
            {
                // A region over the surface's column limit must not retry and throw on every repaint or appear as zero gaps.
                ClearPrediction();
                SetStatus($"Interpolation reachability could not be measured: {error.Message}", true);
                SceneView.RepaintAll();
                return false;
            }
            var zoneBoxes = DarkZoneBoxes();
            foreach (var gap in gaps)
                gap.room = BakedProbeCheck.RoomAt(gap.at, zoneBoxes);
            predictionJudgedUndersampled = state.predictUndersampled;
            predictionJudgedRedundant = state.predictRedundant;
            predictionJudgedLength = state.predictGapLength;
            SceneView.RepaintAll();
            return true;
        }

        void ClearPrediction()
        {
            prediction = null;
            predictionDark = null;
            predictionReachability = null;
            gaps = null;
            gapRoom = null;
        }

        void InvalidatePrediction(ref ObjectChangeEventStream stream)
        {
            if (predictionReachability == null)
                return;
            // Include standalone probeAnchor transforms and custom proxy volumes, while ignoring asset events from the
            // temporary NavMeshData created during capture. Such events must not erase a measurement just completed.
            foreach (var entry in predictionReachability)
            {
                if (entry.scene.IsValid() && !ProbeSceneChanges.Affects(ref stream, entry.scene, probeUsers: true))
                    continue;
                ClearPrediction();
                RequestRepaint?.Invoke();
                SceneView.RepaintAll();
                return;
            }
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
