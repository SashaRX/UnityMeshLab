// LightProbesRefine.cs — After a Bake: the draft refined from what the baked probes hold, in one step (ProbeBakedRefine). One
// button and one job of the tab: the bake is measured if it was not yet (LightProbesPrediction.cs), dark probes of the draft
// are moved toward the light or taken out, the redundant probes that can go at once are taken out, a probe is added at each
// gap. One Undo step. Where the last Calculate measured its whole set by the common measure (ProbeQuality), the draft is
// measured the same way before and after, and both are shown. The scene is not changed until the draft is written.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    internal sealed partial class LightProbesTool
    {
        const string NoDraftReason = "The draft of this scene is not ready yet.";

        // What the last refinement did, and the draft by the common measure before and after it (null: not measured).
        string refined;
        ProbeQualityReport refinedBefore, refinedAfter;

        // ── The settings column ──

        void DrawRefineSettings(string noBake)
        {
            string blockedBy = noBake ?? RefineBlockedBy;
            if (UiActions.Primary("Refine the Draft from the Bake", "Checks the bake if it was not checked yet, then changes the draft in one Undo step: a dark probe "
                    + "(black, or darker than its neighbours and inside geometry) is moved to the first free place in sight of a lit probe next to it, or taken out "
                    + "where it stands inside geometry with no such place; the unneeded probes that can go at once are taken out; a probe is added where one is "
                    + "missing. Pinned probes stay. Write the draft and bake, then refine again for what is left.", blockedBy))
                Later(RefineFromBake);
            UiStatus.Note("Moves or removes the dark probes of the draft, takes out the unneeded ones and adds the missing ones. The scene changes when you write the "
                + "draft (step 3).");
            // Read on Layout: the pane beside may drop a room no longer listed between two events of a frame.
            if (Event.current.type == EventType.Layout)
                refinesRoom = gapRoom?.label;
            if (refinesRoom != null)
                UiStatus.Line(UiState.Warning, RefinesOneRoomWords(refinesRoom));
            UiStatus.Note(refined);
            if (refinedBefore != null && refinedAfter != null)
                UiStatus.Line(ProbeResultSummary.QualityNotWorse(refinedBefore, refinedAfter) ? UiState.Ok : UiState.Warning,
                    ProbeResultSummary.QualityChange(refinedBefore, refinedAfter),
                    "The draft against the places of the player, the objects and the walls of the last Calculate, with the probes joined as Unity will.");
        }

        // The room the refinement is limited to, in words; null: the whole draft.
        string refinesRoom;

        // The room chosen for the list limits the refinement too: said where its button is, or a whole draft seems refined.
        internal static string RefinesOneRoomWords(string room) =>
            (room == BakedProbeCheck.Room.Outside.label ? "Only the probes in no room are refined. They are" : $"Only this room is refined: {room}. It is")
            + " chosen under Room, over the list of missing probes; choose Every room there to refine the whole draft.";

        string RefineBlockedBy
        {
            get
            {
                if (WrittenAfterBake)
                    return WrittenAfterBakeReason;
                return DraftNotBaked() ?? JobBlockedBy;
            }
        }

        // Why the draft is not the set of probes the bake is of (null: it is): the empty one, or another group's. Refined, it would
        // take the missing probes of the bake and nothing else, and written to the baked group it would put those few in place of
        // the whole of it. Counted once a change of the draft or of the bake; a refusal is looked at again every second, since a
        // bake may write over the same data.
        string draftNotBaked;
        (ProbeDraft draft, int version, ProbeBakedPrediction.Measurement measurement, LightProbes baked) draftNotBakedFor;
        double draftNotBakedAt;

        string DraftNotBaked(bool again = false)
        {
            if (draft == null)
                return NoDraftReason;
            var probes = LightmapSettings.lightProbes;
            var asked = (draft, draft.version, prediction, probes);
            double now = EditorApplication.timeSinceStartup;
            if (!again && draftNotBakedFor.Equals(asked) && (draftNotBaked == null || now < draftNotBakedAt + GroupsCountSeconds))
                return draftNotBaked;
            draftNotBakedFor = asked;
            draftNotBakedAt = now;
            var positions = prediction != null ? prediction.probes.Select(probe => probe.position).ToArray()
                : probes != null ? probes.positions : Array.Empty<Vector3>();
            draftNotBaked = DraftNotBakedWords(draft.probes.Count, draft.IndicesAt(positions).Where(index => index >= 0).Distinct().Count());
            return draftNotBaked;
        }

        // By how many of the draft's probes stand where a baked one does. A draft edited after the bake still holds most of them; of
        // another group, or of a new calculation, it holds few.
        internal static string DraftNotBakedWords(int probes, int baked)
        {
            if (probes == 0)
                return "The draft is empty: open the baked group in it first (Edit in Groups, or Load Group in step 3).";
            return 2 * baked >= probes ? null
                : $"The draft is not the group that was baked: {baked} of its {MeshValidation.Plural(probes, "probe", "probes")} stand where a baked one does. Open the baked "
                    + "group in it first (Edit in Groups), or write this draft and bake.";
        }

        // Counts the times what a refinement did was dropped: a job that started before the last of them shows nothing.
        int refinementsForgotten;

        void ForgetRefinement()
        {
            refinementsForgotten++;
            refined = null;
            refinedBefore = null;
            refinedAfter = null;
        }

        // ── The job ──

        // The bake's measurement when there is none yet, the draft by the common measure before, the change of the draft (in
        // slices), the draft by the common measure after. A bake that ends meanwhile stops it, as it stops the checks.
        void RefineFromBake()
        {
            var probes = LightmapSettings.lightProbes;
            if (draft == null || prediction == null && (probes == null || probes.count == 0))
                return;
            bakedError = DraftNotBaked(again: true);
            if (bakedError != null)
            {
                Repaint();
                return;
            }
            ForgetRefinement();
            int forgotten = refinementsForgotten;
            var of = draft;
            int version = draft.version;
            int generation = predictionGeneration;
            int applied = -1;
            var check = QualityHasRun ? result.QualityCheck : null;
            var scene = draftScene;
            ProbeQualityReport before = null, after = null;
            ProbeBakedRefine.Outcome? done = null;
            var job = new UiJob(ToolName);
            var predictionRun = prediction == null ? AddPredictionPhases(job, probes) : null;
            bool Current() => of != null && ReferenceEquals(of, draft) && generation == predictionGeneration && forgotten == refinementsForgotten;
            if (check != null)
                AddDraftQualityPhases(job, "before the refinement", of, check, scene, Current, value => before = value);
            job.InSlices("Refining the draft from the bake", () => RefineSteps(of, version, generation, predictionRun, check?.Geometry, () => before = null, value =>
            {
                done = value;
                applied = of.version;
            }));
            // The measure after is of the draft as the refinement left it: a draft edited since then is measured by Measure.
            if (check != null)
                AddDraftQualityPhases(job, "after the refinement", of, check, scene,
                    () => Current() && of.version == applied && before != null && done.HasValue && done.Value.Changed, value => after = value);
            job.Then((outcome, error) =>
            {
                // A bake that ended meanwhile, or another scene, dropped what was shown: nothing of this job is shown over it.
                if (!Current())
                {
                    if (generation == predictionGeneration && forgotten == refinementsForgotten)
                        SayDraftPutAway(outcome, done);
                    return;
                }
                if (outcome == UiJobOutcome.Failed)
                    bakedError = "Refinement: " + error?.Message;
                if (!done.HasValue)
                    return;
                refined = done.Value.Summary();
                // An edit after applying the plan, even while quality ran, makes the comparison one of other probes.
                bool compared = after != null && of.version == applied;
                refinedBefore = compared ? before : null;
                refinedAfter = compared ? after : null;
                Repaint();
            });
            StartBakeCheck(job, "The refinement could not start.");
        }

        // The bake's findings stand, but the draft the job was for was put away: its scene was closed or saved over another one's
        // draft. What was changed before that is in its file; a change that did not come is said.
        void SayDraftPutAway(UiJobOutcome outcome, ProbeBakedRefine.Outcome? done)
        {
            if (done.HasValue)
                refined = done.Value.Summary();
            else if (outcome != UiJobOutcome.Cancelled)
                bakedError = "The draft was put away before it was refined, so nothing was changed: its scene was closed or saved over another one. Refine it again.";
            Repaint();
        }

        // A measure of the draft by the common measure as two phases of a job: Unity's tetrahedra and the colliders in steps on
        // the main thread, the tetrahedra's lookup, the places and the objects on a worker. The draft's probes are read when the phase starts.
        static void AddDraftQualityPhases(UiJob job, string measure, ProbeDraft of, ProbeQualityCheck check, Scene scene, Func<bool> wanted, Action<ProbeQualityReport> take)
        {
            ProbeQuality.Preparing preparing = null;
            job.InSlices($"The draft {measure}: Unity joins the probes", () =>
                {
                    preparing = wanted() ? DraftQualityPreparing(of.probes.Select(probe => probe.position).Distinct().ToArray(),
                        of.probes.Where(ProbeMovingCentres.IsCentre).Select(probe => probe.position).ToArray(), DraftOpenings(of), check, scene) : null;
                    return preparing != null ? preparing.Steps() : Enumerable.Repeat(1f, 1).GetEnumerator();
                })
                .OnWorker($"The draft {measure}: the places and the objects", worker =>
                {
                    if (preparing != null)
                        take(ProbeQuality.Evaluate(preparing.Finish(), check.Receivers, check.Geometry, check.Barrier, check.Settings, worker.Token));
                });
        }

        // ── The change of the draft ──

        // In slices on the main thread (the colliders are Unity's), the draft changed in the last of them, in one Undo step.
        // Geometry inside which a probe stands: a collider at its place, and the rendered geometry of the last Calculate where
        // there is one (a model with no collider holds a probe as well). The gaps are the ones at the thresholds set now, of the
        // room chosen if one is. `edited`: the draft changed since the job started, so the measure before is of other probes.
        IEnumerator<float> RefineSteps(ProbeDraft of, int version, int generation, PredictionRun run, ProbeGeometryIndex geometry, Action edited,
            Action<ProbeBakedRefine.Outcome> take)
        {
            if (of == null || !ReferenceEquals(of, draft) || generation != predictionGeneration)
                yield break;
            if (run != null && run.measuring?.Result != null)
                TakePrediction(run);
            // Another draft loaded meanwhile: the refinement was asked for the one that was there.
            if (prediction == null || predictionDarkKinds == null)
                yield break;
            var measurement = prediction;
            bool Current() => of != null && ReferenceEquals(of, draft) && generation == predictionGeneration && ReferenceEquals(measurement, prediction);
            yield return 0f;
            if (!Current())
                yield break;
            if (gaps == null || PredictionThresholdsChanged)
                JudgePrediction();
            yield return .1f;
            if (!Current())
                yield break;
            // Read after the slices above: the window stays live between them, and an edit there is an edit since the job started.
            int planned = of.version;
            if (planned != version)
                edited();
            var inputs = ReadRefinementInputs(geometry);
            var at = of.IndicesAt(measurement.probes.Select(probe => probe.position).ToList());
            var inCollider = ProbeRun.ColliderTest(draftScene);
            var path = new ProbeRefinePath(draftScene, geometry);
            var zoneBoxes = predictionRooms;
            UiJob.Doing("the refinement planned");
            Func<int, bool> inRoom = null;
            if (gapRoom != null)
            {
                int room = gapRoom.Value.id;
                inRoom = index => measurement.probes[index].room.id == room;
            }
            ProbeBakedRefine.Plan plan = null;
            using (var planning = ProbeBakedRefine.MakeSteps(measurement, predictionDarkKinds, of, at, ShownGaps().ToList(), inRoom,
                place => inCollider(place) || geometry != null && !geometry.IsFree(place, ProbeRun.ClearanceRadius),
                path.Blocked, place => BakedProbeCheck.RoomAt(place, zoneBoxes).id, null, made => plan = made, path.ExitBlockedOnceRead, () => path.Waits))
                // MakeSteps holds draft indices across yields: validate before it reads one, not only before applying the plan.
                while (Current() && of.version == planned && planning.MoveNext())
                {
                    float share = .1f + planning.Current * .8f;
                    // A mesh a dark probe stands in is read once, its triangles gone through on a worker.
                    if (path.Waits)
                        using (var reading = path.ReadWanted())
                            while (Current() && of.version == planned && reading.MoveNext())
                                yield return share;
                    yield return share;
                }
            // The window stays live between the slices: a draft edited or a bake's findings dropped meanwhile takes no plan made
            // for what was there.
            if (!Current())
                yield break;
            if (of.version != planned)
            {
                SetDraftMessage("The draft changed while its refinement was planned: nothing was changed. Refine it again.", true);
                yield break;
            }
            // The room, the thresholds or the findings changed between the slices: the plan acts on findings no longer
            // shown. An empty one is still told (and not remembered, ApplyRefinement); one that would change the draft is not applied.
            if (!plan.Empty && !RefinementFiltersMatch(inputs))
            {
                SetDraftMessage("The room, the thresholds or the bake's findings changed while the refinement was planned: nothing was changed. Refine it again.", true);
                yield break;
            }
            take(ApplyRefinement(measurement, at, plan, inputs));
            yield return 1f;
        }

        ProbeBakedRefine.Outcome ApplyRefinement(ProbeBakedPrediction.Measurement measurement, int[] at, ProbeBakedRefine.Plan plan, RefinementInputs inputs)
        {
            if (plan.Empty)
            {
                // The filters or scene may have changed between planning slices. An empty plan for the old inputs says
                // nothing about the new ones; cancellation and stale plans never reach this point.
                emptyRefinement = RefinementInputsMatch(inputs) ? inputs : null;
                var none = new ProbeBakedRefine.Outcome(0, 0, plan.Count(ProbeBakedRefine.DarkAct.Left), 0, 0);
                SetDraftMessage(none.Summary(), false);
                return none;
            }
            Undo.RecordObject(draft, "Refine the draft from the bake");
            var outcome = ProbeBakedRefine.Apply(draft, measurement, at, plan);
            DraftChanged();
            SetDraftMessage(outcome.Summary() + " Write the draft and bake to see the light.", false);
            SceneView.RepaintAll();
            return outcome;
        }

    }
}
