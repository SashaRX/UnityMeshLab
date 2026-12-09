using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The comparer for a <see cref="Dictionary{TKey,TValue}"/> or <see cref="HashSet{T}"/> keyed
    /// by <see cref="Vector3"/>: equality is <see cref="Vector3.Equals(Vector3)"/>'s, the hash mixes
    /// the three components' bits. Unity's own hash, <c>x ^ (y &lt;&lt; 2) ^ (z &gt;&gt; 2)</c> over
    /// the float bits, collides 10–20 times over on positions on a lattice (probe grids, snapped
    /// vertices), so every lookup walks a long chain. Which keys are equal, and the order a
    /// collection holds its entries in, stay as they were: only the speed changes.
    /// </summary>
    internal sealed class ExactVector3Comparer : IEqualityComparer<Vector3>
    {
        internal static readonly ExactVector3Comparer Instance = new ExactVector3Comparer();

        ExactVector3Comparer() { }

        public bool Equals(Vector3 a, Vector3 b) => a.Equals(b);

        public int GetHashCode(Vector3 v) => HashCode.Combine(Bits(v.x), Bits(v.y), Bits(v.z));

        // −0 equals +0 and so hashes alike; every NaN hashes alike, whether NaN equals NaN or not.
        static int Bits(float value)
        {
            if (value == 0f) return 0;
            if (float.IsNaN(value)) return 0x7FC00000;
            return BitConverter.SingleToInt32Bits(value);
        }
    }
}
