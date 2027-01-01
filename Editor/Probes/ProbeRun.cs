using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    // What one calculation takes besides the scene and its rules. Copied when the run starts: the controls can change meanwhile.
    internal sealed class ProbeRunSettings
    {
        // The pose the player can get anywhere in (reachability) and the voxel size.
        public ProbeSpaceSettings Space = ProbeSpaceSettings.Prone();
        // How far around the selected zones the scene is read, metres.
        public float Margin = 1.5f;
        // Furniture up to this size on every axis is taken as its box in the space analysis; 0: never.
        public float ProxyMaxSize = .5f;
        public float MinSpacing = new ProbeCandidateSettings().MinSpacing;
        public float RedundancyError = new ProbeLayoutSettings().RedundancyError;
        public bool GlassIsolates = new ProbeLayoutSettings().GlassIsolates;
        // Volume fill: the open middle of a room gets a probe wherever a place is further than this from every other probe
        // of the room, metres; 0: none (ProbeCandidateSettings.FillSpacing).
        public float FillSpacing = 3f;
        // A probe in the pool of light of every baked lamp of the rooms (ProbeSceneCapture.Lamps).
        public bool LightSources = true;
        // Optional Bakery source capture; independent of Unity's local lights and off in old projects.
        public bool BakeryLightSources;
        // A room's probes from the structure of its air (ProbeRoomStructure), as the open ground's; false: the candidate generator's
        // corners, openings, furniture and fill (ProbeCandidateGenerator.Run), the old way, to be removed.
        public bool StructurePlacement;

        public ProbeCandidateSettings Candidates() => new ProbeCandidateSettings { MinSpacing = MinSpacing, GlassIsolates = GlassIsolates, FillSpacing = FillSpacing };

        // The structure placement asks the room's check for heavy leaks only, as the open ground's referee (HeavyLeak).
        public ProbeLayoutSettings Layout() => new ProbeLayoutSettings
        {
            RedundancyError = RedundancyError, GlassIsolates = GlassIsolates, FixLeak = StructurePlacement ? new ProbeOutdoorSettings().HeavyLeak : 0f,
        };

        public ProbeRunSettings Copy() => new ProbeRunSettings
        {
            Space = new ProbeSpaceSettings
            {
                CellSize = Space.CellSize, PoseRadius = Space.PoseRadius, PoseHeight = Space.PoseHeight, StepHeight = Space.StepHeight,
                SeedHeight = Space.SeedHeight, SealGap = Space.SealGap, MaxCells = Space.MaxCells, LeakSamples = Space.LeakSamples,
            },
            Margin = Margin, ProxyMaxSize = ProxyMaxSize, MinSpacing = MinSpacing, RedundancyError = RedundancyError,
            GlassIsolates = GlassIsolates, FillSpacing = FillSpacing, LightSources = LightSources, BakeryLightSources = BakeryLightSources,
            StructurePlacement = StructurePlacement,
        };
    }

    // The probes placed by hand (ProbeSceneRules.referenceRoot) against a result, one to one, nearest pairs first (spec §11).
    internal sealed class ProbeReferenceMatch
    {
        public const float Near = .25f, Far = .35f;

        public int InScope, WithinNear, WithinFar;
        public List<Vector3> Unmatched = new List<Vector3>();

        // Reference points standing in the selected zones of the analysis, matched with the accepted candidates. A room decided none
        // (ProbeRun.NoteStanding) is no selected zone: its points are not the rooms' to match.
        public static ProbeReferenceMatch Match(ProbeSpaceAnalysis analysis, IReadOnlyList<Vector3> reference, IEnumerable<ProbeCandidate> candidates)
        {
            var grid = analysis.Grid;
            var selected = new HashSet<int>(Enumerable.Range(0, analysis.Zones.Count).Where(i => analysis.Zones[i].selected));
            var inScope = reference.Where(point => grid.TryCell(point, out int index)
                && (selected.Contains(analysis.ZoneBelow[index]) || selected.Contains(analysis.ReachZone[index]))).ToList();
            var accepted = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).Select(candidate => candidate.position).ToList();
            var pairs = new List<(float distance, int reference, int candidate)>();
            for (int r = 0; r < inScope.Count; r++)
            {
                for (int c = 0; c < accepted.Count; c++)
                {
                    float distance = (inScope[r] - accepted[c]).magnitude;
                    if (distance <= Far)
                        pairs.Add((distance, r, c));
                }
            }

            var match = new ProbeReferenceMatch { InScope = inScope.Count };
            var usedReference = new HashSet<int>();
            var usedCandidate = new HashSet<int>();
            foreach (var (distance, r, c) in pairs.OrderBy(pair => pair.distance).ThenBy(pair => pair.reference).ThenBy(pair => pair.candidate))
            {
                if (usedReference.Contains(r) || !usedCandidate.Add(c))
                    continue;
                usedReference.Add(r);
                match.WithinFar++;
                if (distance <= Near)
                    match.WithinNear++;
            }
            match.Unmatched = inScope.Where((_, i) => !usedReference.Contains(i)).ToList();
            return match;
        }

        // The reference points the calculation's volume holds: nothing is placed outside it, so a point there is not a miss.
        // All of them when the scene has no volume.
        public static IReadOnlyList<Vector3> Within(IReadOnlyList<Vector3> reference, ProbeAreaScope areas) =>
            areas != null && areas.HasVolume ? reference.Where(point => areas.InVolume(point)).ToList() : reference;

        // Rooms calculated one at a time: each against its own reference points.
        public static ProbeReferenceMatch Sum(IEnumerable<ProbeReferenceMatch> matches)
        {
            var sum = new ProbeReferenceMatch();
            foreach (var match in matches)
            {
                sum.InScope += match.InScope;
                sum.WithinNear += match.WithinNear;
                sum.WithinFar += match.WithinFar;
                sum.Unmatched.AddRange(match.Unmatched);
            }
            return sum;
        }
    }

    // One room of a room-by-room run.
    internal sealed class ProbeRoomRun
    {
        public string Zone;
        // Why the room was not calculated (no architecture, nowhere to stand); the other rooms go on.
        public string Error;
        // Pass 1, the room alone: its accepted probes, its layout and its reference match. A failed layout keeps the player
        // points and fixed door leaves it had already read; they still guard the probes that stay in the draft for that room.
        public List<ProbeCandidate> Result;
        public ProbeLayoutReport Layout;
        public ProbeReferenceMatch Reference;
        // Pass 2: the room laid out again against the assembled set. Pass 3: measured on the final set.
        public ProbeLayoutReport Refined;
        public ProbeLayoutReport Final;
        public int Foreign => Refined != null ? Refined.Foreign : 0;
        // Why pass 1 put no probe in the room, worded by its own calculation ("Zone: no probes: …"); null when it put some.
        // Pass 2 writes a layout of its own, so the report takes the reason from here and not from Layout's notes.
        public string Empty;
    }

    // The open-space half of a result: the region and rooms taken from the hierarchy, the ground found, what was asked for.
    internal sealed class ProbeOutdoorRun
    {
        public ProbeOutdoorScope Scope;
        public ProbeOutdoorSurface Surface;
        public ProbeOutdoorSettings Settings;
        public int NavMeshTriangles;
        // The NavMesh was built for the run, the scene had none baked in the region.
        public bool NavMeshBuilt;
        // The probes placed, by why.
        public ProbeOutdoorPlacement.Counts Placed;
        // The air over the places in layers with its light and its volumes (ProbeOutdoorSettings.AirLayers); null: not read.
        public ProbeAirField Air;
    }

    internal sealed class ProbeRunResult
    {
        // A draft can outlive the editor session that created its calculation.
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public string ScenePath;
        public IReadOnlyList<string> Zones;
        // The rooms a rooms run took, each in the box it was read in when the run started (a run finds a room by its name, the
        // first of that name): what Take Result replaces. Null for an open space, or when the tab did not record them.
        public List<(string room, ProbeTurnedBox box)> RoomBoxes;
        // The space, geometry and colliders of the run; of the last room calculated when the rooms went one at a time.
        public ProbeSpaceAnalysis Analysis;
        public ProbeGeometryIndex Geometry;
        public IReadOnlyList<ProbeGeometrySource> Sources;
        public ProbeColliderCapture.Result Colliders;
        // One run: every candidate with its status. Room by room: the assembled probes, all accepted.
        public List<ProbeCandidate> Candidates = new List<ProbeCandidate>();
        public ProbeLayoutReport Layout = new ProbeLayoutReport();
        // Links between two result probes (not to the neighbours' context).
        public List<(Vector3 a, Vector3 b)> Edges = new List<(Vector3 a, Vector3 b)>();
        public List<Vector3> ReferencePoints = new List<Vector3>();
        public ProbeReferenceMatch Reference = new ProbeReferenceMatch();
        // Null when the zones fitted one voxel grid and were calculated together.
        public List<ProbeRoomRun> Rooms;
        public int RoomDuplicates;
        // Room by room only: stopped before every room was calculated and checked on the final set.
        public bool Interrupted;
        public double Seconds;
        // Set by a run of an open space, which has no zones, no voxel space and no layout: what it read and found instead.
        public ProbeOutdoorRun Outdoor;
        // A read of where the player can be alone (ProbeRun.PlayerSpace): the places where the player can be and their kinds, the rooms'
        // material; no probe, no check, nothing to take into the draft or to save as a report of probes.
        public bool SpaceOnly;
        // A calculation of rooms that went on to the open space around them (ProbeRun.Calculation): the open space's own result
        // and the rooms' as they came out. Its candidates, links, places and notes are both halves'; Outdoor stays null.
        public ProbeRunResult OpenSpace;
        public ProbeRunResult RoomsHalf;
        // Whether glass separated light in this run's checks; a draft measured against it goes by the same.
        public bool GlassIsolates = true;
        // The boxes of the calculation's volume in this run; null when the scene had none. A draft is measured within the same.
        public ProbeTurnedBox[] VolumeBoxes;
        // The whole set by the common measure (ProbeQuality), the one every way of placing the probes is compared by: the open
        // space's probes and the rooms' beside them, as Unity will tetrahedralize them, against the rooms' player places, the
        // open ground's and the objects lit by the probes. Null where no open space was measured (rooms alone, a read of where
        // the player can be, nothing seen in the region but colliders). QualityCheck: what it was measured against, for a
        // measure of another set of the same scene (the draft).
        public ProbeQualityReport Quality;
        public ProbeQualityCheck QualityCheck;
        // Of the rooms the run was to decide (ProbeRun.Calculation's `undecided`: rooms read from the scene's structure), whether the
        // player stands in each, by its own space analysis. One with no such place gave its probes up before the open space was
        // read: no room, the open space's. A room missing here was not analysed (its calculation failed or was stopped).
        public Dictionary<string, bool> Standing = new Dictionary<string, bool>();

        public List<(string room, ProbeTurnedBox box)> CompletedRoomBoxes(List<(string room, ProbeTurnedBox box)> requested)
        {
            if (Rooms == null)
                return requested;
            var completed = new HashSet<string>(Rooms.Where(room => room.Error == null).Select(room => room.Zone));
            return requested?.Where(room => completed.Contains(room.room)).ToList() ?? new List<(string room, ProbeTurnedBox box)>();
        }

        // The geometry around every probe of the result, to pick a surface or inspect a probe against; null when the rooms went one
        // at a time (only the last room's is kept) or the open space came after them (the rooms' capture alone): then the scene's.
        public ProbeGeometryIndex WholeGeometry => Rooms == null && OpenSpace == null ? Geometry : null;

        public IEnumerable<ProbeCandidate> Accepted => Candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted);

        // This result of rooms with the open space calculated after them: one result of both, each half kept as it came out.
        internal ProbeRunResult WithOpenSpace(ProbeRunResult openSpace)
        {
            var joined = (ProbeRunResult)MemberwiseClone();
            joined.Candidates = Candidates.Concat(openSpace.Candidates).ToList();
            joined.Edges = Edges.Concat(openSpace.Edges).ToList();
            joined.Layout = Layout.Joined(openSpace.Layout);
            joined.RoomsHalf = this;
            joined.OpenSpace = openSpace;
            // Measured at the end of the open space on the probes of both halves.
            joined.Quality = openSpace.Quality;
            joined.QualityCheck = openSpace.QualityCheck;
            if (openSpace.Quality != null)
            {
                joined.Layout.Points = InWholeSet(Layout.Points, openSpace.Quality).Concat(openSpace.Layout.Points).ToList();
                joined.Layout.CountPoints(new ProbeLayoutSettings().LeakThreshold);
            }
            return joined;
        }

        // The rooms' places as the whole set's measure found them. They were measured with the rooms' probes alone, before the open
        // space's stood beside them: a place at a doorway outside those is inside by now, and is nothing to look at. The measure
        // takes in every place of the player in the rooms, so one it names no fault at stands inside with no leak; an object's point
        // is measured otherwise there and stays. Copies: the rooms' own half keeps its points as they came out.
        private static IEnumerable<ProbeUsePoint> InWholeSet(IEnumerable<ProbeUsePoint> places, ProbeQualityReport quality)
        {
            // Two rooms may have a place at one point: each keeps its own.
            var faults = quality.Problems.Where(problem => !problem.receiver.IsObject).ToLookup(problem => problem.receiver.position, ExactVector3Comparer.Instance);
            return places.Select(place =>
            {
                if (place.name != null)
                    return place;
                var measured = new ProbeUsePoint { position = place.position, zone = place.zone, inside = true };
                foreach (var problem in faults[place.position].Where(problem => problem.receiver.zone == place.zone))
                    (measured.inside, measured.leak) = (problem.inside, problem.leak);
                return measured;
            });
        }
    }

    // One calculation of probes for some zones of a scene, from the scene read by its rules to the laid-out result. The owner
    // calls Advance on the main thread (from EditorApplication.update) until it returns false: the scene is read and Unity's
    // tetrahedra are asked for there, the space and candidates are worked out on a worker meanwhile. Zones that do not fit one
    // voxel grid together are calculated one at a time, each with its neighbours' probes as context, and put together; the
    // neighbours a room saw were their candidates, not their final probes, so the assembled set is laid out once more room by
    // room (pass 2) and measured on the final set (pass 3). Script reloads are held off while it runs.
    // A run made by Outdoor calculates the open space instead: the ground the player can stand on outside the rooms and the probes
    // over it where the light changes, read and reported the same way.
    internal sealed class ProbeRun : IDisposable
    {
        private readonly Scene _scene;
        // The rooms' rules, then the open space's when a calculation goes on to it.
        private ProbeSceneRules _rules;
        private readonly ProbeRunSettings _settings;
        private readonly string[] _zones;
        private readonly ProbeLayout.Tetrahedralizer _tetrahedralize;
        private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
        private readonly System.Diagnostics.Stopwatch _watch = new System.Diagnostics.Stopwatch();
        // Since Cancel was asked; and the worker part in flight, which the main thread's steps wait for.
        private readonly System.Diagnostics.Stopwatch _sinceCancel = new System.Diagnostics.Stopwatch();
        private Task _work;
        // Per-run observer for tests of the final measurement's execution thread.
        internal Action FinalRoomMeasured { get; set; }
        // An open-space run: its settings and the objects whose colliders make the region (none: the scene outside the rooms).
        private ProbeOutdoorSettings _outdoor;
        private Vector3[] _roomProbes = Array.Empty<Vector3>();

        // The rooms' probes less those at the centres of moving objects, of this run's rooms and of the draft's kept ones.
        internal static Vector3[] RoomsOwnProbes(Vector3[] roomProbes, ProbeOutdoorOptimizer.SpatialSet movingCentres, ProbeOutdoorOptimizer.SpatialSet atCentres) =>
            roomProbes.Where(probe => !movingCentres.Near(probe) && !atCentres.Near(probe)).ToArray();
        private Vector3[] _openingProbes = Array.Empty<Vector3>();
        // The rooms' player capsule centres (their layout's points that are no object's) and their fixed door leaves: every
        // step of the open space keeps the centres that pass from taking light through a wall. They keep the room calculation's
        // lattice and heights; they are not sampled again around the probes.
        private ProbeUsePoint[] _roomUsePoints = Array.Empty<ProbeUsePoint>();
        private string[] _roomDoorLeaves = Array.Empty<string>();
        private bool _oneStreet;
        // Written by the open space's worker, read once it is over.
        private ProbeAirField _air;
        // A read of where the player can be alone (PlayerSpace): it stops once the places are classified.
        private bool _spaceOnly;
        private Transform[] _within;
        private IEnumerator<string> _steps;
        private bool _locked;
        private bool _disposed;
        private bool _sceneChanged;

        // Reads are sliced and still refer to live Unity objects. Stop once the editor reports an input change.
        private void SceneChanged(ref ObjectChangeEventStream changes)
        {
            if (ProbeSceneChanges.Affects(ref changes, _scene))
                InvalidateScene();
            for (int i = 0; i < changes.length; i++)
            {
                if (changes.GetEventType(i) != ObjectChangeKind.ChangeAssetObjectProperties) continue;
                changes.GetChangeAssetObjectPropertiesEvent(i, out var changed);
                var asset = SessionIds.ToObject(changed.SessionId());
                // Temporary NavMeshData and other non-input objects are not a scene edit.
                if (asset == null || asset is Mesh || asset is Material || asset is Texture) InvalidateScene();
            }
        }

        private void SceneClosed(Scene scene)
        {
            if (scene == _scene) InvalidateScene();
        }

        // Project changes include reimported meshes/materials, which scene-object events do not cover.
        private void InvalidateScene()
        {
            if (Finished || _disposed) return;
            _sceneChanged = true;
            Cancel();
        }
        // Written by the worker too (stage names), read by the GUI.
        private volatile string _stage;

        // boxRooms: rooms given by boxes instead of an object of the scene (ProbeRoomFinder's, by their names; a room of any shape
        // by several boxes of its name): the geometry under no room is filed under the room whose box it stands in
        // (ProbeGeometrySnapshot.AssignAreas). They can be among zones, each as the box around its boxes.
        public ProbeRun(Scene scene, ProbeSceneRules rules, ProbeRunSettings settings, IEnumerable<string> zones, ProbeLayout.Tetrahedralizer tetrahedralize,
            IReadOnlyList<(string room, ProbeTurnedBox box)> boxRooms = null)
        {
            _scene = scene;
            // A copy: the rules as they were when the run was asked for. The rooms' keys join it with the first steps (TakeRules).
            _rules = rules.WithZoneKeys(null);
            _settings = settings.Copy();
            _zones = zones.ToArray();
            _tetrahedralize = tetrahedralize;
            _boxRooms = boxRooms?.ToList();
        }

        private readonly List<(string room, ProbeTurnedBox box)> _boxRooms;

        // What the rooms, their passes and the regions around them are read from, each read once for the rules in hand, in steps:
        // the rooms' own boxes by their keys, and the scene's objects (null while none are being read). An edit of the scene
        // meanwhile puts the result out of date (ProbeSceneChanges).
        private Dictionary<string, Bounds> _sceneZones;
        private ProbeSceneObjects _objects;

        // The rules the run goes by from here, with the scene's rooms by their keys: two buildings may each hold a room of one name.
        // What was read by the rules before goes.
        private IEnumerable<string> TakeRules(ProbeSceneRules rules)
        {
            List<Transform> rooms = null;
            foreach (string step in InSteps(ProbeZoneKeys.ZoneObjectsSteps(_scene, rules.WithZoneKeys(null), read => rooms = read), Due))
                yield return step;
            _rules = rules.WithZoneKeys(ProbeZoneKeys.Of(rooms));
            _sceneZones = null;
            _objects = null;
        }

        private IEnumerable<string> ReadSceneZones()
        {
            List<(Transform zone, Bounds bounds)> boxes = null;
            foreach (string step in InSteps(ProbeSceneCapture.ZoneBoxesSteps(_scene, _rules, read => boxes = read), Due))
                yield return step;
            _sceneZones = ProbeSceneCapture.Keyed(boxes, _rules);
        }

        private IEnumerable<string> ReadObjects() => InSteps(ProbeSceneObjects.ReadSteps(_scene, Due, read => _objects = read));

        // The rooms of the scene by their keys with their boxes (ReadSceneZones), the rooms given by a box among them (a scene's
        // room of the name first).
        private Dictionary<string, Bounds> SceneZones() => SceneZones(out _);

        // shapesOf: the boxes of each room given by boxes that was taken (none of the scene's rooms has its name).
        private Dictionary<string, Bounds> SceneZones(out Dictionary<string, List<ProbeTurnedBox>> shapesOf)
        {
            shapesOf = new Dictionary<string, List<ProbeTurnedBox>>();
            var zones = new Dictionary<string, Bounds>(_sceneZones);
            if (_boxRooms != null)
            {
                var around = new Dictionary<string, Bounds>();
                var shapes = new Dictionary<string, List<ProbeTurnedBox>>();
                foreach (var (room, box) in _boxRooms)
                {
                    if (around.TryGetValue(room, out var bounds))
                        bounds.Encapsulate(box.Bounds);
                    else
                        bounds = box.Bounds;
                    around[room] = bounds;
                    if (!shapes.TryGetValue(room, out var shape))
                        shapes[room] = shape = new List<ProbeTurnedBox>();
                    shape.Add(box);
                }
                // In the volume by the boxes of its shape, as the tab chose it (ProbeRoomFinder.Unnamed): an L-shaped room's
                // bounds may have their middle past an L-shaped volume.
                foreach (var pair in around)
                    if (!zones.ContainsKey(pair.Key) && (_rules.Areas == null || ProbeRoomFinder.MostlyWhere(shapes[pair.Key], _rules.Areas.InVolume)))
                    {
                        zones.Add(pair.Key, pair.Value);
                        shapesOf.Add(pair.Key, shapes[pair.Key]);
                    }
            }
            return zones;
        }

        // The open space of a scene instead of its rooms. within: the objects whose colliders make the region; none or null:
        // every collider outside the rooms. rooms: the probes of the rooms around (the draft's), measured with the open space's
        // as Unity will join them; null: none.
        // oneStreet: the run is of one street area the user picked (the rules hold it): its region, not the level's NavMesh.
        // openings: of the rooms' probes, those at an opening (OpeningPurpose); points in the rooms by them are checked too.
        // Where the player can be in the whole scene and nothing more: the open space read with the rules given (for the rooms found in the
        // geometry: no rooms named), the places the player can be, what covers them, their kinds and the walls between rooms. No
        // probe is placed or checked: its result is SpaceOnly, the rooms' material and never a placement to look at or take.
        public static ProbeRun PlayerSpace(Scene scene, ProbeSceneRules rules, ProbeOutdoorSettings settings)
        {
            var run = Outdoor(scene, rules, settings, Enumerable.Empty<Transform>(), null);
            run._spaceOnly = true;
            return run;
        }

        public static ProbeRun Outdoor(Scene scene, ProbeSceneRules rules, ProbeOutdoorSettings settings, IEnumerable<Transform> within,
            ProbeLayout.Tetrahedralizer tetrahedralize, IEnumerable<Vector3> rooms = null, bool oneStreet = false, IEnumerable<Vector3> openings = null,
            IEnumerable<Vector3> refused = null) =>
            // The result says of itself whether glass stops the light: as the open space was read, not as a room by default is.
            new ProbeRun(scene, rules, new ProbeRunSettings { GlassIsolates = settings.GlassIsolates }, Array.Empty<string>(), tetrahedralize)
            {
                _oneStreet = oneStreet,
                _outdoor = settings.Copy(),
                _within = within != null ? within.ToArray() : Array.Empty<Transform>(),
                _roomProbes = rooms != null ? rooms.Distinct().ToArray() : Array.Empty<Vector3>(),
                _openingProbes = openings != null ? openings.Distinct().ToArray() : Array.Empty<Vector3>(),
                _refusedRoomSpots = refused != null ? refused.ToArray() : Array.Empty<Vector3>(),
            };

        // The probes of rooms, then of the open space around them, as one run with one progress and one result
        // (ProbeRunResult.WithOpenSpace). The open space is checked with the rooms' new probes and `keptRooms` (the probes of the
        // rooms not calculated now, which stay), its ways into rooms by `keptOpenings` and the new ones at openings. No zones: the
        // open space alone (Outdoor). A new room probe within ProbeDraft.SameSpot of `refused` (where the draft will not take one: beside a
        // kept probe, where a moved one was generated or one was deleted) is not counted for the open space. `keptIfFailed`: by room,
        // the draft's probes that stay when that room's calculation fails (they join the open space's context then, those at an
        // opening its checks around the openings too). `neighbours`: by
        // room, the draft's kept probes; a new probe of a room not calculated within ProbeDraft.NeighbourReach of them is not taken.
        public static ProbeRun Calculation(Scene scene, ProbeSceneRules rules, ProbeRunSettings settings, IEnumerable<string> zones,
            ProbeSceneRules openSpaceRules, ProbeOutdoorSettings openSpace, IEnumerable<Transform> within, ProbeLayout.Tetrahedralizer tetrahedralize,
            IEnumerable<Vector3> keptRooms = null, IEnumerable<Vector3> keptOpenings = null, IReadOnlyList<(string room, ProbeTurnedBox box)> boxRooms = null,
            IEnumerable<Vector3> refused = null, IReadOnlyDictionary<string, List<(Vector3 position, bool opening)>> keptIfFailed = null,
            IReadOnlyDictionary<string, List<Vector3>> neighbours = null, IEnumerable<string> undecided = null, ProbeEnteredFloors entered = null)
        {
            var names = zones.ToArray();
            if (names.Length == 0)
            {
                // The open space alone refuses as it does after rooms: a centre where the draft will take none holds nothing up.
                return Outdoor(scene, openSpaceRules, openSpace, within, tetrahedralize, keptRooms, false, keptOpenings, refused);
            }
            return new ProbeRun(scene, rules, settings, names, tetrahedralize, boxRooms)
            {
                _openSpaceRules = openSpaceRules,
                _openSpaceAfter = openSpace.Copy(),
                _within = within != null ? within.ToArray() : Array.Empty<Transform>(),
                _keptRoomProbes = keptRooms != null ? keptRooms.ToArray() : Array.Empty<Vector3>(),
                _keptOpenings = keptOpenings != null ? keptOpenings.ToArray() : Array.Empty<Vector3>(),
                _refusedRoomSpots = refused != null ? refused.ToArray() : Array.Empty<Vector3>(),
                _keptIfFailed = keptIfFailed,
                _neighbours = neighbours,
                _undecided = undecided != null ? new HashSet<string>(undecided) : new HashSet<string>(),
                _entered = entered,
                _phaseSpan = RoomsShare,
            };
        }

        // The rooms whose being rooms this run decides, and what their space analyses said: a room is one if the player stands
        // somewhere under its free air (ProbeSpaceAnalysis.Zone.reachableCells, the room's own "nowhere to stand" note). Its
        // enclosed air taken as its volume (closedToPlayer: OpenClosedRooms marks that air reachable) is no place to stand. Written on
        // the workers, the first analysis of a room is the one kept (a second pass reads the same space). A room decided no room is
        // no room of the analysis from there on: unselected, as a neighbour is, before any probe is put or measured for it, so the
        // candidates, the layout, its measurements and the reference match never hold it.
        private HashSet<string> _undecided = new HashSet<string>();
        // The floors the player gets to, from the read of the scene's player space made before this run (the tab's Rooms from
        // the geometry): each room's walk starts only where he does. Null: no such read, a room's walk starts as it did.
        private ProbeEnteredFloors _entered;
        private readonly Dictionary<string, bool> _standing = new Dictionary<string, bool>();

        private void NoteStanding(ProbeSpaceAnalysis analysis)
        {
            if (_undecided.Count == 0)
                return;
            lock (_standing)
            {
                foreach (var zone in analysis.Zones.Where(zone => zone.selected && _undecided.Contains(zone.name)))
                {
                    if (!_standing.TryGetValue(zone.name, out bool stands))
                    {
                        stands = zone.reachableCells > 0 && !zone.closedToPlayer;
                        _standing.Add(zone.name, stands);
                    }
                    if (!stands)
                        zone.selected = false;
                }
            }
        }

        // Whether this run decided the room is none: the player stands nowhere in it.
        private bool NobodyStandsIn(string zone)
        {
            lock (_standing)
                return _standing.TryGetValue(zone, out bool stands) && !stands;
        }

        internal const string NobodyStandsReason = "the player stands nowhere in this room: no room, its place is the open space's";

        // The rooms the player stands nowhere in are no rooms: they got no probes, and the open space read next takes their boxes
        // (OpenWithoutRoomProbes reopens a calculated room's box with no probe of its own).
        private void LeaveRoomsNobodyStandsIn(ProbeRunResult rooms)
        {
            if (_undecided.Count == 0 || rooms == null)
                return;
            Dictionary<string, bool> standing;
            lock (_standing)
                standing = new Dictionary<string, bool>(_standing);
            // A room whose calculation failed after its analysis has no decision: the next calculation takes it again.
            if (rooms.Rooms != null)
                foreach (var failed in rooms.Rooms.Where(room => room.Error != null))
                    standing.Remove(failed.Zone);
            rooms.Standing = standing;
            var left = new HashSet<string>(standing.Where(pair => !pair.Value).Select(pair => pair.Key));
            if (left.Count == 0)
                return;
            // Their probes were never put: each was left out of its analysis as soon as it was read (NoteStanding).
            rooms.Layout?.Notes.Add($"Read from the scene's structure, the player stands nowhere in them, so they are no rooms and the open space "
                + $"takes their places: {string.Join(", ", left.OrderBy(name => name, StringComparer.Ordinal))}.");
            // Their boxes are no interiors of the open space read next, as at a later calculation that leaves them unticked.
            if (_openSpaceRules != null)
            {
                var areas = _openSpaceRules.Areas?.Copy() ?? new ProbeAreaScope();
                areas.OpenRooms.UnionWith(_rules.ZoneKeys.Zones.Where(zone => zone != null && left.Contains(_rules.ZoneKeys[zone])));
                _openSpaceRules = _openSpaceRules.WithAreas(areas);
            }
        }

        // The open space after the rooms: its rules and settings, the probes of rooms kept as they are.
        private ProbeSceneRules _openSpaceRules;
        private ProbeOutdoorSettings _openSpaceAfter;
        private Vector3[] _keptRoomProbes = Array.Empty<Vector3>();
        private Vector3[] _keptOpenings = Array.Empty<Vector3>();
        private Vector3[] _refusedRoomSpots = Array.Empty<Vector3>();

        // Rooms alone refuse as a calculation with the open space does: where the draft will take no new probe (ProbeDraft.BesideRooms'
        // `refused`), a moving object's centre exempts none of its object's points from the layout's checks.
        public ProbeRun Refusing(IEnumerable<Vector3> refused)
        {
            _refusedRoomSpots = refused != null ? refused.ToArray() : Array.Empty<Vector3>();
            return this;
        }
        private IReadOnlyDictionary<string, List<(Vector3 position, bool opening)>> _keptIfFailed;
        private IReadOnlyDictionary<string, List<Vector3>> _neighbours;
        // The rooms' new probes the open space stands beside, and the places among them the draft keeps a probe of its own at:
        // the final pass over the whole set may merge or move the first, never a probe at one of the second.
        private List<ProbeCandidate> _roomCandidates = new List<ProbeCandidate>();
        private HashSet<Vector3> _roomStays = new HashSet<Vector3>();
        // Of a calculation of rooms and the open space, the rooms' share of the progress (on Level_Plan about 380 s of 440).
        internal const float RoomsShare = .85f;
        private float _phaseBase, _phaseSpan = 1f;
        private bool _openSpacePhase;

        // A room's probe at an opening: a window's or a door's jambs, on the room's side or the outer face.
        internal static bool OpeningPurpose(ProbeCandidatePurpose purpose) =>
            purpose == ProbeCandidatePurpose.PortalLow || purpose == ProbeCandidatePurpose.PortalHigh
            || purpose == ProbeCandidatePurpose.WindowLow || purpose == ProbeCandidatePurpose.WindowHigh
            || purpose == ProbeCandidatePurpose.WindowOutsideLow || purpose == ProbeCandidatePurpose.WindowOutsideHigh;

        // Null once the run is over, whatever the worker wrote last.
        public string Stage => Finished ? null : _stage;
        // Which room of how many, while the rooms go one at a time.
        public string Room { get; private set; }
        // How far the whole run has got, 0 to 1: the share of the rooms done (a room-by-room run: each room alone, then each again
        // against the assembled set, then a quick final check) plus the share of the stage the current room is at. Never goes back.
        public float Progress
        {
            get
            {
                float now = _phaseBase + _phaseSpan * Mathf.Clamp01(_passBase + _passSpan * StageShare(_stage, _outdoor != null));
                if (now > _shown)
                    _shown = now;
                return _shown;
            }
        }
        private float _passBase, _passSpan = 1f, _shown;

        // A room-by-room run starts room `room` of `rooms` in pass `pass`.
        private void SetPass(int pass, int room, int rooms)
        {
            _passBase = PassProgress(pass, room, rooms);
            _passSpan = PassProgress(pass, room + 1, rooms) - _passBase;
        }

        // How far into one calculation a stage is: the stages run in this order, the space analysis and the layout's passes
        // taking most of the time. Each table: the stage's first words and its share.
        // The first entry that fits counts: the triangles' stage begins with the word every read does, and stands before them.
        internal const string TrianglesStage = "reading the triangles";
        private const string ReadingStage = "reading";
        private static readonly (string stage, float share)[] RoomStages =
        {
            (TrianglesStage, .05f), (ReadingStage, .02f), ("the room's triangles", .05f), ("space", .15f), ("the room's space", .15f),
            ("candidates", .45f), (ProbeLayout.UsePointsStage, .5f), ("coverage and leaks", .6f), ("Final check", .95f),
        };
        private static readonly (string stage, float share)[] OpenSpaceStages =
        {
            (TrianglesStage, .25f), (ReadingStage, .02f), ("a NavMesh", .1f), ("the ground", .35f), ("what is overhead", .55f), ("the sun's shadow", .6f), ("the kinds", .65f), ("probes where", .7f), (ProbeOutdoorOptimizer.PlacesStage, .75f), ("measuring the light", .75f), ("laying the shell", .76f), ("checking", .78f), ("adding probes", .82f), ("taking out", .88f), ("links", .9f),
        };

        internal static float StageShare(string stage, bool openSpace)
        {
            if (string.IsNullOrEmpty(stage))
                return 0f;
            foreach (var (start, share) in openSpace ? OpenSpaceStages : RoomStages)
                if (stage.StartsWith(start, StringComparison.Ordinal))
                    return share;
            if (openSpace)
                return 0f;
            // "Coverage and isolation, pass N: …": the layout's passes, a few at most.
            if (stage.StartsWith("Coverage", StringComparison.Ordinal))
                return .55f + .05f * Mathf.Min(PassNumber(stage), 6);
            return .88f;
        }

        private static int PassNumber(string stage)
        {
            int at = stage.IndexOf("pass ", StringComparison.Ordinal);
            int number = 0;
            for (int i = at < 0 ? stage.Length : at + 5; i < stage.Length && char.IsDigit(stage[i]); i++)
                number = number * 10 + (stage[i] - '0');
            return number;
        }

        internal const float FirstPassShare = .7f, AssemblyShare = .2f;
        internal static float PassProgress(int pass, int room, int rooms)
        {
            float within = rooms > 0 ? Mathf.Clamp01((float)room / rooms) : 0f;
            switch (pass)
            {
                case 0: return within * FirstPassShare;
                case 1: return FirstPassShare + within * AssemblyShare;
                default: return FirstPassShare + AssemblyShare + within * (1f - FirstPassShare - AssemblyShare);
            }
        }
        public double Seconds => _watch.Elapsed.TotalSeconds;
        public bool Finished { get; private set; }
        public bool Cancelled { get; private set; }
        public string Error { get; private set; }
        // Set when the run finished; a room-by-room run that was stopped still gives what it had put together (Interrupted).
        public ProbeRunResult Result { get; private set; }

        // Why a calculation cannot start now, or null.
        public static string Blocked()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return "Not available in Play Mode.";
            if (EditorApplication.isCompiling) return "Scripts are compiling.";
            return Lightmapping.isRunning ? "A bake is running." : null;
        }

        // Whether one voxel grid over the zones stays within the cell limit: the grid turns to the walls, so its box can be up
        // to twice the region's.
        public static bool FitTogether(IReadOnlyDictionary<string, Bounds> zones, IEnumerable<string> names, ProbeRunSettings settings)
        {
            var known = names.Where(zones.ContainsKey).Select(name => zones[name]).ToList();
            if (known.Count == 0)
                return true;
            var region = known[0];
            foreach (var bounds in known)
                region.Encapsulate(bounds);
            region.Expand(settings.Margin * 2f);
            float cell = settings.Space.CellSize;
            double cells = 2.0 * (region.size.x / cell) * (region.size.y / cell) * (region.size.z / cell);
            return cells <= settings.Space.MaxCells;
        }

        public void Cancel()
        {
            if (_disposed)
                return;
            _sinceCancel.Start();
            _cancel.Cancel();
        }

        // The seconds since Cancel was asked (0 before it), and whether the run waits for its worker part: one that has not
        // stopped long after a cancel is not waited for any more (Leave).
        public double SinceCancel => _sinceCancel.Elapsed.TotalSeconds;
        public bool Waiting => !Finished && InFlight(out _);

        // The run is over without its worker part, which did not stop: cancelled. The worker still running is handed out with
        // the source of the token it reads, for whoever keeps them until it has ended (script reloads have to wait for it);
        // false when none runs. Nothing is read from the worker afterwards.
        public bool Leave(out Task work, out CancellationTokenSource cancellation)
        {
            work = null;
            cancellation = null;
            if (_disposed)
                return false;
            // The workers in flight, taken before the cancel lets them end: the task handed out is never null.
            Task running = null;
            bool inFlight = !Finished && InFlight(out running);
            _disposed = true;
            _cancel.Cancel();
            if (!Finished)
                Cancelled = true;
            Finish();
            if (!inFlight)
            {
                _cancel.Dispose();
                return false;
            }
            work = running;
            cancellation = _cancel;
            return true;
        }

        // One short step on the main thread. False once the run is over: Result, Cancelled or Error say how.
        public bool Advance()
        {
            if (Finished)
                return false;
            try
            {
                if (_sceneChanged)
                {
                    // Do not resume an iterator that may read another live object. Workers own plain captured data.
                    if (InFlight(out _)) return true;
                    Result = null;
                    Error = "The scene or its assets changed during the calculation. Calculate again.";
                    Finish();
                    return false;
                }
                if (_steps == null)
                {
                    EditorApplication.LockReloadAssemblies();
                    _locked = true;
                    ObjectChangeEvents.changesPublished += SceneChanged;
                    EditorApplication.projectChanged += InvalidateScene;
                    UnityEditor.SceneManagement.EditorSceneManager.sceneClosed += SceneClosed;
                    _watch.Start();
                    ProbeTimings.Reset();
                    _steps = Steps().GetEnumerator();
                }
                _slice.Restart();
                CountStage(_stage);
                // The step's time is the stage's it was named before: by its end a worker it started may have named its own.
                string named = _stage;
                bool more;
                // The notes and the probes' reasons go into the report as they are written here: in one way on every computer.
                using (UiNumber.Invariant())
                    more = _steps.MoveNext();
                CountStage(named);
                if (more)
                {
                    if (_steps.Current != null)
                        _stage = _steps.Current;
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                Cancelled = true;
            }
            catch (ProbeSceneException exception)
            {
                Error = exception.Message;
                UvtLog.Warn("Light probes: " + exception.Message);
            }
            catch (Exception exception)
            {
                Error = exception.Message;
                UvtLog.Error("Light probes: " + exception);
            }
            Finish();
            return false;
        }

        // Where the time of a run goes, by the stage it was at: a stage is named before its work, so a step's time is the stage's
        // that stood when it began, and the time since the last step the one's that stands now, a worker's wait included. Figures
        // in a stage's name (a round, a room) do not split it.
        private readonly Dictionary<string, double> _stageSeconds = new Dictionary<string, double>();
        private double _stageSince;

        private void CountStage(string stage)
        {
            double now = _watch.Elapsed.TotalSeconds;
            if (stage != null)
            {
                string key = StageKey(stage);
                _stageSeconds.TryGetValue(key, out double seconds);
                _stageSeconds[key] = seconds + now - _stageSince;
            }
            _stageSince = now;
        }

        internal static string StageKey(string stage)
        {
            var key = new System.Text.StringBuilder(stage.Length);
            bool digits = false;
            foreach (char c in stage)
            {
                bool digit = char.IsDigit(c);
                if (!digit)
                    key.Append(c);
                else if (!digits)
                    key.Append('#');
                digits = digit;
            }
            return key.ToString();
        }

        // The stages so far as a note, longest first, and the phases of the layout with them (ProbeTimings); both start again.
        private List<string> TakeTimeNotes(string of)
        {
            CountStage(_stage);
            var notes = new List<string>();
            if (_stageSeconds.Count > 0)
                notes.Add(StageNote(of, _stageSeconds));
            _stageSeconds.Clear();
            string phases = ProbeTimings.Note();
            if (phases != null)
                notes.Add(phases);
            ProbeTimings.Reset();
            return notes;
        }

        internal const int StagesNamed = 16;

        internal static string StageNote(string of, IReadOnlyDictionary<string, double> seconds)
        {
            var order = seconds.OrderByDescending(stage => stage.Value).ThenBy(stage => stage.Key, StringComparer.Ordinal).ToList();
            string rest = order.Count > StagesNamed ? $", the other {order.Count - StagesNamed} stages {UiNumber.Of(order.Skip(StagesNamed).Sum(stage => stage.Value), "0.0")} s" : "";
            return $"Time by stage, {of} (a worker's wait is the stage's it works at): "
                + string.Join(", ", order.Take(StagesNamed).Select(stage => $"{stage.Key} {UiNumber.Of(stage.Value, "0.0")} s")) + rest + ".";
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _cancel.Cancel();
            if (!Finished) Cancelled = true;
            // Direct Dispose is used by callers without the tab's EndRun/Leave handoff too.
            // Acquire the replacement reload lock before Finish gives this run's lock back.
            bool left = InFlight(out var running);
            if (left) UiJob.LeaveBehind("Light probes", _stage ?? "the calculation", running, _cancel);
            try { Finish(); }
            finally { if (!left) _cancel.Dispose(); }
        }

        private void Finish()
        {
            if (Finished)
                return;
            Finished = true;
            _watch.Stop();
            // The stage the run ended in, a worker's wait included, is counted before it is forgotten.
            CountStage(_stage);
            _stage = null;
            Room = null;
            ObjectChangeEvents.changesPublished -= SceneChanged;
            EditorApplication.projectChanged -= InvalidateScene;
            UnityEditor.SceneManagement.EditorSceneManager.sceneClosed -= SceneClosed;
            try { _steps?.Dispose(); }
            finally
            {
                _steps = null;
                _objects = null;
                if (_locked) EditorApplication.UnlockReloadAssemblies();
                _locked = false;
            }
            if (_sceneChanged) Result = null;
            // Stopped in the open space after the rooms: the rooms' result stands, cut short.
            if (_openSpacePhase && Result != null && Result.OpenSpace == null)
            {
                Result.Interrupted = true;
                Result.Layout.Notes.Add(Cancelled ? "Open space: not calculated, the calculation was cancelled in it; the rooms' probes are complete."
                    : $"Open space: not calculated, {Error ?? "stopped"}; the rooms' probes are complete.");
            }
            if (Result != null)
            {
                Result.Seconds = _watch.Elapsed.TotalSeconds;
                Result.GlassIsolates = _settings.GlassIsolates;
                Result.VolumeBoxes = CandidateSettings().VolumeBoxes;
                // Of the half the run ended in: the report prints each half's notes, the tab the joined ones.
                var timings = TakeTimeNotes(_openSpacePhase || _outdoor != null ? "the open space" : "the rooms");
                Result.Layout?.Notes.AddRange(timings);
                if (Result.OpenSpace?.Layout != null && !ReferenceEquals(Result.OpenSpace.Layout, Result.Layout))
                    Result.OpenSpace.Layout.Notes.AddRange(timings);
            }
        }

        private IEnumerable<string> Steps()
        {
            yield return "reading the scene's rooms";
            foreach (string step in TakeRules(_rules))
                yield return step;
            foreach (string step in OwnSteps())
                yield return step;
            LeaveRoomsNobodyStandsIn(Result);
            if (_openSpaceAfter == null)
                yield break;
            // The rooms are done: the open space around them, checked with their probes as Unity will join them. In its phase from
            // here, so a Cancel at this point leaves the rooms' result marked as cut short too.
            // The rooms' time is said before the phase changes: a Cancel right here must not call it the open space's.
            var rooms = Result;
            rooms.Seconds = _watch.Elapsed.TotalSeconds;
            rooms.Layout?.Notes.AddRange(TakeTimeNotes("the rooms"));
            _openSpacePhase = true;
            _cancel.Token.ThrowIfCancellationRequested();
            Room = null;
            _phaseBase = RoomsShare;
            _phaseSpan = 1f - RoomsShare;
            _passBase = 0f;
            _passSpan = 1f;
            yield return "reading the open space";
            foreach (string step in TakeRules(_openSpaceRules))
                yield return step;
            // As the draft will take them: a new probe where it takes none is not beside the open space.
            var refused = new ProbeOutdoorOptimizer.SpatialSet(_refusedRoomSpots, ProbeDraft.SameSpot);
            var accepted = rooms.Accepted.Where(candidate => !refused.Near(candidate.position) && !NeighbourKeeps(candidate)).ToList();
            _outdoor = _openSpaceAfter;
            _openSpaceAfter = null;
            // A room whose calculation failed keeps its probes in the draft: the open space stands beside them, and its checks around
            // that room's openings stand by those at an opening (Codex, PR 880).
            var failed = rooms.Rooms == null || _keptIfFailed == null ? new List<(Vector3 position, bool opening)>()
                : rooms.Rooms.Where(room => room.Error != null && _keptIfFailed.ContainsKey(room.Zone)).SelectMany(room => _keptIfFailed[room.Zone]).ToList();
            _roomProbes = _keptRoomProbes.Concat(failed.Select(probe => probe.position)).Concat(accepted.Select(candidate => candidate.position))
                .Distinct().ToArray();
            _roomCandidates = accepted;
            _roomStays = new HashSet<Vector3>(_keptRoomProbes.Concat(failed.Select(probe => probe.position)));
            _openingProbes = _keptOpenings.Concat(failed.Where(probe => probe.opening).Select(probe => probe.position))
                .Concat(accepted.Where(candidate => OpeningPurpose(candidate.purpose)).Select(candidate => candidate.position)).Distinct().ToArray();
            (_roomUsePoints, _roomDoorLeaves) = RoomGuards(rooms);
            foreach (string step in OutdoorSteps())
                yield return step;
            var openSpace = Result;
            openSpace.Seconds = _watch.Elapsed.TotalSeconds - rooms.Seconds;
            Result = rooms.WithOpenSpace(openSpace);
        }

        // Successful rooms use the final report's lattice. A room that failed after reading its player points still keeps
        // its old probes in the draft, so those points and its fixed door leaves must guard the open space too. The failed
        // layout's incomplete measurements never enter the successful rooms' report or become a new probe result.
        internal static (ProbeUsePoint[] points, string[] doorLeaves) RoomGuards(ProbeRunResult rooms)
        {
            var layouts = new List<ProbeLayoutReport> { rooms.Layout };
            if (rooms.Rooms != null)
                layouts.AddRange(rooms.Rooms.Where(room => room.Error != null && room.Layout != null).Select(room => room.Layout));
            var points = layouts.SelectMany(layout => layout.Points).Where(point => point.name == null)
                .Select(point => new ProbeUsePoint { position = point.position, zone = point.zone }).ToArray();
            var leaves = layouts.SelectMany(layout => layout.DoorLeaves).Distinct().ToArray();
            return (points, leaves);
        }

        // Whether the draft keeps out a new probe at the far side of an opening, in a room not calculated now: that room's own probe
        // stands within ProbeDraft.NeighbourReach (as ProbeDraft.TakeResult judges it).
        private bool NeighbourKeeps(ProbeCandidate candidate)
        {
            if (_neighbours == null || candidate.zone == null || ProbeCandidateGenerator.IsOutside(candidate.purpose)
                || Array.IndexOf(_zones, candidate.zone) >= 0 || !_neighbours.TryGetValue(candidate.zone, out var own))
                return false;
            const float reach = ProbeDraft.NeighbourReach * ProbeDraft.NeighbourReach;
            return own.Any(probe => (probe - candidate.position).sqrMagnitude < reach);
        }

        private IEnumerable<string> OwnSteps()
        {
            if (_outdoor != null)
            {
                foreach (string step in OutdoorSteps())
                    yield return step;
                yield break;
            }
            foreach (string step in ReadSceneZones())
                yield return step;
            foreach (string step in ReadObjects())
                yield return step;
            foreach (string step in FileCentres())
                yield return step;
            if (_zones.Length > 1 && !FitTogether(SceneZones(), _zones, _settings))
            {
                foreach (string step in RoomByRoom())
                    yield return step;
                yield break;
            }

            // The size check above is an estimate; the grid itself has the last word. Several zones it refuses go one at a time.
            var run = new ZoneRun();
            Exception failure = null;
            foreach (string step in Guarded(Calculate(_zones, run), exception => failure = exception))
                yield return step;
            // Cancelled or failed with a check of the layout on its worker: the run ends once it has, as room by room (Drain).
            if (failure != null)
                foreach (string step in Drain())
                    yield return step;
            if (failure is ProbeGridTooLargeException && _zones.Length > 1)
            {
                foreach (string step in RoomByRoom())
                    yield return step;
                yield break;
            }
            if (failure != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            Result = run.ToResult(_scene.path, _zones);
            NoteCoarseCells(Result.Layout, _zones);
            AddRoomCentres(Result.Candidates, Result.Layout);
        }

        // The objects the probes light (ProbeQuality.LitObjects), read once a run, in steps before the first who asks for them:
        // by the rules in force there, the rooms' or the open space's.
        private ProbeQuality.LitObjects _litObjects;
        private IEnumerable<string> ReadLitObjects() => _litObjects != null ? Array.Empty<string>()
            : InSteps(ProbeQuality.LitObjectSteps(_scene, _rules, Due, read => _litObjects = read));

        // A room's objects lit by the probes, read and filed under it: into its layout's room.
        private IEnumerable<string> ReadRoomObjects(ProbeLayout.Room room, IReadOnlyList<ProbeGeometrySource> sources)
        {
            foreach (string step in ReadLitObjects())
                yield return step;
            foreach (string step in OnWorker(() => RoomReceivers(room.Space, sources), objects => room.Objects = objects))
                yield return step;
        }

        // The objects lit by the probes over a room calculation's selected zones, with their own sources in that calculation's
        // list: the layout serves them as use points (ProbeLayout.Steps). After ReadLitObjects; pure, on a worker.
        private List<ProbeReceiver> RoomReceivers(ProbeSpaceAnalysis space, IReadOnlyList<ProbeGeometrySource> sources)
        {
            var zones = space.Zones.Where(zone => zone.selected).ToList();
            if (zones.Count == 0)
                return null;
            var box = zones[0].bounds;
            foreach (var zone in zones.Skip(1))
                box.Encapsulate(zone.bounds);
            var receivers = ProbeQuality.ObjectReceivers(_litObjects.Points, new ProbeBox(box.min, box.max), sources, _litObjects.LodSiblings);
            // A moving object with a probe at its centre takes that probe's light where it is sampled: no repair of the layout is
            // spent on it (the probe joins the result after the layout, AddRoomCentres).
            // Only the object's own points: one of another object near the centre, behind a thin wall, keeps its checks.
            // Not a centre the draft refuses (the user deleted the probe there): it never reaches the draft, so its object keeps
            // its checks.
            var refused = new ProbeOutdoorOptimizer.SpatialSet(_refusedRoomSpots, ProbeDraft.SameSpot);
            var own = _filedCentres.Where(filed => !filed.centre.side && !refused.Near(filed.centre.position)).Select(filed => filed.centre).ToList();
            if (own.Count == 0)
                return receivers;
            return receivers.Where(receiver => !own.Any(centre => ProbeMovingCentres.Serves(centre, receiver.position))).ToList();
        }

        // The moving objects' probes of the rooms calculated (ProbeMovingCentres), each with the rooms whose box holds it in the
        // order calculated, read once a run before its rooms. One outside the calculation's volume or in no room calculated is
        // not the rooms': the volume ends the rooms' probes as it ends the open space's.
        private readonly List<(ProbeMovingCentre centre, string[] zones)> _filedCentres = new List<(ProbeMovingCentre centre, string[] zones)>();

        private IEnumerable<string> FileCentres()
        {
            var centres = new List<ProbeMovingCentre>();
            foreach (string step in InSteps(ProbeMovingCentres.FindSteps(_scene, _rules, _settings.MinSpacing, null, Due, centres)))
                yield return step;
            if (centres.Count == 0)
                yield break;
            var zones = SceneZones();
            // A room given by boxes holds what is in its shape, not in the box around it.
            bool Holds(string name, Vector3 point) => _boxRooms != null && !_sceneZones.ContainsKey(name)
                ? _boxRooms.Any(shape => shape.room == name && shape.box.Contains(point))
                : zones.TryGetValue(name, out var box) && box.Contains(point);
            foreach (var centre in centres)
            {
                if (_rules.Areas != null && !_rules.Areas.InVolume(centre.position))
                    continue;
                var holding = _zones.Where(name => Holds(name, centre.position)).ToArray();
                if (holding.Length > 0)
                    _filedCentres.Add((centre, holding));
            }
        }

        // The room a filed centre's probe is under: the first of the rooms holding it that is a room. Where boxes overlap, a room
        // decided none passes it to the next: that room's box keeps the centre out of the open space, so it is that room's.
        // Null when every room holding it was decided none: the open space takes their boxes, and the centre with them.
        private string OwnerOf(string[] zones) => zones.FirstOrDefault(zone => !NobodyStandsIn(zone));

        // Where a moving object's probe stands inside its model on purpose (its centre): the whole set's measure does not count
        // these as probes in colliders.
        private const float KeptCentreNear = .01f;
        private readonly HashSet<Vector3> _insideOnPurpose = new HashSet<Vector3>(ExactVector3Comparer.Instance);

        // The moving objects' probes of the rooms calculated (ProbeMovingCentres): the centre of an object that is not baked (a
        // door on its network, a breakable pane, a crate), the sides of a leaf that takes part in the bake. Each filed under the
        // first of the rooms whose box holds it that is a room (OwnerOf). Added to the result as they are: no check moves or removes them.
        private void AddRoomCentres(List<ProbeCandidate> candidates, ProbeLayoutReport layout)
        {
            if (candidates == null || layout == null)
                return;
            // Not those only rooms decided none hold: the open space read next holds their boxes, and the centres with them.
            var filed = _filedCentres.Select(entry => (entry.centre, zone: OwnerOf(entry.zones))).Where(entry => entry.zone != null).ToList();
            foreach (var (centre, zone) in filed)
            {
                candidates.Add(ProbeMovingCentres.Candidate(centre, zone));
                if (!centre.side)
                    _insideOnPurpose.Add(centre.position);
            }
            if (filed.Count > 0)
                layout.Notes.Add(MovingNote(filed.Select(entry => entry.centre).ToList(), "kept whatever the checks say."));
        }

        // What the moving objects' probes are: at the centres of their renderers that are not baked, or at the sides of their
        // leaves that take part in the bake.
        private static string SkippedCollidersNote(int skipped)
            => $"Colliders of a kind that is not read (Unity Terrain, wheel): {skipped}. The ground of a Terrain is not read yet and has no probes: add a mesh or box "
                + "collider over it, or place those probes by hand.";

        internal static string MovingNote(List<ProbeMovingCentre> centres, string kept)
        {
            int sides = centres.Count(centre => centre.side);
            string note = $"Moving objects: {centres.Count - sides} probes at the centres of their renderers that are not baked (network doors, breakable panes, crates)";
            if (sides > 0)
                note += $", {sides} at the sides of their leaves that take part in the bake (Contribute GI: a probe at the centre would be in the leaf's shade)";
            return note + ", " + kept;
        }

        // What an open space is worked out from, read of the scene before its worker starts (ReadOpenSpace).
        private sealed class OpenSpaceRead
        {
            public ProbeOutdoorScope Scope;
            public ProbeGeometrySnapshot Snapshot;
            public ProbeColliderCapture.Result Colliders;
            // The NavMesh over the region, with the level's unwalkable part after its walkable triangles.
            public List<ProbeTriangle> NavMesh;
            public int WalkableTriangles;
            // A NavMesh was built from the colliders for lack of the level's, and the pieces of it left out as no ground.
            public bool Built;
            public int DroppedPieces;
            public readonly List<ProbeMovingCentre> Centres = new List<ProbeMovingCentre>();
        }

        // The scene read for the open space: a whole level most often, its NavMesh, its colliders twice, its renderers and its
        // moving objects, so each is read in steps of the update's slice, and what needs no Unity object (triangles made of what
        // was read, triangles filtered) goes to a worker.
        private IEnumerable<string> ReadOpenSpace(ProbeOutdoorSettings settings, OpenSpaceRead read)
        {
            var token = _cancel.Token;
            string levelSource = null;
            List<ProbeTriangle> level = new List<ProbeTriangle>(), unwalkable = new List<ProbeTriangle>();
            // The read of the level's NavMesh sees the token itself, its worker first: it is gone through to its end.
            if (_within.Length == 0 && !_oneStreet)
                using (var steps = ProbeNavMeshCapture.LevelSteps(_scene, level, unwalkable, named => levelSource = named, Due, token))
                    while (steps.MoveNext())
                        yield return null;
            foreach (string step in InSteps(ProbeOutdoorScope.ReadSteps(_scene, _rules, _within, settings, (level, levelSource), Due, scope => read.Scope = scope)))
                yield return step;
            var region = read.Scope.Region;
            foreach (string step in ReadObjects())
                yield return step;
            // What stands towards the sun past the region throws its shadow in: the geometry is read that far further.
            foreach (string step in InSteps(ProbeSceneCapture.CaptureSteps(_objects, CaptureRegion(region, settings), _rules, 0f, Due, taken => read.Snapshot = taken)))
                yield return step;
            Func<CancellationToken, ProbeColliderCapture.Result> triangles = null;
            foreach (string step in InSteps(ProbeColliderCapture.Steps(_objects, region, ProbeSceneCapture.ReferenceRoot(_scene, _rules), _rules.playerLayer,
                         _rules.Areas, Due, half => triangles = half)))
                yield return step;
            _objects = null;
            var regionBox = new ProbeBox(region.min, region.max);
            // Unity's own triangulation where the level's NavMesh was not read or is none.
            var baked = level.Count > 0 ? default : ProbeNavMeshCapture.Triangulate();
            List<ProbeTriangle> closed = null;
            foreach (string step in OnWorker(() => (colliders: triangles(token),
                         walked: level.Count > 0 ? level.Where(triangle => triangle.Bounds.Intersects(regionBox)).ToList() : ProbeNavMeshCapture.FromTriangulation(baked, region),
                         closed: unwalkable.Where(triangle => triangle.Bounds.Intersects(regionBox)).ToList()),
                         made => (read.Colliders, read.NavMesh, closed) = made))
                yield return step;
            if (read.Colliders.Triangles.Length == 0)
                throw new ProbeSceneException("The ground here is a Unity Terrain, or another kind of collider that is not read yet. Add a mesh or box "
                    + "collider over it, or place these probes by hand.");
            if (read.NavMesh.Count == 0 && settings.BuildNavMesh && ProbeNavMeshCapture.Available)
            {
                yield return "a NavMesh for the player from the colliders";
                foreach (string step in BuildNavMesh(settings, region, read))
                    yield return step;
            }
            read.WalkableTriangles = read.NavMesh.Count;
            // The level NavMesh's unwalkable part goes along: the walk over the colliders is not let into it.
            read.NavMesh.AddRange(closed);
            if (_spaceOnly)
                yield break;
            foreach (string step in InSteps(ProbeMovingCentres.FindSteps(_scene, _rules, _settings?.MinSpacing ?? new ProbeCandidateSettings().MinSpacing, null, Due, read.Centres)))
                yield return step;
        }

        // Whether a run builds the walking's NavMesh through Unity's asynchronous update, on its job threads: a driver that gives
        // the editor no frames between the steps (a test's loop) never sees that one end, and turns this off for the same update
        // made in one call.
        internal static bool NavMeshInSteps { get; set; } = true;

        // The player's NavMesh of the region from the colliders that stop them, into read: Unity builds it, what of it is ground
        // is told apart on a worker. A build given up is cancelled and its data destroyed.
        private IEnumerable<string> BuildNavMesh(ProbeOutdoorSettings settings, Bounds region, OpenSpaceRead read)
        {
            using (var build = new ProbeNavMeshBuild(_scene, region, _rules, ProbeNavMeshCapture.AgentFor(settings), null, null, NavMeshInSteps))
            {
                foreach (string step in InSteps(build.Run(Due)))
                    yield return step;
                if (!build.Built)
                    yield break;
                ProbeNavMeshTriangulation before = build.Before, after = build.After;
                var token = _cancel.Token;
                foreach (string step in OnWorker(() =>
                         {
                             var ground = ProbeNavMeshCapture.KeepGround(ProbeNavMeshCapture.Added(before, after, region), settings.GroundShare, out int dropped,
                                 settings.MaxRaisedFloor, token);
                             return (ground, dropped);
                         }, kept => (read.NavMesh, read.DroppedPieces) = kept))
                    yield return step;
                read.Built = read.NavMesh.Count > 0;
            }
        }

        // The open space: the scene is read here, the ground and the probes are worked out on a worker, the links between the
        // probes come from Unity's tetrahedra. The lighting check needs render geometry; collider clearance always runs.
        private IEnumerable<string> OutdoorSteps()
        {
            yield return "reading the open space";
            var settings = _outdoor.Copy();
            string sun = Sun(_scene, settings, _rules);
            var gathered = new OpenSpaceRead();
            foreach (string step in ReadOpenSpace(settings, gathered))
                yield return step;
            var scope = gathered.Scope;
            var snapshot = gathered.Snapshot;
            var colliders = gathered.Colliders;
            var navMesh = gathered.NavMesh;
            var everyCentre = gathered.Centres;
            var region = new ProbeBox(scope.Region.min, scope.Region.max);
            // The moving objects over the region and in no room's box: theirs are the open space's; fixed, as the rooms' probes.
            // The centres among the rooms' probes kept from the draft (rooms not calculated now) stand in their objects on
            // purpose as well: the whole set's measure counts them as the draft's own measure does.
            // (A probe is the centre by its place, to a centimetre: the draft's file rounds a position.)
            var atCentres = new ProbeOutdoorOptimizer.SpatialSet(everyCentre.Where(centre => !centre.side).Select(centre => centre.position), KeptCentreNear);
            _insideOnPurpose.UnionWith(_roomProbes.Where(atCentres.Near));
            // As the rooms' centres: one where the draft will take none (deleted there, or moved from there) holds nothing up.
            var refusedSpots = new ProbeOutdoorOptimizer.SpatialSet(_refusedRoomSpots, ProbeDraft.SameSpot);
            var centres = everyCentre
                .Where(centre => !refusedSpots.Near(centre.position) && region.ContainsXZ(centre.position) && (_rules.Areas == null || _rules.Areas.InVolume(centre.position)) && !scope.Interiors.Any(box => box.Contains(centre.position))).ToList();
            _insideOnPurpose.UnionWith(centres.Where(centre => !centre.side).Select(centre => centre.position));
            var fixedProbes = _roomProbes.Concat(centres.Select(centre => centre.position)).Distinct().ToArray();
            // The boxes of the rooms calculated before the open space in this run: what their calculation left is the open space's.
            // A room given by boxes by the boxes of its shape, not their bounds: an L-shaped room round a room not calculated
            // leaves that room's places closed.
            var calculated = new List<ProbeTurnedBox>();
            if (_zones.Length > 0)
            {
                foreach (string step in ReadSceneZones())
                    yield return step;
                var sceneZones = SceneZones(out var shapesOf);
                calculated.AddRange(_zones.Where(sceneZones.ContainsKey)
                    .SelectMany(name => shapesOf.TryGetValue(name, out var shape) ? shape : new List<ProbeTurnedBox> { sceneZones[name] }));
            }
            // What a room's calculation put: a moving object's centre stands in a room whatever the calculation did there, and
            // is no sign that the room has its probes (Level_Plan's FairStall, 2026-12-17: a stall with no probe of its own
            // but its shutter's centre, so its inside was nobody's).
            var movingCentres = new ProbeOutdoorOptimizer.SpatialSet(
                (_roomCandidates ?? new List<ProbeCandidate>()).Where(candidate => candidate.purpose == ProbeCandidatePurpose.MovingCentre).Select(candidate => candidate.position), KeptCentreNear);
            var roomProbes = RoomsOwnProbes(_roomProbes, movingCentres, atCentres);
            var token = _cancel.Token;
            var work = Worker(() =>
            {
                _stage = TrianglesStage;
                var triangles = snapshot.BuildTriangles(token);
                // Only render geometry participates in the lighting check. Collider clearance runs in either case.
                var geometry = triangles.Length > 0 ? new ProbeGeometryIndex(triangles, token) : null;
                _stage = "the ground the player can stand on";
                var stops = new ProbeGeometryIndex(colliders.Triangles, token);
                var surface = ProbeOutdoorSurface.Build(stops, region, navMesh, scope.Interiors, settings, token, scope.Excluded, scope.Volume);
                surface.OpenWithoutRoomProbes(roomProbes, calculated, token);
                _stage = "what is overhead";
                surface.MarkCover(geometry, settings, token);
                // Only the check's rounds place their probes by the places' marks: the structure's air reads the sun itself.
                if (!_spaceOnly && !settings.StructurePlacement)
                {
                    _stage = "the sun's shadow";
                    surface.MarkSun(geometry, snapshot.Sources, settings, token);
                }
                _stage = "the kinds of places";
                surface.Classify(geometry, snapshot.Sources, settings, token);
                surface.MarkRoomWalls(stops, settings, token);
                if ((settings.AirLayers || settings.StructurePlacement) && !_spaceOnly)
                {
                    _stage = "the air in layers and its light";
                    _air = ProbeAirField.Build(surface, geometry, ProbeLayout.ShadowCasters(snapshot.Sources), settings, null, token);
                    surface.Notes.AddRange(_air.Notes);
                }
                if (_spaceOnly)
                    return (geometry: geometry, surface: surface, candidates: new List<ProbeCandidate>(), placed: default(ProbeOutdoorPlacement.Counts));
                if (settings.StructurePlacement)
                {
                    _stage = "probes at the vertices of the air's structure";
                    var structure = ProbeStructurePlacement.Place(_air, geometry, settings, settings.Structure, token);
                    surface.Notes.AddRange(structure.Notes);
                    return (geometry: geometry, surface: surface, candidates: structure.Candidates, placed: default(ProbeOutdoorPlacement.Counts));
                }
                _stage = "probes where the light changes";
                // Optimized: a sparse start (the rim and the open ground), the light's changes are found by the error.
                // Without geometry nothing is measured: the probes where the light changes stay.
                bool optimize = settings.Optimize && geometry != null;
                var start = optimize ? settings.Copy() : settings;
                if (optimize)
                    start.EdgeSpacing = 0f;
                var layout = new ProbeLayoutSettings { GlassIsolates = settings.GlassIsolates };
                var sources = snapshot.Sources;
                var candidates = ProbeOutdoorPlacement.Place(surface, geometry, start, token, out var placed,
                    source => source >= 0 && source < sources.Count && ProbeLayout.Separates(sources[source], layout),
                    ProbeLayout.ShadowCasters(sources), sources);
                return (geometry: geometry, surface: surface, candidates: candidates, placed: placed);
            }, token);
            _work = work;
            while (!work.IsCompleted)
                yield return null;
            var found = work.GetAwaiter().GetResult();
            if (_spaceOnly)
            {
                // A cancel after the worker ended: no read is handed over, no search for rooms follows it.
                token.ThrowIfCancellationRequested();
                var read = new ProbeLayoutReport();
                read.Notes.Add($"Player space: the open space of the box around {scope.From}, {UiNumber.Of(scope.Region.size.x, "0")} × {UiNumber.Of(scope.Region.size.z, "0")} m, read for its rooms. No probe placed.");
                read.Notes.AddRange(found.surface.Notes);
                if (colliders.Skipped > 0)
                    read.Notes.Add(SkippedCollidersNote(colliders.Skipped));
                Result = new ProbeRunResult
                {
                    // Only the places are kept: the geometry and the colliders, the scene's whole, are not held with the rooms.
                    ScenePath = _scene.path, Zones = _zones, Layout = read, SpaceOnly = true,
                    Outdoor = new ProbeOutdoorRun { Scope = scope, Surface = found.surface, Settings = settings, NavMeshTriangles = gathered.WalkableTriangles, NavMeshBuilt = gathered.Built },
                };
                yield break;
            }
            var measured = new ProbeLayoutReport();
            ProbeQualityReport quality = null;
            ProbeQualityCheck qualityCheck = null;
            foreach (string step in MeasureOutdoor(found.surface, found.geometry, snapshot.Sources, settings, found.candidates, measured, fixedProbes,
                         (whole, against) => (quality, qualityCheck) = (whole, against)))
                yield return step;
            found.candidates.AddRange(centres.Select(centre => ProbeMovingCentres.Candidate(centre, null)));
            if (centres.Count > 0)
                measured.Notes.Add(MovingNote(centres, "kept whatever the checks say and outside the probe budget."));
            found.placed.Repaired = found.candidates.Count(candidate => candidate.status == ProbeCandidateStatus.Accepted
                && candidate.reason.StartsWith(ProbeOutdoorPlacement.RepairPrefix, StringComparison.Ordinal));

            yield return "links between the probes";
            token.ThrowIfCancellationRequested();
            var layout = new ProbeLayoutReport();
            layout.Notes.Add($"Open space: the region is the box around {scope.From}, {UiNumber.Of(scope.Region.size.x, "0")} × {UiNumber.Of(scope.Region.size.z, "0")} m. "
                + (settings.StructurePlacement ? "Probes at the vertices of the air's volumes of one light and of its outline, chosen by weight, the large volumes' support, the last pass."
                    : "No lattice: probes where the light changes, along the rim of the ground and sparse between, then where the check finds a place outside them or lit from behind a wall."));
            if (scope.InteriorNames.Count > 0)
                layout.Notes.Add($"Rooms left to the interior calculation, no probes in their boxes: {scope.InteriorNames.Count}.");
            if (gathered.Built)
                layout.Notes.Add($"No baked NavMesh in the region: one was built from the colliders that stop the player ({gathered.WalkableTriangles} triangles, the player "
                    + $"{UiNumber.Of(settings.AgentRadius, "0.##")} m wide by radius, {UiNumber.Of(settings.PoseHeight, "0.##")} m tall, steps up to {UiNumber.Of(settings.StepHeight, "0.##")} m) and dropped again"
                    + (gathered.DroppedPieces > 0 ? $"; {gathered.DroppedPieces} pieces of it left out: smaller than {UiNumber.Of(settings.GroundShare, "P0")} of the largest or more than {UiNumber.Of(settings.MaxRaisedFloor, "0.#")} m over the ground around them (roofs, ledges, wall tops, invisible bounds)." : "."));
            layout.Notes.AddRange(found.surface.Notes);
            layout.Notes.Add(sun);
            if (!settings.StructurePlacement)
                layout.Notes.Add(PlacedNote(found.placed, settings));
            layout.Notes.AddRange(measured.Notes);
            layout.Points = measured.Points;
            layout.Outside = measured.Outside;
            layout.Leaking = measured.Leaking;
            layout.MaxLeak = measured.MaxLeak;
            layout.MeanLeak = measured.MeanLeak;
            if (colliders.Skipped > 0)
                layout.Notes.Add(SkippedCollidersNote(colliders.Skipped));
            var accepted = found.candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).Select(candidate => candidate.position).ToArray();
            if (accepted.Length == 0)
                layout.Notes.Add(found.surface.Spans.Length == 0 ? "No ground with room to stand was found under the region."
                    : scope.Interiors.Count > 0 ? "Every place found lies in a room's box or cannot be reached. A room selected in the Hierarchy is taken as open space."
                    : "No place of the region can be reached from the NavMesh.");
            if (accepted.Length > 0 && accepted.Length < 4)
                layout.Notes.Add($"Only {accepted.Length} probes: the open ground is smaller than {UiNumber.Of(settings.MaxSpacing, "0.#")} m across, and fewer than four "
                    + "probes have no light blended between them, so no links are drawn. The probes of the rooms around join them in the scene.");
            var edges = new List<(Vector3 a, Vector3 b)>();
            if (accepted.Length >= 4)
            {
                _tetrahedralize(accepted, out var indices, out var positions);
                var seen = new HashSet<(int, int)>();
                for (int t = 0; t + 3 < indices.Length; t += 4)
                    for (int i = 0; i < 4; i++)
                        for (int j = i + 1; j < 4; j++)
                        {
                            int a = Math.Min(indices[t + i], indices[t + j]), b = Math.Max(indices[t + i], indices[t + j]);
                            if (seen.Add((a, b)))
                                edges.Add((positions[a], positions[b]));
                        }
                layout.Tetrahedra = indices.Length / 4;
            }

            Result = new ProbeRunResult
            {
                ScenePath = _scene.path, Zones = _zones, Geometry = found.geometry, Sources = snapshot.Sources, Colliders = colliders,
                Candidates = found.candidates, Layout = layout, Edges = edges, Quality = quality, QualityCheck = qualityCheck,
                Outdoor = new ProbeOutdoorRun { Scope = scope, Surface = found.surface, Settings = settings, NavMeshTriangles = gathered.WalkableTriangles, NavMeshBuilt = gathered.Built, Placed = found.placed, Air = _air },
            };
        }

        // The scene's sun: RenderSettings.sun, else its brightest directional light that is on. Its shadow is looked at only
        // when its light goes into the probes (baked or mixed); settings get its direction and size. A line for the notes.
        internal static string Sun(Scene scene, ProbeOutdoorSettings settings, ProbeSceneRules rules = null)
        {
            settings.SunDirection = Vector3.zero;
            settings.SunAngle = 0f;
            // The probes along the shadow's edge need the sun with the other light's changes off too.
            if (settings.EdgeSpacing <= 0f && settings.ShadowEdgeSpacing <= 0f && !settings.StructurePlacement)
                return "The sun's shadow is not looked at: the light's changes are off.";
            if (settings.BakeryLightSources && ProbeBakeryLights.TrySun(scene, rules ?? new ProbeSceneRules(), out string bakeryName, out var bakeryDirection, out float bakeryAngle))
            {
                settings.SunDirection = bakeryDirection;
                settings.SunAngle = bakeryAngle;
                return $"Bakery sun: {bakeryName}, approximate shadow angle {UiNumber.Of(bakeryAngle, "0.##")} degrees.";
            }
            var light = RenderSettings.sun;
            if (light == null || light.type != LightType.Directional || !light.isActiveAndEnabled || light.gameObject.scene != scene)
                light = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None)
                    .Where(candidate => candidate.type == LightType.Directional && candidate.isActiveAndEnabled && candidate.gameObject.scene == scene)
                    .OrderByDescending(candidate => candidate.intensity).ThenBy(candidate => candidate.name, StringComparer.Ordinal).FirstOrDefault();
            if (light == null)
                return "No directional light that is on: the sun's shadow is not looked at.";
            if (light.lightmapBakeType == LightmapBakeType.Realtime)
                return $"The sun ({light.name}) is realtime: its direct light is not in the probes, its shadow is not looked at.";
            if (light.shadows == LightShadows.None)
                return $"The sun ({light.name}) casts no shadows: its shadow is not looked at.";
            settings.SunDirection = -light.transform.forward;
            // Hard shadows keep the angle the light had for soft ones, but bake none of it.
            settings.SunAngle = light.shadows == LightShadows.Soft ? light.shadowAngle : 0f;
            return $"The sun's shadow from {light.name} ({light.lightmapBakeType}, {UiNumber.Of(settings.SunAngle, "0.##")}° wide): probes on both sides of its edge, "
                + (settings.SunAngle > .01f ? "through the middle of the penumbra." : "a hard edge (hard shadows or Baked Shadow Angle 0).");
        }

        // The region the scene's geometry is read in: the open space's, and with a sun, as far towards it as its rays look (up to
        // SunFetch), so what stands past the region's rim on the sun's side throws its shadow in.
        // Where the scene's geometry is read: the probes' region, up as far as cover and an open sky are looked for, around as
        // far as the sky's rays reach (up to SkyFetch), and towards the sun (SunRegion).
        internal static Bounds CaptureRegion(Bounds region, ProbeOutdoorSettings settings)
        {
            var wider = SunRegion(region, settings);
            wider.Encapsulate(region.max + Vector3.up * Mathf.Max(settings.OpenSkyHeight, Mathf.Max(settings.CoverHeight, settings.SkyReach)));
            float around = Mathf.Min(settings.SkyReach, settings.SkyFetch);
            wider.Expand(new Vector3(around * 2f, 0f, around * 2f));
            return wider;
        }

        internal static Bounds SunRegion(Bounds region, ProbeOutdoorSettings settings)
        {
            if (settings.SunDirection.sqrMagnitude < 1e-6f)
                return region;
            var reach = settings.SunDirection.normalized * Mathf.Min(settings.SunReach, settings.SunFetch);
            var wider = region;
            wider.Encapsulate(region.min + reach);
            wider.Encapsulate(region.max + reach);
            return wider;
        }

        private static string LightsChangesNote(ProbeOutdoorPlacement.Counts placed, ProbeOutdoorSettings settings)
        {
            if (settings.EdgeSpacing > 0f)
                return $"Probes where the light changes, about {UiNumber.Of(settings.EdgeSpacing, "0.#")} m apart on each side: {placed.CoverEdges} at the edge of what is overhead, "
                    + $"{placed.SunEdges} at the edge of the sun's shadow, {placed.Entrances} by the ways into rooms. ";
            return settings.CoverEdgeSpacing > 0f
                ? $"Under what is overhead, along its edge, about {UiNumber.Of(settings.CoverEdgeSpacing, "0.#")} m apart: {placed.CoverEdges}. The light's other changes are left to the check. "
                : "The light's changes not looked for. ";
        }

        internal static string PlacedNote(ProbeOutdoorPlacement.Counts placed, ProbeOutdoorSettings settings) =>
            LightsChangesNote(placed, settings)
            + (settings.ShadowEdgeSpacing > 0f && placed.SunEdges > 0 ? $"Along the sun's shadow, on both sides of its edge at the probes' two heights: corners {UiNumber.Of(settings.ShadowCornerSpacing, "0.#")} m "
                + $"apart, straight runs {UiNumber.Of(settings.ShadowEdgeSpacing, "0.#")} m. " : "")
            + $"At most {UiNumber.Of(settings.MaxSpacing, "0.#")} m apart: {placed.Rims} along the rim of the ground, {placed.Fill} on the open ground between."
            + (placed.Repaired > 0 ? $" Added by the check: {placed.Repaired}." : "");

        // A worker's task that is over, its failure or its cancel thrown here as it was there.
        private static void Rethrow(Task task)
        {
            if (task.IsCanceled)
                throw new OperationCanceledException();
            if (task.Exception != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(task.Exception.InnerException ?? task.Exception).Throw();
        }

        // The layout's points of the open space from the whole set's last measure, as the rounds fill them from their own: every
        // ground place, outside or leaking as that measure found it (a place it found no fault at stands inside with no leak).
        private static void GroundPoints(ProbeLayoutReport report, ProbeOutdoorOptimizer optimizer, ProbeQualityReport quality)
        {
            var faults = new Dictionary<Vector3, (bool inside, float leak)>(ExactVector3Comparer.Instance);
            if (quality != null)
                foreach (var problem in quality.Problems)
                    if (!problem.receiver.IsObject && problem.receiver.zone == OutdoorZone)
                        faults[problem.receiver.position] = (problem.inside, problem.leak);
            report.Points = optimizer.Places.Where(place => place.user == null).Select(place =>
            {
                var fault = faults.TryGetValue(place.position, out var found) ? found : (inside: true, leak: 0f);
                return new ProbeUsePoint { position = place.position, zone = OutdoorZone, inside = fault.inside, leak = fault.leak };
            }).ToList();
            report.CountPoints(0f);
        }

        // The referee's rounds at most: the first over every heavy error, the rest over the places still outside the probes.
        private const int RefereeRounds = 3;

        // The check of the open space: its places against the open space's probes and the rooms' around them, tetrahedralized
        // together as Unity will. With Optimize, the probes are chosen by the error the player would see (ProbeOutdoorOptimizer):
        // added where it is worst, taken out where no place needs them, duplicates merged. The last measure goes into `report`.
        // Then the whole set by the common measure (MeasureWhole), handed to `whole` with what it was measured against.
        private IEnumerable<string> MeasureOutdoor(ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources,
            ProbeOutdoorSettings settings, List<ProbeCandidate> candidates, ProbeLayoutReport report, Vector3[] fixedProbes,
            Action<ProbeQualityReport, ProbeQualityCheck> whole)
        {
            // The objects lit by the probes: the optimizer's to check when asked for, the whole set's measure's either way.
            List<ProbeReceiver> objects = null;
            if (geometry != null)
            {
                foreach (string step in ReadLitObjects())
                    yield return step;
                foreach (string step in OnWorker(() => ProbeQuality.ObjectReceivers(_litObjects.Points, surface.Region, sources, _litObjects.LodSiblings),
                             found => objects = found))
                    yield return step;
            }
            var solid = ColliderTest(_scene);
            var optimizer = new ProbeOutdoorOptimizer(surface, geometry, sources, settings, _tetrahedralize, fixedProbes, _cancel.Token,
                settings.CheckProbeUsers ? objects : null, _openingProbes, _roomUsePoints, _roomDoorLeaves, _roomProbes)
            {
                Solid = solid,
                Started = Track,
            };
            if (settings.StructurePlacement && geometry != null)
            {
                // The structure placed the probes: the places are read for the measure, the probes cleared from the colliders,
                // and the whole set measured; no round adds and no clean-up takes.
                foreach (string step in optimizer.ReadPlacesSteps(placesOnly: true))
                    yield return step;
                foreach (string step in optimizer.Clear(candidates))
                    yield return step;
                // The referee: the set measured once as it stands; only a heavy error gets a probe, at its own place, then
                // the set is measured again with the final pass.
                var first = settings.Copy();
                first.FinalPass = false;
                ProbeQualityReport measured = null;
                var probe = new ProbeLayoutReport();
                foreach (string step in MeasureWhole(optimizer, objects, geometry, sources, first, candidates, fixedProbes, solid, probe, (quality, against) => measured = quality, surface))
                    yield return step;
                // Every measure below is against one check: the places and the walls stay, only the probes change.
                var check = WholeCheck(optimizer, objects, geometry, sources, settings);
                // The referee on a worker over the measure: the probes it puts, joined to the set once it is over.
                var extra = new List<ProbeCandidate>();
                if (_air != null)
                {
                    var air = _air;
                    var token = _cancel.Token;
                    var refereeing = Worker(() => ProbeStructurePlacement.Referee(measured, air, geometry, settings, settings.Structure, extra, OutdoorZone, token), token);
                    Track(refereeing);
                    while (!refereeing.IsCompleted)
                        yield return "the referee: heavy errors";
                    Rethrow(refereeing);
                }
                // A probe by a wall with the player behind it gets its pair on the far side (ProbeWallPairs): the rooms' probes
                // and the open ground's stand together only here. The pairs are measured with the referee's probes and held
                // to more than they are: a pair stays only where a place's light got better with it.
                var pairs = new List<ProbeCandidate>();
                if (measured != null && (settings.Structure == null || settings.Structure.WallPairs))
                {
                    // The referee's own stand too, though not yet in the set: one of them on the far side is the pair.
                    var standing = WholeProbes(candidates.Concat(extra).ToList(), fixedProbes);
                    var pairToken = _cancel.Token;
                    var pairing = Worker(() => ProbeWallPairs.Find(standing, check.Receivers, geometry, check.Barrier,
                        (spot, zone) => zone == OutdoorZone ? surface.InExcluded(spot) : surface.InExcludedArea(spot), pairToken), pairToken);
                    Track(pairing);
                    while (!pairing.IsCompleted)
                        yield return "pairs through the walls";
                    Rethrow(pairing);
                    pairs = pairing.Result;
                }
                extra.AddRange(pairs);
                candidates.AddRange(extra);
                int added = extra.Count;
                if (added > 0)
                    foreach (string step in optimizer.Clear(candidates))
                        yield return step;
                // The referee's probes measured with the set: one that a place it was not put for now sees through a wall, with
                // more light from behind it than before, is taken back (a probe at a room's place by its wall lights the room
                // beyond: Area_4_5 and CentralOffice on Level_Plan, 2026-12-22).
                int takenBack = 0;
                var stands = measured;
                if (added > 0 && measured != null)
                {
                    yield return "the referee: its probes against the places beside them";
                    ProbeQualityReport after = null;
                    ProbeQuality.Prepared set = null;
                    foreach (string step in Measured(WholeProbes(candidates, fixedProbes), check, solid, (tetrahedra, quality) => (set, after) = (tetrahedra, quality)))
                        yield return step;
                    // The places still outside with those probes, a round at a time: each round's probes measured with the set.
                    for (int round = 1; round < RefereeRounds && _air != null; round++)
                    {
                        var more = new List<ProbeCandidate>(extra);
                        var (left, field, stop) = (after, _air, _cancel.Token);
                        var again = Worker(() => ProbeStructurePlacement.Referee(left, field, geometry, settings, settings.Structure, more, OutdoorZone, stop, true), stop);
                        Track(again);
                        while (!again.IsCompleted)
                            yield return "the referee: places still outside";
                        Rethrow(again);
                        if (again.Result == 0)
                            break;
                        var late = more.GetRange(extra.Count, more.Count - extra.Count);
                        extra.AddRange(late);
                        candidates.AddRange(late);
                        foreach (string step in optimizer.Clear(candidates))
                            yield return step;
                        foreach (string step in Measured(WholeProbes(candidates, fixedProbes), check, solid, (tetrahedra, quality) => (set, after) = (tetrahedra, quality)))
                            yield return step;
                    }
                    var harm = Worker(() => ProbeStructurePlacement.TakeBackHarm(measured, after, extra, set.Reads, geometry, check.Barrier, _cancel.Token, pairs), _cancel.Token);
                    Track(harm);
                    while (!harm.IsCompleted)
                        yield return "the referee: its probes against the places beside them";
                    Rethrow(harm);
                    takenBack = harm.Result;
                    stands = after;
                    if (takenBack > 0)
                    {
                        foreach (string step in optimizer.Clear(candidates))
                            yield return step;
                        foreach (string step in Measured(WholeProbes(candidates, fixedProbes), check, solid, (tetrahedra, quality) => stands = quality))
                            yield return step;
                    }
                }
                // What the referee's probes and the pairs left, or made: rounds over the set as it now stands.
                if (stands != null && _air != null)
                    foreach (string step in RefereeLeft(optimizer, geometry, settings, candidates, fixedProbes, solid, check, stands, report))
                        yield return step;
                int refereeBack = extra.Except(pairs).Count(ProbeStructurePlacement.IsTakenBack);
                report.Notes.Add(ProbeStructurePlacement.RefereeNote(measured, extra.Count - pairs.Count, settings, refereeBack));
                if (pairs.Count > 0)
                    report.Notes.Add(ProbeWallPairs.Note(pairs));
                foreach (string step in MeasureWhole(optimizer, objects, geometry, sources, settings, candidates, fixedProbes, solid, report,
                    (quality, against) => { GroundPoints(report, optimizer, quality); whole(quality, against); }, surface))
                    yield return step;
                yield break;
            }
            if (geometry == null)
            {
                foreach (string step in optimizer.Clear(candidates))
                    yield return step;
                report.Notes.Add("Nothing seen in the region but colliders: lighting is not checked." + ClearanceNote(optimizer));
                yield break;
            }
            foreach (string step in optimizer.Run(candidates))
                yield return step;
            var last = optimizer.Curve[optimizer.Curve.Count - 1];
            report.Points = optimizer.Places.Select(place => new ProbeUsePoint { position = place.position, zone = OutdoorZone, inside = place.inside, leak = place.leak }).ToList();
            report.Outside = last.Outside;
            report.Leaking = last.Leaking;
            report.MaxLeak = optimizer.Places.Count > 0 ? optimizer.Places.Max(place => place.leak) : 0f;
            report.MeanLeak = optimizer.Places.Count > 0 ? optimizer.Places.Average(place => place.leak) : 0f;
            report.Notes.Add(OptimizerNote(optimizer, settings, _roomProbes.Length));
            if (last.RoomCapsules > 0)
                report.Notes.Add($"The rooms' player places kept from light through a wall by every step of the open space: {last.RoomCapsules}; at the end outside the probes "
                    + $"{last.RoomCapsulesOutside}, with light from behind a wall {last.RoomCapsulesLeaking}; pairs across the sun's shadow taken back for them: {optimizer.SunGapsTakenBack}"
                    + (optimizer.RoomCapsulesFailedUnblamed.Count > 0 ? "; failing after a step with none of its probes around them: "
                        + string.Join(", ", optimizer.RoomCapsulesFailedUnblamed.Select(pair => $"{pair.Key} {pair.Value}")) : "") + ".");
            if (last.StreetCapsules > 0)
                report.Notes.Add($"The ground's player places within {UiNumber.Of(settings.StreetGuardReach, "0.#")} m of a room's wall kept from light through a wall by every step of the "
                    + $"open space: {last.StreetCapsules}; at the end outside the probes {last.StreetCapsulesOutside}, with a room's light from "
                    + $"behind a wall {last.StreetCapsulesLeaking}"
                    + (optimizer.StreetCapsulesFailedUnblamed.Count > 0 ? "; failing after a step with none of its probes around them: "
                        + string.Join(", ", optimizer.StreetCapsulesFailedUnblamed.Select(pair => $"{pair.Key} {pair.Value}")) : "") + ".");
            if (optimizer.SunGapsAdded > 0 || optimizer.SunGapsLeftToTheEdge > 0)
                report.Notes.Add($"Across the sun's shadow: {optimizer.SunGapsAdded} probes in {settings.SunGapRounds} passes, a pair where the shadow crosses a line "
                    + $"between two probes at least {UiNumber.Of(settings.SunGapLength, "0.#")} m long over the ground the player reaches."
                    + (optimizer.SunGapsLeftToTheEdge > 0 ? $" Left to the probes at the shadow's edge, within {UiNumber.Of(ProbeOutdoorOptimizer.SunGapByAnEdgeProbe, "0.#")} m of one: {optimizer.SunGapsLeftToTheEdge} crossings." : ""));
            if (optimizer.PlacesLeftToTheBlend > 0)
                report.Notes.Add($"Wrong by less than {UiNumber.Of(settings.RepairFrom, "0.#")} times the tolerance: left to the blend of the probes that stand, "
                    + $"asked {optimizer.PlacesLeftToTheBlend} times over the rounds.");
            if (optimizer.SupportsLeftToANeighbour > 0)
                report.Notes.Add($"Light from behind a wall, under {UiNumber.Of(settings.HeavyLeak, "0.##")} of a place's light: left to a support standing within "
                    + $"{UiNumber.Of(settings.SupportSpacing, "0.#")} m on the place's side, asked {optimizer.SupportsLeftToANeighbour} times over the rounds.");
            string kinds = KindsNote(optimizer);
            if (kinds != null)
                report.Notes.Add(kinds);
            foreach (string step in MeasureWhole(optimizer, objects, geometry, sources, settings, candidates, fixedProbes, solid, report, whole, surface))
                yield return step;
        }

        // The rounds over what the referee's probes and the pairs left at most.
        private const int LeftRounds = 2;

        // What still takes light through a wall in the set as the referee left it (`stands`), a round at a time: a place a probe
        // of the round before lit heavily, or that was lit less than that when the referee looked, gets a probe; so do
        // places lit a little each by one probe (LeakGroups) and an object with a heavy share (ObjectProbes). Each round is
        // measured with the set, and its probes stay only where a place's or an object's light got better with them, by more
        // than others lost. The next round sees what this one did: a probe beside a window that lights the room behind it a
        // little is answered with one in the room.
        private IEnumerable<string> RefereeLeft(ProbeOutdoorOptimizer optimizer, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings,
            List<ProbeCandidate> candidates, Vector3[] fixedProbes, Func<Vector3, bool> solid, ProbeQualityCheck check, ProbeQualityReport stands, ProbeLayoutReport report)
        {
            var (field, stop) = (_air, _cancel.Token);
            var (places, groups, beside) = (new List<ProbeCandidate>(), new List<ProbeCandidate>(), new List<ProbeCandidate>());
            for (int round = 0; round < LeftRounds; round++)
            {
                var (left, put) = (stands, new List<ProbeCandidate>(candidates));
                int before = put.Count;
                var looking = Worker(() =>
                {
                    int heavy = ProbeStructurePlacement.Referee(left, field, geometry, settings, settings.Structure, put, OutdoorZone, stop);
                    int grouped = ProbeStructurePlacement.LeakGroups(left, field, geometry, settings, settings.Structure, put, OutdoorZone, stop);
                    ProbeStructurePlacement.ObjectProbes(left, field, geometry, check.Barrier, settings, settings.Structure, put, stop);
                    return (heavy, grouped);
                }, stop);
                foreach (string step in Awaited(looking, "the referee: what is still lit from behind a wall"))
                    yield return step;
                var added = put.GetRange(before, put.Count - before);
                if (added.Count == 0)
                    break;
                var (heavyCount, groupCount) = looking.Result;
                places.AddRange(added.Take(heavyCount));
                groups.AddRange(added.Skip(heavyCount).Take(groupCount));
                beside.AddRange(added.Skip(heavyCount + groupCount));
                candidates.AddRange(added);
                ProbeQualityReport after = null;
                ProbeQuality.Prepared set = null;
                foreach (string step in ClearedAndMeasured(optimizer, candidates, fixedProbes, check, solid, (tetrahedra, quality) => (set, after) = (tetrahedra, quality)))
                    yield return step;
                var harm = Worker(() => ProbeStructurePlacement.TakeBackHarm(left, after, added, set.Reads, geometry, check.Barrier, stop, added, true), stop);
                foreach (string step in Awaited(harm, "the referee: its probes against the places beside them"))
                    yield return step;
                stands = after;
                if (harm.Result > 0)
                    foreach (string step in ClearedAndMeasured(optimizer, candidates, fixedProbes, check, solid, (tetrahedra, quality) => stands = quality))
                        yield return step;
            }
            NoteLeft(report, places, "at places still lit heavily through a wall");
            NoteLeft(report, groups, "for groups of places lit a little each through a wall by one probe");
            NoteLeft(report, beside, "beside objects lit from behind a wall");
        }

        // The set's probes cleared from the colliders after a change, then measured.
        private IEnumerable<string> ClearedAndMeasured(ProbeOutdoorOptimizer optimizer, List<ProbeCandidate> candidates, Vector3[] fixedProbes,
            ProbeQualityCheck check, Func<Vector3, bool> solid, Action<ProbeQuality.Prepared, ProbeQualityReport> take)
        {
            foreach (string step in optimizer.Clear(candidates))
                yield return step;
            foreach (string step in Measured(WholeProbes(candidates, fixedProbes), check, solid, take))
                yield return step;
        }

        private IEnumerable<string> Awaited(Task work, string words)
        {
            Track(work);
            while (!work.IsCompleted)
                yield return words;
            Rethrow(work);
        }

        private static void NoteLeft(ProbeLayoutReport report, List<ProbeCandidate> put, string what)
        {
            if (put.Count > 0)
                report.Notes.Add($"The referee: {put.Count} probes more {what}, {put.Count(candidate => candidate.status == ProbeCandidateStatus.Accepted)} stand.");
        }

        internal const string WholeSetStage = "the whole set by the common measure";
        internal const string FinalPassStage = "the final pass over the whole set";

        // The whole set by the common measure (ProbeQuality): the open space's probes with the fixed ones beside them (the
        // rooms', the sides of the moving leaves), as Unity will tetrahedralize them, against the rooms' player places, the open
        // ground's and the objects lit by the probes. One measure for every way of placing the probes, whatever each optimizer
        // counted for itself on the way. Unity's tetrahedra and the colliders on the main thread, the receivers on a worker.
        // Then the final pass over the whole set (ProbeFinalPass), held to the same measure: what it leaves is what is reported.
        private IEnumerable<string> MeasureWhole(ProbeOutdoorOptimizer optimizer, List<ProbeReceiver> objects, ProbeGeometryIndex geometry,
            IReadOnlyList<ProbeGeometrySource> sources, ProbeOutdoorSettings settings, List<ProbeCandidate> candidates, Vector3[] fixedProbes,
            Func<Vector3, bool> solid, ProbeLayoutReport report, Action<ProbeQualityReport, ProbeQualityCheck> whole, ProbeOutdoorSurface surface)
        {
            yield return WholeSetStage;
            var check = WholeCheck(optimizer, objects, geometry, sources, settings);
            var probes = WholeProbes(candidates, fixedProbes);
            ProbeQuality.Prepared prepared = null;
            ProbeQualityReport quality = null;
            foreach (string step in Measured(probes, check, solid, (tetrahedra, measure) => (prepared, quality) = (tetrahedra, measure)))
                yield return step;
            if (settings.FinalPass)
                foreach (string step in FinalPass(candidates, fixedProbes, check, solid, surface, settings, prepared, quality, report, measure => quality = measure))
                    yield return step;
            report.Notes.Add(ProbeResultSummary.Quality(quality));
            whole(quality, check);
        }

        // The whole set's check: the rooms' player places, the open ground's and the objects, against what separates light.
        private ProbeQualityCheck WholeCheck(ProbeOutdoorOptimizer optimizer, List<ProbeReceiver> objects, ProbeGeometryIndex geometry,
            IReadOnlyList<ProbeGeometrySource> sources, ProbeOutdoorSettings settings)
        {
            var layout = new ProbeLayoutSettings { GlassIsolates = settings.GlassIsolates };
            return new ProbeQualityCheck
            {
                Receivers = QualityReceivers(optimizer.ComposeChecks, optimizer.Places, objects, settings),
                Geometry = geometry, Sources = sources, Settings = layout, Barrier = ProbeQuality.Barrier(sources, layout, _roomDoorLeaves),
            };
        }

        private static Vector3[] WholeProbes(List<ProbeCandidate> candidates, Vector3[] fixedProbes) =>
            candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).Select(candidate => candidate.position)
                .Concat(fixedProbes).Distinct().ToArray();

        // One measure of a set by the common measure: Unity's tetrahedra and the colliders here, in steps, the lookup of the
        // tetrahedra and the receivers on a worker.
        private IEnumerable<string> Measured(Vector3[] probes, ProbeQualityCheck check, Func<Vector3, bool> solid,
            Action<ProbeQuality.Prepared, ProbeQualityReport> take)
        {
            var preparing = new ProbeQuality.Preparing(probes, check.Settings, _tetrahedralize, () => solid, _insideOnPurpose, _openingProbes);
            foreach (string step in InSteps(preparing.Steps(), Due))
                yield return step;
            var token = _cancel.Token;
            foreach (string step in OnWorker(() =>
                     {
                         var prepared = preparing.Finish();
                         return (prepared, quality: ProbeQuality.Evaluate(prepared, check.Receivers, check.Geometry, check.Barrier, check.Settings, token));
                     }, measure => take(measure.prepared, measure.quality)))
                yield return step;
        }

        // The final pass over the whole set (ProbeFinalPass): the rooms' new probes and the open space's against each other and
        // the probes that stay. The set is measured again after its changes, and after each taking back; `take` gets the measure
        // of the set it leaves when it left a change.
        private IEnumerable<string> FinalPass(List<ProbeCandidate> candidates, Vector3[] fixedProbes, ProbeQualityCheck check, Func<Vector3, bool> solid,
            ProbeOutdoorSurface surface, ProbeOutdoorSettings settings, ProbeQuality.Prepared prepared, ProbeQualityReport quality, ProbeLayoutReport report,
            Action<ProbeQualityReport> take)
        {
            var set = FinalProbes(_roomCandidates, _roomStays, candidates, fixedProbes);
            if (set.All(probe => probe.candidate == null))
                yield break;
            yield return FinalPassStage;
            _cancel.Token.ThrowIfCancellationRequested();
            var geometry = check.Geometry;
            var plan = new List<ProbeFinalPass.Change>();
            // A probe or a close pair a step, each with questions to the colliders and the geometry: the editor gets its frame
            // back when they have taken a slice of it.
            using (var planning = ProbeFinalPass.PlanSteps(set, solid,
                (probe, place) => !solid(place) && geometry.IsFree(place, settings.MinClearance) && !(probe.street && surface != null && surface.InExcluded(place)),
                (one, other) => ProbeQuality.Wall(geometry, check.Barrier, one, other, null, out _) || ProbeQuality.Wall(geometry, check.Barrier, other, one, null, out _),
                null, _cancel.Token, plan,
                // A probe's place for its weight (ProbeWeights): read only of the probes in a close pair.
                // With no geometry read there is no place to weigh: the ranks decide.
                geometry == null ? (Func<Vector3, float[]>)null
                    : place => ProbeWeights.Surroundings((from, direction, length) => geometry.Ray(from, direction, length, out var hit) ? hit.distance : -1f, place,
                        settings.SunDirection, settings.SunReach)))
            {
                var slice = System.Diagnostics.Stopwatch.StartNew();
                while (planning.MoveNext())
                {
                    if (slice.Elapsed.TotalSeconds < UiJob.SliceSeconds)
                        continue;
                    yield return null;
                    slice.Restart();
                }
            }
            if (plan.Count == 0)
                yield break;
            var session = new ProbeFinalPass.Session(plan, prepared, quality, check.Receivers);
            while (!session.Done)
                foreach (string step in Measured(ProbeFinalPass.Positions(set), check, solid, session.Take))
                    yield return step;
            report.Notes.Add(session.Note());
            if (session.After != null)
                take(session.After);
        }

        // The whole set as the final pass sees it: the rooms' new probes that may go or move (not at an opening, not where the
        // draft keeps a probe of its own, not two at one place), the open space's, and every other probe as one that stays.
        internal static List<ProbeFinalPass.Probe> FinalProbes(IReadOnlyList<ProbeCandidate> rooms, ISet<Vector3> stays, IEnumerable<ProbeCandidate> openSpace,
            IEnumerable<Vector3> fixedProbes)
        {
            var accepted = rooms.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).ToList();
            var twice = new HashSet<Vector3>(accepted.GroupBy(candidate => candidate.position).Where(group => group.Count() > 1).Select(group => group.Key));
            var own = accepted.Where(candidate => !OpeningPurpose(candidate.purpose) && candidate.purpose != ProbeCandidatePurpose.MovingCentre
                && !stays.Contains(candidate.position) && !twice.Contains(candidate.position)).ToList();
            var set = own.Select(candidate => new ProbeFinalPass.Probe
            {
                position = candidate.position, candidate = candidate, rank = FillerPurpose(candidate.purpose) ? ProbeFinalPass.Filler : ProbeFinalPass.Support,
            }).ToList();
            // A moving object's probe (its centre in its own model, a leaf's side) is no one's to merge or move: it stays.
            var street = openSpace.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).ToList();
            set.AddRange(street.Where(candidate => candidate.purpose != ProbeCandidatePurpose.MovingCentre)
                .Select(candidate => new ProbeFinalPass.Probe
                {
                    position = candidate.position, candidate = candidate, street = true, priority = ProbeOutdoorPlacement.Priority(candidate),
                }));
            var taken = new HashSet<Vector3>(set.Select(probe => probe.position));
            var moving = accepted.Concat(street).Where(candidate => candidate.purpose == ProbeCandidatePurpose.MovingCentre).Select(candidate => candidate.position);
            set.AddRange(fixedProbes.Concat(moving).Where(taken.Add).Select(position => new ProbeFinalPass.Probe { position = position }));
            return set;
        }

        // A room's probe put by a check to fill or to keep light apart, not a support of the room's shape: of a close pair it goes
        // before a corner's or a prop's.
        internal static bool FillerPurpose(ProbeCandidatePurpose purpose) =>
            purpose == ProbeCandidatePurpose.Coverage || purpose == ProbeCandidatePurpose.Isolation || purpose == ProbeCandidatePurpose.FurnitureEdge;

        // The receivers of the whole set's measure: the rooms' player capsule centres, the open ground's places (those walked
        // round the walls' corners with them) and the objects lit by the probes, less the objects far under or over every place
        // of the ground (a model parked out of sight is not the player's: as ProbeOutdoorOptimizer.ReadPlaces leaves them out).
        internal static List<ProbeReceiver> QualityReceivers(IEnumerable<ProbeOutdoorOptimizer.Place> roomPlaces, IEnumerable<ProbeOutdoorOptimizer.Place> places,
            IEnumerable<ProbeReceiver> objects, ProbeOutdoorSettings settings)
        {
            var receivers = roomPlaces.Select(place => new ProbeReceiver { position = place.position, zone = place.zone }).ToList();
            var ground = places.Where(place => place.user == null).ToList();
            receivers.AddRange(ground.Select(place => new ProbeReceiver { position = place.position, zone = OutdoorZone }));
            float lowest = ground.Count > 0 ? ground.Min(place => place.position.y) : 0f;
            float highest = ground.Count > 0 ? ground.Max(place => place.position.y) : 0f;
            receivers.AddRange((objects ?? Enumerable.Empty<ProbeReceiver>()).Where(receiver => ground.Count == 0
                || (receiver.position.y >= lowest - settings.UsersBelow && receiver.position.y <= highest + settings.UsersAbove)));
            return receivers;
        }

        // Whether a probe touches a collider: the clearance's test and the final check of a written group are this one query,
        // Physics.CheckSphere(point, ClearanceRadius) in the scene's own physics world: the default raycast layers (an effect's
        // or a zone's volume on Ignore Raycast is no wall) and triggers as the project's Physics settings have them.
        internal const float ClearanceRadius = .05f;
        internal const int ClearanceLayers = Physics.DefaultRaycastLayers;

        // A single hit is sufficient. Reuse the slot for every query in this calculation.
        internal static Func<Vector3, bool> ColliderTest(Scene scene)
        {
            Physics.SyncTransforms();
            var physics = scene.GetPhysicsScene();
            var hit = new Collider[1];
            return point => physics.OverlapSphere(point, ClearanceRadius, hit, ClearanceLayers, QueryTriggerInteraction.UseGlobal) > 0;
        }

        // Whether a renderer is baked into the lightmaps (Contribute GI, Receive GI from the lightmaps). Only a mesh renderer is
        // lightmapped: a skinned or particle one takes the probes whatever its static flags.
        internal static bool Baked(Renderer renderer) => renderer is MeshRenderer mesh && mesh.receiveGI != ReceiveGI.LightProbes
            && GameObjectUtility.AreStaticEditorFlagsSet(renderer.gameObject, StaticEditorFlags.ContributeGI);

        // Off and CustomProvided (its own SH) take nothing from the scene's probes.
        internal static bool UsesSpatialProbes(LightProbeUsage usage) =>
            usage == LightProbeUsage.BlendProbes || usage == LightProbeUsage.UseProxyVolume;

        // A Light Probe Proxy Volume's eight corners and its center in the world, worked out from its settings: boundsGlobal is
        // filled only once the volume has been rendered. Custom: its origin and size in the volume's own space; automatic: the
        // box of the renderer and of every renderer under it set to Use Proxy Volume (Unity's rule, whatever volume they point
        // at), in the volume's own space for Automatic Local and in the world for Automatic World. A turned volume keeps its
        // turned corners.
        internal static Vector3[] ProxyCorners(LightProbeProxyVolume volume, Renderer renderer)
        {
            var space = volume.transform;
            bool world = volume.boundingBoxMode == LightProbeProxyVolume.BoundingBoxMode.AutomaticWorld;
            Bounds box;
            if (volume.boundingBoxMode == LightProbeProxyVolume.BoundingBoxMode.Custom)
                box = new Bounds(volume.originCustom, volume.sizeCustom);
            else
            {
                box = new Bounds();
                bool first = true;
                foreach (var part in renderer.GetComponentsInChildren<Renderer>(false))
                {
                    if (part != renderer && (!part.enabled || part.lightProbeUsage != LightProbeUsage.UseProxyVolume))
                        continue;
                    // A mesh's own box turns with it; any other renderer gives its box in the world.
                    var filter = part is MeshRenderer ? part.GetComponent<MeshFilter>() : null;
                    var mesh = filter != null ? filter.sharedMesh : null;
                    for (int i = 0; i < 8; i++)
                    {
                        var corner = mesh != null ? part.transform.TransformPoint(Corner(mesh.bounds, i)) : Corner(part.bounds, i);
                        if (!world)
                            corner = space.InverseTransformPoint(corner);
                        if (first)
                            box = new Bounds(corner, Vector3.zero);
                        else
                            box.Encapsulate(corner);
                        first = false;
                    }
                }
            }
            var corners = new Vector3[9];
            for (int i = 0; i < 8; i++)
                corners[i] = world ? Corner(box, i) : space.TransformPoint(Corner(box, i));
            corners[8] = world ? box.center : space.TransformPoint(box.center);
            return corners;
        }

        private static Vector3 Corner(Bounds box, int i) =>
            new Vector3((i & 1) == 0 ? box.min.x : box.max.x, (i & 2) == 0 ? box.min.y : box.max.y, (i & 4) == 0 ? box.min.z : box.max.z);

        // The places by kind (ProbePlaceKind): how many, and how many of them fail.
        internal static string KindsNote(ProbeOutdoorOptimizer optimizer)
        {
            var places = optimizer.Places.Where(place => place.span >= 0 && place.user == null).ToList();
            if (places.Count == 0)
                return null;
            var parts = places.GroupBy(place => optimizer.Surface.Spans[place.span].kind).OrderBy(group => group.Key)
                .Select(group => $"{KindName(group.Key)} {group.Count()} ({group.Count(place => place.Fails)} failing)");
            return "The places by kind: " + string.Join(", ", parts) + ".";
        }

        internal static string KindName(ProbePlaceKind kind)
        {
            switch (kind)
            {
                case ProbePlaceKind.CoveredStreet: return "covered street";
                case ProbePlaceKind.Room: return "room by its walls";
                case ProbePlaceKind.RaisedStreet: return "raised street";
                case ProbePlaceKind.Roof: return "roof";
                default: return "street";
            }
        }

        internal static string OptimizerNote(ProbeOutdoorOptimizer optimizer, ProbeOutdoorSettings settings, int rooms)
        {
            var first = optimizer.Curve[0];
            var last = optimizer.Curve[optimizer.Curve.Count - 1];
            string curve = string.Join(", ", optimizer.Curve.Select(point => $"{point.Probes} → {UiNumber.Of(point.BadShare, "P0")}"));
            return $"Checked at {last.Places} places {UiNumber.Of(settings.MeasureHeight, "0.#")} m over the ground every {UiNumber.Of(settings.MeasureStep, "0.#")} m, with {rooms} probes of the "
                + $"rooms around. A place fails when its probes' blend is off by more than {UiNumber.Of(settings.SunTolerance, "0.##")} in the sun it sees or {UiNumber.Of(settings.SkyTolerance, "0.##")} "
                + $"in the sky, when probes behind a wall weigh over {UiNumber.Of(settings.LeakTolerance, "0.##")}, or when it is outside the probes. "
                + (settings.Optimize ? $"Probes against failing places: {curve}. " : "")
                + $"Now {last.Probes} probes: failing {last.Bad} of {last.Places} ({UiNumber.Of(last.BadShare, "P1")}); the sun off {last.SunBad}, the sky off "
                + $"{last.SkyBad}, light from behind a wall {last.Leaking}, outside the probes {last.Outside} (at the start {first.Outside}); mean error of the sun "
                + $"{UiNumber.Of(last.SunMean, "0.000")}, of the sky {UiNumber.Of(last.SkyMean, "0.000")}."
                + (last.RoomPlaces > 0 ? $" Points in the rooms by their openings checked with them: {last.RoomPlaces}, failing {last.RoomBad}; pairs taken back for making one fail: {optimizer.TakenBackForRooms}." : "")
                + (optimizer.RoomPointsBadFirst >= 0 ? $" The whole set at the end: {optimizer.RoomPoints.Count} points round the rooms' probes, {optimizer.RoomPointsBadFirst} failing, {last.RoomPointsBad} after {optimizer.Supports} supports in the rooms against light through their walls ({optimizer.SupportsTakenBack} taken back)." : "")
                + (optimizer.Removed > 0 ? $" Taken out as no place needed them: {optimizer.Removed}." : "")
                + (optimizer.Merged > 0 ? $" Merged with a probe closer than {UiNumber.Of(settings.MergeDistance, "0.##")} m into one between them: {optimizer.Merged}." : "")
                + (optimizer.EnvelopeProbes > 0 ? $" A shell over the level's outer bounds, {UiNumber.Of(settings.EnvelopeSpacing, "0")} m apart over the player's places and up to {UiNumber.Of(settings.EnvelopeFarSpacing, "0")} m away from them, low at its sides and {UiNumber.Of(settings.EnvelopeMargin, "0.#")} m over the highest place: {optimizer.EnvelopeProbes} probes." : "")
                + (optimizer.Users > 0 ? $" Objects lit by the probes checked: {optimizer.Users} points, outside the probes {Math.Max(0, optimizer.UsersOutsideFirst)} → {optimizer.UsersOutside}, probes added by them {optimizer.UsersAdded} (of them {optimizer.UsersSupported} on an object's side of a wall it took light from behind); their sun and sky are not checked, and probes behind a wall weigh over {UiNumber.Of(settings.LeakTolerance, "0.##")} at {optimizer.UsersLeaking} of them at the end." : "")
                + (optimizer.UsersLeftOut.Count > 0 ? $" Left out as far under or over the level's places: {optimizer.UsersLeftOut.Count} ({string.Join(", ", optimizer.UsersLeftOut.Take(5))}{(optimizer.UsersLeftOut.Count > 5 ? ", …" : "")})." : "")
                + (optimizer.Duplicates > 0 ? $" Duplicates taken out: {optimizer.Duplicates}." : "")
                + (optimizer.KeptOverBudget > 0 ? $" Over the budget of {settings.MaxProbes} by {optimizer.KeptOverBudget}: what is left to take out stands at a corner, by a way into a room, supports a repair or is the shell; kept rather than taken out unchecked." : "")
                + (optimizer.OverBudget > 0 ? $" The start had {optimizer.OverBudget} probes over the budget of {settings.MaxProbes}: taken out, the open ground's first." : "")
                + ClearanceNote(optimizer);
        }

        private static string ClearanceNote(ProbeOutdoorOptimizer optimizer)
        {
            return optimizer.Cleared + optimizer.ClearedOut > 0
                ? $" In a collider (a 5 cm sphere on the default raycast layers, as the check of a written group): {optimizer.Cleared} moved out, {optimizer.ClearedOut} with no free place near taken out."
                : "";
        }

        internal const string OutdoorZone = "Open space";

        // What a run reads from the scene for some of its rooms: their region, the geometry and the colliders in it.
        private sealed class Captured
        {
            public ProbeGeometrySnapshot Snapshot;
            // Null for a worker that asks for none (the final check).
            public ProbeColliderCapture.Result Colliders;
            public Bounds Region;
            public HashSet<string> Selected;
            // The baked lamps over the region; none when the run places no probes at light sources.
            public List<ProbeLamp> Lamps;
            // The geometry towards the sun past the region, what may shade a room's window (ProbeRoomStructure's light): the
            // region with its sunward side read; null with no sun or no rooms' structure.
            public ProbeGeometrySnapshot Sunward;
            // What the read left for the worker, plain data: the colliders' triangles in the world, and the rooms the geometry
            // under no room is filed under.
            public Func<CancellationToken, ProbeColliderCapture.Result> ColliderTriangles;
            public List<(string room, ProbeTurnedBox box)> Assigned;

            // The first thing the room's worker does: nothing of the read is asked for before.
            public void Complete(CancellationToken cancel)
            {
                if (Assigned.Count > 0)
                    Snapshot.AssignAreas(Assigned);
                Colliders = ColliderTriangles?.Invoke(cancel);
                ColliderTriangles = null;
            }
        }

        // The rooms' part of the scene from its objects read once for the run (_objects), in steps. colliders, lamps, sun: read
        // only for a worker that asks for them.
        private IEnumerable<string> Capture(IReadOnlyList<string> names, Action<Captured> take, bool colliders, bool lamps, ProbeOutdoorSettings sun)
        {
            var zones = SceneZones();
            var region = new Bounds();
            bool started = false;
            foreach (string name in names)
            {
                if (!zones.TryGetValue(name, out var bounds))
                    throw new InvalidOperationException($"The room {name} is not in the scene {_scene.path}.");
                if (started) region.Encapsulate(bounds);
                else region = bounds;
                started = true;
            }
            if (!started)
                throw new InvalidOperationException("No room is ticked.");
            region.Expand(_settings.Margin * 2f);
            // The regions read here overlap: a mesh of two of them is read once.
            using (ProbeMeshReader.Session())
            {
                var scene = new Captured { Selected = new HashSet<string>(names) };
                foreach (string step in InSteps(Geometry(region, read => scene.Snapshot = read)))
                    yield return step;
                // A named room the rules give no walls takes its shell by what the pieces are: its own large static ones
                // (ProbeGeometrySnapshot.OwnShells), else those under no room that make its box (BareRooms). Walls reaching past
                // the region widen it, and the scene is read again over the wider one: the grid, the colliders and the lamps cover
                // the whole shell (Codex, PR 881).
                var named = names.Where(_sceneZones.ContainsKey).Select(name => (room: name, box: (ProbeTurnedBox)zones[name])).ToList();
                var bare = new List<(string room, ProbeTurnedBox box)>();
                if (scene.Snapshot.AnyWithoutShell(named.Select(room => room.room)))
                {
                    foreach (string step in OnWorker(() => Shells(scene.Snapshot, named), found => bare = found))
                        yield return step;
                    var wider = region;
                    foreach (var (_, box) in bare)
                    {
                        var around = box.Bounds;
                        around.Expand(_settings.Margin * 2f);
                        wider.Encapsulate(around);
                    }
                    if (wider != region)
                    {
                        region = wider;
                        foreach (string step in InSteps(Geometry(region, read => scene.Snapshot = read)))
                            yield return step;
                        foreach (string step in OnWorker(() => Shells(scene.Snapshot, named), found => bare = found))
                            yield return step;
                    }
                }
                scene.Region = region;
                scene.Assigned = _boxRooms != null
                    ? _boxRooms.Where(shape => shape.box.Intersects(region) && !_sceneZones.ContainsKey(shape.room)).ToList()
                    : new List<(string room, ProbeTurnedBox box)>();
                scene.Assigned.AddRange(bare);
                var sunward = sun != null ? SunRegion(region, sun) : region;
                if (sunward != region)
                    foreach (string step in InSteps(Geometry(sunward, read => scene.Sunward = read)))
                        yield return step;
                if (colliders)
                    foreach (string step in InSteps(ProbeColliderCapture.Steps(_objects, region, ProbeSceneCapture.ReferenceRoot(_scene, _rules), _rules.playerLayer,
                                 _rules.Areas, Due, half => scene.ColliderTriangles = half)))
                        yield return step;
                if (lamps && (_settings.LightSources || BakeryLamps()))
                    scene.Lamps = ProbeSceneCapture.Lamps(_scene, region, _rules, _settings.LightSources, BakeryLamps(), _objects);
                take(scene);
            }
        }

        private IEnumerator<float> Geometry(Bounds region, Action<ProbeGeometrySnapshot> take) =>
            ProbeSceneCapture.CaptureSteps(_objects, region, _rules, _settings.ProxyMaxSize, Due, take);

        // The shells of the named rooms that have none by the rules, on a worker: their own pieces taken as such in the snapshot,
        // the rooms still bare answered with their boxes round what stands beside them.
        private static List<(string room, ProbeTurnedBox box)> Shells(ProbeGeometrySnapshot snapshot, List<(string room, ProbeTurnedBox box)> named)
        {
            snapshot.OwnShells(named.Select(room => room.room));
            return snapshot.BareRooms(named);
        }

        // A room read here and its worker part started, ahead of the room in hand: rooms are independent until they are put
        // together, so the next room's worker runs while this one's main-thread steps (the tetrahedra) go on, and each room's
        // answer is the one it gets alone. A failure while reading it is the room's own, thrown when its turn comes.
        private sealed class Ahead<T>
        {
            public Captured Scene;
            public Task<T> Work;
            public System.Runtime.ExceptionServices.ExceptionDispatchInfo Failure;

            public Captured Take()
            {
                Failure?.Throw();
                return Scene;
            }
        }

        private IEnumerable<string> Start<T>(IReadOnlyList<string> names, Func<Captured, T> work, Action<Ahead<T>> take, bool colliders = true, bool lamps = false,
            ProbeOutdoorSettings sun = null)
        {
            var ahead = new Ahead<T>();
            foreach (string step in Guarded(Capture(names, read => ahead.Scene = read, colliders, lamps, sun),
                         failure => ahead.Failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure)))
                yield return step;
            if (ahead.Failure == null)
            {
                var token = _cancel.Token;
                var scene = ahead.Scene;
                ahead.Work = Worker(() =>
                {
                    scene.Complete(token);
                    return work(scene);
                }, token);
                Track(ahead.Work);
            }
            take(ahead);
        }

        // The time this update's step has taken, and whether its slice is over: what the stepped reads of the scene go by.
        private readonly System.Diagnostics.Stopwatch _slice = new System.Diagnostics.Stopwatch();
        private bool Due() => _slice.Elapsed.TotalSeconds >= UiJob.SliceSeconds;

        // Main-thread work of the run in the steps it is made in, one an update; the stage stays the one named before it. due:
        // for steps shorter than an update's slice (work counted in pieces): as many of them an update as it holds.
        private IEnumerable<string> InSteps(IEnumerator<float> work, Func<bool> due = null)
        {
            using (work)
                while (work.MoveNext())
                {
                    if (due != null && !due())
                        continue;
                    yield return null;
                    _cancel.Token.ThrowIfCancellationRequested();
                }
        }

        // Pure work of the run on a worker, waited for an update at a time; `take` gets its answer on the main thread.
        private IEnumerable<string> OnWorker<T>(Func<T> work, Action<T> take)
        {
            T answer = default;
            foreach (string step in OnWorker(() => answer = work()))
                yield return step;
            take(answer);
        }

        // The same where the work keeps its answer itself (ProbeLayout.Aside).
        private IEnumerable<string> OnWorker(Action work)
        {
            var running = Worker(work, _cancel.Token);
            Track(running);
            while (!running.IsCompleted)
                yield return null;
            running.GetAwaiter().GetResult();
        }

        // A worker of a run: the numbers it writes into notes and reasons are written as the run's own steps write them (Advance).
        internal static Task Worker(Action work, CancellationToken cancel) => Task.Run(() =>
        {
            using (UiNumber.Invariant())
                work();
        }, cancel);

        internal static Task<T> Worker<T>(Func<T> work, CancellationToken cancel) => Task.Run(() =>
        {
            using (UiNumber.Invariant())
                return work();
        }, cancel);

        // A worker the run's own steps started: Waiting, Leave and Drain see it until it has ended, as the rooms' (Codex P2
        // on PR 969: the referee and the read of the places ran unseen, so a closed window could let the run go under them).
        private void Track(Task task)
        {
            _started.RemoveAll(other => other.IsCompleted);
            _started.Add(task);
        }

        // Every worker a room-by-room run started, the next room's included, registered the moment it starts: Waiting, Leave
        // and Drain see each until it has ended, whatever the run was doing when Cancel or a closed window came.
        private readonly List<Task> _started = new List<Task>();

        // Whether worker parts have not ended yet: _work and the registered ones, handed out as one task. Their failures are
        // read where each room's turn comes; the combined task's own is observed here.
        private bool InFlight(out Task inFlight)
        {
            var running = _started.Where(task => !task.IsCompleted).ToList();
            if (_work != null && !_work.IsCompleted && !running.Contains(_work))
                running.Add(_work);
            if (running.Count == 0)
                inFlight = Task.CompletedTask;
            else if (running.Count == 1)
                inFlight = running[0];
            else
                inFlight = Task.WhenAll(running).ContinueWith(all => _ = all.Exception, CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return running.Count > 0;
        }

        // Off: each room is read when its turn comes, nothing ahead (tests compare the two; the answers are the same).
        internal static bool ReadAhead { get; set; } = true;

        // The room in hand: only its worker names the stage.
        private volatile int _turn;

        private void StageOf(int turn, string stage)
        {
            if (turn == _turn)
                _stage = stage;
        }

        // A run stopped with a room's worker still going (the next room's, started ahead, or a check of the layout): the run ends
        // once every one has, as it did when only the room in hand had a worker.
        private IEnumerable<string> Drain()
        {
            while (InFlight(out _))
                yield return null;
            _started.Clear();
        }

        // The zones on one voxel grid: stages 1 to 4 on a worker, stage 5 here in short steps.
        private sealed class ZoneRun
        {
            public Captured Scene;
            public ProbeSpaceAnalysis Analysis;
            public ProbeGeometryIndex Geometry;
            public List<ProbeCandidate> Candidates;
            public ProbeLayoutReport Layout;
            public List<Vector3> ReferencePoints;
            public ProbeReferenceMatch Reference;

            public List<(Vector3 a, Vector3 b)> Edges()
            {
                var result = new HashSet<Vector3>(Candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).Select(candidate => candidate.position), ExactVector3Comparer.Instance);
                return Layout.Edges.Where(edge => result.Contains(edge.a) && result.Contains(edge.b)).ToList();
            }

            public ProbeRunResult ToResult(string scenePath, IReadOnlyList<string> zones) => new ProbeRunResult
            {
                ScenePath = scenePath, Zones = zones, Analysis = Analysis, Geometry = Geometry, Sources = Scene.Snapshot.Sources, Colliders = Scene.Colliders,
                Candidates = Candidates, Layout = Layout, Edges = Edges(), ReferencePoints = ReferencePoints, Reference = Reference,
            };
        }

        private IEnumerable<string> Calculate(IReadOnlyList<string> names, ZoneRun run)
        {
            yield return "reading the scene's geometry";
            Ahead<ZoneWork> started = null;
            foreach (string step in StartZone(names, 0, zone => started = zone))
                yield return step;
            foreach (string step in Calculate(started, run))
                yield return step;
        }

        // Stages 1 to 4 of a calculation: the scene read here, the space and the candidates started on a worker. The stage
        // names reach the GUI only while the calculation is the one in hand (`turn` is _turn then).
        private ProbeCandidateSettings CandidateSettings()
        {
            var settings = _settings.Candidates();
            if (_rules.Areas != null && _rules.Areas.HasVolume)
                settings.VolumeBoxes = _rules.Areas.VolumeBoxes.ToArray();
            return settings;
        }

        private IEnumerable<string> StartZone(IReadOnlyList<string> names, int turn, Action<Ahead<ZoneWork>> take)
        {
            var token = _cancel.Token;
            var candidateSettings = CandidateSettings();
            var layoutSettings = _settings.Layout();
            var space = _settings.Space;
            var roomLight = RoomLight();
            return Start(names, scene =>
            {
                var sources = scene.Snapshot.Sources;
                StageOf(turn, TrianglesStage);
                var triangles = scene.Snapshot.BuildTriangles(token);
                var analysis = SpaceOf(names, triangles, scene, space, token, done => StageOf(turn, $"space: {done} done"));
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var notes = new List<string>();
                ProbeGeometryIndex index;
                List<ProbeCandidate> found;
                if (!analysis.Zones.Any(zone => zone.selected))
                {
                    // Every room of the run decided none (NoteStanding): nothing to put.
                    index = new ProbeGeometryIndex(triangles, token);
                    found = new List<ProbeCandidate>();
                }
                else if (roomLight != null)
                {
                    StageOf(turn, "the room's air: layers, volumes of one light, their vertices");
                    index = new ProbeGeometryIndex(triangles, token);
                    // The furniture's sizes, as the generator measures them: the spacing's walls and the layout's barriers read them.
                    ProbeCandidateGenerator.MeasureFurniture(triangles, sources, candidateSettings, token);
                    // The light is read over the geometry towards the sun too, its sources its own.
                    var lightSources = scene.Sunward?.Sources ?? sources;
                    var lightTriangles = scene.Sunward?.BuildTriangles(token);
                    var casts = ProbeLayout.ShadowCasters(lightSources);
                    found = ProbeRoomStructure.Place(analysis, triangles, index, sources, candidateSettings, roomLight, casts, scene.Lamps, notes, token, lightTriangles);
                }
                else
                {
                    StageOf(turn, "candidates: corners, openings, furniture, lamps, fill");
                    found = ProbeCandidateGenerator.Run(analysis, triangles, sources, candidateSettings, token, out index, scene.Lamps);
                }
                analysis.Timings["Candidates"] = watch.Elapsed.TotalSeconds;
                StageOf(turn, ProbeLayout.UsePointsStage);
                return new ZoneWork { Room = ProbeLayout.ReadRoom(analysis, index, sources, layoutSettings, token), Candidates = found, Notes = notes };
            }, take, lamps: true, sun: roomLight != null && roomLight.SunDirection.sqrMagnitude > 1e-6f ? roomLight : null);
        }

        // The rooms' light for their probes from the structure (ProbeRoomStructure), the sun read once for the run; null when
        // the rooms take the candidate generator's. On the main thread (ProbeRun.Sun reads the scene's lights).
        private ProbeOutdoorSettings _roomLight;
        private string _roomSun;
        private bool _roomSunNoted;

        private ProbeOutdoorSettings RoomLight()
        {
            if (!_settings.StructurePlacement)
                return null;
            if (_roomLight == null)
            {
                var light = ProbeRoomStructure.LightSettings();
                light.BakeryLightSources = _settings.BakeryLightSources;
                _roomSun = Sun(_scene, light, _rules);
                _roomLight = light;
            }
            return _roomLight;
        }

        // Bakery's lamps are read where the settings ask for them and the scene has any.
        private bool BakeryLamps() => _settings.BakeryLightSources && _objects.BakeryLights.Count > 0;

        private sealed class ZoneWork
        {
            public ProbeLayout.Room Room;
            public List<ProbeCandidate> Candidates;
            // What the room's structure reading found (ProbeRoomStructure), for the report.
            public List<string> Notes;
        }

        // A room too large for one grid at the cell asked for is taken with a coarser cell, the same in each pass: the
        // coarsest the cells of the limit allow, rounded up to the centimetre, up to CoarsestCell. Zones together are not
        // coarsened: they go one at a time instead. Filled on the workers, read when the room's turn comes.
        internal const float CoarsestCell = .25f;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, float> _coarseCells =
            new System.Collections.Concurrent.ConcurrentDictionary<string, float>(StringComparer.Ordinal);

        private ProbeSpaceAnalysis SpaceOf(IReadOnlyList<string> names, ProbeTriangle[] triangles, Captured scene, ProbeSpaceSettings space,
            CancellationToken token, Action<string> progress)
        {
            string room = names.Count == 1 ? names[0] : null;
            if (room != null && _coarseCells.TryGetValue(room, out float known))
                space = space.WithCell(known);
            while (true)
            {
                try
                {
                    var analysis = ProbeSpaceAnalysis.Run(triangles, scene.Snapshot.Sources, scene.Colliders.Triangles, scene.Selected, scene.Region, space, token, progress, _entered);
                    NoteStanding(analysis);
                    return analysis;
                }
                catch (ProbeGridTooLargeException tooLarge) when (room != null)
                {
                    float cell = CoarserCell(space.CellSize, tooLarge.Cells, tooLarge.MaxCells);
                    if (cell <= space.CellSize)
                        throw new ProbeGridTooLargeException($"{tooLarge.Message} Even at {CoarsestCell} m cells it does not fit: the room's box is too large "
                            + "for a room (a background or a whole level filed as a room?).", tooLarge.Cells, tooLarge.MaxCells);
                    space = space.WithCell(cell);
                    _coarseCells[room] = cell;
                }
            }
        }

        // The cell at which a grid of `cells` at `cell` would hold no more than `maxCells` (2 % to spare), rounded up to the
        // centimetre, at most CoarsestCell (tried even when the grid may not fit there: the next try then stays at it and fails);
        // `cell` itself when no coarser cell is left or the numbers are not known.
        internal static float CoarserCell(float cell, long cells, long maxCells)
        {
            if (cells <= 0 || maxCells <= 0 || cells <= maxCells)
                return cell;
            double wanted = cell * Math.Pow((double)cells / maxCells, 1.0 / 3.0) * 1.02;
            float coarser = (float)(Math.Ceiling(wanted * 100.0 - 1e-6) / 100.0);
            float next = Mathf.Min(coarser, CoarsestCell);
            return next <= cell + 1e-6f ? cell : next;
        }

        // The rooms calculated with a coarser cell than asked, said in the notes.
        private void NoteCoarseCells(ProbeLayoutReport layout, IEnumerable<string> rooms)
        {
            foreach (string room in rooms)
                if (_coarseCells.TryGetValue(room, out float cell))
                    layout.Notes.Add($"{room}: too large for one grid at {_settings.Space.CellSize} m: calculated at {cell} m cells (openings, corners and "
                        + "walls less exact). Split it into smaller rooms for the full precision.");
        }

        // A calculation started by StartZone, finished here.
        private IEnumerable<string> Calculate(Ahead<ZoneWork> started, ZoneRun run)
        {
            var scene = started.Take();
            var token = _cancel.Token;
            var candidateSettings = CandidateSettings();
            var work = started.Work;
            _work = work;
            while (!work.IsCompleted)
                yield return null;
            var done = work.GetAwaiter().GetResult();
            var (room, candidates) = (done.Room, done.Candidates);
            var spaceAnalysis = room.Space;

            // Stage 5 on the main thread (the tetrahedra are an editor call), the editor getting control back between its steps.
            var watchLayout = System.Diagnostics.Stopwatch.StartNew();
            // Keep the sampled player points even if a later tetrahedralization fails. No candidates are committed until
            // the whole layout succeeds; RoomByRoom uses this partial report only for the open space's guards.
            var layout = run.Layout = new ProbeLayoutReport();
            if (spaceAnalysis.Zones.Any(zone => zone.selected))
            {
                foreach (string step in ReadRoomObjects(room, scene.Snapshot.Sources))
                    yield return step;
                foreach (string step in ProbeLayout.Steps(room, candidates, candidateSettings, _tetrahedralize, layout, OnWorker))
                {
                    token.ThrowIfCancellationRequested();
                    yield return step;
                }
            }
            token.ThrowIfCancellationRequested();
            spaceAnalysis.Timings["Thinning and tetrahedra"] = watchLayout.Elapsed.TotalSeconds;
            if (done.Notes != null && done.Notes.Count > 0)
            {
                // Unprefixed: a room calculated alone gets its name before them in Combined.
                if (_roomSun != null && !_roomSunNoted)
                    layout.Notes.Add(ProbeRoomStructure.SunNote + _roomSun);
                _roomSunNoted = true;
                layout.Notes.AddRange(done.Notes);
            }
            foreach (var zone in spaceAnalysis.Zones.Where(zone => !zone.selected && NobodyStandsIn(zone.name)))
            {
                // What the space read found, so the cause stays in the report: its floor filed elsewhere, only enclosed air, no collider.
                string found = "no place the player reaches under its free air";
                if (!zone.hasFreeSeed)
                    found = "no floor with free air over it inside its box";
                else if (zone.closedToPlayer)
                    found = "only enclosed air: no collider to stand on, or no room for the pose";
                layout.Notes.Add($"{zone.name}: no probes: {NobodyStandsReason} ({found}).");
            }
            // A room the floods could not start in has no probes; say why instead of leaving it empty.
            // A room taken by its enclosed air (closedToPlayer) did start: its own note follows, and whether it is empty is read
            // from its candidates below.
            foreach (var zone in spaceAnalysis.Zones.Where(zone => zone.selected && !zone.closedToPlayer && !(zone.hasFreeSeed && zone.hasReachSeed)))
            {
                var missing = new List<string>();
                if (!zone.hasFreeSeed)
                    missing.Add("no floor with free air over it");
                if (!zone.hasReachSeed)
                    missing.Add("nowhere to stand");
                layout.Notes.Add($"{zone.name}: no place to start from inside its box ({string.Join(", ", missing)}): no probes. Its floor may be filed "
                    + "under another room, or the player may have no collider to stand on there.");
            }

            // A room the player never stands in took its enclosed air as its volume: say so, its probes are not where a player goes.
            foreach (var zone in spaceAnalysis.Zones.Where(zone => zone.selected && zone.closedToPlayer))
                layout.Notes.Add($"{zone.name}: the player stands nowhere in it (no collider to stand on, or no room for the pose); its enclosed air "
                    + "is taken as its volume, and its interior is calculated as a room's" + (zone.floorOnFurniture ? ", its floor read on its props." : "."));
            // A room that could start but still has no probes says why: its air opens to the outside, the player stands
            // nowhere under it, or what its candidates were turned down for.
            foreach (var zone in spaceAnalysis.Zones.Where(zone => zone.selected && zone.hasFreeSeed && (zone.hasReachSeed || zone.closedToPlayer)))
            {
                var own = candidates.Where(candidate => candidate.zone == zone.name).ToList();
                if (own.Any(candidate => candidate.status == ProbeCandidateStatus.Accepted))
                    continue;
                var why = new List<string>();
                if (zone.leakCells * 4 >= zone.freeCells)
                    why.Add($"{zone.leakCells} of its {zone.freeCells} free cells open to the outside, a landing or a terrace is open space for a "
                        + "Street area and Open Space");
                if (zone.reachableCells == 0)
                    why.Add($"the player stands nowhere under its free air ({zone.standingCells} standing cells elsewhere)");
                var reason = own.Where(candidate => !string.IsNullOrEmpty(candidate.reason)).GroupBy(candidate => candidate.reason)
                    .OrderByDescending(group => group.Count()).FirstOrDefault();
                if (reason != null)
                    why.Add($"{reason.Count()} of {own.Count} candidates turned down: {reason.Key}");
                layout.Notes.Add($"{zone.name}: no probes" + (why.Count > 0 ? ": " + string.Join("; ", why) + "." : ", no candidates."));
            }

            run.Scene = scene;
            run.Analysis = spaceAnalysis;
            run.Geometry = room.Geometry;
            run.Candidates = candidates;
            run.Layout = layout;
            run.ReferencePoints = ProbeSceneCapture.ReferencePoints(_scene, _rules);
            run.Reference = ProbeReferenceMatch.Match(spaceAnalysis, ProbeReferenceMatch.Within(run.ReferencePoints, _rules.Areas), candidates);
        }

        private IEnumerable<string> RoomByRoom()
        {
            // All three passes read each mesh once: passes 2 and 3 must not fail on a mesh the editor stopped letting us read.
            using (ProbeMeshReader.Session())
            {
                var rooms = new List<ProbeRoomRun>();
                ZoneRun last = null;
                bool stopped = false;
                Ahead<ZoneWork> next = null;
                for (int i = 0; i < _zones.Length && !stopped; i++)
                {
                    Room = $"room {i + 1} of {_zones.Length} ({_zones[i]})";
                    SetPass(0, i, _zones.Length);
                    _turn = i + 1;
                    if (next == null)
                    {
                        yield return "reading the room's geometry";
                        foreach (string step in StartZone(new[] { _zones[i] }, i + 1, started => next = started))
                            yield return step;
                    }
                    var current = next;
                    next = null;
                    if (i + 1 < _zones.Length && ReadAhead)
                    {
                        yield return "reading the next room's geometry";
                        foreach (string step in StartZone(new[] { _zones[i + 1] }, i + 2, started => next = started))
                            yield return step;
                    }
                    var run = new ZoneRun();
                    Exception failure = null;
                    foreach (string step in Guarded(Calculate(current, run), exception => failure = exception))
                        yield return step;
                    if (failure is OperationCanceledException)
                        stopped = true;
                    else if (failure != null)
                    {
                        // One broken room (no architecture, nowhere to stand) must not stop the other twenty.
                        UvtLog.Warn($"Light probes: {_zones[i]}: {failure.Message}");
                        rooms.Add(new ProbeRoomRun { Zone = _zones[i], Error = failure.Message, Layout = run.Layout });
                    }
                    else
                    {
                        last = run;
                        var accepted = run.Candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).ToList();
                        rooms.Add(new ProbeRoomRun
                        {
                            Zone = _zones[i],
                            Result = accepted,
                            Layout = run.Layout,
                            Reference = run.Reference,
                            Empty = accepted.Count > 0 ? null : EmptyReason(_zones[i], run.Layout),
                        });
                    }
                }

                foreach (string step in Drain())
                    yield return step;
                _turn = 0;

                // Pass 1 put together: probes merged, reference matches summed (each room against its own points).
                var done = rooms.Where(room => room.Error == null).ToList();
                // A room decided none is no room of the passes after: the second must not give it probes of its own.
                var refinedRooms = done.Where(room => !NobodyStandsIn(room.Zone)).ToList();
                var result = last != null ? last.ToResult(_scene.path, _zones) : new ProbeRunResult { ScenePath = _scene.path, Zones = _zones };
                result.Rooms = rooms;
                result.Candidates = ProbeAssembly.Merge(done.Select(room => (room.Zone, (IReadOnlyList<ProbeCandidate>)room.Result)).ToList(),
                    out result.RoomDuplicates, _settings.MinSpacing);
                result.Reference = ProbeReferenceMatch.Sum(done.Select(room => room.Reference));
                result.Edges = new List<(Vector3 a, Vector3 b)>();
                result.Interrupted = stopped;

                if (!stopped && refinedRooms.Count > 0)
                {
                    var refined = new Refinement { Candidates = new List<ProbeCandidate>(result.Candidates) };
                    Exception failure = null;
                    foreach (string step in Guarded(RefineAndMeasure(refinedRooms, refined), exception => failure = exception))
                        yield return step;
                    // Stopped there with the next room's worker started: the run ends once it has.
                    foreach (string step in Drain())
                        yield return step;
                    _turn = 0;
                    if (failure == null)
                        refined.Commit(refinedRooms, result);
                    else
                    {
                        result.Interrupted = true;
                        stopped = failure is OperationCanceledException;
                        if (!stopped)
                            UvtLog.Error("Light probes, second pass: " + failure);
                    }
                }
                result.Layout = Combined(rooms, result.RoomDuplicates, result.Candidates);
                if (!stopped)
                    AddRoomCentres(result.Candidates, result.Layout);
                Result = result;
                if (stopped)
                    throw new OperationCanceledException();
            }
        }

        // Passes 2 and 3 work on their own copies; the rooms get them only when every room is through.
        private sealed class Refinement
        {
            public List<ProbeCandidate> Candidates;
            public readonly List<ProbeLayoutReport> Refined = new List<ProbeLayoutReport>();
            public readonly List<ProbeLayoutReport> Final = new List<ProbeLayoutReport>();
            // The links of the one set every room is measured on in pass 3, each once.
            public List<(Vector3 a, Vector3 b)> Edges = new List<(Vector3 a, Vector3 b)>();

            public void Commit(List<ProbeRoomRun> rooms, ProbeRunResult result)
            {
                for (int i = 0; i < rooms.Count; i++)
                {
                    rooms[i].Refined = Refined[i];
                    rooms[i].Final = Final[i];
                }
                result.Candidates = Candidates;
                var positions = new HashSet<Vector3>(Candidates.Select(candidate => candidate.position), ExactVector3Comparer.Instance);
                result.Edges = Edges.Where(edge => positions.Contains(edge.a) && positions.Contains(edge.b)).ToList();
            }
        }

        private IEnumerable<string> RefineAndMeasure(List<ProbeRoomRun> rooms, Refinement refined)
        {
            var token = _cancel.Token;
            var candidateSettings = CandidateSettings();
            var layoutSettings = _settings.Layout();
            var space = _settings.Space;
            // A room's space and triangles do not depend on the probes the rooms before it changed: the next room's are
            // worked out while this one is refined (Ahead).
            Ahead<ProbeLayout.Room> nextSpace = null;
            IEnumerable<string> StartSpace(int room)
            {
                return Start(new[] { rooms[room].Zone }, scene =>
                {
                    var watch = ProbeTimings.Measure(ProbeTimings.Space);
                    StageOf(room + 1, "the room's space");
                    var triangles = scene.Snapshot.BuildTriangles(token);
                    var analysis = SpaceOf(new[] { rooms[room].Zone }, triangles, scene, space, token, null);
                    var index = new ProbeGeometryIndex(triangles, token);
                    // The layout asks along the axes too, on the main thread: the tree those rays go to is built here.
                    token.ThrowIfCancellationRequested();
                    index.Ready();
                    watch.Dispose();
                    StageOf(room + 1, ProbeLayout.UsePointsStage);
                    return ProbeLayout.ReadRoom(analysis, index, scene.Snapshot.Sources, layoutSettings, token);
                }, space => nextSpace = space);
            }
            for (int i = 0; i < rooms.Count; i++)
            {
                string zone = rooms[i].Zone;
                Room = $"assembly: room {i + 1} of {rooms.Count} ({zone})";
                SetPass(1, i, rooms.Count);
                _turn = i + 1;
                if (nextSpace == null)
                {
                    yield return "reading the room's geometry";
                    token.ThrowIfCancellationRequested();
                    foreach (string step in StartSpace(i))
                        yield return step;
                }
                var started = nextSpace;
                nextSpace = null;
                if (i + 1 < rooms.Count && ReadAhead)
                {
                    yield return "reading the next room's geometry";
                    token.ThrowIfCancellationRequested();
                    foreach (string step in StartSpace(i + 1))
                        yield return step;
                }
                var scene = started.Take();
                var work = started.Work;
                _work = work;
                while (!work.IsCompleted)
                    yield return null;
                var read = work.GetAwaiter().GetResult();
                foreach (string step in ReadRoomObjects(read, scene.Snapshot.Sources))
                    yield return step;
                var layout = new ProbeLayoutReport();
                foreach (string step in ProbeAssembly.RefineRoom(zone, read, refined.Candidates, candidateSettings, _tetrahedralize, layout, OnWorker))
                {
                    token.ThrowIfCancellationRequested();
                    yield return step;
                }
                refined.Refined.Add(layout);
            }

            // The set is the same for every room now: its tetrahedra, their lookup and edges are made once. Unity's call is made
            // here; the rest and each room's measure on a worker, one room after another: the lookup fills its cells as it is
            // asked, for one thread at a time.
            Func<ProbeLayout.Prepared> preparing = null;
            ProbeLayout.Prepared prepared = null;
            Ahead<ProbeGeometryIndex> nextTriangles = null;
            IEnumerable<string> StartTriangles(int room) =>
                Start(new[] { rooms[room].Zone }, scene => new ProbeGeometryIndex(scene.Snapshot.BuildTriangles(token), token),
                    triangles => nextTriangles = triangles, colliders: false);
            for (int i = 0; i < rooms.Count; i++)
            {
                string zone = rooms[i].Zone;
                Room = $"final check: room {i + 1} of {rooms.Count} ({zone})";
                SetPass(2, i, rooms.Count);
                _turn = i + 1;
                yield return "the room's triangles";
                token.ThrowIfCancellationRequested();
                if (nextTriangles == null)
                    foreach (string step in StartTriangles(i))
                        yield return step;
                var started = nextTriangles;
                nextTriangles = null;
                if (i + 1 < rooms.Count && ReadAhead)
                {
                    yield return "the next room's triangles";
                    token.ThrowIfCancellationRequested();
                    foreach (string step in StartTriangles(i + 1))
                        yield return step;
                }
                var scene = started.Take();
                var work = started.Work;
                _work = work;
                while (!work.IsCompleted)
                    yield return null;
                var geometry = work.GetAwaiter().GetResult();
                yield return "coverage and leaks on the final set";
                token.ThrowIfCancellationRequested();
                var own = refined.Refined[i];
                preparing ??= ProbeLayout.Preparing(refined.Candidates, layoutSettings, _tetrahedralize);
                foreach (string step in OnWorker(() =>
                         {
                             var set = prepared ?? preparing();
                             var report = ProbeLayout.MeasureAt(own.Points, geometry, scene.Snapshot.Sources, own.DoorLeaves, set, layoutSettings);
                             FinalRoomMeasured?.Invoke();
                             return (set, report);
                         }, measure =>
                         {
                             prepared = measure.set;
                             refined.Edges = prepared.UniqueEdges;
                             refined.Final.Add(measure.report);
                         }))
                    yield return step;
            }
            token.ThrowIfCancellationRequested();
            _passBase = 1f;
            _passSpan = 0f;
        }

        // The report of a room-by-room run: the final measurement of each room where pass 3 ran, else the room's own (marked).
        internal static bool HasProbes(IReadOnlyList<ProbeCandidate> committed, string zone) =>
            committed != null && committed.Any(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.zone == zone);

        // committed: the set as it stands after the second pass, which may have given an empty room probes of its own.
        // A room's note in the combined report, under its name; the rooms' sun, read once for the run and carried by the first
        // room calculated, stands for them all.
        private static string RoomNote(string zone, string note) =>
            note.StartsWith(ProbeRoomStructure.SunNote, StringComparison.Ordinal) ? note : $"{zone}: {note}";

        private ProbeLayoutReport Combined(List<ProbeRoomRun> rooms, int duplicates, IReadOnlyList<ProbeCandidate> committed = null)
        {
            var layout = new ProbeLayoutReport();
            var done = rooms.Where(room => room.Error == null).ToList();
            foreach (var room in done)
            {
                var part = room.Final ?? room.Refined ?? room.Layout;
                var own = room.Refined ?? room.Layout;
                layout.Merged += own.Merged;
                layout.Thinned += own.Thinned;
                layout.Optimized += own.Optimized;
                layout.Context += own.Context;
                layout.AddedCoverage += own.AddedCoverage;
                layout.AddedIsolation += own.AddedIsolation;
                layout.Iterations = Mathf.Max(layout.Iterations, own.Iterations);
                layout.Tetrahedra = Mathf.Max(layout.Tetrahedra, part.Tetrahedra);
                // Pass 3 measures every room on the tetrahedra of the one final set: the same count each time, not a sum.
                layout.Stretched = room.Final != null ? Mathf.Max(layout.Stretched, part.Stretched) : layout.Stretched + part.Stretched;
                layout.Outside += part.Outside;
                layout.Leaking += part.Leaking;
                layout.MaxLeak = Mathf.Max(layout.MaxLeak, part.MaxLeak);
                layout.MeanLeak += part.MeanLeak * part.Points.Count;
                // `worst` indexes the room's own candidate list, so it is left out.
                layout.Points.AddRange(part.Points.Select(point => new ProbeUsePoint { position = point.position, zone = point.zone, name = point.name, own = point.own,
                    ownRenderers = point.ownRenderers, inside = point.inside, leak = point.leak }));
                layout.DoorLeaves.AddRange(own.DoorLeaves.Except(layout.DoorLeaves).ToList());
                // Pass 2 lays the room out anew: what pass 1 read of its air's structure would be lost with it.
                if (room.Refined != null && room.Layout != null)
                    layout.Notes.AddRange(room.Layout.Notes.Where(note => note.StartsWith(ProbeRoomStructure.NotePrefix, StringComparison.Ordinal))
                        .Select(note => RoomNote(room.Zone, note)));
                layout.Notes.AddRange(own.Notes.Where(note => !note.StartsWith("Prediction error", StringComparison.Ordinal)).Select(note => RoomNote(room.Zone, note)));
                // Pass 2's layout is new: the reason pass 1 gave for an empty room would be lost with it.
                if (room.Empty != null && room.Refined != null && !HasProbes(committed, room.Zone))
                    layout.Notes.Add(room.Empty);
                if (room.Final == null && !NobodyStandsIn(room.Zone))
                    layout.Notes.Add($"{room.Zone}: the final check on the assembled set was not made (stopped); the numbers are of the room's own calculation.");
            }
            layout.EdgesThroughWalls = LinksThroughWalls(done);
            layout.MeanLeak /= Mathf.Max(1, layout.Points.Count);
            layout.Notes.AddRange(rooms.Where(room => room.Error != null).Select(room => $"{room.Zone}: not calculated, {room.Error}"));
            NoteCoarseCells(layout, rooms.Where(room => room.Error == null).Select(room => room.Zone));
            int foreign = done.Sum(room => room.Foreign);
            layout.Notes.Insert(0, $"Put together from {done.Count} rooms calculated one at a time; copies and too close probes of neighbouring runs removed: {duplicates}"
                + (foreign > 0 ? $", probes outside the reachable volume of their own room: {foreign}" : "") + "; the second pass ran with the neighbours' real probes.");
            return layout;
        }

        // The links through walls of rooms put together. Pass 3 measures every room on the links of the one final set, each against
        // the walls round its own room: one through the wall two rooms share is met in both, and is one link. A room without that
        // measure has the links of its own calculation.
        internal static int LinksThroughWalls(IReadOnlyList<ProbeRoomRun> rooms)
        {
            var blocked = new HashSet<int>(rooms.Where(room => room.Final != null).SelectMany(room => room.Final.BlockedEdges));
            return blocked.Count + rooms.Where(room => room.Final == null).Sum(room => (room.Refined ?? room.Layout).EdgesThroughWalls);
        }

        // Why a room calculated alone put no probe: the note its calculation wrote, else a plain line saying it left no reason.
        internal static string EmptyReason(string zone, ProbeLayoutReport layout)
        {
            // The room's own zone is the one selected in its run; its notes name it as the space read it.
            var note = layout?.Notes.FirstOrDefault(line => line.StartsWith(zone + ": no ", StringComparison.Ordinal))
                ?? layout?.Notes.FirstOrDefault(line => line.Contains(": no probes") || line.Contains(": no place to start from"));
            return note ?? $"{zone}: no probes, and its calculation gave no reason: its box may hold no free space of its own, or the room "
                + "was not found in the space read for it.";
        }

        // The steps of another sequence, an exception of theirs handed to failed instead of thrown: the caller goes on.
        private static IEnumerable<string> Guarded(IEnumerable<string> steps, Action<Exception> failed)
        {
            using (var enumerator = steps.GetEnumerator())
            {
                while (true)
                {
                    bool more;
                    try
                    {
                        more = enumerator.MoveNext();
                    }
                    catch (Exception exception)
                    {
                        failed(exception);
                        more = false;
                    }
                    if (!more)
                        yield break;
                    yield return enumerator.Current;
                }
            }
        }
    }
}
