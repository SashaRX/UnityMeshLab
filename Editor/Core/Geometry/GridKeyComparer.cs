using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The comparers for a <see cref="Dictionary{TKey,TValue}"/> or <see cref="HashSet{T}"/> keyed
    /// by a grid cell, <see cref="Vector2Int"/> or <see cref="Vector3Int"/>. Unity's own hashes fold
    /// the coordinates with a few shifts (<c>x ^ (y &lt;&lt; 2)</c> for a Vector2Int), so the cells
    /// of a grid, whose coordinates are small and close together, share a handful of hashes and
    /// every lookup walks a long chain: a million cells of a 1000 × 1000 grid took 2 s to add
    /// instead of 0.2 s, a cube of Vector3Int cells or cells on one floor twice to three times as
    /// long as they need. These mix all the bits (SplitMix64's finaliser, as
    /// <see cref="PackedKeyComparer"/>). Which keys are equal, and the order a collection holds
    /// its entries in, stay as they were: only the speed changes.
    /// </summary>
    internal static class GridKeyComparer
    {
        internal static readonly IEqualityComparer<Vector2Int> Cell2 = new Comparer2();
        internal static readonly IEqualityComparer<Vector3Int> Cell3 = new Comparer3();

        static int Mix(ulong z)
        {
            z += 0x9E3779B97F4A7C15ul;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ul;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBul;
            return (int)(z ^ (z >> 31));
        }

        sealed class Comparer2 : IEqualityComparer<Vector2Int>
        {
            public bool Equals(Vector2Int a, Vector2Int b) => a.x == b.x && a.y == b.y;

            public int GetHashCode(Vector2Int k) => Mix((uint)k.x | ((ulong)(uint)k.y << 32));
        }

        sealed class Comparer3 : IEqualityComparer<Vector3Int>
        {
            public bool Equals(Vector3Int a, Vector3Int b) => a.x == b.x && a.y == b.y && a.z == b.z;

            public int GetHashCode(Vector3Int k) =>
                Mix(((uint)k.x | ((ulong)(uint)k.y << 32)) ^ ((ulong)(uint)k.z * 0xD6E8FEB86659FD93ul));
        }
    }
}
