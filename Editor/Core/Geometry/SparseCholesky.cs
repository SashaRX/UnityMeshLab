using System;
using System.Collections.Generic;
using System.Threading;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// A sparse symmetric positive definite matrix factored once as L·D·Lᵀ, then solved for as many
    /// right-hand sides as asked, each in two passes over the factor. The rows are renumbered by
    /// reverse Cuthill–McKee so the factor stays inside a narrow band (the envelope) of a mesh's
    /// Laplacian: a chart of 10,000 vertices keeps a few hundred entries a row.
    /// The matrix comes as the solvers keep it: CSR of the off-diagonal entries and the diagonal apart.
    /// <see cref="TryFactor"/> refuses a matrix that is not positive definite (a pivot that is not
    /// clearly positive: a piece of the mesh with nothing pinned) or whose envelope would be larger
    /// than <paramref name="maxEntries"/>; the caller then solves another way. Pure data, safe on a worker;
    /// one factor may be solved from several threads.
    /// </summary>
    internal sealed class SparseCholesky
    {
        /// <summary>Envelope entries at most by default: 16 million doubles, 128 MB.</summary>
        internal const long DefaultMaxEntries = 16L << 20;

        /// <summary>A pivot at most this share of its diagonal entry is taken as zero.</summary>
        const double PivotTolerance = 1e-12;

        readonly int n;
        /// <summary>New row → old row.</summary>
        readonly int[] order;
        /// <summary>Per new row, its first column inside the envelope.</summary>
        readonly int[] first;
        /// <summary>Per new row, where its entries from <see cref="first"/> to the column before the diagonal start in <see cref="lower"/>.</summary>
        readonly long[] start;
        readonly double[] lower;
        readonly double[] pivots;

        SparseCholesky(int n, int[] order, int[] first, long[] start, double[] lower, double[] pivots)
        {
            this.n = n; this.order = order; this.first = first; this.start = start; this.lower = lower; this.pivots = pivots;
        }

        internal int Size => n;

        /// <summary>Entries the factor holds below its diagonal.</summary>
        internal long Entries => lower.LongLength;

        /// <summary>
        /// The factor of the matrix whose row <c>i</c> holds <paramref name="diag"/>[i] on the diagonal and
        /// <paramref name="val"/>[k] at column <paramref name="col"/>[k] for k in [rowPtr[i], rowPtr[i+1]);
        /// the off-diagonal part must be symmetric. Null when it is not positive definite or too large.
        /// </summary>
        internal static SparseCholesky TryFactor(int[] rowPtr, int[] col, double[] val, double[] diag,
            long maxEntries = DefaultMaxEntries, CancellationToken token = default)
        {
            int n = diag.Length;
            if (n == 0) return null;
            var order = ReverseCuthillMcKee(n, rowPtr, col, val);
            var rank = new int[n];
            for (int i = 0; i < n; i++) rank[order[i]] = i;

            var first = new int[n];
            var start = new long[n + 1];
            for (int i = 0; i < n; i++)
            {
                int f = i, old = order[i];
                for (int k = rowPtr[old]; k < rowPtr[old + 1]; k++)
                {
                    if (val[k] == 0.0) continue;
                    int j = rank[col[k]];
                    if (j < f) f = j;
                }
                first[i] = f;
                start[i + 1] = start[i] + (i - f);
                if (start[i + 1] > maxEntries) return null;
            }

            var lower = new double[start[n]];
            var pivots = new double[n];
            // The matrix's lower half in the envelope; the fill-in stays inside it.
            for (int i = 0; i < n; i++)
            {
                int old = order[i];
                for (int k = rowPtr[old]; k < rowPtr[old + 1]; k++)
                {
                    int j = rank[col[k]];
                    if (j < i) lower[start[i] + (j - first[i])] += val[k];
                }
            }

            // Row by row: for j < i, u_j = a_ij − Σ_k l_jk·u_k over the columns both rows hold, l_ij = u_j / d_j;
            // d_i = a_ii − Σ_j u_j·l_ij. Row i's entries hold u until they are divided.
            for (int i = 0; i < n; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                int fi = first[i];
                long si = start[i] - fi;
                double d = diag[order[i]];
                for (int j = fi; j < i; j++)
                {
                    int fj = first[j];
                    long sj = start[j] - fj;
                    int from = fi > fj ? fi : fj;
                    double sum = lower[si + j];
                    for (int k = from; k < j; k++) sum -= lower[sj + k] * lower[si + k];
                    lower[si + j] = sum;
                }
                for (int j = fi; j < i; j++)
                {
                    double u = lower[si + j];
                    double l = u / pivots[j];
                    lower[si + j] = l;
                    d -= u * l;
                }
                double scale = diag[order[i]];
                if (!(d > PivotTolerance * Math.Abs(scale)) || double.IsInfinity(d)) return null;
                pivots[i] = d;
            }
            return new SparseCholesky(n, order, first, start, lower, pivots);
        }

        /// <summary>x = A⁻¹·b; <paramref name="b"/> and <paramref name="x"/> may be the same array.</summary>
        internal void Solve(double[] b, double[] x)
        {
            var y = new double[n];
            for (int i = 0; i < n; i++) y[i] = b[order[i]];
            // L·z = y, row by row.
            for (int i = 0; i < n; i++)
            {
                int fi = first[i];
                long si = start[i] - fi;
                double sum = y[i];
                for (int k = fi; k < i; k++) sum -= lower[si + k] * y[k];
                y[i] = sum;
            }
            for (int i = 0; i < n; i++) y[i] /= pivots[i];
            // Lᵀ·w = z, column by column from the last.
            for (int i = n - 1; i >= 0; i--)
            {
                int fi = first[i];
                long si = start[i] - fi;
                double xi = y[i];
                for (int k = fi; k < i; k++) y[k] -= lower[si + k] * xi;
            }
            for (int i = 0; i < n; i++) x[order[i]] = y[i];
        }

        /// <summary>
        /// The rows in reverse Cuthill–McKee order: each connected piece walked breadth first from a
        /// far vertex of small degree, neighbours by rising degree, the whole order reversed.
        /// </summary>
        static int[] ReverseCuthillMcKee(int n, int[] rowPtr, int[] col, double[] val)
        {
            var degree = new int[n];
            for (int i = 0; i < n; i++)
                for (int k = rowPtr[i]; k < rowPtr[i + 1]; k++)
                    if (val[k] != 0.0 && col[k] != i) degree[i]++;
            var order = new int[n];
            var placed = new bool[n];
            var level = new int[n];
            var neighbours = new List<int>();
            int count = 0;
            for (int seed = 0; seed < n; seed++)
            {
                if (placed[seed]) continue;
                int root = PeripheralRoot(seed, rowPtr, col, val, degree, level);
                int head = count;
                order[count++] = root;
                placed[root] = true;
                while (head < count)
                {
                    int v = order[head++];
                    neighbours.Clear();
                    for (int k = rowPtr[v]; k < rowPtr[v + 1]; k++)
                    {
                        int w = col[k];
                        if (val[k] == 0.0 || w == v || placed[w]) continue;
                        placed[w] = true;
                        neighbours.Add(w);
                    }
                    neighbours.Sort((a, b) => degree[a] != degree[b] ? degree[a].CompareTo(degree[b]) : a.CompareTo(b));
                    foreach (int w in neighbours) order[count++] = w;
                }
            }
            Array.Reverse(order);
            return order;
        }

        /// <summary>
        /// A vertex far from <paramref name="seed"/> in its piece (George–Liu): the walk is started again
        /// from the last level's vertex of least degree while the levels grow deeper.
        /// </summary>
        static int PeripheralRoot(int seed, int[] rowPtr, int[] col, double[] val, int[] degree, int[] level)
        {
            int root = seed, depth = -1;
            var queue = new List<int>();
            var touched = new List<int>();
            for (int round = 0; round < 8; round++)
            {
                foreach (int t in touched) level[t] = 0;
                touched.Clear();
                queue.Clear();
                queue.Add(root);
                level[root] = 1;
                touched.Add(root);
                for (int head = 0; head < queue.Count; head++)
                {
                    int v = queue[head];
                    for (int k = rowPtr[v]; k < rowPtr[v + 1]; k++)
                    {
                        int w = col[k];
                        if (val[k] == 0.0 || level[w] != 0) continue;
                        level[w] = level[v] + 1;
                        touched.Add(w);
                        queue.Add(w);
                    }
                }
                int last = level[queue[queue.Count - 1]];
                if (last <= depth) break;
                depth = last;
                int best = -1;
                for (int q = queue.Count - 1; q >= 0 && level[queue[q]] == last; q--)
                    if (best < 0 || degree[queue[q]] < degree[best] || (degree[queue[q]] == degree[best] && queue[q] < best)) best = queue[q];
                if (best == root) break;
                root = best;
            }
            foreach (int t in touched) level[t] = 0;
            return root;
        }
    }
}
