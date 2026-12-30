using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    public class ViewportTopologyTests
    {
        static readonly Vector3[] Cube = { new Vector3(-1,-1,-1), new Vector3(1,-1,-1), new Vector3(1,1,-1), new Vector3(-1,1,-1),
            new Vector3(-1,-1,1), new Vector3(1,-1,1), new Vector3(1,1,1), new Vector3(-1,1,1) };
        static readonly int[] CubeFaces = { 0,2,1,0,3,2, 4,5,6,4,6,7, 0,1,5,0,5,4, 3,7,6,3,6,2, 0,4,7,0,7,3, 1,2,6,1,6,5 };

        [TestCase(true, 0)]
        [TestCase(false, 1)]
        public void PositionWeldExcludesUvAndHardNormalSeams(bool closed, int holes)
        {
            var indices = closed ? CubeFaces : CubeFaces.Skip(6).ToArray();
            var positions = indices.Select(i => Cube[i]).ToArray();
            var before = (Vector3[])positions.Clone();
            var data = ViewportTopology.Build(positions, Enumerable.Range(0, positions.Length).ToArray(), CancellationToken.None);
            Assert.AreEqual(holes, data.rims.Length);
            if (!closed) { Assert.IsTrue(data.rims[0].closed); Assert.AreEqual(4, data.rims[0].edges.Length); Assert.AreEqual(8, data.rims[0].length); }
            CollectionAssert.AreEqual(before, positions, "Inspection must not weld the input in place.");
        }

        [Test]
        public void MultipleHolesRemainSeparateAndDegenerateFacesDoNotInventEdges()
        {
            var positions = Cube.Concat(Cube.Select(p => p + Vector3.right * 4)).ToArray();
            var open = CubeFaces.Skip(6).ToArray();
            var indices = open.Concat(open.Select(i => i + 8)).Concat(new[] { 0,0,1 }).ToArray();
            var data = ViewportTopology.Build(positions, indices, CancellationToken.None);
            Assert.AreEqual(2, data.rims.Length);
            Assert.IsTrue(data.rims.All(r => r.closed && r.edges.Length == 4));
        }

        [Test]
        public void BranchedBoundaryAndNonmanifoldEdgeAreReportedWithoutCancellingOtherHoles()
        {
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward, Vector3.down };
            var data = ViewportTopology.Build(positions, new[] { 0,1,2, 1,0,3, 0,1,4 }, CancellationToken.None);
            Assert.AreEqual(1, data.nonmanifoldEdges);
            Assert.AreEqual(1, data.rims.Length); Assert.IsFalse(data.rims[0].closed);
            StringAssert.Contains("branched", data.rims[0].Reason);
        }

        [Test]
        public void AQuadsDiagonalIsNoDefectOfATwoSidedQuadAndTheBorderWhereItsOtherHalfHasNoArea()
        {
            var positions = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1), Vector3.up };
            var halves = new[] { true, false, true, false };
            var both = ViewportTopology.Build(positions, new[] { 0,1,2, 0,2,3, 0,3,2, 0,2,1 }, CancellationToken.None, halves);
            Assert.AreEqual(0, both.nonmanifoldEdges, "the diagonals of the two sides lie on each other");
            Assert.AreEqual(4, both.edges.Count(e => e.uses == 2 && !e.diagonal), "the sides of the quad");
            // The second half is flat: the first one ends at the diagonal.
            positions[3] = new Vector3(.5f, .5f);
            var flat = ViewportTopology.Build(positions, new[] { 0,1,2, 0,2,3 }, CancellationToken.None, halves.Take(2).ToArray());
            Assert.AreEqual(3, flat.edges.Count(e => e.uses == 1 && !e.diagonal), "all three can be picked");
        }

        [UnityTest]
        public IEnumerator HoleSearchReadsUploadedMeshWithoutChangingReadWrite()
        {
            var mesh=new Mesh {vertices=Cube,triangles=CubeFaces.Skip(6).ToArray()};
            mesh.UploadMeshData(true);
            using var preview=new MeshTopologyPreview {ShowHoles=true};
            try {
                preview.Prepare(new[] {new MeshViewport3D.Item(mesh,Matrix4x4.identity)});
                double deadline=UnityEditor.EditorApplication.timeSinceStartup+10;
                while(preview.Data(mesh)==null && UnityEditor.EditorApplication.timeSinceStartup<deadline) yield return null;
                Assert.IsNotNull(preview.Data(mesh));Assert.AreEqual(1,preview.Data(mesh).rims.Length);
                Assert.IsFalse(mesh.isReadable);
            }
            finally {UnityEngine.Object.DestroyImmediate(mesh);}
        }

        [Test]
        public void ManyDisconnectedHolesCacheEveryBoundaryEdgeAndExcludeInteriorEdges()
        {
            var positions = Enumerable.Range(0, 200).SelectMany(i => new[] {
                new Vector3(i*3,0,0), new Vector3(i*3+1,0,0), new Vector3(i*3+1,1,0), new Vector3(i*3,1,0) }).ToArray();
            var triangles = Enumerable.Range(0, 200).SelectMany(i => new[] { i*4,i*4+1,i*4+2,i*4,i*4+2,i*4+3 }).ToArray();
            var data = ViewportTopology.Build(positions, triangles, CancellationToken.None);
            Assert.AreEqual(200, data.rims.Length);
            Assert.AreEqual(data.edges.Length, data.edgeToRim.Length);
            for (int i = 0; i < data.edges.Length; ++i)
            {
                if (data.edges[i].uses != 1) Assert.AreEqual(-1, data.edgeToRim[i]);
                else CollectionAssert.Contains(data.rims[data.edgeToRim[i]].edges, i);
            }
        }

        [UnityTest]
        public IEnumerator HoleSearchUploadsOnUpdateAndDisposesStaleMeshResults()
        {
            var mesh = new Mesh { vertices = Cube, triangles = CubeFaces.Skip(6).ToArray() };
            using var preview = new MeshTopologyPreview { ShowHoles = true };
            try {
                var items = new[] { new MeshViewport3D.Item(mesh, Matrix4x4.identity) };
                preview.Prepare(items);
                Assert.IsNull(preview.Data(mesh), "The GUI only schedules the snapshot.");
                double deadline = UnityEditor.EditorApplication.timeSinceStartup + 10;
                while (preview.Data(mesh) == null && UnityEditor.EditorApplication.timeSinceStartup < deadline) yield return null;
                Assert.AreEqual(1, preview.Data(mesh).rims.Length);
                preview.Clear(); Assert.IsNull(preview.Data(mesh));
                mesh.triangles = CubeFaces;
                preview.Prepare(items);
                while (preview.Data(mesh) == null && UnityEditor.EditorApplication.timeSinceStartup < deadline) yield return null;
                Assert.AreEqual(0, preview.Data(mesh).rims.Length);
                preview.Prepare(Array.Empty<MeshViewport3D.Item>());
                Assert.IsNull(preview.Data(mesh), "Switching models must release the old hole overlay.");
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [UnityTest]
        public IEnumerator HoleLabelsAreMadeOnceUntilTheSearchOrAMeshChanges()
        {
            var open = new Mesh { name = "Open", vertices = Cube, triangles = CubeFaces.Skip(6).ToArray() };
            var closed = new Mesh { name = "Closed", vertices = Cube, triangles = CubeFaces };
            using var preview = new MeshTopologyPreview { ShowHoles = true };
            var search = typeof(MeshTopologyPreview).GetField("search", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            try {
                // The open mesh stands twice: a boundary of each instance is a row of its own.
                var items = new[] { open, closed, open }.Select(mesh => new MeshViewport3D.Item(mesh, Matrix4x4.identity)).ToArray();
                Assert.AreEqual(1, preview.HoleLabels(items).Length, "nothing is found yet");
                preview.Prepare(items);
                double deadline = UnityEditor.EditorApplication.timeSinceStartup + 10;
                while ((preview.Data(open) == null || preview.Data(closed) == null) && UnityEditor.EditorApplication.timeSinceStartup < deadline) yield return null;

                var labels = preview.HoleLabels(items);
                CollectionAssert.AreEqual(new[] { "All 2 boundaries", "Open / #0 · 4 edges · loop", "Open / #0 · 4 edges · loop" }, labels.Select(l => l.text));
                Assert.AreSame(labels, preview.HoleLabels(items), "the row is drawn on every event");
                search.SetValue(preview, "branched");
                CollectionAssert.AreEqual(new[] { "All 0 boundaries" }, preview.HoleLabels(items).Select(l => l.text));
                search.SetValue(preview, "OPEN /");
                Assert.AreEqual(3, preview.HoleLabels(items).Length);
                Assert.AreEqual(2, preview.HoleLabels(items.Take(2).ToArray()).Length, "another set of objects is another list");
                VertexChannels.RaiseChanged(open);
                Assert.AreEqual(1, preview.HoleLabels(items).Length, "an edited mesh is searched again before its holes are listed");
            }
            finally { UnityEngine.Object.DestroyImmediate(open); UnityEngine.Object.DestroyImmediate(closed); }
        }

        [Test]
        public void ClosureSurfacePartsKeepOriginalColoursAndDoNotChangeSourceIndices()
        {
            var source = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward },
                triangles = new[] { 0,1,2, 0,2,3 }, colors = new[] { Color.gray, Color.gray, ViewportHighlight.Cap, ViewportHighlight.Cap } };
            Mesh patches = null;
            try {
                patches = RemeshPreview.ClosurePart(source, new List<int> { 0,2,3 }, "Patches");
                Assert.AreEqual(3, patches.vertexCount, "Cap-only view must not expose unused original vertices.");
                CollectionAssert.AreEqual(new[] { Vector3.zero,Vector3.up,Vector3.forward }, patches.vertices);
                CollectionAssert.AreEqual(new[] { Color.gray,ViewportHighlight.Cap,ViewportHighlight.Cap }, patches.colors);
                CollectionAssert.AreEqual(new[] { 0,1,2,0,2,3 }, source.triangles);
            }
            finally { if (patches) UnityEngine.Object.DestroyImmediate(patches); UnityEngine.Object.DestroyImmediate(source); }
        }

        // The arrows of the hole list: -1 is "all of them", from which the way back leads to the last hole.
        [TestCase(-1, 4, 3, 0)]
        [TestCase(0, 4, 3, 1)]
        [TestCase(2, 4, 1, 3)]
        [TestCase(3, 4, 2, 0)]
        [TestCase(-1, 1, 0, 0)]
        public void TheArrowsGoRoundTheHoles(int hole, int count, int before, int after)
        {
            Assert.AreEqual(before, MeshTopologyPreview.HoleBefore(hole, count));
            Assert.AreEqual(after, MeshTopologyPreview.HoleAfter(hole, count));
        }
    }
}
