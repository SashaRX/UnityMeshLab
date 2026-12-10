using System;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // LOD Gen's level distance through the Burst kernel (TriangleBvhAcceleration) against the C# walk: the same number to
    // the bit, on a whole surface and on one in separate parts (each counting at most its radius). Ignored without
    // com.unity.burst or with its compilation off.
    public sealed class TriangleBvhBurstQueriesTests
    {
        [Test]
        public void TheKernelMeasuresALevelAsTheManagedWalkDoes()
        {
            if (TriangleBvhAcceleration.worst == null || TriangleBvhAcceleration.enabled == null)
                Assert.Ignore("com.unity.burst is not in the project.");
            if (!TriangleBvhAcceleration.enabled()) Assert.Ignore("Burst compilation is off.");

            Surface(120, 1, 0, out var source, out var sourceTriangles);
            Surface(30, 4, 0, out var level, out var levelTriangles);
            Surface(120, 1, 4, out var parts, out var partTriangles);
            var whole = new LodDistance(source, sourceTriangles);
            var parted = new LodDistance(parts, partTriangles);
            foreach (var (distance, piecesMayGo) in new[] { (whole, false), (whole, true), (parted, true), (parted, false) })
            {
                float managed, kernel;
                long compiled = TriangleBvhAcceleration.CompiledCalls;
                bool off = TriangleBvhAcceleration.off;
                try
                {
                    TriangleBvhAcceleration.off = true;
                    managed = distance.Measure(level, levelTriangles, piecesMayGo);
                    TriangleBvhAcceleration.off = false;
                    kernel = distance.Measure(level, levelTriangles, piecesMayGo);
                }
                finally { TriangleBvhAcceleration.off = off; }
                if (TriangleBvhAcceleration.CompiledCalls == compiled)
                    Assert.Inconclusive("The Burst kernel ran as its C# stand-in, not compiled: nothing to compare.");
                Assert.AreEqual(BitConverter.SingleToInt32Bits(managed), BitConverter.SingleToInt32Bits(kernel),
                    $"parts {distance == parted}, pieces may go {piecesMayGo}: C# {managed:R}, kernel {kernel:R}");
            }
        }

        // An n×n grid of quads, step cm apart, on a wave; tile > 0 cuts it into tiles of tile×tile quads, each lifted apart.
        static void Surface(int n, int step, int tile, out Vector3[] vertices, out int[] triangles)
        {
            var v = new System.Collections.Generic.List<Vector3>();
            var t = new System.Collections.Generic.List<int>();
            int size = tile > 0 ? tile : n;
            var rnd = new System.Random(5);
            for (int ty = 0; ty < n / size; ty++)
                for (int tx = 0; tx < n / size; tx++)
                {
                    float lift = tile > 0 ? (float)rnd.NextDouble() * .02f : 0;
                    int first = v.Count;
                    for (int y = 0; y <= size; y++)
                        for (int x = 0; x <= size; x++)
                        {
                            float gx = (tx * size + x) * step, gy = (ty * size + y) * step;
                            v.Add(new Vector3(gx * .01f, .03f * Mathf.Sin(gx / 7f) + .03f * Mathf.Cos(gy / 11f) + lift, gy * .01f));
                        }
                    for (int y = 0; y < size; y++)
                        for (int x = 0; x < size; x++)
                        {
                            int a = first + y * (size + 1) + x, b = a + 1, c = a + size + 1, d = c + 1;
                            t.Add(a); t.Add(c); t.Add(b); t.Add(b); t.Add(c); t.Add(d);
                        }
                }
            vertices = v.ToArray(); triangles = t.ToArray();
        }
    }
}
