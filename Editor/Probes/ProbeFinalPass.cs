using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // The last step of a calculation, over the whole set at once: the rooms' new probes, the open space's and the probes that
    // stay beside them. Each optimizer before it looked at its own probes; this pass looks at what they left between them:
    //   a probe that may go, closer than MergeDistance to another with nothing between the two, is merged into it (taken out):
    //     a probe of the open space beside a room's, two probes of rooms calculated one after another. Two probes of the open
    //     space are left alone: its own optimizer merged them or kept both for a place that needs them;
    //   a probe that may move and stands in a collider is moved to the nearest free place.
    // The pass is held to the common measure (ProbeQuality): the set is measured before and after, and a place of the player or
    // an object that passed before and fails after takes back the changes it leans on (those at a corner of its tetrahedron,
    // else the nearest); after Rounds of that the rest is taken back whole. So the pass leaves no receiver worse than it found
    // it. Pure data in and out; the measuring (Unity's tetrahedra, a worker) is the caller's, between Session's steps.
    internal static class ProbeFinalPass
    {
        /// <summary>Ranks of probes that may go: of a close pair the higher goes, of two equal the later.</summary>
        internal const int Support = 1, Filler = 2;

        internal const string MergedNote = "final pass: merged into a probe {0:0.##} m away";
        internal const string MovedNote = "final pass: moved {0:0.##} m out of a collider";
        internal const string TookNote = "final pass: took a probe {0:0.##} m away, moved {1:0.##} m towards it";

        internal sealed class Probe
        {
            public Vector3 position;
            /// <summary>Null: a probe that stays as it is (kept from the draft, at an opening, a moving leaf's side).</summary>
            public ProbeCandidate candidate;
            public int rank = Filler;
            /// <summary>A probe of the open space: not merged with another of it.</summary>
            public bool street;
        }

        internal sealed class Change
        {
            public ProbeCandidate candidate;
            public Vector3 from;
            /// <summary>Merged: the probe it was merged into. Moved: its new place.</summary>
            public Vector3 to;
            public bool merged;
            public bool applied;
            /// <summary>Merged, on a straight run of two probes of a like weight (ProbeWeights): the probe that stays moves towards the one that goes. Null: it stays where it is.</summary>
            public ProbeCandidate kept;
            public Vector3 keptFrom, keptTo;
            private string _reason, _keptReason;

            public float Distance => (to - from).magnitude;

            public void Apply()
            {
                if (applied)
                    return;
                applied = true;
                _reason = candidate.reason;
                string note = string.Format(CultureInfo.InvariantCulture, merged ? MergedNote : MovedNote, Distance);
                candidate.reason = string.IsNullOrEmpty(_reason) ? note : _reason + "; " + note;
                if (merged)
                    candidate.status = ProbeCandidateStatus.Rejected;
                else
                    candidate.position = to;
                if (kept == null)
                    return;
                _keptReason = kept.reason;
                string took = string.Format(CultureInfo.InvariantCulture, TookNote, Distance, (keptTo - keptFrom).magnitude);
                kept.reason = string.IsNullOrEmpty(_keptReason) ? took : _keptReason + "; " + took;
                kept.position = keptTo;
            }

            public void Undo()
            {
                if (!applied)
                    return;
                applied = false;
                candidate.reason = _reason;
                if (merged)
                    candidate.status = ProbeCandidateStatus.Accepted;
                else
                    candidate.position = from;
                if (kept == null)
                    return;
                kept.reason = _keptReason;
                kept.position = keptFrom;
            }
        }

        internal sealed class Settings
        {
            /// <summary>Probes closer than this with nothing between them are one, metres (the common measure's close pair).</summary>
            public float MergeDistance = ProbeQualityReport.PairDistance;
            /// <summary>How far from a collider a probe in it is tried, metres, the nearest first.</summary>
            public float[] MoveDistances = { .1f, .2f, .35f, .5f };
            /// <summary>Times the changes a failing place leans on are taken back before the rest is taken back whole.</summary>
            public int Rounds = 2;
        }

        // Up first: a probe sunk in a floor or a prop comes out over it.
        private static readonly Vector3[] Directions =
        {
            Vector3.up, Vector3.right, Vector3.left, Vector3.forward, Vector3.back,
            new Vector3(1f, 0f, 1f).normalized, new Vector3(1f, 0f, -1f).normalized, new Vector3(-1f, 0f, 1f).normalized, new Vector3(-1f, 0f, -1f).normalized,
            Vector3.down,
        };

        /// <summary>The set as it stands: the probes that stay and the candidates still accepted, each where it is now.</summary>
        public static Vector3[] Positions(IEnumerable<Probe> probes) =>
            probes.Where(probe => probe.candidate == null || probe.candidate.status == ProbeCandidateStatus.Accepted)
                .Select(probe => probe.candidate != null ? probe.candidate.position : probe.position).Distinct().ToArray();

        /// <summary>
        /// The changes to try, none applied yet. `solid`: a place in a collider. `free`: a place a probe may be moved to.
        /// `separated`: something stands between two places. Without `solid` or `free` nothing is moved; without `separated`
        /// every close pair is in sight. `surroundings`: a place as ProbeWeights reads it; with it the lighter of a close pair
        /// goes and the one that stays stands where ProbeWeights.Place puts it, without it the ranks decide and none moves.
        /// </summary>
        public static List<Change> Plan(IReadOnlyList<Probe> probes, Func<Vector3, bool> solid, Func<Probe, Vector3, bool> free,
            Func<Vector3, Vector3, bool> separated, Settings settings = null, CancellationToken cancel = default, Func<Vector3, float[]> surroundings = null)
        {
            var changes = new List<Change>();
            using (var planning = PlanSteps(probes, solid, free, separated, settings, cancel, changes, surroundings))
            {
                while (planning.MoveNext())
                {
                    // Run to its end: the changes are in the list.
                }
            }
            return changes;
        }

        // The same in steps, for a caller that must not hold the editor (the questions of geometry are the caller's and may be
        // slow): a probe looked at or a close pair a step, the changes added to `changes` as they are found. Yields their count.
        internal static IEnumerator<int> PlanSteps(IReadOnlyList<Probe> probes, Func<Vector3, bool> solid, Func<Probe, Vector3, bool> free,
            Func<Vector3, Vector3, bool> separated, Settings settings, CancellationToken cancel, List<Change> changes, Func<Vector3, float[]> surroundings = null)
        {
            var rules = settings ?? new Settings();
            var at = probes.Select(probe => probe.position).ToArray();
            var cells = new Cells(rules.MergeDistance, at);
            var moved = new HashSet<int>();
            if (solid != null && free != null)
                for (int i = 0; i < probes.Count; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (probes[i].candidate != null && solid(at[i]) && PlanMove(probes[i], i, at, cells, free, rules, changes))
                        moved.Add(i);
                    yield return changes.Count;
                }
            var merges = new Merges(probes, at, cells, free, separated, surroundings, rules);
            foreach (var (_, first, second) in ClosePairs(probes, at, cells, moved, rules, cancel))
            {
                cancel.ThrowIfCancellationRequested();
                var merge = merges.Try(first, second);
                if (merge != null)
                    changes.Add(merge);
                yield return changes.Count;
            }
        }

        // A probe in a collider that may move, to the nearest free place around it.
        private static bool PlanMove(Probe probe, int index, Vector3[] at, Cells cells, Func<Probe, Vector3, bool> free, Settings rules, List<Change> changes)
        {
            if (!TryPlace(probe, index, at, cells, free, rules, out var to))
                return false;
            changes.Add(new Change { candidate = probe.candidate, from = at[index], to = to });
            cells.Move(index, at[index], to);
            at[index] = to;
            return true;
        }

        // The nearest free place around a probe in a collider that crowds no other probe.
        private static bool TryPlace(Probe probe, int index, Vector3[] at, Cells cells, Func<Probe, Vector3, bool> free, Settings rules, out Vector3 to)
        {
            foreach (float distance in rules.MoveDistances)
                foreach (var direction in Directions)
                {
                    to = at[index] + direction * distance;
                    if (free(probe, to) && !cells.Crowded(to, index, at))
                        return true;
                }
            to = at[index];
            return false;
        }

        // The merges of a plan as its close pairs are looked at, the closest first: which probes went, which took one, which moved
        // towards the one it took.
        private sealed class Merges
        {
            private readonly IReadOnlyList<Probe> _probes;
            private readonly Vector3[] _at;
            private readonly Cells _cells;
            private readonly Func<Probe, Vector3, bool> _free;
            private readonly Func<Vector3, Vector3, bool> _separated;
            private readonly Func<Vector3, float[]> _surroundings;
            private readonly Settings _rules;
            // A probe goes once, and a probe another was merged into stays: no chain of merges takes a probe's light further
            // than the merge distance.
            private readonly HashSet<int> _gone = new HashSet<int>();
            private readonly HashSet<int> _kept = new HashSet<int>();
            // A probe moves towards one it took at most once, only while it has taken no other, and takes none after: each
            // change is then taken back on its own, to where its probe stood.
            private readonly HashSet<int> _shifted = new HashSet<int>();
            // A place is read once, and only of a probe in a close pair.
            private readonly Dictionary<int, float[]> _read = new Dictionary<int, float[]>();

            public Merges(IReadOnlyList<Probe> probes, Vector3[] at, Cells cells, Func<Probe, Vector3, bool> free, Func<Vector3, Vector3, bool> separated,
                Func<Vector3, float[]> surroundings, Settings rules)
            {
                _probes = probes;
                _at = at;
                _cells = cells;
                _free = free;
                _separated = separated;
                _surroundings = surroundings;
                _rules = rules;
            }

            private float[] Around(int index)
            {
                if (!_read.TryGetValue(index, out var around))
                    _read[index] = around = _surroundings(_at[index]);
                return around;
            }

            // A close pair: one of the two goes into the other, the merge returned; null when one is gone or moved towards one
            // it took already, the one to go may not or something stands between them. With the places read (two probes that
            // may go) the lighter goes (ProbeWeights), and of two of a like weight on a straight run the one that stays stands
            // between them; else the ranks decide (Goes) and none moves.
            public Change Try(int first, int second)
            {
                if (_gone.Contains(first) || _gone.Contains(second) || _shifted.Contains(first) || _shifted.Contains(second))
                    return null;
                bool weighed = _surroundings != null && _probes[first].candidate != null && _probes[second].candidate != null;
                int goes = Goes(_probes, first, second, _kept);
                // By the ranks alone a pair whose probe may not go is asked nothing more; a weight may still pick the other.
                if ((goes < 0 && !weighed) || (_separated != null && _separated(_at[first], _at[second])))
                    return null;
                float firstWeight = 1f, secondWeight = 1f;
                if (weighed)
                    goes = ByWeight(first, second, goes, out firstWeight, out secondWeight);
                if (goes < 0)
                    return null;
                int stays = goes == first ? second : first;
                _gone.Add(goes);
                bool tookAnother = !_kept.Add(stays);
                var merge = new Change { candidate = _probes[goes].candidate, from = _at[goes], to = _at[stays], merged = true };
                if (!weighed || _free == null || tookAnother)
                    return merge;
                float change = ProbeWeights.Change(Around(first), Around(second));
                var place = ProbeWeights.Place(_at[stays], stays == first ? firstWeight : secondWeight, _at[goes], goes == first ? firstWeight : secondWeight, change);
                if (MayStand(stays, goes, place))
                    Shift(merge, stays, place);
                return merge;
            }

            // Of two probes that may go, their places read: the one that goes, -1 when neither does. The lighter goes, unless
            // another was merged into it (it stays then, and so does the heavier); of two alike the one the ranks gave.
            private int ByWeight(int first, int second, int byRank, out float firstWeight, out float secondWeight)
            {
                firstWeight = ProbeWeights.Weight(_probes[first].candidate.purpose, Around(first));
                secondWeight = ProbeWeights.Weight(_probes[second].candidate.purpose, Around(second));
                // A probe that never goes (at a place of its purpose) is not given up for any weight.
                if (float.IsInfinity(firstWeight) && float.IsInfinity(secondWeight))
                    return -1;
                if (!(firstWeight < secondWeight || secondWeight < firstWeight))
                    return byRank;
                int goes = ProbeWeights.FirstGoes(firstWeight, secondWeight) ? first : second;
                return _kept.Contains(goes) ? -1 : goes;
            }

            // Whether the probe that stays may stand at a place between the two: free, in sight of where it stands, crowding no third.
            private bool MayStand(int stays, int goes, Vector3 place)
            {
                if ((place - _at[stays]).sqrMagnitude < 1e-6f || !_free(_probes[stays], place) || (_separated != null && _separated(_at[stays], place)))
                    return false;
                float reach = _rules.MergeDistance * _rules.MergeDistance;
                return !_cells.Near(place).Any(other => other != stays && other != goes && !_gone.Contains(other) && (_at[other] - place).sqrMagnitude < reach);
            }

            // Two of a like weight on a straight run: the one that stays stands between them, nearer the heavier (ProbeWeights.Place).
            private void Shift(Change merge, int stays, Vector3 place)
            {
                merge.kept = _probes[stays].candidate;
                merge.keptFrom = _at[stays];
                merge.keptTo = place;
                _cells.Move(stays, _at[stays], place);
                _at[stays] = place;
                _shifted.Add(stays);
            }
        }

        // The pairs that may be merged, the closest first.
        private static IEnumerable<(float distance, int first, int second)> ClosePairs(IReadOnlyList<Probe> probes, Vector3[] at, Cells cells, HashSet<int> moved,
            Settings rules, CancellationToken cancel)
        {
            var pairs = new List<(float distance, int first, int second)>();
            for (int i = 0; i < probes.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                // A probe moved a moment ago was put where it crowds none: it is in no pair.
                if (moved.Contains(i))
                    continue;
                pairs.AddRange(cells.Near(at[i])
                    .Where(j => j > i && !moved.Contains(j) && MayMerge(probes[i], probes[j]) && (at[j] - at[i]).sqrMagnitude < rules.MergeDistance * rules.MergeDistance)
                    .Select(j => ((at[j] - at[i]).magnitude, i, j)));
            }
            return pairs.OrderBy(pair => pair.distance).ThenBy(pair => pair.first).ThenBy(pair => pair.second);
        }

        // One of the two may go, and they are not both the open space's.
        private static bool MayMerge(Probe one, Probe other) =>
            (one.candidate != null || other.candidate != null) && !(one.street && other.street);

        // Of a close pair: the one that goes, -1 when it may not. A probe that stays whatever it is does not go; of two that
        // may, the higher rank goes; of two equal, the one no other was merged into (`kept`), else the later. The one chosen
        // does not go when another was merged into it: a probe of a lower rank is not given up for it.
        private static int Goes(IReadOnlyList<Probe> probes, int first, int second, HashSet<int> kept)
        {
            int goes;
            if (probes[first].candidate == null)
                goes = second;
            else if (probes[second].candidate == null)
                goes = first;
            else if (probes[first].rank != probes[second].rank)
                goes = probes[first].rank > probes[second].rank ? first : second;
            else
                goes = kept.Contains(second) && !kept.Contains(first) ? first : second;
            return kept.Contains(goes) ? -1 : goes;
        }

        /// <summary>
        /// The changes the places that passed before and fail now lean on: a merge whose probe was a corner of the place's
        /// tetrahedron before, a move whose probe was one before or is one now; for a place with none, the nearest change (a
        /// move by where its probe stood or stands now, whichever is nearer).
        /// </summary>
        public static List<Change> Blamed(IReadOnlyList<Change> applied, IEnumerable<(Vector3 place, IReadOnlyList<Vector3> before, IReadOnlyList<Vector3> after)> harmed)
        {
            var back = new HashSet<Change>();
            foreach (var (place, before, after) in harmed)
            {
                var own = applied.Where(change => before.Any(corner => Same(corner, change.from)) || (!change.merged && after.Any(corner => Same(corner, change.to)))
                    || (change.kept != null && (before.Any(corner => Same(corner, change.keptFrom)) || after.Any(corner => Same(corner, change.keptTo))))).ToList();
                if (own.Count == 0 && applied.Count > 0)
                    own.Add(applied.OrderBy(change => Away(change, place)).First());
                back.UnionWith(own);
            }
            return applied.Where(back.Contains).ToList();
        }

        private static bool Same(Vector3 one, Vector3 other) => (one - other).sqrMagnitude < 1e-8f;

        // How far a change is from a place, squared: a merge is where its probe stood, a move there or where the probe is now.
        private static float Away(Change change, Vector3 place)
        {
            float from = (change.from - place).sqrMagnitude;
            return change.merged ? from : Mathf.Min(from, (change.to - place).sqrMagnitude);
        }

        // The pass between its measures: made with the plan (applied at once) and the measure before; the caller measures
        // Positions of the set and hands it to Take until Done.
        internal sealed class Session
        {
            private readonly List<Change> _plan;
            private readonly Settings _rules;
            private readonly HashSet<ProbeReceiver> _passed;
            private readonly ProbeLayout.Hull _hullBefore;
            private int _round;

            public ProbeQualityReport Before { get; }
            /// <summary>The set as the pass left it, measured; null when the pass left nothing changed.</summary>
            public ProbeQualityReport After { get; private set; }
            public ProbeQuality.Prepared Prepared { get; private set; }
            /// <summary>Changes tried and taken back.</summary>
            public int TakenBack { get; private set; }
            /// <summary>Nothing more to measure.</summary>
            public bool Done { get; private set; }

            public Session(List<Change> plan, ProbeQuality.Prepared before, ProbeQualityReport quality, IEnumerable<ProbeReceiver> receivers, Settings settings = null)
            {
                _plan = plan;
                _rules = settings ?? new Settings();
                _hullBefore = before.Hull;
                Before = quality;
                _passed = new HashSet<ProbeReceiver>(receivers);
                _passed.ExceptWith(quality.Problems.Select(problem => problem.receiver));
                foreach (var change in plan)
                    change.Apply();
                Done = plan.Count == 0;
            }

            public int Merged => _plan.Count(change => change.applied && change.merged);
            public int Moved => _plan.Count(change => change.applied && !change.merged);

            /// <summary>
            /// The set as changed, measured. With no place that passed before failing, the pass is over; else the changes those
            /// places lean on are taken back (after Rounds, all that is left) and the set is measured again, unless none is left.
            /// </summary>
            public void Take(ProbeQuality.Prepared prepared, ProbeQualityReport after)
            {
                var harmed = after.Problems.Where(problem => _passed.Contains(problem.receiver)).Select(problem => problem.receiver.position).ToList();
                if (harmed.Count == 0)
                {
                    Prepared = prepared;
                    After = after;
                    Done = true;
                    return;
                }
                var applied = _plan.Where(change => change.applied).ToList();
                var back = _round++ < _rules.Rounds
                    ? Blamed(applied, harmed.Select(place => (place, Corners(_hullBefore, place), Corners(prepared.Hull, place))))
                    : applied;
                foreach (var change in back)
                    change.Undo();
                TakenBack += back.Count;
                Done = back.Count == applied.Count;
            }

            // The probes of the tetrahedron a place is in; none outside the probes.
            private static IReadOnlyList<Vector3> Corners(ProbeLayout.Hull hull, Vector3 place)
            {
                int found = hull != null ? hull.Find(place, out _) : -1;
                return found < 0 ? Array.Empty<Vector3>() : hull.Vertices[found].Select(corner => corner.position).ToArray();
            }

            /// <summary>What the pass did, for the calculation's notes.</summary>
            public string Note()
            {
                string distance = _rules.MergeDistance.ToString("0.#", CultureInfo.InvariantCulture);
                if (After == null)
                    return $"Final pass over the whole set: {Count(TakenBack, "change")} tried (a probe closer than {distance} m to another in sight merged into "
                        + "it, a probe in a collider moved out) and taken back: a place of the player or an object that passed before failed after them.";
                string back = TakenBack > 0 ? $"; {Count(TakenBack, "more change")} taken back for places that passed before" : "";
                return $"Final pass over the whole set: {Count(Merged, "probe")} merged into a probe closer than {distance} m in sight, {Moved} moved out of colliders{back}. "
                    + $"Probes {Before.Probes} → {After.Probes}; pairs closer than {distance} m {Before.ClosePairs} → {After.ClosePairs}; probes in colliders "
                    + $"{Before.ProbesInColliders} → {After.ProbesInColliders}; places and objects with a problem {Before.Problematic} → {After.Problematic}.";
            }

            private static string Count(int count, string one) => count == 1 ? $"1 {one}" : $"{count} {one}s";
        }

        // The probes by cells of the merge distance: the ones near a place without a look at every other.
        private sealed class Cells
        {
            private readonly float _size;
            private readonly Dictionary<Vector3Int, List<int>> _cells = new Dictionary<Vector3Int, List<int>>();

            public Cells(float size, Vector3[] at)
            {
                _size = Mathf.Max(1e-3f, size);
                for (int i = 0; i < at.Length; i++)
                    Add(i, at[i]);
            }

            private Vector3Int Cell(Vector3 point) => Vector3Int.FloorToInt(point / _size);

            private void Add(int index, Vector3 point)
            {
                var cell = Cell(point);
                if (!_cells.TryGetValue(cell, out var list))
                    _cells[cell] = list = new List<int>();
                list.Add(index);
            }

            public void Move(int index, Vector3 from, Vector3 to)
            {
                if (_cells.TryGetValue(Cell(from), out var list))
                    list.Remove(index);
                Add(index, to);
            }

            // The probes of the cells around a place: every probe within the cell's size of it is among them.
            public IEnumerable<int> Near(Vector3 point)
            {
                var cell = Cell(point);
                for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                        for (int z = -1; z <= 1; z++)
                            if (_cells.TryGetValue(cell + new Vector3Int(x, y, z), out var list))
                                foreach (int index in list)
                                    yield return index;
            }

            // Another probe than this one within the cell's size of a place.
            public bool Crowded(Vector3 place, int index, Vector3[] at) =>
                Near(place).Any(other => other != index && (at[other] - place).sqrMagnitude < _size * _size);
        }
    }
}
