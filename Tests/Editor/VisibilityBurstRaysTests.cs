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
            bool off = VisibilityRayAcceleration.off, native = TriangleRays.UseNative;
            VisibilityRayAcceleration.off = !burst;
            // The Burst kernel and the C# loop run over TriangleBvh: the plugin, which would take the run, stays out.
            TriangleRays.UseNative = false;
            try
            {
                var clock = Stopwatch.StartNew();
                var results = VisibilityAnalysis.Run(scene, new VisibilitySettings(), progress, CancellationToken.None);
                ms = clock.ElapsedMilliseconds;
                return results;
            }
            finally
            {
                VisibilityRayAcceleration.off = off;
                TriangleRays.UseNative = native;
            }
        }

        // Inside the compiler's test scope. Ignored without com.unity.burst or with its compilation off; with it on, the kernel
        // must run compiled.
        internal static void RequireCompiledBurst()
        {
            var sees = VisibilityRayAcceleration.sees;
            var enabled = VisibilityRayAcceleration.enabled;
            if (sees == null || enabled == null) Assert.Ignore("com.unity.burst is not in the project.");
            if (!enabled()) Assert.Ignore("Burst compilation is off.");
            var bvh = new TriangleBvh(new[] { Vector3.zero, Vector3.right, Vector3.up }, new[] { 0, 1, 2 });
            var query = new VisibilityRayAcceleration.Query { point = new Vector3(.2f, .2f, -1f), normal = Vector3.back, maxDistance = 10f, count = 1 };
            var answer = sees(bvh, new[] { new Vector3(.2f, .2f, 1f) }, new[] { 0 }, null, in query);
            Assert.IsTrue(answer.native, "Burst compilation is on, but the kernel ran its managed copy.");
        }

        private static int[] NoBlockers(int count)
        {
            var recent = new int[count];
            for (int i = 0; i < recent.Length; i++) recent[i] = -1;
            return recent;
        }

        // One line in the kernel and in C#: the same answer, and the same recent blockers after it.
        private static void AssertSameLine(TriangleBvh bvh, Vector3 point, Vector3 normal, Vector3 eye, bool backFaces,
            int[] kernelRecent, int[] managedRecent, string what)
        {
            var eyes = new[] { eye };
            var sorted = new[] { 0 };
            var query = new VisibilityRayAcceleration.Query
            {
                point = point, normal = normal, maxDistance = 1000f, backFaces = backFaces, start = 0, count = 1,
            };
            var kernel = VisibilityRayAcceleration.sees(bvh, eyes, sorted, kernelRecent, in query);
            var managed = VisibilityRayAcceleration.ManagedSees(bvh, eyes, sorted, managedRecent, in query);
            Assert.IsTrue(kernel.native, what);
            Assert.AreEqual(managed.eye, kernel.eye, what);
            Assert.AreEqual(managed.length, kernel.length, what);
            Assert.AreEqual(managed.rays, kernel.rays, what);
            Assert.AreEqual(managed.hits, kernel.hits, what);
            if (kernelRecent != null) CollectionAssert.AreEqual(managedRecent, kernelRecent, what);
        }

        // Lines that end on a triangle's plane, touch a box's face, or leave a face at a right angle: where float arithmetic
        // rounded in double (Mono) and in float (Burst) parted.
        [Test]
        public void KernelGivesTheManagedAnswerOnGrazingLines()
        {
            using var compiler = VisibilityRayAcceleration.beginTestScope?.Invoke();
            RequireCompiledBurst();

            // The eye on the far triangle's plane: the line ends where it would cross it.
            var endsOnPlane = new TriangleBvh(new[] { new Vector3(-.1f, -1f, 3f), new Vector3(1f, -.1f, 3f), new Vector3(0f, 1f, 3f) }, new[] { 0, 1, 2 });
            AssertSameLine(endsOnPlane, new Vector3(0f, 0f, -.01f), Vector3.forward, new Vector3(0f, 0f, 3f), false, null, null, "ends on a plane");

            // The line meets the triangle's box on the box's edge.
            var boxEdge = new TriangleBvh(new[] { new Vector3(.6f, 1.5f, .5f), new Vector3(.6f, -.5f, .5f), new Vector3(1.6f, .5f, .5f) }, new[] { 0, 1, 2 });
            AssertSameLine(boxEdge, new Vector3(.1f, 0f, -.01f), Vector3.forward, new Vector3(1.1f, 1f, 1f), false, null, null, "box edge");

            // The eye at a right angle to the face, its float dot 0 and its double dot just above.
            var far = new TriangleBvh(new[] { new Vector3(50f, 0f, 0f), new Vector3(51f, 0f, 0f), new Vector3(50f, 1f, 0f) }, new[] { 0, 1, 2 });
            AssertSameLine(far, Vector3.zero, new Vector3(.6f, 0f, -.8f), new Vector3(4f, 0f, 3f), false, null, null, "right angle");
        }

        // Lines through a town's edges and corners, where walls meet: the kernel answers each as C# does.
        [Test]
        public void KernelGivesTheManagedAnswerThroughEdgesAndCorners()
        {
            using var compiler = VisibilityRayAcceleration.beginTestScope?.Invoke();
            RequireCompiledBurst();
            var (vertices, occluders, places) = VisibilityBlockerCacheTests.Town(3);
            var bvh = new TriangleBvh(vertices.ToArray(), occluders.ToArray());
            var random = new System.Random(541);
            var kernelRecent = NoBlockers(16);
            var managedRecent = NoBlockers(16);
            int blocked = 0, clear = 0;
            for (int i = 0; i < 4000; i++)
            {
                int f = random.Next(occluders.Count / 3);
                var a = vertices[occluders[f * 3 + random.Next(3)]];
                var b = vertices[occluders[f * 3 + random.Next(3)]];
                float along = random.Next(3) == 0 ? (float)random.NextDouble() : random.Next(2) * .5f;
                var onEdge = Vector3.Lerp(a, b, along);
                var place = places[random.Next(places.Count)] + new Vector3(0f, 1.7f, 0f);
                // The eye on the edge, or past it on the line through it.
                var eye = place + (onEdge - place) * (random.Next(2) == 0 ? 1f : 1.5f);
                var normal = (eye - place).normalized;
                bool backFaces = random.Next(4) == 0;
                if (backFaces) normal = -normal;
                AssertSameLine(bvh, place, normal, eye, backFaces, kernelRecent, managedRecent, "line " + i);
                var answer = VisibilityRayAcceleration.ManagedSees(bvh, new[] { eye }, new[] { 0 }, null,
                    new VisibilityRayAcceleration.Query { point = place, normal = normal, maxDistance = 1000f, backFaces = backFaces, count = 1 });
                if (answer.rays == 0) continue;
                if (answer.eye < 0) blocked++;
                else clear++;
            }
            Assert.Greater(blocked, 0);
            Assert.Greater(clear, 0);
        }

        // Lines through walls with a checkered cutout mask, tiled and offset: the kernel reads each hole as C# does.
        [Test]
        public void KernelGivesTheManagedAnswerThroughCutoutHoles()
        {
            using var compiler = VisibilityRayAcceleration.beginTestScope?.Invoke();
            RequireCompiledBurst();
            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            for (int w = 0; w < 4; w++)
            {
                var (wall, wallUvs, wallTriangles) = VisibilityCutoutTests.Wall(2f + w * 1.5f, 3f);
                foreach (int t in wallTriangles) triangles.Add(vertices.Count + t);
                vertices.AddRange(wall);
                uvs.AddRange(wallUvs);
            }
            var texels = new byte[8 * 8];
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++) texels[y * 8 + x] = (byte)((x + y) % 2 == 0 ? 0 : (x * 37 + y * 11) % 256);
            var clip = VisibilityCutoutTests.Clip(triangles.Count / 3, uvs.ToArray(), texels, 8, 8, .4f);
            clip.masks[0].scaleOffset = new Vector4(1.5f, 2f, .25f, -.1f);
            // The last wall solid.
            clip.maskOf[6] = clip.maskOf[7] = -1;
            var bvh = new TriangleBvh(vertices.ToArray(), triangles.ToArray()) { Clip = clip };
            var random = new System.Random(546);
            var kernelRecent = NoBlockers(16);
            var managedRecent = NoBlockers(16);
            int blocked = 0, clear = 0;
            for (int i = 0; i < 3000; i++)
            {
                var point = new Vector3((float)random.NextDouble() * 4f - 2f, (float)random.NextDouble() * 4f - 2f, 0f);
                var eye = new Vector3((float)random.NextDouble() * 4f - 2f, (float)random.NextDouble() * 4f - 2f, random.Next(2) == 0 ? 4.25f : 9f);
                AssertSameLine(bvh, point, Vector3.forward, eye, false, kernelRecent, managedRecent, "line " + i);
                var answer = VisibilityRayAcceleration.ManagedSees(bvh, new[] { eye }, new[] { 0 }, null,
                    new VisibilityRayAcceleration.Query { point = point, normal = Vector3.forward, maxDistance = 1000f, count = 1 });
                if (answer.eye < 0) blocked++;
                else clear++;
            }
            Assert.Greater(blocked, 0);
            Assert.Greater(clear, 0);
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
