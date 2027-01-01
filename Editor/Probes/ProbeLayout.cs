using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    // Stage 5 parameters (spec §8–10).
    internal sealed class ProbeLayoutSettings
    {
        // Compatible supports (same zone, in sight, close in height) closer than this in plan merge into the higher-priority one.
        public float MergeRadius = .6f;
        public float MergeHeightBand = .35f;
        // Isolation: weight of probes behind a wall allowed at a use point (§9.1).
        public float LeakThreshold = .1f;
        // A point gets isolation probes only past this weight from behind a wall (0: LeakThreshold): under it the leak is
        // measured and reported, and left to the blend. The structure placement puts its probes at the air's structure and
        // asks the check only for heavy errors (ProbeRunSettings.Layout: the open ground's HeavyLeak); the check's columns
        // under a stair's flight filled a stairwell's steps (Level_Plan, 18.12: 16 of Area_0_01_Staircase's 54 probes).
        public float FixLeak;
        public float FixFrom => Mathf.Max(LeakThreshold, FixLeak);
        // Whether the check fixes a problem point: coverage always, isolation only past FixFrom.
        public bool Fixes(bool isolation, float leak) => !isolation || leak > FixFrom;
        // Glass separates light like a wall (a tinted or frosted pane); off: clear glass, the light on both sides is one, so
        // a probe behind it is no light from behind a wall and needs no column of its own.
        public bool GlassIsolates = true;
        public float[] UseHeights = { .5f, 1f, 1.5f };
        public float UseSpacing = .5f;
        // The prone pose radius: closer to a surface a capsule centre cannot be.
        public float UseClearance = .2f;
        public int Iterations = 5;
        public int FixesPerIteration = 8;
        public float FixSeparation = 1f;
        // Isolation columns along a wall stand in slots of this step (§10), half of it where a slot is already taken.
        public float WallPairStep = 1.5f;
        public int MaxAdded = 40;
        // MaxAdded and FixesPerIteration are a room's of up to this many use points; a larger room (a market hall, a university's
        // floors) gets them as many times over as it has such shares of points: its leaks are as many times more.
        public int PointsPerBudget = 500;
        // An isolation fix stays only if it lowered its point's behind-the-wall weight by at least this share (or below the
        // threshold); otherwise it is taken back and the point is reported, not walled in by more columns.
        public float MinFixGain = .25f;
        // In the final set an isolation probe whose removal raises no use point's behind-the-wall weight by more than this (and
        // takes none out of the hull) did nothing and goes.
        public float PruneTolerance = .005f;
        // Side of the cells the tetrahedra are looked up by: about their size (the rooms' are small, the open space's metres).
        public float HullBucket = 1f;
        // A check of this many probes or this many use points goes on beside the main thread once it has its tetrahedra
        // (ProbeLayout.Aside); one below both is over sooner than an update of the editor's comes.
        public int AsideProbes = 500;
        public int AsidePoints = 1000;
        // A room of a set at least this large is refined with the probes round it alone (ProbeSurround), not with the whole set.
        public int SurroundFrom = 200;
        // Final optimisation (the user: probes must not stand in rows or crowd together): a probe with another of its zone in
        // sight closer than ClusterRadius, or lying within LineTolerance of the segment between two others of its zone at
        // about its height (LineHeightBand) no longer than LineLength, goes if the others predict it (OptimizeError, the same
        // measure as thinning) and coverage and isolation do not get worse. Only what the checks added and furniture floor corners
        // and edge middles go; corners, protrusions, furniture tops, opening pairs and hand-placed probes stay.
        public float ClusterRadius = .6f;
        public float LineTolerance = .12f;
        public float LineHeightBand = .15f;
        public float LineLength = 3f;
        public float OptimizeError = .2f;
        // Diagnostics: a tetrahedron whose longest edge is this many times its inradius is reported as stretched (regular ≈ 4.9).
        public float StretchedRatio = 20f;
        // Redundancy (§8): a probe whose SH L2 openness the others predict within this RMS error (over the sphere) is removable.
        public float RedundancyError = .2f;
        public int DescriptorRays = 64;
        public float DescriptorRange = 2f;
    }

    [Serializable]
    internal sealed class ProbeUsePoint
    {
        public Vector3 position;
        public string zone;
        // An object lit by the probes (its point is where its renderers read them; null: the player's capsule) and the geometry
        // sources of its own renderers, passed through by the check of light from behind a wall (ProbeQuality.Wall).
        public string name;
        public HashSet<int> own;
        // The renderers of those sources (ProbeGeometrySource.rendererId): `own` again in another snapshot of the scene (MeasureAt).
        public HashSet<int> ownRenderers;
        public bool inside;
        public float leak;
        public int worst = -1;
    }

    internal sealed class ProbeLayoutReport
    {
        public int Merged;
        public int Thinned;
        public int Optimized;
        public int Context;
        // Room-by-room assembly, pass 2: own-zone probes of other runs outside the room's reachable volume, dropped.
        public int Foreign;
        // Furniture groups taken as barriers because they fill an opening closed for the player.
        public List<string> DoorLeaves = new List<string>();
        public int AddedCoverage;
        public int AddedIsolation;
        public int Tetrahedra;
        public int Stretched;
        public int EdgesThroughWalls;
        // Which of the links the report was measured on those are, by their place among them (Prepared.UniqueEdges, one list for
        // all rooms of a final check); none in a report joined of others.
        internal List<int> BlockedEdges = new List<int>();
        public int Outside;
        public int Leaking;
        public float MaxLeak;
        public float MeanLeak;
        public int Iterations;
        public List<ProbeUsePoint> Points = new List<ProbeUsePoint>();
        // Unique edges of the final tetrahedralization (result and context probes), for the preview; one list for every room of a
        // final check, none after the second pass (RefineRoom), whose set changes with the next room.
        public List<(Vector3 a, Vector3 b)> Edges = new List<(Vector3 a, Vector3 b)>();
        public List<string> Notes = new List<string>();

        // This report of rooms with the open space's after it: the places, links and counts of both, the open space's notes
        // marked as its.
        internal ProbeLayoutReport Joined(ProbeLayoutReport openSpace)
        {
            var joined = (ProbeLayoutReport)MemberwiseClone();
            joined.BlockedEdges = new List<int>();
            joined.DoorLeaves = DoorLeaves.Concat(openSpace.DoorLeaves).Distinct().ToList();
            joined.Merged = Merged + openSpace.Merged;
            joined.Thinned = Thinned + openSpace.Thinned;
            joined.Optimized = Optimized + openSpace.Optimized;
            joined.Context = Context + openSpace.Context;
            joined.Foreign = Foreign + openSpace.Foreign;
            joined.AddedCoverage = AddedCoverage + openSpace.AddedCoverage;
            joined.AddedIsolation = AddedIsolation + openSpace.AddedIsolation;
            joined.Stretched = Stretched + openSpace.Stretched;
            joined.EdgesThroughWalls = EdgesThroughWalls + openSpace.EdgesThroughWalls;
            joined.Iterations = Iterations + openSpace.Iterations;
            joined.Points = Points.Concat(openSpace.Points).ToList();
            joined.Edges = Edges.Concat(openSpace.Edges).ToList();
            joined.Notes = Notes.Concat(openSpace.Notes.Select(note => note.StartsWith(OpenSpaceNote, System.StringComparison.Ordinal) ? note : OpenSpaceNote + note))
                .ToList();
            joined.Outside = Outside + openSpace.Outside;
            joined.Leaking = Leaking + openSpace.Leaking;
            joined.MaxLeak = Mathf.Max(MaxLeak, openSpace.MaxLeak);
            joined.MeanLeak = joined.Points.Count == 0 ? 0f
                : (MeanLeak * Points.Count + openSpace.MeanLeak * openSpace.Points.Count) / joined.Points.Count;
            joined.Tetrahedra = Tetrahedra + openSpace.Tetrahedra;
            return joined;
        }

        // The counts of the places again, of points measured elsewhere (the whole set's measure).
        internal void CountPoints(float leakThreshold)
        {
            Outside = Points.Count(point => !point.inside);
            Leaking = Points.Count(point => point.inside && point.leak > leakThreshold);
            MaxLeak = Points.Count > 0 ? Points.Max(point => point.leak) : 0f;
            MeanLeak = Points.Count > 0 ? Points.Average(point => point.leak) : 0f;
        }

        internal const string OpenSpaceNote = "Open space: ";
    }

    // Stage 5: thinning of compatible supports (§8), then coverage and isolation measured on Unity's own tetrahedralization
    // at the points where dynamic objects are lit (§9), adding a probe only for a concrete problem. Runs on the main thread:
    // Lightmapping.Tetrahedralize is an editor call (passed in, so tests can use the same one). The rest of a large check goes on
    // beside it (Aside).
    internal static class ProbeLayout
    {
        public delegate void Tetrahedralizer(Vector3[] positions, out int[] indices, out Vector3[] outPositions);

        // Does work that touches no Unity object beside the main thread; its steps last until the work is over.
        public delegate IEnumerable<string> Aside(Action work);

        // For tests: the lookup as it was before it was made lazy and reused (every cell of every tetrahedron's box filled on
        // each build, nothing kept between checks), to compare the results of the faster one with.
        internal static bool ReferenceLookup { get; set; }

        // A probe set and its hull. Unity gives the same tetrahedra for the same input (the same positions in the same order), so
        // a check made again on an unchanged set (an attempt taken back, the next step starting where the last ended) reuses them.
        internal sealed class HullMemo
        {
            private ProbeCandidate[] _probes;
            private Vector3[] _positions;
            private float _bucket;
            private Tetrahedralizer _tetrahedralize;
            private Hull _hull;

            public Hull Get(List<ProbeCandidate> probes, Tetrahedralizer tetrahedralize, float bucket) => Getting(probes, tetrahedralize, bucket)();

            // Get in its two halves, as Preparing: Unity's tetrahedra here, on the main thread, unless the set is the one kept;
            // the answer maps them to the probes and is safe on a worker.
            public Func<Hull> Getting(List<ProbeCandidate> probes, Tetrahedralizer tetrahedralize, float bucket)
            {
                bool reference = ReferenceLookup;
                if (!reference && _hull != null && Mathf.Approximately(_bucket, bucket) && _tetrahedralize == tetrahedralize && Same(_probes, _positions, probes))
                {
                    var known = _hull;
                    return () => known;
                }
                Hull.Tetrahedralized(probes, tetrahedralize, out var indices, out var corners);
                return () =>
                {
                    _hull = Hull.Build(probes, indices, corners, bucket, eager: reference);
                    _probes = probes.ToArray();
                    _positions = probes.Select(probe => probe.position).ToArray();
                    _bucket = bucket;
                    _tetrahedralize = tetrahedralize;
                    return _hull;
                };
            }
        }

        // The same probes in the same order at the same places.
        private static bool Same(ProbeCandidate[] probes, Vector3[] positions, List<ProbeCandidate> other)
        {
            if (probes == null || probes.Length != other.Count)
                return false;
            for (int i = 0; i < probes.Length; i++)
            {
                if (!ReferenceEquals(probes[i], other[i]) || !positions[i].Equals(other[i].position))
                    return false;
            }
            return true;
        }

        // One set measured in many rooms, the final check of an assembly: Unity's tetrahedra, their lookup, their edges and the
        // stretched ones are the same for every room; only the rooms' use points and walls differ. Made once, not per room.
        internal sealed class Prepared
        {
            public List<ProbeCandidate> Probes;
            public Hull Lookup;
            public List<(Vector3 a, Vector3 b)> UniqueEdges;
            public int Stretched;
        }

        public static Prepared Prepare(List<ProbeCandidate> probes, ProbeLayoutSettings settings, Tetrahedralizer tetrahedralize) =>
            Preparing(probes, settings, tetrahedralize)();

        // Prepare in its two halves: Unity's tetrahedra here, on the main thread, in the one call they are; the answer maps them
        // to the probes and collects their edges, tens of thousands of them for a level's set, and is safe on a worker.
        internal static Func<Prepared> Preparing(List<ProbeCandidate> probes, ProbeLayoutSettings settings, Tetrahedralizer tetrahedralize)
        {
            var accepted = probes.Where(InHull).ToList();
            int[] indices = null;
            Vector3[] positions = null;
            if (accepted.Count >= 4)
                Hull.Tetrahedralized(accepted, tetrahedralize, out indices, out positions);
            return () =>
            {
                var hull = indices == null ? null : Hull.Build(accepted, indices, positions, settings.HullBucket, eager: ReferenceLookup);
                var tetrahedra = hull != null ? hull.Tetrahedra : new List<Vector3[]>();
                return new Prepared { Probes = probes, Lookup = hull, UniqueEdges = Edges(tetrahedra, settings, out int stretched), Stretched = stretched };
            };
        }

        public static ProbeLayoutReport Run(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, List<ProbeCandidate> candidates,
            ProbeCandidateSettings candidateSettings, ProbeLayoutSettings settings, Tetrahedralizer tetrahedralize)
        {
            var report = new ProbeLayoutReport();
            foreach (string _ in Steps(ReadRoom(space, geometry, sources, settings), candidates, candidateSettings, tetrahedralize, report))
            {
                // The steps do the work as they are enumerated; their progress text has no reader here.
            }
            return report;
        }

        // spec §9 on a given set (an edited draft): coverage and isolation at the use points, nothing added or removed. probes:
        // the set as Accepted candidates, plus the neighbours' Context ones from the calculation.
        public static ProbeLayoutReport Measure(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, List<ProbeCandidate> probes,
            ProbeLayoutSettings settings, Tetrahedralizer tetrahedralize, IReadOnlyList<ProbeTurnedBox> volume = null)
        {
            var room = ReadRoom(space, geometry, sources, settings);
            var report = new ProbeLayoutReport
            {
                DoorLeaves = room.DoorLeaves,
                // The calculation's volume, as the calculation went by it: no probe is asked for outside it.
                Points = volume == null ? room.Points : room.Points.Where(point => volume.Any(box => box.Contains(point.position))).ToList(),
            };
            var accepted = probes.Where(InHull).ToList();
            var hull = accepted.Count < 4 ? null : Hull.Build(accepted, tetrahedralize, settings.HullBucket, eager: ReferenceLookup);
            Evaluate(geometry, room.Barrier, probes, hull, report, settings, out var tetrahedra);
            Diagnose(geometry, room.Barrier, Edges(tetrahedra, settings, out int stretched), stretched, report);
            return report;
        }

        // §9 at given use points with only the geometry, on a set prepared once for every room (see Prepared): the final check of
        // an assembled set, where the room's space was analysed in an earlier pass and only its use points and door leaves were
        // kept. Probes are taken as they are.
        public static ProbeLayoutReport MeasureAt(IEnumerable<ProbeUsePoint> points, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, ICollection<string> doorLeaves,
            Prepared set, ProbeLayoutSettings settings)
        {
            var report = new ProbeLayoutReport
            {
                Points = ForMeasure(points, sources),
                DoorLeaves = doorLeaves.ToList(),
            };
            var barrier = ProbeQuality.Barrier(sources, settings, doorLeaves);
            Evaluate(geometry, barrier, set.Probes, set.Lookup, report, settings, out _);
            Diagnose(geometry, barrier, set.UniqueEdges, set.Stretched, report);
            return report;
        }

        // The use points afresh for a check on another snapshot of the scene: an object's own geometry found again in its sources
        // by its renderers (indices differ from one snapshot to the next), so its own walls are passed through as in the layout.
        internal static List<ProbeUsePoint> ForMeasure(IEnumerable<ProbeUsePoint> points, IReadOnlyList<ProbeGeometrySource> sources)
        {
            Dictionary<int, List<int>> byRenderer = null;
            var result = new List<ProbeUsePoint>();
            foreach (var point in points)
            {
                var copy = new ProbeUsePoint { position = point.position, zone = point.zone, name = point.name, ownRenderers = point.ownRenderers };
                if (point.ownRenderers != null && point.ownRenderers.Count > 0)
                {
                    if (byRenderer == null)
                    {
                        byRenderer = new Dictionary<int, List<int>>();
                        for (int i = 0; i < sources.Count; i++)
                        {
                            if (!byRenderer.TryGetValue(sources[i].rendererId, out var list))
                                byRenderer[sources[i].rendererId] = list = new List<int>();
                            list.Add(i);
                        }
                    }
                    copy.own = new HashSet<int>();
                    foreach (int renderer in point.ownRenderers)
                        if (byRenderer.TryGetValue(renderer, out var parts))
                            copy.own.UnionWith(parts);
                }
                result.Add(copy);
            }
            return result;
        }

        // A room as its layout reads it: its space and geometry, and what follows from them alone, before any probe is looked at.
        internal sealed class Room
        {
            public ProbeSpaceAnalysis Space { get; set; }
            public ProbeGeometryIndex Geometry { get; set; }
            public ProbeLayoutSettings Settings { get; set; }
            // What separates light, and the names of the door leaves in it (the report's).
            public ProbeSourceFilter Barrier { get; set; }
            public List<string> DoorLeaves { get; set; }
            // The player's places. One layout's: its checks write their findings into them.
            public List<ProbeUsePoint> Points { get; set; }
            // The objects lit by the probes, read from the scene before the layout: null for none.
            public IReadOnlyList<ProbeReceiver> Objects { get; set; }
        }

        internal const string UsePointsStage = "Use points";

        // Pure data: a worker's work, after the room's space and candidates. In a hall it takes the best part of a second.
        internal static Room ReadRoom(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, ProbeLayoutSettings settings,
            CancellationToken cancel = default)
        {
            var barrier = BarrierOf(space, sources, settings, out var doorLeaves);
            return new Room
            {
                Space = space, Geometry = geometry, Settings = settings, Barrier = barrier, DoorLeaves = doorLeaves, Points = UsePoints(space, geometry, settings, cancel),
            };
        }

        // §9.1: the shell and glass, and whatever fills an opening closed for the player (a door leaf that is furniture is
        // furniture by class, but it separates the rooms like a wall).
        internal static ProbeSourceFilter BarrierOf(ProbeSpaceAnalysis space, IReadOnlyList<ProbeGeometrySource> sources, ProbeLayoutSettings settings, out List<string> doorLeaves)
        {
            // The openings closed for the player and the walkable ones, a door that never opens and stops nobody (no collider on
            // it): a leaf is an object whose box stands round the opening's middle and fits the opening, as the candidates' Leaf
            // has it. Its triangles separate only where they are: a leaf across the opening closes it, an empty frame round it
            // leaves the hole open. Never by a box that only touches an opening: the ground, a hill, a pavement or a facade
            // touches every opening near it and is no leaf (Level_Plan 2026-12-22: Mountain_2, Asphalt, curbs taken as walls).
            var openings = space.ShellPortals.Where(shell => !space.Portals.Any(portal => portal.MatchesOpening(shell, space.Grid.CellSize)))
                .Concat(space.Portals).Select(portal => portal.bounds).ToList();
            bool Fills(Bounds group, Bounds portal)
            {
                var round = group;
                round.Expand(ProbeCandidateGenerator.LeafDepth);
                return round.Contains(portal.center)
                    && ProbeCandidateGenerator.LeafFits(group, Mathf.Max(portal.size.x, portal.size.z), portal.size.y);
            }
            var leaves = new HashSet<int>(Enumerable.Range(0, sources.Count)
                .Where(source => sources[source].kind == ProbeGeometryClass.Furniture && !sources[source].opens
                    && openings.Any(portal => Fills(sources[source].groupBounds, portal))));
            doorLeaves = leaves.Select(source => sources[source].group).Distinct().ToList();
            return new ProbeSourceFilter(source => Separates(sources[source], settings) || leaves.Contains(source));
        }

        // The one rule of a wall for the light, in rooms and in the open space alike: the shell separates light, and glass unless
        // the settings take it as clear; never what opens (a door, a breakable pane of a moving object, ProbeGeometrySource.opens),
        // whose opening is open in play whatever class the rules file it under. A leaf that never opens stays a wall.
        internal static bool Separates(ProbeGeometrySource source, ProbeLayoutSettings settings) =>
            (source.kind == ProbeGeometryClass.Architecture || source.kind == ProbeGeometryClass.Glass && settings.GlassIsolates) && !source.opens;

        // The one rule of what throws the baked sun's shadow, for the ground's marks, the air's light and the rooms' alike: what
        // casts shadows and does not move. Null for no sources: every triangle does.
        internal static ProbeSourceFilter ShadowCasters(IReadOnlyList<ProbeGeometrySource> sources) => sources == null ? null
            : new ProbeSourceFilter(source => source >= 0 && source < sources.Count && sources[source].castsShadows && !sources[source].moves);

        // The same work as short steps on the main thread (each one tetrahedralization at most and its checks), named for progress;
        // a step with no name goes on under the last one.
        // The window yields to the editor between them, so the editor stays responsive and the run can be cancelled; the
        // number of steps is bounded (iterations, added probes, removable candidates). A stage is named before its work, which is
        // how ProbeRun tells its time (Advance); a pass of the checks, whose name holds what it found, is named after it.
        // aside: where the pure part of a large check goes; null: here, in the step. links: whether the links of the final set are
        // read against the walls (the report's edges); off for a set still to change.
        public static IEnumerable<string> Steps(Room room, List<ProbeCandidate> candidates, ProbeCandidateSettings candidateSettings, Tetrahedralizer tetrahedralize,
            ProbeLayoutReport report, Aside aside = null, bool links = true)
        {
            yield return UsePointsStage;
            var (space, geometry, settings, barrier) = (room.Space, room.Geometry, room.Settings, room.Barrier);
            report.DoorLeaves = room.DoorLeaves;
            var selected = new HashSet<string>(space.Zones.Where(zone => zone.selected).Select(zone => zone.name));
            // The far side of an opening of a selected zone belongs to the result (§6.1); everything else outside them is context.
            bool Outside(ProbeCandidate candidate) => !selected.Contains(candidate.zone) && (candidate.pair < 0 || !selected.Contains(candidates[candidate.pair].zone));
            foreach (var candidate in candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && Outside(candidate)))
            {
                candidate.status = ProbeCandidateStatus.Context;
                candidate.check = "A neighbouring room: stands in the check in place of its future probes, not part of the result";
                report.Context++;
            }
            report.Merged = Merge(geometry, candidates, settings);
            report.Points = room.Points.Where(point => candidateSettings.InVolume(point.position)).ToList();
            report.Points.AddRange(ObjectPoints(space, room.Objects).Where(point => candidateSettings.InVolume(point.position)));

            var checks = new Checks(room, candidates, report, tetrahedralize, aside);
            int added = 0;
            var pending = new List<(ProbeUsePoint point, float before, List<ProbeCandidate> probes)>();
            var givenUp = new List<ProbeUsePoint>();
            // Points whose light from behind a wall stays under FixFrom in some pass: left to the blend, counted once.
            var lightPoints = new HashSet<ProbeUsePoint>();
            // Points outside the hull no probe could be placed for (an object's point by the ceiling, in a corner of furniture):
            // left to the report, so they do not take the round's fixes from the points a probe can help.
            var noPlace = new HashSet<ProbeUsePoint>();
            var (maxAdded, fixesPerRound) = Budget(report.Points.Count, settings);
            for (int round = 1; round <= settings.Iterations; round++)
            {
                report.Iterations = round;
                foreach (string wait in checks.CheckAll())
                    yield return wait;
                if (TakeBackUseless(pending, givenUp, report, settings))
                {
                    yield return null;
                    foreach (string wait in checks.CheckAll())
                        yield return wait;
                }
                var problems = checks.Problems;
                // Next to a point given up the cause is the same wall: no new columns there either.
                int light = 0;
                foreach (var problem in problems)
                    if (!settings.Fixes(problem.isolation, problem.point.leak))
                    {
                        light++;
                        lightPoints.Add(problem.point);
                    }
                problems = problems.Where(problem => !noPlace.Contains(problem.point) && settings.Fixes(problem.isolation, problem.point.leak)
                    && givenUp.All(point => (point.position - problem.point.position).magnitude >= settings.FixSeparation)).ToList();
                yield return $"Coverage and isolation, pass {round}: problem points {problems.Count}" + (light > 0 ? $", {light} light ones left to the blend" : "");
                if (problems.Count == 0 || added >= maxAdded)
                    break;
                int fixedNow = 0, fixes = 0, tries = 0, noPlaceBefore = noPlace.Count;
                string lastRefusal = null;
                // Worst first, at most FixesPerIteration fixes a round and none close to another made in it: one probe usually
                // fixes a neighbourhood. A point no probe can be placed for takes no fix (at most TriesPerFix tries a fix).
                var fixedAt = new List<Vector3>();
                foreach (var (point, isolation) in Worst(problems))
                {
                    if (added >= maxAdded || fixes >= fixesPerRound || tries >= fixesPerRound * TriesPerFix)
                        break;
                    if (fixedAt.Any(at => (at - point.position).magnitude < settings.FixSeparation))
                        continue;
                    tries++;
                    var groups = isolation
                        ? IsolationProbes(space, geometry, barrier, candidates, point, candidateSettings, settings)
                        : CoverageProbes(point);
                    // The first group that places anything wins: a wall column (low and high), else a single fallback probe.
                    bool any = false;
                    foreach (var group in groups)
                    {
                        int placed = 0;
                        var kept = new List<ProbeCandidate>();
                        foreach (var probe in group)
                        {
                            ProbeCandidateGenerator.Check(space, geometry, probe, candidateSettings);
                            if (probe.status != ProbeCandidateStatus.Accepted)
                            {
                                lastRefusal = $"{point.position:F2}: {probe.check}";
                                continue;
                            }
                            if (TooClose(geometry, candidates, probe, candidateSettings))
                            {
                                lastRefusal = $"{point.position:F2}: closer than {candidateSettings.MinSpacing:0.00} m to an accepted probe";
                                continue;
                            }
                            candidates.Add(probe);
                            kept.Add(probe);
                            placed++;
                            if (isolation) report.AddedIsolation++;
                            else report.AddedCoverage++;
                        }
                        added += placed;
                        fixedNow += placed;
                        if (isolation && placed > 0)
                            pending.Add((point, point.leak, kept));
                        if (placed > 0)
                        {
                            any = true;
                            break;
                        }
                    }
                    if (any)
                    {
                        fixes++;
                        fixedAt.Add(point.position);
                    }
                    else if (!isolation)
                        noPlace.Add(point);
                }
                // A round that only found points with no place for a probe goes on with the others.
                if (fixedNow == 0 && noPlace.Count == noPlaceBefore)
                {
                    report.Notes.Add("Problems are left that adding a probe cannot fix (no valid place nearby)" + (lastRefusal != null ? $"; the last refusal: {lastRefusal}." : "."));
                    break;
                }
            }
            if (pending.Count > 0)
            {
                foreach (string wait in checks.CheckAll())
                    yield return wait;
                TakeBackUseless(pending, givenUp, report, settings);
            }
            if (lightPoints.Count > 0)
                report.Notes.Add($"Light from behind a wall under {settings.FixFrom:0.##} of a use point's light: {lightPoints.Count} points left to the blend of the probes, no isolation probes for them.");
            if (givenUp.Count > 0)
                report.Notes.Add($"Isolation is not fixed by probes at {givenUp.Count} points: the added probes hardly lowered the weight from behind the wall and were removed (the points are in the list of problems).");
            if (added >= maxAdded)
                report.Notes.Add($"The limit of added probes is reached ({maxAdded} for {report.Points.Count} use points); the problems left are reported, not met with new probes.");

            foreach (string step in Thin(checks))
                yield return step;
            foreach (string step in PruneIsolation(checks))
                yield return step;
            foreach (string step in Optimize(checks))
                yield return step;
            yield return "Final check";
            foreach (string wait in checks.CheckAll())
                yield return wait;
            if (links)
                foreach (string wait in checks.Links())
                    yield return wait;
            if (candidates.Count(InHull) < 4)
                report.Notes.Add(TooFewProbes);
        }

        internal const string TooFewProbes = "Fewer than four probes: Unity blends no light between them.";

        // spec §8: only a removable probe goes (a mid-edge probe or one added by the checks), for an earlier accepted one that
        // sees it, in one zone and at a similar height. Supports of elements — corners, openings, protrusions — all stay.
        private static int Merge(ProbeGeometryIndex geometry, List<ProbeCandidate> candidates, ProbeLayoutSettings settings)
        {
            int merged = 0;
            for (int j = 0; j < candidates.Count; j++)
            {
                var candidate = candidates[j];
                if (candidate.status != ProbeCandidateStatus.Accepted || !Removable(candidate))
                    continue;
                for (int i = 0; i < j; i++)
                {
                    var kept = candidates[i];
                    if (kept.status != ProbeCandidateStatus.Accepted || kept.zone != candidate.zone)
                        continue;
                    var delta = candidate.position - kept.position;
                    if (Mathf.Abs(delta.y) > settings.MergeHeightBand || new Vector2(delta.x, delta.z).magnitude > settings.MergeRadius)
                        continue;
                    if (!geometry.Visible(kept.position, candidate.position))
                        continue;
                    ProbeCandidateGenerator.Reject(candidate, $"Merged with #{i} ({kept.purpose}, {delta.magnitude:0.00} m): the same zone, in sight, at its height");
                    merged++;
                    break;
                }
            }
            return merged;
        }

        // The objects lit by the probes whose point is in a selected zone's box, as use points of that zone: the layout serves
        // them as it serves the player (their probes are no longer forced into them; docs: the probes' rethink).
        private static IEnumerable<ProbeUsePoint> ObjectPoints(ProbeSpaceAnalysis space, IReadOnlyList<ProbeReceiver> objects)
        {
            if (objects == null)
                yield break;
            var selected = space.Zones.Where(zone => zone.selected).ToList();
            foreach (var receiver in objects)
            {
                var zone = selected.FirstOrDefault(candidate => candidate.bounds.Contains(receiver.position));
                if (zone != null)
                    yield return new ProbeUsePoint { position = receiver.position, zone = zone.name, name = receiver.name, own = receiver.own, ownRenderers = receiver.ownRenderers };
            }
        }

        // Probes for a use point outside the hull, each group alone: at the player's point itself; an object's point is inside it,
        // so a probe a little off it on each side and above (the first the checks accept stands).
        private static IEnumerable<ProbeCandidate[]> CoverageProbes(ProbeUsePoint point)
        {
            ProbeCandidate Make(Vector3 position, string reason) =>
                new ProbeCandidate { position = position, found = position, purpose = ProbeCandidatePurpose.Coverage, reason = reason };
            if (point.name == null)
            {
                yield return new[] { Make(point.position, "Coverage: a use point outside the hull of the probes") };
                yield break;
            }
            foreach (float distance in ObjectCoverageReach)
                foreach (var direction in ObjectCoverageDirections)
                    yield return new[] { Make(point.position + direction * distance, $"Coverage: {point.name} was outside the hull of the probes") };
        }

        private static readonly float[] ObjectCoverageReach = { .5f, 1f };
        private static readonly Vector3[] ObjectCoverageDirections = { Vector3.up, Vector3.right, Vector3.left, Vector3.forward, Vector3.back };

        // Centres of the player capsule over reachable standing cells of the selected zones, on a coarse plan grid, at a few heights.
        // Only where a capsule centre can be: at least the pose radius from any visible surface (a standing cell without a collider
        // can sit against a wall or a rack, where no probe at the offset could ever enclose it), and not in unenclosed space.
        private static List<ProbeUsePoint> UsePoints(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, ProbeLayoutSettings settings, CancellationToken cancel)
        {
            var grid = space.Grid;
            var points = new List<ProbeUsePoint>();
            foreach (int index in LatticeCells(grid, Mathf.Max(1, Mathf.RoundToInt(settings.UseSpacing / grid.CellSize))))
            {
                cancel.ThrowIfCancellationRequested();
                int zone = space.ReachZone[index];
                if (!space.Has(index, ProbeCellStates.ReachableStanding) || zone < 0 || !space.Zones[zone].selected)
                    continue;
                float floor = grid.Center(index).y - grid.CellSize * .5f;
                foreach (float height in settings.UseHeights)
                {
                    var point = grid.Center(index);
                    point.y = floor + height;
                    if (grid.TryCell(point, out int cell) && space.Has(cell, ProbeCellStates.Reachable) && !space.Has(cell, ProbeCellStates.Leak)
                        && !geometry.Nearest(point, settings.UseClearance, out _) && !NearOutside(space, point, settings.UseClearance))
                        points.Add(new ProbeUsePoint { position = point, zone = space.Zones[zone].name });
                }
            }
            return points;
        }

        // The cells of every `step`-th column in plan, in the order of their index. The lattice counts from the rooms' corner (the
        // grid's anchor), not from the region's.
        internal static IEnumerable<int> LatticeCells(ProbeVoxelGrid grid, int step)
        {
            var anchor = grid.AnchorCell;
            int firstX = (anchor.x % step + step) % step, firstZ = (anchor.z % step + step) % step;
            for (int y = 0; y < grid.SizeY; y++)
                for (int z = firstZ; z < grid.SizeZ; z += step)
                    for (int x = firstX; x < grid.SizeX; x += step)
                        yield return grid.Index(x, y, z);
        }

        // Within the reach of unenclosed space (an opening to the outside: a capsule there stands in the reveal, in front of
        // which the room's probes are) or of the grid's edge, in eight directions in the grid's axes.
        private static bool NearOutside(ProbeSpaceAnalysis space, Vector3 point, float reach)
        {
            var grid = space.Grid;
            for (int i = 0; i < 8; i++)
            {
                float angle = i * Mathf.PI / 4f;
                var direction = grid.ToWorldDirection(new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)));
                // Cell by cell: the leak is one cell thick; a wall first closes the direction.
                for (float along = grid.CellSize; along <= reach + 1e-4f; along += grid.CellSize)
                {
                    if (!grid.TryCell(point + direction * along, out int cell))
                        return true;
                    if (space.Blocked(cell))
                        break;
                    if (space.Has(cell, ProbeCellStates.Leak) || !space.Has(cell, ProbeCellStates.Free))
                        return true;
                }
            }
            return false;
        }

        // The checks of one layout on Unity's tetrahedra of its candidates as they stand. The last set tetrahedralized and its lookup
        // are kept as long as the checks are, for a check made again on an unchanged set: a level's are tens of megabytes, so
        // no report holds them.
        private sealed class Checks
        {
            private readonly HullMemo _hulls = new HullMemo();
            private readonly Aside _aside;
            private List<Vector3[]> _tetrahedra = new List<Vector3[]>();

            public Checks(Room room, List<ProbeCandidate> candidates, ProbeLayoutReport report, Tetrahedralizer tetrahedralize, Aside aside)
            {
                _aside = aside;
                Room = room;
                Candidates = candidates;
                Report = report;
                Tetrahedralize = tetrahedralize;
            }

            public Room Room { get; }
            public List<ProbeCandidate> Candidates { get; }
            public ProbeLayoutReport Report { get; }
            public Tetrahedralizer Tetrahedralize { get; }

            // What the last check found: the points and whether each is one of isolation, else of coverage.
            public List<(ProbeUsePoint point, bool isolation)> Problems { get; private set; } = new List<(ProbeUsePoint point, bool isolation)>();

            // Tetrahedralizes the accepted probes and measures every use point: over when the steps are.
            public IEnumerable<string> CheckAll()
            {
                var accepted = Candidates.Where(InHull).ToList();
                var hull = accepted.Count < 4 ? null : _hulls.Getting(accepted, Tetrahedralize, Room.Settings.HullBucket);
                return Pure(accepted.Count, Report.Points.Count, () =>
                    Problems = ProbeLayout.Evaluate(Room.Geometry, Room.Barrier, Candidates, hull?.Invoke(), Report, Room.Settings, out _tetrahedra));
            }

            // The links of the set last checked against the walls.
            public IEnumerable<string> Links() => Pure(Candidates.Count(InHull), 0, () =>
                Diagnose(Room.Geometry, Room.Barrier, Edges(_tetrahedra, Room.Settings, out int stretched), stretched, Report));

            // Work on so many probes and use points that touches no Unity object: beside the main thread where it is long, the
            // steps to wait for it as the answer, else done here at once and none.
            public IEnumerable<string> Pure(int probes, int points, Action work)
            {
                if (_aside != null && (probes >= Room.Settings.AsideProbes || points >= Room.Settings.AsidePoints))
                    return _aside(work);
                work();
                return Array.Empty<string>();
            }
        }

        // The check on a given hull of the candidates' Accepted and Context probes (null: fewer than four of them).
        private static List<(ProbeUsePoint point, bool isolation)> Evaluate(ProbeGeometryIndex geometry, ProbeSourceFilter barrier, List<ProbeCandidate> candidates,
            Hull hull, ProbeLayoutReport report, ProbeLayoutSettings settings, out List<Vector3[]> tetrahedra)
        {
            using var timing = ProbeTimings.Measure(ProbeTimings.Evaluate);
            tetrahedra = new List<Vector3[]>();
            var problems = new List<(ProbeUsePoint, bool)>();
            report.Outside = report.Leaking = 0;
            report.MaxLeak = report.MeanLeak = 0f;
            if (hull == null)
            {
                foreach (var point in report.Points)
                {
                    point.inside = false;
                    problems.Add((point, false));
                }
                report.Outside = report.Points.Count;
                return problems;
            }

            tetrahedra = hull.Tetrahedra;
            var indexOf = new Dictionary<ProbeCandidate, int>();
            for (int i = 0; i < candidates.Count; i++)
                indexOf[candidates[i]] = i;
            report.Tetrahedra = tetrahedra.Count;

            float sum = 0f;
            foreach (var point in report.Points)
            {
                point.leak = 0f;
                point.worst = -1;
                int found = hull.Find(point.position, out var weights);
                point.inside = found >= 0;
                if (!point.inside)
                {
                    report.Outside++;
                    problems.Add((point, false));
                    continue;
                }

                float worstWeight = 0f;
                for (int k = 0; k < 4; k++)
                {
                    var probe = hull.Vertices[found][k];
                    if (!ProbeQuality.Wall(geometry, barrier, point.position, probe.position, point.own, out _))
                        continue;
                    point.leak += weights[k];
                    if (weights[k] > worstWeight)
                    {
                        worstWeight = weights[k];
                        point.worst = indexOf[probe];
                    }
                }
                sum += point.leak;
                report.MaxLeak = Mathf.Max(report.MaxLeak, point.leak);
                if (point.leak > settings.LeakThreshold)
                {
                    report.Leaking++;
                    problems.Add((point, true));
                }
            }
            report.MeanLeak = report.Points.Count > 0 ? sum / report.Points.Count : 0f;
            return problems;
        }

        // spec §8, second step: a probe is redundant when the others already predict it. Its descriptor (distance to geometry in
        // fixed directions, a cheap stand-in for how light changes around it) interpolated over Unity's tetrahedralization of the
        // remaining probes must be close to its own, and without it no use point may fall outside the hull or above the
        // behind-the-wall threshold. Only removable probes are considered (§8: a needed support never goes). Least error
        // first, ties by candidate order: deterministic.
        private static IEnumerable<string> Thin(Checks checks)
        {
            yield return "Thinning";
            var (candidates, report, settings) = (checks.Candidates, checks.Report, checks.Room.Settings);
            var predictor = new Predictor(checks);
            foreach (string wait in checks.CheckAll())
                yield return wait;
            int outside = report.Outside, leaking = report.Leaking;
            int thinned = 0, blocked = 0;
            bool removed = true, first = true;
            while (removed)
            {
                removed = false;
                var removable = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && Removable(candidate)).ToList();
                var errors = new List<(ProbeCandidate candidate, float error)>();
                foreach (var candidate in removable)
                {
                    yield return $"Thinning: prediction {errors.Count + 1} of {removable.Count}";
                    foreach (string wait in predictor.Predict(candidate))
                        yield return wait;
                    errors.Add((candidate, predictor.Error));
                }
                if (first)
                {
                    var sorted = errors.Select(entry => entry.error).OrderBy(error => error).ToList();
                    report.Notes.Add($"Prediction error before thinning ({sorted.Count} probes): 25% ≤ {Percentile(sorted, .25f):0.000}, 50% ≤ {Percentile(sorted, .5f):0.000}, " +
                        $"75% ≤ {Percentile(sorted, .75f):0.000}; outside the hull of the others {sorted.Count(float.IsPositiveInfinity)}.");
                }
                var order = errors
                    .Where(entry => entry.error <= settings.RedundancyError)
                    .OrderBy(entry => entry.error).ThenBy(entry => candidates.IndexOf(entry.candidate))
                    .Select(entry => entry.candidate).ToList();
                for (int attempt = 0; attempt < order.Count; attempt++)
                {
                    var candidate = order[attempt];
                    yield return $"Thinning: probe {attempt + 1} of {order.Count}";
                    foreach (string wait in predictor.Predict(candidate))
                        yield return wait;
                    float error = predictor.Error;
                    if (error > settings.RedundancyError)
                        continue;
                    yield return null;
                    candidate.status = ProbeCandidateStatus.Rejected;
                    foreach (string wait in checks.CheckAll())
                        yield return wait;
                    if (report.Outside > outside || report.Leaking > leaking)
                    {
                        candidate.status = ProbeCandidateStatus.Accepted;
                        blocked++;
                        continue;
                    }
                    ProbeCandidateGenerator.Reject(candidate, $"Unneeded: the other probes predict its surroundings (error {error:0.000}), coverage and isolation do not get worse");
                    thinned++;
                    removed = true;
                }
                first = false;
            }
            if (blocked > 0)
                report.Notes.Add($"A probe that looked unneeded was kept {blocked} times: without it places of the player were outside the probes or took too much light from behind a wall.");
            report.Thinned = thinned;
        }

        // How well the other probes predict one (spec §8): its openness descriptor against the one interpolated over Unity's
        // tetrahedralization of the others. Descriptors are cached per probe.
        private sealed class Predictor
        {
            private readonly Checks _checks;
            private readonly Vector3[] _directions;
            private readonly Dictionary<ProbeCandidate, float[]> _descriptors = new Dictionary<ProbeCandidate, float[]>();
            // The errors on the set they were worked out on: asked again before the set changes (the list of errors, then the
            // first attempt; an attempt taken back), a probe's error is known.
            private readonly Dictionary<ProbeCandidate, float> _errors = new Dictionary<ProbeCandidate, float>();
            private ProbeCandidate[] _setProbes;
            private Vector3[] _setPositions;

            public Predictor(Checks checks)
            {
                _checks = checks;
                // Turned with the grid: the same room turned in the world is sampled the same way.
                _directions = MeshGeometry.SphereDirections(checks.Room.Settings.DescriptorRays).Select(direction => checks.Room.Space.Grid.Rotation * direction).ToArray();
            }

            private float[] Descriptor(ProbeCandidate candidate)
            {
                if (!_descriptors.TryGetValue(candidate, out var descriptor))
                    _descriptors[candidate] = descriptor = Describe(_checks.Room.Geometry, candidate.position, _directions, _checks.Room.Settings.DescriptorRange);
                return descriptor;
            }

            // The error of the probe last asked about: infinite outside the hull of the others.
            public float Error { get; private set; }

            // How far the others are from predicting the probe, into Error: over when the steps are. Unity's tetrahedra of the
            // others are made here, on the main thread.
            public IEnumerable<string> Predict(ProbeCandidate candidate)
            {
                var set = _checks.Candidates.Where(InHull).ToList();
                if (!Same(_setProbes, _setPositions, set))
                {
                    _setProbes = set.ToArray();
                    _setPositions = set.Select(probe => probe.position).ToArray();
                    _errors.Clear();
                }
                if (!ReferenceLookup && _errors.TryGetValue(candidate, out float known))
                {
                    Error = known;
                    return Array.Empty<string>();
                }
                var others = set.Where(other => other != candidate).ToList();
                if (others.Count < 4)
                {
                    Error = float.PositiveInfinity;
                    return Array.Empty<string>();
                }
                Hull.Tetrahedralized(others, _checks.Tetrahedralize, out var indices, out var corners);
                return _checks.Pure(others.Count, 1, () => _errors[candidate] = Error = Compute(candidate, others, indices, corners));
            }

            private float Compute(ProbeCandidate candidate, List<ProbeCandidate> others, int[] indices, Vector3[] corners)
            {
                using var timing = ProbeTimings.Measure(ProbeTimings.Predictor);
                var hull = Hull.Build(others, indices, corners, eager: ReferenceLookup);
                int found = hull.Find(candidate.position, out var weights);
                if (found < 0)
                    return float.PositiveInfinity;
                var own = Descriptor(candidate);
                float error = 0f;
                for (int d = 0; d < own.Length; d++)
                {
                    float predicted = 0f;
                    for (int k = 0; k < 4; k++)
                        predicted += weights[k] * Descriptor(hull.Vertices[found][k])[d];
                    error += (predicted - own[d]) * (predicted - own[d]);
                }
                return Mathf.Sqrt(error);
            }

            // Openness (distance to any geometry, capped at the range and normalised) projected on SH L2 like the probes themselves:
            // only the low-frequency shape a probe can store is compared. Scaled so that the RMS of the coefficient difference
            // equals the RMS of the reconstructed openness difference over the sphere (Parseval).
            private static float[] Describe(ProbeGeometryIndex geometry, Vector3 position, Vector3[] directions, float range)
            {
                var coefficients = new float[9];
                float scale = Mathf.Sqrt(4f * Mathf.PI) / directions.Length;
                foreach (var direction in directions)
                {
                    float openness = geometry.Ray(position, direction, range, out var hit) ? hit.distance / range : 1f;
                    float x = direction.x, y = direction.y, z = direction.z;
                    coefficients[0] += openness * .282095f;
                    coefficients[1] += openness * .488603f * y;
                    coefficients[2] += openness * .488603f * z;
                    coefficients[3] += openness * .488603f * x;
                    coefficients[4] += openness * 1.092548f * x * y;
                    coefficients[5] += openness * 1.092548f * y * z;
                    coefficients[6] += openness * .315392f * (3f * z * z - 1f);
                    coefficients[7] += openness * 1.092548f * x * z;
                    coefficients[8] += openness * .546274f * (x * x - y * y);
                }
                for (int i = 0; i < coefficients.Length; i++)
                    coefficients[i] *= scale;
                return coefficients;
            }
        }

        // Rows and crowds of the selected zones' probes (see ProbeLayoutSettings.ClusterRadius), least important first, each removed
        // only if the others predict it and no use point gets worse. Repeats while anything goes: a removal can end a row.
        private static IEnumerable<string> Optimize(Checks checks)
        {
            yield return "Optimisation of rows and clusters";
            var (candidates, report, settings, geometry) = (checks.Candidates, checks.Report, checks.Room.Settings, checks.Room.Geometry);
            var selected = new HashSet<string>(checks.Room.Space.Zones.Where(zone => zone.selected).Select(zone => zone.name));
            var predictor = new Predictor(checks);
            foreach (string wait in checks.CheckAll())
                yield return wait;
            int outside = report.Outside, leaking = report.Leaking;
            var tried = new HashSet<ProbeCandidate>();
            for (bool removed = true; removed;)
            {
                removed = false;
                var own = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && selected.Contains(candidate.zone)).ToList();
                // A row or crowd member of what lines up along walls; or a support standing by another at least as important
                // (two marks of one spot: a wardrobe's top corner under a ceiling corner, a door frame's corner by the door's pair).
                var order = own.Where(candidate => Rank(candidate.purpose) < Never && !tried.Contains(candidate))
                    .Select(candidate => (candidate, why: !Fixed(candidate.purpose) ? Crowding(candidate, own, geometry, settings) : Covered(candidate, own, geometry, settings)))
                    .Where(entry => entry.why != null)
                    .OrderBy(entry => Rank(entry.candidate.purpose)).ThenBy(entry => candidates.IndexOf(entry.candidate)).ToList();
                for (int i = 0; i < order.Count; i++)
                {
                    var (candidate, why) = order[i];
                    yield return $"Optimisation of rows and clusters: {i + 1} of {order.Count}";
                    tried.Add(candidate);
                    foreach (string wait in predictor.Predict(candidate))
                        yield return wait;
                    float error = predictor.Error;
                    if (error > settings.OptimizeError)
                        continue;
                    yield return null;
                    candidate.status = ProbeCandidateStatus.Rejected;
                    foreach (string wait in checks.CheckAll())
                        yield return wait;
                    if (report.Outside > outside || report.Leaking > leaking)
                    {
                        candidate.status = ProbeCandidateStatus.Accepted;
                        continue;
                    }
                    ProbeCandidateGenerator.Reject(candidate, $"Optimisation: {why}; the other probes predict its surroundings (error {error:0.000}), coverage and isolation do not get worse");
                    if (candidate.purpose == ProbeCandidatePurpose.Isolation)
                        report.AddedIsolation--;
                    else if (candidate.purpose == ProbeCandidatePurpose.Coverage)
                        report.AddedCoverage--;
                    report.Optimized++;
                    removed = true;
                    break;
                }
            }
            if (report.Optimized > 0)
                report.Notes.Add($"Optimisation: {report.Optimized} probes removed from rows and clusters.");

            // The supports the user asked for (corners of the room, protrusions, furniture top corners) never go for standing in a
            // row, only when another support at least as important marks the same spot. What lines up along walls is the rest:
            // wall columns and coverage added by the checks, furniture floor corners and edge middles.
            static bool Fixed(ProbeCandidatePurpose purpose) => Rank(purpose) >= Rank(ProbeCandidatePurpose.FurnitureTop);

            // A support covered by another of at least its importance within the cluster radius, in sight.
            static string Covered(ProbeCandidate probe, List<ProbeCandidate> zone, ProbeGeometryIndex geometry, ProbeLayoutSettings settings)
            {
                var keeper = zone.Where(other => other != probe && other.zone == probe.zone && Rank(other.purpose) >= Rank(probe.purpose)
                        && (other.position - probe.position).magnitude < settings.ClusterRadius && geometry.Visible(probe.position, other.position))
                    .OrderByDescending(other => Rank(other.purpose)).FirstOrDefault();
                return keeper == null ? null : $"the same place is marked by {keeper.purpose} {(keeper.position - probe.position).magnitude:0.00} m away";
            }
        }

        // How much a probe matters, low first: the order the optimisation may remove them in. Opening pairs, windows, lamps'
        // pools, the volume fill (its spacing sets how many there are), the two sides of a light's edge (a pair across it, which
        // a support of the other light would stand in for) and hand-placed probes never go.
        private const int Never = 9;

        private static int Rank(ProbeCandidatePurpose purpose) => purpose switch
        {
            ProbeCandidatePurpose.Coverage => 2,
            ProbeCandidatePurpose.Isolation => 3,
            ProbeCandidatePurpose.FurnitureEdge => 4,
            ProbeCandidatePurpose.FurnitureLow => 5,
            ProbeCandidatePurpose.FurnitureTop => 6,
            ProbeCandidatePurpose.ProtrusionLow or ProbeCandidatePurpose.ProtrusionHigh => 7,
            ProbeCandidatePurpose.CornerLow or ProbeCandidatePurpose.CornerHigh or ProbeCandidatePurpose.Corner => 8,
            _ => Never,
        };

        // Why a probe crowds: another of its zone in sight too close, or the middle of a row of three at about one height.
        private static string Crowding(ProbeCandidate probe, List<ProbeCandidate> zone, ProbeGeometryIndex geometry, ProbeLayoutSettings settings)
        {
            var p = probe.position;
            var near = zone.Where(other => other != probe && other.zone == probe.zone && (other.position - p).sqrMagnitude <= settings.LineLength * settings.LineLength).ToList();
            var close = near.FirstOrDefault(other => (other.position - p).magnitude < settings.ClusterRadius && geometry.Visible(p, other.position));
            if (close != null)
                return $"a cluster, closer than {settings.ClusterRadius:0.00} m to another probe ({(close.position - p).magnitude:0.00} m)";
            var level = near.Where(other => Mathf.Abs(other.position.y - p.y) <= settings.LineHeightBand).ToList();
            for (int a = 0; a < level.Count; a++)
                for (int c = a + 1; c < level.Count; c++)
                {
                    var from = level[a].position;
                    var to = level[c].position;
                    var segment = to - from;
                    if (segment.sqrMagnitude > settings.LineLength * settings.LineLength)
                        continue;
                    float t = Vector3.Dot(p - from, segment) / segment.sqrMagnitude;
                    if (t < .15f || t > .85f || (from + segment * t - p).magnitude > settings.LineTolerance)
                        continue;
                    if (geometry.Visible(from, p) && geometry.Visible(p, to))
                        return "in a row at one height between two others";
                }
            return null;
        }

        private static float Percentile(List<float> sorted, float fraction) =>
            sorted.Count == 0 ? 0f : sorted[Mathf.Clamp(Mathf.CeilToInt(fraction * sorted.Count) - 1, 0, sorted.Count - 1)];

        // Unity's tetrahedralization of a probe set with each tetrahedron's vertices mapped back to their candidates.
        internal sealed class Hull
        {
            public readonly List<Vector3[]> Tetrahedra = new List<Vector3[]>();
            public readonly List<ProbeCandidate[]> Vertices = new List<ProbeCandidate[]>();

            // Tetrahedra by the cells of a coarse grid their boxes touch, in increasing index: Find returns the same first match
            // as a scan of all of them, without the scan. A cell's list is made when a point first falls in it: one room's points
            // need a few hundred cells, while the boxes of the whole level's tetrahedra (some span it) touch hundreds of
            // thousands, 17 million entries on Level_Plan.
            private float _bucketSize = 1f;
            private readonly List<(Vector3Int from, Vector3Int to)> _boxes = new List<(Vector3Int, Vector3Int)>();
            private readonly Dictionary<Vector3Int, int[]> _buckets = new Dictionary<Vector3Int, int[]>(GridKeyComparer.Cell3);

            // eager: every cell of every box filled at once, as before; the reference the tests compare the lookup with.
            public static Hull Build(List<ProbeCandidate> probes, Tetrahedralizer tetrahedralize, float bucketSize = 1f, bool eager = false)
            {
                Tetrahedralized(probes, tetrahedralize, out var indices, out var positions);
                return Build(probes, indices, positions, bucketSize, eager);
            }

            // Unity's tetrahedra of a probe set as the editor gives them: the one call of a hull's making that is Unity's (the
            // main thread, not to be split). Build maps them to the probes, which needs no Unity object.
            public static void Tetrahedralized(List<ProbeCandidate> probes, Tetrahedralizer tetrahedralize, out int[] indices, out Vector3[] positions)
            {
                using (ProbeTimings.Measure(ProbeTimings.Tetrahedralize))
                    tetrahedralize(probes.Select(probe => probe.position).ToArray(), out indices, out positions);
            }

            // The hull of tetrahedra made before (Tetrahedralized). Pure: safe on a worker.
            public static Hull Build(List<ProbeCandidate> probes, int[] indices, Vector3[] positions, float bucketSize = 1f, bool eager = false)
            {
                using var timing = ProbeTimings.Measure(ProbeTimings.HullBuild);
                // Unity returns the input positions; the nearest probe only where one does not match exactly.
                var byPosition = new Dictionary<Vector3, ProbeCandidate>(ExactVector3Comparer.Instance);
                foreach (var probe in probes)
                    byPosition.TryAdd(probe.position, probe);
                var owner = positions.Select(position => byPosition.TryGetValue(position, out var probe)
                    ? probe : probes.OrderBy(other => (other.position - position).sqrMagnitude).First()).ToArray();
                var hull = new Hull { _bucketSize = Mathf.Max(.25f, bucketSize) };
                var lists = eager ? new Dictionary<Vector3Int, List<int>>(GridKeyComparer.Cell3) : null;
                for (int t = 0; t + 3 < indices.Length; t += 4)
                {
                    var tetrahedron = new[] { positions[indices[t]], positions[indices[t + 1]], positions[indices[t + 2]], positions[indices[t + 3]] };
                    int index = hull.Tetrahedra.Count;
                    hull.Tetrahedra.Add(tetrahedron);
                    hull.Vertices.Add(new[] { owner[indices[t]], owner[indices[t + 1]], owner[indices[t + 2]], owner[indices[t + 3]] });
                    var min = Vector3.Min(Vector3.Min(tetrahedron[0], tetrahedron[1]), Vector3.Min(tetrahedron[2], tetrahedron[3]));
                    var max = Vector3.Max(Vector3.Max(tetrahedron[0], tetrahedron[1]), Vector3.Max(tetrahedron[2], tetrahedron[3]));
                    var from = hull.Bucket(min);
                    var to = hull.Bucket(max);
                    hull._boxes.Add((from, to));
                    if (lists == null)
                        continue;
                    for (int x = from.x; x <= to.x; x++)
                        for (int y = from.y; y <= to.y; y++)
                            for (int z = from.z; z <= to.z; z++)
                            {
                                var key = new Vector3Int(x, y, z);
                                if (!lists.TryGetValue(key, out var list))
                                    lists[key] = list = new List<int>();
                                list.Add(index);
                            }
                }
                if (lists != null)
                    foreach (var entry in lists)
                        hull._buckets[entry.Key] = entry.Value.ToArray();
                hull._eager = eager;
                return hull;
            }

            private bool _eager;

            // Cells looked up so far: how much of the grid the queries needed.
            public int Cells => _buckets.Count;

            private Vector3Int Bucket(Vector3 point) => Vector3Int.FloorToInt(point / _bucketSize);

            public int Find(Vector3 point, out Vector4 weights)
            {
                weights = default;
                var key = Bucket(point);
                if (!_buckets.TryGetValue(key, out var list))
                {
                    if (_eager)
                        return -1;
                    _buckets[key] = list = Collect(key);
                }
                foreach (int t in list)
                {
                    if (Barycentric(Tetrahedra[t], point, out weights))
                        return t;
                }
                return -1;
            }

            // The tetrahedra whose boxes touch the cell, in increasing index: the list the eager build makes for it.
            private int[] Collect(Vector3Int key)
            {
                using var timing = ProbeTimings.Measure(ProbeTimings.HullCells);
                var list = new List<int>();
                if (_blocks == null && ++_scans > ScansBeforeBlocks)
                    FileBlocks();
                if (_blocks == null)
                {
                    for (int t = 0; t < _boxes.Count; t++)
                        if (Touches(t, key))
                            list.Add(t);
                    return list.ToArray();
                }
                // The block's own and the wide ones, both in increasing index, taken together in that order.
                if (!_blocks.TryGetValue(Block(key), out var near))
                    near = NoTetrahedra;
                for (int i = 0, j = 0; i < near.Count || j < _wide.Count;)
                {
                    int t = j == _wide.Count || i < near.Count && near[i] < _wide[j] ? near[i++] : _wide[j++];
                    if (Touches(t, key))
                        list.Add(t);
                }
                return list.ToArray();
            }

            private bool Touches(int tetrahedron, Vector3Int key)
            {
                var (from, to) = _boxes[tetrahedron];
                return key.x >= from.x && key.x <= to.x && key.y >= from.y && key.y <= to.y && key.z >= from.z && key.z <= to.z;
            }

            // The tetrahedra by blocks of 8×8×8 cells, so that a cell is collected from its neighbourhood instead of from all of
            // them: a whole level's measure asks about tens of thousands of cells, one or two places in each. Those whose boxes
            // touch many blocks stand apart (the long ones on the hull, which would fill the index with themselves). Made once
            // several cells were asked about: a predictor's hull is asked one place and thrown away.
            private const int BlockShift = 3, WideBlocks = 64, ScansBeforeBlocks = 32;
            private static readonly List<int> NoTetrahedra = new List<int>();
            private Dictionary<Vector3Int, List<int>> _blocks;
            private readonly List<int> _wide = new List<int>();
            private int _scans;

            private static Vector3Int Block(Vector3Int cell) => new Vector3Int(cell.x >> BlockShift, cell.y >> BlockShift, cell.z >> BlockShift);

            private void FileBlocks()
            {
                _blocks = new Dictionary<Vector3Int, List<int>>(GridKeyComparer.Cell3);
                for (int t = 0; t < _boxes.Count; t++)
                {
                    var from = Block(_boxes[t].from);
                    var to = Block(_boxes[t].to);
                    if ((to.x - from.x + 1L) * (to.y - from.y + 1L) * (to.z - from.z + 1L) > WideBlocks)
                    {
                        _wide.Add(t);
                        continue;
                    }
                    for (int x = from.x; x <= to.x; x++)
                        for (int y = from.y; y <= to.y; y++)
                            for (int z = from.z; z <= to.z; z++)
                            {
                                var key = new Vector3Int(x, y, z);
                                if (!_blocks.TryGetValue(key, out var list))
                                    _blocks[key] = list = new List<int>();
                                list.Add(t);
                            }
                }
            }
        }

        // Each isolation probe left after thinning, taken out alone and measured again on the final set: a fix of an early round
        // can be made pointless by later ones. One by one, so two that cover for each other do not both go.
        private static IEnumerable<string> PruneIsolation(Checks checks)
        {
            var (candidates, report, settings) = (checks.Candidates, checks.Report, checks.Room.Settings);
            var isolation = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.purpose == ProbeCandidatePurpose.Isolation).ToList();
            if (isolation.Count == 0)
                yield break;
            yield return "Checking the isolation probes";
            foreach (string wait in checks.CheckAll())
                yield return wait;
            var before = report.Points.Select(point => (point.inside, point.leak)).ToArray();
            for (int i = 0; i < isolation.Count; i++)
            {
                yield return $"Checking the isolation probes: {i + 1} of {isolation.Count}";
                var probe = isolation[i];
                probe.status = ProbeCandidateStatus.Rejected;
                foreach (string wait in checks.CheckAll())
                    yield return wait;
                bool useless = report.Points.Select((point, k) => (point, k))
                    .All(entry => (entry.point.inside || !before[entry.k].inside) && entry.point.leak <= before[entry.k].leak + settings.PruneTolerance);
                if (useless)
                {
                    probe.check = "Not needed in the final set: without it the weight of probes from behind a wall grows at no use point";
                    report.AddedIsolation--;
                    before = report.Points.Select(point => (point.inside, point.leak)).ToArray();
                }
                else
                {
                    probe.status = ProbeCandidateStatus.Accepted;
                }
            }
        }

        // Isolation fixes of the last round measured at their points: one that did not lower the weight by `MinFixGain` (and left
        // it above FixFrom, the weight the check fixes from) is taken back; its point is given up. True when anything was taken back.
        private static bool TakeBackUseless(List<(ProbeUsePoint point, float before, List<ProbeCandidate> probes)> pending, List<ProbeUsePoint> givenUp, ProbeLayoutReport report,
            ProbeLayoutSettings settings)
        {
            bool any = false;
            foreach (var (point, before, probes) in pending)
            {
                if (!point.inside || point.leak <= settings.FixFrom || point.leak <= before * (1f - settings.MinFixGain))
                    continue;
                foreach (var probe in probes)
                {
                    probe.status = ProbeCandidateStatus.Rejected;
                    probe.check = $"Did not help: the weight of probes from behind the wall at {point.position:F2} was {before:0.00}, became {point.leak:0.00}";
                    report.AddedIsolation--;
                }
                givenUp.Add(point);
                any = true;
            }
            pending.Clear();
            return any;
        }

        // The probes the repairs may add to a room and the fixes a round of them makes: MaxAdded and FixesPerIteration for each
        // PointsPerBudget use points begun.
        internal static (int maxAdded, int fixesPerRound) Budget(int points, ProbeLayoutSettings settings)
        {
            int share = Mathf.Max(1, Mathf.CeilToInt(points / (float)Mathf.Max(1, settings.PointsPerBudget)));
            return (settings.MaxAdded * share, settings.FixesPerIteration * share);
        }

        // Points outside the hull first, then by their weight from behind a wall.
        private static IEnumerable<(ProbeUsePoint point, bool isolation)> Worst(List<(ProbeUsePoint point, bool isolation)> problems) =>
            problems.OrderBy(problem => problem.isolation ? 1 : 0).ThenByDescending(problem => problem.point.leak);

        // Problem points tried in a round for each fix it may make.
        private const int TriesPerFix = 4;

        // On the use point's side of the wall that separates it from the probe with the largest behind-the-wall weight, narrowing
        // the mixing layer where it matters (§9.1). First the pair of that probe (§6.1: mirrored through the wall, same height
        // and plan position). Else a column at the offset from a vertical wall, low and high by the local floor and ceiling, in a
        // slot along the wall — never at the heights where rays happened to cross it. Not a vertical wall: at the crossing,
        // halfway back to the use point, then the use point itself.
        private static IEnumerable<ProbeCandidate[]> IsolationProbes(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, ProbeSourceFilter barrier, List<ProbeCandidate> candidates,
            ProbeUsePoint point, ProbeCandidateSettings settings, ProbeLayoutSettings layout)
        {
            if (point.worst < 0)
                yield break;
            var target = candidates[point.worst].position;
            var direction = (target - point.position).normalized;
            if (!ProbeQuality.Wall(geometry, barrier, point.position, target, point.own, out var hit))
                yield break;
            var normal = Vector3.Dot(hit.normal, direction) > 0f ? -hit.normal : hit.normal;
            var reason = $"Isolation: at {point.position:F2} the weight of probes from behind the wall is {point.leak:0.00} (most of it from #{point.worst})";
            ProbeCandidate Make(Vector3 position, string where) =>
                new ProbeCandidate { position = position, found = position, purpose = ProbeCandidatePurpose.Isolation, reason = reason + where };

            // A slab between them (a ceiling, a floor): first a column on the point's side where the line crosses it, at the
            // point's level, as the open space's support under a slab.
            if (SlabColumn(point.position, hit.point, normal, at => ProbeCandidateGenerator.LocalFloorAndCeiling(space, at, out float f, out float c) ? (f, c) : ((float, float)?)null,
                    settings.Offset, out var low, out var high))
                yield return new[] { Make(low, ", under the slab where the line crosses it, bottom"), Make(high, ", under the slab where the line crosses it, top") };

            // §6.1 pair: the behind-the-wall probe mirrored onto this side of the wall, at the offset from this face, at its height.
            var mirror = target - normal * Vector3.Dot(target - hit.point, normal) + normal * settings.Offset;
            yield return new[] { Make(mirror, $", the pair of #{point.worst} through the wall") };

            // A vertical wall: columns in slots along it (the step, then half of it where the slot is taken), at the offset,
            // nearest to the use point. Neighbouring problems land in the same slot instead of a column each.
            var horizontal = new Vector3(normal.x, 0f, normal.z);
            if (horizontal.sqrMagnitude > .8f)
            {
                horizontal.Normalize();
                var tangent = Vector3.Cross(horizontal, Vector3.up);
                var plan = point.position - horizontal * Vector3.Dot(point.position - hit.point, horizontal) + horizontal * settings.Offset;
                // Slots count from the rooms' corner in the grid's axes, not from the world origin.
                float along = Vector3.Dot(space.Grid.ToLocal(plan) - space.Grid.Anchor, space.Grid.Inverse * tangent);
                foreach (float step in new[] { layout.WallPairStep, layout.WallPairStep * .5f })
                {
                    // Half up with a tolerance: use points on their lattice often fall exactly between two slots, where
                    // float noise would otherwise pick a different one for the same room turned in the world.
                    var slot = plan + tangent * (Mathf.Floor(along / step + .5f + 1e-3f) * step - along);
                    if (ProbeCandidateGenerator.LocalFloorAndCeiling(space, slot, out float floor, out float ceiling))
                        yield return new[]
                        {
                            Make(new Vector3(slot.x, floor + settings.Offset, slot.z), ", at the wall, bottom"),
                            Make(new Vector3(slot.x, ceiling - settings.Offset, slot.z), ", at the wall, top"),
                        };
                }
                yield break;
            }
            var atWall = hit.point + normal * settings.Offset;
            foreach (var position in new[] { atWall, Vector3.Lerp(atWall, point.position, .5f), point.position })
                yield return new[] { Make(position, "") };
        }

        // A face whose normal is up or down by more than this (about 45°) is a slab.
        internal const float SlabFace = .7f;

        // A slab (a floor, a ceiling) between a point and the probe behind it, met at `hit` with `normal` turned to the point:
        // a column on the point's side at the crossing's plan position, at the point's level, low and high by that level's
        // floor and ceiling there (floorAndCeiling at a point; null: none). False for a wall or with no floor and ceiling.
        internal static bool SlabColumn(Vector3 point, Vector3 hit, Vector3 normal, Func<Vector3, (float floor, float ceiling)?> floorAndCeiling,
            float offset, out Vector3 low, out Vector3 high)
        {
            low = high = default;
            if (Mathf.Abs(normal.y) <= SlabFace)
                return false;
            var at = new Vector3(hit.x, point.y, hit.z);
            var level = floorAndCeiling(at);
            if (level == null || level.Value.ceiling - level.Value.floor <= 2f * offset)
                return false;
            low = new Vector3(at.x, level.Value.floor + offset, at.z);
            high = new Vector3(at.x, level.Value.ceiling - offset, at.z);
            return true;
        }

        private static bool TooClose(ProbeGeometryIndex geometry, List<ProbeCandidate> candidates, ProbeCandidate probe, ProbeCandidateSettings settings) =>
            candidates.Any(candidate => InHull(candidate) && candidate.zone == probe.zone
                && (candidate.position - probe.position).magnitude < settings.MinSpacing && geometry.Visible(candidate.position, probe.position));

        // Isolation probes stay: each was added for a measured problem and stands in a wall column with its pair.
        private static bool Removable(ProbeCandidate candidate) => ProbeRoles.Removable(ProbeRoles.Room(candidate.purpose));

        // Probes the tetrahedralization is built from: the result plus the neighbours' context.
        internal static bool InHull(ProbeCandidate candidate) =>
            candidate.status == ProbeCandidateStatus.Accepted || candidate.status == ProbeCandidateStatus.Context;

        // The edges against this geometry's walls. The report takes the list itself: every room of a final check has the same.
        private static void Diagnose(ProbeGeometryIndex geometry, ProbeSourceFilter barrier, List<(Vector3 a, Vector3 b)> edges, int stretched, ProbeLayoutReport report)
        {
            using var timing = ProbeTimings.Measure(ProbeTimings.Diagnose);
            report.Edges = edges;
            for (int i = 0; i < edges.Count; i++)
            {
                var edge = edges[i];
                var direction = edge.b - edge.a;
                if (direction.sqrMagnitude > 1e-8f && geometry.Ray(edge.a, direction.normalized, direction.magnitude, out _, barrier))
                    report.BlockedEdges.Add(i);
            }
            report.EdgesThroughWalls = report.BlockedEdges.Count;
            report.Stretched += stretched;
        }

        // The unique edges of the tetrahedra in the order they first come, and how many tetrahedra are stretched.
        private static List<(Vector3 a, Vector3 b)> Edges(List<Vector3[]> tetrahedra, ProbeLayoutSettings settings, out int stretched)
        {
            var unique = new List<(Vector3 a, Vector3 b)>();
            var edges = new HashSet<(Vector3, Vector3)>();
            stretched = 0;
            foreach (var tetrahedron in tetrahedra)
            {
                float longest = 0f;
                for (int i = 0; i < 4; i++)
                    for (int j = i + 1; j < 4; j++)
                    {
                        longest = Mathf.Max(longest, (tetrahedron[i] - tetrahedron[j]).magnitude);
                        var a = tetrahedron[i]; var b = tetrahedron[j];
                        var edge = Compare(a, b) <= 0 ? (a, b) : (b, a);
                        if (edges.Add(edge))
                            unique.Add(edge);
                    }
                float inradius = Inradius(tetrahedron);
                if (inradius <= 1e-6f || longest / inradius > settings.StretchedRatio)
                    stretched++;
            }
            return unique;
        }

        private static int Compare(Vector3 a, Vector3 b)
        {
            int order = a.x.CompareTo(b.x);
            if (order == 0)
                order = a.y.CompareTo(b.y);
            return order != 0 ? order : a.z.CompareTo(b.z);
        }

        private static float Inradius(Vector3[] t)
        {
            float volume = Mathf.Abs(Vector3.Dot(t[1] - t[0], Vector3.Cross(t[2] - t[0], t[3] - t[0]))) / 6f;
            float area = Area(t[0], t[1], t[2]) + Area(t[0], t[1], t[3]) + Area(t[0], t[2], t[3]) + Area(t[1], t[2], t[3]);
            return area > 0f ? 3f * volume / area : 0f;
        }

        private static float Area(Vector3 a, Vector3 b, Vector3 c) => Vector3.Cross(b - a, c - a).magnitude * .5f;

        // Barycentric weights of p in the tetrahedron; true when p is inside (with a small tolerance on the faces).
        public static bool Barycentric(Vector3[] t, Vector3 p, out Vector4 weights)
        {
            weights = default;
            float total = Determinant(t[0], t[1], t[2], t[3]);
            if (Mathf.Abs(total) < 1e-9f)
                return false;
            weights.x = Determinant(p, t[1], t[2], t[3]) / total;
            weights.y = Determinant(t[0], p, t[2], t[3]) / total;
            weights.z = Determinant(t[0], t[1], p, t[3]) / total;
            weights.w = Determinant(t[0], t[1], t[2], p) / total;
            const float tolerance = -1e-4f;
            return weights.x >= tolerance && weights.y >= tolerance && weights.z >= tolerance && weights.w >= tolerance;
        }

        private static float Determinant(Vector3 a, Vector3 b, Vector3 c, Vector3 d) => Vector3.Dot(b - a, Vector3.Cross(c - a, d - a));
    }
}
