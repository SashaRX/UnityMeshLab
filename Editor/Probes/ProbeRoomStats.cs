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
            IEnumerable<ProbeRoomProblems> problems, IEnumerable<string> calculated, IReadOnlyList<(string room, Bounds box)> calculatedBoxes = null)
        {
            var taken = new HashSet<string>(calculated ?? Enumerable.Empty<string>());
            var places = (problems ?? Enumerable.Empty<ProbeRoomProblems>()).Where(room => !string.IsNullOrEmpty(room.Room)).ToList();
            var stats = new Dictionary<string, ProbeRoomStat>();
            foreach (var room in rooms)
            {
                stats[room.Path] = new ProbeRoomStat
                {
                    Probes = probes.Count(probe => room.Holds(probe.zone, probe.position)),
                    Problems = places.Sum(problem => problem.Places.Count(place => room.Holds(problem.Room, place))),
                    Calculated = calculatedBoxes != null
                        ? calculatedBoxes.Any(box => box.room == room.Key && room.Exact || room.MayBe(box.room) && box.box.Contains(room.Box.center))
                        : taken.Any(room.MayBe),
                };
            }
            return stats;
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
