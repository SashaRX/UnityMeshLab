using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// The factor ARAP's global step is solved with: it answers the system it was given, on a
    /// Laplacian as the charts make one, and refuses what it cannot factor so the caller falls back.
    /// </summary>
    public sealed class SparseCholeskyTests
    {
        // A grid's Laplacian with weights from a fixed seed, one corner pinned (its row and column left out).
        static (int[] rowPtr, int[] col, double[] val, double[] diag) Grid(int size, bool pinned = true, int seed = 7)
        {
            var random = new Random(seed);
            int count = size * size;
            var weights = new Dictionary<(int, int), double>();
            void Edge(int a, int b) => weights[(Math.Min(a, b), Math.Max(a, b))] = 0.25 + random.NextDouble();
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    int v = y * size + x;
                    if (x + 1 < size) Edge(v, v + 1);
                    if (y + 1 < size) Edge(v, v + size);
                    if (x + 1 < size && y + 1 < size) Edge(v, v + size + 1);
                }
            int skip = pinned ? 0 : -1, n = pinned ? count - 1 : count;
            int Row(int v) => pinned ? v - 1 : v;
            var rows = new List<(int, double)>[n];
            for (int i = 0; i < n; i++) rows[i] = new List<(int, double)>();
            var diag = new double[n];
            foreach (var pair in weights)
            {
                var (a, b) = pair.Key;
                if (a != skip) diag[Row(a)] += pair.Value;
                if (b != skip) diag[Row(b)] += pair.Value;
                if (a == skip || b == skip) continue;
                rows[Row(a)].Add((Row(b), -pair.Value));
                rows[Row(b)].Add((Row(a), -pair.Value));
            }
            var rowPtr = new int[n + 1];
            var col = new List<int>();
            var val = new List<double>();
            for (int i = 0; i < n; i++)
            {
                foreach (var (j, w) in rows[i]) { col.Add(j); val.Add(w); }
                rowPtr[i + 1] = col.Count;
            }
            return (rowPtr, col.ToArray(), val.ToArray(), diag);
        }

        static double[] Multiply(int[] rowPtr, int[] col, double[] val, double[] diag, double[] x)
        {
            var y = new double[diag.Length];
            for (int i = 0; i < diag.Length; i++)
            {
                double sum = diag[i] * x[i];
                for (int k = rowPtr[i]; k < rowPtr[i + 1]; k++) sum += val[k] * x[col[k]];
                y[i] = sum;
            }
            return y;
        }

        [Test]
        public void SolvesAPinnedLaplacian()
        {
            var (rowPtr, col, val, diag) = Grid(40);
            var factor = SparseCholesky.TryFactor(rowPtr, col, val, diag);
            Assert.That(factor, Is.Not.Null);
            var random = new Random(3);
            var b = new double[diag.Length];
            for (int i = 0; i < b.Length; i++) b[i] = random.NextDouble() - 0.5;
            var x = new double[b.Length];
            factor.Solve(b, x);
            var back = Multiply(rowPtr, col, val, diag, x);
            double worst = 0, scale = 0;
            for (int i = 0; i < b.Length; i++) { worst = Math.Max(worst, Math.Abs(back[i] - b[i])); scale = Math.Max(scale, Math.Abs(b[i])); }
            Assert.That(worst, Is.LessThan(1e-9 * scale), "A·x gives b back");
        }

        [Test]
        public void SolvingInPlaceGivesTheSameAnswer()
        {
            var (rowPtr, col, val, diag) = Grid(12);
            var factor = SparseCholesky.TryFactor(rowPtr, col, val, diag);
            var b = new double[diag.Length];
            for (int i = 0; i < b.Length; i++) b[i] = Math.Sin(i);
            var x = new double[b.Length];
            factor.Solve(b, x);
            factor.Solve(b, b);
            Assert.That(b, Is.EqualTo(x));
        }

        [Test]
        public void KeepsTheFactorInsideABand()
        {
            var (rowPtr, col, val, diag) = Grid(60);
            var factor = SparseCholesky.TryFactor(rowPtr, col, val, diag);
            Assert.That(factor, Is.Not.Null);
            // Renumbered, a 60×60 grid's rows hold about two grid rows each, not the whole matrix.
            Assert.That(factor.Entries, Is.LessThan((long)diag.Length * 4 * 60));
        }

        [Test]
        public void RefusesALaplacianWithNothingPinned()
        {
            var (rowPtr, col, val, diag) = Grid(10, pinned: false);
            Assert.That(SparseCholesky.TryFactor(rowPtr, col, val, diag), Is.Null, "singular: the caller solves another way");
        }

        [Test]
        public void RefusesAFactorLargerThanAllowed()
        {
            var (rowPtr, col, val, diag) = Grid(30);
            Assert.That(SparseCholesky.TryFactor(rowPtr, col, val, diag, maxEntries: 100), Is.Null);
        }

        [Test]
        public void ArapStillFlattensAChart()
        {
            // A bent sheet of 30×30 vertices with a stretched UV: ARAP's result keeps every triangle's turn.
            int size = 30;
            var positions = new UnityEngine.Vector3[size * size];
            var uv = new float[size * size * 2];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)(size - 1), v = y / (float)(size - 1);
                    positions[y * size + x] = new UnityEngine.Vector3(u, 0.3f * (float)Math.Sin(u * 6), v);
                    uv[(y * size + x) * 2] = u * u;
                    uv[(y * size + x) * 2 + 1] = v;
                }
            var triangles = new List<int>();
            for (int y = 0; y + 1 < size; y++)
                for (int x = 0; x + 1 < size; x++)
                {
                    int a = y * size + x;
                    triangles.AddRange(new[] { a, a + size, a + 1, a + 1, a + size, a + size + 1 });
                }
            var faces = new int[triangles.Count / 3];
            for (int f = 0; f < faces.Length; f++) faces[f] = f;
            var vertices = new int[positions.Length];
            for (int v = 0; v < vertices.Length; v++) vertices[v] = v;
            bool sameTurn(float[] coordinates, int f)
            {
                int a = triangles[f * 3], b = triangles[f * 3 + 1], c = triangles[f * 3 + 2];
                double area = (coordinates[b * 2] - coordinates[a * 2]) * (coordinates[c * 2 + 1] - coordinates[a * 2 + 1])
                    - (coordinates[c * 2] - coordinates[a * 2]) * (coordinates[b * 2 + 1] - coordinates[a * 2 + 1]);
                return area < 0;
            }
            Assert.That(ArapParameterization.Reparameterize(positions, triangles.ToArray(), faces, vertices, uv, 20, out _), Is.True);
            int sameAsFirst = 0;
            bool first = sameTurn(uv, 0);
            for (int f = 0; f < faces.Length; f++) if (sameTurn(uv, f) == first) sameAsFirst++;
            Assert.That(sameAsFirst, Is.EqualTo(faces.Length), "no triangle folds over");
        }
    }
}
