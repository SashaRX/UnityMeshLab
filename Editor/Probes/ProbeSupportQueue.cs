using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // The last step's order of work (ProbeOutdoorOptimizer.Compose): which probes behind a wall get a support tried for them,
    // and which first. A probe is keyed by its position. One whose support stayed, or that had no place to put one, is closed;
    // one whose support went back (a place it served failed for it) stays open for its next point, up to its tries.
    // A round takes the probes not tried yet before the retries: the retries come once every wall had its first try, so a wall
    // tried again and again cannot keep the rooms whose walls were never tried from theirs. The rounds go on until no probe is
    // open: the budget is the walls' tries, not a count of rounds.
    internal sealed class ProbeSupportQueue
    {
        private readonly int _tries;
        private readonly HashSet<Vector3> _closed = new HashSet<Vector3>(ExactVector3Comparer.Instance);
        private readonly Dictionary<Vector3, HashSet<Vector3>> _tried = new Dictionary<Vector3, HashSet<Vector3>>(ExactVector3Comparer.Instance);

        public ProbeSupportQueue(int tries)
        {
            _tries = Math.Max(1, tries);
        }

        public bool Open(Vector3 probe) => !_closed.Contains(probe) && Tries(probe) < _tries;

        public int Tries(Vector3 probe) => _tried.TryGetValue(probe, out var at) ? at.Count : 0;

        public bool Tried(Vector3 probe, Vector3 at) => _tried.TryGetValue(probe, out var tried) && tried.Contains(at);

        // A support put at `at` for the probe: that place is not tried for it again.
        public void Try(Vector3 probe, Vector3 at)
        {
            if (!_tried.TryGetValue(probe, out var tried))
                _tried[probe] = tried = new HashSet<Vector3>(ExactVector3Comparer.Instance);
            tried.Add(at);
        }

        // Its support stayed, or it has no place left to put one.
        public void Close(Vector3 probe) => _closed.Add(probe);

        // Try up to _tries placements, not just the first _tries raw points. A nearby probe, collider, or previously tried
        // position does not spend a placement attempt and must not hide a valid alternative further from the middle.
        public bool Next(Vector3 probe, IEnumerable<Vector3> points, Func<Vector3, string> unavailable, out Vector3 next,
            Action<Vector3, string> skipped = null)
        {
            next = default;
            if (!Open(probe))
                return false;
            var sites = points.Distinct(ExactVector3Comparer.Instance).ToList();
            if (sites.Count == 0)
                return false;
            var middle = sites.Aggregate(Vector3.zero, (sum, point) => sum + point) / sites.Count;
            foreach (var at in sites.OrderBy(point => (point - middle).sqrMagnitude).ThenBy(point => point.x).ThenBy(point => point.y).ThenBy(point => point.z))
            {
                string why = Tried(probe, at) ? "already-tried" : unavailable(at);
                if (why != null)
                {
                    skipped?.Invoke(at, why);
                    continue;
                }
                next = at;
                return true;
            }
            return false;
        }

        // The open ones of a round's groups: fewer tries first, then more points, then a fixed order by position.
        public List<TGroup> Order<TGroup>(IEnumerable<TGroup> groups, Func<TGroup, Vector3> probe, Func<TGroup, int> points, Func<Vector3, uint> hash)
        {
            return groups.Where(group => Open(probe(group)))
                .OrderBy(group => Tries(probe(group)))
                .ThenByDescending(points)
                .ThenBy(group => hash(probe(group)))
                .ToList();
        }
    }
}
