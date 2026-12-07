// VariantExportPipelineTests.cs — Bake & Export Variants paints copies of the meshes,
// marked as a written colour channel, and never the scene or asset meshes.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class VariantExportPipelineTests
    {
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void DestroyOwned()
        {
            foreach (var o in owned) if (o != null) Object.DestroyImmediate(o);
            owned.Clear();
        }

        Mesh Quad(string name, Color color)
        {
            var mesh = new Mesh { name = name };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(1, 1, 0) };
            mesh.triangles = new[] { 0, 2, 1, 1, 2, 3 };
            mesh.colors32 = Enumerable.Repeat((Color32)color, 4).ToArray();
            owned.Add(mesh);
            return mesh;
        }

        MeshEntry Entry(string node, Mesh mesh)
        {
            var go = new GameObject(node);
            owned.Add(go);
            var filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            return new MeshEntry { renderer = go.AddComponent<MeshRenderer>(), meshFilter = filter, originalMesh = mesh, fbxMesh = mesh };
        }

        [Test]
        public void PaintedCopies_PaintCopiesMarkedAsWrittenColours()
        {
            var body = Quad("Body", Color.blue);
            var entry = Entry("Body", body);
            // A mesh made in memory is dirty from the start: only a new change counts.
            int dirtyCount = EditorUtility.GetDirtyCount(body);
            var meshes = new List<Mesh>();

            var copies = VariantExportPipeline.PaintedCopies(new[] { entry }, Color.red, meshes);
            owned.AddRange(meshes);

            var copy = copies.Single();
            Assert.AreSame(meshes.Single(), copy.originalMesh, "The painted mesh is the caller's to destroy.");
            Assert.AreNotSame(body, copy.originalMesh, "The entry's own mesh is never painted.");
            Assert.AreSame(body, copy.fbxMesh, "The copy still names the file's mesh.");
            Assert.AreEqual("Body", copy.originalMesh.name, "The save finds the file's mesh by name.");
            Assert.AreEqual(HideFlags.HideAndDontSave, copy.originalMesh.hideFlags);
            Assert.IsTrue((copy.writtenChannels & FbxExportIntent.VertexColors) != 0,
                "Without the mark a Read/Write-disabled import counts as unedited and nothing is written.");
            CollectionAssert.AreEqual(Enumerable.Repeat((Color32)Color.red, 4).ToArray(), copy.originalMesh.colors32);
            CollectionAssert.AreEqual(Enumerable.Repeat((Color32)Color.blue, 4).ToArray(), body.colors32, "The scene mesh keeps its colours.");
            Assert.AreEqual(dirtyCount, EditorUtility.GetDirtyCount(body), "The scene mesh is not changed.");
            Assert.AreEqual(FbxExportIntent.None, entry.writtenChannels, "The scene entry is left as it was.");
            Assert.AreSame(body, entry.originalMesh);
        }

        [Test]
        public void PaintedCopies_StartFromTheWorkingMesh()
        {
            var entry = Entry("Body", Quad("Body", Color.blue));
            var repacked = Quad("Body", Color.green);
            entry.repackedMesh = repacked;
            var meshes = new List<Mesh>();

            var copy = VariantExportPipeline.PaintedCopies(new[] { entry }, Color.red, meshes).Single();
            owned.AddRange(meshes);

            Assert.IsNull(copy.repackedMesh);
            Assert.IsNull(copy.transferredMesh);
            Assert.AreEqual(repacked.vertexCount, copy.originalMesh.vertexCount);
            CollectionAssert.AreEqual(Enumerable.Repeat((Color32)Color.green, 4).ToArray(), repacked.colors32);
        }

        [Test]
        public void PaintedCopies_LeaveOutCollisionExcludedAndEmptyEntries()
        {
            var collision = Entry("Body_COL", Quad("Body_COL", Color.blue));
            var excluded = Entry("Lid", Quad("Lid", Color.blue));
            excluded.include = false;
            var empty = Entry("Empty", new Mesh { name = "Empty" });
            owned.Add(empty.originalMesh);
            var noRenderer = new MeshEntry { originalMesh = Quad("Loose", Color.blue) };
            var meshes = new List<Mesh>();

            var copies = VariantExportPipeline.PaintedCopies(new[] { collision, excluded, empty, noRenderer, null }, Color.red, meshes);
            owned.AddRange(meshes);

            Assert.IsEmpty(copies);
            Assert.IsEmpty(meshes, "Nothing is copied for an entry that is left out.");
        }
    }
}
