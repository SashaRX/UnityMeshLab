// CollisionPartCache.cs — what a part's collider came to, kept by what it was made of, so a part whose
// geometry and settings did not change is not made again: the Collision tab's live preview makes the
// model's parts after every change of the plan, and most changes are of one part. Pure data, any thread.

using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The results of a part's build by key (<see cref="Key"/>): asked for and put from any thread. A result
    /// no run asked for in the last <see cref="KeptRuns"/> runs is dropped at the end of a run
    /// (<see cref="EndRun"/>), so the cache holds what the model's plan makes now and a little of before.
    /// </summary>
    internal sealed class CollisionPartCache<T>
    {
        /// <summary>How many runs a result nobody asked for stays: back and forth between two settings is no rebuild.</summary>
        internal const int KeptRuns = 4;

        sealed class Entry
        {
            internal T value;
            internal int run;
        }

        readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(System.StringComparer.Ordinal);
        readonly object gate = new object();
        int run;

        /// <summary>How many results are kept.</summary>
        internal int Count { get { lock (gate) return entries.Count; } }

        /// <summary>How often a result was found, and how often not: what a test and the tab's debug line read.</summary>
        internal int Hits { get; private set; }
        internal int Misses { get; private set; }

        internal bool TryGet(string key, out T value)
        {
            lock (gate)
            {
                if (key != null && entries.TryGetValue(key, out var entry))
                {
                    entry.run = run;
                    value = entry.value;
                    Hits++;
                    return true;
                }
                Misses++;
            }
            value = default;
            return false;
        }

        internal void Put(string key, T value)
        {
            if (key == null) return;
            lock (gate) entries[key] = new Entry { value = value, run = run };
        }

        /// <summary>A run over the model's parts is over: what none of the last runs asked for goes.</summary>
        internal void EndRun()
        {
            lock (gate)
            {
                var old = new List<string>();
                foreach (var pair in entries)
                    if (run - pair.Value.run >= KeptRuns) old.Add(pair.Key);
                foreach (string key in old) entries.Remove(key);
                run++;
            }
        }

        internal void Clear()
        {
            lock (gate) entries.Clear();
        }
    }

    /// <summary>The key a part's result is kept by: its geometry, and everything its build reads beside it.</summary>
    internal static class CollisionPartKey
    {
        /// <summary>
        /// A part's key: two parts of one key come to the same collider. The geometry goes in by its
        /// contents (every coordinate and index, hashed), so a mesh edited in place is another part and
        /// two meshes with the same triangles are one.
        /// </summary>
        internal static string Of(Vector3[] positions, int[] indices, CollisionPlan.Resolved row, CollisionPlan.Target target,
            CollisionPlan.Facts facts, CollisionPlan.Method decided)
        {
            var key = new StringBuilder(160);
            key.Append(Geometry(positions, indices)).Append('|');
            Settings(key, row);
            key.Append('|').Append((int)target).Append('|').Append((int)decided);
            // What Auto's rule reads of the part when the build asks it again with the hull measured. A row that
            // names its method asks nothing of it: the model growing beside the part makes it no other part.
            if (row.method == CollisionPlan.Method.Auto)
                key.Append('|').Append(facts.handMade ? 1 : 0).Append('/').Append(facts.lods).Append('/').Append(facts.element ? 1 : 0)
                   .Append('/').Append(Number(facts.sizeShare));
            return key.ToString();
        }

        /// <summary>A mesh's contents as a few characters: its counts and a 64-bit hash of every coordinate and index.</summary>
        internal static string Geometry(Vector3[] positions, int[] indices)
        {
            const ulong prime = 1099511628211UL;
            ulong hash = 14695981039346656037UL;
            unchecked
            {
                if (positions != null)
                    foreach (var p in positions)
                    {
                        hash = (hash ^ (uint)p.x.GetHashCode()) * prime;
                        hash = (hash ^ (uint)p.y.GetHashCode()) * prime;
                        hash = (hash ^ (uint)p.z.GetHashCode()) * prime;
                    }
                if (indices != null)
                    foreach (int index in indices) hash = (hash ^ (uint)index) * prime;
            }
            return (positions?.Length ?? 0).ToString(CultureInfo.InvariantCulture) + "/" + (indices?.Length ?? 0).ToString(CultureInfo.InvariantCulture) +
                   "/" + hash.ToString("x16", CultureInfo.InvariantCulture);
        }

        // Every setting a method can read, whether this row's method reads it or not: a key too fine only makes a part again.
        static void Settings(StringBuilder key, CollisionPlan.Resolved row)
        {
            key.Append((int)row.method).Append('/').Append(Number(row.tolerance)).Append('/').Append(Number(row.minDetail))
               .Append('/').Append(row.maxVertices).Append('/').Append(row.maxTriangles).Append('/').Append(row.resolution)
               .Append('/').Append(row.lod).Append('/').Append(row.maxShapes).Append('/').Append((int)row.primitive);
        }

        static string Number(float value) => value.ToString("R", CultureInfo.InvariantCulture);
    }
}
