using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // Rooms calculated one at a time, put back together. Each run places the room's own probes and the far side of its openings;
    // the neighbour's run places the same far-side spots as its own, a few centimetres off (its grid is anchored at its own walls).
    // Those are one probe, not two.
    internal static class ProbeAssembly
    {
        // Probes of one zone from different runs closer than this are the same spot. Distinct supports stand at least the minimum
        // spacing (0.35 m) apart; probes of two zones are never copies of each other, however close (two sides of a wall).
        public const float DuplicateDistance = .15f;

        // A room's own probes first: placed by the run that saw the whole room. A probe of the same zone from another run (the far
        // side of a neighbour's opening) is dropped when it is a copy of a kept one or closer than `spacing` to it (§8: one
        // zone's probes keep the minimum spacing whichever run placed them). Only accepted probes are taken. `removed` counts both.
        public static List<ProbeCandidate> Merge(IReadOnlyList<(string room, IReadOnlyList<ProbeCandidate> result)> runs, out int removed, float spacing = .35f)
        {
            var ordered = runs.SelectMany((run, index) => run.result.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted)
                    .Select(candidate => (candidate, run: index, own: candidate.zone == run.room)))
                .OrderBy(entry => entry.own ? 0 : 1).ToList();
            var merged = new List<ProbeCandidate>();
            var hash = new SpatialHash(Mathf.Max(spacing, DuplicateDistance));
            var runOf = new List<int>();
            removed = 0;
            foreach (var (candidate, run, _) in ordered)
            {
                if (hash.Near(candidate.position, Mathf.Max(spacing, DuplicateDistance)).Any(other => runOf[other] != run && merged[other].zone == candidate.zone))
                {
                    removed++;
                    continue;
                }
                hash.Add(candidate.position, merged.Count);
                runOf.Add(run);
                // Indices into the run's own list mean nothing here.
                merged.Add(new ProbeCandidate
                {
                    position = candidate.position, found = candidate.found, zone = candidate.zone, purpose = candidate.purpose, status = ProbeCandidateStatus.Accepted,
                    sourceRoom = candidate.sourceRoom, sourceRoomPoint = candidate.sourceRoomPoint,
                    clearance = candidate.clearance, reason = candidate.reason, check = candidate.check,
                });
            }
            return merged;
        }

        // Pass 2 for one room: its layout again on the assembled set, the other rooms' probes (their final ones, not the
        // candidates its own run saw) as context. Own-zone probes another run placed outside this room's reachable volume go first
        // (counted in report.Foreign). `assembled` is updated in place: the room's probes are replaced by the refined ones.
        public static IEnumerable<string> RefineRoom(string room, ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources,
            List<ProbeCandidate> assembled, ProbeCandidateSettings candidateSettings, ProbeLayoutSettings settings, ProbeLayout.Tetrahedralizer tetrahedralize, ProbeLayoutReport report,
            IReadOnlyList<ProbeReceiver> objects = null)
        {
            var set = assembled.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).Select(candidate => new ProbeCandidate
            {
                position = candidate.position, found = candidate.found, zone = candidate.zone, purpose = candidate.purpose, status = ProbeCandidateStatus.Accepted,
                sourceRoom = candidate.sourceRoom, sourceRoomPoint = candidate.sourceRoomPoint,
                clearance = candidate.clearance, reason = candidate.reason, check = candidate.check,
            }).ToList();
            foreach (var probe in set.Where(probe => probe.zone == room))
            {
                if (ProbeCandidateGenerator.ReachableNear(space, geometry, probe.position, out int cell)
                    && space.ReachZone[cell] >= 0 && space.Zones[space.ReachZone[cell]].name == room)
                    continue;
                probe.status = ProbeCandidateStatus.Rejected;
                probe.check = "Outside the reachable volume of its own room (placed by the neighbour's calculation)";
                report.Foreign++;
            }
            int originalCount = set.Count;
            foreach (string step in ProbeLayout.Steps(space, geometry, sources, set, candidateSettings, settings, tetrahedralize, report, objects))
                yield return step;
            // Repairs serve this room's use points even when their reachable cell is assigned to a neighbour.
            foreach (var probe in set.Skip(originalCount))
                probe.zone = room;
            assembled.RemoveAll(candidate => candidate.zone == room);
            assembled.AddRange(set.Where(candidate => candidate.zone == room && candidate.status == ProbeCandidateStatus.Accepted));
        }

        // Pairs of points closer than `distance`: a probe written twice, a hand-added one on top of a generated one, an imported group.
        public static List<(int a, int b, float distance)> Duplicates(IReadOnlyList<Vector3> points, float distance = DuplicateDistance)
        {
            var pairs = new List<(int, int, float)>();
            var hash = new SpatialHash(distance);
            for (int i = 0; i < points.Count; i++)
            {
                foreach (int j in hash.Near(points[i], distance))
                    pairs.Add((j, i, (points[i] - points[j]).magnitude));
                hash.Add(points[i], i);
            }
            return pairs;
        }

        internal sealed class SpatialHash
        {
            private readonly float _cell;
            private readonly Dictionary<Vector3Int, List<(Vector3 position, int index)>> _cells = new Dictionary<Vector3Int, List<(Vector3, int)>>(GridKeyComparer.Cell3);

            public SpatialHash(float cell) => _cell = cell;

            public void Add(Vector3 position, int index)
            {
                var key = Vector3Int.FloorToInt(position / _cell);
                if (!_cells.TryGetValue(key, out var list))
                    _cells[key] = list = new List<(Vector3, int)>();
                list.Add((position, index));
            }

            public IEnumerable<int> Near(Vector3 position, float distance)
            {
                var center = Vector3Int.FloorToInt(position / _cell);
                for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                        for (int z = -1; z <= 1; z++)
                        {
                            if (!_cells.TryGetValue(center + new Vector3Int(x, y, z), out var list))
                                continue;
                            foreach (var (other, index) in list)
                            {
                                if ((other - position).sqrMagnitude < distance * distance)
                                    yield return index;
                            }
                        }
            }
        }
    }
}
