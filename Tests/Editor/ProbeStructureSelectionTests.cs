using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // Selection precedes support fill and refinement. A site lost here cannot be restored by the visibility check in
    // Refine. Exercise the real selector against real triangle geometry, without a scene or tetrahedralization.
    public sealed class ProbeStructureSelectionTests
    {
        [TestCase(25f, false)]
        [TestCase(38f, false)]
        [TestCase(52f, false)]
        [TestCase(65f, false)]
        [TestCase(25f, true)]
        [TestCase(38f, true)]
        [TestCase(52f, true)]
        [TestCase(65f, true)]
        public void ACornerAcrossAThinCheekDoesNotRemoveTheMouthsSupport(float yaw, bool shifted)
        {
            var settings = ProbeRoomStructure.Structure(4f);
            // A .2 m cheek with .2 m offsets puts the two sites .6 m apart: outside MergeDistance (.5),
            // inside TurnSpacing (.8). Both ends of the cheek open into the same connected light volume.
            var geometry = Box(new Vector3(-.1f, 0f, -2f), new Vector3(.1f, 3f, 2f), yaw, shifted);
            var mouth = Site(At(new Vector3(-.3f, 1f, 0f), yaw, shifted), 10f, "mouth", 0, 0);
            var corner = Site(At(new Vector3(.3f, 1f, 0f), yaw, shifted), 20f, "outer corner", 0, 0);
            Assert.Greater(Vector3.Distance(mouth.position, corner.position), settings.MergeDistance);
            Assert.Less(Vector3.Distance(mouth.position, corner.position), settings.TurnSpacing);
            AssertBlocked(geometry, mouth.position, corner.position);

            var chosen = Select(settings, new List<ProbeStructurePlacement.Site> { mouth, corner }, geometry);
            CollectionAssert.AreEquivalent(new[] { "mouth", "outer corner" }, chosen.Select(site => site.reason).ToArray(),
                "the lower-priority mouth must survive its higher-priority neighbour behind the cheek");
        }

        [TestCase(25f, false)]
        [TestCase(38f, false)]
        [TestCase(52f, false)]
        [TestCase(65f, false)]
        [TestCase(25f, true)]
        [TestCase(38f, true)]
        [TestCase(52f, true)]
        [TestCase(65f, true)]
        public void TheGlobalMergeDistanceDoesNotRemoveASiteAcrossASlab(float yaw, bool shifted)
        {
            var settings = ProbeRoomStructure.Structure(4f);
            var geometry = Box(new Vector3(-2f, 0f, -2f), new Vector3(2f, .1f, 2f), yaw, shifted);
            var lower = Site(At(new Vector3(.23f, -.15f, .41f), yaw, shifted), 10f, "under slab", 0, 0);
            var upper = Site(At(new Vector3(.23f, .25f, .41f), yaw, shifted), 20f, "over slab", 1, 1);
            Assert.Less(Vector3.Distance(lower.position, upper.position), settings.MergeDistance);
            AssertBlocked(geometry, lower.position, upper.position);

            var chosen = Select(settings, new List<ProbeStructurePlacement.Site> { lower, upper }, geometry);
            CollectionAssert.AreEquivalent(new[] { "under slab", "over slab" }, chosen.Select(site => site.reason).ToArray(),
                "the all-volumes/all-layers merge guard must also respect the intervening slab");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void WithNoOccluderTheSamePriorityAndBothSpacingRulesStillApply(bool emptyGeometry)
        {
            var settings = ProbeRoomStructure.Structure(4f);
            var geometry = emptyGeometry ? new ProbeGeometryIndex(Array.Empty<ProbeTriangle>(), CancellationToken.None) : null;
            var heavy = Site(new Vector3(0f, 1f, 0f), 20f, "heavy", 0, 0);
            var near = Site(new Vector3(.6f, 1f, 0f), 10f, "same volume too near", 0, 0);
            var far = Site(new Vector3(1.8f, 1f, 0f), 9f, "far", 0, 0);
            var closeOtherLayer = Site(new Vector3(1.8f, 1.3f, 0f), 8f, "other layer too near", 1, 1);
            var sites = new List<ProbeStructurePlacement.Site> { closeOtherLayer, far, near, heavy };
            var chosen = Select(settings, sites, geometry);
            CollectionAssert.AreEqual(new[] { "heavy", "far" }, chosen.Select(site => site.reason).ToArray(),
                "visibility must preserve ordinary thinning, including the merge distance across different layers");
            sites.Reverse();
            CollectionAssert.AreEqual(chosen.Select(site => site.position).ToArray(),
                Select(settings, sites, geometry).Select(site => site.position).ToArray(), "input order must not change the weighted selection");
        }

        [Test]
        public void ARealWallDoesNotDisableThinningOnItsVisibleSide()
        {
            var settings = ProbeRoomStructure.Structure(4f);
            var geometry = Box(new Vector3(-.1f, 0f, -2f), new Vector3(.1f, 3f, 2f), 38f, true);
            var heavy = Site(At(new Vector3(-.3f, 1f, 0f), 38f, true), 20f, "heavy", 0, 0);
            var near = Site(At(new Vector3(-.3f, 1f, .6f), 38f, true), 10f, "visible near", 0, 0);
            var way = near.position - heavy.position;
            Assert.IsFalse(geometry.Ray(heavy.position, way.normalized, way.magnitude, out _));
            CollectionAssert.AreEqual(new[] { "heavy" }, Select(settings,
                new List<ProbeStructurePlacement.Site> { near, heavy }, geometry).Select(site => site.reason).ToArray());
        }

        private static ProbeStructurePlacement.Site Site(Vector3 at, float weight, string reason, int volume, int layer) =>
            new ProbeStructurePlacement.Site
            {
                position = at, cell = 0, volume = volume, layer = layer, role = ProbeRole.Corner,
                light = ProbeAirLight.Covered, weight = weight, reason = reason,
            };

        private static void AssertBlocked(ProbeGeometryIndex geometry, Vector3 a, Vector3 b)
        {
            var way = b - a;
            Assert.IsTrue(geometry.Ray(a, way.normalized, way.magnitude, out var first), "fixture does not block the supporting segment");
            Assert.IsTrue(geometry.Ray(b, -way.normalized, way.magnitude, out var second), "the reverse segment must hit the other face");
            Assert.Greater(first.distance, .1f, "the lower site must be clear of the occluder");
            Assert.Greater(second.distance, .1f, "the upper site must be clear of the occluder");
        }

        // Read both signatures so the identical test file can be run against the pre-fix revision as a negative control.
        // The assertions above are identical on both revisions; the old selector is expected to fail the blocked cases.
        private static List<ProbeStructurePlacement.Site> Select(ProbeStructurePlacementSettings settings,
            List<ProbeStructurePlacement.Site> sites, ProbeGeometryIndex geometry)
        {
            var method = typeof(ProbeStructurePlacement).GetMethod("Select", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(method, "the production selection method is missing");
            int count = method.GetParameters().Length;
            Assert.IsTrue(count == 3 || count == 4, "unexpected production selection signature");
            var args = count == 4 ? new object[] { settings, sites, geometry, CancellationToken.None }
                : new object[] { settings, sites, CancellationToken.None };
            return (List<ProbeStructurePlacement.Site>)method.Invoke(null, args);
        }

        private static Vector3 At(Vector3 local, float yaw, bool shifted)
        {
            // Explicit managed rotation also permits the selection-only tests to run in a licensed-engine-free C#
            // harness. That harness is not a replacement for the separate Unity physics/tetrahedralization tests.
            double angle = yaw * Math.PI / 180.0;
            float cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle);
            var turned = new Vector3(local.x * cos + local.z * sin, local.y, local.z * cos - local.x * sin);
            return turned + (shifted ? new Vector3(123.23f, 30.17f, 257.41f) : Vector3.zero);
        }

        private static ProbeGeometryIndex Box(Vector3 min, Vector3 max, float yaw, bool shifted)
        {
            var vertices = new Vector3[8];
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z);
            var triangles = new List<ProbeTriangle>();
            var centre = (min + max) * .5f;
            foreach (var face in new[] { new[] { 0, 2, 6, 4 }, new[] { 1, 3, 7, 5 }, new[] { 0, 1, 5, 4 },
                         new[] { 2, 3, 7, 6 }, new[] { 0, 1, 3, 2 }, new[] { 4, 5, 7, 6 } })
            {
                Add(face[0], face[1], face[2]);
                Add(face[0], face[2], face[3]);
            }
            return new ProbeGeometryIndex(triangles.ToArray(), CancellationToken.None);

            void Add(int a, int b, int c)
            {
                if (Vector3.Dot(Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]), vertices[a] - centre) < 0f)
                    (b, c) = (c, b);
                var first = At(vertices[a], yaw, shifted);
                var second = At(vertices[b], yaw, shifted);
                var third = At(vertices[c], yaw, shifted);
                triangles.Add(new ProbeTriangle(first, second, third, Vector3.Cross(second - first, third - first).normalized, 0, true));
            }
        }
    }
}
