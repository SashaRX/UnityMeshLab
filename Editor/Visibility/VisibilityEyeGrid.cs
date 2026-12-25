// VisibilityEyeGrid.cs — the eyes of a run filed in columns over the ground, so that an object asks only the eyes near it:
// its nearest eyes, its nearest eye's distance, the eyes in reach of it. Every answer is the one a walk over all the eyes
// gives; eyes at the same distance are taken in the order of their index. The places of the ground are filed the same way,
// for the ones over an object (Around). Built once per run, read by many threads.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed class VisibilityEyeGrid
    {
        // About this many eyes to a column at most, and no column narrower than this, metres.
        const int EyesPerColumn = 8;
        const float SmallestColumn = 1f;
        // A side of the grid holds at most this many columns.
        const int MostColumns = 2048;

        // A bound shrunk and a reach grown by a little more than float rounding of a distance can move them: an eye just
        // past either is still walked.
        static float Less(float bound) => bound == float.MaxValue ? bound : bound * .9999f - 1e-3f;
        static float More(float reach) => reach * 1.0001f + 1e-3f;

        readonly Vector3[] eyes;
        readonly float originX, originZ, size, minY, maxY;
        readonly int columnsX, columnsZ;
        // The eyes of column (x, z), in the order of their index: order[start[x + z * columnsX] .. start[... + 1]).
        readonly int[] start, order;

        public VisibilityEyeGrid(Vector3[] eyes)
        {
            this.eyes = eyes ?? Array.Empty<Vector3>();
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            minY = float.MaxValue;
            maxY = float.MinValue;
            foreach (var e in this.eyes)
            {
                minY = Mathf.Min(minY, e.y); maxY = Mathf.Max(maxY, e.y);
                minX = Mathf.Min(minX, e.x); maxX = Mathf.Max(maxX, e.x);
                minZ = Mathf.Min(minZ, e.z); maxZ = Mathf.Max(maxZ, e.z);
            }
            if (this.eyes.Length == 0) { minX = minZ = minY = 0f; maxX = maxZ = maxY = 0f; }
            float width = maxX - minX, depth = maxZ - minZ;
            float area = Mathf.Max(width * depth, 1e-6f);
            float columns = Mathf.Max(1f, this.eyes.Length / (float)EyesPerColumn);
            size = Mathf.Max(SmallestColumn, Mathf.Sqrt(area / columns), width / MostColumns, depth / MostColumns);
            originX = minX;
            originZ = minZ;
            columnsX = Mathf.Clamp(Mathf.FloorToInt(width / size) + 1, 1, MostColumns + 1);
            columnsZ = Mathf.Clamp(Mathf.FloorToInt(depth / size) + 1, 1, MostColumns + 1);
            start = new int[columnsX * columnsZ + 1];
            var cell = new int[this.eyes.Length];
            for (int i = 0; i < this.eyes.Length; i++)
            {
                cell[i] = ColumnX(this.eyes[i].x) + ColumnZ(this.eyes[i].z) * columnsX;
                start[cell[i] + 1]++;
            }
            for (int c = 0; c < columnsX * columnsZ; c++) start[c + 1] += start[c];
            order = new int[this.eyes.Length];
            var fill = (int[])start.Clone();
            for (int i = 0; i < this.eyes.Length; i++) order[fill[cell[i]]++] = i;
        }

        int ColumnX(float x) => Mathf.Clamp((int)Math.Floor((x - originX) / size), 0, columnsX - 1);
        int ColumnZ(float z) => Mathf.Clamp((int)Math.Floor((z - originZ) / size), 0, columnsZ - 1);

        // The columns visited, x0..x1 by z0..z1, and the least horizontal distance from the rectangle (minX..maxX, minZ..maxZ)
        // to any eye outside them: past a side with no column beyond, none.
        float Beyond(int x0, int x1, int z0, int z1, float minX, float maxX, float minZ, float maxZ)
        {
            float bound = float.MaxValue;
            if (x0 > 0) bound = Mathf.Min(bound, Mathf.Max(0f, minX - (originX + x0 * size)));
            if (x1 < columnsX - 1) bound = Mathf.Min(bound, Mathf.Max(0f, originX + (x1 + 1) * size - maxX));
            if (z0 > 0) bound = Mathf.Min(bound, Mathf.Max(0f, minZ - (originZ + z0 * size)));
            if (z1 < columnsZ - 1) bound = Mathf.Min(bound, Mathf.Max(0f, originZ + (z1 + 1) * size - maxZ));
            return bound;
        }

        // Calls take for each eye of the ring r around column (cx, cz) (the column itself at r = 0); false: the ring is
        // past the grid on every side.
        bool Ring(int cx, int cz, int r, Action<int> take)
        {
            int x0 = cx - r, x1 = cx + r, z0 = cz - r, z1 = cz + r;
            if (x0 < 0 && z0 < 0 && x1 >= columnsX && z1 >= columnsZ) return false;
            for (int z = Math.Max(z0, 0); z <= Math.Min(z1, columnsZ - 1); z++)
            {
                bool edgeRow = z == z0 || z == z1;
                for (int x = Math.Max(x0, 0); x <= Math.Min(x1, columnsX - 1); x++)
                {
                    if (!edgeRow && x != x0 && x != x1) continue;
                    int c = x + z * columnsX;
                    for (int i = start[c]; i < start[c + 1]; i++) take(order[i]);
                }
            }
            return true;
        }

        /// <summary>
        /// Calls take for each point of the columns under the rectangle: every point in it, and some around it. The order is
        /// the columns' own.
        /// </summary>
        public void Around(float minX, float maxX, float minZ, float maxZ, Action<Vector3> take)
        {
            // Held to the grid before the column is worked out: a side out at infinity has none.
            int x0 = ColumnX(Mathf.Max(minX, originX)), x1 = ColumnX(Mathf.Min(maxX, originX + columnsX * size));
            int z0 = ColumnZ(Mathf.Max(minZ, originZ)), z1 = ColumnZ(Mathf.Min(maxZ, originZ + columnsZ * size));
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    int c = x + z * columnsX;
                    for (int i = start[c]; i < start[c + 1]; i++) take(eyes[order[i]]);
                }
        }

        /// <summary>
        /// The least distance from the bounds to an eye (Bounds.SqrDistance's root), as a walk over every eye finds it;
        /// float.MaxValue with no eyes.
        /// </summary>
        public float NearestDistance(Bounds bounds)
        {
            float best = float.MaxValue;
            if (eyes.Length == 0) return best;
            var min = bounds.min;
            var max = bounds.max;
            int cx = ColumnX(bounds.center.x), cz = ColumnZ(bounds.center.z);
            float above = Vertical(min.y, max.y);
            for (int r = 0; ; r++)
            {
                if (!Ring(cx, cz, r, e => best = Mathf.Min(best, Mathf.Sqrt(bounds.SqrDistance(eyes[e]))))) break;
                if (best <= Less(Apart(Beyond(cx - r, cx + r, cz - r, cz + r, min.x, max.x, min.z, max.z), above))) break;
            }
            return best;
        }

        // An eye's place in an order by distance, then index: the bits of a distance that is not negative order as it does.
        static long Key(float distance, int eye) => ((long)BitConverter.SingleToInt32Bits(distance) << 32) | (uint)eye;
        static int Eye(long key) => (int)(key & 0xFFFFFFFFL);

        /// <summary>
        /// Up to count eyes nearest the centre (by squared distance, then index) among those in reach of the sphere: within
        /// maxDistance + radius of the centre, every eye when maxDistance is float.MaxValue. In that order.
        /// </summary>
        public int[] Nearest(Vector3 centre, float radius, float maxDistance, int count)
        {
            if (count <= 0 || eyes.Length == 0) return Array.Empty<int>();
            float reach = maxDistance + radius;
            bool limited = maxDistance < float.MaxValue;
            // The count nearest found so far, by key: a max-heap, its root the farthest of them.
            var heap = new long[count];
            int n = 0;
            float above = Vertical(centre.y, centre.y);
            int cx = ColumnX(centre.x), cz = ColumnZ(centre.z);
            for (int r = 0; ; r++)
            {
                bool more = Ring(cx, cz, r, e =>
                {
                    float d = (eyes[e] - centre).sqrMagnitude;
                    if (limited && d > reach * reach) return;
                    long key = Key(d, e);
                    if (n < count) Push(heap, ref n, key);
                    else if (key < heap[0]) Replace(heap, n, key);
                });
                if (!more) break;
                float beyond = Less(Apart(Beyond(cx - r, cx + r, cz - r, cz + r, centre.x, centre.x, centre.z, centre.z), above));
                // No eye left outside is in reach, or the count found already stand nearer than any of them can.
                if (beyond == float.MaxValue || limited && beyond > More(reach)) break;
                if (n == count && beyond > 0f && BitConverter.Int32BitsToSingle((int)(heap[0] >> 32)) < beyond * beyond) break;
            }
            Array.Sort(heap, 0, n);
            var nearest = new int[n];
            for (int i = 0; i < n; i++) nearest[i] = Eye(heap[i]);
            return nearest;
        }

        static void Push(long[] heap, ref int n, long key)
        {
            int i = n++;
            heap[i] = key;
            while (i > 0)
            {
                int p = (i - 1) / 2;
                if (heap[p] >= heap[i]) break;
                (heap[p], heap[i]) = (heap[i], heap[p]);
                i = p;
            }
        }

        static void Replace(long[] heap, int n, long key)
        {
            heap[0] = key;
            int i = 0;
            while (true)
            {
                int l = i * 2 + 1, r = l + 1, top = i;
                if (l < n && heap[l] > heap[top]) top = l;
                if (r < n && heap[r] > heap[top]) top = r;
                if (top == i) break;
                (heap[top], heap[i]) = (heap[i], heap[top]);
                i = top;
            }
        }

        // How far the heights low..high stand from every eye's height: an object above or below the walking is at least
        // that far from any eye, however near across.
        float Vertical(float low, float high) => Mathf.Max(0f, Mathf.Max(minY - high, low - maxY));

        // A distance across and one up joined; across float.MaxValue: no eye left.
        static float Apart(float across, float up) => across == float.MaxValue ? across : Mathf.Sqrt(across * across + up * up);

        /// <summary>
        /// The eyes (all of them when which is null) whose distance from the centre less radius is within maxDistance, the
        /// nearest first (by Vector3.Distance, then index), except those in except.
        /// </summary>
        public int[] InReach(int[] which, Vector3 centre, float radius, float maxDistance, HashSet<int> except, System.Threading.CancellationToken cancel)
        {
            var keys = new List<long>(Math.Min(which?.Length ?? eyes.Length, 4096));
            void Take(int e)
            {
                if (except != null && except.Contains(e)) return;
                float d = Vector3.Distance(eyes[e], centre);
                if (d - radius > maxDistance) return;
                keys.Add(Key(d, e));
            }
            if (which != null)
                for (int c = 0; c < which.Length; c++)
                {
                    if ((c & 255) == 0) cancel.ThrowIfCancellationRequested();
                    Take(which[c]);
                }
            else if (maxDistance >= float.MaxValue || eyes.Length == 0)
                for (int e = 0; e < eyes.Length; e++)
                {
                    if ((e & 4095) == 0) cancel.ThrowIfCancellationRequested();
                    Take(e);
                }
            else
            {
                // The columns within reach horizontally: an eye farther across is farther in all.
                float reach = More(maxDistance + radius);
                int x0 = ColumnX(centre.x - reach), x1 = ColumnX(centre.x + reach);
                int z0 = ColumnZ(centre.z - reach), z1 = ColumnZ(centre.z + reach);
                for (int z = z0; z <= z1; z++)
                {
                    cancel.ThrowIfCancellationRequested();
                    for (int x = x0; x <= x1; x++)
                    {
                        int c = x + z * columnsX;
                        for (int i = start[c]; i < start[c + 1]; i++) Take(order[i]);
                    }
                }
            }
            var sorted = keys.ToArray();
            Array.Sort(sorted);
            var result = new int[sorted.Length];
            for (int i = 0; i < sorted.Length; i++) result[i] = Eye(sorted[i]);
            return result;
        }
    }
}
