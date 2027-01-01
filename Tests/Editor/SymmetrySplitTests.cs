using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>
    /// Shells whose mirrored or turned copies lie on one another in UV0 are cut apart by copies of
    /// the vertices between them. A saved UV2 is matched to a mesh by vertex, so what the cut appends
    /// and in which order is part of its result.
    /// </summary>
    public class SymmetrySplitTests
    {
        const float Unit = 10f;

        sealed class Parts
        {
            internal readonly List<Vector3> Positions = new List<Vector3>();
            internal readonly List<Vector2> Uv = new List<Vector2>();
            internal readonly List<int> Triangles = new List<int>();

            // A grid of columns x rows cells; the columns after a fold have their diagonals the other
            // way, so that they lie on the ones before it triangle for triangle.
            internal void Grid(int columns, int rows, bool closed, System.Func<int, int, Vector3> position,
                System.Func<int, int, Vector2> uv, System.Func<int, bool> mirrored)
            {
                int first = Positions.Count, across = closed ? columns : columns + 1;
                for (int row = 0; row <= rows; row++)
                    for (int column = 0; column < across; column++)
                    {
                        Positions.Add(position(column, row));
                        Uv.Add(uv(column, row));
                    }
                for (int row = 0; row < rows; row++)
                    for (int column = 0; column < columns; column++)
                    {
                        int next = (column + 1) % across;
                        int a = first + row * across + column, b = first + row * across + next, c = b + across, d = a + across;
                        Triangles.AddRange(mirrored(column) ? new[] { a, b, d, b, c, d } : new[] { a, b, c, a, c, d });
                    }
            }

            // A flat ring of four quarters on one place in UV0, each the mirror image of the next.
            internal void Ring(Vector3 centre, Vector2 uvCorner, float unit = Unit)
            {
                const int columns = 4;
                Grid(4 * columns, 3, true,
                    (column, row) =>
                    {
                        float angle = 2f * Mathf.PI * column / (4 * columns);
                        return centre + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (unit * (1f + row / 3f));
                    },
                    (column, row) => uvCorner + new Vector2(Fold(column, columns), row) * .1f,
                    column => column / columns % 2 == 1);
            }

            // A strip folded in the middle: its two halves on one place in UV0.
            internal void FoldedStrip(Vector3 centre, Vector2 uvCorner)
            {
                Grid(8, 3, false, (column, row) => centre + new Vector3(column - 4, row, 0f) * Unit,
                    (column, row) => uvCorner + new Vector2(Fold(column, 4), row) * .1f, column => column >= 4);
            }

            internal void Panel(Vector3 centre, Vector2 uvCorner)
            {
                Grid(8, 3, false, (column, row) => centre + new Vector3(column - 4, row, 0f) * Unit,
                    (column, row) => uvCorner + new Vector2(column * .05f, row * .1f), column => false);
            }

            static int Fold(int column, int columns)
            {
                int inCopy = column % columns;
                return column / columns % 2 == 1 ? columns - inCopy : inCopy;
            }

            internal Mesh Build()
            {
                var mesh = new Mesh { name = "Symmetry split" };
                mesh.SetVertices(Positions);
                mesh.SetUVs(0, Uv);
                mesh.SetTriangles(Triangles, 0);
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                return mesh;
            }
        }

        static List<UvShell> Shells(Mesh mesh) => UvShellExtractor.Extract(mesh.uv, mesh.triangles, true);

        [Test]
        public void RingOfFourStackedQuartersIsCutIntoItsQuarters()
        {
            var parts = new Parts();
            parts.Ring(Vector3.zero, Vector2.zero);
            var mesh = parts.Build();
            try
            {
                int vertices = mesh.vertexCount;
                var shells = Shells(mesh);
                Assert.AreEqual(1, shells.Count);
                Assert.AreEqual(1, SymmetrySplitShells.Split(mesh, shells, out var cuts));
                Assert.AreEqual(1, cuts.Count);
                Assert.AreEqual(4, cuts[0].foldCount);
                Assert.AreEqual(1, cuts[0].axis);
                Assert.AreEqual(4, shells.Count);
                Assert.AreEqual(vertices + 4 * 4, mesh.vertexCount, "The four vertices of each of the four seams once more.");
                Assert.AreEqual(4, Shells(mesh).Count, "The quarters share no vertex any more.");
                foreach (var shell in shells)
                {
                    Assert.AreEqual(4 * 3 * 2, shell.faceIndices.Count);
                    Assert.IsFalse(SymmetrySplitShells.HasUv0Overlap(shell, mesh.uv, mesh.triangles));
                }
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        // Rings first, then folded strips among whole panels, with every stream a mesh can have.
        static Mesh ManyIslands()
        {
            var parts = new Parts();
            for (int i = 0; i < 3; i++) parts.Ring(new Vector3(i * 5f * Unit, 0f, 0f), new Vector2(i, 0f));
            for (int i = 0; i < 24; i++)
            {
                var centre = new Vector3(i * 9f * Unit, 10f * Unit, 0f);
                var uvCorner = new Vector2(i % 6, 1 + i / 6);
                if (i % 4 == 3) parts.Panel(centre, uvCorner);
                else parts.FoldedStrip(centre, uvCorner);
            }
            var mesh = parts.Build();
            int count = mesh.vertexCount;
            var numbers = Enumerable.Range(0, count).ToArray();
            mesh.tangents = numbers.Select(i => new Vector4(1f, 0f, i, -1f)).ToArray();
            mesh.colors = numbers.Select(i => new Color(i % 7 / 7f, i % 11 / 11f, i % 13 / 13f, 1f)).ToArray();
            mesh.SetUVs(1, numbers.Select(i => new Vector4(i, i + .25f, i + .5f, i + .75f)).ToList());
            mesh.SetUVs(3, numbers.Select(i => new Vector2(-i, i)).ToList());
            mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.Translate(Vector3.up) };
            mesh.boneWeights = numbers.Select(i => new BoneWeight { boneIndex0 = i % 2, weight0 = 1f }).ToArray();
            var triangles = mesh.triangles;
            int half = triangles.Length / 6 * 3;
            mesh.subMeshCount = 2;
            mesh.SetTriangles(triangles.Take(half).ToArray(), 0);
            mesh.SetTriangles(triangles.Skip(half).ToArray(), 1);
            return mesh;
        }

        [Test]
        public void ManyIslandsCutTogetherAreCutAsOneAfterAnother()
        {
            var together = ManyIslands(); var apart = Object.Instantiate(together);
            try
            {
                apart.name = together.name;
                var shells = Shells(together);
                var before = Shells(apart);
                Assert.AreEqual(27, shells.Count);
                Assert.AreEqual(3 + 18, SymmetrySplitShells.Split(together, shells, out var cuts));
                Assert.AreEqual(3 + 18, cuts.Count);

                var whole = new List<UvShell>(); var added = new List<UvShell>();
                foreach (var shell in before)
                {
                    var one = new List<UvShell> { shell };
                    SymmetrySplitShells.Split(apart, one, out _);
                    whole.Add(one[0]);
                    added.AddRange(one.Skip(1));
                }

                CollectionAssert.AreEqual(TransferMeshSnapshot.Capture(apart), TransferMeshSnapshot.Capture(together));
                CollectionAssert.AreEqual(apart.boneWeights, together.boneWeights);
                CollectionAssert.AreEqual(apart.bindposes, together.bindposes);
                var expected = whole.Concat(added).ToList();
                Assert.AreEqual(expected.Count, shells.Count);
                for (int i = 0; i < shells.Count; i++)
                {
                    CollectionAssert.AreEqual(expected[i].faceIndices, shells[i].faceIndices);
                    CollectionAssert.AreEquivalent(expected[i].vertexIndices, shells[i].vertexIndices);
                    Assert.AreEqual(expected[i].boundsMin, shells[i].boundsMin);
                    Assert.AreEqual(expected[i].boundsMax, shells[i].boundsMax);
                }
            }
            finally { Object.DestroyImmediate(together); Object.DestroyImmediate(apart); }
        }

        public enum Cuts { Found, FoundAndNoted, OfTheSource }

        // What UV2 Transfer does: the mesh read and written where Unity's meshes can be, the cut worked out on a worker.
        [Test]
        public void IslandsCutOnAWorkerAreCutTheSame([Values] Cuts by)
        {
            var expected = ManyIslands(); var actual = Object.Instantiate(expected); var source = Object.Instantiate(expected);
            try
            {
                actual.name = expected.name;
                SymmetrySplitShells.Split(source, Shells(source), out var sourceCuts);
                var expectedShells = Shells(expected);
                List<SymmetrySplitShells.SplitParams> expectedCuts = null;
                int count = by == Cuts.Found ? SymmetrySplitShells.Split(expected, expectedShells, .1f)
                    : by == Cuts.FoundAndNoted ? SymmetrySplitShells.Split(expected, expectedShells, out expectedCuts, .1f)
                    : SymmetrySplitShells.SplitWithParams(expected, expectedShells, sourceCuts, .1f);
                Assert.Greater(count, 0);

                var cut = SymmetrySplitMesh.Read(actual);
                var cuts = by == Cuts.FoundAndNoted ? new List<SymmetrySplitShells.SplitParams>() : null;
                var onWorker = Task.Run(() =>
                {
                    var shells = UvShellExtractor.Extract(cut.Uv0, cut.Triangles, true);
                    int found = by == Cuts.Found ? SymmetrySplitShells.Split(cut, shells, .1f, CancellationToken.None)
                        : by == Cuts.FoundAndNoted ? SymmetrySplitShells.Split(cut, shells, cuts, .1f, CancellationToken.None)
                        : SymmetrySplitShells.SplitWithParams(cut, shells, sourceCuts, .1f, CancellationToken.None);
                    return (found, shells);
                }).GetAwaiter().GetResult();
                cut.Write(actual);

                Assert.AreEqual(count, onWorker.found);
                Assert.AreEqual(expectedCuts?.Count, cuts?.Count);
                CollectionAssert.AreEqual(TransferMeshSnapshot.Capture(expected), TransferMeshSnapshot.Capture(actual));
                CollectionAssert.AreEqual(expectedShells.SelectMany(shell => shell.faceIndices), onWorker.shells.SelectMany(shell => shell.faceIndices));
            }
            finally { Object.DestroyImmediate(expected); Object.DestroyImmediate(actual); Object.DestroyImmediate(source); }
        }

        [Test]
        public void CutKeepsTheFormatOfEveryStream()
        {
            var mesh = ManyIslands();
            try
            {
                var before = Formats(mesh);
                Assert.AreEqual(2, mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord0));
                Assert.AreEqual(4, mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord1));
                SymmetrySplitShells.Split(mesh, Shells(mesh), out var cuts);
                Assert.IsNotEmpty(cuts);
                CollectionAssert.AreEqual(before, Formats(mesh));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        // Without the skin's: Unity lays its weights out itself, by how many a vertex has.
        static List<string> Formats(Mesh mesh) => mesh.GetVertexAttributes()
            .Where(a => a.attribute != VertexAttribute.BlendWeight && a.attribute != VertexAttribute.BlendIndices)
            .Select(a => $"{a.attribute} {a.format} x{a.dimension}").ToList();

        [Test]
        public void CutKeepsEveryCornerWhereItWas()
        {
            var mesh = ManyIslands(); var original = Object.Instantiate(mesh);
            try
            {
                SymmetrySplitShells.Split(mesh, Shells(mesh), out var cuts);
                Assert.IsNotEmpty(cuts);
                Assert.AreEqual(2, mesh.subMeshCount);
                CollectionAssert.AreEqual(original.vertices, mesh.vertices.Take(original.vertexCount));
                int[] was = original.triangles, now = mesh.triangles;
                Assert.AreEqual(was.Length, now.Length);
                AssertCorners(original.vertices, mesh.vertices, was, now);
                AssertCorners(original.normals, mesh.normals, was, now);
                AssertCorners(original.tangents, mesh.tangents, was, now);
                AssertCorners(original.colors, mesh.colors, was, now);
                AssertCorners(original.uv, mesh.uv, was, now);
                AssertCorners(original.uv4, mesh.uv4, was, now);
                AssertCorners(original.boneWeights, mesh.boneWeights, was, now);
            }
            finally { Object.DestroyImmediate(mesh); Object.DestroyImmediate(original); }
        }

        // A strip of 0.4 by 0.2 m a cell folded at x = 0, its whole UV0 within half a hundredth.
        static Mesh StripInOneSpot(int columns, int rows)
        {
            var parts = new Parts();
            float cell = .004f / columns;
            parts.Grid(columns, rows, false, (column, row) => new Vector3((column - columns / 2) * .4f, row * .2f, 0f),
                (column, row) => new Vector2(.5f + Mathf.Abs(column - columns / 2) * cell, .5f + row * cell), column => column >= columns / 2);
            return parts.Build();
        }

        [Test]
        public void LargeShellOnOneColourOfAPaletteIsCutWithoutLookingAtEveryPair()
        {
            var mesh = StripInOneSpot(100, 100);
            var level = UvtLog.Current;
            var categories = UvtLog.EnabledCategories;
            try
            {
                var shells = Shells(mesh);
                // How many faces were asked, not how long it took: a computer at work on other things takes longer.
                UvtLog.Current = UvtLog.Level.Verbose;
                UvtLog.EnabledCategories |= UvtLog.Category.General;
                LogAssert.Expect(LogType.Log, new Regex("20000 faces, one in [1-9][0-9]+ asked"));
                Assert.AreEqual(1, SymmetrySplitShells.Split(mesh, shells, out var cuts));
                Assert.AreEqual(2, cuts[0].foldCount);
                Assert.AreEqual(0, cuts[0].axis);
                Assert.AreEqual(0f, cuts[0].splitThreshold, .2f, "within half a cell of the fold");
                Assert.AreEqual(10000, shells[0].faceIndices.Count);
                Assert.AreEqual(10000, shells[1].faceIndices.Count);
            }
            finally
            {
                UvtLog.Current = level;
                UvtLog.EnabledCategories = categories;
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void FaceCollapsedInUv0IsNoSignOfAFold()
        {
            // A clean panel, and at its corner a face whose UV0 is that corner alone.
            var parts = new Parts();
            parts.Grid(8, 4, false, (column, row) => new Vector3(column, row, 0f) * Unit,
                (column, row) => new Vector2(column, row) * .008f, column => false);
            int first = parts.Positions.Count;
            parts.Positions.AddRange(new[] { new Vector3(-2f, 0f, 0f) * Unit, new Vector3(-2f, 1f, 0f) * Unit });
            parts.Uv.AddRange(new[] { Vector2.zero, Vector2.zero });
            parts.Triangles.AddRange(new[] { 0, first, first + 1 });
            var mesh = parts.Build();
            try
            {
                var shells = Shells(mesh);
                Assert.AreEqual(1, shells.Count);
                Assert.AreEqual(0, SymmetrySplitShells.Split(mesh, shells, out _));
                Assert.AreEqual(1, shells.Count);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void SplitStopsWhenItIsCancelled()
        {
            var mesh = StripInOneSpot(40, 40);
            try
            {
                using var cancel = new System.Threading.CancellationTokenSource();
                cancel.Cancel();
                Assert.Throws<System.OperationCanceledException>(() => SymmetrySplitShells.Split(SymmetrySplitMesh.Read(mesh), Shells(mesh),
                    new List<SymmetrySplitShells.SplitParams>(), .1f, cancel.Token));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void PrescribedCutsStopWhenTheyAreCancelled()
        {
            var mesh = ManyIslands();
            try
            {
                var source = Object.Instantiate(mesh);
                SymmetrySplitShells.Split(source, Shells(source), out var cuts);
                Object.DestroyImmediate(source);
                Assert.IsNotEmpty(cuts);
                var shells = Shells(mesh);
                int before = shells.Count;
                Assert.Throws<System.OperationCanceledException>(() => SymmetrySplitShells.SplitWithParams(SymmetrySplitMesh.Read(mesh), shells,
                    cuts, .1f, new CancellationToken(true)));
                Assert.AreEqual(before, shells.Count);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [TestCase(SymmetrySplitShells.ThresholdMode.LegacyFixed, true)]
        [TestCase(SymmetrySplitShells.ThresholdMode.Adaptive, true)]
        [TestCase(SymmetrySplitShells.ThresholdMode.LegacyFixed, false)]
        [TestCase(SymmetrySplitShells.ThresholdMode.Adaptive, false)]
        public void DenseFoldedShellHasTwoHalvesAndNoTurnedCopies(SymmetrySplitShells.ThresholdMode mode, bool triangleForTriangle)
        {
            // 20 m long, lying flat, folded in the middle. In UV0 the cells are smaller than the distance within which
            // two faces are held for one place, so round a face's copy stand the copies of its neighbours.
            // With every cell cut the same way, a face's copy is two triangles.
            var parts = new Parts();
            parts.Grid(80, 20, false, (column, row) => new Vector3(column - 40, 0f, row) * .25f,
                (column, row) => new Vector2(Mathf.Abs(column - 40), row) * .005f, column => triangleForTriangle && column >= 40);
            var mesh = parts.Build();
            var savedMode = SymmetrySplitShells.CurrentThresholdMode;
            try
            {
                SymmetrySplitShells.CurrentThresholdMode = mode;
                var shells = Shells(mesh);
                Assert.AreEqual(1, SymmetrySplitShells.Split(mesh, shells, out var cuts));
                Assert.AreEqual(2, cuts[0].foldCount);
                Assert.AreEqual(0, cuts[0].axis);
                Assert.AreEqual(2, shells.Count);
                Assert.AreEqual(1600, shells[0].faceIndices.Count);
            }
            finally { SymmetrySplitShells.CurrentThresholdMode = savedMode; Object.DestroyImmediate(mesh); }
        }

        // A tab drawn while a worker cuts for another run sets the shared mode to its own.
        [Test]
        public void AMeshIsCutByTheModeItWasReadWith()
        {
            // 0.4 m long and folded in the middle: no half a metre, the fixed distance, lies between two of its faces.
            var parts = new Parts();
            parts.Grid(80, 20, false, (column, row) => new Vector3(column - 40, row, 0f) * .005f,
                (column, row) => new Vector2(Mathf.Abs(column - 40), row) * .005f, column => column >= 40);
            var mesh = parts.Build();
            var savedMode = SymmetrySplitShells.CurrentThresholdMode;
            try
            {
                SymmetrySplitShells.CurrentThresholdMode = SymmetrySplitShells.ThresholdMode.Adaptive;
                var read = SymmetrySplitMesh.Read(mesh);
                SymmetrySplitShells.CurrentThresholdMode = SymmetrySplitShells.ThresholdMode.LegacyFixed;
                Assert.AreEqual(1, SymmetrySplitShells.Split(read, Shells(mesh),
                    new List<SymmetrySplitShells.SplitParams>(), .1f, System.Threading.CancellationToken.None));
                Assert.AreEqual(0, SymmetrySplitShells.Split(SymmetrySplitMesh.Read(mesh), Shells(mesh),
                    new List<SymmetrySplitShells.SplitParams>(), .1f, System.Threading.CancellationToken.None));
            }
            finally { SymmetrySplitShells.CurrentThresholdMode = savedMode; Object.DestroyImmediate(mesh); }
        }

        [TestCase(SymmetrySplitShells.ThresholdMode.LegacyFixed)]
        [TestCase(SymmetrySplitShells.ThresholdMode.Adaptive)]
        public void SmallTurnedPartOfALargeModelIsCut(SymmetrySplitShells.ThresholdMode mode)
        {
            // A ring 2 m across beside a panel of 80 m: no two of its faces stand 3 % of the model apart.
            var parts = new Parts();
            parts.Ring(Vector3.zero, Vector2.zero, .5f);
            parts.Panel(new Vector3(0f, 10f, 0f), new Vector2(1f, 0f));
            var mesh = parts.Build();
            var savedMode = SymmetrySplitShells.CurrentThresholdMode;
            try
            {
                SymmetrySplitShells.CurrentThresholdMode = mode;
                var shells = Shells(mesh);
                Assert.AreEqual(1, SymmetrySplitShells.Split(mesh, shells, out var cuts));
                Assert.GreaterOrEqual(cuts[0].foldCount, 3);
            }
            finally { SymmetrySplitShells.CurrentThresholdMode = savedMode; Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void ShellOfALodThatFitsNoParameterIsCutBesideOneThatDoes()
        {
            var parts = new Parts();
            parts.FoldedStrip(Vector3.zero, Vector2.zero);
            parts.FoldedStrip(new Vector3(9f * Unit, 0f, 0f), new Vector2(1f, 0f));
            parts.Panel(new Vector3(18f * Unit, 0f, 0f), new Vector2(2f, 0f));
            var source = parts.Build();
            var uv = source.uv;
            for (int i = uv.Length / 3; i < uv.Length / 3 * 2; i++) uv[i] += new Vector2(.02f, 0f);
            var lod = Object.Instantiate(source);
            lod.uv = uv;
            try
            {
                Assert.AreEqual(2, SymmetrySplitShells.Split(source, Shells(source), out var cuts));
                var shells = Shells(lod);
                Assert.AreEqual(3, shells.Count);
                Assert.AreEqual(2, SymmetrySplitShells.SplitWithParams(lod, shells, cuts, .1f));
                Assert.AreEqual(5, shells.Count, "Both strips in halves, the panel whole.");
                foreach (var shell in shells)
                    Assert.IsFalse(SymmetrySplitShells.HasUv0Overlap(shell, lod.uv, lod.triangles));
                CollectionAssert.AreEqual(source.triangles, lod.triangles, "The copies are numbered as in the source.");
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(lod); }
        }

        static void AssertCorners<T>(T[] was, T[] now, int[] wasTriangles, int[] nowTriangles) =>
            CollectionAssert.AreEqual(wasTriangles.Select(v => was[v]), nowTriangles.Select(v => now[v]));

        [Test]
        public void PrescribedCutsFindTheSameShellsOfAMeshWithManyIslands()
        {
            var source = ManyIslands(); var target = ManyIslands();
            try
            {
                SymmetrySplitShells.Split(source, Shells(source), out var cuts);
                Assert.AreEqual(cuts.Count, SymmetrySplitShells.SplitWithParams(target, Shells(target), cuts));
                target.name = source.name;
                CollectionAssert.AreEqual(TransferMeshSnapshot.Capture(source), TransferMeshSnapshot.Capture(target));
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(target); }
        }
    }
}
