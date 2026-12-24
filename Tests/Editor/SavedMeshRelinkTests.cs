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

        // The end of a save: in one call, or what follows the files in the steps of the save's job first.
        static void End(UvToolContext context, bool inSteps)
        {
            if (inSteps) UiJob.RunToEnd(context.Assets.FollowWrittenFilesSteps());
            context.Assets.EndSourceSaves();
        }

        [Test]
        public void ARendererKeepsItsMeshWhenAnotherMeshOfTheFileHasItsName([Values(false, true)] bool inSteps)
        {
            var (path, meshes) = MeshFile("Room", "Body", "Box", "Box");
            var context = ModelOf(meshes);
            var filters = meshes.Select(mesh => EntryOf(context, mesh).meshFilter).ToArray();
            context.Assets.BeginSourceSaves();
            context.Assets.NoteImports(path);
            // The reference of the last one went with the import; its mesh is in the file under the id it had.
            filters[2].sharedMesh = null;
            context.Assets.AfterSourceSave();
            End(context, inSteps);
            for (int i = 0; i < meshes.Length; i++) Assert.AreSame(meshes[i], filters[i].sharedMesh, $"mesh {i}, {meshes[i].name}");
        }

        [Test]
        public void ASaveOfSomeFilesLeavesTheFilesMeshesInTheSceneAndTheOtherWorkInTheEntries([Values(false, true)] bool inSteps)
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
            End(context, inSteps);

            Assert.AreSame(body2, body.fbxMesh, "The entry finds the mesh the import made.");
            Assert.AreSame(written[0], frame.meshFilter.sharedMesh);
            Assert.AreSame(body2, body.meshFilter.sharedMesh);
            Assert.AreSame(waiting[0], hinge.meshFilter.sharedMesh, "A working copy is not left in the scene.");
            Assert.AreSame(waiting[1], door.meshFilter.sharedMesh);
            CollectionAssert.AreEqual(new[] { frameCopy, bodyCopy, hingeCopy, doorCopy }, new[] { frame, body, hinge, door }.Select(entry => entry.originalMesh),
                "The work stays in the entries, to be saved again.");
        }

        // A model with a LODGroup, its first mesh worked on: the save of its file frees the copy and reads the model again, once.
        [Test]
        public void TheModelIsReadAgainOnceAfterTheLastFile([Values(false, true)] bool inSteps)
        {
            var (path, meshes) = MeshFile("Pair", "Body", "Lid");
            ModelOf(meshes);
            var root = owned.OfType<GameObject>().Last();
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, root.GetComponentsInChildren<Renderer>()) });
            var context = new UvToolContext();
            context.Refresh(group);
            var body = EntryOf(context, meshes[0]);
            var filter = body.meshFilter;
            filter.sharedMesh = WorkOn(body);
            int refreshed = 0, told = 0;
            context.BeforeRefresh += () => refreshed++;
            context.Assets.AfterWrite = () => told++;
            context.Assets.BeginSourceSaves();
            context.Assets.NoteImports(path);
            context.Assets.AfterSourceSave();
            Assert.AreEqual(0, refreshed, "Not before the last file.");
            End(context, inSteps);
            Assert.AreEqual(1, refreshed);
            Assert.AreEqual(1, told);
            Assert.AreSame(meshes[0], filter.sharedMesh, "The renderer shows the file's mesh.");
            Assert.AreSame(group, context.LodGroup);
            Assert.IsTrue(context.MeshEntries.All(entry => entry.originalMesh == entry.fbxMesh), "No working copy is left.");
            context.Assets.EndSourceSaves();
            Assert.AreEqual(1, refreshed, "A second end finds nothing to do.");
        }

        // An Undo makes an object asked already refer to a part, and the window, told first, stops the save there and then: the
        // reading has not heard of the change yet.
        [Test]
        public void AStopInsideAnUndoLeavesNoReferenceToAPartOfTheSplit()
        {
            var (path, meshes) = MeshFile("Crate", "Crate_Wood");
            var made = new GameObject("Crate");
            var node = new GameObject("Crate_Wood", typeof(MeshFilter), typeof(MeshRenderer));
            node.transform.SetParent(made.transform);
            node.GetComponent<MeshFilter>().sharedMesh = meshes[0];
            var prefab = PrefabUtility.SaveAsPrefabAsset(made, folder + "/Crate.prefab");
            Object.DestroyImmediate(made);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab); owned.Add(instance);
            var imported = instance.transform.Find("Crate_Wood").GetComponent<MeshRenderer>();
            var part = new GameObject("Crate_Wood", typeof(MeshFilter), typeof(MeshRenderer));
            part.transform.SetParent(instance.transform);
            var partMesh = Triangle("Crate_Wood", 1); owned.Add(partMesh);
            part.GetComponent<MeshFilter>().sharedMesh = partMesh;
            MeshSplitRecords.Add(new MeshSplitRecords.Record { part = partMesh, fbxPath = path, name = "Crate_Wood" });
            var user = new GameObject("User").AddComponent<LODGroup>(); owned.Add(user.gameObject);
            user.SetLODs(new[] { new LOD(.5f, new Renderer[0]) });
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(user, "Show the part");
            user.SetLODs(new[] { new LOD(.5f, new Renderer[] { part.GetComponent<MeshRenderer>() }) });
            Undo.PerformUndo();
            Assert.IsEmpty(user.GetLODs()[0].renderers);
            var context = new UvToolContext();
            context.RefreshStandaloneHierarchy(instance);
            context.Assets.BeginSourceSaves();
            context.Assets.AfterSourceSave(splitFile: path);

            using var follow = context.Assets.FollowWrittenFilesSteps();
            void Stop()
            {
                context.Assets.StopSave();
                while (follow.MoveNext()) { /* as the stop of a job past its files does */ }
            }
            Undo.undoRedoPerformed += Stop;
            try
            {
                for (int i = 0; i < 4; i++) Assert.IsTrue(follow.MoveNext(), "The scenes are still being read.");
                Undo.PerformRedo();
            }
            finally { Undo.undoRedoPerformed -= Stop; }
            context.Assets.EndSourceSaves();

            Assert.IsTrue(part == null, "The part gave its place to the node of the file.");
            Assert.AreSame(imported, user.GetLODs()[0].renderers.Single());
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
