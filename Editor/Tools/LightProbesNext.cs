// LightProbesNext.cs — what to do next in the Light Probes tab, as one line under the header: the tab's work goes Areas,
// Calculate, the result into the Draft, the draft written to a group, a bake in Unity, the bake checked and the draft refined
// from it; areas the project lost are answered for, and a Volume area with no bounds put right, first. LightProbesNext decides the line from a few facts (pure, tested); the tab reads the facts and draws it.

using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    // The next thing to do, from what the tab holds now.
    internal static class LightProbesNext
    {
        internal enum Kind { None, Areas, Volume, Calculate, Take, Write, Bake, Check, Refine }

        internal struct Facts
        {
            // A calculation is going on.
            public bool running;
            // The project lost areas of this scene that this computer still has (ProbeAreaSet.Lost), and the user did not answer.
            public bool areasLost;
            // The enabled Volume area has no bounds: no calculation starts.
            public bool volumeEmpty;
            // A result stands, of the scene as it was before a change, and whether the draft can take it and took it.
            public bool hasResult, stale, canTake, taken;
            public int draftProbes;
            // The draft changed since it was last written or loaded, as far as this session saw.
            public bool unwritten;
            // A group was written with no bake since; the baked probes of the scene; the two checks of the bake, each made or
            // not; what they found that a refinement acts on: dark probes, gaps, unneeded probes that can go.
            public bool writtenAfterBake;
            public int baked;
            public bool darkLooked, interpolationMeasured;
            public int findings;
            // The project lights with Adaptive Probe Volumes: no bake lights the probes of a group.
            public bool probeVolumes;
        }

        internal static Kind Of(Facts facts)
        {
            if (facts.running)
                return Kind.None;
            if (facts.canTake && !facts.taken)
                return Kind.Take;
            if (facts.draftProbes == 0 && facts.hasResult && !facts.stale)
                return Kind.None;
            if (facts.draftProbes == 0)
            {
                if (facts.areasLost)
                    return Kind.Areas;
                return facts.volumeEmpty ? Kind.Volume : Kind.Calculate;
            }
            if (facts.unwritten)
                return Kind.Write;
            if (facts.probeVolumes)
                return Kind.None;
            if (facts.writtenAfterBake || facts.baked == 0)
                return Kind.Bake;
            if (!facts.darkLooked || !facts.interpolationMeasured)
                return Kind.Check;
            return facts.findings > 0 ? Kind.Refine : Kind.None;
        }

        internal static string Words(Kind kind, Facts facts)
        {
            switch (kind)
            {
                case Kind.Areas:
                    return "Next: Restore Areas in step 1, or Don't Restore. This scene's areas are gone from the project, and Calculate would go without them.";
                case Kind.Volume:
                    return "Next: Add Box to the Volume area in step 1, or untick the area. Until then Calculate does not start: the Volume has no bounds.";
                case Kind.Calculate:
                    return facts.stale ? "Next: Calculate again, the scene changed since the result."
                        : "Next: Calculate. The areas of step 1 are optional: without them the whole scene is taken.";
                case Kind.Take: return "Next: Take Result puts the calculated probes into the draft. Until then they are not kept: they go when the window closes, another scene is opened, Play starts or scripts compile.";
                case Kind.Write: return "Next: write the draft to a Light Probe Group (step 3). Until then the scene has none of it.";
                case Kind.Bake: return "Next: save the scene (Ctrl+S) and bake the lighting (Window > Rendering > Lighting), then check it in After a Bake.";
                case Kind.Check:
                    return "Next: Refine the Draft from the Bake (step 4) checks the bake and mends the draft in one step. To look first: " + Checks(facts) + ".";
                case Kind.Refine: return "Next: Refine the Draft from the Bake (step 4), then write it and bake again.";
                default: return null;
            }
        }

        const string MissingCheck = "Find Missing and Unneeded Probes";

        // The checks of the bake not made yet.
        static string Checks(Facts facts)
        {
            if (facts.darkLooked)
                return MissingCheck;
            return facts.interpolationMeasured ? "Find Dark Probes" : "Find Dark Probes, " + MissingCheck;
        }
    }

    internal sealed partial class LightProbesTool
    {
        // The scenes whose draft changed since it was last written to a group or loaded from one: the change is not in the
        // group yet. By scene, not by the draft's object: another scene releases the draft and coming back loads a new one.
        // Known for this session only; a draft of a session before is taken as written until it changes.
        static readonly HashSet<string> UnwrittenDrafts = new HashSet<string>(System.StringComparer.Ordinal);

        // Read once a frame on Layout, as the header's line is.
        LightProbesNext.Kind next;
        string nextWords;

        // A completed empty plan is authoritative for these inputs only. Layout must not plan again to discover that a
        // finding is pinned, missing from the draft, a moving centre, already applied, or has no safe place to go.
        RefinementInputs emptyRefinement;
        int refinementInputsVersion;

        sealed class RefinementInputs
        {
            public ProbeDraft draft;
            public int draftVersion, generation, inputsVersion;
            public ProbeBakedPrediction.Measurement measurement;
            public object dark, darkKinds, gaps;
            public ProbeGeometryIndex geometry;
            public int? room;
            public (float dark, float redundant, float undersampled, float length) thresholds;
        }

        RefinementInputs ReadRefinementInputs(ProbeGeometryIndex geometry) => new RefinementInputs
        {
            draft = draft, draftVersion = draft.version, measurement = prediction,
            generation = predictionGeneration, inputsVersion = refinementInputsVersion,
            dark = dark, darkKinds = predictionDarkKinds, gaps = gaps, geometry = geometry, room = gapRoom?.id,
            thresholds = (state.darkTimes, state.predictRedundant, state.predictUndersampled, state.predictGapLength),
        };

        bool RefinementInputsMatch(RefinementInputs inputs) => draft != null && ReferenceEquals(inputs.draft, draft)
            && inputs.draftVersion == draft.version && ReferenceEquals(inputs.measurement, prediction)
            && inputs.generation == predictionGeneration && inputs.inputsVersion == refinementInputsVersion
            && ReferenceEquals(inputs.geometry, QualityHasRun ? result.QualityCheck.Geometry : null)
            && RefinementFiltersMatch(inputs);

        // What picks the findings a plan acts on: the room, the thresholds and the findings judged by them. A plan made under
        // other filters (changed between its slices) is applied to nothing, empty or not.
        bool RefinementFiltersMatch(RefinementInputs inputs) => !PredictionThresholdsChanged
            && ReferenceEquals(inputs.dark, dark) && ReferenceEquals(inputs.darkKinds, predictionDarkKinds)
            && ReferenceEquals(inputs.gaps, gaps) && inputs.room == gapRoom?.id
            && inputs.thresholds.Equals((state.darkTimes, state.predictRedundant, state.predictUndersampled, state.predictGapLength));

        // A draft notification or a scene/area edit can change applicability without replacing the measurement. The version
        // also prevents a plan made across such an edit from suppressing the hint for the new inputs.
        void RefinementInputsChanged()
        {
            refinementInputsVersion++;
            emptyRefinement = null;
        }

        int RefinementFindings()
        {
            if (emptyRefinement != null && RefinementInputsMatch(emptyRefinement))
                return 0;
            emptyRefinement = null;
            return (dark != null ? dark.Count : 0) + (gaps != null ? gaps.Count : 0) + RedundantFound();
        }

        // A draft's key: its scene's path, or for a scene never saved the scene itself (two untitled scenes are two drafts).
        static string UnwrittenKey(Scene scene, string path) => string.IsNullOrEmpty(path) ? "untitled:" + scene.SessionId() : path;

        string UnwrittenKey() => UnwrittenKey(draftScene, draft.scenePath);

        // A scene saved under a new path takes its draft along, and what is known of that draft with it. The scene left at
        // the old path keeps its own draft file and group: what is known of it stays; only an unsaved scene's key moves.
        static void UnwrittenFollows(Scene scene, string from, string to)
        {
            string key = UnwrittenKey(scene, from);
            if (string.IsNullOrEmpty(from) ? UnwrittenDrafts.Remove(key) : UnwrittenDrafts.Contains(key))
                UnwrittenDrafts.Add(to);
        }

        void DraftIsWritten()
        {
            if (draft != null)
                UnwrittenDrafts.Remove(UnwrittenKey());
        }

        void DraftIsNotWritten()
        {
            if (draft != null)
                UnwrittenDrafts.Add(UnwrittenKey());
        }

        // Whether the draft holds what its group does not. An edit, and every Undo of the editor, marks it unwritten: the group
        // itself says whether it is, asked once for a version of the draft.
        bool DraftUnwritten()
        {
            if (draft == null || !UnwrittenDrafts.Contains(UnwrittenKey()))
                return false;
            var asked = (draft, draft.version, draft.writeTarget);
            if (!heldAskedFor.Equals(asked))
            {
                heldAskedFor = asked;
                if (draft.probes.Count > 0 && draft.IsHeldBy(draft.writeTarget))
                    DraftIsWritten();
            }
            return UnwrittenDrafts.Contains(UnwrittenKey());
        }

        (ProbeDraft draft, int version, LightProbeGroup target) heldAskedFor;

        void ReadNext()
        {
            var facts = new LightProbesNext.Facts
            {
                running = Calculating,
                areasLost = lostAreas != null,
                volumeEmpty = volumeProblem != null,
                hasResult = result != null,
                stale = result != null && sceneChanged,
                canTake = CanTakeResult,
                taken = result != null && draft != null && draft.takenResultId == result.Id,
                draftProbes = draft != null ? draft.probes.Count : 0,
                unwritten = DraftUnwritten(),
                writtenAfterBake = WrittenAfterBake,
                baked = BakedCount,
                // A refinement looks for the dark probes itself: one that ran through leaves nothing to look for.
                darkLooked = dark != null || refined != null,
                interpolationMeasured = prediction != null,
                findings = RefinementFindings(),
                probeVolumes = probeVolumes,
            };
            next = LightProbesNext.Of(facts);
            nextWords = LightProbesNext.Words(next, facts);
        }

        // A conservative count until Refine has checked applicability. The empty-plan check above is constant time and skips
        // even this scan; no matching, geometry queries or planning are done for the hint on Layout.
        int RedundantFound()
        {
            if (prediction == null)
                return 0;
            int found = 0;
            foreach (var probe in prediction.probes)
                if (probe.verdict == ProbeBakedPrediction.Verdict.Redundant)
                    found++;
            return found;
        }

        static Step StepOf(LightProbesNext.Kind kind)
        {
            switch (kind)
            {
                case LightProbesNext.Kind.Areas:
                case LightProbesNext.Kind.Volume: return Step.Areas;
                case LightProbesNext.Kind.Calculate: return Step.Calculate;
                case LightProbesNext.Kind.Take:
                case LightProbesNext.Kind.Write: return Step.Draft;
                default: return Step.Bake;
            }
        }

        // The line and, where the step it names is not the one shown, the button that opens it; Take Result acts at once.
        void DrawNext()
        {
            if (string.IsNullOrEmpty(nextWords))
                return;
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Line(UiState.NotRun, nextWords);
                if (next == LightProbesNext.Kind.Take)
                {
                    if (UiActions.Row("Take Result", "The calculated probes go into the draft and the Draft step opens.", UiTheme.RowLabelWidth))
                        Later(TakeResultIntoDraft);
                }
                else if (StepOf(next) != (Step)state.step
                    && UiActions.Row("Open", "Open the step this is done in.", UiTheme.RowButtonWidth))
                    SelectStep(StepOf(next));
                GUILayout.FlexibleSpace();
            }
            GUILayout.Space(UiTheme.RowGap);
        }
    }
}
