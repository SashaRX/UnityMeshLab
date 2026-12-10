// VisibilityCellHashes.cs — triangles hashed by columns of the ground: each column (a square of the ground, any height)
// holds the sum of the hashes of the triangles over it, so two reads of the same triangles give the same column hashes
// whatever their order, and a column differs only where a triangle over it changed. Around gives one hash for the columns
// of a box: a test whose answer hangs only on the triangles near a place (a wall between two points, a floor within reach)
// is known to stand as answered while that hash stands (VisibilityWalkingMemo). Plain data: built on one thread, then read
// from any number at once.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class VisibilityCellHashes
    {
        /// <summary>The side of a column of the walls, metres.</summary>
        internal const float WallCell = 4f;
        /// <summary>The side of a column of the walking's floors, metres.</summary>
        internal const float FloorCell = 4f;
        // A triangle over more columns a side than this is hashed into every box (Around) instead of into its columns.
        const int MostSpan = 64;
        // A box over more columns than this gets no hash: its test is made again.
        const long MostColumns = 1L << 16;

        readonly float size;
        readonly Dictionary<Vector2Int, ulong> columns = new Dictionary<Vector2Int, ulong>(GridKeyComparer.Cell2);
        ulong large;

        internal VisibilityCellHashes(float size) => this.size = Mathf.Max(.25f, size);

        internal VisibilityCellHashes(float size, List<ProbeTriangle> triangles) : this(size)
        {
            foreach (var t in triangles) Add(t.a, t.b, t.c);
        }

        /// <summary>How many columns hold a triangle.</summary>
        internal int Count => columns.Count;

        /// <summary>Adds a triangle to the columns its box stands over.</summary>
        internal void Add(Vector3 a, Vector3 b, Vector3 c)
        {
            ulong hash = Triangle(a, b, c);
            float minX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), maxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
            float minZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z)), maxZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z));
            if (!Finite(minX) || !Finite(maxX) || !Finite(minZ) || !Finite(maxZ))
            {
                large += hash;
                return;
            }
            int x0 = Column(minX), x1 = Column(maxX), z0 = Column(minZ), z1 = Column(maxZ);
            if (x1 - x0 >= MostSpan || z1 - z0 >= MostSpan)
            {
                large += hash;
                return;
            }
            for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++)
                {
                    var key = new Vector2Int(x, z);
                    columns.TryGetValue(key, out ulong sum);
                    columns[key] = sum + hash;
                }
        }

        /// <summary>
        /// One hash of the columns of the ground under the box from min to max (x, z; any height) and of the triangles over
        /// every box: false when the box covers too many columns to hash (its test is made again).
        /// </summary>
        internal bool Around(Vector3 min, Vector3 max, out ulong hash)
        {
            hash = Mix(large ^ 0x5bd1e995ul);
            if (!Finite(min.x) || !Finite(min.z) || !Finite(max.x) || !Finite(max.z)) return false;
            int x0 = Column(min.x), x1 = Column(max.x), z0 = Column(min.z), z1 = Column(max.z);
            if ((long)(x1 - x0 + 1) * (z1 - z0 + 1) > MostColumns) return false;
            for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++)
                    if (columns.TryGetValue(new Vector2Int(x, z), out ulong sum))
                        // Where a column stands counts: the same triangles a column over are another neighbourhood.
                        hash += Mix(sum ^ Mix(((ulong)(uint)x << 32) | (uint)z));
            return true;
        }

        int Column(float v) => Mathf.FloorToInt(v / size);

        static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        /// <summary>A triangle's hash: its corners' bits, in their order.</summary>
        internal static ulong Triangle(Vector3 a, Vector3 b, Vector3 c)
        {
            ulong h = 0xcbf29ce484222325ul;
            h = Step(h, a.x); h = Step(h, a.y); h = Step(h, a.z);
            h = Step(h, b.x); h = Step(h, b.y); h = Step(h, b.z);
            h = Step(h, c.x); h = Step(h, c.y); h = Step(h, c.z);
            return Mix(h);
        }

        static ulong Step(ulong h, float v) => Mix(h ^ (uint)BitConverter.SingleToInt32Bits(v)) + 0x9E3779B97F4A7C15ul;

        /// <summary>A number's bits mixed through (splitmix64's finaliser).</summary>
        internal static ulong Mix(ulong z)
        {
            z += 0x9E3779B97F4A7C15ul;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ul;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBul;
            return z ^ (z >> 31);
        }

        /// <summary>A float's bits as a hash.</summary>
        internal static ulong Of(float v) => Mix((uint)BitConverter.SingleToInt32Bits(v));
    }
}
