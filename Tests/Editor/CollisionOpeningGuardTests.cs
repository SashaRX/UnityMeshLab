using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class CollisionOpeningGuardTests
    {
        const float Cell = .05f;

        // The closed surface of a set of grid cells, 5 cm each: welded corners, outward quads.
        static (Vector3[] points, int[] indices) Surface(Func<int, int, int, bool> filled, int nx, int ny, int nz)
        {
            var ids = new Dictionary<(int, int, int), int>();
            var points = new List<Vector3>();
            var indices = new List<int>();
            int Corner((int x, int y, int z) c)
            {
                if (!ids.TryGetValue(c, out int id)) { id = points.Count; ids.Add(c, id); points.Add(new Vector3(c.x, c.y, c.z) * Cell); }
                return id;
            }
            bool Solid(int x, int y, int z) => x >= 0 && y >= 0 && z >= 0 && x < nx && y < ny && z < nz && filled(x, y, z);
            void Quad((int, int, int) a, (int, int, int) b, (int, int, int) c, (int, int, int) d)
                => indices.AddRange(new[] { Corner(a), Corner(b), Corner(c), Corner(a), Corner(c), Corner(d) });
            for (int x = 0; x < nx; x++) for (int y = 0; y < ny; y++) for (int z = 0; z < nz; z++)
            {
                if (!Solid(x, y, z)) continue;
                if (!Solid(x + 1, y, z)) Quad((x + 1, y, z), (x + 1, y + 1, z), (x + 1, y + 1, z + 1), (x + 1, y, z + 1));
                if (!Solid(x - 1, y, z)) Quad((x, y, z), (x, y, z + 1), (x, y + 1, z + 1), (x, y + 1, z));
                if (!Solid(x, y + 1, z)) Quad((x, y + 1, z), (x, y + 1, z + 1), (x + 1, y + 1, z + 1), (x + 1, y + 1, z));
                if (!Solid(x, y - 1, z)) Quad((x, y, z), (x + 1, y, z), (x + 1, y, z + 1), (x, y, z + 1));
                if (!Solid(x, y, z + 1)) Quad((x, y, z + 1), (x + 1, y, z + 1), (x + 1, y + 1, z + 1), (x, y + 1, z + 1));
                if (!Solid(x, y, z - 1)) Quad((x, y, z), (x, y + 1, z), (x + 1, y + 1, z), (x + 1, y, z));
            }
            return (points.ToArray(), indices.ToArray());
        }

        // A wall 6 m long, 0.2 m thick and 3 m high, with a doorway 2.1 m high in its middle.
        static (Vector3[] points, int[] indices) Wall(float doorWidth)
        {
            int half = Mathf.RoundToInt(doorWidth / Cell / 2);
            return Surface((x, y, z) => !Doorway(x, z, half), 120, 4, 60);
        }

        static bool Doorway(int x, int z, int half) => x >= 60 - half && x < 60 + half && z < 42;

        static bool Contains(RemeshNative.IndexedMesh convex, Vector3 point)
        {
            var centre = Vector3.zero;
            foreach (var p in convex.positions) centre += p;
            centre /= convex.positions.Length;
            for (int t = 0; t < convex.indices.Length; t += 3)
            {
                var a = convex.positions[convex.indices[t]];
                var normal = Vector3.Cross(convex.positions[convex.indices[t + 1]] - a, convex.positions[convex.indices[t + 2]] - a);
                if (normal.sqrMagnitude < 1e-14f) continue;
                if (Vector3.Dot(normal, centre - a) > 0) normal = -normal;
                if (Vector3.Dot(normal.normalized, point - a) > 1e-4f) return false;
            }
            return true;
        }

        [Test]
        public void ToleranceFollowsThePartUntilItWouldCloseTheLargestAllowedGap()
        {
            Assert.AreEqual(.0375f, CollisionOpeningGuard.Tolerance(.075f, .5f, .2f), 1e-6f, "A small prop keeps its relative tolerance.");
            Assert.AreEqual(.1f, CollisionOpeningGuard.Tolerance(.075f, 6.7f, .2f), 1e-6f, "A long wall stops at half the gap.");
            Assert.AreEqual(.5025f, CollisionOpeningGuard.Tolerance(.075f, 6.7f, 0), 1e-6f, "No limit: the tolerance a doorway fits in.");
            Assert.IsTrue(CollisionOpeningGuard.Valid(0));
            Assert.IsFalse(CollisionOpeningGuard.Valid(-1));
            Assert.IsFalse(CollisionOpeningGuard.Valid(float.NaN));
        }

        [Test]
        public void RetriesUseOnlyVolumeErrorsFinerThanTheCurrentOne()
        {
            CollectionAssert.AreEqual(new[] { 40f, 10f, 1f }, CollisionOpeningGuard.FinerVolumeErrors(85).ToArray());
            CollectionAssert.AreEqual(new[] { 1f }, CollisionOpeningGuard.FinerVolumeErrors(10).ToArray());
            CollectionAssert.IsEmpty(CollisionOpeningGuard.FinerVolumeErrors(1).ToArray());
        }

        [Test]
        public void RetriesLowerOnlyWhatTheEngineThatRunsReads()
        {
            var settings = CollisionMeshBuilder.ConvexDecompSettings.CoarseParts;
            settings.engine = CollisionMeshBuilder.ConvexEngine.VHACD;
            var steps = CollisionOpeningGuard.Finer(settings).ToArray();
            CollectionAssert.AreEqual(new[] { 40f, 10f, 1f }, steps.Select(s => s.minVolumePerHull).ToArray());
            settings.minVolumePerHull = 1;
            Assert.IsEmpty(CollisionOpeningGuard.Finer(settings),
                "V-HACD at the finest volume error: a lower concavity alone is no retry.");

            settings.engine = CollisionMeshBuilder.ConvexEngine.CoACD;
            settings.concavity = .025f;
            steps = CollisionOpeningGuard.Finer(settings).ToArray();
            CollectionAssert.AreEqual(new[] { .02f, .01f }, steps.Select(s => s.concavity).ToArray(), "Only finer than the current.");
            settings.minVolumePerHull = 50;
            settings.concavity = .01f;
            Assert.IsEmpty(CollisionOpeningGuard.Finer(settings),
                "CoACD at the finest concavity: a lower volume error alone is no retry.");
        }

        [Test]
        public void AHullBridgingADoorwayStandsHalfItsWidthFromTheModel()
        {
            var (points, indices) = Wall(.9f);
            var model = new TriangleBvh(points, indices);
            var bounds = MeshGeometry.PrincipalBounds(new List<Vector3>(new HashSet<Vector3>(points)));
            var box = CollisionElementPreprocessor.Box(bounds);
            float span = CollisionOpeningGuard.OpenSpan(box.positions, box.indices, model);
            Assert.AreEqual(.45f, span, .06f, "The box's face over the doorway is half the doorway's width from the wall.");

            var (solid, solidIndices) = Wall(0);
            var solidBox = CollisionElementPreprocessor.Box(MeshGeometry.PrincipalBounds(new List<Vector3>(new HashSet<Vector3>(solid))));
            Assert.Less(CollisionOpeningGuard.OpenSpan(solidBox.positions, solidBox.indices, new TriangleBvh(solid, solidIndices)), .001f,
                "A box lying on the wall it encloses is not in empty space.");
        }

        [TestCase(.6f)]
        [TestCase(.9f)]
        [TestCase(1.2f)]
        public void AWallWithADoorwayIsNotFittedAsASolidShape(float doorWidth)
        {
            var (points, indices) = Wall(doorWidth);
            var settings = CollisionMeshBuilder.ConvexDecompSettings.Structural;
            settings.maxClosedGap = .2f;
            // Either the fit is refused, and the part goes on to decomposition, or its
            // shapes leave the doorway open: never one box over the wall and its doorway.
            if (!CollisionShapeFitter.TryFit(points, indices, settings, 0, out var proxies, out var reports, out string error))
            {
                StringAssert.StartsWith("Profile needs more than", error);
                return;
            }
            Assert.IsTrue(reports.All(r => r.kind == CollisionMeshBuilder.ShapeKind.Projected), "One box over the wall closes its doorway.");
            int half = Mathf.RoundToInt(doorWidth / Cell / 2), doorway = 0, closed = 0;
            for (int x = 0; x < 120; x++) for (int y = 0; y < 4; y++) for (int z = 0; z < 60; z++)
            {
                if (!Doorway(x, z, half)) continue;
                doorway++;
                if (proxies.Any(p => Contains(p, new Vector3(x + .5f, y + .5f, z + .5f) * Cell))) closed++;
            }
            // The shapes may reach into the doorway by the tolerance, 0.1 m on each side.
            Assert.LessOrEqual(closed, doorway * (.2f / doorWidth) + 1, $"{closed} of {doorway} doorway cells are inside the collider.");
        }

        [Test]
        public void AClosedOpeningBlamesMaxHullsOnlyAtTheLimit()
        {
            StringAssert.Contains("Max Hulls", CollisionOpeningGuard.ClosedCause(true));
            StringAssert.DoesNotContain("Max Hulls", CollisionOpeningGuard.ClosedCause(false));
        }
    }
}
