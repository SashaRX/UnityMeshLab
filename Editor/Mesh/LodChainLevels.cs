// LodChainLevels.cs — which levels of a new LODGroup each LOD chain goes into, when the
// chains are of different lengths: Frame_LOD0/1/2 beside Slat_LOD0/1, or a mesh with no
// LODs at all. Pure data, the rule Create LODGroup (LodHierarchy.CreateByName) follows.
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal static class LodChainLevels
    {
        /// <summary>Where the items went: the group's levels, those left out of it and those turned off.</summary>
        internal sealed class Plan<T>
        {
            /// <summary>The items of each level of the group, by LOD index (gaps close up when the group is made).</summary>
            internal readonly SortedDictionary<int, List<T>> levels = new SortedDictionary<int, List<T>>();
            /// <summary>The first level of a short chain left out of the group: drawn at every distance. (A mesh without LODs left out stays as it stands.)</summary>
            internal readonly List<T> leftOut = new List<T>();
            /// <summary>Items of a short chain left out past its first level: turned off, so the chain is not drawn twice.</summary>
            internal readonly List<T> turnedOff = new List<T>();
            /// <summary>Short chains left out of the group (0 when none is whole and all keep their levels).</summary>
            internal int chainsLeftOut;
            /// <summary>Chains shorter than the group, meshes without LODs included.</summary>
            internal int shortChains;
            /// <summary>Of those, meshes without LODs of their own.</summary>
            internal int withoutLods;
        }

        /// <summary>
        /// The levels of a group made of <paramref name="chains"/> (each: its items by LOD index) and of
        /// <paramref name="withoutLods"/> (items with no LOD levels of their own). The group's levels are every
        /// index a chain has. A chain is short when it misses one of them from its first index on; a mesh without
        /// LODs is a chain of the group's first level alone. With <paramref name="fillMissing"/> a short chain
        /// goes into every level it misses with the items of its nearest level above (Slat_LOD1 also in LOD2,
        /// a mesh without LODs in every level). Without it a short chain stays out of the group: its first level
        /// drawn at every distance, its other levels turned off, as a mesh without LODs; when every chain is short
        /// none is left out. A group of one level takes the meshes without LODs into it, whatever its index.
        /// </summary>
        internal static Plan<T> Fill<T>(IReadOnlyList<SortedDictionary<int, List<T>>> chains, IReadOnlyList<T> withoutLods,
            bool fillMissing)
        {
            var plan = new Plan<T>();
            var indices = new SortedSet<int>(chains.SelectMany(chain => chain.Where(kv => kv.Value.Count > 0).Select(kv => kv.Key)));
            if (indices.Count <= 1)
            {
                OneLevel(plan, chains, withoutLods, indices);
                return plan;
            }

            var isShort = chains.Select(chain => IsShort(chain, indices)).ToList();
            bool leaveOut = !fillMissing && isShort.Contains(false);
            for (int c = 0; c < chains.Count; c++)
            {
                var chain = chains[c];
                if (FirstIndex(chain) == int.MaxValue) continue;
                if (isShort[c]) plan.shortChains++;
                if (!isShort[c] || (!leaveOut && !fillMissing)) AsNamed(plan, chain);
                else if (leaveOut) LeaveOut(plan, chain);
                else Carry(plan, chain, indices);
            }

            WithoutLods(plan, withoutLods, indices, fillMissing);
            return plan;
        }

        // Meshes without LODs: in every level when asked, else out of the group as they stand.
        static void WithoutLods<T>(Plan<T> plan, IReadOnlyList<T> withoutLods, SortedSet<int> indices, bool fillMissing)
        {
            plan.withoutLods = withoutLods.Count;
            plan.shortChains += withoutLods.Count;
            if (!fillMissing) return;
            foreach (int i in indices) AddAll(plan.levels, i, withoutLods);
        }

        // One level, or none: everything joins it (Body_LOD2 alone stays one level).
        static void OneLevel<T>(Plan<T> plan, IReadOnlyList<SortedDictionary<int, List<T>>> chains, IReadOnlyList<T> withoutLods,
            SortedSet<int> indices)
        {
            foreach (var chain in chains) AsNamed(plan, chain);
            if (indices.Count == 1 || withoutLods.Count > 0) AddAll(plan.levels, indices.Count == 1 ? indices.Min : 0, withoutLods);
        }

        /// <summary>
        /// Whether a chain is short in a group of the levels <paramref name="indices"/>: it misses one of them from its first one
        /// on. One with levels past the group's, or only from a later level on, is not.
        /// </summary>
        internal static bool IsShort<T>(SortedDictionary<int, List<T>> chain, SortedSet<int> indices)
        {
            int first = FirstIndex(chain);
            return indices.Any(i => i >= first && (!chain.TryGetValue(i, out var at) || at.Count == 0));
        }

        static void AsNamed<T>(Plan<T> plan, SortedDictionary<int, List<T>> chain)
        {
            foreach (var kv in chain) AddAll(plan.levels, kv.Key, kv.Value);
        }

        // Out of the group: its first level drawn, the rest turned off; a renderer a replaced group had in its
        // first level and a later one stays drawn.
        static void LeaveOut<T>(Plan<T> plan, SortedDictionary<int, List<T>> chain)
        {
            var kept = chain[FirstIndex(chain)];
            plan.chainsLeftOut++;
            plan.leftOut.AddRange(kept);
            var off = chain.Values.SelectMany(items => items).Where(item => !kept.Contains(item) && !plan.turnedOff.Contains(item));
            plan.turnedOff.AddRange(off.Distinct());
        }

        // Every level from its first on: its own where it has one, else the nearest above.
        static void Carry<T>(Plan<T> plan, SortedDictionary<int, List<T>> chain, SortedSet<int> indices)
        {
            List<T> carried = null;
            foreach (int i in indices)
            {
                if (chain.TryGetValue(i, out var at) && at.Count > 0) carried = at;
                if (carried != null) AddAll(plan.levels, i, carried);
            }
        }

        static int FirstIndex<T>(SortedDictionary<int, List<T>> chain)
        {
            return chain.Where(kv => kv.Value.Count > 0).Select(kv => kv.Key).DefaultIfEmpty(int.MaxValue).First();
        }

        static void AddAll<T>(SortedDictionary<int, List<T>> levels, int index, IEnumerable<T> items)
        {
            if (!levels.TryGetValue(index, out var list)) levels[index] = list = new List<T>();
            list.AddRange(items);
        }
    }
}
