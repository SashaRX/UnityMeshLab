using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// What the scene and the entries hold after a save of the model's files. The files are .asset files with several
    /// meshes: what follows a write needs their paths, names and local ids alone.
    /// </summary>
    public sealed class SavedMeshRelinkTests
    {
        string folder;
        readonly List<Object> owned = new List<Object>();

        [SetUp]
        public void MakeFolder()
        {
            folder = "Assets/__MeshLabSavedMeshRelink_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
        }

        [TearDown]
        public void Cleanup()
        {
            foreach (var item in owned) if (item != null && !EditorUtility.IsPersistent(item)) Object.DestroyImmediate(item);
            owned.Clear();
            AssetDatabase.DeleteAsset(folder);
        }

        static Mesh Triangle(string name, float size)
        {
            var mesh = new Mesh { name = name, vertices = new[] { Vector3.zero, Vector3.right * size, Vector3.up * size }, triangles = new[] { 0, 1, 2 } };
            mesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.up };
            return mesh;
        }

        (string path, Mesh[] meshes) MeshFile(string file, params string[] names)
        {
            string path = folder + "/" + file + ".asset";
            var meshes = names.Select((name, i) => Triangle(name, i + 1)).ToArray();
            AssetDatabase.CreateAsset(meshes[0], path);
            foreach (var mesh in meshes.Skip(1)) AssetDatabase.AddObjectToAsset(mesh, path);
            AssetDatabase.SaveAssetIfDirty(meshes[0]);
            return (path, meshes);
        }

        UvToolContext ModelOf(IEnumerable<Mesh> meshes)
        {
            var root = new GameObject("Model"); owned.Add(root);
            foreach (var mesh in meshes)
            {
                var node = new GameObject(mesh.name);
                node.transform.SetParent(root.transform);
                node.AddComponent<MeshFilter>().sharedMesh = mesh;
                node.AddComponent<MeshRenderer>();
            }
            var context = new UvToolContext();
            context.RefreshStandaloneHierarchy(root);
            return context;
        }

        static MeshEntry EntryOf(UvToolContext context, Mesh mesh) => context.MeshEntries.Single(entry => entry.fbxMesh == mesh);

        // A working copy as the pipeline makes one: in the entry, the renderer still showing the file's mesh.
        Mesh WorkOn(MeshEntry entry)
        {
            var copy = Object.Instantiate(entry.fbxMesh); owned.Add(copy);
            copy.name = entry.fbxMesh.name + "_wc";
            entry.originalMesh = copy;
            return copy;
        }

        // The import of a written file that makes its mesh anew: the renderers that showed it show nothing.
        static Mesh Recreate(Mesh mesh)
        {
            string path = AssetDatabase.GetAssetPath(mesh);
            var fresh = Triangle(mesh.name, 9);
            AssetDatabase.AddObjectToAsset(fresh, path);
            Object.DestroyImmediate(mesh, true);
            return fresh;
        }

        [Test]
        public void ARendererKeepsItsMeshWhenAnotherMeshOfTheFileHasItsName()
        {
            var (path, meshes) = MeshFile("Room", "Body", "Box", "Box");
            var context = ModelOf(meshes);
            var filters = meshes.Select(mesh => EntryOf(context, mesh).meshFilter).ToArray();
            context.Assets.BeginSourceSaves();
            context.Assets.NoteImports(path);
            // The reference of the last one went with the import; its mesh is in the file under the id it had.
            filters[2].sharedMesh = null;
            context.Assets.AfterSourceSave();
            context.Assets.EndSourceSaves();
            for (int i = 0; i < meshes.Length; i++) Assert.AreSame(meshes[i], filters[i].sharedMesh, $"mesh {i}, {meshes[i].name}");
        }

        [Test]
        public void ASaveOfSomeFilesLeavesTheFilesMeshesInTheSceneAndTheOtherWorkInTheEntries()
        {
            var (first, written) = MeshFile("First", "Frame", "Body");
            var (_, waiting) = MeshFile("Second", "Hinge", "Door");
            var context = ModelOf(written.Concat(waiting));
            MeshEntry frame = EntryOf(context, written[0]), body = EntryOf(context, written[1]), hinge = EntryOf(context, waiting[0]), door = EntryOf(context, waiting[1]);
            Mesh frameCopy = WorkOn(frame), bodyCopy = WorkOn(body), hingeCopy = WorkOn(hinge), doorCopy = WorkOn(door);
            hinge.meshFilter.sharedMesh = hingeCopy;
            context.Assets.BeginSourceSaves();
            context.Assets.NoteImports(first);
            context.Assets.MarkUnsaved(new List<(MeshEntry entry, Mesh resultMesh)> { (hinge, hingeCopy), (door, doorCopy) });
            var body2 = Recreate(written[1]);
            context.Assets.AfterSourceSave();
            context.Assets.EndSourceSaves();

            Assert.AreSame(body2, body.fbxMesh, "The entry finds the mesh the import made.");
            Assert.AreSame(written[0], frame.meshFilter.sharedMesh);
            Assert.AreSame(body2, body.meshFilter.sharedMesh);
            Assert.AreSame(waiting[0], hinge.meshFilter.sharedMesh, "A working copy is not left in the scene.");
            Assert.AreSame(waiting[1], door.meshFilter.sharedMesh);
            CollectionAssert.AreEqual(new[] { frameCopy, bodyCopy, hingeCopy, doorCopy }, new[] { frame, body, hinge, door }.Select(entry => entry.originalMesh),
                "The work stays in the entries, to be saved again.");
        }

        [Test]
        public void AMeshIsFoundByItsIdThenByANameOnlyItHas()
        {
            var (path, meshes) = MeshFile("Body", "Body", "Box", "Box");
            var found = new ImportedMeshes();
            foreach (var mesh in meshes)
            {
                Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string _, out long id));
                Assert.AreSame(mesh, found.Find(path, id, "another name"));
            }
            Assert.AreSame(meshes[0], found.Find(path, 0, "Body"));
            Assert.IsNull(found.Find(path, 0, "Box"), "Two meshes have the name: it tells neither.");
            Assert.IsNull(found.Find(path, 0, "Door"));
            Assert.IsNull(found.Find(null, 0, "Body"));
        }
    }
}
