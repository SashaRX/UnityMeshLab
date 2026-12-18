using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    // The number of the open space's probes and their places, chosen by the error the player would see. At the check's places
    // (ProbeOutdoorSurface.MeasurePoints, MeasureHeight over the ground the player reaches) the true light is read by rays:
    // how much of the sun is seen, over a body's width (the probes hold the sun's occlusion when it is baked or mixed in
    // Shadowmask), and how much of the sky (the indirect light). The probes hold the same at their own places; a place gets the
    // blend of its tetrahedron's four. A place fails when the blend is off by more than a tolerance (for the sun: outside what
    // the body's width sees, so a body astride a shadow's edge takes any blend between its lit and its shaded side), when it is
    // outside the probes, or when probes behind a wall weigh in it.
    //
    // From a sparse start, pairs of probes are added at the worst places, round after round (at a shadow's edge, on both sides
    // of it), until the share of failing places reaches the target, the budget is spent, or a round gains too little. Probes
    // whose removal fails no place are then taken out, and probes closer than DuplicateDistance to another are one. Each round
    // is a point of Curve: probes against quality. The rooms' probes take part, as Unity joins them, and are not changed.
    internal sealed class ProbeOutdoorOptimizer
    {
        internal struct Quality
        {
            public int Probes, Tetrahedra, Places, Outside, Leaking, SunBad, SkyBad, Bad;
            // Of the places, the points walked round the corners of the walls, and how many of them fail.
            public int CornerPlaces, CornerBad;
            // Points in the rooms by their openings (RoomChecks), not among Places or Bad, and how many of them fail.
            public int RoomPlaces, RoomBad;
            // Points round the rooms' probes (RoomPoints), measured only while composing.
            public int RoomPoints, RoomPointsBad;
            // The rooms' player capsule centres (ComposeChecks), measured with every set: outside the probes, and inside them
            // with light from behind a wall.
            public int RoomCapsules, RoomCapsulesOutside, RoomCapsulesLeaking;
            // The capsule centres of the open ground by a room's wall (StreetChecks), measured with every set as the rooms':
            // outside the probes, and inside them with light from behind a wall.
            public int StreetCapsules, StreetCapsulesOutside, StreetCapsulesLeaking;
            // Points of the objects lit by the probes outside them (not among Places, Outside or Bad).
            public int UsersOutside;
            // Of them, those inside the probes that take light from behind a wall (over LeakTolerance).
            public int UsersLeaking;
            public float SunMean, SkyMean;

            public float BadShare => Places > 0 ? Bad / (float)Places : 0f;
        }

        internal sealed class Place
        {
            public Vector3 position;
            // -1: no place of the ground; an object lit by the probes (user), checked for being inside them only.
            public int span;
            // The sun over the body's width: the mean, the least and the most of its points; the sky.
            public float sun, sunLow, sunHigh, sky;
            public string user;
            public string zone;
            // A room capsule's layout promises coverage and isolation, not an outdoor sun/sky approximation.
            public bool leakOnly;
            // Of the open ground by a room's wall (StreetChecks): only a room's probe behind a wall (_roomLight) counts as light
            // from behind one; the open space's own probes there are the places' to judge.
            public bool roomLightOnly;
            // An object's own geometry sources (ProbeReceiver.own): its surfaces are not a wall between its point and the probes.
            public HashSet<int> own;
            // Of the last measure; corners: the probes of the place's tetrahedron.
            public bool inside;
            public float sunError, skyError, leak, score;
            // The probes' blend of the sun there, and the probes of the place's tetrahedron.
            public float sunBlend;
            // A point walked round a corner of the walls (ProbeOutdoorSurface.CornerPoints).
            public bool corner;
            // The wall in front of the heaviest probe behind one: where the line to it is hit, and the face's side the place is
            // on (leak > 0 only).
            public Vector3 leakHit, leakFace;
            // The face hit is a slab (a floor or a ceiling), not a wall.
            public bool leakSlab;
            // The corner (0..3) of the heaviest probe behind a wall, -1 with none.
            public int leakCorner = -1;
            public readonly Vector3[] corners = new Vector3[4];
            // The line to each probe it has been measured with: whether a wall stands on it and where (Wall). It depends on the
            // place and the probe alone (the geometry and the barriers are the optimizer's for its whole run), so a probe met
            // again in another tetrahedron, or in the same one with its corners in another order, costs no ray. Not part of a
            // measure: Snapshot and Restore leave it.
            internal Dictionary<Vector3, (bool wall, ProbeSurfaceHit hit)> walls;

            // Over the tolerances. A little slack: a blend at a tolerance exactly (a place a quarter of the way between a
            // pair's probes) passes, whatever the float's last bit says.
            public bool Fails => score > 1f + 1e-3f;

            // The last measure, to put back when the probes go back to what they were.
            public Place Snapshot()
            {
                var copy = new Place();
                copy.Restore(this);
                return copy;
            }

            public void Restore(Place measured)
            {
                inside = measured.inside;
                sunError = measured.sunError; skyError = measured.skyError; leak = measured.leak; score = measured.score;
                sunBlend = measured.sunBlend;
                leakHit = measured.leakHit; leakFace = measured.leakFace; leakSlab = measured.leakSlab; leakCorner = measured.leakCorner;
                Array.Copy(measured.corners, corners, 4);
            }
        }

        private const float LookupCell = 4f;

        private readonly ProbeOutdoorSurface _surface;
        private readonly ProbeGeometryIndex _geometry;
        private readonly ProbeOutdoorSettings _settings;
        private readonly ProbeLayout.Tetrahedralizer _tetrahedralize;
        private readonly Vector3[] _rooms;
        // The probes that hold a room's light: the rooms' own (not the moving leaves' centres among the fixed probes).
        private readonly HashSet<Vector3> _roomLight;
        // The rooms' probes at their openings (a window's or a door's jambs, inside and on the outer face).
        private readonly Vector3[] _openings;
        private readonly CancellationToken _cancel;
        private readonly ProbeSourceFilter _casts, _barrier, _roomBarrier;
        private readonly Vector3[] _sunRays, _skyRays;
        private readonly bool _sun;
        private readonly Dictionary<Vector3, (float sun, float sky)> _light = new Dictionary<Vector3, (float, float)>(ExactVector3Comparer.Instance);

        public List<Place> Places { get; private set; } = new List<Place>();
        // Points in the rooms by their openings, measured as the places are: the open space's probes stand in their
        // tetrahedra through the opening. They are not the open space's places (not in Places, Quality.Bad or the curve's
        // share); a pair added that makes one of them fail is taken back, and taking a probe out that makes one fail puts it
        // back, as for a place.
        public List<Place> RoomChecks { get; private set; } = new List<Place>();
        // Pairs taken back for a room's point by its opening.
        public int TakenBackForRooms { get; private set; }
        // The rooms' player capsule centres (their layout's points that are no object's), judged on light from behind a wall
        // alone. Like RoomChecks they are not the open space's places and call for no probe; every step that adds, merges or
        // takes out the open space's probes takes back what makes one that passed fail, as for a place.
        public List<Place> ComposeChecks { get; }
        // Pairs across the sun's shadow taken back for a room's point (RoomChecks, ComposeChecks).
        public int SunGapsTakenBack { get; private set; }
        // By step, the room capsule centres that passed before it and fail after it with nothing of the step's to blame.
        public Dictionary<string, int> RoomCapsulesFailedUnblamed { get; } = new Dictionary<string, int>();
        // The same for the capsule centres of the ground by a room's wall (StreetChecks).
        public Dictionary<string, int> StreetCapsulesFailedUnblamed { get; } = new Dictionary<string, int>();
        // The player's capsule centres over the open ground by a room's wall (StreetGuardReach from a wall that keeps a room's
        // light in): judged on a room's probes behind a wall alone (roomLightOnly), and held by the same steps as ComposeChecks.
        // The open space's places stand MeasureStep apart; a step's probe can bring a room's probe into the tetrahedra of the
        // ground between them (a facade's pavement and a room's corner probe), which no place sees.
        public List<Place> StreetChecks { get; private set; } = new List<Place>();
        private IEnumerable<Place> Checked => Places.Concat(RoomChecks).Concat(ComposeChecks).Concat(StreetChecks);
        private IEnumerable<Place> RoomGuards => RoomChecks.Concat(ComposeChecks).Concat(StreetChecks);
        // What the last step's supports in the rooms are held to: the open space's places, the points by the openings and those
        // round the rooms' probes. The rooms' capsule centres are not: a support stands in a room to fix that room's points, and
        // a batch of them held to every centre a support moves loses the supports the rooms need (Area_1_3_Landing on
        // Level_Plan: 282 supports → 243, its capsule centres lit from behind a wall 1 → 19).
        // The pavement by a room's wall is held too: a support moves the tetrahedra round it, and may join a room's probe to
        // the pavement across the wall.
        internal IEnumerable<Place> ComposeHeld => Places.Concat(RoomChecks).Concat(RoomPoints).Concat(StreetChecks);
        public List<Quality> Curve { get; } = new List<Quality>();
        public int Removed { get; private set; }
        // Probes merged with a neighbour into one between them (the neighbour taken out).
        public int Merged { get; private set; }
        // Objects lit by the probes (ProbeRun.ProbeUsers): outside the probes at the first measure and at the last, probes added near them.
        public int UsersOutsideFirst { get; private set; } = -1;
        public int UsersOutside { get; private set; }
        public int UsersAdded { get; private set; }
        // Of them, probes on an object's side of the wall it took light from behind.
        public int UsersSupported { get; private set; }
        public int Users => Places.Count(place => place.user != null);
        // Objects lit by the probes inside them whose probes behind a wall weigh over LeakTolerance (their light is not
        // checked, only that they are inside), and the objects left out as far under or over the level's places.
        public int UsersLeaking { get; private set; }
        public List<string> UsersLeftOut { get; } = new List<string>();
        public int Duplicates { get; private set; }

        // sources: as the geometry's triangles name them (null: every triangle casts shadows and is a wall).
        public ProbeOutdoorSurface Surface => _surface;

        private readonly ProbeReceiver[] _users;

        // users: the objects lit by the probes, anywhere in the level's volume, on or off the NavMesh: each must be inside
        // the probes (its anchor or its bounds' middle, a proxy volume's corners).
        public ProbeOutdoorOptimizer(ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources,
            ProbeOutdoorSettings settings, ProbeLayout.Tetrahedralizer tetrahedralize, IEnumerable<Vector3> rooms, CancellationToken cancel,
            IEnumerable<ProbeReceiver> users = null, IEnumerable<Vector3> openings = null, IEnumerable<ProbeUsePoint> roomUsePoints = null,
            IEnumerable<string> roomDoorLeaves = null, IEnumerable<Vector3> roomLight = null)
        {
            _users = (users ?? Enumerable.Empty<ProbeReceiver>()).ToArray();
            _openings = (openings ?? Enumerable.Empty<Vector3>()).Distinct().ToArray();
            _surface = surface;
            _geometry = geometry;
            _settings = settings;
            _tetrahedralize = tetrahedralize;
            _rooms = (rooms ?? Enumerable.Empty<Vector3>()).Distinct().ToArray();
            // The fixed probes are the rooms' and the moving leaves' centres in the open (ProbeRun): only the rooms' hold a
            // room's light. With none given, all of them.
            _roomLight = new HashSet<Vector3>(roomLight ?? _rooms, ExactVector3Comparer.Instance);
            ComposeChecks = (roomUsePoints ?? Enumerable.Empty<ProbeUsePoint>()).Where(point => point.name == null)
                .Select(point => new Place { position = point.position, zone = point.zone, span = -1, leakOnly = true }).ToList();
            _cancel = cancel;
            var layout = new ProbeLayoutSettings { GlassIsolates = settings.GlassIsolates };
            _casts = sources == null ? null
                : new ProbeSourceFilter(source => source >= 0 && source < sources.Count && sources[source].castsShadows && !sources[source].moves);
            _barrier = sources == null ? null
                : new ProbeSourceFilter(source => source >= 0 && source < sources.Count && ProbeLayout.Separates(sources[source], layout));
            var leaves = new HashSet<string>(roomDoorLeaves ?? Enumerable.Empty<string>());
            // The same fixed furniture leaves as ProbeLayout.MeasureAt. Opening leaves remain excluded.
            _roomBarrier = sources == null ? null : new ProbeSourceFilter(source => source >= 0 && source < sources.Count
                && (ProbeLayout.Separates(sources[source], layout) || (sources[source].kind == ProbeGeometryClass.Furniture
                    && !sources[source].opens && leaves.Contains(sources[source].group))));
            _sun = settings.SunDirection.sqrMagnitude > 1e-6f;
            _sunRays = _sun ? ProbeOutdoorSurface.SunRays(settings.SunDirection.normalized, settings.SunAngle) : Array.Empty<Vector3>();
            _skyRays = SkyRays(Mathf.Max(4, settings.SkyRays));
        }

        // Directions over the upper half, denser towards the zenith (cosine-weighted), on a golden spiral.
        internal static Vector3[] SkyRays(int count) => Enumerable.Range(0, count).Select(i =>
        {
            float u = (i + .5f) / count, phi = i * 2.39996323f, r = Mathf.Sqrt(u);
            return new Vector3(r * Mathf.Cos(phi), Mathf.Sqrt(1f - u), r * Mathf.Sin(phi)).normalized;
        }).ToArray();

        private bool Blocked(Vector3 from, Vector3 direction, float distance, ProbeSourceFilter filter) =>
            _geometry != null && _geometry.Ray(from, direction, distance, out _, filter);

        // How much of the sun a point sees (1 with no sun to look at), and of the sky.
        internal float Sun(Vector3 point) => _sun ? _sunRays.Count(ray => !Blocked(point, ray, _settings.SunReach, _casts)) / (float)_sunRays.Length : 1f;

        internal float Sky(Vector3 point) => _skyRays.Count(ray => !Blocked(point, ray, _settings.SkyReach, _casts)) / (float)_skyRays.Length;

        private (float sun, float sky) Light(Vector3 probe)
        {
            if (!_light.TryGetValue(probe, out var light))
                _light[probe] = light = (Sun(probe), Sky(probe));
            return light;
        }

        // The places and their true light: the sun over a body's width (the middle and four points BodyRadius off).
        public void ReadPlaces()
        {
            Places = new List<Place>();
            foreach (var (point, span) in _surface.MeasurePoints(_settings))
            {
                if ((Places.Count & 0xFF) == 0)
                    _cancel.ThrowIfCancellationRequested();
                if (_surface.InExcluded(point) || (_geometry != null && !_geometry.IsFree(point, _settings.MinClearance)))
                    continue;
                Places.Add(PlaceAt(point, span));
            }
            foreach (var (point, span) in _surface.CornerPoints)
            {
                if (_surface.InExcluded(point) || (_geometry != null && !_geometry.IsFree(point, _settings.MinClearance)))
                    continue;
                var place = PlaceAt(point, span);
                place.corner = true;
                Places.Add(place);
            }
            // Objects far under or over every place of the ground (a model parked out of sight) are not the player's: left out.
            float lowest = float.PositiveInfinity, highest = float.NegativeInfinity;
            foreach (var place in Places)
            {
                lowest = Mathf.Min(lowest, place.position.y);
                highest = Mathf.Max(highest, place.position.y);
            }
            UsersLeftOut.Clear();
            bool ground = Places.Count > 0;
            foreach (var receiver in _users)
            {
                var point = receiver.position;
                if (ground && (point.y < lowest - _settings.UsersBelow || point.y > highest + _settings.UsersAbove))
                {
                    UsersLeftOut.Add($"{receiver.name} at Y {point.y:0.#}");
                    continue;
                }
                Places.Add(new Place { position = point, span = -1, user = receiver.name, own = receiver.own, sun = 1f, sunLow = 1f, sunHigh = 1f, sky = 1f });
            }
            RoomChecks = ReadRoomChecks();
            StreetChecks = ReadStreetChecks();
        }

        // Over every open floor of the ground within StreetGuardReach of a wall that keeps a room's light in (as the rooms'
        // points see one, _roomBarrier; ByARoomsWall), the player's capsule centres (ProbeLayoutSettings.UseHeights), free of
        // the geometry.
        private List<Place> ReadStreetChecks()
        {
            var checks = new List<Place>();
            if (_settings.StreetGuardReach <= 0f || _geometry == null || _roomBarrier == null || _rooms.Length == 0)
                return checks;
            var heights = new ProbeLayoutSettings().UseHeights;
            var spans = _surface.Spans;
            for (int column = 0; column < _surface.ColumnCount; column++)
            {
                if ((column & 0xFFF) == 0)
                    _cancel.ThrowIfCancellationRequested();
                var center = _surface.ColumnCenter(column);
                for (int i = _surface.Start[column]; i < _surface.Start[column + 1]; i++)
                {
                    if (!ProbeOutdoorSurface.Open(spans[i]))
                        continue;
                    var middle = new Vector3(center.x, spans[i].floor + 1f, center.z);
                    if (!ByARoomsWall(middle))
                        continue;
                    // Each height left out where it is in an excluded volume, as the places are: a volume may hold the
                    // ground's lower capsule centres and not its middle.
                    foreach (float height in heights)
                    {
                        var point = new Vector3(center.x, spans[i].floor + height, center.z);
                        if (!_surface.InExcluded(point) && _geometry.IsFree(point, _settings.MinClearance))
                            checks.Add(new Place { position = point, zone = StreetZone, span = i, leakOnly = true, roomLightOnly = true });
                    }
                }
            }
            return checks;
        }

        internal const string StreetZone = "by a room's wall";

        // A wall that keeps a room's light in within StreetGuardReach of the point across the ground, level with it: the floor
        // under it and a ceiling over it are no wall.
        private bool ByARoomsWall(Vector3 point)
        {
            // A wall turned between two of the eight directions is met by the nearer of them within 22.5° of its normal: the
            // rays go that much further, and the distance to the wall is taken square to its face.
            float reach = _settings.StreetGuardReach, ray = reach / Mathf.Cos(22.5f * Mathf.Deg2Rad) + 1e-3f;
            foreach (var direction in RoomCheckDirections)
                if (_geometry.Ray(point, direction, ray, out var hit, _roomBarrier) && hit.distance * Mathf.Abs(Vector3.Dot(direction, hit.normal)) <= reach)
                    return true;
            return false;
        }

        // Around each probe of an opening, level with it, RoomCheckReach off in eight directions: the points the probe sees
        // with no wall between, free of the geometry, that stand in a room (no open ground of the player's at their level
        // under them), RoomCheckSpacing apart.
        private const float RoomCheckSpacing = .75f;
        private static readonly float[] RoomCheckReach = { 1f, 2f };

        private List<Place> ReadRoomChecks()
        {
            var checks = new List<Place>();
            if (_openings.Length == 0 || _surface == null)
                return checks;
            var kept = new SpatialSet(Enumerable.Empty<Vector3>(), RoomCheckSpacing, _cancel);
            foreach (var opening in _openings)
            {
                _cancel.ThrowIfCancellationRequested();
                foreach (var direction in RoomCheckDirections)
                    foreach (float reach in RoomCheckReach)
                    {
                        var point = opening + direction * reach;
                        if (kept.Near(point) || !InRoom(point))
                            continue;
                        if (_geometry != null && (!_geometry.IsFree(point, _settings.MinClearance) || _geometry.Ray(opening, direction, reach, out _, _barrier)))
                            continue;
                        kept.Add(point);
                        checks.Add(PlaceAt(point, -1));
                    }
            }
            return checks;
        }

        private static readonly Vector3[] RoomCheckDirections =
        {
            Vector3.forward, Vector3.back, Vector3.left, Vector3.right,
            new Vector3(1f, 0f, 1f).normalized, new Vector3(-1f, 0f, 1f).normalized, new Vector3(1f, 0f, -1f).normalized, new Vector3(-1f, 0f, -1f).normalized,
        };

        // In a room the interiors calculate: the open space's span round the point is one of theirs. A point just outside a
        // room's wall, where no player's open ground reaches, is in a room by InRoom alone.
        private bool InInterior(Vector3 point)
        {
            int column = _surface.ColumnAt(point);
            if (column < 0)
                return false;
            for (int i = _surface.Start[column]; i < _surface.Start[column + 1]; i++)
            {
                var span = _surface.Spans[i];
                if (span.floor <= point.y && point.y <= span.ceiling)
                    return span.interior;
            }
            return false;
        }

        // In a room: the floor under the point (within a storey) has no open ground of the player's at its level.
        private bool InRoom(Vector3 point)
        {
            if (_geometry == null || !_geometry.Ray(point, Vector3.down, 4f, out var floor))
                return false;
            int column = _surface.ColumnAt(point);
            return column < 0 || _surface.OpenAtLevel(column, floor.point.y, _settings.LevelGap) < 0;
        }

        // One place of the player and its true light: the sun over a body's width (the middle and four points BodyRadius off).
        internal Place PlaceAt(Vector3 point, int span)
        {
            float sun = 1f, low = 1f, high = 1f;
            if (_sun)
            {
                float r = _settings.BodyRadius;
                var seen = new[] { Vector3.zero, new Vector3(r, 0f, 0f), new Vector3(-r, 0f, 0f), new Vector3(0f, 0f, r), new Vector3(0f, 0f, -r) }
                    .Select(offset => Sun(point + offset)).ToArray();
                sun = seen.Average();
                low = seen.Min();
                high = seen.Max();
            }
            return new Place { position = point, span = span, sun = sun, sunLow = low, sunHigh = high, sky = Sky(point) };
        }

        // Points walked in order (round a corner, through a door), each against the probes (with the rooms') as a place is:
        // its true light, the probes' blend, the weight from behind a wall. The level's places are left as they are.
        internal List<Place> MeasureRoute(IReadOnlyList<Vector3> route, IReadOnlyCollection<Vector3> probes)
        {
            var places = route.Select(point => PlaceAt(point, -1)).ToList();
            int all = Tetrahedralize(probes, out var indices, out var positions);
            if (all < 4 || indices == null)
            {
                foreach (var place in places)
                    place.score = float.PositiveInfinity;
                return places;
            }
            var lookup = Lookup(indices, positions);
            foreach (var place in places)
                MeasurePlace(place, indices, positions, lookup);
            return places;
        }

        // Every place against the probes (with the rooms'); the places get their errors, the quality is returned.
        // Light from behind a wall over the tolerance, with the slack of Place.Fails: a count agrees with the points it counts.
        private bool OverLeak(float leak) => leak > _settings.LeakTolerance * (1f + 1e-3f);

        public Quality Measure(IReadOnlyCollection<Vector3> probes)
        {
            var all = Tetrahedralize(probes, out var indices, out var positions);
            return Evaluate(probes.Count, all, indices, positions);
        }

        // The same as steps: Unity's tetrahedralization on the main thread, the places on a worker; the editor stays alive
        // and the run can be cancelled while it measures.
        // only: the places to measure again, the others keep their last measure (their tetrahedra are known not to change).
        private IEnumerable<string> MeasureSteps(IReadOnlyCollection<Vector3> probes, string stage, Action<Quality> done, Func<Place, bool> only = null)
        {
            int all = Tetrahedralize(probes, out var indices, out var positions);
            var work = Task.Run(() => Evaluate(probes.Count, all, indices, positions, only), _cancel);
            Started?.Invoke(work);
            while (!work.IsCompleted)
                yield return stage;
            done(work.GetAwaiter().GetResult());
        }

        private int Tetrahedralize(IReadOnlyCollection<Vector3> probes, out int[] indices, out Vector3[] positions)
        {
            var all = probes.Concat(_rooms).Distinct().ToArray();
            indices = null;
            positions = null;
            if (all.Length >= 4)
                using (ProbeTimings.Measure(ProbeTimings.OutdoorTetrahedra))
                    _tetrahedralize(all, out indices, out positions);
            return all.Length;
        }

        private Quality Evaluate(int own, int all, int[] indices, Vector3[] positions, Func<Place, bool> only = null)
        {
            var quality = new Quality { Probes = own, Places = Places.Count - Users };
            if (all < 4 || indices == null)
                return WithoutTetrahedra(quality);
            quality.Tetrahedra = indices.Length / 4;
            Dictionary<Vector3Int, List<int>> lookup;
            using (ProbeTimings.Measure(ProbeTimings.OutdoorLookup))
                lookup = Lookup(indices, positions);
            using (ProbeTimings.Measure(ProbeTimings.OutdoorPlaces))
            {
                MeasurePlaces(indices, positions, lookup, only, ref quality);
                quality.RoomPlaces = RoomChecks.Count;
                quality.RoomBad = MeasureChecks(RoomChecks, indices, positions, lookup, only);
                MeasureCapsules(indices, positions, lookup, only, ref quality);
                if (_composing)
                {
                    quality.RoomPoints = RoomPoints.Count;
                    quality.RoomPointsBad = MeasureChecks(RoomPoints, indices, positions, lookup, only);
                }
            }
            UsersOutside = quality.UsersOutside;
            UsersLeaking = quality.UsersLeaking;
            if (UsersOutsideFirst < 0)
                UsersOutsideFirst = UsersOutside;
            return quality;
        }

        private Quality WithoutTetrahedra(Quality quality)
        {
            foreach (var place in Checked)
                ResetMeasurement(place);
            quality.Outside = quality.Bad = quality.Places;
            quality.RoomPlaces = quality.RoomBad = RoomChecks.Count;
            quality.RoomCapsules = quality.RoomCapsulesOutside = ComposeChecks.Count;
            quality.StreetCapsules = quality.StreetCapsulesOutside = StreetChecks.Count;
            quality.UsersOutside = UsersOutside = Users;
            if (UsersOutsideFirst < 0)
                UsersOutsideFirst = UsersOutside;
            return quality;
        }

        private void MeasurePlaces(int[] indices, Vector3[] positions, Dictionary<Vector3Int, List<int>> lookup,
            Func<Place, bool> only, ref Quality quality)
        {
            double sunSum = 0, skySum = 0;
            for (int i = 0; i < Places.Count; i++)
            {
                if ((i & 0xFF) == 0)
                    _cancel.ThrowIfCancellationRequested();
                var place = Places[i];
                if (only == null || only(place))
                    MeasurePlace(place, indices, positions, lookup);
                if (place.user != null)
                    CountUser(place, ref quality);
                else
                    CountGroundPlace(place, ref quality, ref sunSum, ref skySum);
            }
            quality.Places = Places.Count - Users;
            int inside = quality.Places - quality.Outside;
            quality.SunMean = inside > 0 ? (float)(sunSum / inside) : 0f;
            quality.SkyMean = inside > 0 ? (float)(skySum / inside) : 0f;
        }

        private void CountUser(Place place, ref Quality quality)
        {
            place.score = place.inside ? 0f : float.PositiveInfinity;
            quality.UsersOutside += place.inside ? 0 : 1;
            quality.UsersLeaking += place.inside && place.leak > _settings.LeakTolerance ? 1 : 0;
        }

        private void CountGroundPlace(Place place, ref Quality quality, ref double sunSum, ref double skySum)
        {
            if (!place.inside)
            {
                quality.Outside++;
                quality.Bad++;
                return;
            }
            sunSum += place.sunError;
            skySum += place.skyError;
            if (place.sunError > _settings.SunTolerance * (1f + 1e-3f)) quality.SunBad++;
            if (place.skyError > _settings.SkyTolerance * (1f + 1e-3f)) quality.SkyBad++;
            if (OverLeak(place.leak)) quality.Leaking++;
            if (place.Fails) quality.Bad++;
            if (place.corner)
            {
                quality.CornerPlaces++;
                if (place.Fails) quality.CornerBad++;
            }
        }

        private int MeasureChecks(IEnumerable<Place> checks, int[] indices, Vector3[] positions,
            Dictionary<Vector3Int, List<int>> lookup, Func<Place, bool> only)
        {
            int bad = 0;
            foreach (var check in checks)
            {
                if (only == null || only(check))
                    MeasurePlace(check, indices, positions, lookup);
                if (check.Fails) bad++;
            }
            return bad;
        }

        private void MeasureCapsules(int[] indices, Vector3[] positions, Dictionary<Vector3Int, List<int>> lookup,
            Func<Place, bool> only, ref Quality quality)
        {
            // One scratch buffer for the whole lattice; MeasureTetrahedron copies corners into each place's own array.
            var corners = new Vector3[4];
            for (int i = 0; i < ComposeChecks.Count; i++)
            {
                if ((i & 0xFF) == 0)
                    _cancel.ThrowIfCancellationRequested();
                var point = ComposeChecks[i];
                MeasureCapsule(point, indices, positions, lookup, only, corners);
                quality.RoomCapsules++;
                if (!point.inside) quality.RoomCapsulesOutside++;
                else if (OverLeak(point.leak)) quality.RoomCapsulesLeaking++;
            }
            for (int i = 0; i < StreetChecks.Count; i++)
            {
                if ((i & 0xFF) == 0)
                    _cancel.ThrowIfCancellationRequested();
                var point = StreetChecks[i];
                MeasureCapsule(point, indices, positions, lookup, only, corners);
                quality.StreetCapsules++;
                if (!point.inside) quality.StreetCapsulesOutside++;
                else if (OverLeak(point.leak)) quality.StreetCapsulesLeaking++;
            }
        }

        // Use the same first containing tetrahedron as a full measure, including ties on shared faces. A set of co-spherical
        // probes can split differently even when no position changed. Reuse the whole measure only when the actual ordered
        // corners match; an explicit selection still forces a fresh measure. Otherwise the tetrahedron is measured again in
        // its own order, the lines to the probes it has met already taken from the place (Place.walls), not cast again.
        private void MeasureCapsule(Place point, int[] indices, Vector3[] positions, Dictionary<Vector3Int, List<int>> lookup,
            Func<Place, bool> only, Vector3[] corners) =>
            MeasurePlace(point, indices, positions, lookup, reuse: only == null || !only(point), corners: corners);

        // A tetrahedron over more cells than this is not spread over them: it is checked for every place (BigCell).
        private const int MaxCellsPerTetrahedron = 4096;
        private static readonly Vector3Int BigCell = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);

        private Dictionary<Vector3Int, List<int>> Lookup(int[] indices, Vector3[] positions)
        {
            var lookup = new Dictionary<Vector3Int, List<int>>(GridKeyComparer.Cell3) { [BigCell] = new List<int>() };
            // Each box grown a little: a point the weights' tolerance takes may lie just past it.
            var grow = Vector3.one * .01f;
            for (int t = 0; t + 3 < indices.Length; t += 4)
            {
                if ((t & 0x3FF) == 0)
                    _cancel.ThrowIfCancellationRequested();
                Vector3 a = positions[indices[t]], b = positions[indices[t + 1]], c = positions[indices[t + 2]], d = positions[indices[t + 3]];
                var min = Vector3Int.FloorToInt((Vector3.Min(Vector3.Min(a, b), Vector3.Min(c, d)) - grow) / LookupCell);
                var max = Vector3Int.FloorToInt((Vector3.Max(Vector3.Max(a, b), Vector3.Max(c, d)) + grow) / LookupCell);
                long cells = (long)(max.x - min.x + 1) * (max.y - min.y + 1) * (max.z - min.z + 1);
                if (cells > MaxCellsPerTetrahedron)
                {
                    lookup[BigCell].Add(t);
                    continue;
                }
                for (int x = min.x; x <= max.x; x++)
                    for (int y = min.y; y <= max.y; y++)
                        for (int z = min.z; z <= max.z; z++)
                        {
                            var key = new Vector3Int(x, y, z);
                            if (!lookup.TryGetValue(key, out var list))
                                lookup[key] = list = new List<int>();
                            list.Add(t);
                        }
            }
            return lookup;
        }

        // A line through the barrier that goes on through the object's own geometry (own): only another wall stops it, however
        // close to the object's own surface. With no geometry of its own the pass's one filter; with some, the barrier less the
        // object's sources as a managed filter built once per object.
        internal static bool RayPastOwn(ProbeGeometryIndex geometry, Vector3 from, Vector3 direction, float distance, ProbeSourceFilter barrier,
            HashSet<int> own, out ProbeSurfaceHit hit)
        {
            Func<int, bool> others = null;
            return RayPastOwn(geometry, from, direction, distance, barrier, own, ref others, out hit);
        }

        // others: the filter of the object's lines, built by its first line and kept by the caller for the rest (Place.ownRays).
        internal static bool RayPastOwn(ProbeGeometryIndex geometry, Vector3 from, Vector3 direction, float distance, ProbeSourceFilter barrier,
            HashSet<int> own, ref Func<int, bool> others, out ProbeSurfaceHit hit)
        {
            if (own == null || own.Count == 0)
                return geometry.Ray(from, direction, distance, out hit, barrier);
            others ??= barrier == null ? source => !own.Contains(source) : source => !own.Contains(source) && barrier.Accepts(source);
            return geometry.Ray(from, direction, distance, out hit, others);
        }

        // Whether p stands in the sphere through a tetrahedron's corners (a little over it: a probe on the sphere may or
        // may not change the tetrahedron, so it counts as in).
        internal static bool InCircumsphere(Vector3[] t, Vector3 p) => Sphere(t).Holds(new[] { p });

        private readonly struct CircumSphere
        {
            private readonly Vector3 _center;
            private readonly float _r2;
            private readonly bool _degenerate;

            public CircumSphere(Vector3 center, float r2, bool degenerate)
            {
                _center = center;
                _r2 = r2;
                _degenerate = degenerate;
            }

            public bool Holds(Vector3[] points)
            {
                if (_degenerate)
                    return true;
                foreach (var p in points)
                    if ((p - _center).sqrMagnitude <= _r2 * (1f + 1e-3f) + 1e-4f)
                        return true;
                return false;
            }
        }

        private static CircumSphere Sphere(Vector3[] t)
        {
            Vector3 a = t[1] - t[0], b = t[2] - t[0], c = t[3] - t[0];
            float det = 2f * Vector3.Dot(a, Vector3.Cross(b, c));
            if (Mathf.Abs(det) < 1e-9f)
                return new CircumSphere(Vector3.zero, 0f, true);
            var center = (a.sqrMagnitude * Vector3.Cross(b, c) + b.sqrMagnitude * Vector3.Cross(c, a) + c.sqrMagnitude * Vector3.Cross(a, b)) / det;
            return new CircumSphere(t[0] + center, center.sqrMagnitude, false);
        }

        private static void ResetMeasurement(Place place)
        {
            place.inside = false;
            place.score = float.PositiveInfinity;
            place.leakCorner = -1;
            place.sunError = place.skyError = place.leak = place.sunBlend = 0f;
            place.leakHit = place.leakFace = Vector3.zero;
            place.leakSlab = false;
            Array.Clear(place.corners, 0, place.corners.Length);
        }

        private void MeasurePlace(Place place, int[] indices, Vector3[] positions, Dictionary<Vector3Int, List<int>> lookup,
            bool reuse = false, Vector3[] corners = null)
        {
            lookup.TryGetValue(Vector3Int.FloorToInt(place.position / LookupCell), out var list);
            corners ??= new Vector3[4];
            if (FindTetrahedron(place.position, list, indices, positions, corners, out var weights)
                || FindTetrahedron(place.position, lookup[BigCell], indices, positions, corners, out weights))
            {
                if (reuse && place.inside && SameCorners(place.corners, corners))
                    return;
                ResetMeasurement(place);
                MeasureTetrahedron(place, corners, weights);
                return;
            }
            ResetMeasurement(place);
        }

        private static bool FindTetrahedron(Vector3 point, List<int> tetrahedra, int[] indices, Vector3[] positions,
            Vector3[] corners, out Vector4 weights)
        {
            weights = default;
            if (tetrahedra == null)
                return false;
            foreach (int t in tetrahedra)
            {
                for (int k = 0; k < 4; k++)
                    corners[k] = positions[indices[t + k]];
                if (ProbeLayout.Barycentric(corners, point, out weights))
                    return true;
            }
            return false;
        }

        private static bool SameCorners(Vector3[] before, Vector3[] after) =>
            before[0].Equals(after[0]) && before[1].Equals(after[1]) && before[2].Equals(after[2]) && before[3].Equals(after[3]);

        private void MeasureTetrahedron(Place place, Vector3[] corners, Vector4 weights)
        {
            place.inside = true;
            float sun = 0f, sky = 0f, leak = 0f, heaviest = 0f;
            for (int k = 0; k < 4; k++)
            {
                var light = Light(corners[k]);
                sun += weights[k] * light.sun;
                sky += weights[k] * light.sky;
                var direction = corners[k] - place.position;
                if (direction.sqrMagnitude <= 1e-6f || _geometry == null || place.roomLightOnly && !_roomLight.Contains(corners[k])
                    || !Wall(place, corners[k], out var hit))
                    continue;
                leak += weights[k];
                if (weights[k] <= heaviest)
                    continue;
                heaviest = weights[k];
                place.leakCorner = k;
                place.leakHit = hit.point;
                place.leakFace = FaceToward(hit, direction, out place.leakSlab);
            }
            // The sun: how far the blend is outside what the body's points see.
            place.sunError = Mathf.Max(0f, Mathf.Max(place.sunLow - sun, sun - place.sunHigh));
            place.sunBlend = sun;
            Array.Copy(corners, place.corners, 4);
            place.skyError = Mathf.Abs(sky - place.sky);
            place.leak = leak;
            place.score = place.leakOnly ? leak / _settings.LeakTolerance
                : Mathf.Max(place.sunError / _settings.SunTolerance, place.skyError / _settings.SkyTolerance, leak / _settings.LeakTolerance);
        }

        // The face towards the place: the hit's normal turned to it, flat. A face mostly up or down is a slab (a floor, a
        // ceiling): no side to stand off it in plan, the support goes under or over it (Support).
        private static Vector3 FaceToward(ProbeSurfaceHit hit, Vector3 direction, out bool slab)
        {
            var toward = Vector3.Dot(hit.normal, direction) < 0f ? hit.normal : -hit.normal;
            slab = Mathf.Abs(toward.y) > SlabFace;
            var face = new Vector3(toward.x, 0f, toward.z);
            var back = -new Vector3(direction.x, 0f, direction.z);
            if (!slab && face.sqrMagnitude > 1e-6f)
                return face.normalized;
            return back.sqrMagnitude > 1e-6f ? back.normalized : Vector3.zero;
        }

        // The first separating surface between a place and a probe. An object's own surfaces are passed through: its point is
        // inside it, and every line to a probe leaves through them (a car's glass, a crate's lid, a pane's own faces).
        private bool Wall(Place place, Vector3 probe, out ProbeSurfaceHit hit)
        {
            place.walls ??= new Dictionary<Vector3, (bool wall, ProbeSurfaceHit hit)>(ExactVector3Comparer.Instance);
            if (place.walls.TryGetValue(probe, out var known))
            {
                hit = known.hit;
                return known.wall;
            }
            bool wall = ProbeQuality.Wall(_geometry, place.leakOnly ? _roomBarrier : _barrier, place.position, probe, place.own, out hit);
            place.walls.Add(probe, (wall, hit));
            WallRays++;
            return wall;
        }

        // Lines from a place to a probe actually cast (Wall): a line met again is not.
        internal long WallRays { get; private set; }

        // The whole choice: rounds of pairs added at the worst places, then the probes no place needs taken out, then the
        // duplicates. candidates: the start (accepted ones are probes), probes added and removed in it. Steps named for progress.
        // Where a probe may not stand: Unity's own check of a point (the run gives ProbeRun.ColliderTest, Physics.CheckSphere of
        // 5 cm on the default raycast layers, triggers as the project has them). Null: nothing is checked.
        public Func<Vector3, bool> Solid;

        // Where a probe may not stand, every probe of the open space alike (the start, the rounds, the supports, the merge):
        // touching a collider (Solid), or inside a closed body of the seen geometry, where most rays from the point end on the
        // back of surfaces (ProbeCandidateGenerator.InsideSolid, as a room's probes are held to). A concave MeshCollider (a
        // truck's) is a surface to the physics queries, so a point deep inside one touches nothing; its model is closed.
        internal bool Occupied(Vector3 point) => (Solid != null && Solid(point))
            || (_geometry != null && ProbeCandidateGenerator.InsideSolid(_geometry, point, Quaternion.identity));
        // Of the last run: probes moved out of a collider, and those with no free place near that were taken out.
        public int Cleared { get; private set; }
        public int ClearedOut { get; private set; }

        // The rounds (the start out of the colliders before them), the passes across the sun's shadow, then every probe out of
        // the colliders (Solid) and the set measured once more when one moved; last, close probes merged (MergeDistance).
        public IEnumerable<string> Run(List<ProbeCandidate> candidates)
        {
            Cleared = ClearedOut = KeptOverBudget = ForcedTrims = 0;
            foreach (string step in Rounds(candidates))
                yield return step;
            foreach (string step in SunGaps(candidates))
                yield return step;
            int beforeClear = Cleared + ClearedOut;
            foreach (string step in Clear(candidates))
                yield return step;
            if (Cleared + ClearedOut > beforeClear || SunGapsAdded > 0)
                foreach (string step in MeasureSteps(Positions(candidates), FinalCheckStage, Curve.Add))
                    yield return step;
            // Last, when every probe is placed (the passes across the sun's shadow too): probes that ended up close become one.
            Merged = 0;
            if (_settings.MergeDistance > 0f)
            {
                foreach (string step in Merge(candidates))
                    yield return step;
                if (Merged > 0)
                    foreach (string step in MeasureSteps(Positions(candidates), FinalCheckStage, Curve.Add))
                        yield return step;
            }
            // The ground's supports last: what the rounds, the passes across the sun's shadow and the merge left taking light
            // through a wall or a slab.
            int supportsBefore = Positions(candidates).Count;
            foreach (string step in GroundSupports(candidates))
                yield return step;
            // The supports out of the colliders too (Solid: a trigger or a collider with no mesh the geometry holds), and the
            // set measured again when one moved.
            if (Positions(candidates).Count > supportsBefore)
            {
                int beforeSupportsClear = Cleared + ClearedOut;
                foreach (string step in Clear(candidates))
                    yield return step;
                if (Cleared + ClearedOut > beforeSupportsClear)
                    foreach (string step in MeasureSteps(Positions(candidates), FinalCheckStage, Curve.Add))
                        yield return step;
            }
            // Last, the whole set: supports in the rooms against light through their walls.
            foreach (string step in Compose(candidates))
                yield return step;
            // Trim stops over the budget only where the probes left are pinned.
            if (_settings.MaxProbes > 0)
                KeptOverBudget = Math.Max(0, Positions(candidates).Count - _settings.MaxProbes);
        }

        internal const string SunGapStage = "probes across the sun's shadow";
        internal const string SunGapPrefix = "Across the sun's shadow: ";
        // The most metres from a gap's middle down to the ground the player reaches: a player's height and a little.
        private const float SunGapReach = 2.6f;
        // Of the last run: probes added across the sun's shadow (SunGapRounds).
        public int SunGapsAdded { get; private set; }
        // A crossing this close to a probe put at the edge of the sun's shadow (ProbeShadowEdges) is that probe's: the edge has
        // its probes on both sides there, and a pair more only stands beside them. Twice the edge probes' step off the edge.
        internal const float SunGapByAnEdgeProbe = 1.5f;
        // Of the last run: crossings left to the probes at the shadow's edge.
        public int SunGapsLeftToTheEdge { get; private set; }

        // SunGapRounds passes: the probes and the rooms' tetrahedralized, each probe's sun (the error's own rays) as its probe
        // occlusion, the gaps of ProbeBakedPrediction across the sun's shadow over the ground the player reaches, and a pair at
        // each, SunGapSide either way along the edge from where the sun changes on it (halved to the edge's length); a pair
        // point in a model, by a probe, in an Exclude box or in a collider is left out. None with a budget or no sun.
        internal IEnumerable<string> SunGaps(List<ProbeCandidate> candidates)
        {
            SunGapsAdded = SunGapsTakenBack = SunGapsLeftToTheEdge = 0;
            if (!_sun || _surface == null || _geometry == null || _tetrahedralize == null || _settings.SunGapRounds <= 0 || _settings.MaxProbes > 0)
                yield break;
            // The rooms' points measured with the set as it stands: a pair that makes one that passed fail is taken back.
            bool guarded = RoomGuards.Any();
            if (guarded)
                foreach (string step in MeasureSteps(Positions(candidates), SunGapStage, _ => { }))
                    yield return step;
            var lit = new SphericalHarmonicsL2();
            for (int channel = 0; channel < 3; channel++)
                lit[channel, 0] = 1f;
            for (int round = 0; round < _settings.SunGapRounds; round++)
            {
                yield return SunGapStage;
                _cancel.ThrowIfCancellationRequested();
                var positions = Positions(candidates).Concat(_rooms).Distinct().ToArray();
                var occlusion = positions.Select(probe => new Vector4(Light(probe).sun, 1f, 1f, 1f)).ToArray();
                // These samples are our own sun rays, so channel 0 has a known source without baked-light metadata.
                var measurement = ProbeBakedPrediction.Measure(positions, Enumerable.Repeat(lit, positions.Length).ToArray(), occlusion, null, _tetrahedralize,
                    sunOcclusionChannel: 0);
                ProbeBakedPrediction.Judge(measurement, null);
                var gaps = ProbeBakedPrediction.Gaps(measurement, _settings.SunGapLength, (from, to) =>
                    {
                        var direction = to - from;
                        return _geometry.Ray(from, direction.normalized, direction.magnitude, out _, _barrier);
                    }, reached: Reached).Where(gap => gap.sun).ToList();
                yield return SunGapStage;
                var existing = new SpatialSet(positions, _settings.DuplicateDistance, _cancel);
                var atTheEdge = new SpatialSet(candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && AtShadowEdge(new[] { candidate }))
                    .Select(candidate => candidate.position), SunGapByAnEdgeProbe, _cancel);
                int added = 0;
                var passed = guarded ? RoomGuards.Where(check => !check.Fails).ToList() : null;
                var fresh = new List<ProbeCandidate>();
                var partner = new Dictionary<ProbeCandidate, ProbeCandidate>();
                foreach (var gap in gaps)
                {
                    var a = positions[gap.from];
                    var b = positions[gap.to];
                    var along = (b - a).normalized * Mathf.Min(_settings.SunGapSide, gap.length * .25f);
                    var crossing = Crossing(a, b);
                    // A pair by a crossing within SunGapSpacing of one before it (this pass or an earlier one) repeats it.
                    if (NearKept(_gapCrossings, crossing, _settings.SunGapSpacing))
                        continue;
                    Keep(_gapCrossings, crossing, _settings.SunGapSpacing);
                    // Kept as a crossing all the same: a later pass counts it no second time.
                    if (atTheEdge.Near(crossing))
                    {
                        SunGapsLeftToTheEdge++;
                        continue;
                    }
                    ProbeCandidate first = null;
                    foreach (var point in new[] { crossing - along, crossing + along })
                    {
                        if (existing.Near(point) || _surface.InExcluded(point) || !_geometry.IsFree(point, _settings.MinClearance) || Occupied(point))
                            continue;
                        existing.Add(point);
                        var probe = new ProbeCandidate
                        {
                            position = point, found = point, purpose = ProbeCandidatePurpose.OutdoorLow, status = ProbeCandidateStatus.Accepted,
                            reason = SunGapPrefix + $"an edge of {gap.length:0.0} m between probes in the sun and in the shadow smeared it",
                        };
                        candidates.Add(probe);
                        fresh.Add(probe);
                        if (first != null)
                        {
                            partner[first] = probe;
                            partner[probe] = first;
                        }
                        first = probe;
                        added++;
                    }
                }
                if (guarded && added > 0)
                {
                    int taken = 0;
                    foreach (string step in GuardRooms(candidates, fresh, partner, passed, SunGapStage, n => taken = n))
                        yield return step;
                    SunGapsTakenBack += taken;
                    added -= taken;
                }
                SunGapsAdded += added;
                if (added == 0)
                    yield break;
            }
        }

        // Whether a point is over the ground the player reaches: an open place of its column at most SunGapReach under it.
        private bool Reached(Vector3 point)
        {
            int span = _surface.SpanAt(point, SunGapReach);
            return span >= 0 && ProbeOutdoorSurface.Open(_surface.Spans[span]) && _surface.Spans[span].floor <= point.y + .05f;
        }

        // Where the sun changes along a segment whose ends it sets apart: halved ten times, to a thousandth of its length.
        private Vector3 Crossing(Vector3 a, Vector3 b)
        {
            bool litA = Sun(a) >= .5f;
            float low = 0f, high = 1f;
            for (int step = 0; step < 10; step++)
            {
                float middle = (low + high) * .5f;
                if (Sun(Vector3.Lerp(a, b, middle)) >= .5f == litA)
                    low = middle;
                else
                    high = middle;
            }
            return Vector3.Lerp(a, b, (low + high) * .5f);
        }

        // A tenth of a metre at a time to half a metre, then a quarter to 2 m: a probe of the level's shell in a wall
        // round the map goes as far as it takes, the hull's edge is not opened.
        internal const int ClearBatchSize = 64;
        internal const string ClearStage = "clearing probes from colliders";
        private static readonly float[] ClearDistances = { .1f, .2f, .3f, .4f, .5f, .75f, 1f, 1.25f, 1.5f, 1.75f, 2f };
        // A probe of the level's shell only bounds the hull: it may go as far as a wall round the map is thick.
        private static readonly float[] ShellClearDistances = { .1f, .2f, .3f, .4f, .5f, .75f, 1f, 1.5f, 2f, 3f, 4f, 6f, 8f };

        // Keep the physics queries on the editor thread. Count both the scan and every attempted destination,
        // including cheap rejections, so one deeply embedded probe cannot monopolize an editor update.
        internal IEnumerable<string> Clear(List<ProbeCandidate> candidates)
        {
            if (Solid == null && _geometry == null)
                yield break;
            yield return ClearStage;
            _cancel.ThrowIfCancellationRequested();
            int work = 0;
            var stuck = new List<ProbeCandidate>();
            var free = new List<Vector3>();
            foreach (var candidate in candidates)
            {
                if (++work == ClearBatchSize)
                {
                    work = 0;
                    yield return ClearStage;
                    _cancel.ThrowIfCancellationRequested();
                }
                if (candidate.status != ProbeCandidateStatus.Accepted)
                    continue;
                if (Occupied(candidate.position))
                    stuck.Add(candidate);
                else
                    free.Add(candidate.position);
            }
            if (stuck.Count == 0)
                yield break;

            var others = new SpatialSet(free.Concat(_rooms), _settings.DuplicateDistance, _cancel);
            var changes = new List<(ProbeCandidate probe, Vector3? to, float reach)>(stuck.Count);
            foreach (var probe in stuck)
            {
                bool shell = IsEnvelope(probe);
                var distances = shell ? ShellClearDistances : ClearDistances;
                Vector3? destination = null;
                foreach (var at in RelocationPoints(probe.position, distances, shell))
                {
                    if (++work == ClearBatchSize)
                    {
                        work = 0;
                        yield return ClearStage;
                        _cancel.ThrowIfCancellationRequested();
                    }
                    if ((_surface != null && _surface.InExcluded(at)) || others.Near(at)
                        || (_geometry != null && !_geometry.IsFree(at, _settings.MinClearance)) || Occupied(at))
                        continue;
                    destination = at;
                    others.Add(at);
                    break;
                }
                changes.Add((probe, destination, distances[distances.Length - 1]));
            }

            // Reserve destinations during the search, but publish this pass only after it finishes.
            _cancel.ThrowIfCancellationRequested();
            foreach (var (probe, to, reach) in changes)
            {
                if (to.HasValue)
                {
                    probe.reason += $"; moved {Vector3.Distance(probe.position, to.Value):0.0} m out of a collider";
                    probe.position = to.Value;
                    Cleared++;
                }
                else
                {
                    ProbeCandidateGenerator.Reject(probe, "In a collider with no free place within " + reach.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " m");
                    ClearedOut++;
                }
            }
        }

        private IEnumerable<Vector3> RelocationPoints(Vector3 from, float[] distances, bool shell)
        {
            var directions = ClearDirections;
            if (shell)
            {
                var outwards = from - (_surface.Region.min + _surface.Region.max) * .5f;
                outwards.y = 0f;
                outwards.Normalize();
                directions = ClearDirections.OrderByDescending(direction => Vector3.Dot(direction, outwards) + (direction.y > 0f ? .5f : 0f)).ToArray();
            }
            foreach (float distance in distances)
                foreach (var direction in directions)
                    yield return from + direction * distance;
        }

        private static readonly Vector3[] ClearDirections =
        {
            Vector3.up, Vector3.down, Vector3.forward, Vector3.back, Vector3.left, Vector3.right,
            new Vector3(1f, 0f, 1f).normalized, new Vector3(-1f, 0f, 1f).normalized, new Vector3(1f, 0f, -1f).normalized, new Vector3(-1f, 0f, -1f).normalized,
        };

        // ReadPlaces on a worker while the editor runs on: the steps a run yields until the places are read.
        // Told of each worker the optimizer starts, so its owner sees it until it has ended (ProbeRun's Waiting and Leave).
        public Action<Task> Started { get; set; }

        public IEnumerable<string> ReadPlacesSteps()
        {
            const string reading = "measuring the light at the player's places";
            yield return reading;
            var read = Task.Run(ReadPlaces, _cancel);
            Started?.Invoke(read);
            while (!read.IsCompleted)
                yield return reading;
            read.GetAwaiter().GetResult();
        }

        private IEnumerable<string> Rounds(List<ProbeCandidate> candidates)
        {
            foreach (string step in ReadPlacesSteps())
                yield return step;
            if (!_settings.Optimize || Places.Count == 0)
            {
                foreach (string step in MeasureSteps(Positions(candidates), "checking where the player stands", Curve.Add))
                    yield return step;
                yield break;
            }
            Duplicates += RemoveDuplicates(candidates);
            // The shell on the worker too (the editor stays alive, the run can be cancelled); the main thread waits.
            if (_settings.Envelope)
            {
                var shell = Task.Run(() => BuildEnvelope(candidates), _cancel);
                Started?.Invoke(shell);
                do
                {
                    yield return EnvelopeStage;
                } while (!shell.IsCompleted);
                var envelope = shell.GetAwaiter().GetResult();
                _cancel.ThrowIfCancellationRequested();
                candidates.AddRange(envelope);
                EnvelopeProbes += envelope.Count;
            }
            // The start and the shell out of the colliders before the rounds: a shell probe taken out leaves places outside the
            // probes the rounds then cover.
            foreach (string step in Clear(candidates))
                yield return step;
            OverBudget += EnforceBudget(candidates);
            // With a budget the rounds may add BudgetHeadroom over it; the probes no place needs are taken out, then the ones
            // the places lean on least until the budget holds (Trim). Then again from there, BudgetCycles times, while a
            // cycle ends with fewer places failing; a cycle that does not is undone.
            bool budget = _settings.MaxProbes > 0;
            int cycles = budget ? Math.Max(1, _settings.BudgetCycles) : 1;
            Dictionary<ProbeCandidate, (ProbeCandidateStatus status, string reason)> best = null;
            int bestBad = int.MaxValue, bestRemoved = Removed, bestForced = ForcedTrims;
            for (int cycle = 0; cycle < cycles; cycle++)
            {
                bool unmeasured = false;
                for (int round = 0; round < Math.Max(1, _settings.MaxRounds); round++)
                {
                    // A later cycle starts from the measure that ended the one before; an addition is measured as it is made.
                    if (cycle == 0 && round == 0)
                        foreach (string step in MeasureSteps(Positions(candidates), "checking where the player stands", Curve.Add))
                            yield return step;
                    if (!Worth(round))
                        break;
                    int added = 0;
                    foreach (string step in AddChecked(candidates, $"adding probes where the error is worst, round {round + 1}", n => added = n))
                        yield return step;
                    if (added == 0)
                        break;
                }
                if (_settings.Prune)
                {
                    foreach (string step in Prune(candidates))
                        yield return step;
                    unmeasured = true;
                }
                // The rounds ran out right after an addition, or probes were taken out: the set as it is now is measured.
                if (unmeasured)
                    foreach (string step in MeasureSteps(Positions(candidates), FinalCheckStage, Curve.Add))
                        yield return step;
                foreach (string step in Trim(candidates))
                    yield return step;
                if (!budget)
                    break;
                var now = Curve[Curve.Count - 1];
                if (now.Bad >= bestBad)
                {
                    foreach (var candidate in candidates)
                    {
                        if (best.TryGetValue(candidate, out var was))
                            (candidate.status, candidate.reason) = was;
                        else if (candidate.status == ProbeCandidateStatus.Accepted)
                            ProbeCandidateGenerator.Reject(candidate, "Added by a later cycle that did not fail fewer places");
                    }
                    // The cycle's pruning and trimming are undone with it.
                    Removed = bestRemoved;
                    ForcedTrims = bestForced;
                    foreach (string step in MeasureSteps(Positions(candidates), FinalCheckStage, Curve.Add))
                        yield return step;
                    break;
                }
                bestBad = now.Bad;
                best = candidates.ToDictionary(candidate => candidate, candidate => (candidate.status, candidate.reason));
                bestRemoved = Removed;
                bestForced = ForcedTrims;
                if (now.Bad == 0)
                    break;
            }
            if (!budget)
                yield break;
            // What the last pruning left under the budget goes to the places still failing, with no headroom, while a round
            // fails fewer places; a round that does not is taken back.
            _filling = true;
            for (int round = 1; round <= Math.Max(1, _settings.MaxRounds); round++)
            {
                var before = Curve[Curve.Count - 1];
                if (before.Bad == 0 || Positions(candidates).Count >= _settings.MaxProbes)
                    break;
                var had = new HashSet<ProbeCandidate>(candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted));
                int added = 0;
                foreach (string step in AddChecked(candidates, $"spending the rest of the budget, round {round}", n => added = n))
                    yield return step;
                if (added == 0)
                    break;
                if (Curve[Curve.Count - 1].Bad < before.Bad)
                    continue;
                foreach (var candidate in candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && !had.Contains(candidate)).ToList())
                    ProbeCandidateGenerator.Reject(candidate, "Added to spend the budget, failed no fewer places");
                foreach (string step in MeasureSteps(Positions(candidates), FinalCheckStage, Curve.Add))
                    yield return step;
                break;
            }
            _filling = false;
        }

        private bool _filling;

        // The share of failing places the rounds stop at: with a budget none, the budget is spent (the rounds still stop on
        // MinGainPerProbe); without one TargetBadShare.
        private float Target => _settings.MaxProbes > 0 ? 0f : _settings.TargetBadShare;

        // The most probes the rounds may stand at: the budget and its headroom (0: no budget).
        private int Cap => _settings.MaxProbes > 0 ? _settings.MaxProbes + (_filling ? 0 : Mathf.FloorToInt(_settings.MaxProbes * Mathf.Max(0f, _settings.BudgetHeadroom))) : 0;

        private const string FinalCheckStage = "checking the final set";
        private const string TrimmedOut = "; taken out to keep to the budget: the places leant on it least";
        internal const string TrimmedOutForced = "; taken out to keep to the budget whatever it harmed: the places leant on it least";

        // Of the last run: by how many probes the set stays over the budget, the pinned ones (ProbeOutdoorPlacement.Pinned:
        // corners, ways into the rooms, supports of a repair) kept rather than taken out unchecked; and how many times the
        // budget took probes out whatever they harmed.
        public int KeptOverBudget { get; private set; }
        public int ForcedTrims { get; private set; }

        // Probes over the budget taken out a few at a time, those the places lean on least first and of those the lowest
        // priority (units PruneSpacing apart),
        // each time measured again. As in Prune, a unit goes back when a place that leant on it fails now and passed, or fails
        // worse, and is not tried again; when every unit has been tried, the least leant on go whatever they harm, but never
        // a pinned one: with only those left the set stays over the budget (KeptOverBudget).
        private IEnumerable<string> Trim(List<ProbeCandidate> candidates)
        {
            var tried = new HashSet<ProbeCandidate>();
            while (_settings.MaxProbes > 0)
            {
                int over = Positions(candidates).Count - _settings.MaxProbes;
                if (over <= 0)
                    yield break;
                var lean = Leans();
                var before = Checked.ToDictionary(place => place, place => (score: place.score, corners: (Vector3[])place.corners.Clone()));
                var picked = new List<List<ProbeCandidate>>();
                var spaced = new SpatialSet(Enumerable.Empty<Vector3>(), _settings.PruneSpacing);
                int taken = 0;
                var units = Units(candidates).OrderBy(unit => Lean(lean, unit)).ThenBy(unit => unit.Max(ProbeOutdoorPlacement.Priority)).ThenBy(unit => Hash(unit[0].position)).ToList();
                foreach (var unit in units)
                {
                    if (taken >= over)
                        break;
                    if (tried.Contains(unit[0]) || spaced.Near(unit[0].position))
                        continue;
                    spaced.Add(unit[0].position);
                    picked.Add(unit);
                    taken += unit.Count;
                }
                bool force = picked.Count == 0;
                if (force)
                    foreach (var unit in units)
                    {
                        if (taken >= over)
                            break;
                        if (unit.Any(ProbeOutdoorPlacement.Pinned))
                            continue;
                        picked.Add(unit);
                        taken += unit.Count;
                    }
                if (picked.Count == 0)
                    yield break;
                if (force)
                    ForcedTrims++;
                var unitOf = new Dictionary<Vector3, List<ProbeCandidate>>(ExactVector3Comparer.Instance);
                foreach (var unit in picked)
                    foreach (var probe in unit)
                    {
                        unitOf[probe.position] = unit;
                        probe.status = ProbeCandidateStatus.Rejected;
                    }
                foreach (string step in MeasureSteps(Positions(candidates), "keeping to the budget", Curve.Add))
                    yield return step;
                var removed = new HashSet<List<ProbeCandidate>>(picked);
                if (!force)
                {
                    var back = new HashSet<List<ProbeCandidate>>();
                    foreach (var place in Checked.Where(place => place.Fails && (before[place].score <= 1f + 1e-3f || place.score > before[place].score + _settings.PruneWorsen)))
                        foreach (var corner in before[place].corners)
                            if (unitOf.TryGetValue(corner, out var unit) && removed.Contains(unit))
                                back.Add(unit);
                    foreach (var unit in back)
                    {
                        removed.Remove(unit);
                        foreach (var probe in unit)
                            probe.status = ProbeCandidateStatus.Accepted;
                    }
                    foreach (var unit in picked)
                        tried.Add(unit[0]);
                    if (back.Count > 0)
                        foreach (string step in MeasureSteps(Positions(candidates), "keeping to the budget", Curve.Add))
                            yield return step;
                }
                foreach (var unit in removed)
                {
                    foreach (var probe in unit)
                        probe.reason += force ? TrimmedOutForced : TrimmedOut;
                    Removed += unit.Count;
                }
            }
        }

        // How much the places lean on each probe: the worst score of those with it among their corners.
        private Dictionary<Vector3, float> Leans()
        {
            var lean = new Dictionary<Vector3, float>(ExactVector3Comparer.Instance);
            foreach (var place in Places)
            {
                if (!place.inside)
                    continue;
                foreach (var corner in place.corners)
                    lean[corner] = Mathf.Max(lean.TryGetValue(corner, out float worst) ? worst : 0f, Mathf.Min(place.score, 10f));
            }
            return lean;
        }

        private static float Lean(Dictionary<Vector3, float> lean, List<ProbeCandidate> unit) =>
            unit.Max(probe => lean.TryGetValue(probe.position, out float worst) ? worst : 0f);

        // Probes the start has over MaxProbes: the open ground's first, then the rim's, in an order fixed by where they stand.
        // No priority here: the cut leaves Trim, which measures, probes of every kind to choose among; taking every probe that
        // is no corner first left it only corners to take.
        // The number taken out.
        private int EnforceBudget(List<ProbeCandidate> candidates)
        {
            if (_settings.MaxProbes <= 0)
                return 0;
            int over = Positions(candidates).Count - _settings.MaxProbes, removed = 0;
            if (over <= 0)
                return 0;
            foreach (var unit in Units(candidates).OrderBy(unit => ProbeRoles.Outdoor(unit[0]) == ProbeRole.Fill ? 0 : 1)
                .ThenBy(unit => Hash(unit[0].position)))
            {
                if (removed >= over)
                    break;
                foreach (var probe in unit)
                    ProbeCandidateGenerator.Reject(probe, $"Over the budget of {_settings.MaxProbes} probes");
                removed += unit.Count;
            }
            return removed;
        }

        public int OverBudget { get; private set; }
        public int EnvelopeProbes { get; private set; }

        internal const string EnvelopeStage = "laying the shell over the level";
        internal const string EnvelopeReason = "Envelope of the level's volume";

        private static bool IsEnvelope(ProbeCandidate probe) => probe.reason != null && probe.reason.StartsWith(EnvelopeReason, StringComparison.Ordinal);

        // The shell (Envelope): points on the region's sides at the lowest ground and over the highest place, and on its top.
        // Laid on a grid of EnvelopeSpacing and thinned by distance from the player's places: a point is left out when another
        // of its layer stands within its spacing, which grows away from them (the corners first, then the nearest to the
        // places). One inside a model or on a probe already there is left out. Only the finished shell is published by Run.
        private List<ProbeCandidate> BuildEnvelope(List<ProbeCandidate> candidates)
        {
            // Only ground places set the height. A sign high on a pole does not lift the whole shell.
            var ground = new List<Vector3>();
            float highest = float.NegativeInfinity;
            foreach (var place in Places)
            {
                _cancel.ThrowIfCancellationRequested();
                if (place.user != null)
                    continue;
                ground.Add(place.position);
                highest = Mathf.Max(highest, place.position.y);
            }
            if (ground.Count == 0)
                return new List<ProbeCandidate>();
            float top = highest - _settings.MeasureHeight + _settings.HighHeight + _settings.EnvelopeMargin;
            var grid = EnvelopeGrid(ground, top);
            return SelectEnvelope(grid, candidates, top);
        }

        // The bottom of the shell at a point of its rim: LowHeight over the lowest ground near that side (the places within the
        // nearest one's distance and a spacing more), not over the level's lowest place. A basement or an underpass on one side
        // of the level put the whole rim as deep under the street on every other side, where nothing over it lifted it out.
        internal float EnvelopeBottom(PlanIndex ground, Vector2 at, float nearest, float spacing)
        {
            float lowest = ground.LowestWithin(at, nearest + spacing, _cancel);
            return lowest - _settings.MeasureHeight + _settings.LowHeight;
        }

        // A point of the shell's bottom that stands in the ground (the level's lowest place is lower than the ground at this
        // side) rises to the first free height, in steps of EnvelopeLiftStep up to the top: left out, it left the places at
        // that side outside the probes.
        internal const float EnvelopeLiftStep = .5f;

        // A grid whose bottom is one height for the whole rim: a point at most a metre over it is low.
        internal List<ProbeCandidate> SelectEnvelope(IEnumerable<(Vector3 point, bool corner, float distance)> grid,
            float bottom, List<ProbeCandidate> candidates, float top = float.NaN) =>
            SelectEnvelope(grid.Select(entry => (entry.point, entry.corner, entry.distance, low: entry.point.y <= bottom + 1f)), candidates, top);

        internal List<ProbeCandidate> SelectEnvelope(IEnumerable<(Vector3 point, bool corner, float distance, bool low)> grid,
            List<ProbeCandidate> candidates, float top = float.NaN)
        {
            var existing = new SpatialSet(_rooms, _settings.DuplicateDistance, _cancel);
            foreach (var candidate in candidates)
            {
                _cancel.ThrowIfCancellationRequested();
                if (candidate.status == ProbeCandidateStatus.Accepted)
                    existing.Add(candidate.position);
            }
            var kept = new Dictionary<Vector3Int, List<Vector3>>(GridKeyComparer.Cell3);
            float far = Mathf.Max(_settings.EnvelopeFarSpacing, _settings.EnvelopeSpacing);
            // The bottom and the top are two layers: the bottom follows the ground at each side, so its points differ in height
            // and must still crowd each other; a lifted point stays in the bottom's layer.
            Vector3Int Cell(Vector3 point, bool low) => new Vector3Int(Mathf.FloorToInt(point.x / far), low ? 0 : 1, Mathf.FloorToInt(point.z / far));
            bool Crowded(Vector3 point, bool low, float spacing)
            {
                var cell = Cell(point, low);
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                        if (kept.TryGetValue(cell + new Vector3Int(dx, 0, dz), out var list) && AnyNear(list, point, spacing * spacing * .99f, _cancel))
                            return true;
                return false;
            }
            var envelope = new List<ProbeCandidate>();
            foreach (var (point, corner, distance, low) in grid)
            {
                _cancel.ThrowIfCancellationRequested();
                float spacing = Mathf.Min(_settings.EnvelopeFarSpacing, _settings.EnvelopeSpacing + _settings.EnvelopeGrowth * distance);
                if (!corner && Crowded(point, low, spacing))
                    continue;
                var at = point;
                if (_geometry != null && !_geometry.IsFree(at, _settings.MinClearance) && !(low && Lift(ref at, top)))
                    continue;
                if (existing.Near(at) || _surface != null && _surface.InExcluded(at))
                    continue;
                envelope.Add(new ProbeCandidate
                {
                    position = at, found = point, purpose = ProbeCandidatePurpose.OutdoorHigh, status = ProbeCandidateStatus.Accepted,
                    reason = low ? EnvelopeReason + ", low at its side" : EnvelopeReason + ", over the highest place",
                });
                existing.Add(at);
                if (!kept.TryGetValue(Cell(at, low), out var cellPoints))
                    kept[Cell(at, low)] = cellPoints = new List<Vector3>();
                cellPoints.Add(at);
            }
            _cancel.ThrowIfCancellationRequested();
            return envelope;
        }

        private bool Lift(ref Vector3 point, float top)
        {
            for (float y = point.y + EnvelopeLiftStep; y <= top; y += EnvelopeLiftStep)
            {
                _cancel.ThrowIfCancellationRequested();
                var lifted = new Vector3(point.x, y, point.z);
                if (_geometry.IsFree(lifted, _settings.MinClearance))
                {
                    point = lifted;
                    return true;
                }
            }
            return false;
        }

        // The shell's grid: the top at every node, the bottom along the rim over the ground at that side (EnvelopeBottom); each
        // with whether it is a corner of the region, its distance in plan from the nearest place of the player and whether it is
        // of the bottom.
        private IEnumerable<(Vector3 point, bool corner, float distance, bool low)> EnvelopeGrid(List<Vector3> ground, float top)
        {
            var region = _surface.Region;
            float step = Mathf.Max(2f, _settings.EnvelopeSpacing);
            int nx = Mathf.Max(1, Mathf.CeilToInt((region.max.x - region.min.x) / step)), nz = Mathf.Max(1, Mathf.CeilToInt((region.max.z - region.min.z) / step));
            // Order each node as it is generated, so cancellation never waits for a whole-grid sort.
            // The insertion index preserves grid order when corner, distance and hash all tie.
            var grid = new SortedDictionary<(bool nonCorner, float distance, uint hash, int order), (Vector3 point, bool low)>();
            void Insert(Vector3 point, bool corner, float distance, bool low) =>
                grid.Add((!corner, distance, Hash(point), grid.Count), (point, low));
            var nearest = new PlanIndex(ground, step, _cancel);
            for (int i = 0; i <= nx; i++)
            {
                _cancel.ThrowIfCancellationRequested();
                for (int j = 0; j <= nz; j++)
                {
                    float x = Mathf.Lerp(region.min.x, region.max.x, i / (float)nx), z = Mathf.Lerp(region.min.z, region.max.z, j / (float)nz);
                    bool corner = (i == 0 || i == nx) && (j == 0 || j == nz);
                    float distance = nearest.Distance(new Vector2(x, z), _cancel);
                    Insert(new Vector3(x, top, z), corner, distance, false);
                    if (i == 0 || j == 0 || i == nx || j == nz)
                        Insert(new Vector3(x, Mathf.Min(EnvelopeBottom(nearest, new Vector2(x, z), distance, step), top), z), corner, distance, true);
                }
            }
            return grid.Select(entry => (entry.Value.point, !entry.Key.nonCorner, entry.Key.distance, entry.Value.low));
        }

        // Points in plan by square cells, for the distance to the nearest: ring by ring out from the asked point's cell,
        // stopping once a ring can hold nothing nearer than what was found.
        internal sealed class PlanIndex
        {
            private readonly float _cell;
            private readonly Dictionary<Vector2Int, List<Vector2>> _cells = new Dictionary<Vector2Int, List<Vector2>>(GridKeyComparer.Cell2);
            // Each point's height, beside it in its cell (0 for points given in plan only).
            private readonly Dictionary<Vector2Int, List<float>> _heights = new Dictionary<Vector2Int, List<float>>(GridKeyComparer.Cell2);
            private Vector2Int _min = new Vector2Int(int.MaxValue, int.MaxValue), _max = new Vector2Int(int.MinValue, int.MinValue);

            public PlanIndex(IEnumerable<Vector2> points, float cell, CancellationToken cancel = default)
                : this(points.Select(point => new Vector3(point.x, 0f, point.y)), cell, cancel)
            {
            }

            // Points in the world, indexed by x and z; their heights are kept for LowestWithin.
            public PlanIndex(IEnumerable<Vector3> points, float cell, CancellationToken cancel = default)
            {
                _cell = Mathf.Max(.1f, cell);
                foreach (var world in points)
                {
                    cancel.ThrowIfCancellationRequested();
                    var point = new Vector2(world.x, world.z);
                    var key = Key(point);
                    if (!_cells.TryGetValue(key, out var list))
                    {
                        _cells[key] = list = new List<Vector2>();
                        _heights[key] = new List<float>();
                    }
                    list.Add(point);
                    _heights[key].Add(world.y);
                    _min = Vector2Int.Min(_min, key);
                    _max = Vector2Int.Max(_max, key);
                }
            }

            // The lowest height of the points within radius in plan of the point; +infinity when none is.
            public float LowestWithin(Vector2 point, float radius, CancellationToken cancel)
            {
                float lowest = float.PositiveInfinity;
                if (_cells.Count == 0 || float.IsNaN(radius) || float.IsInfinity(radius))
                    return lowest;
                var from = Key(point - Vector2.one * radius);
                var to = Key(point + Vector2.one * radius);
                from = Vector2Int.Max(from, _min);
                to = Vector2Int.Min(to, _max);
                float reach = radius * radius;
                for (int cx = from.x; cx <= to.x; cx++)
                    for (int cz = from.y; cz <= to.y; cz++)
                    {
                        cancel.ThrowIfCancellationRequested();
                        var key = new Vector2Int(cx, cz);
                        if (!_cells.TryGetValue(key, out var list))
                            continue;
                        var heights = _heights[key];
                        for (int k = 0; k < list.Count; k++)
                            if ((list[k] - point).sqrMagnitude <= reach)
                                lowest = Mathf.Min(lowest, heights[k]);
                    }
                return lowest;
            }

            private Vector2Int Key(Vector2 point) => Vector2Int.FloorToInt(point / _cell);

            public float Distance(Vector2 point, CancellationToken cancel)
            {
                cancel.ThrowIfCancellationRequested();
                if (_cells.Count == 0)
                    return float.PositiveInfinity;
                var center = Key(point);
                int last = Mathf.Max(Mathf.Max(Mathf.Abs(center.x - _min.x), Mathf.Abs(center.x - _max.x)), Mathf.Max(Mathf.Abs(center.y - _min.y), Mathf.Abs(center.y - _max.y)));
                float best = float.PositiveInfinity;
                for (int ring = 0; ring <= last; ring++)
                {
                    float near = (ring - 1) * _cell;
                    if (near > 0f && best <= near * near)
                        break;
                    // The ring's own cells only: its top and bottom rows, then its sides between them.
                    foreach (var offset in Ring(ring))
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (!_cells.TryGetValue(center + offset, out var list))
                            continue;
                        foreach (var other in list)
                            best = Mathf.Min(best, (other - point).sqrMagnitude);
                    }
                }
                return Mathf.Sqrt(best);
            }

            private static IEnumerable<Vector2Int> Ring(int ring)
            {
                if (ring == 0)
                {
                    yield return Vector2Int.zero;
                    yield break;
                }
                for (int dx = -ring; dx <= ring; dx++)
                {
                    yield return new Vector2Int(dx, -ring);
                    yield return new Vector2Int(dx, ring);
                }
                for (int dz = -ring + 1; dz < ring; dz++)
                {
                    yield return new Vector2Int(-ring, dz);
                    yield return new Vector2Int(ring, dz);
                }
            }
        }

        // Another round: the target not reached or a place outside the probes, the budget not spent, and the last round gained
        // enough for its probes.
        // Passes of supports alone at the end of the run.
        private const int SupportPasses = 4;
        private bool _supportsOnly;

        // A place still taking light from behind a wall or a slab when the rounds stopped gaining (a round's spacing held its
        // support off behind another's, or a later pass made the tetrahedron through the slab) gets its support: passes of
        // supports alone, each measured, while one adds any and the places leaking grow fewer.
        private IEnumerable<string> GroundSupports(List<ProbeCandidate> candidates)
        {
            if (!_settings.Optimize || !_settings.Corners || Places.Count == 0 || Curve.Count == 0)
                yield break;
            for (int pass = 0; pass < SupportPasses; pass++)
            {
                int leaking = Curve[Curve.Count - 1].Leaking;
                if (leaking == 0)
                    yield break;
                var had = new HashSet<ProbeCandidate>(candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted));
                int added = 0;
                // No headroom over the budget here: no Trim comes after this step (Cap as the budget's fill has it).
                _supportsOnly = true;
                _filling = true;
                try
                {
                    foreach (string step in AddChecked(candidates, $"adding supports against light through walls, pass {pass + 1}", n => added = n))
                        yield return step;
                }
                finally
                {
                    _supportsOnly = false;
                    _filling = false;
                }
                if (added == 0)
                    yield break;
                if (Curve[Curve.Count - 1].Leaking < leaking)
                    continue;
                // A pass that leaves no fewer places leaking is taken back: its probes would only change the light elsewhere.
                foreach (var candidate in candidates)
                    if (candidate.status == ProbeCandidateStatus.Accepted && !had.Contains(candidate))
                        ProbeCandidateGenerator.Reject(candidate, SupportPassTakenBack);
                foreach (string step in MeasureSteps(Positions(candidates), FinalCheckStage, Curve.Add))
                    yield return step;
                yield break;
            }
        }

        private const string SupportPassTakenBack = "Taken back: the pass of supports it came with left no fewer places taking light through a wall";

        private bool Worth(int round)
        {
            var now = Curve[Curve.Count - 1];
            // A place outside the probes takes whatever the hull's face gives it: none is left while a round can add.
            // A point walked round a corner that fails is held as one outside: rounds go on for it while the budget lasts.
            if ((now.Bad == 0 || now.BadShare <= Target) && now.Outside == 0 && UsersOutside == 0 && UsersLeaking == 0 && now.CornerBad == 0)
                return false;
            if (Cap > 0 && now.Probes >= Cap)
                return false;
            if (round == 0)
                return true;
            var before = Curve[Curve.Count - 2];
            int added = now.Probes - before.Probes;
            // With a budget a round goes on while it gains at all: what the budget allows is spent.
            int gain = before.Bad + before.UsersOutside + before.UsersLeaking - now.Bad - now.UsersOutside - now.UsersLeaking;
            return added > 0 && (_settings.MaxProbes > 0 ? gain > 0 : gain >= _settings.MinGainPerProbe * added);
        }

        private static List<Vector3> Positions(List<ProbeCandidate> candidates) =>
            candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).Select(candidate => candidate.position).ToList();

        private const string TakenBackForRoom = "Taken back: a point in a room (by its opening, or a player's place) failed with it";

        // Add, then the set measured (one point of Curve): a probe added that stands among the probes of a room's point by
        // its opening that passed and fails now goes back out with the rest of its pair, its place not tried again
        // (RoomCheckSpacing round it), and the set is measured again. added: the probes the round added and kept.
        private IEnumerable<string> AddChecked(List<ProbeCandidate> candidates, string stage, Action<int> added)
        {
            var passed = RoomGuards.Where(check => !check.Fails).ToList();
            var had = new HashSet<ProbeCandidate>(candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted));
            int count = Add(candidates);
            if (count == 0)
            {
                added(0);
                yield break;
            }
            bool vetoes = passed.Count > 0;
            Quality measured = default;
            foreach (string step in MeasureSteps(Positions(candidates), stage, quality => measured = quality))
                yield return step;
            var fresh = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && !had.Contains(candidate)).ToList();
            var back = vetoes ? BlamedForRooms(fresh, passed, stage) : new HashSet<ProbeCandidate>();
            if (back.Count == 0)
            {
                Curve.Add(measured);
                added(count);
                yield break;
            }
            // The pair of a probe taken back: the fresh probes of its column.
            var columns = new HashSet<(int, int)>(back.Select(probe => Column(probe.position)));
            foreach (var probe in fresh.Where(probe => columns.Contains(Column(probe.position))))
            {
                ProbeCandidateGenerator.Reject(probe, TakenBackForRoom);
                _takenBack.Add(probe.position);
                TakenBackForRooms++;
                count--;
            }
            foreach (string step in MeasureSteps(Positions(candidates), stage, Curve.Add))
                yield return step;
            added(Math.Max(0, count));
        }

        // The fresh probes standing in the tetrahedron of a room's point that passed and fails now. A room capsule centre that
        // fails with none of them a corner of its tetrahedron is counted by step (RoomCapsulesFailedUnblamed).
        internal HashSet<ProbeCandidate> BlamedForRooms(IEnumerable<ProbeCandidate> fresh, IEnumerable<Place> passed, string step)
        {
            var byPosition = new Dictionary<Vector3, ProbeCandidate>(ExactVector3Comparer.Instance);
            foreach (var probe in fresh)
                byPosition[probe.position] = probe;
            var back = new HashSet<ProbeCandidate>();
            foreach (var check in passed.Where(check => check.Fails))
            {
                bool blamed = false;
                foreach (var corner in check.corners)
                    if (byPosition.TryGetValue(corner, out var probe))
                    {
                        back.Add(probe);
                        blamed = true;
                    }
                if (!blamed && check.leakOnly)
                {
                    string key = StepName(step);
                    var unblamed = check.roomLightOnly ? StreetCapsulesFailedUnblamed : RoomCapsulesFailedUnblamed;
                    unblamed[key] = unblamed.TryGetValue(key, out int n) ? n + 1 : 1;
                }
            }
            return back;
        }

        // After a step put `fresh`: the set measured, and the fresh probes standing in the tetrahedron of a room's point that
        // passed (`passed`) and fails now taken back with their partners, the set measured again, while any is; after
        // PrunePutBacks passes the step's probes left go whole. taken: how many were taken back.
        internal IEnumerable<string> GuardRooms(List<ProbeCandidate> candidates, IReadOnlyList<ProbeCandidate> fresh,
            IReadOnlyDictionary<ProbeCandidate, ProbeCandidate> partner, IReadOnlyCollection<Place> passed, string stage, Action<int> taken)
        {
            int count = 0;
            // At PrunePutBacks every live probe goes back, so the pass after it finds none: the bound is never the stop.
            for (int pass = 0; pass <= _settings.PrunePutBacks + 1; pass++)
            {
                foreach (string step in MeasureSteps(Positions(candidates), stage, _ => { }))
                    yield return step;
                var live = fresh.Where(probe => probe.status == ProbeCandidateStatus.Accepted).ToList();
                var back = live.Count > 0 ? BlamedForRooms(live, passed, stage) : new HashSet<ProbeCandidate>();
                if (back.Count == 0)
                    break;
                if (pass >= _settings.PrunePutBacks)
                    back.UnionWith(live);
                IncludeAcceptedPartners(back, partner);
                foreach (var probe in back)
                    ProbeCandidateGenerator.Reject(probe, TakenBackForRoom);
                count += back.Count;
            }
            taken(count);
        }

        private static void IncludeAcceptedPartners(HashSet<ProbeCandidate> back, IReadOnlyDictionary<ProbeCandidate, ProbeCandidate> partner)
        {
            if (partner == null)
                return;
            foreach (var probe in back.ToList())
                if (partner.TryGetValue(probe, out var other) && other.status == ProbeCandidateStatus.Accepted)
                    back.Add(other);
        }

        // A step's name without its round or pass.
        private static string StepName(string stage)
        {
            int comma = stage.IndexOf(',');
            return comma < 0 ? stage : stage.Substring(0, comma);
        }

        private static (int, int) Column(Vector3 position) => (Mathf.RoundToInt(position.x * 100f), Mathf.RoundToInt(position.z * 100f));

        private readonly SpatialSet _takenBack = new SpatialSet(Enumerable.Empty<Vector3>(), RoomCheckSpacing);

        // The columns the rounds put a pair at (by cell of RoundSpacing) and the crossings of the sun's shadow the passes put
        // a pair by (of SunGapSpacing): a later round or pass keeps its spacing from them.
        private readonly Dictionary<Vector2Int, List<Vector3>> _roundPairs = new Dictionary<Vector2Int, List<Vector3>>(GridKeyComparer.Cell2);
        private readonly Dictionary<Vector2Int, List<Vector3>> _gapCrossings = new Dictionary<Vector2Int, List<Vector3>>(GridKeyComparer.Cell2);

        private static Vector2Int Cell(Vector3 point, float size) =>
            new Vector2Int(Mathf.FloorToInt(point.x / size), Mathf.FloorToInt(point.z / size));

        // A pair of an earlier round within RoundSpacing across, on the same floor (LevelGap up or down): the floors of the
        // places the probes stand over, not the probes' own heights (a lower storey's high probe is near the next storey's low one).
        private bool NearRoundPair(Vector3 point) => NearKept(_roundPairs, RoundSite(point), _settings.RoundSpacing);

        // A point as the round spacing compares it: at the floor of the place it stands in, or as it is outside every place.
        private Vector3 RoundSite(Vector3 point)
        {
            int span = _surface != null ? _surface.SpanHolding(point) : -1;
            return span < 0 ? point : new Vector3(point.x, _surface.Spans[span].floor, point.z);
        }

        // kept: points by cell of spacing.
        private static void Keep(Dictionary<Vector2Int, List<Vector3>> kept, Vector3 point, float spacing)
        {
            if (spacing <= 0f)
                return;
            var cell = Cell(point, spacing);
            if (!kept.TryGetValue(cell, out var points))
                kept[cell] = points = new List<Vector3>();
            points.Add(point);
        }

        private bool NearKept(Dictionary<Vector2Int, List<Vector3>> kept, Vector3 point, float size)
        {
            if (size <= 0f)
                return false;
            var cell = Cell(point, size);
            float spacing = size * size;
            for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++)
                    if (kept.TryGetValue(new Vector2Int(cell.x + x, cell.y + z), out var points))
                        foreach (var other in points)
                        {
                            float dx = other.x - point.x, dz = other.z - point.z;
                            if (dx * dx + dz * dz < spacing && Mathf.Abs(other.y - point.y) < _settings.LevelGap)
                                return true;
                        }
            return false;
        }

        // A round's pairs: at the failing places, the worst first. Where the sun's error leads, at the nearest edge of the
        // sun's shadow, one pair on each side of it. None closer than DuplicateDistance to a probe there already.
        private int Add(List<ProbeCandidate> candidates)
        {
            int budget = _settings.PairsPerRound * 2;
            if (Cap > 0)
                budget = Math.Min(budget, Cap - Positions(candidates).Count);
            if (budget <= 0)
                return 0;
            int nearUsers = _supportsOnly ? 0 : AddNearUsers(candidates, budget);
            budget -= nearUsers;
            // The ground's target reached (a round runs on for an object outside the probes): no pairs for the ground.
            var now = Curve[Curve.Count - 1];
            bool groundDone = now.BadShare <= Target && now.Outside == 0;
            var failing = Places.Where(place => (!groundDone || place.corner) && place.Fails && place.user == null).OrderByDescending(place => place.inside ? place.score : float.MaxValue).ToList();
            var wanted = new List<(int span, bool outside, float leak)>();
            var cause = new Dictionary<int, string>();
            var supports = SupportsStanding(candidates);
            foreach (var place in failing)
            {
                if (LeftToTheBlend(place))
                {
                    PlacesLeftToTheBlend++;
                    continue;
                }
                // Light from behind a wall or a slab leads: the support on the place's side goes first, however close an earlier
                // round's pair stands (that pair did not stop the light through the slab).
                if (_settings.Corners && place.inside && place.leak / _settings.LeakTolerance >= place.score - 1e-4f && Support(place, out int support))
                {
                    // A light leak by a support that stands already is left to it: no row of supports along one wall.
                    if (LeftToASupport(supports, place))
                    {
                        SupportsLeftToANeighbour++;
                        continue;
                    }
                    SetCause(cause, support, Cause(place) + ProbeOutdoorPlacement.SupportMark);
                    wanted.Add((support, false, place.score));
                    continue;
                }
                if (_supportsOnly)
                    continue;
                // Beside a pair an earlier round put: it was the help a probe there could give (outside the probes, no pair
                // stood there: such a place still gets one).
                if (place.inside && NearRoundPair(place.position))
                    continue;
                string own = Cause(place);
                SetCause(cause, place.span, own);
                bool sunLeads = place.inside && place.sunError / _settings.SunTolerance >= place.score - 1e-4f;
                if (sunLeads && _settings.SunEdgeReach > 0f && SunEdge(place.span, out int lit, out int shaded))
                {
                    // The place's own reason, never a support's mark its span may hold: the shadow's pairs keep the spacing.
                    SetCause(cause, lit, own);
                    SetCause(cause, shaded, own);
                    wanted.Add((lit, false, place.score));
                    wanted.Add((shaded, false, place.score));
                }
                else
                    wanted.Add((place.span, !place.inside, place.score));
            }
            if (budget <= 0)
                return nearUsers;
            var existing = new SpatialSet(Positions(candidates).Concat(_rooms), _settings.DuplicateDistance);
            int added = 0;
            var round = new List<Vector3>();
            // A place whose own pair stands already gets the nearest free place of its side instead: no site is held for
            // a pair that would only repeat one there.
            foreach (var probe in ProbeOutdoorPlacement.Repair(_surface, _geometry, _settings, wanted, _cancel,
                span => cause.TryGetValue(span, out string reason) ? reason : null, point => existing.Near(point) || _takenBack.Near(point)))
            {
                // A support against light through a wall is not held off by the round spacing (it is pinned, as a support is).
                if (probe.status == ProbeCandidateStatus.Accepted && (added >= budget || existing.Near(probe.position) || _takenBack.Near(probe.position)
                    || (NearRoundPair(probe.position) && ProbeRoles.Outdoor(probe) != ProbeRole.Support)))
                    continue;
                candidates.Add(probe);
                if (probe.status != ProbeCandidateStatus.Accepted)
                    continue;
                existing.Add(probe.position);
                round.Add(probe.position);
                added++;
            }
            // Kept for the rounds after this one (a pair's high probe is not held off by its low one).
            foreach (var point in round)
                Keep(_roundPairs, RoundSite(point), _settings.RoundSpacing);
            return added + nearUsers;
        }

        // Whether a failing place is left to the blend of the probes that stand: inside them, its worst error under
        // RepairFrom times its tolerance, and no light through a slab.
        internal bool LeftToTheBlend(Place place) =>
            _settings.RepairFrom > 1f && place.inside && !place.leakSlab && place.score < _settings.RepairFrom;

        // Of the last run: how many times a round left a failing place to the blend.
        public int PlacesLeftToTheBlend { get; private set; }

        // The supports that stand (accepted, with the support's mark), by cells of SupportSpacing; null with no spacing.
        internal Dictionary<Vector2Int, List<Vector3>> SupportsStanding(List<ProbeCandidate> candidates)
        {
            if (_settings.SupportSpacing <= 0f)
                return null;
            var standing = new Dictionary<Vector2Int, List<Vector3>>(GridKeyComparer.Cell2);
            foreach (var probe in candidates)
                if (probe.status == ProbeCandidateStatus.Accepted && ProbeRoles.Outdoor(probe) == ProbeRole.Support)
                    Keep(standing, probe.position, _settings.SupportSpacing);
            return standing;
        }

        // Whether a place's leak is left to a support that stands: a leak through a wall (never a slab) of less than HeavyLeak,
        // where its own support would stand within SupportSpacing of that one, at its height, with nothing between the two.
        internal bool LeftToASupport(Dictionary<Vector2Int, List<Vector3>> supports, Place place)
        {
            if (supports == null || place.leakSlab || place.leak >= _settings.HeavyLeak)
                return false;
            var own = place.leakHit + place.leakFace * _settings.CornerOffset;
            var cell = Cell(own, _settings.SupportSpacing);
            float reach = _settings.SupportSpacing * _settings.SupportSpacing;
            for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++)
                    if (supports.TryGetValue(new Vector2Int(cell.x + x, cell.y + z), out var points))
                        foreach (var other in points)
                        {
                            float dx = other.x - own.x, dz = other.z - own.z;
                            if (dx * dx + dz * dz < reach && Mathf.Abs(other.y - place.position.y) < _settings.LevelGap
                                && !Separated(new Vector3(own.x, other.y, own.z), other))
                                return true;
                        }
            return false;
        }

        /// <summary>Places whose light leak through a wall was left to a support standing within SupportSpacing.</summary>
        public int SupportsLeftToANeighbour { get; private set; }

        // A span's reason; a support's mark, once given, stays (a later place's own reason does not take its pin away).
        private static void SetCause(Dictionary<int, string> cause, int span, string reason)
        {
            if (cause.TryGetValue(span, out string was) && was.Contains(ProbeOutdoorPlacement.SupportMark) && !reason.Contains(ProbeOutdoorPlacement.SupportMark))
                return;
            cause[span] = reason;
        }

        // A probe by each object lit by the probes that is outside them: the first free place a little past it, away from the
        // probes' middle (so their hull grows over it), else above, below or beside it; then one by each that takes light from
        // behind a wall, on its side of the wall. The number added.
        private int AddNearUsers(List<ProbeCandidate> candidates, int budget)
        {
            var outside = Places.Where(place => place.user != null && !place.inside).ToList();
            // An object inside the probes but lit through a wall is repaired below as well, with none outside.
            if (outside.Count == 0 && !Places.Any(place => place.user != null && place.inside && place.leak > _settings.LeakTolerance))
                return 0;
            var existing = new SpatialSet(Positions(candidates).Concat(_rooms), _settings.DuplicateDistance);
            // The middle of the probes: a probe a little past the object, away from it, puts the object inside the hull.
            var probes = Positions(candidates).Concat(_rooms).ToList();
            var middle = probes.Count > 0 ? probes.Aggregate((sum, p) => sum + p) / probes.Count : Vector3.zero;
            int added = 0;
            foreach (var place in outside)
            {
                if (added >= budget)
                    break;
                var away = place.position - middle;
                away = away.sqrMagnitude > 1e-4f ? away.normalized : Vector3.up;
                var directions = new[] { away, Vector3.up, Vector3.down, Vector3.right, Vector3.left, Vector3.forward, Vector3.back };
                foreach (float distance in new[] { .75f, 1.5f, 3f })
                {
                    var spot = directions.Select(direction => place.position + direction * distance)
                        .FirstOrDefault(point => !existing.Near(point) && !(_surface != null && _surface.InExcluded(point)) && (_geometry == null || _geometry.IsFree(point, _settings.MinClearance)));
                    if (spot == default)
                        continue;
                    candidates.Add(new ProbeCandidate
                    {
                        position = spot, found = spot, purpose = ProbeCandidatePurpose.OutdoorHigh, status = ProbeCandidateStatus.Accepted,
                        reason = ProbeOutdoorPlacement.RepairPrefix + $"{place.user} was outside the probes",
                    });
                    existing.Add(spot);
                    added++;
                    break;
                }
            }
            // An object inside the probes that takes light from behind a wall: a probe on its side of that wall, CornerOffset off
            // the face the line to the heaviest probe behind it meets, at the object's level (a slab: on the object's side of it,
            // where the line crosses it); else halfway back to the object.
            foreach (var place in Places.Where(place => place.user != null && place.inside && place.leak > _settings.LeakTolerance).OrderByDescending(place => place.leak))
            {
                if (added >= budget)
                    break;
                var back = place.position - place.leakHit;
                var face = place.leakSlab ? (back.sqrMagnitude > 1e-6f ? back.normalized : Vector3.zero) : place.leakFace;
                if (face == Vector3.zero)
                    continue;
                var atWall = place.leakHit + face * _settings.CornerOffset;
                if (!place.leakSlab)
                    atWall.y = place.position.y;
                var spot = new[] { atWall, Vector3.Lerp(atWall, place.position, .5f) }
                    .FirstOrDefault(point => !existing.Near(point) && !(_surface != null && _surface.InExcluded(point)) && (_geometry == null || _geometry.IsFree(point, _settings.MinClearance)));
                if (spot == default)
                    continue;
                candidates.Add(new ProbeCandidate
                {
                    position = spot, found = spot, purpose = ProbeCandidatePurpose.OutdoorHigh, status = ProbeCandidateStatus.Accepted,
                    reason = ProbeOutdoorPlacement.RepairPrefix + $"{place.user} took light from behind a wall ({place.leak:0.00})" + ProbeOutdoorPlacement.SupportMark,
                });
                existing.Add(spot);
                added++;
                UsersSupported++;
            }
            UsersAdded += added;
            return added;
        }

        // Where a place that takes light from behind a wall gets its support: on its side of the wall, CornerOffset off the
        // face where the line to the heaviest probe behind it is hit, at the place's level; false where that is not open.
        internal bool Support(Place place, out int span)
        {
            span = -1;
            if (place.span < 0)
                return false;
            var floor = _surface.Spans[place.span].floor;
            if (place.leakSlab)
            {
                // A slab between the place and the probe: the pair under it (or on it) on the place's side, at the place's
                // level, where the line to the probe crosses it; with no open ground of that level there, over the place.
                foreach (var under in new[] { place.leakHit, place.position })
                {
                    int at = _surface.ColumnAt(under);
                    span = at < 0 ? -1 : _surface.OpenAtLevel(at, floor, _settings.LevelGap);
                    if (span >= 0)
                        return true;
                }
                return false;
            }
            var to = place.leakHit + place.leakFace * _settings.CornerOffset;
            int column = _surface.ColumnAt(to);
            span = column < 0 ? -1 : _surface.OpenAtLevel(column, floor, _settings.LevelGap);
            return span >= 0;
        }

        // A face whose normal is up or down by more than this (about 45°) is a slab.
        private const float SlabFace = ProbeLayout.SlabFace;

        // What failed at a place, the worst first, as the reason of the pair added there.
        private string Cause(Place place)
        {
            if (!place.inside)
                return ProbeOutdoorPlacement.RepairPrefix + "the place was outside the probes";
            float sun = place.sunError / _settings.SunTolerance, sky = place.skyError / _settings.SkyTolerance, leak = place.leak / _settings.LeakTolerance;
            if (sun >= sky && sun >= leak)
                return ProbeOutdoorPlacement.RepairPrefix + $"the sun's shadow was off by {place.sunError:0.00}";
            return sky >= leak ? ProbeOutdoorPlacement.RepairPrefix + $"the sky's light was off by {place.skyError:0.00}"
                : ProbeOutdoorPlacement.RepairPrefix + $"the place took light from behind a wall ({place.leak:0.00})";
        }

        // The nearest edge of the sun's shadow within SunEdgeReach of a place, at its level: an open place in the sun next to
        // one in the shadow.
        private bool SunEdge(int span, out int lit, out int shaded)
        {
            lit = shaded = -1;
            var columnOf = _columnOf ?? (_columnOf = _surface.ColumnOfSpans());
            int column = columnOf[span], x0 = column % _surface.SizeX, z0 = column / _surface.SizeX;
            int reach = Mathf.CeilToInt(_settings.SunEdgeReach / _surface.ColumnSize);
            float floor = _surface.Spans[span].floor, best = float.MaxValue;
            var next = new int[4];
            for (int z = Math.Max(0, z0 - reach); z <= Math.Min(_surface.SizeZ - 1, z0 + reach); z++)
                for (int x = Math.Max(0, x0 - reach); x <= Math.Min(_surface.SizeX - 1, x0 + reach); x++)
                {
                    int here = _surface.OpenAtLevel(z * _surface.SizeX + x, floor, _settings.LevelGap);
                    if (here < 0 || _surface.Spans[here].covered)
                        continue;
                    float distance = (x - x0) * (x - x0) + (z - z0) * (z - z0);
                    if (distance >= best)
                        continue;
                    _surface.Neighbours(here, z * _surface.SizeX + x, _settings.LevelGap, next);
                    foreach (int other in next)
                    {
                        if (other < 0 || _surface.Spans[other].covered || _surface.Spans[other].shaded == _surface.Spans[here].shaded)
                            continue;
                        best = distance;
                        lit = _surface.Spans[here].shaded ? other : here;
                        shaded = _surface.Spans[here].shaded ? here : other;
                        break;
                    }
                }
            return lit >= 0;
        }

        private int[] _columnOf;

        private const string TakenOut = "; taken out: no place needed it";

        // Probes no place needs, taken out a few at a time: units (the pair of one place on one floor, or a probe alone)
        // PruneSpacing apart, those the places lean on least first. After a measure a unit goes back when a place that had
        // it among its tetrahedron's probes (or, with none of them, the nearest place) fails now and passed, or fails worse
        // than it did. What still fails after a few such put-backs puts the round back. A unit that went back is not tried
        // again; PruneRounds rounds. By priority (ProbeOutdoorPlacement.Priority): the fill before what the check added, and
        // a probe put for a change of the light (a corner, the edge of a shadow or of a cover, a way in) is never among them:
        // it stands for the light between the places, which the measure at the places does not see.
        private IEnumerable<string> Prune(List<ProbeCandidate> candidates)
        {
            var tried = new HashSet<ProbeCandidate>();
            foreach (string step in MeasureSteps(Positions(candidates), "taking out the probes no place needs", _ => { }))
                yield return step;
            for (int round = 0; round < _settings.PruneRounds; round++)
            {
                string stage = $"taking out the probes no place needs, round {round + 1}";
                var before = Checked.ToDictionary(place => place, place => (score: place.score, corners: (Vector3[])place.corners.Clone()));
                var lean = Leans();
                var picked = new List<List<ProbeCandidate>>();
                var spaced = new SpatialSet(Enumerable.Empty<Vector3>(), _settings.PruneSpacing);
                foreach (var unit in Units(candidates).Where(unit => !tried.Contains(unit[0]) && !unit.Any(ProbeOutdoorPlacement.ForTheLightsChange))
                    .OrderBy(unit => unit.Max(ProbeOutdoorPlacement.Priority)).ThenBy(unit => Lean(lean, unit)).ThenBy(unit => Hash(unit[0].position)))
                {
                    if (spaced.Near(unit[0].position))
                        continue;
                    spaced.Add(unit[0].position);
                    picked.Add(unit);
                }
                if (picked.Count == 0)
                    yield break;
                var unitOf = new Dictionary<Vector3, List<ProbeCandidate>>(ExactVector3Comparer.Instance);
                foreach (var unit in picked)
                    foreach (var probe in unit)
                    {
                        unitOf[probe.position] = unit;
                        probe.status = ProbeCandidateStatus.Rejected;
                    }
                var removed = new HashSet<List<ProbeCandidate>>(picked);
                int pass = 0;
                while (true)
                {
                    foreach (string step in MeasureSteps(Positions(candidates), stage, _ => { }))
                        yield return step;
                    var harmed = Checked.Where(place => place.Fails && (before[place].score <= 1f + 1e-3f || place.score > before[place].score + _settings.PruneWorsen)).ToList();
                    if (harmed.Count == 0)
                        break;
                    if (pass >= _settings.PrunePutBacks)
                    {
                        foreach (var unit in removed)
                            foreach (var probe in unit)
                                probe.status = ProbeCandidateStatus.Accepted;
                        foreach (var unit in removed)
                            tried.Add(unit[0]);
                        removed.Clear();
                        foreach (string step in MeasureSteps(Positions(candidates), stage, _ => { }))
                            yield return step;
                        break;
                    }
                    var back = new HashSet<List<ProbeCandidate>>();
                    foreach (var place in harmed)
                    {
                        bool blamed = false;
                        foreach (var corner in before[place].corners)
                            if (unitOf.TryGetValue(corner, out var unit) && removed.Contains(unit))
                            {
                                back.Add(unit);
                                blamed = true;
                            }
                        if (blamed)
                            continue;
                        var nearest = removed.OrderBy(unit => (unit[0].position - place.position).sqrMagnitude).FirstOrDefault();
                        if (nearest != null)
                            back.Add(nearest);
                    }
                    foreach (var unit in back)
                    {
                        removed.Remove(unit);
                        tried.Add(unit[0]);
                        foreach (var probe in unit)
                            probe.status = ProbeCandidateStatus.Accepted;
                    }
                    pass++;
                }
                foreach (var unit in removed)
                {
                    foreach (var probe in unit)
                        probe.reason += TakenOut;
                    Removed += unit.Count;
                }
                foreach (var unit in picked)
                    tried.Add(unit[0]);
            }
        }

        internal const string ComposeStage = "supports in the rooms against light through their walls";
        internal const string ComposePrefix = "Support in a room: ";
        // Round each probe of the rooms, RoomPointReach off in eight directions, level with it and RoomPointRise over it;
        // points RoomPointSpacing apart.
        private static readonly float[] RoomPointReach = { 1f, 2f };
        private static readonly float[] RoomPointRise = { 0f, .5f };
        // And round each probe of the open ground, OpenPointReach off in eight directions and OpenPointDrop under it, the
        // points in a room it does not see: a room the open ground's probes stand by and over (an attic under a roof's edge)
        // whose own probes stand far from that wall.
        private static readonly float[] OpenPointReach = { 0f, 1f, 2f, 3f };
        private static readonly float[] OpenPointDrop = { 0f, 1.5f, 3f };
        private const float RoomPointSpacing = .75f;
        // A probe behind a wall gets a support when at least this many points take their heaviest light from it so.
        private const int ComposeMinPoints = 2;
        // Of a group's points, the nearest to their middle tried in turn for the support.
        private const int ComposeTries = 4;
        // Supports a round puts at most: many at once change each other's tetrahedra and fail places none of them would alone.
        private const int ComposePerRound = 48;
        private bool _composing;

        // Points round the rooms' probes (RoomPointReach, RoomPointRise), seen from the probe with no wall between, and round
        // the open ground's probes (OpenPointReach, OpenPointDrop), a wall between: free of the geometry, in a room (as
        // RoomChecks), RoomPointSpacing apart. Only the last step measures them, and nothing earlier is held back by them.
        public List<Place> RoomPoints { get; private set; } = new List<Place>();
        // Of the last run: supports the last step put, and those it took back for a place that failed for them.
        public int Supports { get; private set; }
        public int SupportsTakenBack { get; private set; }
        public int RoomPointsBadFirst { get; private set; } = -1;
        // Where the points round the rooms' probes failed as the last step began.
        public List<Vector3> RoomPointsFailingFirst { get; private set; } = new List<Vector3>();

        private List<Place> ReadRoomPoints(IReadOnlyList<Vector3> open)
        {
            var points = new List<Place>();
            if (_surface == null || _geometry == null)
                return points;
            var kept = new SpatialSet(Enumerable.Empty<Vector3>(), RoomPointSpacing, _cancel);
            foreach (var probe in _rooms)
            {
                _cancel.ThrowIfCancellationRequested();
                foreach (float rise in RoomPointRise)
                    foreach (var direction in RoomCheckDirections)
                        foreach (float reach in RoomPointReach)
                        {
                            var point = probe + direction * reach + Vector3.up * rise;
                            if (kept.Near(point) || _surface.InExcluded(point) || !InRoom(point))
                                continue;
                            var line = point - probe;
                            if (!_geometry.IsFree(point, _settings.MinClearance) || _geometry.Ray(probe, line.normalized, line.magnitude, out _, _barrier))
                                continue;
                            kept.Add(point);
                            points.Add(PlaceAt(point, -1));
                        }
            }
            foreach (var probe in open)
            {
                _cancel.ThrowIfCancellationRequested();
                foreach (float drop in OpenPointDrop)
                    foreach (float reach in OpenPointReach)
                        foreach (var direction in reach > 0f ? RoomCheckDirections : new[] { Vector3.zero })
                        {
                            if (reach == 0f && drop == 0f)
                                continue;
                            var point = probe + direction * reach + Vector3.down * drop;
                            if (kept.Near(point) || _surface.InExcluded(point) || !InInterior(point) || !InRoom(point))
                                continue;
                            var line = point - probe;
                            if (!_geometry.IsFree(point, _settings.MinClearance) || !_geometry.Ray(probe, line.normalized, line.magnitude, out _, _barrier))
                                continue;
                            kept.Add(point);
                            points.Add(PlaceAt(point, -1));
                        }
            }
            return points;
        }

        // The last step: the whole set tetrahedralized, the points round the rooms' probes (and in the rooms round the open
        // ground's) measured, with the rooms' player capsule centres (ComposeChecks). The points that take their heaviest light
        // through a wall or a slab, grouped by the probe it comes from (ComposeMinPoints or more), get a support among the rooms' points round them, failing
        // or not (within CornerOffset over the group's reach from its middle, on its side of every wall that keeps a room's
        // light): its failing points first, the nearest the probe behind the wall first (SpotsTowards), the first that is free, not by a probe, not in a collider and not within CornerOffset of a
        // point tried for that probe before (the points by a wall stand on a grid finer than that, and the next of them would
        // make the same tetrahedra and go back for the same place). The probe on the far side then makes no tetrahedron with
        // them; the spot that cuts it off is often not one of the failing points (over them, off the wall). Round by round (ComposePerRound at most), the most-blamed probes first, while the budget lasts, each
        // until a support of its stays or ComposeTries points were tried; a support a place, a room's point by its opening or a point round
        // the rooms that passed fails for, or that failed and fails worse by ComposeWorsen (it is among that point's probes),
        // goes back, and so does one that leaves as many of its own points failing;
        // after PrunePutBacks put-backs the
        // round goes back whole, and so does a round that fails no fewer points in the rooms (ComposeBad).
        internal IEnumerable<string> Compose(List<ProbeCandidate> candidates)
        {
            Supports = SupportsTakenBack = 0;
            _heldKinds = null;
            RoomPointsBadFirst = -1;
            RoomPointsFailingFirst = new List<Vector3>();
            if (!_settings.Compose || _rooms.Length == 0 || _surface == null || _geometry == null || _tetrahedralize == null)
                yield break;
            yield return ComposeStage;
            var open = Positions(candidates).ToList();
            var read = Task.Run(() => ReadRoomPoints(open), _cancel);
            Started?.Invoke(read);
            while (!read.IsCompleted)
                yield return ComposeStage;
            RoomPoints = read.GetAwaiter().GetResult();
            if (RoomPoints.Count == 0 && ComposeChecks.Count == 0)
                yield break;
            _composing = true;
            try
            {
                Quality now = default;
                foreach (string step in MeasureSteps(Positions(candidates), ComposeStage, quality => now = quality))
                    yield return step;
                RoomPointsBadFirst = now.RoomPointsBad;
                RoomPointsFailingFirst = RoomPoints.Where(point => point.Fails).Select(point => point.position).ToList();
                // Which probes behind a wall get a support tried, and which first (ProbeSupportQueue); the rounds end when none
                // is left to try, ComposeRounds only guards against a loop that would not end.
                var queue = new ProbeSupportQueue(ComposeTries);
                var behind = new Dictionary<ProbeCandidate, Vector3>();
                // Each support's group: the points it was put for, and how many of them failed through the wall then.
                var groupOf = new Dictionary<ProbeCandidate, List<Place>>();
                var spots = new RoomSpots(RoomPoints.Concat(ComposeChecks));
                for (int round = 0; round < Math.Max(1, _settings.ComposeRounds); round++)
                {
                    int left = Math.Min(ComposePerRound, _settings.MaxProbes > 0 ? _settings.MaxProbes - Positions(candidates).Count : int.MaxValue);
                    if (left <= 0 || ComposeBad(now) == 0)
                        break;
                    int badBefore = ComposeBad(now);
                    var before = ComposeHeld.ToDictionary(place => place, place => place.score);
                    var groups = RoomPoints.Concat(ComposeChecks).Where(point => point.inside && point.Fails && point.leak > _settings.LeakTolerance && point.leakCorner >= 0)
                        .GroupBy(point => point.corners[point.leakCorner])
                        .Where(group => group.Count() >= ComposeMinPoints);
                    var order = queue.Order(groups, group => group.Key, group => group.Count(), Hash);
                    var existing = new SpatialSet(Positions(candidates).Concat(_rooms), _settings.DuplicateDistance, _cancel);
                    var added = new List<ProbeCandidate>();
                    foreach (var group in order)
                    {
                        if (added.Count >= left)
                            break;
                        _cancel.ThrowIfCancellationRequested();
                        var middle = group.Aggregate(Vector3.zero, (sum, point) => sum + point.position) / group.Count();
                        var anchor = group.OrderBy(point => (point.position - middle).sqrMagnitude).First().position;
                        float reach = Mathf.Sqrt(group.Max(point => (point.position - middle).sqrMagnitude)) + _settings.CornerOffset;
                        bool put = false;
                        foreach (var at in SpotsTowards(spots.Within(middle, reach), group.Key, group.Select(point => point.position)))
                        {
                            if (queue.NearTried(group.Key, at, _settings.CornerOffset) || existing.Near(at) || !SameSide(anchor, at)
                                || !_geometry.IsFree(at, _settings.MinClearance) || Occupied(at))
                                continue;
                            var support = new ProbeCandidate
                            {
                                position = at, found = at, purpose = ProbeCandidatePurpose.OutdoorLow, status = ProbeCandidateStatus.Accepted,
                                reason = ComposePrefix + $"{group.Count()} points in a room took light through a wall from the probe at ({group.Key.x:0.##}, {group.Key.y:0.##}, {group.Key.z:0.##})"
                                    + ProbeOutdoorPlacement.SupportMark,
                            };
                            candidates.Add(support);
                            existing.Add(at);
                            added.Add(support);
                            queue.Try(group.Key, at);
                            behind[support] = group.Key;
                            groupOf[support] = group.ToList();
                            put = true;
                            break;
                        }
                        if (!put)
                            queue.Close(group.Key);
                    }
                    if (added.Count == 0)
                        break;
                    var fresh = new HashSet<Vector3>(added.Select(support => support.position), ExactVector3Comparer.Instance);
                    var kept = new HashSet<ProbeCandidate>(added);
                    // Each pass takes back at least one support, so the loop ends with kept or back empty.
                    int pass = 0;
                    while (true)
                    {
                        foreach (string step in MeasureSteps(Positions(candidates), ComposeStage, quality => now = quality))
                            yield return step;
                        // A place that passed and fails with the supports, or that failed and fails worse by ComposeWorsen: a
                        // support that repairs a room's points may move the light of one failing already a little.
                        var harmed = ComposeHeld.Where(place => place.Fails
                            && (before[place] <= 1f + 1e-3f || place.score > before[place] + _settings.ComposeWorsen)).ToList();
                        // A support that leaves as many of its own points failing repairs none of them; it only moves which
                        // tetrahedra they fall in. It goes back in the same loop: taking it out moves the tetrahedra again, and
                        // the places held are measured once more before the round stays.
                        var idle = new HashSet<ProbeCandidate>(kept.Where(support => groupOf[support].Count(point => point.Fails) >= groupOf[support].Count));
                        if (harmed.Count == 0 && idle.Count == 0 || kept.Count == 0)
                            break;
                        var back = harmed.Count == 0 ? new HashSet<ProbeCandidate>()
                            : pass < _settings.PrunePutBacks
                            ? new HashSet<ProbeCandidate>(harmed.SelectMany(place => place.corners).Where(fresh.Contains)
                                .SelectMany(corner => kept.Where(support => support.position == corner)))
                            : new HashSet<ProbeCandidate>(kept);
                        if (back.Count == 0 && idle.Count == 0)
                            break;
                        foreach (var support in back)
                        {
                            // After PrunePutBacks put-backs the round goes back whole: a support then may be a corner of none.
                            var place = harmed.FirstOrDefault(held => held.corners.Contains(support.position));
                            ProbeCandidateGenerator.Reject(support, place == null ? "Taken back: its round's put-backs ran out"
                                : $"Taken back: {HeldKind(place)} at ({place.position.x:0.##}, {place.position.y:0.##}, {place.position.z:0.##}) "
                                + (before[place] <= 1f + 1e-3f ? "passed before it and fails with it" : $"failed before it and fails worse with it ({before[place]:0.00} → {place.score:0.00} of its tolerance)")
                                + $" (from behind a wall {place.leak:0.00}, the sun {place.sunError:0.00}, the sky {place.skyError:0.00})");
                            kept.Remove(support);
                            SupportsTakenBack++;
                        }
                        foreach (var support in idle.Where(kept.Contains))
                        {
                            ProbeCandidateGenerator.Reject(support, $"Taken back: as many of its {groupOf[support].Count} points failed with it "
                                + $"(put for the probe at ({behind[support].x:0.##}, {behind[support].y:0.##}, {behind[support].z:0.##}))");
                            kept.Remove(support);
                            SupportsTakenBack++;
                        }
                        if (harmed.Count > 0)
                            pass++;
                    }
                    if (kept.Count > 0 && ComposeBad(now) >= badBefore)
                    {
                        foreach (var support in kept)
                        {
                            ProbeCandidateGenerator.Reject(support, "Taken back: its round failed no fewer points in the rooms");
                        }
                        SupportsTakenBack += kept.Count;
                        kept.Clear();
                        foreach (string step in MeasureSteps(Positions(candidates), ComposeStage, quality => now = quality))
                            yield return step;
                    }
                    Supports += kept.Count;
                    foreach (var support in kept)
                        queue.Close(behind[support]);
                }
                foreach (string step in MeasureSteps(Positions(candidates), FinalCheckStage, Curve.Add))
                    yield return step;
            }
            finally
            {
                _composing = false;
            }
        }


        // A support's spots: its failing points first, then the rooms' other points round them, each the nearest the probe
        // behind the wall first. A support at a failing point stands among the points it cuts that probe off; one in their
        // middle leaves those between it and the wall in tetrahedra with the probe, and one beside or over them may cut off
        // none of them.
        internal static IEnumerable<Vector3> SpotsTowards(IEnumerable<Vector3> spots, Vector3 behind, IEnumerable<Vector3> failing)
        {
            var own = new HashSet<Vector3>(failing, ExactVector3Comparer.Instance);
            return spots.OrderBy(at => own.Contains(at) ? 0 : 1).ThenBy(at => (at - behind).sqrMagnitude).ThenBy(Hash);
        }

        // What the last step repairs: the points round the rooms' probes and the rooms' player capsule centres that take light
        // from behind a wall. The centres are repaired, not held: a support stands in a room to fix that room's points, and one
        // held to every centre it moves loses the supports the rooms need (ComposeHeld), so a round is weighed by them all;
        // with the pavement by the rooms' walls lit by a room's probe, so a round that trades a room's light for the street's
        // is no gain. A support itself is not a room's light (_roomLight): it is lit as the open space is, and held to the
        // pavement as one, every support by a wall would go back.
        // What a place the last step holds is, for the reason of a support it takes back.
        // The lists are indexed once per Compose (_heldKinds), not scanned for every support taken back.
        private string HeldKind(Place place)
        {
            if (_heldKinds == null)
            {
                _heldKinds = new Dictionary<Place, string>();
                foreach (var held in RoomChecks)
                    _heldKinds[held] = "a room's point by its opening or a player's place";
                foreach (var held in RoomPoints)
                    _heldKinds[held] = "a point round a room's probes";
                foreach (var held in StreetChecks)
                    _heldKinds[held] = "the pavement by a room's wall";
            }
            return _heldKinds.TryGetValue(place, out string kind) ? kind : "a place of the open space";
        }

        private Dictionary<Place, string> _heldKinds;

        // Two points of a room with no wall that keeps a room's light between them.
        private bool SameSide(Vector3 from, Vector3 to)
        {
            var direction = to - from;
            return direction.sqrMagnitude <= 1e-6f || !_geometry.Ray(from, direction.normalized, direction.magnitude, out _, _roomBarrier);
        }

        // Where the last step may put a support: the rooms' points (round the rooms' probes and the player's capsule centres),
        // failing or not, a metre's cells to look them up in.
        private sealed class RoomSpots
        {
            private readonly Dictionary<Vector3Int, List<Vector3>> _cells = new Dictionary<Vector3Int, List<Vector3>>(GridKeyComparer.Cell3);

            public RoomSpots(IEnumerable<Place> points)
            {
                var seen = new HashSet<Vector3>(ExactVector3Comparer.Instance);
                foreach (var point in points)
                {
                    if (!seen.Add(point.position))
                        continue;
                    var key = Vector3Int.FloorToInt(point.position);
                    if (!_cells.TryGetValue(key, out var cell))
                        _cells[key] = cell = new List<Vector3>();
                    cell.Add(point.position);
                }
            }

            // The cells of the cube round the centre, or every occupied cell where the cube holds more cells than there
            // are: a group spread over a large room or several reaches far, and its cube is mostly empty.
            public IEnumerable<Vector3> Within(Vector3 centre, float reach)
            {
                var min = Vector3Int.FloorToInt(centre - Vector3.one * reach);
                var max = Vector3Int.FloorToInt(centre + Vector3.one * reach);
                long span = (long)(max.x - min.x + 1) * (max.y - min.y + 1) * (max.z - min.z + 1);
                if (span > _cells.Count)
                {
                    foreach (var pair in _cells)
                    {
                        var key = pair.Key;
                        if (key.x < min.x || key.x > max.x || key.y < min.y || key.y > max.y || key.z < min.z || key.z > max.z)
                            continue;
                        foreach (var at in pair.Value)
                            if ((at - centre).sqrMagnitude <= reach * reach)
                                yield return at;
                    }
                    yield break;
                }
                for (int x = min.x; x <= max.x; x++)
                    for (int y = min.y; y <= max.y; y++)
                        for (int z = min.z; z <= max.z; z++)
                            if (_cells.TryGetValue(new Vector3Int(x, y, z), out var cell))
                                foreach (var at in cell)
                                    if ((at - centre).sqrMagnitude <= reach * reach)
                                        yield return at;
            }
        }

        internal static int ComposeBad(Quality quality) => quality.RoomPointsBad + quality.RoomCapsulesLeaking + quality.StreetCapsulesLeaking;

        private const string MergedNote = "; merged with a probe {0:0.##} m away, now between them";
        private const string CarriedNote = "; its place merged with a probe {0:0.##} m away that had none at this height, now over that probe";
        private const string MergedInPlaceNote = "; merged with a probe {0:0.##} m away, kept where it stands: the heavier place of the two";

        // Two units that stand close (MergeDistance across, on one level) were put for different places; one between them
        // serves both when no place fails for it. The unit kept moves to their middle (its probes keep their heights over it),
        // the other goes. As in Prune, a place that passed and fails, or fails worse by PruneWorsen, undoes the merges it leant
        // on (else the nearest); after PrunePutBacks put-backs the round is undone whole.
        internal IEnumerable<string> Merge(List<ProbeCandidate> candidates)
        {
            var tried = new HashSet<ProbeCandidate>();
            foreach (string step in MeasureSteps(Positions(candidates), "merging probes that stand close", _ => { }))
                yield return step;
            for (int round = 0; round < Math.Max(1, _settings.MergeRounds); round++)
            {
                string stage = $"merging probes that stand close, round {round + 1}";
                var before = Checked.ToDictionary(place => place, place => (score: place.score, corners: (Vector3[])place.corners.Clone()));
                // A pair a step, each with rays through the geometry (its places' weights, what stands between): the editor gets
                // its frame back when they have taken a slice of it.
                var merges = new List<MergeMove>();
                foreach (bool _ in PlanMerges(candidates, tried, merges))
                    yield return stage;
                if (merges.Count == 0)
                    yield break;
                var mergeOf = new Dictionary<Vector3, MergeMove>(ExactVector3Comparer.Instance);
                foreach (var merge in merges)
                {
                    foreach (var probe in merge.kept.Concat(merge.dropped))
                        mergeOf[probe.position] = merge;
                    foreach (var point in merge.to)
                        mergeOf[point] = merge;
                    merge.Apply();
                    tried.Add(merge.kept[0]);
                    tried.Add(merge.dropped[0]);
                }
                var applied = new HashSet<MergeMove>(merges);
                int pass = 0;
                while (true)
                {
                    foreach (string step in MeasureSteps(Positions(candidates), stage, _ => { }))
                        yield return step;
                    var harmed = Checked.Where(place => place.Fails && (before[place].score <= 1f + 1e-3f || place.score > before[place].score + _settings.PruneWorsen)).ToList();
                    if (harmed.Count == 0)
                        break;
                    if (pass >= _settings.PrunePutBacks)
                    {
                        foreach (var merge in applied)
                            merge.Undo();
                        applied.Clear();
                        foreach (string step in MeasureSteps(Positions(candidates), stage, _ => { }))
                            yield return step;
                        break;
                    }
                    var back = new HashSet<MergeMove>();
                    foreach (var place in harmed)
                    {
                        bool blamed = false;
                        foreach (var corner in before[place].corners.Concat(place.corners))
                            if (mergeOf.TryGetValue(corner, out var merge) && applied.Contains(merge))
                            {
                                back.Add(merge);
                                blamed = true;
                            }
                        if (blamed)
                            continue;
                        var nearest = applied.OrderBy(merge => (merge.Middle - place.position).sqrMagnitude).FirstOrDefault();
                        if (nearest != null)
                            back.Add(nearest);
                    }
                    foreach (var merge in back)
                    {
                        merge.Undo();
                        applied.Remove(merge);
                    }
                    pass++;
                }
                foreach (var merge in applied)
                {
                    string keptNote = merge.InPlace ? MergedInPlaceNote : MergedNote;
                    int own = merge.kept.Count - merge.Carried;
                    foreach (var probe in merge.kept.Take(own))
                        probe.reason += string.Format(System.Globalization.CultureInfo.InvariantCulture, keptNote, merge.Distance);
                    foreach (var probe in merge.kept.Skip(own))
                        probe.reason += string.Format(System.Globalization.CultureInfo.InvariantCulture, CarriedNote, merge.Distance);
                    foreach (var probe in merge.dropped)
                        probe.reason += string.Format(System.Globalization.CultureInfo.InvariantCulture, "; merged into a probe {0:0.##} m away", merge.Distance);
                    Merged += merge.dropped.Count;
                }
                if (applied.Count == 0 && round > 0)
                    yield break;
            }
        }

        // A place as ProbeWeights reads it; with no geometry every place is alike.
        private float[] Around(Vector3 place) => _geometry == null ? null
            : ProbeWeights.Surroundings((from, direction, length) => _geometry.Ray(from, direction, length, out var hit) ? hit.distance : -1f, place,
                _settings.SunDirection, _settings.SunReach);

        private bool Separated(Vector3 from, Vector3 to)
        {
            var direction = to - from;
            float distance = direction.magnitude;
            return _geometry != null && distance > 1e-4f && _geometry.Ray(from, direction / distance, distance, out _);
        }

        // One merge: the unit kept, its places before, the unit taken out.
        private sealed class MergeMove
        {
            public List<ProbeCandidate> kept, dropped;
            public Vector3[] from, to;
            public Vector3 Middle;
            public float Distance;
            // The unit kept did not move: it is the heavier of the two, or the two places differ (ProbeWeights).
            public bool InPlace;
            // The last probes of `kept` came from the other unit: its probes at a height the unit kept had none at.
            public int Carried;

            public void Apply()
            {
                for (int i = 0; i < kept.Count; i++)
                    kept[i].position = to[i];
                foreach (var probe in dropped)
                    probe.status = ProbeCandidateStatus.Rejected;
            }

            public void Undo()
            {
                for (int i = 0; i < kept.Count; i++)
                    kept[i].position = from[i];
                foreach (var probe in dropped)
                    probe.status = ProbeCandidateStatus.Accepted;
            }
        }

        // The merges of a round: each unit in one at most, the closest first. Two units are close when a probe of one stands within
        // MergeDistance across and half a LevelGap up or down of a probe of the other (a pair by a high probe alone is close by its
        // high probe). The unit with more probes is the one kept; it moves by half the way between those two probes, where it is
        // free; where it is not, the merge is left out.
        private IEnumerable<bool> PlanMerges(List<ProbeCandidate> candidates, HashSet<ProbeCandidate> tried, List<MergeMove> merges)
        {
            var units = Units(candidates);
            float reach = _settings.MergeDistance, level = _settings.LevelGap * .5f;
            // Keep every source occupied too: a neighbouring merge can be undone independently. This includes the fixed
            // room probes and the envelope, which is not among the mergeable units.
            var occupied = new SpatialSet(_rooms.Concat(Positions(candidates)), _settings.DuplicateDistance, _cancel);
            var cells = new Dictionary<Vector2Int, List<(int unit, Vector3 at)>>(GridKeyComparer.Cell2);
            for (int i = 0; i < units.Count; i++)
                foreach (var probe in units[i])
                {
                    var cell = Cell(probe.position, reach);
                    if (!cells.TryGetValue(cell, out var list))
                        cells[cell] = list = new List<(int, Vector3)>();
                    list.Add((i, probe.position));
                }
            // The closest pair of probes of each two units.
            var closest = new Dictionary<(int a, int b), (float distance, Vector3 at, Vector3 other)>();
            foreach (var entry in cells)
                foreach (var (i, at) in entry.Value)
                    for (int dx = -1; dx <= 1; dx++)
                        for (int dz = -1; dz <= 1; dz++)
                        {
                            if (!cells.TryGetValue(new Vector2Int(entry.Key.x + dx, entry.Key.y + dz), out var list))
                                continue;
                            foreach (var (j, other) in list)
                            {
                                if (j <= i || Mathf.Abs(other.y - at.y) >= level)
                                    continue;
                                float across = new Vector2(other.x - at.x, other.z - at.z).magnitude;
                                if (across < reach && (!closest.TryGetValue((i, j), out var was) || across < was.distance))
                                    closest[(i, j)] = (across, at, other);
                            }
                        }
            var used = new HashSet<int>();
            var slice = System.Diagnostics.Stopwatch.StartNew();
            foreach (var pair in closest.OrderBy(pair => pair.Value.distance).ThenBy(pair => Hash(pair.Value.at)))
            {
                _cancel.ThrowIfCancellationRequested();
                if (slice.Elapsed.TotalSeconds >= UiJob.SliceSeconds)
                {
                    yield return true;
                    slice.Restart();
                }
                int a = pair.Key.a, b = pair.Key.b;
                if (used.Contains(a) || used.Contains(b))
                    continue;
                // The unit with more probes stays (a pair over a probe alone); of two alike, the one tried less.
                // Each place by its weight (ProbeWeights): of two units alike the heavier is kept, and it moves towards the other
                // only on a straight run of two places of a like weight, by the weights; never to the middle taken blindly.
                var aroundA = Around(pair.Value.at);
                var aroundB = Around(pair.Value.other);
                // And by what it was put for (ProbeOutdoorPlacement.Priority): a corner over a probe along an edge, that over one
                // the check added, that over the fill. The weight decides first; the number of probes only between two alike.
                float weightA = UnitWeight(units[a], aroundA), weightB = UnitWeight(units[b], aroundB);
                float change = ProbeWeights.Change(aroundA, aroundB);
                // A probe put at the sun's shadow and a place the light differs at (the edge's other side) are no one probe.
                if (change >= 1f && (AtShadowEdge(units[a]) || AtShadowEdge(units[b])))
                    continue;
                bool alike = Mathf.Abs(weightA - weightB) <= .05f * Mathf.Max(weightA, weightB);
                bool keepA = !alike ? weightA > weightB
                    : units[a].Count != units[b].Count ? units[a].Count > units[b].Count
                    : !tried.Contains(units[a][0]) || tried.Contains(units[b][0]);
                var kept = keepA ? units[a] : units[b];
                var dropped = keepA ? units[b] : units[a];
                Vector3[] carriedTo = null;
                // A corner stays at its corner; any other moves as the weights say, along a straight run only.
                float share = kept.Any(ProbeOutdoorPlacement.Pinned) ? 0f : ProbeWeights.Share(keepA ? weightA : weightB, keepA ? weightB : weightA, change);
                if (tried.Contains(kept[0]) && tried.Contains(dropped[0]))
                    continue;
                var shift = ((keepA ? pair.Value.other : pair.Value.at) - (keepA ? pair.Value.at : pair.Value.other)) * share;
                // A height the unit kept has no probe at is not merged away with the unit that goes: a pair's high probe goes
                // over a probe kept alone (under a gazebo's roof the pair of the place merged into one low probe of the
                // shadow's edge, and nothing was left under the roof: Level_Plan, 2026-12-17).
                var carried = dropped.Where(probe => kept.All(other => Mathf.Abs(other.position.y - probe.position.y) >= level)).ToList();
                if (carried.Count > 0)
                {
                    var over = kept[0].position + shift;
                    dropped = dropped.Except(carried).ToList();
                    kept = kept.Concat(carried).ToList();
                    carriedTo = carried.Select(probe => new Vector3(over.x, probe.position.y, over.z)).ToArray();
                }
                var to = kept.Take(kept.Count - carried.Count).Select(probe => probe.position + shift).Concat(carried.Count > 0 ? carriedTo : Array.Empty<Vector3>()).ToArray();
                if (to.Any(point => (_surface != null && _surface.InExcluded(point)) || (_geometry != null && !_geometry.IsFree(point, _settings.MinClearance))
                    || Occupied(point)))
                    continue;
                // Probes on two sides of anything (a slab, a wall, a fence) are no one probe, and a probe moves through nothing.
                if (Separated(pair.Value.at, pair.Value.other) || kept.Where((probe, k) => Separated(probe.position, to[k])).Any())
                    continue;
                // Only this merge's own sources may be replaced. Reserve its destinations after the whole unit passes.
                foreach (var probe in kept.Concat(dropped))
                    occupied.Remove(probe.position);
                bool tooClose;
                try
                {
                    tooClose = to.Any(occupied.Near);
                }
                finally
                {
                    foreach (var probe in kept.Concat(dropped))
                        occupied.Add(probe.position);
                }
                if (tooClose)
                    continue;
                foreach (var point in to)
                    occupied.Add(point);
                used.Add(a);
                used.Add(b);
                merges.Add(new MergeMove
                {
                    kept = kept,
                    dropped = dropped,
                    from = kept.Select(probe => probe.position).ToArray(),
                    to = to,
                    Middle = (pair.Value.at + pair.Value.other) * .5f,
                    Distance = pair.Value.distance,
                    InPlace = share <= 0f,
                    Carried = carried.Count,
                });
            }
        }

        // The open space's own probes as units: the pair of one place (a low probe and the high one over it within the pair's
        // own gap), or a probe alone. Storeys of a column, however close, are units of their own.
        private List<List<ProbeCandidate>> Units(List<ProbeCandidate> candidates)
        {
            float gap = _settings.HighHeight - _settings.LowHeight + .5f;
            var units = new List<List<ProbeCandidate>>();
            foreach (var column in candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && !IsEnvelope(candidate))
                .GroupBy(candidate => (Mathf.RoundToInt(candidate.position.x * 100f), Mathf.RoundToInt(candidate.position.z * 100f))))
            {
                List<ProbeCandidate> unit = null;
                foreach (var probe in column.OrderBy(probe => probe.position.y))
                {
                    var low = unit != null && unit.Count == 1 && unit[0].purpose == ProbeCandidatePurpose.OutdoorLow ? unit[0] : null;
                    bool pairsUp = low != null && probe.purpose == ProbeCandidatePurpose.OutdoorHigh && probe.position.y - low.position.y <= gap;
                    if (!pairsUp)
                    {
                        unit = new List<ProbeCandidate>();
                        units.Add(unit);
                    }
                    unit.Add(probe);
                }
            }
            return units;
        }

        // A unit's weight in a merge: its place (ProbeWeights) by the highest priority among its probes.
        private static float UnitWeight(List<ProbeCandidate> unit, float[] around) =>
            ProbeWeights.Weight(ProbeCandidatePurpose.OutdoorLow, around) * unit.Max(ProbeOutdoorPlacement.Priority);

        // Whether a unit holds a probe put at the edge of the sun's shadow (ProbeShadowEdges), a corner of it or a straight run.
        internal static bool AtShadowEdge(IEnumerable<ProbeCandidate> unit) =>
            unit.Any(probe => ProbeRoles.ShadowEdge(ProbeRoles.Outdoor(probe)));

        private static uint Hash(Vector3 position)
        {
            unchecked
            {
                uint h = (uint)Mathf.RoundToInt(position.x * 10f) * 73856093u ^ (uint)Mathf.RoundToInt(position.z * 10f) * 19349663u ^ (uint)Mathf.RoundToInt(position.y * 10f) * 83492791u;
                h ^= h >> 16;
                h *= 0x7FEB352Du;
                h ^= h >> 15;
                return h;
            }
        }

        // Accepted probes closer than DuplicateDistance to one before them: rejected. The number taken out.
        internal int RemoveDuplicates(List<ProbeCandidate> candidates)
        {
            var seen = new SpatialSet(_rooms, _settings.DuplicateDistance);
            int removed = 0;
            foreach (var candidate in candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted))
            {
                if (seen.Near(candidate.position))
                {
                    ProbeCandidateGenerator.Reject(candidate, $"A duplicate: another probe within {_settings.DuplicateDistance:0.##} m");
                    removed++;
                    continue;
                }
                seen.Add(candidate.position);
            }
            return removed;
        }

        private static bool AnyNear(List<Vector3> points, Vector3 point, float squaredDistance, CancellationToken cancel)
        {
            foreach (var other in points)
            {
                cancel.ThrowIfCancellationRequested();
                if ((other - point).sqrMagnitude < squaredDistance)
                    return true;
            }
            return false;
        }

        // Points by cells of a size, asked whether one is closer than it.
        internal sealed class SpatialSet
        {
            private readonly float _size;
            private readonly CancellationToken _cancel;
            private readonly Dictionary<Vector3Int, List<Vector3>> _cells = new Dictionary<Vector3Int, List<Vector3>>(GridKeyComparer.Cell3);

            public SpatialSet(IEnumerable<Vector3> points, float size, CancellationToken cancel = default)
            {
                _cancel = cancel;
                _size = Mathf.Max(1e-3f, size);
                foreach (var point in points)
                {
                    cancel.ThrowIfCancellationRequested();
                    Add(point);
                }
            }

            private Vector3Int Cell(Vector3 point) => Vector3Int.FloorToInt(point / _size);

            public void Add(Vector3 point)
            {
                var cell = Cell(point);
                if (!_cells.TryGetValue(cell, out var list))
                    _cells[cell] = list = new List<Vector3>();
                list.Add(point);
            }

            // Remove one occurrence, so a fixed probe at the same position remains occupied.
            public void Remove(Vector3 point)
            {
                if (_cells.TryGetValue(Cell(point), out var list))
                    list.Remove(point);
            }

            public bool Near(Vector3 point)
            {
                var cell = Cell(point);
                float limit = _size * _size;
                for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                        for (int z = -1; z <= 1; z++)
                            if (_cells.TryGetValue(cell + new Vector3Int(x, y, z), out var list) && AnyNear(list, point, limit, _cancel))
                                return true;
                return false;
            }

            // Takes out the point nearest to this one within the set's size, so it answers no other: whether there was one.
            public bool TakeNearest(Vector3 point)
            {
                var cell = Cell(point);
                float best = _size * _size;
                List<Vector3> from = null;
                int at = -1;
                for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                        for (int z = -1; z <= 1; z++)
                        {
                            if (!_cells.TryGetValue(cell + new Vector3Int(x, y, z), out var list))
                                continue;
                            for (int i = 0; i < list.Count; i++)
                            {
                                float distance = (list[i] - point).sqrMagnitude;
                                if (distance <= best)
                                {
                                    best = distance;
                                    from = list;
                                    at = i;
                                }
                            }
                        }
                if (from == null)
                    return false;
                from.RemoveAt(at);
                return true;
            }
        }
    }
}
