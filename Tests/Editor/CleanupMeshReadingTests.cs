using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // The mesh checks copy the meshes in batches, count each mesh once on a worker and file what they found under every
    // object that draws it.
    public sealed class CleanupMeshReadingTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static readonly Type CheckType = typeof(CleanupTool).GetNestedType("MeshCheck", BindingFlags.NonPublic);
        readonly List<Object> owned = new List<Object>();
        CleanupTool tool;

        static object Get(object target, string field) => target.GetType().GetField(field, Private).GetValue(target);
        object Call(string method, params object[] args) => typeof(CleanupTool).GetMethod(method, Private).Invoke(tool, args);
        static object Check(string row) => Enum.Parse(CheckType, row);
        IList Found(string list) => (IList)Get(Get(tool, "meshReport"), list);
        IList Defects(string row) => (IList)Call("Defects", Check(row));
        static int[] Counts(IList found) => found.Cast<object>().Select(item => (int)Get(item, "count")).ToArray();

        [TearDown]
        public void TearDown()
        {
            tool?.OnDeactivate();
            foreach (var item in owned) if (item) Object.DestroyImmediate(item);
            owned.Clear();
        }

        MeshEntry[] Open(params Mesh[] meshes)
        {
            var context = new UvToolContext { StandaloneMesh = true };
            foreach (var mesh in meshes)
            {
                var go = new GameObject("CleanupReadingFixture");
                owned.Add(go);
                owned.Add(mesh);
                var filter = go.AddComponent<MeshFilter>();
                filter.sharedMesh = mesh;
                context.MeshEntries.Add(new MeshEntry { renderer = go.AddComponent<MeshRenderer>(), meshFilter = filter,
                    originalMesh = mesh, fbxMesh = mesh, lodIndex = 0 });
            }
            tool = new CleanupTool();
            tool.OnActivate(context, null);
            return context.MeshEntries.ToArray();
        }

        // One triangle drawn over and over, and so many vertices no face uses.
        static Mesh Repeated(string name, int triangles, int unused)
        {
            var vertices = Enumerable.Range(0, 3 + unused).Select(i => new Vector3(i % 2, i / 2, 0)).ToArray();
            return new Mesh
            {
                name = name, vertices = vertices, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32,
                triangles = Enumerable.Range(0, triangles * 3).Select(i => i % 3).ToArray(),
            };
        }

        [Test]
        public void AModelOverABatchIsReadToTheEndInTheOrderOfItsObjects()
        {
            // The first mesh fills a batch by itself; it stands behind a third object too, in a later batch.
            var dense = Repeated("Dense", 80000, 1);
            var entries = Open(dense, Repeated("Two", 1, 2), dense, Repeated("Three", 1, 3));

            Call("RunMeshRow", Check("Unused"), false);

            var found = Found("unusedVertEntries");
            CollectionAssert.AreEqual(new[] { 1, 2, 1, 3 }, Counts(found));
            CollectionAssert.AreEqual(entries, found.Cast<object>().Select(item => Get(item, "entry")).ToArray());
            Assert.AreEqual("Checked", Call("StateOf", Check("Unused")).ToString());
        }

        // Faces of a triangle, a copy of it and one without area; a quad flat on one half; a line over a vertex no face has;
        // and a vertex nothing uses. UV0 empty, UV1 collapsed, a NaN in UV2.
        static Mesh WithEveryFinding()
        {
            var positions = new[]
            {
                new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(2, 0, 0),
                new Vector3(5, 0, 0), new Vector3(6, 0, 0), new Vector3(7, 0, 0), new Vector3(6, 1, 0),
                new Vector3(9, 0, 0), new Vector3(9, 9, 9),
            };
            var mesh = new Mesh { name = "EveryFinding", vertices = positions, subMeshCount = 3 };
            mesh.SetIndices(new[] { 0, 1, 2, 1, 2, 0, 0, 1, 3 }, MeshTopology.Triangles, 0);
            mesh.SetIndices(new[] { 4, 5, 6, 7 }, MeshTopology.Quads, 1);
            mesh.SetIndices(new[] { 0, 8 }, MeshTopology.Lines, 2);
            var normals = Enumerable.Repeat(Vector3.forward, positions.Length).ToArray();
            normals[2] = Vector3.forward * 2;
            mesh.normals = normals;
            mesh.colors = new Color[positions.Length];
            mesh.SetUVs(0, new List<Vector2>(new Vector2[positions.Length]));
            mesh.SetUVs(1, Enumerable.Repeat(Vector2.one, positions.Length).ToList());
            mesh.SetUVs(2, positions.Select((p, i) => new Vector2(i == 3 ? float.NaN : p.x, p.y)).ToList());
            return mesh;
        }

        [Test]
        public void EveryObjectOnAMeshHasItsFindings()
        {
            var mesh = WithEveryFinding();
            Open(mesh, mesh);

            Call("ScanMesh");

            CollectionAssert.AreEqual(new[] { 2, 2 }, Counts(Found("degenerateEntries")), "a triangle, and the flat half of the quad");
            CollectionAssert.AreEqual(new[] { 1, 1 }, Counts(Found("duplicateEntries")));
            CollectionAssert.AreEqual(new[] { 1, 1 }, Counts(Found("unusedVertEntries")), "the line's own vertex is used");
            CollectionAssert.AreEqual(new[] { 1, 1 }, Counts(Defects("NonFinite")));
            CollectionAssert.AreEqual(new[] { 1, 1 }, Counts(Defects("Normals")));
            var empty = Found("emptyUvEntries");
            Assert.AreEqual(2, empty.Count);
            foreach (var item in empty)
            {
                CollectionAssert.AreEqual(new[] { 0 }, (List<int>)Get(item, "channels"));
                Assert.IsTrue((bool)Get(item, "hasZeroColors"));
            }
            foreach (var item in Defects("UvArea"))
                Assert.AreEqual("UV0 3, UV1 3", Get(item, "detail"), "the faces with area, collapsed in both layouts");
            Assert.AreEqual(2, Defects("UvArea").Count);
            Assert.AreEqual(2, Defects("Edges").Count);
        }

        [Test]
        public void ARunStoppedWhileItsMeshesAreCountedLeavesTheRowUnchecked()
        {
            Open(Repeated("Dense", 80000, 1));
            var steps = (IEnumerator<float>)Call("MeshRowSteps", Check("Unused"), false);
            Assert.IsTrue(steps.MoveNext(), "the mesh is copied");
            steps.Dispose();

            Assert.AreEqual("NotChecked", Call("StateOf", Check("Unused")).ToString());
            Call("RunMeshRow", Check("Unused"), false);
            CollectionAssert.AreEqual(new[] { 1 }, Counts(Found("unusedVertEntries")), "the next run reads it anew");
        }
    }
}
