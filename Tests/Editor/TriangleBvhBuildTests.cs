using System;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // TriangleBvh's build on the cores (past 65,536 triangles) against the build on one thread: the same tree node
    // for node, and a cancel still reads as an OperationCanceledException.
    public sealed class TriangleBvhBuildTests
    {
        // A wavy grid of n×n quads plus a cloud of loose triangles, coincident centroids among them.
        static void Mesh(int n, out Vector3[] vertices, out int[] triangles)
        {
            var v = new List<Vector3>(); var t = new List<int>();
            for (int y = 0; y <= n; y++)
                for (int x = 0; x <= n; x++)
                    v.Add(new Vector3(x * .01f, .03f * Mathf.Sin(x / 7f) + .02f * Mathf.Cos(y / 5f), y * .01f));
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int a = y * (n + 1) + x, b = a + 1, c = a + n + 1, d = c + 1;
                    t.Add(a); t.Add(c); t.Add(b); t.Add(b); t.Add(c); t.Add(d);
                }
            var rnd = new System.Random(3);
            for (int i = 0; i < 20000; i++)
            {
                var p = i % 4 == 0 ? new Vector3(1, 1, 1) : new Vector3((float)rnd.NextDouble() * 3, (float)rnd.NextDouble(), (float)rnd.NextDouble() * 3);
                for (int k = 0; k < 3; k++) { t.Add(v.Count); v.Add(p + new Vector3(k == 1 ? .01f : 0, 0, k == 2 ? .01f : 0)); }
            }
            vertices = v.ToArray(); triangles = t.ToArray();
        }

        [Test]
        public void TheTreeBuiltOnTheCoresIsTheTreeBuiltOnOneThread()
        {
            Mesh(220, out var vertices, out var triangles);
            Assert.That(triangles.Length / 3, Is.GreaterThan(1 << 16), "the mesh must be large enough for the build on the cores");
            TriangleBvh one, cores;
            try { TriangleBvh.BuildOnCores = false; one = new TriangleBvh(vertices, triangles); }
            finally { TriangleBvh.BuildOnCores = true; }
            cores = new TriangleBvh(vertices, triangles);

            CollectionAssert.AreEqual(one.TriangleOrder, cores.TriangleOrder);
            Assert.AreEqual(one.Nodes.Length, cores.Nodes.Length);
            for (int i = 0; i < one.Nodes.Length; i++)
            {
                var a = one.Nodes[i]; var b = cores.Nodes[i];
                Assert.IsTrue(a.bMin == b.bMin && a.bMax == b.bMax && a.left == b.left && a.right == b.right
                    && a.triStart == b.triStart && a.triCount == b.triCount, $"node {i} differs");
            }
            var probe = new Vector3(.7f, .5f, 1.3f);
            Assert.AreEqual(one.FindNearest(probe).distSq, cores.FindNearest(probe).distSq);
        }

        [Test]
        public void AnyWithinFromTheLastTriangleFound_AnswersAsTheWholeSearch()
        {
            Mesh(40, out var vertices, out var triangles);
            var tree = new TriangleBvh(vertices, triangles);
            var rnd = new System.Random(7);
            int hint = -1, hits = 0;
            var point = new Vector3(.2f, .1f, .2f);
            for (int i = 0; i < 4000; i++)
            {
                // A walk of points one beside the last, now and then a jump, at radii from none to far.
                point = i % 97 == 0
                    ? new Vector3((float)rnd.NextDouble() * 3, (float)rnd.NextDouble() * 1.2f - .1f, (float)rnd.NextDouble() * 3)
                    : point + new Vector3((float)rnd.NextDouble() - .5f, (float)rnd.NextDouble() - .5f, (float)rnd.NextDouble() - .5f) * .02f;
                float radius = (float)rnd.NextDouble() * .1f;
                bool whole = tree.FindNearest(point, radius).triangleIndex >= 0;
                Assert.AreEqual(whole, tree.AnyWithin(point, radius * radius, ref hint), $"point {i}");
                if (whole) { hits++; Assert.That(hint, Is.InRange(0, triangles.Length / 3 - 1)); }
            }
            Assert.That(hits, Is.GreaterThan(100), "the walk must find triangles often enough to try the hint");
            hint = triangles.Length; // a hint past the triangles is not taken
            Assert.IsFalse(tree.AnyWithin(new Vector3(-50, -50, -50), 1, ref hint));
        }

        [Test]
        public void ACancelledBuildOnTheCoresThrowsOperationCanceled()
        {
            Mesh(220, out var vertices, out var triangles);
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            Assert.Throws<OperationCanceledException>(() => new TriangleBvh(vertices, triangles, cancel.Token));
        }
    }
}
