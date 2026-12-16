// LightProbesNext.cs — what to do next in the Light Probes tab, as one line under the header: the tab's work goes Areas,
// Calculate, the result into the Draft, the draft written to a group, a bake in Unity, the bake checked and the draft refined
// from it. LightProbesNext decides the line from a few facts (pure, tested); the tab reads the facts and draws it.

using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    // The next thing to do, from what the tab holds now.
    internal static class LightProbesNext
    {
        internal enum Kind { None, Calculate, Take, Write, Bake, Check, Refine }

        internal struct Facts
        {
            // A calculation is going on.
            public bool running;
            // A result stands, of the scene as it was before a change, and whether the draft can take it and took it.
            public bool hasResult, stale, canTake, taken;
            public int draftProbes;
            // The draft changed since it was last written or loaded, as far as this session saw.
            public bool unwritten;
            // A group was written with no bake since; the baked probes of the scene; the two checks of the bake, each made or
            // not; what they found that a refinement acts on: dark probes, gaps, redundant probes that can go.
            public bool writtenAfterBake;
            public int baked;
            public bool darkLooked, interpolationMeasured;
            public int findings;
        }

        internal static Kind Of(Facts facts)
        {
            if (facts.running)
                return Kind.None;
            if (facts.canTake && !facts.taken)
                return Kind.Take;
            if (facts.draftProbes == 0)
                return !facts.hasResult || facts.stale ? Kind.Calculate : Kind.None;
            if (facts.unwritten)
                return Kind.Write;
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
                case Kind.Calculate:
                    return facts.stale ? "Next: Calculate again, the scene changed since the result."
                        : "Next: Calculate. The areas of step 1 are optional: without them the whole scene is taken.";
                case Kind.Take: return "Next: take the result into the draft.";
                case Kind.Write: return "Next: write the draft to a LightProbeGroup (step 3).";
                case Kind.Bake: return "Next: bake the lighting in Unity (Window > Rendering > Lighting), then check it in After a Bake.";
                case Kind.Check: return "Next: check the bake (step 4): " + Checks(facts) + ".";
                case Kind.Refine: return "Next: Refine the Draft from the Bake (step 4), then write it and bake again.";
                default: return null;
            }
        }

        // The checks of the bake not made yet.
        static string Checks(Facts facts)
        {
            if (facts.darkLooked)
                return "Measure Interpolation";
            return facts.interpolationMeasured ? "Find Dark Probes" : "Find Dark Probes, Measure Interpolation";
        }
    }

    internal sealed partial class LightProbesTool
    {
        // The scenes whose draft changed since it was last written to a group or loaded from one: the change is not in the
        // group yet. By scene, not by the draft's object: leaving the tab releases the draft and coming back loads a new one.
        // Known for this session only; a draft of a session before is taken as written until it changes.
        static readonly HashSet<string> UnwrittenDrafts = new HashSet<string>(System.StringComparer.Ordinal);

        // Read once a frame on Layout, as the header's line is.
        LightProbesNext.Kind next;
        string nextWords;

        // A draft's key: its scene's path, or for a scene never saved the scene itself (two untitled scenes are two drafts).
        static string UnwrittenKey(Scene scene, string path) => string.IsNullOrEmpty(path) ? "untitled:" + scene.handle : path;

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

        void ReadNext()
        {
            var facts = new LightProbesNext.Facts
            {
                running = run != null,
                hasResult = result != null,
                stale = result != null && sceneChanged,
                canTake = CanTakeResult,
                taken = result != null && draft != null && draft.takenResultId == result.Id,
                draftProbes = draft != null ? draft.probes.Count : 0,
                unwritten = draft != null && UnwrittenDrafts.Contains(UnwrittenKey()),
                writtenAfterBake = WrittenAfterBake,
                baked = BakedCount,
                darkLooked = dark != null,
                interpolationMeasured = prediction != null,
                findings = (dark != null ? dark.Count : 0) + (gaps != null ? gaps.Count : 0) + RedundantFound(),
            };
            next = LightProbesNext.Of(facts);
            nextWords = LightProbesNext.Words(next, facts);
        }

        // The probes the measurement found redundant, in every room and with the results folded: what a refinement takes out
        // is of them. A plain count, cheap enough for every Layout.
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
                    if (UiActions.Row("Take", "Take Result: the calculated probes go into the draft and the Draft step opens.", UiTheme.RowButtonWidth))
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
