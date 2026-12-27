using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>
    /// A flat surface cut into pieces for a texture atlas (every piece on the same part of the
    /// texture, each its own shell) becomes one island for the repack.
    /// </summary>
    public class UvCutSewTests
    {
        const UvMirrorUnfold.Joins Cut = UvMirrorUnfold.Joins.Cut;

        // A wall of quads side by side along X, each on [0,1]² in UV0 with vertices of its own.
        // Piece p has vertices p*4 .. p*4+3: near-left, near-right, far-right, far-left.
        static void Wall(int pieces, out Vector3[] positions, out Vector2[] uv, out int[] triangles)
        {
            positions = new Vector3[pieces * 4];
            uv = new Vector2[pieces * 4];
            triangles = new int[pieces * 6];
            int[] quad = { 0, 2, 1, 0, 3, 2 };
            for (int p = 0; p < pieces; ++p)
            {
                for (int k = 0; k < 4; ++k)
                {
                    int cx = k == 1 || k == 2 ? 1 : 0, cz = k >= 2 ? 1 : 0;
                    positions[p * 4 + k] = new Vector3(p + cx, 0, cz);
                    uv[p * 4 + k] = new Vector2(cx, cz);
                }
                for (int i = 0; i < 6; ++i)
                    triangles[p * 6 + i] = p * 4 + quad[i];
            }
        }

        static void AssertNear(Vector2 expected, Vector2 actual) =>
            Assert.Less((expected - actual).magnitude, 1e-5f, $"expected {expected}, got {actual}");

        [Test]
        public void APieceIsLaidNextToTheOneItWasCutFrom()
        {
            Wall(2, out var positions, out var uv, out var triangles);
            // Vertices that differ in everything still join: they stay two in the mesh.
            var plan = UvMirrorUnfold.Find(positions, uv, triangles, (a, b) => false, Cut);
            Assert.AreEqual(2, plan.shells);
            Assert.AreEqual(1, plan.joined);
            // The second piece moves one tile along u; the first stays.
            AssertNear(new Vector2(0, 0), plan.uv[0]);
            AssertNear(new Vector2(1, 0), plan.uv[4]);
            AssertNear(new Vector2(2, 0), plan.uv[5]);
            AssertNear(new Vector2(2, 1), plan.uv[6]);
            AssertNear(new Vector2(1, 1), plan.uv[7]);
            // The cut's vertices are one for the pack.
            Assert.AreEqual(1, plan.vertex[4]);
            Assert.AreEqual(2, plan.vertex[7]);
        }

        [Test]
        public void AMirrorLineIsWeldedInTheMeshAndACutIsNot()
        {
            // Three quads in a row: the second mirrors the first about their edge, the third is cut from the second.
            Wall(3, out var positions, out var uv, out var triangles);
            for (int v = 4; v < 8; ++v)
                uv[v].x = 1f - uv[v].x;
            // The third lies on another strip of the atlas.
            for (int v = 8; v < 12; ++v)
                uv[v].y += 2f;
            var plan = UvMirrorUnfold.Find(positions, uv, triangles, (a, b) => true, Cut | UvMirrorUnfold.Joins.Mirrored);
            Assert.AreEqual(2, plan.joined);
            // One vertex for the pack on both edges; in the mesh only on the mirror line.
            Assert.AreEqual(plan.vertex[1], plan.vertex[4]);
            Assert.AreEqual(plan.vertex[5], plan.vertex[8]);
            Assert.AreEqual(plan.kept[1], plan.kept[4]);
            Assert.AreNotEqual(plan.kept[5], plan.kept[8]);
            var size = new Vector2(plan.uv.Max(p => p.x) - plan.uv.Min(p => p.x), plan.uv.Max(p => p.y) - plan.uv.Min(p => p.y));
            AssertNear(new Vector2(3, 1), size);
        }

        [Test]
        public void PiecesAreNotJoinedUnlessAskedFor()
        {
            Wall(2, out var positions, out var uv, out var triangles);
            var plan = UvMirrorUnfold.Find(positions, uv, triangles, (a, b) => true);
            Assert.AreEqual(0, plan.joined);
        }

        [Test]
        public void ARowOfPiecesBecomesOneIsland()
        {
            Wall(4, out var positions, out var uv, out var triangles);
            var plan = UvMirrorUnfold.Find(positions, uv, triangles, (a, b) => true, Cut);
            Assert.AreEqual(3, plan.joined);
            var size = new Vector2(plan.uv.Max(p => p.x) - plan.uv.Min(p => p.x), plan.uv.Max(p => p.y) - plan.uv.Min(p => p.y));
            AssertNear(new Vector2(4, 1), size);
            // Every vertex lies where the wall has it, up to one move of the whole island.
            var offset = plan.uv[0] - new Vector2(positions[0].x, positions[0].z);
            for (int v = 0; v < uv.Length; ++v)
                AssertNear(new Vector2(positions[v].x, positions[v].z) + offset, plan.uv[v]);
        }

        [Test]
        public void APieceMirroredInTheAtlasIsTurnedOver()
        {
            Wall(2, out var positions, out var uv, out var triangles);
            // The second piece runs the other way along u, and its edge at the cut is at u = 0.3 of another strip.
            for (int v = 4; v < 8; ++v)
                uv[v] = new Vector2(1.3f - uv[v].x, uv[v].y + 2f);
            var plan = UvMirrorUnfold.Find(positions, uv, triangles, (a, b) => true, Cut);
            Assert.AreEqual(1, plan.joined);
            AssertNear(new Vector2(1, 0), plan.uv[4]);
            AssertNear(new Vector2(2, 0), plan.uv[5]);
            AssertNear(new Vector2(2, 1), plan.uv[6]);
        }

        [Test]
        public void APieceOfAnotherTexelDensityIsScaledToItsNeighbour()
        {
            Wall(2, out var positions, out var uv, out var triangles);
            for (int v = 4; v < 8; ++v)
                uv[v] *= 0.87f;
            var plan = UvMirrorUnfold.Find(positions, uv, triangles, (a, b) => true, Cut);
            Assert.AreEqual(1, plan.joined);
            Assert.AreEqual(1, plan.scaled);
            // The second piece is as large as the first again, one tile along u.
            AssertNear(new Vector2(1, 0), plan.uv[4]);
            AssertNear(new Vector2(2, 0), plan.uv[5]);
            AssertNear(new Vector2(2, 1), plan.uv[6]);
            AssertNear(new Vector2(1, 1), plan.uv[7]);
        }

        [Test]
        public void APieceFarFromItsNeighboursDensityStaysApart()
        {
            Wall(2, out var positions, out var uv, out var triangles);
            for (int v = 4; v < 8; ++v)
                uv[v] *= 0.25f;
            var plan = UvMirrorUnfold.Find(positions, uv, triangles, (a, b) => true, Cut);
            Assert.AreEqual(0, plan.joined);
            Assert.AreEqual(1, plan.misfit);
        }

        // Three strips side by side, on a texture at densities .1, .3 and .2, the third of more faces than the
        // others: the second is three times as dense as the first until it is laid against the third.
        [TestCase(0, 1, 2)] [TestCase(0, 2, 1)] [TestCase(1, 0, 2)] [TestCase(1, 2, 0)] [TestCase(2, 0, 1)] [TestCase(2, 1, 0)]
        public void WhichPiecesFitDoesNotHangOnTheOrderOfTheVertices(int first, int second, int third)
        {
            float[] density = { .1f, .3f, .2f };
            int[] columns = { 1, 1, 3 };
            var positions = new List<Vector3>();
            var uv = new List<Vector2>();
            var triangles = new List<int>();
            foreach (int strip in new[] { first, second, third })
                for (int column = 0, start = positions.Count; column <= columns[strip]; ++column)
                {
                    for (int row = 0; row < 2; ++row)
                    {
                        positions.Add(new Vector3(strip + column / (float)columns[strip], 0, row));
                        uv.Add(new Vector2(column / (float)columns[strip], row) * density[strip]);
                    }
                    int v = start + column * 2;
                    if (column > 0)
                        triangles.AddRange(new[] { v - 2, v - 1, v + 1, v - 2, v + 1, v });
                }
            var plan = UvMirrorUnfold.Find(positions.ToArray(), uv.ToArray(), triangles.ToArray(), (a, b) => true, Cut);
            Assert.AreEqual(3, plan.shells);
            Assert.AreEqual((2, 0, 0), (plan.joined, plan.misfit, plan.overlapping), "joined, misfit, overlapping");
        }

        [Test]
        public void PiecesWhoseSharedEdgesFitNoOneMoveStayApart()
        {
            // Two pieces sharing two edges of an L; the second edge is twice as long in the moved piece's UV0.
            var positions = new[]
            {
                new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 0, 1), new Vector3(0, 0, 1), new Vector3(0, 0, 2), new Vector3(1, 0, 2),
                new Vector3(1, 0, 0), new Vector3(2, 0, 0), new Vector3(2, 0, 2), new Vector3(1, 0, 2), new Vector3(1, 0, 1),
            };
            var uv = new[]
            {
                new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1), new Vector2(0, 2), new Vector2(1, 2),
                new Vector2(5, 0), new Vector2(6, 0), new Vector2(6, 3), new Vector2(5, 3), new Vector2(5, 1),
            };
            var triangles = new[] { 0, 2, 1, 0, 3, 2, 3, 5, 2, 3, 4, 5, 6, 8, 7, 6, 10, 8, 10, 9, 8 };
            var plan = UvMirrorUnfold.Find(positions, uv, triangles, (a, b) => true, Cut);
            Assert.AreEqual(0, plan.joined);
            Assert.AreEqual(1, plan.misfit);
        }

        [UnityTest]
        public IEnumerator PiecesMatchedOnAWorkerAreSewnAsInTheCall()
        {
            // Two rows of pieces; every other one of the second row runs the other way along u.
            Wall(6, out var positions, out var uv, out var triangles);
            var mesh = new Mesh
            {
                vertices = positions.Concat(positions.Select(p => new Vector3(p.x, 0, p.z + 1))).ToArray(),
                uv = uv.Concat(uv.Select((p, v) => new Vector2(v / 4 % 2 == 0 ? p.x : 1 - p.x, p.y + 3))).ToArray(),
                triangles = triangles.Concat(triangles.Select(v => v + positions.Length)).ToArray(),
            };
            UvMirrorUnfold.Unfolded expected = null, actual = null;
            try
            {
                expected = UvMirrorUnfold.CopyForRepack(mesh, Vector2.one, Cut | UvMirrorUnfold.Joins.Mirrored, true, false).GetAwaiter().GetResult();
                Assert.NotNull(expected);
                Assert.AreEqual(7 * 3, expected.mesh.vertexCount, "two rows of six pieces, one island");
                var task = UvMirrorUnfold.CopyForRepack(mesh, Vector2.one, Cut | UvMirrorUnfold.Joins.Mirrored, true, true);
                while (!task.IsCompleted)
                    yield return null;
                actual = task.GetAwaiter().GetResult();
                CollectionAssert.AreEqual(expected.uv, actual.uv);
                CollectionAssert.AreEqual(expected.mesh.triangles, actual.mesh.triangles);
                CollectionAssert.AreEqual(expected.mesh.vertices, actual.mesh.vertices);
                Assert.AreEqual((expected.standsIn, (bool)expected.kept), (actual.standsIn, (bool)actual.kept));
            }
            finally
            {
                foreach (var made in new[] { expected, actual })
                    if (made != null)
                    {
                        Object.DestroyImmediate(made.mesh);
                        Object.DestroyImmediate(made.kept);
                    }
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void PiecesOfAModelWithQuadsAreSewnAndTheLightmapGoesBackToItsQuads()
        {
            Wall(3, out var positions, out var uv, out _);
            var mesh = new Mesh { vertices = positions, uv = uv };
            mesh.SetIndices(Enumerable.Range(0, 3).SelectMany(p => new[] { 0, 3, 2, 1 }.Select(k => p * 4 + k)).ToArray(), MeshTopology.Quads, 0);
            var sewn = UvMirrorUnfold.CopyForRepack(mesh, Vector2.one, Cut, false, false).GetAwaiter().GetResult();
            Mesh taken = null;
            try
            {
                Assert.NotNull(sewn);
                Assert.IsTrue(sewn.standsIn);
                Assert.AreEqual((MeshTopology.Quads, 8), (sewn.mesh.GetTopology(0), sewn.mesh.vertexCount));
                sewn.mesh.uv2 = sewn.uv;
                taken = UvMirrorUnfold.TakeLightmap(mesh, sewn.mesh);
                Assert.AreEqual((MeshTopology.Quads, 12), (taken.GetTopology(0), taken.vertexCount));
                CollectionAssert.AreEqual(mesh.triangles.Select(v => positions[v]), taken.triangles.Select(v => taken.vertices[v]));
                CollectionAssert.AreEqual(mesh.triangles.Select(v => uv[v]), taken.triangles.Select(v => taken.uv[v]), "UV0 is the model's.");
                CollectionAssert.AreEqual(sewn.mesh.triangles.Select(v => sewn.uv[v]), taken.triangles.Select(v => taken.uv2[v]));
            }
            finally
            {
                Object.DestroyImmediate(taken);
                Object.DestroyImmediate(sewn?.mesh);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void ACutMadeOnPurposeStaysACut()
        {
            // The second piece continues the first in UV0 on vertices of its own: a junction cut or a symmetry split.
            Wall(2, out var positions, out var uv, out var triangles);
            for (int v = 4; v < 8; ++v)
                uv[v].x += 1f;
            var plan = UvMirrorUnfold.Find(positions, uv, triangles, (a, b) => true, Cut);
            Assert.AreEqual(0, plan.joined);
        }

        [Test]
        public void PiecesAroundACornerStayApart()
        {
            Wall(2, out var positions, out var uv, out var triangles);
            positions[5] = new Vector3(1, 1, 0);
            positions[6] = new Vector3(1, 1, 1);
            var plan = UvMirrorUnfold.Find(positions, uv, triangles, (a, b) => true, Cut);
            Assert.AreEqual(0, plan.joined);
        }

        [Test]
        public void ALodsVerticesAtACutTakeOneLightmapPoint()
        {
            // Vertices 0 and 1 are the two sides of a cut, read a rounding apart; vertex 2 is there on another chart.
            var positions = new[] { Vector3.one, Vector3.one, Vector3.one, Vector3.zero };
            var uv = new[] { new Vector2(0.5f, 0.5f), new Vector2(0.50001f, 0.5f), new Vector2(0.6f, 0.5f), new Vector2(0.50001f, 0.5f) };
            Assert.AreEqual(1, UvMirrorUnfold.CloseCuts(positions, uv, 0.25f / 1024f));
            Assert.AreEqual(uv[0], uv[1]);
            Assert.AreEqual(new Vector2(0.6f, 0.5f), uv[2]);
            Assert.AreEqual(new Vector2(0.50001f, 0.5f), uv[3]);
        }
    }
}
