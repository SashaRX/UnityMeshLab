using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>Max Hulls smaller than the part groups joins the nearest groups, never fails.</summary>
    public class CollisionHullBudgetTests
    {
        // Three boxes close together on the left, two on the right: the nearest pairs
        // join first, so a budget of two leaves exactly those two clusters.
        static readonly float[] BoxX = { 0f, 1.5f, 3f, 20f, 21.5f };
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var obj in owned) if (obj) Object.DestroyImmediate(obj);
            owned.Clear();
        }

        static void AddBox(List<Vector3> positions, List<int> indices, Vector3 center, Vector3 size)
        {
            int o = positions.Count;
            var h = size * .5f;
            for (int i = 0; i < 8; i++)
                positions.Add(center + new Vector3((i & 1) == 0 ? -h.x : h.x, (i & 2) == 0 ? -h.y : h.y, (i & 4) == 0 ? -h.z : h.z));
            int[] faces = { 0,2,1, 1,2,3, 4,5,6, 5,7,6, 0,1,4, 1,5,4, 2,6,3, 3,6,7, 0,4,2, 2,4,6, 1,3,5, 3,7,5 };
            foreach (int f in faces) indices.Add(o + f);
        }

        static void FiveBoxes(out Vector3[] positions, out int[] indices)
        {
            var p = new List<Vector3>();
            var t = new List<int>();
            foreach (float x in BoxX) AddBox(p, t, new Vector3(x, 0, 0), Vector3.one);
            positions = p.ToArray();
            indices = t.ToArray();
        }

        Mesh FiveBoxMesh()
        {
            FiveBoxes(out var positions, out var indices);
            var mesh = new Mesh { name = "FiveBoxes" };
            mesh.SetVertices(positions);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();
            owned.Add(mesh);
            return mesh;
        }

        [Test]
        public void BudgetOfOneJoinsEveryGroup()
        {
            FiveBoxes(out var positions, out var indices);
            var parts = CollisionPartGrouper.Group(positions, indices, 0, 50);
            Assert.AreEqual(5, parts.Count);
            var joined = CollisionPartGrouper.MergeToBudget(parts, 1, out int merged);
            Assert.AreEqual(1, joined.Count);
            Assert.AreEqual(4, merged);
            Assert.AreEqual(indices.Length, joined[0].indices.Count);
            Assert.AreEqual(5, joined[0].Elements.Count());
        }

        [Test]
        public void BudgetOfTwoJoinsTheNearestGroups()
        {
            FiveBoxes(out var positions, out var indices);
            var joined = CollisionPartGrouper.MergeToBudget(CollisionPartGrouper.Group(positions, indices, 0, 50), 2, out int merged);
            Assert.AreEqual(2, joined.Count);
            Assert.AreEqual(3, merged);
            Assert.AreEqual(3, joined[0].Elements.Count());
            Assert.AreEqual(2, joined[1].Elements.Count());
            Assert.Less(joined[0].bounds.max.x, 4f);
            Assert.Greater(joined[1].bounds.min.x, 19f);
        }

        [Test]
        public void GroupsJoinedByProximityKeepTheirBoundsForTheBudget()
        {
            FiveBoxes(out var positions, out var indices);
            // A gap that joins nothing still returns new groups; each must carry its bounds.
            var parts = CollisionPartGrouper.Group(positions, indices, .001f, 50);
            Assert.AreEqual(5, parts.Count);
            for (int i = 0; i < parts.Count; i++)
                Assert.AreEqual(BoxX[i], parts[i].bounds.center.x, 1e-4f);
            var joined = CollisionPartGrouper.MergeToBudget(parts, 2, out _);
            Assert.AreEqual(3, joined[0].Elements.Count());
            Assert.Less(joined[0].bounds.max.x, 4f);
            Assert.Greater(joined[1].bounds.min.x, 19f);
        }

        [Test]
        public void BudgetAtOrAboveTheGroupCountChangesNothing()
        {
            FiveBoxes(out var positions, out var indices);
            var parts = CollisionPartGrouper.Group(positions, indices, 0, 50);
            Assert.AreSame(parts, CollisionPartGrouper.MergeToBudget(parts, 5, out int merged));
            Assert.AreEqual(0, merged);
        }

        [Test]
        public void ManyGroupsAreJoinedInRunsThenToTheBudget()
        {
            var positions = new List<Vector3>();
            var indices = new List<int>();
            int count = CollisionPartGrouper.MaxPairwiseParts + 500;
            for (int i = 0; i < count; i++)
            {
                int o = positions.Count;
                positions.Add(new Vector3(i * 2, 0, 0));
                positions.Add(new Vector3(i * 2 + 1, 0, 0));
                positions.Add(new Vector3(i * 2, 1, 0));
                indices.AddRange(new[] { o, o + 1, o + 2 });
            }
            var parts = CollisionPartGrouper.Group(positions.ToArray(), indices.ToArray(), 0, 50);
            Assert.AreEqual(count, parts.Count);
            var joined = CollisionPartGrouper.MergeToBudget(parts, 4, out int merged);
            Assert.AreEqual(4, joined.Count);
            Assert.AreEqual(count - 4, merged);
            Assert.AreEqual(indices.Count, joined.Sum(p => p.indices.Count));
        }

        // Faces an export or a merge leaves behind: two corners at one place, all three, three on a line aslant to the axes,
        // away from the boxes or with an edge of the first box.
        static readonly Vector3[][] Leftovers =
        {
            new[] { new Vector3(8, 1, 0), new Vector3(8, 1, 0), new Vector3(9, 3, 1) },
            new[] { new Vector3(8, 1, 0), new Vector3(8, 1, 0), new Vector3(8, 1, 0) },
            new[] { new Vector3(8, .1f, .3f), new Vector3(8.7f, .8f, 1.7f), new Vector3(9.4f, 1.5f, 3.1f) },
            new[] { new Vector3(-.5f, -.5f, -.5f), new Vector3(-.5f, -.5f, -.5f), new Vector3(.5f, -.5f, -.5f) },
        };

        static void WithLeftover(int leftover, ref Vector3[] positions, ref int[] indices)
        {
            int start = positions.Length;
            positions = positions.Concat(Leftovers[leftover]).ToArray();
            indices = indices.Concat(new[] { start, start + 1, start + 2 }).ToArray();
        }

        [Test]
        public void AFaceWithoutAreaIsNoPart([Values(0, 1, 2, 3)] int leftover)
        {
            FiveBoxes(out var positions, out var indices);
            var clean = CollisionPartGrouper.Group(positions, indices, .001f, 50);
            WithLeftover(leftover, ref positions, ref indices);
            var parts = CollisionPartGrouper.Group(positions, indices, .001f, 50);
            Assert.AreEqual(clean.Count, parts.Count);
            for (int i = 0; i < clean.Count; i++)
            {
                CollectionAssert.AreEqual(clean[i].indices, parts[i].indices);
                CollectionAssert.AreEqual(clean[i].points, parts[i].points);
            }
        }

        [Test]
        public void AFaceWithoutAreaTakesNoColliderFromTheModel([Values(0, 1, 2, 3)] int leftover, [Values(true, false)] bool simpleShapes)
        {
            var settings = simpleShapes ? CollisionMeshBuilder.ConvexDecompSettings.Structural : CollisionMeshBuilder.ConvexDecompSettings.CoarseParts;
            settings.resolution = 10000;
            FiveBoxes(out var positions, out var indices);
            var clean = CollisionMeshBuilder.Decompose("FiveBoxes", positions, indices, settings);
            Assert.IsTrue(clean.ok, clean.error);
            WithLeftover(leftover, ref positions, ref indices);
            var result = CollisionMeshBuilder.Decompose("FiveBoxes", positions, indices, settings);
            Assert.IsTrue(result.ok, result.error);
            Assert.AreEqual(clean.partGroupCount, result.partGroupCount);
            Assert.AreEqual(clean.pieces.Count, result.pieces.Count);
            for (int h = 0; h < clean.pieces.Count; h++) CollectionAssert.AreEqual(clean.pieces[h].positions, result.pieces[h].positions);
        }

        [Test]
        public void AMeshOfFacesWithoutAreaIsSaidToHaveNone()
        {
            var result = CollisionMeshBuilder.Decompose("Line", Leftovers[2], new[] { 0, 1, 2 }, CollisionMeshBuilder.ConvexDecompSettings.Structural);
            Assert.IsFalse(result.ok);
            StringAssert.Contains("no faces with area", result.error);
        }

        [Test]
        public void MaxHullsOneBuildsOneHullForTheWholeModel()
        {
            var settings = CollisionMeshBuilder.ConvexDecompSettings.CoarseParts;
            settings.maxHulls = 1;
            settings.resolution = 10000;
            var result = CollisionMeshBuilder.BuildConvexDecomposition(FiveBoxMesh(), settings);
            owned.AddRange(result.hulls);
            Assert.IsTrue(result.ok, result.error);
            Assert.AreEqual(5, result.partGroupCount);
            Assert.AreEqual(4, result.mergedPartGroups);
            Assert.AreEqual(1, result.hulls.Count);
            var bounds = result.hulls[0].bounds;
            Assert.Less(bounds.min.x, -.4f);
            Assert.Greater(bounds.max.x, 21.9f);
            Assert.LessOrEqual(result.hulls[0].triangles.Length / 3, CollisionMeshBuilder.MaxConvexTriangles);
        }

        [Test]
        public void MaxHullsTwoBuildsOneHullPerNearestCluster()
        {
            var settings = CollisionMeshBuilder.ConvexDecompSettings.CoarseParts;
            settings.maxHulls = 2;
            settings.resolution = 10000;
            var result = CollisionMeshBuilder.BuildConvexDecomposition(FiveBoxMesh(), settings);
            owned.AddRange(result.hulls);
            Assert.IsTrue(result.ok, result.error);
            Assert.AreEqual(3, result.mergedPartGroups);
            Assert.AreEqual(2, result.hulls.Count);
            var left = result.hulls.Single(h => h.bounds.max.x < 4f).bounds;
            var right = result.hulls.Single(h => h.bounds.min.x > 19f).bounds;
            Assert.Greater(left.max.x, 3.4f);
            Assert.Less(right.max.x, 22.1f);
        }

        [Test]
        public void JoiningIsDeterministic()
        {
            var settings = CollisionMeshBuilder.ConvexDecompSettings.CoarseParts;
            settings.maxHulls = 2;
            settings.resolution = 10000;
            var first = CollisionMeshBuilder.BuildConvexDecomposition(FiveBoxMesh(), settings);
            owned.AddRange(first.hulls);
            var second = CollisionMeshBuilder.BuildConvexDecomposition(FiveBoxMesh(), settings);
            owned.AddRange(second.hulls);
            Assert.AreEqual(first.hulls.Count, second.hulls.Count);
            for (int h = 0; h < first.hulls.Count; h++)
            {
                CollectionAssert.AreEqual(first.hulls[h].vertices, second.hulls[h].vertices);
                CollectionAssert.AreEqual(first.hulls[h].triangles, second.hulls[h].triangles);
            }
        }
    
        [Test]
        public void TheDecompositionRunsOnAWorkerWithTheSameHulls()
        {
            // The Collision tab decomposes on a worker over plain arrays and makes the meshes afterwards: the hulls are
            // those of the main-thread entry point, and the worker touches no Unity object (it would throw there).
            var settings = CollisionMeshBuilder.ConvexDecompSettings.CoarseParts;
            settings.maxHulls = 2;
            settings.resolution = 10000;
            var onMain = CollisionMeshBuilder.BuildConvexDecomposition(FiveBoxMesh(), settings);
            owned.AddRange(onMain.hulls);
            FiveBoxes(out var positions, out var indices);
            var onWorker = System.Threading.Tasks.Task.Run(() => CollisionMeshBuilder.Decompose("FiveBoxes", positions, indices, settings)).Result;
            Assert.IsTrue(onWorker.ok, onWorker.error);
            Assert.IsNull(onWorker.hulls, "No mesh is made on the worker");
            CollisionMeshBuilder.Materialize(ref onWorker);
            owned.AddRange(onWorker.hulls);
            Assert.IsNull(onWorker.pieces);
            Assert.AreEqual(onMain.hulls.Count, onWorker.hulls.Count);
            for (int h = 0; h < onMain.hulls.Count; h++)
            {
                Assert.AreEqual(onMain.hulls[h].name, onWorker.hulls[h].name);
                CollectionAssert.AreEqual(onMain.hulls[h].vertices, onWorker.hulls[h].vertices);
                CollectionAssert.AreEqual(onMain.hulls[h].triangles, onWorker.hulls[h].triangles);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ACancelStopsADecompositionBeforeItsNextNativeRun(bool grouped)
        {
            var settings = grouped ? CollisionMeshBuilder.ConvexDecompSettings.CoarseParts : CollisionMeshBuilder.ConvexDecompSettings.Default;
            FiveBoxes(out var positions, out var indices);
            using var cancel = new System.Threading.CancellationTokenSource();
            cancel.Cancel();
            Assert.Throws<System.OperationCanceledException>(() => CollisionMeshBuilder.Decompose("FiveBoxes", positions, indices, settings, cancel.Token));
        }
    }
}
