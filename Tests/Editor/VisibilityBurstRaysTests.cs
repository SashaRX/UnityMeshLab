using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The Burst kernel (Editor/Burst, when com.unity.burst is in the project) against the managed loop: the same results,
    // ray for ray.
    public sealed class VisibilityBurstRaysTests
    {
        // A town with crates inside its buildings (never seen), in its streets (seen) and against its walls (partly seen).
        private static VisibilityScene CratesInTown(int blocks)
        {
            var (vertices, occluders, places) = VisibilityBlockerCacheTests.Town(blocks);
            var scene = new VisibilityScene { ground = places.ToArray(), spacingUsed = 6f };
            for (int x = 0; x < blocks; x++)
                for (int z = 0; z < blocks; z++)
                {
                    var corner = new Vector3(x * 16f, 0f, z * 16f);
                    Crate(scene, vertices, corner + new Vector3(5f, 1f, 5f));
                    if ((x + z) % 3 == 0) Crate(scene, vertices, corner + new Vector3(13f, .5f, 3f));
                    if ((x * 5 + z) % 4 == 0) Crate(scene, vertices, corner + new Vector3(10.6f, .5f, 9f));
                }
            scene.vertices = vertices.ToArray();
            scene.occluders = occluders.ToArray();
            return scene;
        }

        private static void Crate(VisibilityScene scene, List<Vector3> vertices, Vector3 centre)
        {
            var triangles = VisibilityBlockerCacheTests.Box(vertices, centre - Vector3.one * .5f, centre + Vector3.one * .5f);
            string name = "crate " + scene.targets.Count;
            scene.targets.Add(new VisibilityTarget
            {
                name = name, path = name, triangles = triangles, triangleCount = triangles.Length / 3,
                bounds = new Bounds(centre, Vector3.one), renderers = new Renderer[0],
            });
        }

        private static List<VisibilityResult> Run(VisibilityScene scene, bool burst, out VisibilityProgress progress, out long ms)
        {
            progress = new VisibilityProgress();
            bool off = VisibilityRayAcceleration.off;
            VisibilityRayAcceleration.off = !burst;
            try
            {
                var clock = Stopwatch.StartNew();
                var results = VisibilityAnalysis.Run(scene, new VisibilitySettings(), progress, CancellationToken.None);
                ms = clock.ElapsedMilliseconds;
                return results;
            }
            finally { VisibilityRayAcceleration.off = off; }
        }

        // Inside the compiler's test scope: the kernel is there and runs compiled, or the test is ignored.
        private static void RequireCompiledBurst()
        {
            if (VisibilityRayAcceleration.Kernel == null) Assert.Ignore("com.unity.burst is not in the project, or its compilation is off.");
            var bvh = new TriangleBvh(new[] { Vector3.zero, Vector3.right, Vector3.up }, new[] { 0, 1, 2 });
            var query = new VisibilityRayAcceleration.Query { point = new Vector3(.2f, .2f, -1f), normal = Vector3.back, maxDistance = 10f, count = 1 };
            var answer = VisibilityRayAcceleration.Kernel(bvh, new[] { new Vector3(.2f, .2f, 1f) }, new[] { 0 }, null, in query);
            if (!answer.native) Assert.Ignore("Burst ran its managed copy: compilation is not available.");
        }

        [Test]
        public void KernelGivesTheManagedResultsRayForRay()
        {
            using var compiler = VisibilityRayAcceleration.beginTestScope?.Invoke();
            RequireCompiledBurst();
            var scene = CratesInTown(6);

            var managed = Run(scene, false, out var managedProgress, out _);
            var burst = Run(scene, true, out var burstProgress, out _);

            Assert.AreEqual(scene.targets.Count, burstProgress.burstObjects, "Every object's lines ran compiled.");
            Assert.AreEqual(0, burstProgress.burstManaged);
            Assert.AreEqual(0, managedProgress.burstObjects);
            Assert.AreEqual(managedProgress.rays, burstProgress.rays);
            Assert.AreEqual(managedProgress.blockerHits, burstProgress.blockerHits);
            Assert.AreEqual(managedProgress.hiddenRays, burstProgress.hiddenRays);
            int hidden = 0;
            for (int i = 0; i < managed.Count; i++)
            {
                Assert.AreEqual(managed[i].state, burst[i].state, managed[i].target.name);
                Assert.AreEqual(managed[i].seen, burst[i].seen, managed[i].target.name);
                Assert.AreEqual(managed[i].nearestSeen, burst[i].nearestSeen, managed[i].target.name);
                CollectionAssert.AreEqual(managed[i].seenFrom, burst[i].seenFrom, managed[i].target.name);
                if (managed[i].state == VisibilityState.Hidden) hidden++;
            }
            Assert.Greater(hidden, 0);
            Assert.Less(hidden, managed.Count);
        }

        // Not a check of speed (a machine's load varies): prints the same run's time in C# and in Burst.
        [Test]
        public void RunTimedInCSharpAndInBurst()
        {
            using var compiler = VisibilityRayAcceleration.beginTestScope?.Invoke();
            RequireCompiledBurst();
            var scene = CratesInTown(10);
            Run(CratesInTown(2), true, out _, out _);

            Run(scene, false, out var managed, out long managedMs);
            Run(scene, true, out var burst, out long burstMs);

            Assert.AreEqual(managed.rays, burst.rays);
            TestContext.Out.WriteLine($"{scene.targets.Count} objects, {managed.rays} rays: {managedMs} ms in C#, {burstMs} ms in Burst " +
                $"({(double)managedMs / Mathf.Max(1, burstMs):0.0}x).");
        }
    }
}
