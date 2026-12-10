using System;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // LOD Gen's level distance (LodDistance through TriangleBvhAcceleration): the walk used when the kernel cannot be
    // (no Burst package, compilation off, switched off), the same number on any number of threads, the Burst kernel
    // running compiled where Burst is on, the LOD Gen core giving the same levels either way, and the benchmark's
    // median / p95.
    public sealed class LodDistanceFallbackTests
    {
        static void Wavy(int n, int step, float lift, out Vector3[] vertices, out int[] triangles)
        {
            vertices = new Vector3[(n + 1) * (n + 1)];
            for (int y = 0; y <= n; y++)
                for (int x = 0; x <= n; x++)
                {
                    float gx = x * step, gy = y * step;
                    vertices[y * (n + 1) + x] = new Vector3(gx * .01f,
                        .03f * Mathf.Sin(gx / 7f) + .03f * Mathf.Cos(gy / 11f) + .01f * Mathf.Sin((gx + gy) / 3f) + lift, gy * .01f);
                }
            triangles = new int[n * n * 6];
            int k = 0;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int a = y * (n + 1) + x, b = a + 1, c = a + n + 1, d = c + 1;
                    triangles[k++] = a; triangles[k++] = c; triangles[k++] = b;
                    triangles[k++] = b; triangles[k++] = c; triangles[k++] = d;
                }
        }

        static void Kernel(bool off, Action body)
        {
            bool was = TriangleBvhAcceleration.off;
            TriangleBvhAcceleration.off = off;
            try { body(); }
            finally { TriangleBvhAcceleration.off = was; }
        }

        [Test]
        public void SwitchedOffTheManagedWalkIsUsed()
        {
            Kernel(true, () => Assert.AreEqual((TriangleBvhAcceleration.WorstFunc)TriangleBvhAcceleration.WorstManaged,
                TriangleBvhAcceleration.Worst));
        }

        [Test]
        public void WithoutTheHookOrWithCompilationOffTheManagedWalkIsUsed()
        {
            var worst = TriangleBvhAcceleration.worst;
            var enabled = TriangleBvhAcceleration.enabled;
            try
            {
                TriangleBvhAcceleration.worst = (tree, points, start, end, largest, radius, pieceOf) => throw new InvalidOperationException("kernel called");
                TriangleBvhAcceleration.enabled = () => false;
                Kernel(false, () =>
                {
                    Assert.AreEqual((TriangleBvhAcceleration.WorstFunc)TriangleBvhAcceleration.WorstManaged, TriangleBvhAcceleration.Worst);
                    Wavy(40, 1, 0, out var source, out var sourceTriangles);
                    Wavy(10, 4, 0, out var level, out var levelTriangles);
                    Assert.DoesNotThrow(() => new LodDistance(source, sourceTriangles).Measure(level, levelTriangles));
                });
                TriangleBvhAcceleration.worst = null;
                TriangleBvhAcceleration.enabled = () => true;
                Kernel(false, () => Assert.AreEqual((TriangleBvhAcceleration.WorstFunc)TriangleBvhAcceleration.WorstManaged,
                    TriangleBvhAcceleration.Worst));
            }
            finally
            {
                TriangleBvhAcceleration.worst = worst;
                TriangleBvhAcceleration.enabled = enabled;
            }
        }

        [Test]
        public void AnyNumberOfThreadsGivesTheSameNumber()
        {
            Wavy(150, 1, 0, out var source, out var sourceTriangles);
            Wavy(30, 5, .004f, out var level, out var levelTriangles);
            var distance = new LodDistance(source, sourceTriangles);
            int was = LodDistance.MaxThreads;
            try
            {
                foreach (bool off in new[] { true, false })
                    Kernel(off, () =>
                    {
                        LodDistance.MaxThreads = 1;
                        int one = BitConverter.SingleToInt32Bits(distance.Measure(level, levelTriangles));
                        foreach (int threads in new[] { 2, 3, -1 })
                        {
                            LodDistance.MaxThreads = threads;
                            Assert.AreEqual(one, BitConverter.SingleToInt32Bits(distance.Measure(level, levelTriangles)),
                                $"{threads} threads, kernel off {off}");
                        }
                    });
            }
            finally { LodDistance.MaxThreads = was; }
        }

        [Test]
        public void WithBurstOnTheKernelRunsCompiled()
        {
            if (TriangleBvhAcceleration.worst == null || TriangleBvhAcceleration.enabled == null)
                Assert.Ignore("com.unity.burst is not in the project.");
            if (!TriangleBvhAcceleration.enabled()) Assert.Ignore("Burst compilation is off.");
            Wavy(60, 1, 0, out var source, out var sourceTriangles);
            Wavy(12, 5, 0, out var level, out var levelTriangles);
            long compiled = TriangleBvhAcceleration.CompiledCalls, standIn = TriangleBvhAcceleration.StandInCalls;
            Kernel(false, () => new LodDistance(source, sourceTriangles).Measure(level, levelTriangles));
            Assert.Greater(TriangleBvhAcceleration.CompiledCalls, compiled, "no call of the kernel ran compiled");
            Assert.AreEqual(standIn, TriangleBvhAcceleration.StandInCalls, "a call of the kernel ran as Burst's C# stand-in");
        }

        [Test]
        public void TheLodGenCoreMakesTheSameLevelsWithTheKernelAndWithout()
        {
            if (!LodReducer.NativeReady(out string why)) Assert.Ignore(why);
            Wavy(120, 1, 0, out var positions, out var triangles);
            var uv = new Vector2[positions.Length];
            for (int i = 0; i < uv.Length; i++) uv[i] = new Vector2(positions[i].x, positions[i].z);
            var surface = new LodSurface(positions, new[] { triangles }, null, uv);
            var features = new LodFeatures(surface, LodFeatures.Settings.Default);
            var distance = LodChain.Distance(surface);
            LodLevel[] managed = null, kernel = null;
            Kernel(true, () => managed = LodChain.Run(features, distance, LodChainSettings.Default(3)));
            Kernel(false, () => kernel = LodChain.Run(features, distance, LodChainSettings.Default(3)));
            Assert.AreEqual(managed.Length, kernel.Length);
            for (int i = 0; i < managed.Length; i++)
            {
                Assert.AreEqual(managed[i].triangles, kernel[i].triangles, $"LOD{managed[i].lod} triangles");
                Assert.AreEqual(BitConverter.SingleToInt32Bits(managed[i].error), BitConverter.SingleToInt32Bits(kernel[i].error),
                    $"LOD{managed[i].lod} error {managed[i].error:R} vs {kernel[i].error:R}");
            }
        }

        [Test]
        public void TheBenchTakesTheMedianAndP95ByNearestRank()
        {
            var samples = new double[] { 9, 1, 8, 2, 7, 3, 6, 4, 5, 100 };
            Assert.AreEqual(5, LodDistanceBench.Stat(samples, .5));
            Assert.AreEqual(100, LodDistanceBench.Stat(samples, .95));
            Assert.AreEqual(9, LodDistanceBench.Stat(samples, .9));
            Assert.AreEqual(0, LodDistanceBench.Stat(new double[0], .5));
            Assert.AreEqual(4, LodDistanceBench.Stat(new double[] { 4 }, .95));
        }
    }
}
