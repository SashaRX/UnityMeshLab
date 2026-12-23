// ProbeDraft.cs — the probes between a calculation and a LightProbeGroup: edited by hand (Undo works on this object) and
// kept per scene under Library/. A recalculation replaces only the generated probes nobody touched: added, moved, imported
// and pinned probes stay, and a place a probe was deleted from stays empty.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal enum ProbeDraftOrigin
    {
        Generated,
        Added,
        Moved,
        Imported,
    }

    [Serializable]
    internal sealed class ProbeDraftEntry
    {
        public Vector3 position;
        // Where the generator put it: a generated probe the user deleted or moved is not brought back by a recalculation.
        public Vector3 generatedAt;
        public ProbeCandidatePurpose purpose;
        public ProbeDraftOrigin origin;
        public bool pinned;
        public string zone;
        public string sourceRoom;
        public Vector3 sourceRoomPoint;
        public string reason;

        public ProbeDraftEntry Copy() => (ProbeDraftEntry)MemberwiseClone();
    }

    internal sealed class ProbeDraft : ScriptableObject
    {
        // A recalculated probe this close to a kept one, to the original place of a moved one or to a deleted one is not added.
        public const float SameSpot = .1f;
        // A probe written to a group and read back this close stands where it stood: the group's transform rounds a little.
        public const float SamePlace = .001f;
        // A probe at a room's opening stands a little past the room's box (the far side of a door is the neighbour's).
        public const float RoomBoxMargin = .5f;
        // A neighbour's own probe this close to the far side of an opening means the neighbour was calculated there.
        public const float NeighbourReach = 4f;

        public string scenePath;
        public List<ProbeDraftEntry> probes = new List<ProbeDraftEntry>();
        public List<Vector3> deleted = new List<Vector3>();
        // Serialized with the probes so Undo, Redo and a saved draft restore their calculation together.
        public string takenResultId;
        // The measurement after a bake the draft was last changed from (ProbeBakedPrediction.Measurement.id), the baked probes it
        // took out and the gaps it added a probe at (from × the bake's count + to). Serialized with the probes, so Undo and Redo
        // restore them together; not saved to the file: a measurement lives as long as the editor.
        public string predictionId;
        public List<int> predictionTakenOut = new List<int>();
        public List<long> predictionAddedGaps = new List<long>();
        // Unity records this reference in the same Undo snapshot as the probes, including in untitled scenes.
        public LightProbeGroup writeTarget;
        // Bumped on every change, so cached checks know when to run again.
        [NonSerialized] public int version;
        // The number of the last edit, in the Undo snapshot with the probes, and the one this draft last stood at: another
        // number after an Undo or a Redo means that the step was the draft's.
        [SerializeField] private int edit;
        [NonSerialized] private int knownEdit;
        // The scene's file was there and could not be read (held by another program): the first save keeps it aside.
        [NonSerialized] private bool _keepOldFile;
        // What the file at savedFile holds: this draft at savedVersion, its write target and taken result then. A copy made by
        // Instantiate has no file of its own yet (savedFile null).
        [NonSerialized] private string savedFile;
        [NonSerialized] private int savedVersion;
        [NonSerialized] private LightProbeGroup savedTarget;
        [NonSerialized] private string savedResultId;
        // The write target as the file names it (NameTarget).
        [NonSerialized] private LightProbeGroup namedTarget;
        [NonSerialized] private string targetId = "", targetPath = "";
        [NonSerialized] private string savedTargetId = "";
        // The write of this draft under way on a worker (BeginSave), null while none is.
        [NonSerialized] private ProbeDraftWrite writing;

        // A copy and a draft that lived through a script reload stand where their numbers say.
        void OnEnable() => knownEdit = edit;

        /// <summary>An edit was made: called between the edit's Undo.RecordObject and the end of its event.</summary>
        public void Edited() => edit = knownEdit = knownEdit + 1;

        /// <summary>Whether the Undo or the Redo just made was a step of this draft; asked again, it is not.</summary>
        public bool TookUndo()
        {
            if (edit == knownEdit)
                return false;
            knownEdit = edit;
            return true;
        }

        public static ProbeDraft Create(string scenePath)
        {
            var draft = CreateInstance<ProbeDraft>();
            draft.hideFlags = HideFlags.DontSave;
            draft.scenePath = scenePath;
            return draft;
        }

        public int Count(ProbeDraftOrigin origin) => probes.Count(probe => probe.origin == origin);

        // Returns how many generated probes came in.
        // Whether a probe is the open space's calculation's: its places, and the centre of a moving object outside the rooms
        // (filed under no room; one in a room is the room's).
        internal static bool OfOpenSpace(ProbeCandidatePurpose purpose, string zone) => ProbeResultSummary.IsOpenSpace(purpose)
            || purpose == ProbeCandidatePurpose.MovingCentre && string.IsNullOrEmpty(zone);

        // The rooms' result and the open space's are two calculations over one draft: each replaces its own probes only.
        // rooms: the rooms the calculation took, each with the box it was calculated in. Only their generated probes are replaced: a
        // room calculated alone leaves the others, and so does another room of the same name elsewhere (outside the box). Null:
        // every room's generated probes are replaced. resolveZone: the key of a room an earlier draft filed a probe under by
        // name (or by an old key), resolved against every room in the scene before deciding ownership: two neighbours may share
        // both an old key and the space at a door. An outside probe of an opening belongs to the room it was made for.
        // everyRoom: the boxes of every room of the scene, calculated or not. With them a probe opened from a group (Imported,
        // which carries no room and no purpose) is replaced where the calculation works: in the boxes of the rooms it took, and
        // for the open space outside every room's box and where openSpaceScope says the open space was calculated (its region,
        // less its volume's outside and the excluded areas; null: everywhere). A pinned one stays, one moved by hand is the
        // user's (Move), and every one stays while the boxes are not given. roomsScope: where the rooms were calculated
        // (the calculation's volume; null: all of each room).
        public int TakeResult(IEnumerable<ProbeCandidate> result, bool openSpace = false, string resultId = null,
            IEnumerable<(string room, ProbeTurnedBox box)> rooms = null, Func<string, Vector3, string> resolveZone = null,
            IEnumerable<ProbeTurnedBox> everyRoom = null, Func<Vector3, bool> openSpaceScope = null, Func<Vector3, bool> roomsScope = null) =>
            Take(resultId, resolveZone, (result, new Half(openSpace, rooms, everyRoom, openSpace ? openSpaceScope : roomsScope)));

        // A calculation of rooms and the open space after them (ProbeRunResult.WithOpenSpace): both halves' own generated probes
        // go before either half's new ones come in, so an old probe of one half does not keep out a new one of the other at the
        // same spot and then leave with its half.
        public int TakeResults(IEnumerable<ProbeCandidate> roomsResult, IEnumerable<(string room, ProbeTurnedBox box)> rooms,
            IEnumerable<ProbeCandidate> openSpaceResult, string resultId = null, Func<string, Vector3, string> resolveZone = null,
            IEnumerable<ProbeTurnedBox> everyRoom = null, Func<Vector3, bool> openSpaceScope = null, Func<Vector3, bool> roomsScope = null)
        {
            var every = everyRoom?.ToList();
            return Take(resultId, resolveZone, (roomsResult, new Half(false, rooms, every, roomsScope)), (openSpaceResult, new Half(true, null, every, openSpaceScope)));
        }

        // What the open space calculated after these rooms stands beside once the result is taken: the room probes a Take keeps
        // (of the rooms not calculated, and the user's edits in those calculated), and the places where a new room probe will not
        // be taken (beside a kept probe, where a moved probe was generated, where one was deleted).
        // `replaced`: by calculated room, its probes that go only because it is calculated: they stay when its calculation fails
        // (Take replaces only the rooms that came out), each marked when it stands at an opening (ProbeRun.OpeningPurpose), so the
        // open space's checks around the room's openings keep it. `neighbours`: by room, the kept probes Take weighs a new probe of a room
        // not calculated against (one within NeighbourReach of them is not taken).
        public (List<ProbeDraftEntry> kept, List<Vector3> refused, Dictionary<string, List<(Vector3 position, bool opening)>> replaced,
            Dictionary<string, List<Vector3>> neighbours) BesideRooms(
            IEnumerable<(string room, ProbeTurnedBox box)> rooms, Func<string, Vector3, string> resolveZone = null,
            IEnumerable<ProbeTurnedBox> everyRoom = null, Func<Vector3, bool> volume = null)
        {
            var list = rooms.ToList();
            var every = everyRoom?.ToList();
            // volume: the calculation's volume, known before the run: a group's probe outside it stays, as Take will leave it.
            var boxes = every == null ? null : new ProbeBoxSet(every.Select(box => box.Grown(RoomBoxMargin)).ToList());
            Func<Vector3, bool> outside = volume == null || boxes == null ? (Func<Vector3, bool>)null
                : point => volume(point) && !boxes.Any(point);
            var calculated = new Half(false, list, every, volume);
            var others = new Half(true, null, every, outside);
            var replaced = new Dictionary<string, List<(Vector3 position, bool opening)>>();
            foreach (string room in list.Select(room => room.room).Distinct())
                replaced[room] = new List<(Vector3 position, bool opening)>();
            var stays = Split(calculated, others, resolveZone, replaced);
            var refused = stays.Select(probe => probe.position)
                .Concat(stays.Where(probe => probe.origin == ProbeDraftOrigin.Moved).Select(probe => probe.generatedAt))
                .Concat(deleted).ToList();
            var neighbours = stays.Where(probe => probe.origin != ProbeDraftOrigin.Added)
                .Select(probe => (room: Resolve(resolveZone, probe.zone, probe.position), probe.position))
                .Where(probe => probe.room != null)
                .GroupBy(probe => probe.room).ToDictionary(group => group.Key, group => group.Select(probe => probe.position).ToList());
            return (stays.Where(probe => !OfOpenSpace(probe.purpose, probe.zone)).ToList(), refused, replaced, neighbours);
        }

        // The probes both halves keep; those the open space keeps and a room's calculation takes go into `replaced` under that
        // room. Each probe is asked once, with the rooms whose calculation takes it (a half of each room alone, asked of every
        // probe, was the rooms times the probes times the boxes: seconds of the editor on a level's draft).
        private List<ProbeDraftEntry> Split(Half calculated, Half others, Func<string, Vector3, string> resolveZone,
            Dictionary<string, List<(Vector3 position, bool opening)>> replaced)
        {
            var stays = new List<ProbeDraftEntry>();
            var goes = new List<string>();
            foreach (var probe in probes.Where(probe => others.Keeps(probe, resolveZone)))
            {
                calculated.GoesWith(probe, resolveZone, goes);
                if (goes.Count == 0)
                    stays.Add(probe);
                else if (!OfOpenSpace(probe.purpose, probe.zone))
                    goes.ForEach(room => replaced[room].Add((probe.position, ProbeRun.OpeningPurpose(probe.purpose))));
            }
            return stays;
        }

        // The probes an open space calculated alone is checked with, as Unity will join them: the rooms' and the user's, without
        // the ones opened from a group that give way to its result outside every room's box (Take Result takes them out: a
        // result measured with them is not the set the draft holds after). `everyRoom` as Take Result is given it.
        public List<Vector3> BesideOpenSpace(IEnumerable<ProbeTurnedBox> everyRoom = null)
        {
            var half = new Half(true, null, everyRoom);
            return probes.Where(probe => !OfOpenSpace(probe.purpose, probe.zone) && half.Keeps(probe, null)).Select(probe => probe.position).ToList();
        }

        // Where an open space calculated alone will have no new probe taken: beside a probe its Take keeps, where a moved one was
        // generated, where one was deleted (as BesideRooms' `refused`).
        public List<Vector3> RefusedBesideOpenSpace(IEnumerable<ProbeTurnedBox> everyRoom = null)
        {
            var half = new Half(true, null, everyRoom);
            var stays = probes.Where(probe => half.Keeps(probe, null)).ToList();
            return stays.Select(probe => probe.position)
                .Concat(stays.Where(probe => probe.origin == ProbeDraftOrigin.Moved).Select(probe => probe.generatedAt))
                .Concat(deleted).ToList();
        }

        // One half of a result: the open space's, or the rooms' with the boxes they were calculated in (null: every room).
        private sealed class Half
        {
            public readonly bool openSpace;
            public readonly List<(string room, ProbeTurnedBox box)> taken;
            public readonly HashSet<string> takenNames;

            // The boxes of every room of the scene (null: not given), each grown by the margin.
            private readonly ProbeBoxSet _everyRoom;
            // The same boxes and the taken rooms' as they are, with no margin: a place in a room's own box is that room's.
            private readonly ProbeBoxSet _everyRoomOwn;
            private readonly ProbeBoxSet _takenOwn;
            // The taken rooms' boxes with the margin, as `taken` lists them.
            private readonly ProbeBoxSet _takenGrown;
            // Where this half was calculated beyond the rooms' boxes: the open space's region, the rooms' volume (null: no limit).
            private readonly Func<Vector3, bool> _scope;
            // The boxes that hold the point asked about, read again at each question.
            private readonly List<int> _holding = new List<int>();

            public Half(bool openSpace, IEnumerable<(string room, ProbeTurnedBox box)> rooms, IEnumerable<ProbeTurnedBox> everyRoom = null,
                Func<Vector3, bool> scope = null)
            {
                _scope = scope;
                this.openSpace = openSpace;
                var own = rooms != null && !openSpace ? rooms.ToList() : null;
                taken = own?.Select(room => (room.room, box: room.box.Grown(RoomBoxMargin))).ToList();
                takenNames = taken != null ? new HashSet<string>(taken.Select(room => room.room)) : null;
                var every = everyRoom?.ToList();
                _everyRoom = every == null ? null : new ProbeBoxSet(every.Select(box => box.Grown(RoomBoxMargin)).ToList());
                _everyRoomOwn = every == null ? null : new ProbeBoxSet(every);
                _takenOwn = own == null ? null : new ProbeBoxSet(own.Select(room => room.box).ToList());
                _takenGrown = taken == null ? null : new ProbeBoxSet(taken.Select(room => room.box).ToList());
            }

            // Whether this half's calculation works where a probe with no room of its own stands (one opened from a group): in
            // a box of the rooms taken, or for the open space outside every room's box. False while the boxes are not given.
            private bool WorksAt(Vector3 point)
            {
                if (_everyRoom == null)
                    return false;
                if (openSpace)
                    // The open space's own scope knows the rooms it left out (a room it was opened into by selection is its own).
                    return _scope != null ? _scope(point) : !_everyRoom.Any(point);
                if (_scope != null && !_scope(point))
                    return false;
                return taken != null ? InTaken(point) : _everyRoom.Any(point);
            }

            // In a room taken: in its own box, or within the margin around it and in no room's own box (a wall's thickness, an
            // opening). A place half a metre into the room next door is that room's: nothing was calculated there.
            private bool InTaken(Vector3 point) =>
                _takenOwn.Any(point) || _takenGrown.Any(point) && !_everyRoomOwn.Any(point);

            public bool InCalculatedRoom(string room, Vector3 point)
            {
                if (room == null)
                    return false;
                _holding.Clear();
                _takenGrown.All(point, _holding);
                foreach (int index in _holding)
                    if (taken[index].room == room)
                        return true;
                return false;
            }

            // Whether a Take of this half leaves the probe: the user's, pinned, the other half's, or outside the rooms calculated.
            // A probe opened from a group stays only where no calculation works: left with the new probes it doubled them (on
            // Level_Plan a written group opened in the draft, 7 542 probes, and a calculation over it: 11 197 probes, 2 648 pairs
            // closer than 0.6 m).
            public bool Keeps(ProbeDraftEntry probe, Func<string, Vector3, string> resolveZone) =>
                FromGroup(probe) ? !WorksAt(probe.position) : KeepsOwn(probe, resolveZone);

            // A probe opened from a group that gives way where a calculation works.
            private bool FromGroup(ProbeDraftEntry probe) => probe.origin == ProbeDraftOrigin.Imported && !probe.pinned && _everyRoom != null;

            // Not a generated probe of this half's own: the user's, pinned, the other half's.
            private bool NotOwn(ProbeDraftEntry probe) =>
                probe.origin != ProbeDraftOrigin.Generated || probe.pinned || OfOpenSpace(probe.purpose, probe.zone) != openSpace;

            // The room a generated probe is of and the point that says so: an outside probe of an opening by the room it was made for.
            private static string RoomOf(ProbeDraftEntry probe, Func<string, Vector3, string> resolveZone, out Vector3 point)
            {
                bool outside = ProbeCandidateGenerator.IsOutside(probe.purpose);
                point = outside ? probe.sourceRoomPoint : probe.position;
                return Resolve(resolveZone, outside ? probe.sourceRoom : probe.zone, point);
            }

            private bool KeepsOwn(ProbeDraftEntry probe, Func<string, Vector3, string> resolveZone) =>
                NotOwn(probe) || taken != null && !InCalculatedRoom(RoomOf(probe, resolveZone, out var point), point);

            // The rooms taken whose calculation alone would take the probe out: `into` as a half of each room alone would
            // answer Keeps with no, the probe asked once for all of them. None: this half keeps the probe.
            public void GoesWith(ProbeDraftEntry probe, Func<string, Vector3, string> resolveZone, List<string> into)
            {
                into.Clear();
                if (taken == null)
                    return;
                if (FromGroup(probe))
                    TakenAt(probe.position, into);
                else if (!NotOwn(probe))
                {
                    string room = RoomOf(probe, resolveZone, out var point);
                    if (InCalculatedRoom(room, point))
                        into.Add(room);
                }
            }

            // The rooms taken that work at a point (InTaken, by room).
            private void TakenAt(Vector3 point, List<string> into)
            {
                if (_scope != null && !_scope(point))
                    return;
                _holding.Clear();
                _takenOwn.All(point, _holding);
                // Within the margin only where no room's own box holds the place.
                if (!_everyRoomOwn.Any(point))
                    _takenGrown.All(point, _holding);
                foreach (int index in _holding)
                    if (!into.Contains(taken[index].room))
                        into.Add(taken[index].room);
            }
        }

        private static string Resolve(Func<string, Vector3, string> resolveZone, string room, Vector3 point) =>
            resolveZone == null ? room : resolveZone(room, point);

        private int Take(string resultId, Func<string, Vector3, string> resolveZone,
            params (IEnumerable<ProbeCandidate> result, Half half)[] halves)
        {
            var kept = probes.Where(probe => halves.All(part => part.half.Keeps(probe, resolveZone))).ToList();
            // A room calculated alone also gives the far side of its openings, in the neighbours: taken only where the neighbour has no
            // calculated probes of its own nearby, else they would crowd its probes (near, not by name: another room of the
            // neighbour's name elsewhere does not count).
            var keptCalculated = kept.Where(probe => probe.origin != ProbeDraftOrigin.Added).ToLookup(probe => Resolve(resolveZone, probe.zone, probe.position));
            var fresh = new List<ProbeDraftEntry>();
            // The result's own probes are kept apart too: two of one calculation on one spot went into the draft and on into the
            // written group as a duplicate (209 on Level_Plan).
            var freshSpots = new ProbeOutdoorOptimizer.SpatialSet(Enumerable.Empty<Vector3>(), SameSpot);
            // Where no new probe is taken: beside a kept probe, where a moved one was generated, where one was deleted. By
            // cells: each new probe asked of every kept one was the result times the draft.
            var keptSpots = new ProbeOutdoorOptimizer.SpatialSet(kept.Select(probe => probe.position)
                .Concat(kept.Where(probe => probe.origin == ProbeDraftOrigin.Moved).Select(probe => probe.generatedAt)).Concat(deleted), SameSpot);
            foreach (var (result, half) in halves)
            {
                foreach (var candidate in result)
                {
                    var at = candidate.position;
                    if (half.taken != null && (ProbeCandidateGenerator.IsOutside(candidate.purpose)
                        ? !half.InCalculatedRoom(candidate.sourceRoom, candidate.sourceRoomPoint)
                        : candidate.zone != null && !half.takenNames.Contains(candidate.zone)
                            && keptCalculated[candidate.zone].Any(probe => (probe.position - at).sqrMagnitude < NeighbourReach * NeighbourReach)))
                        continue;
                    if (keptSpots.Near(at) || freshSpots.Near(at))
                        continue;
                    freshSpots.Add(at);
                    fresh.Add(new ProbeDraftEntry
                    {
                        position = at, generatedAt = at, purpose = candidate.purpose, origin = ProbeDraftOrigin.Generated,
                        zone = candidate.zone, sourceRoom = candidate.sourceRoom, sourceRoomPoint = candidate.sourceRoomPoint, reason = candidate.reason,
                    });
                }
            }
            probes = kept.Concat(fresh).ToList();
            takenResultId = resultId;
            version++;
            return fresh.Count;
        }

        // Every place a deleted probe stood stays empty on recalculation: where the generator put it and where the user had
        // moved it, and the place of a deleted added or imported probe too.
        public void Delete(IEnumerable<int> indices)
        {
            foreach (int index in indices.Distinct().OrderByDescending(index => index))
            {
                var probe = probes[index];
                if (probe.origin == ProbeDraftOrigin.Generated || probe.origin == ProbeDraftOrigin.Moved)
                    deleted.Add(probe.generatedAt);
                if (probe.origin != ProbeDraftOrigin.Generated)
                    deleted.Add(probe.position);
                probes.RemoveAt(index);
            }
            version++;
        }

        public void Move(IEnumerable<int> indices, Vector3 delta)
        {
            foreach (int index in indices)
            {
                var probe = probes[index];
                probe.position += delta;
                if (probe.origin == ProbeDraftOrigin.Generated)
                    probe.origin = ProbeDraftOrigin.Moved;
                // One opened from a group and moved by hand is the user's own from here: a calculation no longer replaces it.
                else if (probe.origin == ProbeDraftOrigin.Imported)
                    probe.origin = ProbeDraftOrigin.Added;
            }
            version++;
        }

        // Pins the chosen probes, or unpins them when every one is pinned already.
        public void TogglePin(IEnumerable<int> indices)
        {
            var chosen = indices.Select(index => probes[index]).ToList();
            bool pin = chosen.Any(probe => !probe.pinned);
            foreach (var probe in chosen)
                probe.pinned = pin;
            version++;
        }

        // Whether a probe stands under a room that is not one of these keys (RebindZones would look at it).
        public static bool NeedsRebind(IEnumerable<ProbeDraftEntry> entries, ProbeZoneKeys keys) =>
            entries.Any(probe => !string.IsNullOrEmpty(probe.zone) && !keys.IsKey(probe.zone)
                || !string.IsNullOrEmpty(probe.sourceRoom) && !keys.IsKey(probe.sourceRoom));

        // Files each probe under a room of the scene by its key (ProbeZoneKeys): a probe of an earlier draft carries the room's
        // name only, and a building renamed changes the keys of its rooms. A probe the scene's rooms do not decide (no room of
        // its name, or between two of them) keeps what it had and is counted in undecided. Probes already under a key stay.
        // The room an outside probe of an opening belongs to is filed the same way, by the point it was made for.
        // Returns how many probes changed room.
        public int RebindZones(ProbeZoneKeys keys, IReadOnlyDictionary<string, Bounds> rooms, out int undecided)
        {
            undecided = 0;
            int changed = 0;
            foreach (var probe in probes)
            {
                if (!string.IsNullOrEmpty(probe.sourceRoom) && !keys.IsKey(probe.sourceRoom))
                {
                    string owner = keys.Resolve(probe.sourceRoom, probe.sourceRoomPoint, rooms);
                    if (owner != null)
                    {
                        probe.sourceRoom = owner;
                        changed++;
                    }
                }
                if (string.IsNullOrEmpty(probe.zone) || keys.IsKey(probe.zone))
                    continue;
                string key = keys.Resolve(probe.zone, probe.position, rooms);
                if (key == null)
                {
                    undecided++;
                    continue;
                }
                probe.zone = key;
                changed++;
            }
            if (changed > 0)
                version++;
            return changed;
        }

        public int Add(Vector3 position, string zone)
        {
            probes.Add(new ProbeDraftEntry
            {
                position = position, generatedAt = position, purpose = ProbeCandidatePurpose.Manual, origin = ProbeDraftOrigin.Added, pinned = true, zone = zone,
                reason = "Added by hand",
            });
            version++;
            return probes.Count - 1;
        }

        // Takes probes out without keeping their places empty (unlike Delete): a recalculation of their room fills it again.
        public int Remove(IEnumerable<int> indices)
        {
            var gone = new HashSet<int>(indices.Where(index => index >= 0 && index < probes.Count));
            probes = probes.Where((_, index) => !gone.Contains(index)).ToList();
            version++;
            return gone.Count;
        }

        public void Clear()
        {
            takenResultId = null;
            writeTarget = null;
            probes.Clear();
            deleted.Clear();
            version++;
        }

        // Replaces the draft with the probes of an existing group (another tool's, or one written before), to edit and write back.
        public void Import(LightProbeGroup group)
        {
            writeTarget = group;
            probes = group.probePositions.Select(local => group.transform.TransformPoint(local)).Select((position, i) => new ProbeDraftEntry
            {
                position = position,
                generatedAt = position,
                purpose = ProbeCandidatePurpose.Manual,
                origin = ProbeDraftOrigin.Imported,
                reason = $"From the group {group.name}, probe {i}",
            }).ToList();
            takenResultId = null;
            deleted.Clear();
            version++;
        }

        // One Undo operation, only the chosen group changes, the written coordinates are read back and compared. A missing
        // target creates a new group at the root of the draft's scene. Returns the result line for the tab.
        public string Write(string newName, out LightProbeGroup written)
        {
            var target = writeTarget;
            string error = WriteTargetError(target);
            if (error != null)
                throw new InvalidOperationException(error);
            if (probes.Count == 0)
                throw new InvalidOperationException("The draft has no probes: nothing to write.");
            Undo.IncrementCurrentGroup();
            int undo = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Write probes to a Light Probe Group");
            if (target == null)
            {
                var gameObject = new GameObject(newName);
                Undo.RegisterCreatedObjectUndo(gameObject, "Create a Light Probe Group");
                target = Undo.AddComponent<LightProbeGroup>(gameObject);
            }
            Undo.RecordObject(target, "Write probes to a Light Probe Group");
            target.probePositions = probes.Select(probe => target.transform.InverseTransformPoint(probe.position)).ToArray();
            // A group inside a prefab instance keeps the probes as an override only when told so.
            if (PrefabUtility.IsPartOfPrefabInstance(target))
                PrefabUtility.RecordPrefabInstancePropertyModifications(target);
            // The group, not its scene: told only that the scene changed, the tab could not tell that the walls did not
            // (ProbeSceneChanges), and the result would be out of date by its own write.
            EditorUtility.SetDirty(target);

            var back = target.probePositions.Select(local => target.transform.TransformPoint(local)).ToArray();
            if (back.Length != probes.Count)
                throw new InvalidOperationException($"The group {target.name} holds {back.Length} probes after the write instead of {probes.Count}.");
            float worst = probes.Select((probe, i) => (probe.position - back[i]).magnitude).Max();
            Undo.RecordObject(this, "Set the draft's write target");
            writeTarget = target;
            Edited();
            Undo.FlushUndoRecordObjects();
            Undo.CollapseUndoOperations(undo);
            written = target;
            return WrittenWords(probes.Count, target.name, worst);
        }

        // What a write says: what is left to do for the probes to give light. The coordinates read back are named only when they
        // moved further than a group's own rounding.
        internal static string WrittenWords(int probes, string group, float worst) =>
            $"{probes} {(probes == 1 ? "probe" : "probes")} written to {group}. Save the scene (Ctrl+S), then bake the lighting: the probes hold no light until then."
            + (worst <= SamePlace ? "" : $" Read back from the group, a probe stands {(worst * 1000f).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} mm "
                + "from its place in the draft: look at the group's transform (its scale).");

        // Whether the group holds the draft's probes and no others, each where the draft has it and in its order (as Write and
        // Import leave them): a write to it would change nothing.
        public bool IsHeldBy(LightProbeGroup group)
        {
            if (group == null)
                return false;
            var held = group.probePositions;
            if (held.Length != probes.Count)
                return false;
            var transform = group.transform;
            for (int i = 0; i < held.Length; i++)
                if ((transform.TransformPoint(held[i]) - probes[i].position).sqrMagnitude > SamePlace * SamePlace)
                    return false;
            return true;
        }

        // How many of the group's probes the draft holds none of: what a write to the group takes away. A draft probe within
        // SameSpot holds one group probe, the nearest it has left, never two. Probes added after a bake into a draft that never
        // loaded the group replace the whole group when written to it.
        public int NotHeldOf(LightProbeGroup group)
        {
            if (group == null)
                return 0;
            var spots = new ProbeOutdoorOptimizer.SpatialSet(probes.Select(probe => probe.position), SameSpot);
            var transform = group.transform;
            return group.probePositions.Count(local => !spots.TakeNearest(transform.TransformPoint(local)));
        }

        // Why the draft cannot be written to this group (null: a new group in the active scene), or null.
        public string WriteTargetError(LightProbeGroup target)
        {
            if (target != null && EditorUtility.IsPersistent(target))
                return "Probes cannot be written to an asset: choose a group in the scene.";
            var scene = SceneManager.GetActiveScene();
            return scene.path != scenePath || (target != null && target.gameObject.scene != scene)
                ? "The group and the draft belong to different scenes." : null;
        }

        // Other active groups of the scene with probes inside the area: an old set left on top of the new one. Never removed
        // silently; the tab names them.
        public static List<LightProbeGroup> Overlapping(Scene scene, Bounds area, LightProbeGroup except) =>
            scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<LightProbeGroup>(true))
                .Where(group => group != except && group.enabled && group.gameObject.activeInHierarchy
                    && group.probePositions.Any(local => area.Contains(group.transform.TransformPoint(local))))
                .ToList();

        // The box around the probes, a little larger. Only for a draft with probes.
        public Bounds Area()
        {
            var bounds = new Bounds(probes[0].position, Vector3.zero);
            foreach (var probe in probes)
                bounds.Encapsulate(probe.position);
            bounds.Expand(.5f);
            return bounds;
        }

        // Where Save writes this draft.
        public string FilePath => PathFor(Folder, scenePath);

        // Drafts are editor data, not assets: under Library/, one file per scene.
        public static string Folder => Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/MeshLab/ProbeDrafts"));

        internal static string PathFor(string folder, string scenePath)
        {
            // Readable, and with the path's hash: A/B.unity and A_B.unity are two scenes.
            var invalid = Path.GetInvalidFileNameChars();
            string name = new string(scenePath.Select(c => c == ':' || Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray());
            uint hash = 2166136261;
            foreach (char c in scenePath)
                hash = unchecked((hash ^ (uint)c) * 16777619u);
            return Path.Combine(folder, $"{name}-{hash:x8}.json");
        }

        // Disk files can outlive the editor session. Store a scene object ID here and keep the live reference for Undo.
        [Serializable]
        internal sealed class SavedDraft
        {
            public string scenePath;
            public List<ProbeDraftEntry> probes;
            public List<Vector3> deleted;
            public string takenResultId;
            public string writeTargetId;
            // Where the write target stood in the Hierarchy: looked up by it first (an id's reverse lookup searches the whole
            // scene, ~200 ms in a level), kept when the object there has the id.
            public string writeTargetPath;
        }

        // What the file is to hold, with the draft's own lists.
        SavedDraft ToSaved()
        {
            NameTarget();
            return new SavedDraft
            {
                scenePath = scenePath, probes = probes, deleted = deleted, takenResultId = takenResultId,
                writeTargetId = targetId, writeTargetPath = targetPath,
            };
        }

        // The write target's names for the file, read while the draft's scene stands open at its path. A scene closed, or saved
        // as another, takes the group from under a draft still to be written: the file keeps the names read before that.
        private void NameTarget()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(scenePath);
            if (ReferenceEquals(namedTarget, writeTarget) && !(scene.IsValid() && scene.isLoaded))
                return;
            namedTarget = writeTarget;
            targetId = targetPath = "";
            if (!SavesTarget)
                return;
            targetPath = ProbeSceneCapture.PathOf(writeTarget.transform);
            // Asked for the ID of an object its scene was not saved with yet, Unity goes through the whole scene for a free one:
            // 360-740 ms on Level_Plan after every new group. Such a group is known by itself until the scene is saved.
            if (HasIdInScene(writeTarget))
                targetId = GlobalObjectId.GetGlobalObjectIdSlow(writeTarget).ToString();
            else
                SessionState.SetInt(NewTargetKey(scenePath), writeTarget.GetInstanceID());
        }

        // The group a draft's file names without an ID, in this editor session.
        private static string NewTargetKey(string scenePath) => "SashaRX.UnityMeshLab.ProbeDraft.NewTarget:" + scenePath;

        /// <summary>Whether the draft's file at this scene path names a group the scene was not saved with then.</summary>
        internal static bool FileNamesNewTarget(string scenePath) =>
            !string.IsNullOrEmpty(scenePath) && SessionState.GetInt(NewTargetKey(scenePath), 0) != 0;

        /// <summary>Names a write target chosen since the last write began, for the write after it: the scene may be gone by then.</summary>
        public void NameChosenTarget()
        {
            if (!ReferenceEquals(namedTarget, writeTarget))
                NameTarget();
        }

        /// <summary>
        /// Names the write target by its ID when it was named without one and its scene was saved with it since: the file is to be
        /// written once more then. False when there is nothing to name anew.
        /// </summary>
        public bool TakeTargetId()
        {
            if (targetId.Length > 0 || targetPath.Length == 0 || !ReferenceEquals(namedTarget, writeTarget) || !SavesTarget || !HasIdInScene(writeTarget))
                return false;
            NameTarget();
            return true;
        }

        /// <summary>Whether the object's ID in its scene's file is given: from the first save of the scene with it. Quick, and gives none.</summary>
        internal static bool HasIdInScene(Component component)
        {
            // What comes from a prefab has its ID through the instance.
            var holder = PrefabUtility.IsPartOfPrefabInstance(component) ? PrefabUtility.GetPrefabInstanceHandle(component) : component;
            if (holder == null || InspectorModeOf == null)
                return true;
            using (var serialized = new SerializedObject(holder))
            {
                // The ID shows in the Inspector's debug mode only (Unity's own spelling).
                InspectorModeOf.SetValue(serialized, InspectorMode.Debug);
                var id = serialized.FindProperty("m_LocalIdentfierInFile");
                return id == null || id.longValue != 0;
            }
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility",
            Justification = "Unity has no public call for an object's ID in its scene's file. Only the mode of a SerializedObject made here is set, and where the property is gone the ID is asked for (HasIdInScene).")]
        private static readonly System.Reflection.PropertyInfo InspectorModeOf = typeof(SerializedObject).GetProperty("inspectorMode",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

        string ToFileJson() => JsonUtility.ToJson(ToSaved(), true);

        bool SavesTarget => writeTarget != null && writeTarget.gameObject.scene.path == scenePath;

        public void Save() => Save(Folder);

        // A copy of the draft's file as it is on disk, beside it with the suffix, before a change the user did not ask for
        // (RebindZones). The first copy is kept: a later one would hold what the change already wrote. Null: no file to copy.
        public string KeepCopy(string suffix) => KeepCopy(Folder, suffix);

        internal string KeepCopy(string folder, string suffix)
        {
            string path = PathFor(folder, scenePath);
            string copy = path + suffix;
            if (!File.Exists(path))
                return null;
            if (!File.Exists(copy))
                File.Copy(path, copy);
            return copy;
        }

        internal bool TrySaveNew()
        {
            _keepOldFile = false; // Any unreadable file belonged to the previous path.
            bool written = WriteNow(FilePath, overwrite: false);
            if (written)
                Written(FilePath);
            return written;
        }

        internal void SaveIncoming()
        {
            if (probes.Count == 0 && deleted.Count == 0)
                return;
            string recovery = FilePath + "." + Guid.NewGuid().ToString("N") + ".incoming.json";
            ProbeJsonFile.Write(recovery, ToFileJson());
            UvtLog.Warn($"Light probes: {FilePath} already has a draft. The incoming probes were saved to {recovery}.");
        }

        public static ProbeDraft Load(string scenePath) => Load(Folder, scenePath);

        // An unsaved scene's draft lives in memory only: the next unsaved scene is another scene with the same empty path.
        internal void Save(string folder)
        {
            if (string.IsNullOrEmpty(scenePath))
                return;
            string path = PathFor(folder, scenePath);
            TakeTargetId();
            // A worker is writing the draft as it is now: its write is the one asked for, unless the file refuses it.
            if (writing != null && writing.Holds(path, version, writeTarget, takenResultId, targetId))
            {
                writing.Make();
                EndSave(writing);
            }
            if (IsHeldByFile(path))
                return;
            if (_keepOldFile)
            {
                ProbeJsonFile.KeepAside(path);
                _keepOldFile = false;
            }
            WriteNow(path, overwrite: true);
            Written(path);
        }

        // Nothing changed since this draft wrote or read its file: the file holds it already (leaving the tab saved
        // ~8,000 probes again, ~85 ms). With a write under way it is not known yet what the file holds.
        private bool IsHeldByFile(string path) => writing == null && !_keepOldFile && savedFile == path && savedVersion == version
            && savedTarget == writeTarget && savedTargetId == targetId && savedResultId == takenResultId && File.Exists(path);

        // This draft was written to path: a read of the file before the write is not taken, whatever its time and length.
        private void Written(string path)
        {
            ForgetReadAhead(path);
            MarkSaved(path);
            ForgetNewTarget();
        }

        // The file at path holds this draft as it is now.
        private void MarkSaved(string path) => MarkSaved(path, version, writeTarget, takenResultId, targetId);

        private void MarkSaved(string path, int asVersion, LightProbeGroup target, string resultId, string asTargetId)
        {
            savedFile = path;
            savedVersion = asVersion;
            savedTarget = target;
            savedResultId = resultId;
            savedTargetId = asTargetId;
        }

        // The file was written: a group it names by its ID, or no longer names, needs no name of this session (NewTargetKey).
        // Not by a read of the file: a group deleted then can come back by Undo.
        private void ForgetNewTarget()
        {
            if (savedTarget == null || savedTargetId.Length > 0)
                SessionState.EraseInt(NewTargetKey(scenePath));
        }

        // ── The file written on a worker while the draft stays on screen. The JSON of thousands of probes and a file another
        // program holds for a moment (WholeFile tries again for over a second) held the editor after every edit. Only the copy
        // of the draft is made on the main thread. Save, asked where the draft is about to go, answers for a write still under
        // way: it takes the end of one that holds the draft as it is now, and stands over one the draft was edited since. ──

        /// <summary>Whether a write of this draft is under way on a worker: the file does not hold its last edits yet.</summary>
        public bool BeingWritten => writing != null;

        /// <summary>
        /// Starts the write of the draft as it is now on a worker; its end is taken by <see cref="EndSave"/>. Null when there is
        /// nothing to start: the file holds the draft, the scene has no file, a write is under way, or the file there has to be
        /// kept aside first (<see cref="Save()"/> does it).
        /// </summary>
        public ProbeDraftWrite BeginSave() => BeginSave(Folder);

        internal ProbeDraftWrite BeginSave(string folder)
        {
            if (writing != null || _keepOldFile || string.IsNullOrEmpty(scenePath))
                return null;
            string path = PathFor(folder, scenePath);
            TakeTargetId();
            if (IsHeldByFile(path))
                return null;
            var saved = ToSaved();
            // The worker's own: the user goes on editing these.
            saved.probes = probes.ConvertAll(probe => probe.Copy());
            saved.deleted = new List<Vector3>(deleted);
            writing = new ProbeDraftWrite(path, version, writeTarget, takenResultId, targetId);
            writing.Start(saved);
            return writing;
        }

        /// <summary>
        /// Takes the end of a write begun by <see cref="BeginSave()"/>. False when it no longer counts: the draft was written by
        /// <see cref="Save()"/> since, which answered for it.
        /// </summary>
        public bool EndSave(ProbeDraftWrite write)
        {
            if (write == null || writing != write)
                return false;
            writing = null;
            if (write.Error == null)
            {
                MarkSaved(write.Path, write.Version, write.Target, write.ResultId, write.TargetId);
                ForgetNewTarget();
            }
            return true;
        }

        // The file written before this returns, after a write of it a worker has begun; one not begun yet is not made.
        private bool WriteNow(string path, bool overwrite)
        {
            writing?.GiveUp();
            writing = null;
            return ProbeJsonFile.Write(path, ToFileJson(), overwrite);
        }

        // The scene's saved draft, or an empty one when there is none, the file is damaged (it is set aside, not deleted) or
        // it could not be read (it is set aside by the first save instead of being overwritten).
        internal static ProbeDraft Load(string folder, string scenePath)
        {
            var draft = Create(scenePath);
            if (string.IsNullOrEmpty(scenePath))
                return draft;
            string path = PathFor(folder, scenePath);
            // Read and parsed on a worker ahead of the tab (~8,000 probes held the frame that opened it 35–56 ms).
            var ahead = TakeReadAhead(path);
            ProbeJsonRead read;
            if (ahead != null)
            {
                draft.TakeSaved(scenePath, ahead);
                read = ProbeJsonRead.Read;
            }
            else
                read = ProbeJsonFile.Read(path, json => draft.TakeSaved(scenePath, ParseSaved(json)));
            draft._keepOldFile = read == ProbeJsonRead.Unreadable;
            if (read != ProbeJsonRead.Read)
            {
                draft.takenResultId = null;
                draft.probes = new List<ProbeDraftEntry>();
                draft.deleted = new List<Vector3>();
            }
            draft.scenePath = scenePath;
            if (read == ProbeJsonRead.Read)
                draft.MarkSaved(path);
            return draft;
        }

        // A file's draft as data, checked: pure, safe on a worker.
        private static SavedDraft ParseSaved(string json)
        {
            ProbeJsonFile.RequireArray(json, "probes");
            ProbeJsonFile.RequireArray(json, "deleted");
            var saved = JsonUtility.FromJson<SavedDraft>(json);
            if (saved == null || saved.probes == null || saved.deleted == null || saved.probes.Contains(null))
                throw new InvalidDataException("Invalid draft probes.");
            RestoreLegacyOpeningOwners(saved.probes);
            return saved;
        }

        private void TakeSaved(string forScene, SavedDraft saved)
        {
            probes = saved.probes;
            deleted = saved.deleted;
            takenResultId = string.IsNullOrEmpty(saved.takenResultId) ? null : saved.takenResultId;
            // Older files tracked only the import source, which can differ from the chosen write target.
            writeTarget = SavedTarget(forScene, saved.writeTargetId, saved.writeTargetPath);
            if (writeTarget != null)
                (namedTarget, targetId, targetPath) = (writeTarget, saved.writeTargetId ?? "", saved.writeTargetPath ?? "");
        }

        // ── A scene's draft file read on a worker before the tab asks for it: on opening a scene, at the editor's start and
        // after the tab let its draft go. Taken once (the entries are the draft's own after that), and only while the file
        // stands as it was read: any write since, by this editor or another program, and Load reads the file itself. ──

        private sealed class ReadAhead
        {
            public string path;
            public DateTime written;
            public long length;
            public SavedDraft saved;
        }

        private static readonly object ReadAheadLock = new object();
        private static ReadAhead readAhead;
        private static string readingAhead;
        // The writes of each file by this editor: a read that began before the last write of its file is dropped when it
        // ends, whatever other files were read meanwhile.
        private static readonly Dictionary<string, int> writesOf = new Dictionary<string, int>();

        internal static void ReadAheadOf(string scenePath) => ReadAheadOf(Folder, scenePath);

        internal static void ReadAheadOf(string folder, string scenePath)
        {
            if (string.IsNullOrEmpty(scenePath))
                return;
            string path = PathFor(folder, scenePath);
            lock (ReadAheadLock)
            {
                if (readingAhead == path || readAhead != null && readAhead.path == path && Stands(readAhead))
                    return;
                readingAhead = path;
                writesOf.TryGetValue(path, out int writes);
                // Started and listed under the one lock, so a caller that collects the reads running never misses one
                // already begun (the read itself takes the lock only at its end).
                readsAhead.RemoveAll(task => task.IsCompleted);
                readsAhead.Add(System.Threading.Tasks.Task.Run(() => ReadAheadNow(path, writes)));
            }
        }

        // The reads ahead still running: a file one of them has open cannot be deleted on Windows meanwhile.
        private static readonly List<System.Threading.Tasks.Task> readsAhead = new List<System.Threading.Tasks.Task>();

        // The reads ahead still running, for a caller about to delete a draft's file (a test's tear-down) to wait on: one
        // of them may hold it open.
        internal static System.Threading.Tasks.Task[] ReadsAheadRunning()
        {
            lock (ReadAheadLock)
            {
                readsAhead.RemoveAll(task => task.IsCompleted);
                return readsAhead.ToArray();
            }
        }

        [InitializeOnLoadMethod]
        private static void ReadAheadOnOpen()
        {
            EditorSceneManager.sceneOpened += (scene, mode) => ReadAheadOfActive();
            EditorApplication.delayCall += ReadAheadOfActive;
        }

        private static void ReadAheadOfActive()
        {
            if (!Application.isBatchMode)
                ReadAheadOf(SceneManager.GetActiveScene().path);
        }

        private static void ReadAheadNow(string path, int writes)
        {
            ReadAhead done = null;
            try
            {
                var info = new FileInfo(path);
                if (info.Exists)
                {
                    var ahead = new ReadAhead { path = path, written = info.LastWriteTimeUtc, length = info.Length };
                    ahead.saved = ParseSaved(File.ReadAllText(path));
                    if (Stands(ahead))
                        done = ahead;
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException
                || error is InvalidDataException || error is FormatException)
            {
                // Load reads the file itself and says what is wrong with it.
                done = null;
            }
            lock (ReadAheadLock)
            {
                if (readingAhead == path)
                    readingAhead = null;
                if (writesOf.TryGetValue(path, out int now) && now != writes)
                    done = null;
                if (done != null)
                    readAhead = done;
            }
        }

        // Whether the file is still the one read: its time and length as they were.
        private static bool Stands(ReadAhead ahead)
        {
            var info = new FileInfo(ahead.path);
            return info.Exists && info.LastWriteTimeUtc == ahead.written && info.Length == ahead.length;
        }

        private static SavedDraft TakeReadAhead(string path)
        {
            ReadAhead held;
            lock (ReadAheadLock)
            {
                held = readAhead;
                if (held == null || held.path != path)
                    return null;
                readAhead = null;
            }
            return Stands(held) ? held.saved : null;
        }

        internal static void ForgetReadAhead(string path)
        {
            lock (ReadAheadLock)
            {
                if (readAhead != null && readAhead.path == path)
                    readAhead = null;
                // One in flight may have read the old file: it is not kept either.
                writesOf.TryGetValue(path, out int writes);
                writesOf[path] = writes + 1;
            }
        }

        // For tests: whether a read ahead of this file is still under way.
        internal static bool ReadingAhead(string folder, string scenePath)
        {
            lock (ReadAheadLock)
                return readingAhead == PathFor(folder, scenePath);
        }

        // The write target a file names: the group at its path when that group has its id (reading an object's id is quick),
        // else the one its id finds, in the draft's scene. One named without an id was new then (NameTarget).
        private static LightProbeGroup SavedTarget(string scenePath, string id, string path)
        {
            if (string.IsNullOrEmpty(id))
                return string.IsNullOrEmpty(path) ? null : NewTarget(scenePath);
            if (!GlobalObjectId.TryParse(id, out var parsed))
                return null;
            var scene = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(scenePath);
            if (scene.IsValid() && scene.isLoaded && !string.IsNullOrEmpty(path))
            {
                var atPath = ProbeAreaSet.FindByPath(scene, path);
                var group = atPath != null ? atPath.GetComponent<LightProbeGroup>() : null;
                if (group != null && HasIdInScene(group) && GlobalObjectId.GetGlobalObjectIdSlow(group).ToString() == id)
                    return group;
            }
            var found = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(parsed) as LightProbeGroup;
            return found != null && found.gameObject.scene.path == scenePath ? found : null;
        }

        // The group a file names without an ID: the object itself, in the editor session that made it. The scene saved, the file
        // is written with the ID (TakeTargetId); gone with a scene closed unsaved, it is no other group of its name.
        private static LightProbeGroup NewTarget(string scenePath)
        {
            var made = EditorUtility.InstanceIDToObject(SessionState.GetInt(NewTargetKey(scenePath), 0)) as LightProbeGroup;
            return made != null && made.gameObject.scene.path == scenePath ? made : null;
        }

        private static readonly System.Text.RegularExpressions.Regex LegacyOuterFace = new System.Text.RegularExpressions.Regex(
            @"\A(?<jamb>(?:Glazed (?:window|door)|(?:Window|Opening) to the outside or into a part of the scene that is switched off) "
            + @"\((?<room>.+)\), \S+×\S+ m: jamb, (?:sill|bottom|lintel)), the outer face\z",
            System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));

        // Earlier drafts recorded the room and the paired jamb in the description only. Use the jamb's original
        // position when available. Without it, the old outside position identifies the room only within its box margin.
        private static void RestoreLegacyOpeningOwners(List<ProbeDraftEntry> entries)
        {
            var legacy = entries.Where(probe => ProbeCandidateGenerator.IsOutside(probe.purpose) && string.IsNullOrEmpty(probe.sourceRoom)).ToList();
            if (legacy.Count == 0)
                return;
            var jambs = entries.Where(probe => probe.purpose == ProbeCandidatePurpose.WindowLow || probe.purpose == ProbeCandidatePurpose.WindowHigh)
                .ToLookup(probe => probe.reason);
            foreach (var probe in legacy)
            {
                var match = LegacyOuterFace.Match(probe.reason ?? "");
                if (!match.Success)
                    continue;
                probe.sourceRoom = match.Groups["room"].Value;
                var outside = probe.origin == ProbeDraftOrigin.Moved ? probe.generatedAt : probe.position;
                var jamb = jambs[match.Groups["jamb"].Value].Where(p => (p.zone == probe.sourceRoom || p.zone != null && p.zone.EndsWith("/" + probe.sourceRoom, StringComparison.Ordinal)) && (p.generatedAt - outside).sqrMagnitude < NeighbourReach * NeighbourReach)
                    .OrderBy(p => (p.generatedAt - outside).sqrMagnitude).FirstOrDefault();
                probe.sourceRoomPoint = jamb != null ? jamb.generatedAt : outside;
            }
        }

        // For each point (a baked probe's place) the draft's probe within SameSpot of it, the nearest; -1 where none is.
        public int[] IndicesAt(IReadOnlyList<Vector3> points)
        {
            var cells = new Dictionary<Vector3Int, List<int>>(GridKeyComparer.Cell3);
            for (int i = 0; i < probes.Count; i++)
            {
                var key = Vector3Int.FloorToInt(probes[i].position / SameSpot);
                if (!cells.TryGetValue(key, out var list))
                    cells[key] = list = new List<int>();
                list.Add(i);
            }
            var found = new int[points.Count];
            for (int p = 0; p < points.Count; p++)
            {
                found[p] = -1;
                float best = SameSpot * SameSpot;
                var key = Vector3Int.FloorToInt(points[p] / SameSpot);
                for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                        for (int z = -1; z <= 1; z++)
                        {
                            if (!cells.TryGetValue(key + new Vector3Int(x, y, z), out var list))
                                continue;
                            foreach (int i in list)
                            {
                                float distance = (probes[i].position - points[p]).sqrMagnitude;
                                if (distance < best)
                                {
                                    best = distance;
                                    found[p] = i;
                                }
                            }
                        }
            }
            return found;
        }
    }

    /// <summary>One write of a draft's file on a worker: what of the draft it holds, and how it ended (ProbeDraft.BeginSave).</summary>
    internal sealed class ProbeDraftWrite
    {
        // Held while the write is made: who asks for its end waits for it here.
        private readonly object _making = new object();
        private ProbeDraft.SavedDraft _saved;
        private volatile bool _ended, _givenUp;

        public string Path { get; }
        // The draft as it was copied: what its file holds once this has ended well.
        public int Version { get; }
        public LightProbeGroup Target { get; }
        public string ResultId { get; }
        public string TargetId { get; }

        public ProbeDraftWrite(string path, int version, LightProbeGroup target, string resultId, string targetId)
        {
            Path = path;
            Version = version;
            Target = target;
            ResultId = resultId;
            TargetId = targetId;
        }

        /// <summary>Whether this writes a draft that stands at these: nothing of it changed since it was copied.</summary>
        public bool Holds(string path, int version, LightProbeGroup target, string resultId, string targetId) =>
            Path == path && Version == version && Target == target && ResultId == resultId && TargetId == targetId;

        public bool Ended => _ended;

        /// <summary>What stopped the write, once it has ended; null when the file was written.</summary>
        public Exception Error { get; private set; }

        internal void Start(ProbeDraft.SavedDraft saved)
        {
            _saved = saved;
            System.Threading.Tasks.Task.Run(Make);
        }

        /// <summary>Makes the write, once, on the thread that comes first; the other one waits here for its end.</summary>
        internal void Make()
        {
            lock (_making)
            {
                if (_ended)
                    return;
                try
                {
                    Write();
                }
                catch (Exception error)
                {
                    // Told on the main thread (ProbeDraft.EndSave).
                    Error = error;
                }
                _ended = true;
            }
        }

        /// <summary>The draft is written anew: this one is not begun any more, and one begun is let end without further tries.</summary>
        internal void GiveUp()
        {
            _givenUp = true;
            Make();
        }

        private void Write()
        {
            // Who gives it up waits for the lock: not begun after that, and not written once the JSON is made.
            string json = _givenUp ? null : JsonUtility.ToJson(_saved, true);
            if (_givenUp)
                return;
            ProbeJsonFile.Write(Path, json, overwrite: true, () => _givenUp);
            // A read ahead that began before the swap read the file as it was.
            ProbeDraft.ForgetReadAhead(Path);
        }
    }

    // The probes' editor data on disk: written through a temporary file, a damaged file set aside for a look instead of lost.
    internal enum ProbeJsonRead
    {
        Missing,
        Read,
        // Not what was expected: set aside as .corrupt.
        Damaged,
        // There, and not readable now (in use, no access): left where it is.
        Unreadable,
    }

    internal static class ProbeJsonFile
    {
        // JsonUtility leaves a missing or mistyped field at its default without a word: "field": [ has to be there.
        public static void RequireArray(string json, string field)
        {
            string key = "\"" + field + "\"";
            for (int at = json.IndexOf(key, StringComparison.Ordinal); at >= 0; at = json.IndexOf(key, at + key.Length, StringComparison.Ordinal))
            {
                int colon = SkipSpace(json, at + key.Length);
                if (colon >= json.Length || json[colon] != ':')
                    continue;
                int value = SkipSpace(json, colon + 1);
                if (value < json.Length && json[value] == '[')
                    return;
            }
            throw new InvalidDataException("Missing array: " + field);
        }

        private static int SkipSpace(string text, int at)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at]))
                at++;
            return at;
        }

        public static ProbeJsonRead Read(string path, Action<string> deserialize)
        {
            // Read, not asked about first: File.Exists answers false for a file there is no access to.
            try
            {
                deserialize(File.ReadAllText(path));
                return ProbeJsonRead.Read;
            }
            catch (Exception error) when (error is FileNotFoundException || error is DirectoryNotFoundException)
            {
                return ProbeJsonRead.Missing;
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidDataException || error is FormatException)
            {
                // Not moved (held by another program): still in the way, so the first save keeps it.
                return SetAside(path, error) ? ProbeJsonRead.Damaged : ProbeJsonRead.Unreadable;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Error($"Light probes: could not read {path}: {error.Message}");
                return ProbeJsonRead.Unreadable;
            }
        }

        // Moves a file that could not be read out of the way of a write, as .unread. Throws when it still cannot be moved.
        public static void KeepAside(string path)
        {
            string kept = path + ".unread";
            if (File.Exists(kept))
                kept += "." + Guid.NewGuid().ToString("N");
            try
            {
                File.Move(path, kept);
            }
            catch (Exception error) when (error is FileNotFoundException || error is DirectoryNotFoundException)
            {
                return;
            }
            UvtLog.Warn($"Light probes: {path} could not be read earlier and was kept as {kept}.");
        }

        private static bool SetAside(string path, Exception error)
        {
            string corrupt = path + ".corrupt";
            if (File.Exists(corrupt))
                corrupt += "." + Guid.NewGuid().ToString("N");
            try
            {
                File.Move(path, corrupt);
                UvtLog.Warn($"Light probes: damaged JSON moved to {corrupt}: {error.Message}");
                return true;
            }
            catch (Exception moveError) when (moveError is IOException || moveError is UnauthorizedAccessException)
            {
                UvtLog.Error($"Light probes: could not move the damaged JSON {path}: {moveError.Message}");
                return false;
            }
        }

        public static void Write(string path, string json) => Write(path, json, overwrite: true);

        // Whole or not at all: a write that fails leaves the file that was there.
        internal static bool Write(string path, string json, bool overwrite, Func<bool> giveUp = null) =>
            WholeFile.Write(path, temporary => File.WriteAllText(temporary, json), overwrite, giveUp);
    }
}
