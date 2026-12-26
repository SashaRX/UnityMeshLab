using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>
    /// What decides over the triangles of a mesh one by one takes both halves of a quad the same way. A quad whose
    /// halves part along its diagonal is no quad any more, and its whole submesh becomes triangles.
    /// </summary>
    public class UvQuadDiagonalTests
    {
        readonly List<Object> created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in created) if (o) Object.DestroyImmediate(o);
            created.Clear();
        }

        T Keep<T>(T made) where T : Object { created.Add(made); return made; }

        Mesh Quads(Vector3[] positions, params int[] quads)
        {
            var mesh = Keep(new Mesh { name = "Quads", vertices = positions, uv = positions.Select(p => new Vector2(p.x, p.y)).ToArray() });
            mesh.SetIndices(quads, MeshTopology.Quads, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        static Vector2[] UvCorners(Mesh mesh) { var uv = mesh.uv2; return mesh.triangles.Select(v => uv[v]).ToArray(); }

        static Vector3[] Corners(Mesh mesh) { var positions = mesh.vertices; return mesh.triangles.Select(v => positions[v]).ToArray(); }

        [Test]
        public void TheOtherHalfOfAQuadIsKnownInAMeshOfQuadsAndTriangles()
        {
            var mesh = Keep(MeshFacesTests.QuadsAndTriangle());
            var first = SubmeshTopology.FirstHalves(mesh); var other = SubmeshTopology.OtherHalves(mesh);
            Assert.AreEqual(mesh.triangles.Length / 3, first.Length);
            Assert.AreEqual(first.Length, other.Length);
            for (int f = 0; f < first.Length; ++f)
            {
                if (first[f]) Assert.AreEqual((f + 1, f), (other[f], other[f + 1]));
                else if (f == 0 || !first[f - 1]) Assert.AreEqual(-1, other[f], "a triangle has no other half");
            }
            Assert.IsTrue(first.Contains(true) && other.Contains(-1));
            mesh.SetTriangles(mesh.triangles, 0); mesh.subMeshCount = 1;
            Assert.IsNull(SubmeshTopology.FirstHalves(mesh)); Assert.IsNull(SubmeshTopology.OtherHalves(mesh));
        }

        [Test]
        public void ACollapsedShellIsNotCutAlongATwistedQuadsDiagonal()
        {
            // A flat quad and one twisted by 78 degrees about its diagonal, all of it one point in UV0.
            var positions = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1), Vector3.up, new Vector3(2, 0), new Vector3(2, 1, 2) };
            var mesh = Quads(positions, 0, 1, 2, 3, 1, 4, 5, 2);
            mesh.uv = new Vector2[6];
            var alone = UvCollapsedShellCuts.Find(mesh.uv, mesh.triangles, positions).regions;
            Assert.AreNotEqual(alone[2], alone[3], "as triangles its halves face two ways");
            var regions = UvCollapsedShellCuts.Find(mesh.uv, mesh.triangles, positions, SubmeshTopology.OtherHalves(mesh)).regions;
            Assert.AreEqual(regions[0], regions[1]);
            Assert.AreEqual(regions[2], regions[3]);
            Assert.AreNotEqual(regions[0], regions[2], "the shell is still cut between the quads");
            var cut = Keep(UvCollapsedShellCuts.CopyForRepack(mesh));
            Assert.AreEqual(MeshTopology.Quads, cut.GetTopology(0));
            CollectionAssert.AreEqual(Corners(mesh), Corners(cut));
        }

        [TestCase(1f, true)]
        [TestCase(4f, false)]
        public void AQuadGoesIntoAPieceOnlyWhereBothItsHalvesFaceItsWay(float rise, bool whole)
        {
            // A large flat quad and one folded along its diagonal beside it: the near half lies in the plane, the far
            // one faces 55 degrees away from it, or 80. The first is a piece of its own, and no piece holds the second.
            var positions = new[] { new Vector3(-2, 0), Vector3.right, new Vector3(1, 1), new Vector3(-2, 1), new Vector3(2, 0), new Vector3(2, 1, rise) };
            var mesh = Quads(positions, 0, 1, 2, 3, 4, 5, 2, 1);
            mesh.uv = new Vector2[6];
            var regions = UvCollapsedShellCuts.Find(mesh.uv, mesh.triangles, positions, SubmeshTopology.OtherHalves(mesh)).regions;
            Assert.AreEqual(regions[0], regions[1]);
            Assert.AreNotEqual(regions[0], regions[2], "the far half faces more than 45 degrees away from the flat quad");
            Assert.AreEqual(whole ? regions[2] : regions[0], regions[3], "the near half");
        }

        [Test]
        public void AQuadWithACornerOnItsDiagonalStaysWithTheFlatPlateItLiesIn()
        {
            // Two flat quads, the second with its last corner on its diagonal: turned in space, that half has no area but
            // the rounding's, and a normal that points anywhere.
            var flat = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1), Vector3.up, new Vector3(2, 0), new Vector3(1.5f, .5f) };
            for (int turn = 0; turn < 50; ++turn)
            {
                var rotation = new Quaternion(1 + turn % 3, turn % 5, turn % 7, 1 + turn % 4).normalized;
                var mesh = Quads(flat.Select(p => rotation * p + new Vector3(.3f, .7f, -.2f)).ToArray(), 0, 1, 2, 3, 2, 1, 4, 5);
                mesh.uv = new Vector2[flat.Length];
                var plan = UvCollapsedShellCuts.Find(mesh.uv, mesh.triangles, mesh.vertices, SubmeshTopology.OtherHalves(mesh));
                Assert.AreEqual(plan.regions[2], plan.regions[3], $"turn {turn}: the quad's halves");
                Assert.AreEqual(plan.regions[0], plan.regions[2], $"turn {turn}: both quads face one way");
                Assert.IsNull(UvCollapsedShellCuts.CopyForRepack(mesh), $"turn {turn}: nothing to cut");
            }
        }

        static int SplitAcrossX(Mesh mesh, float threshold)
        {
            var split = typeof(SymmetrySplitShells).GetMethod("ApplyBinarySplit", BindingFlags.Static | BindingFlags.NonPublic, null,
                new[] { typeof(SymmetrySplitMesh), typeof(List<UvShell>), typeof(int), typeof(int), typeof(float) }, null);
            Assert.IsNotNull(split);
            var cut = SymmetrySplitMesh.Read(mesh);
            int count = (int)split.Invoke(null, new object[] { cut, UvShellExtractor.Extract(mesh.uv, mesh.triangles), 0, 0, threshold });
            cut.Write(mesh);
            return count;
        }

        [Test]
        public void ASymmetrySplitPartsAQuadFoldedOverItselfInUv0()
        {
            // A diamond whose UV0 is mirrored about its own diagonal: its halves lie on each other there, and the split
            // is what takes them apart.
            var mesh = Quads(new[] { Vector3.down, Vector3.right, Vector3.up, Vector3.left }, 0, 1, 2, 3);
            mesh.uv = mesh.vertices.Select(p => new Vector2(Mathf.Abs(p.x), p.y)).ToArray();
            var before = Corners(mesh);
            Assert.AreEqual(1, SplitAcrossX(mesh, 0));
            Assert.AreEqual(MeshTopology.Triangles, mesh.GetTopology(0));
            Assert.AreEqual(6, mesh.vertexCount, "each half on corners of its own");
            CollectionAssert.AreEqual(before, Corners(mesh));
        }

        [TestCase(0)]
        [TestCase(1e-7f)]
        [TestCase(1e-4f)]
        public void ASymmetrySplitKeepsTheQuadsAcrossTheMirrorPlane(float noise)
        {
            // Three columns of a shell mirrored in UV0. The middle one is a line there, and noise turns the halves of its
            // quads either way.
            const int rows = 4;
            var positions = new List<Vector3>(); var uv = new List<Vector2>(); var quads = new List<int>();
            for (int y = 0; y <= rows; ++y)
                for (int x = 0; x < 4; ++x)
                {
                    positions.Add(new Vector3(x - 1.5f, y));
                    uv.Add(new Vector2(Mathf.Abs(x - 1.5f) + ((x + y) % 2 == 0 ? noise : -noise), y));
                }
            for (int y = 0; y < rows; ++y)
                for (int x = 0; x < 3; ++x) quads.AddRange(new[] { y * 4 + x, y * 4 + x + 1, y * 4 + x + 5, y * 4 + x + 4 });
            var mesh = Quads(positions.ToArray(), quads.ToArray());
            mesh.uv = uv.ToArray();
            Assert.AreEqual(1, SplitAcrossX(mesh, .1f));
            Assert.AreEqual(MeshTopology.Quads, mesh.GetTopology(0));
            Assert.AreEqual(positions.Count + rows + 1, mesh.vertexCount, "split along one column of edges");
        }

        [Test]
        public void ASymmetrySplitPutsAQuadOnOneSide()
        {
            // The threshold lies between the centres of the second quad's halves (1.67 and 1.33), left of its own (1.5).
            var mesh = Quads(new[] { Vector3.zero, Vector3.right, new Vector3(2, 0), Vector3.up, new Vector3(1, 1), new Vector3(2, 1) },
                0, 1, 4, 3, 1, 2, 5, 4);
            var before = Corners(mesh);
            Assert.AreEqual(1, SplitAcrossX(mesh, 1.45f));
            Assert.AreEqual(MeshTopology.Quads, mesh.GetTopology(0));
            Assert.AreEqual(8, mesh.vertexCount, "the edge between the quads is split");
            CollectionAssert.AreEqual(before, Corners(mesh));
            var indices = mesh.GetIndices(0);
            Assert.IsEmpty(indices.Take(4).Intersect(indices.Skip(4)));
        }

        // LOD0 as charts apart in UV0 and UV2: each a polygon of the plane, its UV2 its place by a tenth and its own offset.
        Mesh Charts(params (Vector2[] corners, Vector2 at)[] charts)
        {
            var positions = new List<Vector3>(); var uv = new List<Vector2>(); var uv2 = new List<Vector2>(); var triangles = new List<int>();
            for (int chart = 0; chart < charts.Length; ++chart)
            {
                int first = positions.Count;
                foreach (var corner in charts[chart].corners)
                {
                    positions.Add(corner); uv.Add(corner + Vector2.right * 10 * chart); uv2.Add(charts[chart].at + corner * .1f);
                }
                for (int k = first + 1; k + 1 < positions.Count; ++k) triangles.AddRange(new[] { first, k, k + 1 });
            }
            var mesh = Keep(new Mesh { name = "LOD0", vertices = positions.ToArray(), triangles = triangles.ToArray(), uv = uv.ToArray(), uv2 = uv2.ToArray() });
            mesh.RecalculateNormals();
            return mesh;
        }

        (Mesh mesh, SharedLightmapFallback.Report report) PlaceCollapsed(Mesh source, Mesh target)
            => Place(source, target, new Vector2[target.vertexCount]);

        (Mesh mesh, SharedLightmapFallback.Report report) Place(Mesh source, Mesh target, Vector2[] given)
        {
            var report = new SharedLightmapFallback.Report();
            var placed = SharedLightmapFallback.Apply(source, target, given,
                Enumerable.Repeat(-1, target.vertexCount).ToArray(), report);
            Assert.IsNotNull(placed.mesh, report.ToString());
            Keep(placed.mesh);
            CollectionAssert.AreEqual(Corners(target), Corners(placed.mesh), "every face keeps its place and its corners");
            return (placed.mesh, report);
        }

        static Vector2[] Box(float x0, float x1) => new[] { new Vector2(x0, 0), new Vector2(x1, 0), new Vector2(x1, 1), new Vector2(x0, 1) };

        [Test]
        public void AQuadOverTwoChartsReadsTheOneUnderItsCentre()
        {
            // Alone, the half with its centre at 2 reads the second chart and the one with its centre at 1 the first.
            var source = Charts((Box(0, 1.8f), Vector2.zero), (Box(1.8f, 3), new Vector2(.5f, .5f)));
            var target = Quads(Box(0, 3).Select(p => (Vector3)p).ToArray(), 0, 1, 2, 3);
            var (mesh, report) = PlaceCollapsed(source, target);
            Assert.AreEqual((2, 0), (report.placed, report.atPoint), report.ToString());
            Assert.AreEqual(MeshTopology.Quads, mesh.GetTopology(0));
            foreach (var uv in UvCorners(mesh)) Assert.That(uv.x, Is.InRange(-1e-4f, .18f + 1e-4f), "both halves lie on the first chart");
        }

        [Test]
        public void AQuadOverTwoChartsThatMeetOnItsDiagonalIsPlacedByHalves()
        {
            // On either chart one of its halves would be the line where they meet: it would read no light of its own.
            var box = Box(0, 1);
            var source = Charts((new[] { box[0], box[1], box[2] }, Vector2.zero), (new[] { box[0], box[2], box[3] }, new Vector2(.5f, .5f)));
            var target = Quads(box.Select(p => (Vector3)p).ToArray(), 0, 1, 2, 3);
            var (mesh, report) = PlaceCollapsed(source, target);
            Assert.AreEqual((2, 0), (report.placed, report.atPoint), report.ToString());
            Assert.AreEqual(MeshTopology.Triangles, mesh.GetTopology(0));
            var expected = UvCorners(source); var uv = UvCorners(mesh);
            for (int c = 0; c < 6; ++c) Assert.That(Vector2.Distance(expected[c], uv[c]), Is.LessThan(1e-4));
        }

        const int Side = 16;

        static Vector2 Light(Vector3 p) => new Vector2(.05f, .05f) + (Vector2)p * .05f;

        // A wall of 16 x 16 cells as LOD0, with a window of a few cells in it.
        Mesh Wall(int left, int bottom, int size)
        {
            var positions = Enumerable.Range(0, (Side + 1) * (Side + 1)).Select(i => new Vector3(i % (Side + 1), i / (Side + 1))).ToArray();
            var faces = new List<int>();
            for (int y = 0; y < Side; ++y)
                for (int x = 0; x < Side; ++x)
                {
                    if (x >= left && x < left + size && y >= bottom && y < bottom + size) continue;
                    int a = y * (Side + 1) + x;
                    faces.AddRange(new[] { a, a + 1, a + Side + 2, a, a + Side + 2, a + Side + 1 });
                }
            var source = Keep(new Mesh { name = "LOD0", vertices = positions, triangles = faces.ToArray() });
            source.uv = positions.Select(p => (Vector2)p / Side).ToArray();
            source.uv2 = positions.Select(Light).ToArray();
            source.RecalculateNormals();
            return source;
        }

        // To lie whole on the wall with the window near its centre, the quad would shrink to a 64th of its area; with the
        // one by the corner to a quarter, the first step down.
        [TestCase(9, 4, 3, true)]
        [TestCase(9, 4, 3, false)]
        [TestCase(14, 1, 1, true)]
        [TestCase(14, 1, 1, false)]
        public void AQuadWithAHoleUnderOneHalfLeavesTheOtherItsWholeLight(int left, int bottom, int size, bool collapsed)
        {
            var target = Quads(new[] { Vector3.zero, new Vector3(Side, 0), new Vector3(Side, Side), new Vector3(0, Side) }, 0, 1, 2, 3);
            // Either all of the quad lost its layout, or its second half alone, squashed onto the diagonal.
            var given = target.vertices.Select(Light).ToArray();
            if (collapsed) given = new Vector2[4]; else given[3] = (given[0] + given[2]) * .5f;
            var (mesh, report) = Place(Wall(left, bottom, size), target, given);
            Assert.AreEqual(collapsed ? 2 : 1, report.placed, report.ToString());
            var uv = UvCorners(mesh); var expected = Corners(target).Select(Light).ToArray();
            for (int c = collapsed ? 3 : 0; c < 6; ++c) Assert.That(Vector2.Distance(expected[c], uv[c]), Is.LessThan(1e-4), $"corner {c}");
        }

        [TestCase(8, 8)]
        [TestCase(8, 8.00001f)]
        [TestCase(7.9f, 8.1f)]
        public void AQuadWithNextToNothingInOneHalfIsNotPartedForIt(float x, float y)
        {
            // A triangle drawn as a quad, its last corner on the diagonal or a hair off it, over a wall with a window under it.
            var target = Quads(new[] { Vector3.zero, new Vector3(Side, 0), new Vector3(Side, Side), new Vector3(x, y) }, 0, 1, 2, 3);
            foreach (var window in new[] { (9, 4), (14, 1), (12, 9) })
            {
                var (mesh, report) = PlaceCollapsed(Wall(window.Item1, window.Item2, 1), target);
                Assert.IsTrue(report.shrunk > 0 && report.atPoint == 0, $"window {window}: {report}");
                Assert.AreEqual(MeshTopology.Quads, mesh.GetTopology(0), $"window {window}: {report}");
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ARescuedQuadStaysAQuad(bool keepFaces)
        {
            var source = Charts((Box(0, 1), new Vector2(.05f, .05f)), (Box(3, 4), new Vector2(.35f, .05f)));
            var target = Quads(source.vertices, 0, 1, 2, 3, 4, 5, 6, 7);
            var given = source.uv2;
            // Without kept faces the second quad lies on the first one's place, with them it lies on one point.
            var legacy = given.Take(4).Concat(keepFaces ? Enumerable.Repeat(Vector2.zero, 4) : given.Take(4)).ToArray();
            var report = new ReverseUvTransfer.ForwardRescueReport();
            var mesh = Keep(ReverseUvTransfer.RecoverForwardSurfaceAsync(source, target, legacy, new int[8], 256, false,
                Matrix4x4.identity, keepFaces: keepFaces, report: report).GetAwaiter().GetResult().mesh);
            Assert.IsNotNull(mesh, report.ToString());
            Assert.AreEqual(MeshTopology.Quads, mesh.GetTopology(0));
            CollectionAssert.AreEqual(Corners(target), Corners(mesh));
            var expected = UvCorners(source); var uv = UvCorners(mesh);
            for (int c = 0; c < 12; ++c) Assert.That(Vector2.Distance(expected[c], uv[c]), Is.LessThan(1e-5));
        }

        /// <summary>
        /// The rescue of the second quad is sewn to the first one, whose edge the transfer left .01 off: both its
        /// halves move, though only one of them meets the rescue.
        /// </summary>
        [Test]
        public void ANeighbourSewnToARescueStaysAQuad()
        {
            var positions = new[] { Vector3.zero, Vector3.right, new Vector3(2, 0), Vector3.up, new Vector3(1, 1), new Vector3(2, 1) };
            var target = Quads(positions, 0, 1, 4, 3, 1, 2, 5, 4);
            var lightmap = positions.Select(p => new Vector2(.1f + p.x * .3f, .1f + p.y * .3f)).ToArray();
            var source = Keep(new Mesh { vertices = positions, triangles = target.triangles, uv = target.uv, uv2 = lightmap });
            source.RecalculateNormals();
            var shift = new Vector2(.01f, 0);
            var legacy = new[] { lightmap[0], lightmap[1] + shift, lightmap[1] + shift, lightmap[3], lightmap[4] + shift, lightmap[4] + shift };
            var report = new ReverseUvTransfer.ForwardRescueReport();
            var mesh = Keep(ReverseUvTransfer.RecoverForwardSurfaceAsync(source, target, legacy, new int[6], 256, false,
                Matrix4x4.identity, keepFaces: true, report: report).GetAwaiter().GetResult().mesh);
            Assert.IsNotNull(mesh, report.ToString());
            Assert.AreEqual((2, 0), (report.rescued, report.touching), report.ToString());
            Assert.Greater(report.sewn, 0, report.ToString());
            Assert.AreEqual(MeshTopology.Quads, mesh.GetTopology(0));
            var expected = UvCorners(source); var uv = UvCorners(mesh);
            for (int c = 0; c < 12; ++c) Assert.That(Vector2.Distance(expected[c], uv[c]), Is.LessThan(1e-5));
        }
    }
}
