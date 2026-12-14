using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // One room of the room list: its object, its key (ProbeZoneKeys), its box and whether another room has its name. Probes carry
    // the room's key; a probe of an earlier draft carries its name only, and where another room shares the name the room's box
    // tells it.
    internal sealed class ProbeRoomEntry
    {
        // A probe at an opening stands a little past its room's box (the far side of a door).
        public const float BoxMargin = ProbeDraft.RoomBoxMargin;

        public string Path;
        public string Name;
        public string Key;
        public Transform Room;
        public Bounds Box;
        public bool Unique;
        private Func<string, Vector3, string> resolveZone;

        public bool MayBe(string stored) => stored != null && (stored == Key || stored == Name);

        // How a stored key is told apart where several rooms share a name (the room list's own resolver), or none.
        internal Func<string, Vector3, string> Resolver => resolveZone;

        // Whether the key alone says which room: a key that is the room's path, or a name no other room has.
        public bool Exact => Unique || Key != Name;

        public bool Holds(string zone, Vector3 position)
        {
            if (zone == Key && Exact)
                return true;
            if (resolveZone != null)
                return resolveZone(zone, position) == Key;
            if (!MayBe(zone))
                return false;
            if (Unique)
                return true;
            var box = Box;
            box.Expand(BoxMargin * 2f);
            return box.Contains(position);
        }

        // The rooms by path, each keyed by its name.
        public static Dictionary<string, ProbeRoomEntry> Index(IEnumerable<(string path, Transform room, Bounds box)> rooms) =>
            Index(rooms.Select(room => (room.path, room.room, room.box, (string)null)));

        // The rooms by path; Unique where no other room has the name. key: the room's key, null for its name.
        public static Dictionary<string, ProbeRoomEntry> Index(IEnumerable<(string path, Transform room, Bounds box, string key)> rooms,
            Func<string, Vector3, string> resolveZone = null)
        {
            var list = rooms.ToList();
            var names = list.GroupBy(room => room.room != null ? room.room.name : "").ToDictionary(group => group.Key, group => group.Count());
            var index = new Dictionary<string, ProbeRoomEntry>();
            foreach (var (path, room, box, key) in list)
            {
                string name = room != null ? room.name : "";
                if (!index.ContainsKey(path))
                    index[path] = new ProbeRoomEntry { Path = path, Name = name, Key = key ?? name, Room = room, Box = box, Unique = names[name] == 1, resolveZone = resolveZone };
            }
            return index;
        }
    }

    // What the room list says of one room: its probes in what the Scene view shows (the draft or the result), its problem
    // places, and whether the last calculation took it.
    internal sealed class ProbeRoomStat
    {
        public int Probes;
        public int Problems;
        public bool Calculated;
    }

    internal enum ProbeRoomHealth { NotCalculated, Empty, Problems, Fine }

    internal static class ProbeRoomStats
    {
        // By room path. A probe or a problem place counts in each room that holds it.
        // calculatedBoxes: the rooms the calculation took in their boxes, which tells two rooms of one name apart; without them a
        // room counts as calculated by its name.
        public static Dictionary<string, ProbeRoomStat> Of(IEnumerable<ProbeRoomEntry> rooms, IReadOnlyList<(string zone, Vector3 position)> probes,
            IEnumerable<ProbeRoomProblems> problems, IEnumerable<string> calculated, IReadOnlyList<(string room, ProbeTurnedBox box)> calculatedBoxes = null)
        {
            var taken = new HashSet<string>(calculated ?? Enumerable.Empty<string>());
            var places = (problems ?? Enumerable.Empty<ProbeRoomProblems>()).Where(room => !string.IsNullOrEmpty(room.Room)).ToList();
            var list = rooms.ToList();
            var stats = new Dictionary<ProbeRoomEntry, ProbeRoomStat>();
            foreach (var room in list)
            {
                stats[room] = new ProbeRoomStat
                {
                    Calculated = calculatedBoxes != null
                        ? calculatedBoxes.Any(box => box.room == room.Key && room.Exact || room.MayBe(box.room) && box.box.Contains(room.Box.center))
                        : taken.Any(room.MayBe),
                };
            }
            // Each probe and place asked only of the rooms that can hold it, not of every room (rooms × probes in a level).
            var holders = new RoomHolders(list);
            foreach (var (zone, position) in probes)
                holders.Each(zone, position, room => stats[room].Probes++);
            foreach (var problem in places)
            {
                foreach (var place in problem.Places)
                    holders.Each(problem.Room, place, room => stats[room].Problems++);
            }
            var byPath = new Dictionary<string, ProbeRoomStat>();
            foreach (var room in list)
                byPath[room.Path] = stats[room];
            return byPath;
        }

        // The rooms that can hold a stored key at a place: those keyed by it or named it, and those its resolver files it under.
        // ProbeRoomEntry.Holds decides among them, so a room counts exactly where Holds says it does.
        private sealed class RoomHolders
        {
            private readonly Dictionary<string, List<ProbeRoomEntry>> byKey = new Dictionary<string, List<ProbeRoomEntry>>();
            private readonly Dictionary<string, List<ProbeRoomEntry>> byName = new Dictionary<string, List<ProbeRoomEntry>>();
            private readonly List<Func<string, Vector3, string>> resolvers;
            private readonly List<ProbeRoomEntry> asked = new List<ProbeRoomEntry>();
            private readonly HashSet<ProbeRoomEntry> seen = new HashSet<ProbeRoomEntry>();

            public RoomHolders(List<ProbeRoomEntry> rooms)
            {
                foreach (var room in rooms)
                {
                    Add(byKey, room.Key, room);
                    Add(byName, room.Name, room);
                }
                resolvers = rooms.Select(room => room.Resolver).Where(resolver => resolver != null).Distinct().ToList();
            }

            static void Add(Dictionary<string, List<ProbeRoomEntry>> map, string key, ProbeRoomEntry room)
            {
                if (key == null)
                    return;
                if (!map.TryGetValue(key, out var list))
                    map[key] = list = new List<ProbeRoomEntry>();
                list.Add(room);
            }

            public void Each(string zone, Vector3 position, Action<ProbeRoomEntry> holds)
            {
                if (zone == null)
                    return;
                asked.Clear();
                seen.Clear();
                Ask(byKey, zone);
                Ask(byName, zone);
                foreach (var resolver in resolvers)
                {
                    string resolved = resolver(zone, position);
                    if (resolved != null)
                        Ask(byKey, resolved);
                }
                foreach (var room in asked)
                {
                    if (room.Holds(zone, position))
                        holds(room);
                }
            }

            void Ask(Dictionary<string, List<ProbeRoomEntry>> map, string key)
            {
                if (!map.TryGetValue(key, out var rooms))
                    return;
                foreach (var room in rooms)
                {
                    if (seen.Add(room))
                        asked.Add(room);
                }
            }
        }

        // A room the calculation did not take and that holds no probe is not calculated; taken but without probes is empty.
        public static ProbeRoomHealth HealthOf(ProbeRoomStat stat)
        {
            if (stat == null || !stat.Calculated && stat.Probes == 0)
                return ProbeRoomHealth.NotCalculated;
            if (stat.Probes == 0)
                return ProbeRoomHealth.Empty;
            return stat.Problems > 0 ? ProbeRoomHealth.Problems : ProbeRoomHealth.Fine;
        }
    }
}
