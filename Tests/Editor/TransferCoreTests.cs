using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>The transfer over plain arrays: what its targets share and how it searches.</summary>
    public sealed class TransferCoreTests
    {
        /// <summary>A mesh as arrays, built of flat rectangular panels of a grid of quads each.</summary>
        sealed class Panels
        {
            readonly List<Vector3> positions = new List<Vector3>(), normals = new List<Vector3>();
            readonly List<Vector2> uv0 = new List<Vector2>(), uv2 = new List<Vector2>();
            readonly List<int> triangles = new List<int>();

            // A panel of nx by ny quads: at (x, y) of the unit square it lies at `at(x, y)`, with those texture and lightmap UVs.
            // A quad `keep` refuses, by its column and row, is left out. `facing` gives the normals of a panel that is not flat.
            internal Panels Add(int nx, int ny, Func<float, float, Vector3> at, Func<float, float, Vector2> texture,
                Func<float, float, Vector2> lightmap, Func<int, int, bool> keep = null, Func<float, float, Vector3> facing = null)
            {
                int first = positions.Count;
                Vector3 normal = Vector3.Cross(at(1, 0) - at(0, 0), at(0, 1) - at(0, 0)).normalized;
                for (int j = 0; j <= ny; j++)
                    for (int i = 0; i <= nx; i++)
                    {
                        float x = i / (float)nx, y = j / (float)ny;
                        positions.Add(at(x, y)); normals.Add(facing?.Invoke(x, y) ?? normal);
                        uv0.Add(texture(x, y)); uv2.Add(lightmap(x, y));
                    }
                for (int j = 0; j < ny; j++)
                    for (int i = 0; i < nx; i++)
                    {
                        if (keep != null && !keep(i, j)) continue;
                        int a = first + j * (nx + 1) + i, b = a + 1, c = a + nx + 1, d = c + 1;
                        triangles.AddRange(new[] { a, b, c, b, d, c });
                    }
                return this;
            }

            internal GroupedShellTransfer.TransferSource Source() => new GroupedShellTransfer.TransferSource("source",
                positions.ToArray(), triangles.ToArray(), uv0.ToArray(), uv2.ToArray(), normals.ToArray());

            internal GroupedShellTransfer.TransferResult From(GroupedShellTransfer.TransferSource source,
                GroupedShellTransfer.TransferResult previousLod = null)
                => From(source, previousLod?.overlapHints, previousLod?.matchHints);

            internal GroupedShellTransfer.TransferResult From(GroupedShellTransfer.TransferSource source,
                List<GroupedShellTransfer.OverlapSourceHint> overlapHints, List<GroupedShellTransfer.CrossLodMatchHint> matchHints,
                TransferMatchTrace trace = null)
                => GroupedShellTransfer.TransferCore(source, positions.ToArray(), normals.ToArray(), uv0.ToArray(),
                    triangles.ToArray(), positions.Count, "target", overlapHints, matchHints, 512, 512, trace);
        }

        static Func<float, float, Vector2> Rect(float x, float y, float width, float height)
            => (u, v) => new Vector2(x + u * width, y + v * height);

        // Two parallel panels of one texture region, a panel whose texture folds over itself, and a panel of its own.
        static Panels Model(int detail, bool cutFirst = false)
        {
            var model = new Panels();
            Func<float, float, Vector3> first = (x, y) => new Vector3(x, y, 0);
            if (cutFirst)
                model.Add(detail, detail, (x, y) => first(x * .5f, y), (x, y) => new Vector2(x * .2f, y * .4f), Rect(0, 0, 0, 0))
                    .Add(detail, detail, (x, y) => first(.5f + x * .5f, y), (x, y) => new Vector2(.2f + x * .2f, y * .4f), Rect(0, 0, 0, 0));
            else model.Add(detail, detail, first, Rect(0, 0, .4f, .4f), Rect(.02f, .02f, .4f, .4f));
            return model
                .Add(detail, detail, (x, y) => new Vector3(x, y, .5f), Rect(0, 0, .4f, .4f), Rect(.52f, .02f, .4f, .4f))
                .Add(detail * 2, detail, (x, y) => new Vector3(2 + x, y, 0), (x, y) => new Vector2(.5f + .3f * Mathf.Min(x, 1 - x), .3f * y),
                    Rect(.02f, .52f, .4f, .4f))
                .Add(detail, detail, (u, v) => new Vector3(4, u, v), Rect(.6f, .6f, .3f, .3f), Rect(.52f, .52f, .4f, .4f));
        }

        static void AssertSame(GroupedShellTransfer.TransferResult expected, GroupedShellTransfer.TransferResult actual)
        {
            CollectionAssert.AreEqual(expected.uv2, actual.uv2);
            CollectionAssert.AreEqual(expected.vertexToSourceShell, actual.vertexToSourceShell);
            CollectionAssert.AreEqual(expected.targetShellStatus, actual.targetShellStatus);
            CollectionAssert.AreEqual(expected.targetShellIssues, actual.targetShellIssues);
        }

        [Test]
        public void ASourceKeptOverTheTargetsGivesEachWhatItsOwnWould()
        {
            var kept = Model(8).Source();
            GroupedShellTransfer.TransferResult previous = null;
            foreach (var target in new[] { Model(4), Model(3, cutFirst: true), Model(4), Model(2) })
            {
                var alone = target.From(Model(8).Source(), previous);
                var shared = target.From(kept, previous);
                Assert.That(alone.uv2, Is.Not.Null);
                AssertSame(alone, shared);
                previous = alone;
            }
        }

        [Test]
        public void ACancelledTransferGivesNoUvAndLeavesItsSourceUsable()
        {
            var source = Model(8).Source();
            UvProgress.Begin("Transfer under test", cancelable: true);
            try
            {
                UvProgress.RequestCancel();
                Assert.That(Model(4).From(source).uv2, Is.Null, "nothing half done is handed on");
            }
            finally { UvProgress.Cancel(); }
            AssertSame(Model(4).From(Model(8).Source()), Model(4).From(source));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CancelIsSeenBetweenTheShells(bool whileTheyAreLaidOut)
        {
            const int side = 50;
            var tiles = new Panels();
            for (int i = 0; i < side * side; i++)
            {
                int column = i % side, row = i / side;
                float x = column, y = row;
                var place = Rect(x / side, y / side, .9f / side, .9f / side);
                tiles.Add(1, 1, (u, v) => new Vector3(x + u * .9f, y + v * .9f, 0), place, place);
            }
            var source = tiles.Source();
            // The cancel comes from another thread once the first shell is reached. The machine may let that thread
            // wait until the last shell is done, so it gets some tries.
            for (int attempt = 0; attempt < 20; attempt++)
            {
                var trace = new TransferMatchTrace();
                bool Reached(int shell) => trace.shells.Count > shell && (!whileTheyAreLaidOut || trace.shells[shell].projectionMethod != null);
                GroupedShellTransfer.TransferResult result;
                UvProgress.Begin("Transfer under test", cancelable: true);
                try
                {
                    var cancel = Task.Run(() => SpinWait.SpinUntil(() => Reached(0), 30000) && UvProgress.RequestCancelFromAnyThread());
                    result = tiles.From(source, null, null, trace);
                    Assert.IsTrue(cancel.Result);
                }
                finally { UvProgress.Cancel(); }
                if (Reached(side * side - 1)) continue;
                Assert.That(result.uv2, Is.Null);
                return;
            }
            Assert.Fail("every shell was gone through although the transfer was cancelled at the first");
        }

        [Test]
        public void TheNearestSourcesAreThoseASortOfAllWouldPutFirst()
        {
            var random = new System.Random(5);
            for (int run = 0; run < 200; run++)
            {
                // On a coarse lattice, so that several are equally far
                var centroids = new Vector3[random.Next(1, 40)];
                for (int i = 0; i < centroids.Length; i++) centroids[i] = new Vector3(random.Next(4), random.Next(4), random.Next(3));
                var centre = new Vector3(random.Next(4), random.Next(4), 0);
                var excluded = run % 2 == 0 ? null : new HashSet<int> { 0, 3, 7 };
                int count = random.Next(1, 12);

                var expected = Enumerable.Range(0, centroids.Length).Where(i => excluded == null || !excluded.Contains(i))
                    .OrderBy(i => (centre - centroids[i]).sqrMagnitude).Take(count).ToArray();
                var actual = GroupedShellTransfer.NearestSources(centre, centroids, excluded, count);
                CollectionAssert.AreEqual(expected, actual.Select(s => s.si).ToArray());
                foreach (var (si, distSq) in actual) Assert.AreEqual((centre - centroids[si]).sqrMagnitude, distSq);
            }
        }

        [TestCase(1f, 0f)]
        [TestCase(.01f, 50f)]
        [TestCase(1000f, 0f)]
        public void ShellsWhoseBoxesAreFartherThanADistanceHaveNoSurfaceWithinIt(float size, float offset)
        {
            var random = new System.Random(11);
            int apart = 0;
            for (int run = 0; run < 400; run++)
            {
                var (a, aTriangles, aPositions) = RandomShell(random, size, offset);
                var (b, bTriangles, bPositions) = RandomShell(random, size, offset);
                Vector3[] Corners(int corner)
                    => Enumerable.Range(0, bTriangles.Length / 3).Select(f => bPositions[bTriangles[f * 3 + corner]]).ToArray();
                float surface = GroupedShellTransfer.SampleSurfaceDistance(a, aTriangles, aPositions, b.faceIndices, null,
                    Corners(0), Corners(1), Corners(2));
                var (aMin, aMax) = GroupedShellTransfer.VertexBounds(a, aPositions);
                var (bMin, bMax) = GroupedShellTransfer.VertexBounds(b, bPositions);
                foreach (float limit in new[] { surface, surface * .999f, surface * .5f, surface * .1f, 0f })
                {
                    if (!GroupedShellTransfer.BoxesFartherThan(aMin, aMax, bMin, bMax, limit)) continue;
                    apart++;
                    Assert.Greater(surface, limit);
                }
            }
            Assert.Greater(apart, 100, "the boxes decide for shells that stand apart");
        }

        static (UvShell shell, int[] triangles, Vector3[] positions) RandomShell(System.Random random, float size, float offset)
        {
            Vector3 Any(float scale) => new Vector3((float)random.NextDouble(), (float)random.NextDouble(), (float)random.NextDouble()) * scale;
            var centre = Any(size * 4) + Vector3.one * offset;
            var positions = Enumerable.Range(0, 9).Select(_ => centre + Any(size)).ToArray();
            var triangles = Enumerable.Range(0, 9).ToArray();
            var shell = new UvShell { faceIndices = new List<int> { 0, 1, 2 } };
            foreach (int vertex in triangles) shell.vertexIndices.Add(vertex);
            return (shell, triangles, positions);
        }

        [Test]
        public void AHintedShellOnItsSourceIsNotSentToOneFarOffWhenFragmentsClaimIt()
        {
            // The first panel, cut in two by the LOD, takes its source as one merged shell. A patch lying on
            // the same panel, its UV0 a little outside it, took that source through a hint; the only other
            // source is half a metre away.
            var source = new Panels()
                .Add(6, 6, (x, y) => new Vector3(x, y, 0), Rect(0, 0, .4f, .4f), Rect(.02f, .02f, .4f, .4f))
                .Add(6, 6, (x, y) => new Vector3(x, y, .5f), Rect(.6f, .6f, .3f, .3f), Rect(.52f, .52f, .4f, .4f)).Source();
            var target = new Panels()
                .Add(2, 2, (x, y) => new Vector3(x * .5f, y, 0), Rect(0, 0, .2f, .4f), Rect(0, 0, 0, 0))
                .Add(2, 2, (x, y) => new Vector3(.5f + x * .5f, y, 0), Rect(.2f, 0, .2f, .4f), Rect(0, 0, 0, 0))
                .Add(2, 2, (x, y) => new Vector3(x * .5f, .25f + y * .5f, 0), Rect(-.01f, .1f, .2f, .2f), Rect(0, 0, 0, 0));
            var hint = new GroupedShellTransfer.CrossLodMatchHint
            {
                sourceShellIndex = 0, centroid3D = new Vector3(.27f, .5f, 0), uv0Centroid = new Vector2(.09f, .2f),
                uv0BoundsMin = new Vector2(-.01f, .1f), uv0BoundsMax = new Vector2(.19f, .3f), faceCount = 8,
            };
            var trace = new TransferMatchTrace();
            var result = target.From(source, null, new List<GroupedShellTransfer.CrossLodMatchHint> { hint }, trace);

            Assert.AreEqual(2, result.fragmentsMerged);
            Assert.IsTrue(trace.shells[1].hintMatched);
            Assert.AreEqual(0, result.targetShellToSourceShell[1], trace.shells[1].dedupDecision);
        }

        [Test]
        public void ASmallSourceWhoseLightmapIsNoScaledCopyOfItsTextureIsNotGivenUpForOneFarOff()
        {
            // Boards of two faces on one texture region: a front, its back 3 cm behind, a strip between the two on a
            // part of the texture, and a board 30 cm off, the only one whose lightmap is its texture scaled. A hint
            // gives the back the front's source, so the front is sent to the strip, which does not cover its texture,
            // and is laid out as a merged shell from the best of them all. The fine grid makes the texture's edges short.
            Func<float, Func<float, float, Vector3>> board = z => (x, y) => new Vector3(x, y * .33f, z);
            Func<float, float, Vector2> texture = Rect(0, 0, .4f, .4f), frontLightmap = Rect(.05f, .05f, .6f, .2f);
            var source = new Panels().Add(1, 1, board(0), texture, frontLightmap).Add(1, 1, board(.03f), texture, Rect(.05f, .27f, .6f, .2f))
                .Add(1, 1, board(.01f), Rect(0, 0, .4f, .1f), Rect(.05f, .9f, .2f, .05f)).Add(1, 1, board(.3f), texture, Rect(.05f, .5f, .3f, .3f))
                .Add(12, 12, (x, y) => new Vector3(x * .1f, y * .1f, 1), Rect(.6f, .6f, .3f, .3f), Rect(.7f, .7f, .25f, .25f)).Source();
            var hint = new GroupedShellTransfer.CrossLodMatchHint
            {
                sourceShellIndex = 0, centroid3D = new Vector3(.5f, .165f, 0), uv0Centroid = new Vector2(.2f, .2f),
                uv0BoundsMax = new Vector2(.4f, .4f), faceCount = 2,
            };
            var result = new Panels().Add(1, 1, board(.03f), texture, texture).Add(1, 1, board(0), texture, texture)
                .From(source, null, new List<GroupedShellTransfer.CrossLodMatchHint> { hint });

            Assert.AreEqual(1, result.shellsMerged);
            Assert.AreEqual(0, result.targetShellToSourceShell[1]);
            for (int corner = 0; corner < 4; corner++)
                Assert.Less((result.uv2[4 + corner] - frontLightmap(corner & 1, corner >> 1)).magnitude, 1e-4f, $"corner {corner}");
        }

        [Test]
        public void TwoPiecesOfAChartWhoseBoundsMeetKeepTheirSourceHoweverManyFacesTheyHave()
        {
            // Two panels three metres apart share one texture region. The LOD cuts the first into an L and
            // the square it goes round: their bounds meet, they do not.
            const int cells = 24;
            Func<float, float, Vector3> first = (x, y) => new Vector3(x, y, 0), second = (x, y) => new Vector3(x, y, 3);
            var texture = Rect(0, 0, .8f, .8f);
            Func<float, float, Vector2> firstLightmap = Rect(.02f, .02f, .45f, .45f), secondLightmap = Rect(.52f, .02f, .45f, .45f);
            bool InSquare(int column, int row) => column >= cells / 2 && row >= cells / 2;
            var source = new Panels().Add(cells, cells, first, texture, firstLightmap).Add(cells, cells, second, texture, secondLightmap).Source();
            var result = new Panels().Add(cells, cells, first, texture, firstLightmap, (column, row) => !InSquare(column, row))
                .Add(cells, cells, first, texture, firstLightmap, InSquare)
                .Add(cells, cells, second, texture, secondLightmap).From(source);

            CollectionAssert.AreEqual(new[] { 0, 0, 1 }, result.targetShellToSourceShell);
            int vertices = (cells + 1) * (cells + 1);
            for (int vertex = 0; vertex < result.uv2.Length; vertex++)
            {
                if (result.vertexToSourceShell[vertex] < 0) continue;
                float x = vertex % vertices % (cells + 1) / (float)cells, y = vertex % vertices / (cells + 1) / (float)cells;
                var expected = vertex < vertices * 2 ? firstLightmap(x, y) : secondLightmap(x, y);
                Assert.Less((result.uv2[vertex] - expected).magnitude, 1e-4f, $"vertex {vertex}");
            }
        }

        [TestCase(10)]
        [TestCase(115)]
        public void AChartFoldedByItsNormalsIsRepairedHoweverManyFacesTheSourceHasBesides(int cells)
        {
            // A chart bent along its middle whose LOD has normals that point along the wall instead of off it, so that
            // its vertices are looked up on the wrong side of the bend; and a clean panel it has nothing to do with.
            Vector3 Bent(float x, float y) => new Vector3(x * 2 - 1, y, 1 - Mathf.Abs(x * 2 - 1));
            bool OnBend(float x) => Mathf.Abs(x - .5f) < .1f;
            Func<float, float, Vector2> lightmap = Rect(.15f, .4f, .5f, .25f);
            var source = new Panels()
                .Add(2, 1, Bent, Rect(-1, 0, 2, 1), lightmap, facing: (x, y) => new Vector3(x * 2 - 1, 0, 1).normalized)
                .Add(cells, cells, (x, y) => new Vector3(x, y, 10), Rect(2, 0, 1, 1), Rect(.7f, .02f, .28f, .28f)).Source();
            var trace = new TransferMatchTrace();
            var result = new Panels().Add(2, 1, (x, y) => Bent(x, y) + Vector3.forward * .001f,
                (x, y) => new Vector2(x * 2 - 1 + (OnBend(x) ? .001f - .002f * y : 0), y), lightmap,
                facing: (x, y) => OnBend(x) == y < .5f ? Vector3.right : Vector3.left).From(source, null, null, trace);

            Assert.IsTrue(trace.sourceAtlasRecoveryAllowed);
            Assert.Greater(trace.shells[0].normalFallbackVertices, 0);
            for (int vertex = 0; vertex < 6; vertex++)
            {
                int column = vertex % 3, row = vertex / 3;
                Assert.Less((result.uv2[vertex] - lightmap(column * .5f, row)).magnitude, .01f, $"vertex {vertex}");
            }
        }

        [Test]
        public void AFaceCollapsedToAPointInUvIsNoOverlapWhicheverShellHoldsIt()
        {
            // A square and a shell beside it whose second face is one point inside the square.
            var uv = new[] { Vector2.zero, new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1),
                new Vector2(1, 0), new Vector2(2, 0), new Vector2(2, 1), new Vector2(.5f, .5f), new Vector2(.5f, .5f), new Vector2(.5f, .5f) };
            var triangles = new[] { 0, 1, 2, 1, 3, 2, 4, 5, 6, 7, 8, 9 };
            var square = Shell(uv, triangles, 0, 1);
            var beside = Shell(uv, triangles, 2, 3);
            Assert.AreEqual(GroupedShellTransfer.ShellUvOverlap.None, GroupedShellTransfer.CompareShellUvOverlap(square, beside, uv, triangles));
            Assert.AreEqual(GroupedShellTransfer.ShellUvOverlap.None, GroupedShellTransfer.CompareShellUvOverlap(beside, square, uv, triangles));
        }

        static UvShell Shell(Vector2[] uv, int[] triangles, params int[] faces)
        {
            var shell = new UvShell { boundsMin = Vector2.one * float.MaxValue, boundsMax = Vector2.one * float.MinValue };
            foreach (int face in faces)
            {
                shell.faceIndices.Add(face);
                for (int corner = 0; corner < 3; corner++)
                {
                    int vertex = triangles[face * 3 + corner];
                    shell.vertexIndices.Add(vertex);
                    shell.boundsMin = Vector2.Min(shell.boundsMin, uv[vertex]);
                    shell.boundsMax = Vector2.Max(shell.boundsMax, uv[vertex]);
                }
            }
            return shell;
        }
    }
}
