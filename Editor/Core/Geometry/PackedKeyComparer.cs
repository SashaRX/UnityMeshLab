using System.Collections.Generic;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The comparer for a <see cref="Dictionary{TKey,TValue}"/> or <see cref="HashSet{T}"/> keyed by
    /// two ints packed in a <see cref="long"/>: an edge's two vertices, a grid cell's two
    /// coordinates. The default hash of a long folds its halves together (<c>lo ^ hi</c>), so the
    /// edges of a mesh, whose two vertices are numbered close together, land in a handful of buckets
    /// and every lookup walks the same long chain: a 40,000-vertex chart's edges took 4 s to count.
    /// This one mixes all 64 bits (SplitMix64's finaliser). Which keys are equal, and the order a
    /// collection holds its entries in, stay as they were: only the speed changes. A key packed
    /// in a <see cref="ulong"/> takes the same comparer.
    /// </summary>
    internal sealed class PackedKeyComparer : IEqualityComparer<long>, IEqualityComparer<ulong>
    {
        internal static readonly PackedKeyComparer Instance = new PackedKeyComparer();

        PackedKeyComparer() { }

        public bool Equals(long x, long y) => x == y;

        public int GetHashCode(long key)
        {
            ulong z = (ulong)key + 0x9E3779B97F4A7C15ul;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ul;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBul;
            return (int)(z ^ (z >> 31));
        }

        public bool Equals(ulong x, ulong y) => x == y;

        public int GetHashCode(ulong key) => GetHashCode((long)key);
    }
}
