// FbxGeometryCleanupPlanTests.cs — what a geometry cleanup (FbxGeometryCleanup) plans for a
// mesh's points and polygons, which mesh of a file each Unity mesh name stands for, and when a
// file may not be rewritten. Pure data: no FBX SDK, no import, so these run without the FBX
// Exporter package too.
using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor.PackageManager;

namespace SashaRX.UnityMeshLab.Tests
{
    public class FbxGeometryCleanupPlanTests
    {
        // Three quads in a strip (points 0-7), more points above them (8-13), and the extra
        // polygons a case adds.
        static (double[] points, int[] sizes, int[] corners) Strip(IEnumerable<int[]> extra)
        {
            var points = new List<double>();
            for (int row = 0; row < 2; row++)
                for (int x = 0; x < 4; x++) points.AddRange(new double[] { x * 10, row * 10, 0 });
            for (int x = 0; x < 4; x++) points.AddRange(new double[] { x * 10, 20, 0 });
            points.AddRange(new double[] { 0, 30, 0, 10, 30, 0 });
            var polygons = new List<int[]>();
            for (int q = 0; q < 3; q++) polygons.Add(new[] { q, q + 1, 5 + q, 4 + q });
            polygons.AddRange(extra);
            return (points.ToArray(), polygons.Select(p => p.Length).ToArray(), polygons.SelectMany(p => p).ToArray());
        }

        static FbxCleanupPlan PlanOf((double[] points, int[] sizes, int[] corners) mesh, FbxCleanupFaults fixes, int[] materials = null)
            => FbxGeometryCleanup.Plan(mesh.points, mesh.sizes, mesh.corners, materials, fixes);

        // ── The plan ──

        [Test]
        public void ADoubledCornerLeavesItsPolygonAndTheRestStays()
        {
            var plan = PlanOf(Strip(new[] { new[] { 4, 5, 9, 9 } }), FbxCleanupFaults.DoubledCorners);
            Assert.AreEqual(1, plan.doubledCorners);
            CollectionAssert.AreEqual(new[] { 4, 4, 4, 3 }, plan.polygons.sizes);
            CollectionAssert.AreEqual(new[] { 12, 13, 14 }, plan.polygons.corners.Skip(12), "the triangle keeps the polygon's first three corners");
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, plan.polygons.polygons);
            Assert.IsNull(plan.keptPoints);
        }

        [Test]
        public void APolygonWithoutAreaLeavesWithThePointsOnlyItUsed()
        {
            var plan = PlanOf(Strip(new[] { new[] { 8, 9, 10, 11 } }), FbxCleanupFaults.All);
            Assert.AreEqual(1, plan.flatPolygons);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, plan.polygons.polygons);
            Assert.AreEqual(6, plan.unusedPoints, "points 8-13: the flat quad's and the two no polygon had");
            CollectionAssert.AreEqual(Enumerable.Range(0, 8), plan.keptPoints);
        }

        [Test]
        public void OnlyTheSameWindingOnTheSameMaterialRepeatsAPolygon()
        {
            var mesh = Strip(new[] { new[] { 1, 5, 4, 0 }, new[] { 0, 4, 5, 1 }, new[] { 0, 1, 5, 4 } });
            var plan = PlanOf(mesh, FbxCleanupFaults.RepeatedPolygons, new[] { 0, 0, 0, 0, 0, 1 });
            Assert.AreEqual(1, plan.repeatedPolygons, "a rotation repeats; the back face and the other material do not");
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 4, 5 }, plan.polygons.polygons);
        }

        [Test]
        public void ACleanMeshHasNoPlan()
        {
            var mesh = Strip(Array.Empty<int[]>());
            Assert.IsFalse(PlanOf(mesh, FbxCleanupFaults.DoubledCorners | FbxCleanupFaults.FlatPolygons | FbxCleanupFaults.RepeatedPolygons).Changes);
            Assert.AreEqual(6, PlanOf(mesh, FbxCleanupFaults.All).unusedPoints);
        }

        [Test]
        public void AMeshOfFaultsAloneStaysAndSaysWhatItHolds()
        {
            // A mesh of one flat quad and a repeat of it: removing both would leave nothing.
            var points = new double[] { 0, 0, 0, 1, 0, 0, 2, 0, 0, 3, 0, 0 };
            var plan = FbxGeometryCleanup.Plan(points, new[] { 4, 4 }, new[] { 0, 1, 2, 3, 0, 1, 2, 3 }, null, FbxCleanupFaults.All);
            Assert.IsFalse(plan.Changes, "the mesh stays as the file has it");
            Assert.IsTrue(plan.leavesNothing);
            Assert.AreEqual(2, plan.flatPolygons);
            StringAssert.Contains("2 polygons without area", plan.Words());
        }

        [Test]
        public void ADeformedMeshLosesOnlyWhatIsAFaultUnderAnyDeformation()
        {
            // Point 3 sits on point 1 (another control point); 8-11 lie on a line in the rest pose.
            var mesh = Strip(new[] { new[] { 4, 5, 9, 9 }, new[] { 8, 9, 10, 11 }, new[] { 1, 2, 6, 5 } });
            mesh.points[3 * 3] = 10; mesh.points[3 * 3 + 1] = 0;
            var withQuadOnTwin = (mesh.points, mesh.sizes.Append(4).ToArray(), mesh.corners.Concat(new[] { 3, 2, 6, 5 }).ToArray());

            var rest = PlanOf(withQuadOnTwin, FbxCleanupFaults.All);
            Assert.AreEqual((1, 1, 2), (rest.doubledCorners, rest.flatPolygons, rest.repeatedPolygons), "in the rest pose: the twin quad repeats quad 1 too");

            var deformed = FbxGeometryCleanup.Plan(withQuadOnTwin.points, withQuadOnTwin.Item2, withQuadOnTwin.Item3, null, FbxCleanupFaults.All, deformed: true);
            Assert.AreEqual(1, deformed.doubledCorners, "the corner on the same control point goes");
            Assert.AreEqual(0, deformed.flatPolygons, "a line in the rest pose can open when the mesh deforms");
            Assert.AreEqual(1, deformed.repeatedPolygons, "only the repeat on the same control points goes, not the one on the twin point");
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4, 6 }, deformed.polygons.polygons);
        }

        [Test]
        public void ADeformedPolygonOnTwoControlPointsHasNoArea()
        {
            var mesh = Strip(new[] { new[] { 8, 9, 8, 9 } });
            var plan = FbxGeometryCleanup.Plan(mesh.points, mesh.sizes, mesh.corners, null, FbxCleanupFaults.FlatPolygons, deformed: true);
            Assert.AreEqual(1, plan.flatPolygons, "two control points make a line however they move");
        }

        // ── Polygons that cross themselves ──

        [Test]
        public void ABowTieWhoseNewellNormalIsZeroKeepsItsArea()
        {
            // 0 (0,0) → 1 (10,0) → 4 (0,10) → 5 (10,10): two triangles of opposite winding,
            // Newell's normal exactly zero, 100 square units covered.
            var plan = PlanOf(Strip(new[] { new[] { 0, 1, 4, 5 } }), FbxCleanupFaults.FlatPolygons | FbxCleanupFaults.RepeatedPolygons);
            Assert.AreEqual(0, plan.flatPolygons, "a bow tie covers area: it is no polygon without area");
            Assert.IsFalse(plan.Changes);
        }

        [Test]
        public void APolygonThatGoesBackAlongALineHasNoArea()
        {
            // 8 (0,20) → 9 (10,20) → 10 (20,20) → 9 again: back and forth on y = 20.
            var plan = PlanOf(Strip(new[] { new[] { 8, 9, 10, 9 } }), FbxCleanupFaults.FlatPolygons);
            Assert.AreEqual(1, plan.flatPolygons);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, plan.polygons.polygons);
        }

        [Test]
        public void AThinButRealTriangleStays()
        {
            // 8 (0,20), 10 (20,20), 13 (10,30): a triangle 20 wide and 10 high.
            var plan = PlanOf(Strip(new[] { new[] { 8, 10, 13 } }), FbxCleanupFaults.FlatPolygons);
            Assert.AreEqual(0, plan.flatPolygons);
        }

        // ── Repeats that come back to their smallest point ──

        [Test]
        public void ARotationFromTheSecondVisitOfTheSmallestPointIsARepeat()
        {
            // 0 is visited twice; the copy starts at its second visit.
            var mesh = Strip(new[] { new[] { 0, 1, 6, 0, 4 }, new[] { 0, 4, 0, 1, 6 } });
            var plan = PlanOf(mesh, FbxCleanupFaults.RepeatedPolygons);
            Assert.AreEqual(1, plan.repeatedPolygons);
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, plan.polygons.polygons, "the first stays, its rotation goes");
        }

        [Test]
        public void TheKeyIsTheSameForEveryRotationAndOtherForTheBackFace()
        {
            var polygon = new[] { 3, 1, 7, 1, 5, 1 };
            string key = FbxGeometryCleanup.Key(polygon, 0);
            for (int r = 1; r < polygon.Length; r++)
                Assert.AreEqual(key, FbxGeometryCleanup.Key(polygon.Skip(r).Concat(polygon.Take(r)).ToArray(), 0), $"rotation {r}");
            Assert.AreNotEqual(key, FbxGeometryCleanup.Key(polygon.Reverse().ToArray(), 0));
            Assert.AreNotEqual(key, FbxGeometryCleanup.Key(polygon, 1), "another material");
        }

        [Test]
        public void ARepeatIsFoundByItsKeyWhateverItsSizeIs()
        {
            // Points no three of which are on a line, so that every polygon of three or more of them has area.
            var points = Enumerable.Range(0, 7).SelectMany(i => new double[] { i, i * i, i * i * i }).ToArray();
            var random = new Random(3);
            var polygons = new List<int[]>();
            var materials = new List<int>();
            for (int p = 0; p < 4000; p++)
            {
                polygons.Add(Enumerable.Range(0, 7).OrderBy(_ => random.Next()).Take(3 + random.Next(3)).ToArray());
                materials.Add(random.Next(2));
            }
            var keys = new HashSet<string>();
            var expected = Enumerable.Range(0, polygons.Count).Where(p => keys.Add(FbxGeometryCleanup.Key(polygons[p], materials[p]))).ToArray();

            var corners = polygons.SelectMany(p => p).ToArray();
            var plan = PlanOf((points, polygons.Select(p => p.Length).ToArray(), corners), FbxCleanupFaults.RepeatedPolygons, materials.ToArray());

            CollectionAssert.AreEqual(expected, plan.polygons.polygons);
            CollectionAssert.AreEqual(expected.SelectMany(p => polygons[p]), plan.polygons.corners.Select(c => corners[c]), "each with its own corners");
            Assert.AreEqual(polygons.Count - expected.Length, plan.repeatedPolygons);
        }

        // ── Which mesh a Unity mesh is ──

        static IReadOnlyList<IReadOnlyList<string>> Nodes(params string[][] meshes) => meshes;

        [Test]
        public void AUnityMeshIsFoundByTheNodeThatShowsItNotByTheGeometrysName()
        {
            // Blender writes geometry "Cube.001" on node "Cube"; Unity calls the mesh "Cube".
            var match = FbxGeometryCleanup.Match(Nodes(new[] { "Wheel" }, new[] { "Cube" }), new[] { "Cube" });
            Assert.AreEqual(1, match.ordinals["Cube"]);
            Assert.IsEmpty(match.missing);
            Assert.IsEmpty(match.ambiguous);
        }

        [Test]
        public void AnInstancedMeshIsFoundByAnyOfItsNodes()
        {
            var match = FbxGeometryCleanup.Match(Nodes(new[] { "Bolt_A", "Bolt_B" }, new[] { "Plate" }), new[] { "Bolt_B", "Plate" });
            Assert.AreEqual(0, match.ordinals["Bolt_B"]);
            Assert.AreEqual(1, match.ordinals["Plate"]);
        }

        [Test]
        public void ANameOnTheNodesOfTwoMeshesIsAmbiguousAndANameOnNoneIsMissing()
        {
            var match = FbxGeometryCleanup.Match(Nodes(new[] { "Door" }, new[] { "Door" }, new[] { "Frame" }), new[] { "Door", "Frame", "Glass" });
            CollectionAssert.AreEqual(new[] { "Door" }, match.ambiguous);
            CollectionAssert.AreEqual(new[] { "Glass" }, match.missing);
            CollectionAssert.AreEquivalent(new[] { "Frame" }, match.ordinals.Keys, "only the name that names one mesh is cleaned");
        }

        // ── Files that may not be rewritten ──

        [TestCase(PackageSource.Registry)]
        [TestCase(PackageSource.Git)]
        [TestCase(PackageSource.BuiltIn)]
        [TestCase(PackageSource.LocalTarball)]
        [TestCase(PackageSource.Unknown)]
        public void AFileOfAPackageThePackageManagerRestoresIsRefused(PackageSource source)
            => StringAssert.Contains("package", FbxGeometryCleanup.ReadOnlyReason("Packages/com.x/Models/a.fbx", source, false));

        [TestCase(PackageSource.Embedded)]
        [TestCase(PackageSource.Local)]
        public void AFileOfAnEmbeddedOrLocalPackageMayBeRewritten(PackageSource source)
            => Assert.IsNull(FbxGeometryCleanup.ReadOnlyReason("Packages/com.x/Models/a.fbx", source, false));

        [Test]
        public void AReadOnlyFileIsRefusedAndAnAssetsFileIsNot()
        {
            StringAssert.Contains("read-only", FbxGeometryCleanup.ReadOnlyReason("Assets/a.fbx", null, true));
            Assert.IsNull(FbxGeometryCleanup.ReadOnlyReason("Assets/a.fbx", null, false));
        }

        // ── What went unread ──

        [Test]
        public void AScanThatCouldNotReadIsNoCleanFile()
        {
            var failed = new FbxCleanupScan { path = "Assets/a.fbx", failure = "FBX SDK cannot read it" };
            Assert.IsTrue(failed.Incomplete);
            StringAssert.Contains("could not be read", failed.Unread());

            var partly = new FbxCleanupScan { path = "Assets/a.fbx" };
            partly.ambiguous.Add("Door");
            Assert.IsTrue(partly.Incomplete);
            StringAssert.Contains("'Door'", partly.Unread());

            var kept = new FbxCleanupScan { path = "Assets/a.fbx" };
            kept.kept["Door"] = "every polygon of it is a fault";
            Assert.IsFalse(kept.Incomplete, "read, but not to be fixed");
            StringAssert.Contains("'Door' keeps its faults", kept.Kept().Single());

            var read = new FbxCleanupScan { path = "Assets/a.fbx" };
            Assert.IsFalse(read.Incomplete);
            Assert.IsNull(read.Unread());
        }

#if !LIGHTMAP_UV_TOOL_FBX_EXPORTER
        [Test]
        public void WithoutTheFbxExporterAScanSaysSoInsteadOfOk()
        {
            var scan = FbxGeometryCleanup.Scan("Assets/a.fbx", new[] { "A" });
            Assert.IsTrue(scan.Incomplete);
            StringAssert.Contains("FBX Exporter", scan.failure);
        }
#endif
    }
}
