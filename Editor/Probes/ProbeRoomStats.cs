using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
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
        public static Dictionary<string, ProbeRoomStat> Of(IEnumerable<string> probeZones, IEnumerable<ProbeRoomProblems> problems, IEnumerable<string> calculated)
        {
            var stats = new Dictionary<string, ProbeRoomStat>();
            ProbeRoomStat Of(string room)
            {
                if (!stats.TryGetValue(room, out var stat))
                    stats[room] = stat = new ProbeRoomStat();
                return stat;
            }
            foreach (string zone in probeZones.Where(zone => !string.IsNullOrEmpty(zone)))
                Of(zone).Probes++;
            foreach (var room in (problems ?? Enumerable.Empty<ProbeRoomProblems>()).Where(room => !string.IsNullOrEmpty(room.Room)))
                Of(room.Room).Problems += room.Places.Count;
            foreach (string room in calculated ?? Enumerable.Empty<string>())
                Of(room).Calculated = true;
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
