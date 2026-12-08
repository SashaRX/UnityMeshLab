using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The frame a part's box is fitted in: its node's axes, or the normals of its largest flat
    // faces; never the principal frame, which detail on one side of the part turns away from it.
    public class CollisionShapeFitterFrameTests
    {
        static void AddBox(List<Vector3> points, List<int> indices, Vector3 min, Vector3 max)
        {
            int first = points.Count;
            for (int i = 0; i < 8; i++)
                points.Add(new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z));
            foreach (int i in new[] { 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5 })
                indices.Add(first + i);
        }

        static RemeshNative.IndexedMesh Mesh(List<Vector3> points, List<int> indices)
            => new RemeshNative.IndexedMesh { positions = points.ToArray(), indices = indices.ToArray() };

        // A crate, 1 m, with a 2 cm batten on its lid, off the middle.
        static RemeshNative.IndexedMesh Crate()
        {
            var points = new List<Vector3>();
            var indices = new List<int>();
            AddBox(points, indices, Vector3.zero, Vector3.one);
            AddBox(points, indices, new Vector3(.1f, 1, .1f), new Vector3(.3f, 1.02f, .6f));
            return Mesh(points, indices);
        }

        static RemeshNative.IndexedMesh TurnedAboutY(RemeshNative.IndexedMesh mesh, float radians)
        {
            float c = Mathf.Cos(radians), s = Mathf.Sin(radians);
            return new RemeshNative.IndexedMesh
            {
                positions = mesh.positions.Select(p => new Vector3(p.x * c + p.z * s, p.y, p.z * c - p.x * s)).ToArray(),
                indices = mesh.indices,
            };
        }

        [Test]
        public void APartAlongItsAxesIsBoxedAlongThemWhateverDetailItCarries()
        {
            var crate = Crate();

            Assert.IsTrue(CollisionShapeFitter.TryFitBounds(crate, out var bounds, out var box, out float error, out bool alongAxes));

            Assert.IsTrue(alongAxes);
            Assert.AreEqual(.02f, error, .005f, "the batten's height: the lid of the box lies that far above the crate's");
            Assert.IsTrue(CollisionHullShape.TryAxisBox(box.positions, out var center, out var size), "a box a BoxCollider can say");
            Assert.AreEqual(1.02f, size.y, 1e-5f);
            Assert.AreEqual(1f, size.x, 1e-5f);
            Assert.AreEqual(.5f, center.z, 1e-5f);
            Assert.AreEqual(bounds.Size.y, size.y, 1e-5f);
        }

        [Test]
        public void ThePrincipalFrameOfThatPartStandsOffIt()
        {
            // Why the axes are tried: the batten turns the principal frame, and its box no longer lies on the crate.
            var crate = Crate();
            var principal = MeshGeometry.PrincipalBounds(new List<Vector3>(new HashSet<Vector3>(crate.positions)));
            var box = CollisionElementPreprocessor.Box(principal);
            Assert.Greater(CollisionElementPreprocessor.MaxSurfaceDistance(crate, box), .3f);
            Assert.IsFalse(CollisionHullShape.TryAxisBox(box.positions, out _, out _));
        }

        [Test]
        public void APartTurnedAgainstItsAxesIsBoxedAlongItsFaces()
        {
            var points = new List<Vector3>();
            var indices = new List<int>();
            AddBox(points, indices, Vector3.zero, new Vector3(4, .2f, .2f));
            var beam = TurnedAboutY(Mesh(points, indices), .5f);

            Assert.IsTrue(CollisionShapeFitter.TryFitBounds(beam, out var bounds, out var box, out float error, out bool alongAxes));

            Assert.IsFalse(alongAxes, "a box along the axes would stand far off a turned beam");
            Assert.Less(error, .001f);
            var size = new[] { bounds.Size.x, bounds.Size.y, bounds.Size.z }.OrderByDescending(v => v).ToArray();
            Assert.AreEqual(4f, size[0], 1e-3f);
            Assert.AreEqual(.2f, size[2], 1e-3f);
            Assert.IsFalse(CollisionHullShape.TryAxisBox(box.positions, out _, out _), "it collides as a convex mesh");
        }

        [Test]
        public void ATurnedCrateIsBoxedAlongItsSidesNotTowardsItsBatten()
        {
            var crate = TurnedAboutY(Crate(), 30 * Mathf.Deg2Rad);

            Assert.IsTrue(CollisionShapeFitter.TryFitBounds(crate, out var bounds, out _, out float error, out bool alongAxes));

            Assert.IsFalse(alongAxes);
            Assert.AreEqual(.02f, error, .005f, "only the batten's height, as on the crate along its axes");
            Assert.AreEqual(1f, bounds.Size.x, 1e-4f);
            Assert.AreEqual(1.02f, bounds.Size.y, 1e-4f);
            Assert.AreEqual(1f, bounds.Size.z, 1e-4f);
        }

        [Test]
        public void APartWithoutExtentHasNoFrame()
        {
            var point = new RemeshNative.IndexedMesh { positions = new[] { Vector3.one, Vector3.one, Vector3.one }, indices = new[] { 0, 1, 2 } };
            Assert.IsFalse(CollisionShapeFitter.TryFitBounds(point, out _, out _, out _, out _));
        }
    }
}
