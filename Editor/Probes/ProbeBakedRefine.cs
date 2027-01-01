using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.MeshLab
{
    // After a bake: the draft refined in one step from what the baked probes hold. Three things, all read from one measurement of
    // the bake (ProbeBakedPrediction) and the dark probes found in it (BakedProbeCheck):
    //   a dark probe (black, or darker than its neighbours and inside geometry) is moved to the first free place on the way to a
    //     lit probe Unity blends it with, in sight of that probe and in the same room; with no such place it is taken out when it
    //     stands inside geometry and left where it is otherwise;
    //   the redundant probes that can go at once are taken out (ProbeBakedPrediction.TakeOut), none of them beside a dark probe
    //     that was moved or taken out: their error was measured with that probe where it was;
    //   a probe is added in the middle of each gap.
    // The baked data says where a probe is wrong, not what the light is a step away: a moved probe's new place is free and in
    // sight of a lit probe, and the next bake shows its light. Pinned probes and baked probes the draft does not hold stay.
    // Pure data in and out; the draft is changed by Apply alone.
    internal static class ProbeBakedRefine
    {
        internal enum DarkAct
        {
            /// <summary>Moved to a free place in sight of a lit neighbour.</summary>
            Moved,
            /// <summary>Inside geometry with no free place near: deleted from the draft.</summary>
            TakenOut,
            /// <summary>Not inside geometry and no better place near: stays where it is.</summary>
            Left,
        }

        internal sealed class DarkStep
        {
            /// <summary>The probe's index in the bake.</summary>
            public int index;
            public DarkAct act;
            /// <summary>Where a moved probe goes.</summary>
            public Vector3 to;
            /// <summary>The lit probe of the bake a moved probe goes toward.</summary>
            public int toward = -1;
            public BakedProbeCheck.Darkness kind;
        }

        internal sealed class Settings
        {
            /// <summary>A dark probe is tried this far apart on the way to a lit neighbour, metres.</summary>
            public float Step = .25f;
            /// <summary>The farthest a dark probe is moved, metres.</summary>
            public float MaxMove = 1.5f;
            /// <summary>A moved probe keeps this far from every other probe, metres.</summary>
            public float Spacing = .5f;
        }

        internal sealed class Plan
        {
            public List<DarkStep> dark = new List<DarkStep>();
            /// <summary>The redundant probes of the bake to take out.</summary>
            public List<int> redundant = new List<int>();
            public List<ProbeBakedPrediction.Gap> gaps = new List<ProbeBakedPrediction.Gap>();

            public int Count(DarkAct act) => dark.Count(step => step.act == act);
            public bool Empty => redundant.Count == 0 && gaps.Count == 0 && dark.All(step => step.act == DarkAct.Left);
        }

        /// <summary>What Apply did to the draft, in numbers.</summary>
        internal readonly struct Outcome
        {
            public readonly int moved, darkTakenOut, left, redundant, added;

            public Outcome(int moved, int darkTakenOut, int left, int redundant, int added) =>
                (this.moved, this.darkTakenOut, this.left, this.redundant, this.added) = (moved, darkTakenOut, left, redundant, added);

            public bool Changed => moved + darkTakenOut + redundant + added > 0;

            public string Summary()
            {
                var parts = new List<string>();
                if (moved > 0)
                    parts.Add($"{Plural(moved, "dark probe", "dark probes")} moved toward the light");
                if (darkTakenOut > 0)
                    parts.Add($"{Plural(darkTakenOut, "dark probe", "dark probes")} inside geometry taken out");
                if (redundant > 0)
                    parts.Add($"{Plural(redundant, "unneeded probe", "unneeded probes")} taken out");
                if (added > 0)
                    parts.Add($"{Plural(added, "probe", "probes")} added where one was missing");
                string done = parts.Count > 0 ? "Refined from the bake: " + string.Join(", ", parts) + "." : "The bake asks for no change of the draft.";
                return left > 0 ? $"{done} {Plural(left, "dark probe has", "dark probes have")} no better place near and stayed." : done;
            }

            private static string Plural(int count, string one, string many) => $"{count} {(count == 1 ? one : many)}";
        }

        public const string MovedReason = "Moved after a bake: it came out dark, toward a lit probe";

        /// <summary>
        /// What to do with each dark probe of the bake. `dark`: the dark probes with their kind. `keep`: a probe that stays
        /// whatever it is (pinned, not in the draft). `solid`: a place inside geometry. `blocked`: something stands between two
        /// places. `roomAt`: the room a place is in (null: rooms are not told apart). A probe only darker than its neighbours and
        /// not inside geometry is lit, in a shadow: it gets no step. `others`: probes the bake does not hold (the draft's, added
        /// or moved since it); a moved probe keeps its distance from them as from the bake's. `exitBlocked`: checks the path
        /// from a point inside geometry, allowing it to leave its starting solid but not cross another wall. Callers with real
        /// geometry must supply this check; the point and visibility predicates alone cannot identify the starting solid.
        /// </summary>
        public static List<DarkStep> PlanDark(ProbeBakedPrediction.Measurement measurement, IReadOnlyDictionary<int, BakedProbeCheck.Darkness> dark,
            Func<int, bool> keep, Func<Vector3, bool> solid, Func<Vector3, Vector3, bool> blocked, Func<Vector3, int> roomAt = null, Settings settings = null,
            IEnumerable<Vector3> others = null, Func<Vector3, Vector3, bool> exitBlocked = null)
        {
            var steps = new List<DarkStep>();
            var places = measurement.probes.Select(probe => (Vector3?)probe.position).ToList();
            if (others != null)
                places.AddRange(others.Select(place => (Vector3?)place));
            var planning = PlanDarkSteps(measurement, dark, keep, solid, blocked, roomAt, settings, steps, places, null, exitBlocked);
            while (planning.MoveNext())
            {
                // Run to its end: the steps are in the list.
            }
            return steps;
        }

        // The same a dark probe a step, for a job's slices (the queries of geometry are the caller's and may be slow): yields
        // the share of the dark probes looked at.
        private static IEnumerator<float> PlanDarkSteps(ProbeBakedPrediction.Measurement measurement, IReadOnlyDictionary<int, BakedProbeCheck.Darkness> dark,
            Func<int, bool> keep, Func<Vector3, bool> solid, Func<Vector3, Vector3, bool> blocked, Func<Vector3, int> roomAt, Settings settings, List<DarkStep> steps,
            List<Vector3?> places, int[] draftAt, Func<Vector3, Vector3, bool> exitBlocked, Func<bool> waits = null)
        {
            var moves = settings ?? new Settings();
            if (dark == null)
                yield break;
            // Current occupied places, indexed by the draft when one is supplied, by the bake otherwise. A move updates its
            // slot, a deletion empties it; indices stay stable while the rest of the plan is made.
            var indices = dark.Keys.Where(index => index >= 0 && index < measurement.probes.Count).OrderBy(index => index).ToList();
            for (int i = 0; i < indices.Count; i++)
            {
                int index = indices[i];
                int placeIndex = draftAt == null ? index : draftAt[index];
                if (placeIndex >= 0 && places[placeIndex].HasValue && (keep == null || !keep(index)))
                {
                    DarkStep step;
                    bool again;
                    do
                    {
                        step = PlanOne(measurement, dark, index, placeIndex, places, solid, blocked, roomAt, moves, exitBlocked);
                        again = waits != null && waits();
                        if (again)
                            yield return (float)i / indices.Count;
                    } while (again);
                    if (step != null)
                    {
                        steps.Add(step);
                        if (step.act == DarkAct.Moved)
                            places[placeIndex] = step.to;
                        else if (step.act == DarkAct.TakenOut)
                            places[placeIndex] = null;
                    }
                }
                yield return (i + 1f) / indices.Count;
            }
        }

        // One dark probe's step; null for a lit probe in a shadow (darker than its neighbours, not inside geometry).
        private static DarkStep PlanOne(ProbeBakedPrediction.Measurement measurement, IReadOnlyDictionary<int, BakedProbeCheck.Darkness> dark, int index,
            int placeIndex, List<Vector3?> places, Func<Vector3, bool> solid, Func<Vector3, Vector3, bool> blocked, Func<Vector3, int> roomAt, Settings settings,
            Func<Vector3, Vector3, bool> exitBlocked)
        {
            var at = places[placeIndex].Value;
            bool inside = solid(at);
            if (dark[index] == BakedProbeCheck.Darkness.Darker && !inside)
                return null;
            var step = new DarkStep { index = index, kind = dark[index], act = inside ? DarkAct.TakenOut : DarkAct.Left };
            foreach (int lit in measurement.neighbours[index].Where(other => Lit(measurement, dark, other, solid))
                .OrderBy(other => (measurement.probes[other].position - at).sqrMagnitude).ThenBy(other => other))
            {
                if (!Place(at, measurement.probes[lit].position, placeIndex, places, solid, blocked, roomAt, settings, exitBlocked, out var to))
                    continue;
                (step.act, step.to, step.toward) = (DarkAct.Moved, to, lit);
                break;
            }
            return step;
        }

        // A probe to go toward: one the bake did not find dark, or one only darker than its neighbours that stands outside
        // geometry (lit, in a shadow: the same reading that gives such a probe no step of its own).
        private static bool Lit(ProbeBakedPrediction.Measurement measurement, IReadOnlyDictionary<int, BakedProbeCheck.Darkness> dark, int index,
            Func<Vector3, bool> solid) =>
            !dark.TryGetValue(index, out var kind) || (kind == BakedProbeCheck.Darkness.Darker && !solid(measurement.probes[index].position));

        // The first place on the way from a dark probe to a lit one that is outside geometry: taken when the lit probe is seen
        // from it, it is in the dark probe's room and no other probe stands within the spacing. The first free place and no
        // further: beyond it the way may go through another wall. A probe inside geometry goes through it to that place; a
        // probe that stands outside geometry goes through none, so geometry on its way ends the way.
        private static bool Place(Vector3 from, Vector3 lit, int index, List<Vector3?> places, Func<Vector3, bool> solid, Func<Vector3, Vector3, bool> blocked,
            Func<Vector3, int> roomAt, Settings settings, Func<Vector3, Vector3, bool> exitBlocked, out Vector3 to)
        {
            to = from;
            float length = (lit - from).magnitude;
            float reach = Mathf.Min(settings.MaxMove, length - settings.Spacing);
            if (settings.Step <= 0f || reach < settings.Step)
                return false;
            var direction = (lit - from) / length;
            bool inside = solid(from);
            for (float moved = settings.Step; moved <= reach + 1e-4f; moved += settings.Step)
            {
                var place = from + direction * moved;
                if (solid(place))
                {
                    if (inside)
                        continue;
                    return false;
                }
                if (!Reached(from, inside, place, lit, blocked, roomAt, exitBlocked) || Crowded(place, index, places, settings.Spacing))
                    return false;
                to = place;
                return true;
            }
            return false;
        }

        // A free place a dark probe may go to: the lit probe is seen from it, it is in the probe's room, and nothing stands
        // between it and a probe outside geometry (a wall thinner than a step has no place of the way inside it). The way of a
        // probe inside geometry needs a separate path test that allows its first exit without skipping any later wall.
        private static bool Reached(Vector3 from, bool inside, Vector3 place, Vector3 lit, Func<Vector3, Vector3, bool> blocked, Func<Vector3, int> roomAt,
            Func<Vector3, Vector3, bool> exitBlocked)
        {
            if (blocked != null && (blocked(place, lit) || (!inside && blocked(from, place))))
                return false;
            if (inside && exitBlocked != null && exitBlocked(from, place))
                return false;
            return roomAt == null || roomAt(place) == roomAt(from);
        }

        // Another probe than this one within the spacing of a place.
        private static bool Crowded(Vector3 place, int index, List<Vector3?> places, float spacing)
        {
            for (int other = 0; other < places.Count; other++)
                if (other != index && places[other].HasValue && (places[other].Value - place).sqrMagnitude < spacing * spacing)
                    return true;
            return false;
        }

        /// <summary>
        /// The whole plan for a draft. `draftAt`: the draft's probe at each baked probe (-1: none), as ProbeDraft.IndicesAt gives
        /// it. `gaps`: the gaps of the measurement to fill (already narrowed to a room if one is chosen). `inRoom`: whether a
        /// baked probe is in the room chosen (null: every room). What the draft already took from this measurement (its record)
        /// is not taken again: a dark probe moved once and put back by hand stays, and so does a gap with its probe. A gap where
        /// the draft has a probe already (added by hand, or from a measurement of the same bake made anew) gets no second one,
        /// and neither does a gap a dark probe of this plan is moved to within the spacing of.
        /// </summary>
        public static Plan Make(ProbeBakedPrediction.Measurement measurement, IReadOnlyDictionary<int, BakedProbeCheck.Darkness> dark, ProbeDraft draft,
            int[] draftAt, IEnumerable<ProbeBakedPrediction.Gap> gaps, Func<int, bool> inRoom, Func<Vector3, bool> solid, Func<Vector3, Vector3, bool> blocked,
            Func<Vector3, int> roomAt = null, Settings settings = null, Func<Vector3, Vector3, bool> exitBlocked = null)
        {
            Plan plan = null;
            var planning = MakeSteps(measurement, dark, draft, draftAt, gaps, inRoom, solid, blocked, roomAt, settings, made => plan = made, exitBlocked);
            while (planning.MoveNext())
            {
                // Run to its end: the plan is handed to the callback.
            }
            return plan;
        }

        // The same in steps for a job's slices: yields its progress and hands the plan to `take` at the end. `waits`: whether an
        // answer of exitBlocked was none yet, since what it needs is still to be read: the caller reads it before the next
        // step, and the same dark probe is planned again.
        internal static IEnumerator<float> MakeSteps(ProbeBakedPrediction.Measurement measurement, IReadOnlyDictionary<int, BakedProbeCheck.Darkness> dark,
            ProbeDraft draft, int[] draftAt, IEnumerable<ProbeBakedPrediction.Gap> gaps, Func<int, bool> inRoom, Func<Vector3, bool> solid,
            Func<Vector3, Vector3, bool> blocked, Func<Vector3, int> roomAt, Settings settings, Action<Plan> take,
            Func<Vector3, Vector3, bool> exitBlocked = null, Func<bool> waits = null)
        {
            bool same = draft.predictionId == measurement.id;
            // A moving object's centre probe stands in its model on purpose (ProbeMovingCentres): dark there by the bake or
            // not, it is the object's light and is neither moved nor taken out.
            bool Stays(int index) => draftAt[index] < 0 || draft.probes[draftAt[index]].pinned || ProbeMovingCentres.IsCentre(draft.probes[draftAt[index]])
                || inRoom != null && !inRoom(index);
            var plan = new Plan();
            // The bake gives light and neighbours; only the current draft says which places are occupied. Even a probe still
            // matched by IndicesAt may have moved by up to SameSpot. Deleted and moved-away baked positions reserve no space.
            var places = draft.probes.Select(probe => (Vector3?)probe.position).ToList();
            // A dark probe this measurement already moved has its step behind it, wherever the probe is now.
            var settled = new HashSet<int>(same ? draft.predictionTakenOut : Enumerable.Empty<int>());
            var planning = PlanDarkSteps(measurement, dark, index => Stays(index) || settled.Contains(index), solid, blocked, roomAt, settings, plan.dark,
                places, draftAt, exitBlocked, waits);
            while (planning.MoveNext())
                yield return planning.Current * .9f;
            // A probe beside a dark one that moves or goes was measured with it in place: it stays for the next bake's measurement.
            var taken = settled.Concat(plan.dark.Where(step => step.act != DarkAct.Left).Select(step => step.index)).ToList();
            plan.redundant = ProbeBakedPrediction.TakeOut(measurement, Stays, taken);
            var given = same ? new HashSet<long>(draft.predictionAddedGaps) : new HashSet<long>();
            var open = (gaps ?? Enumerable.Empty<ProbeBakedPrediction.Gap>()).Where(gap => !given.Contains(GapKey(measurement, gap))).ToList();
            var filled = draft.IndicesAt(open.Select(gap => gap.at).ToList());
            // A dark probe this plan moves to within the spacing of a gap's place fills that gap: no probe is added beside it.
            // So does a probe the draft has and the bake did not (added or moved since). The bake's own probes do not: the
            // gap was measured with them in place, and a short gap's ends are that near its middle.
            float spacing = (settings ?? new Settings()).Spacing;
            var baked = new HashSet<int>(draftAt.Where(index => index >= 0));
            var beside = plan.dark.Where(step => step.act == DarkAct.Moved).Select(step => step.to)
                .Concat(draft.probes.Where((probe, index) => !baked.Contains(index)).Select(probe => probe.position)).ToList();
            plan.gaps = open.Where((gap, index) => filled[index] < 0 && !beside.Any(place => (place - gap.at).sqrMagnitude < spacing * spacing)).ToList();
            take(plan);
            yield return 1f;
        }

        /// <summary>A gap's key in the draft's record of a measurement.</summary>
        public static long GapKey(ProbeBakedPrediction.Measurement measurement, ProbeBakedPrediction.Gap gap) => (long)gap.from * measurement.probes.Count + gap.to;

        /// <summary>
        /// The plan into the draft: dark probes moved, a probe added at each gap, dark probes inside geometry and redundant
        /// probes deleted (their places stay empty on a recalculation). The draft's record of the measurement takes all of it, so
        /// nothing is taken twice from one bake. `draftAt` is of the draft as it is now. The caller records the Undo step.
        /// </summary>
        public static Outcome Apply(ProbeDraft draft, ProbeBakedPrediction.Measurement measurement, int[] draftAt, Plan plan)
        {
            if (draft.predictionId != measurement.id)
            {
                draft.predictionId = measurement.id;
                draft.predictionTakenOut.Clear();
                draft.predictionAddedGaps.Clear();
            }
            foreach (var step in plan.dark.Where(step => step.act == DarkAct.Moved))
            {
                var probe = draft.probes[draftAt[step.index]];
                draft.Move(new[] { draftAt[step.index] }, step.to - probe.position);
                probe.reason = MovedReason;
            }
            // Added at the end of the list: the indices read before stay those of the probes to delete.
            foreach (var gap in plan.gaps)
            {
                int from = draftAt[gap.from];
                int added = draft.Add(gap.at, from >= 0 ? draft.probes[from].zone : null);
                draft.probes[added].reason = gap.AdditionReason;
                draft.predictionAddedGaps.Add(GapKey(measurement, gap));
            }
            var darkOut = plan.dark.Where(step => step.act == DarkAct.TakenOut).Select(step => step.index).ToList();
            var gone = darkOut.Concat(plan.redundant).Select(index => draftAt[index]).ToList();
            if (gone.Count > 0)
                draft.Delete(gone);
            draft.predictionTakenOut.AddRange(plan.dark.Where(step => step.act != DarkAct.Left).Select(step => step.index).Concat(plan.redundant));
            return new Outcome(plan.Count(DarkAct.Moved), darkOut.Count, plan.Count(DarkAct.Left), plan.redundant.Count, plan.gaps.Count);
        }
    }
}
