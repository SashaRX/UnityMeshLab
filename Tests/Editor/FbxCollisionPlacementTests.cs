// FbxCollisionPlacementTests.cs — a collision node's offset from the model root baked into
// its mesh in the FBX: the node sits at the root's placement afterwards and its surface stays
// where it was; the path lookup and the surface comparison the check after the bake uses.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public class FbxCollisionPlacementTests
    {
        readonly List<Object> owned = new List<Object>();
        readonly List<string> assets = new List<string>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
            foreach (var path in assets) AssetDatabase.DeleteAsset(path);
            assets.Clear();
        }

        Mesh Box(string name)
        {
            var mesh = new Mesh { name = name };
            var corners = Enumerable.Range(0, 8).Select(i => new Vector3(i & 1, (i >> 1) & 1, (i >> 2) & 1) * .5f).ToArray();
            mesh.vertices = corners;
            mesh.triangles = new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
            mesh.RecalculateNormals();
            owned.Add(mesh);
            return mesh;
        }

        [Test]
        public void Find_ReadsTheRelativePathBack()
        {
            var root = new GameObject("Bench"); owned.Add(root);
            var a = new GameObject("Seat"); a.transform.SetParent(root.transform);
            var b = new GameObject("Seat"); b.transform.SetParent(root.transform);
            var c = new GameObject("Seat COL"); c.transform.SetParent(b.transform);
            foreach (var node in new[] { root.transform, a.transform, b.transform, c.transform })
                Assert.AreSame(node, CollisionHierarchyAnalyzer.Find(root.transform, CollisionHierarchyAnalyzer.RelativePath(root.transform, node)));
            Assert.IsNull(CollisionHierarchyAnalyzer.Find(root.transform, "Seat[2]"));
            Assert.IsNull(CollisionHierarchyAnalyzer.Find(root.transform, "Back[0]"));
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        [Test]
        public void SurfaceDifference_TellsAMovedSurfaceFromAResplitOne()
        {
            var box = Box("Box");
            var resplit = Object.Instantiate(box); owned.Add(resplit);
            resplit.triangles = resplit.triangles.Reverse().ToArray();
            Assert.IsNull(FbxCollisionPlacement.SurfaceDifference(resplit, box), "the same surface, faces in another order");
            var moved = Object.Instantiate(box); owned.Add(moved);
            moved.vertices = moved.vertices.Select(v => v + new Vector3(.01f, 0, 0)).ToArray();
            StringAssert.Contains("its surface moved by up to", FbxCollisionPlacement.SurfaceDifference(moved, box));
        }

        // The fixture model, exported to a new FBX: Seat at the root, Seat_COL moved and turned
        // off the root's placement, and a render node Chair_COLOR off it too.
        string ExportOffsetBench()
        {
            var root = new GameObject("Bench"); owned.Add(root);
            var seat = new GameObject("Seat"); seat.transform.SetParent(root.transform, false);
            seat.AddComponent<MeshFilter>().sharedMesh = Box("Seat"); seat.AddComponent<MeshRenderer>();
            var col = new GameObject("Seat_COL"); col.transform.SetParent(root.transform, false);
            col.transform.localPosition = new Vector3(.392f, 0, .002f);
            col.transform.localRotation = Quaternion.Euler(0, 30, 0);
            col.AddComponent<MeshFilter>().sharedMesh = Box("Seat_COL"); col.AddComponent<MeshRenderer>();
            // "_COLOR" is no collision name: an offset render node named so is left as it is.
            var colour = new GameObject("Chair_COLOR"); colour.transform.SetParent(root.transform, false);
            colour.transform.localPosition = new Vector3(0, .5f, 0);
            colour.AddComponent<MeshFilter>().sharedMesh = Box("Chair_COLOR"); colour.AddComponent<MeshRenderer>();

            if (!AssetDatabase.IsValidFolder("Assets/UnityMeshLab")) AssetDatabase.CreateFolder("Assets", "UnityMeshLab");
            string fbxPath = "Assets/UnityMeshLab/CollisionOffset-" + Guid.NewGuid().ToString("N") + ".fbx";
            assets.Add(fbxPath); assets.Add(SidecarStore.PathFor(fbxPath));
            FbxExport.Write(fbxPath, root);
            AssetDatabase.ImportAsset(fbxPath, ImportAssetOptions.ForceSynchronousImport);
            return fbxPath;
        }

        [Test]
        public void BakeOffsets_PutsAnOffsetCollisionNodeAtTheRootsPlacement()
        {
            string fbxPath = ExportOffsetBench();
            var before = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            var importedCol = before.GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat_COL");
            Assert.IsNotNull(LodHierarchy.OffsetFromRoot(before.transform, importedCol.transform), "the fixture's collision node is offset");
            var toRoot = before.transform.worldToLocalMatrix * importedCol.transform.localToWorldMatrix;
            var expected = MeshAccess.ReadableCopy(importedCol.sharedMesh); owned.Add(expected);
            expected.vertices = expected.vertices.Select(v => toRoot.MultiplyPoint3x4(v)).ToArray();
            // An unpacked copy in the scene keeps its own transforms: it is moved to keep its collision in place.
            var copy = (GameObject)Object.Instantiate(before); owned.Add(copy);
            copy.transform.position = new Vector3(3, 0, -2);
            var copyCol = copy.GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat_COL");
            var copyWorld = MeshAccess.ReadableCopy(copyCol.sharedMesh); owned.Add(copyWorld);
            copyWorld.vertices = copyWorld.vertices.Select(v => copyCol.transform.localToWorldMatrix.MultiplyPoint3x4(v)).ToArray();

            Assert.IsTrue(FbxCollisionPlacement.BakeOffsets(fbxPath));

            var after = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            var baked = after.GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat_COL");
            Assert.IsNull(LodHierarchy.OffsetFromRoot(after.transform, baked.transform), "the node sits at the root's placement");
            var bakedMesh = MeshAccess.ReadableCopy(baked.sharedMesh); owned.Add(bakedMesh);
            Assert.IsNull(FbxCollisionPlacement.SurfaceDifference(bakedMesh, expected), "its surface stays where it was");
            Assert.IsNotNull(LodHierarchy.OffsetFromRoot(after.transform, after.GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Chair_COLOR").transform),
                "a render node named _COLOR is not baked");

            Assert.IsNull(LodHierarchy.OffsetFromRoot(copy.transform, copyCol.transform), "the scene copy's node takes the root's placement");
            var copyAfter = MeshAccess.ReadableCopy(copyCol.sharedMesh); owned.Add(copyAfter);
            copyAfter.vertices = copyAfter.vertices.Select(v => copyCol.transform.localToWorldMatrix.MultiplyPoint3x4(v)).ToArray();
            Assert.IsNull(FbxCollisionPlacement.SurfaceDifference(copyAfter, copyWorld), "and its collision stays where it was in the world");
            Assert.IsFalse(FbxCollisionPlacement.BakeOffsets(fbxPath), "nothing is left to bake");
        }

        [Test]
        public void BakeOffsets_RefusesAColliderAwayFromItsNodeAndAlignsOneOnTheRoot()
        {
            string fbxPath = ExportOffsetBench();
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            var colMesh = model.GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat_COL").sharedMesh;

            // A collider elsewhere would move with the mesh: the file is left as it was.
            var holder = new GameObject("Seat collision"); owned.Add(holder);
            holder.AddComponent<MeshCollider>().sharedMesh = colMesh;
            var bytes = File.ReadAllBytes(fbxPath);
            LogAssert.Expect(LogType.Error, new Regex("'Seat collision' has a MeshCollider using 'Seat_COL' away from its node"));
            Assert.IsFalse(FbxCollisionPlacement.BakeOffsets(fbxPath));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(fbxPath), "the file is unchanged");
            Object.DestroyImmediate(holder);

            // On the root of an instance of the model, the collision is meant to land where the model shows the node.
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(model); owned.Add(instance);
            var rootCollider = instance.AddComponent<MeshCollider>();
            rootCollider.sharedMesh = colMesh;
            Assert.IsTrue(FbxCollisionPlacement.BakeOffsets(fbxPath));
            Assert.AreEqual("Seat_COL", rootCollider.sharedMesh.name);
            Assert.AreEqual(fbxPath, AssetDatabase.GetAssetPath(rootCollider.sharedMesh), "the root's collider keeps the file's mesh");
        }

        static Vector3[] WorldVertices(MeshFilter filter)
        {
            var mesh = MeshAccess.ReadableCopy(filter.sharedMesh);
            var world = mesh.vertices.Select(v => filter.transform.localToWorldMatrix.MultiplyPoint3x4(v)).ToArray();
            Object.DestroyImmediate(mesh);
            return world;
        }

        static void AssertNear(Vector3[] expected, Vector3[] actual, string message)
        {
            Assert.AreEqual(expected.Length, actual.Length, message);
            for (int i = 0; i < expected.Length; i++) Assert.Less(Vector3.Distance(expected[i], actual[i]), 1e-4f, message);
        }

        // The rebuild reads the source as the file holds it. The import that ends it, whatever came of the write, is the
        // model's last one: it has the placement again.
        [TestCase(false)]
        [TestCase(true)]
        public void AFailedRebuildLeavesTheCollisionOfTheSourceAtTheRoot(bool overwrite)
        {
            string fbxPath = ExportOffsetBench();
            bool sidecarMode = PostprocessorDefineManager.IsEnabled();
            string directory = Path.Combine(Path.GetTempPath(), "MeshLab-placement-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                PostprocessorDefineManager.SetEnabled(true);
                Assert.IsTrue(CollisionRootPlacement.PlaceInSidecar(fbxPath));
                var importer = (ModelImporter)AssetImporter.GetAtPath(fbxPath);
                importer.isReadable = false;
                importer.SaveAndReimport();
                File.Copy(fbxPath, Path.Combine(directory, "Backup.bak"));
                File.Copy(fbxPath + ".meta", Path.Combine(directory, "Backup.meta.bak"));
                var operations = new UvToolContext { StandaloneMesh = true }.Assets;
                operations.HierarchyWriter = (_, __) => throw new IOException("injected exporter failure");
                var seat = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath).GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat").sharedMesh;
                LogAssert.Expect(LogType.Error, new Regex("Export failed"));
                Assert.IsFalse(operations.ExportHierarchyGroupPrepared(fbxPath, new List<(MeshEntry, Mesh)> { (new MeshEntry { originalMesh = seat, fbxMesh = seat }, seat) },
                    overwrite, new MeshAssetOperations.HierarchyExportBatch(), fbxPath, directory, Path.GetFullPath(fbxPath), "Backup"));

                var source = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath).GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat_COL");
                Assert.IsNull(LodHierarchy.OffsetFromRoot(source.transform.root, source.transform));
            }
            finally
            {
                PostprocessorDefineManager.SetEnabled(sidecarMode);
                Directory.Delete(directory, true);
            }
        }

        [Test]
        public void CollisionOnlyImportsLeaveThePreviewForTheFinalImport()
        {
            string path = ExportOffsetBench();
            var bytes = File.ReadAllBytes(path);
            MeshFilter Collision() => AssetDatabase.LoadAssetAtPath<GameObject>(path)
                .GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat_COL");
            bool mode = PostprocessorDefineManager.IsEnabled();
            try
            {
                PostprocessorDefineManager.SetEnabled(false);
                UvTransferInputPreparation.Reimport(new List<MeshEntry>(), new List<string> { path });
                var before = WorldVertices(Collision());
                var seat = AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponentsInChildren<MeshFilter>(true)
                    .Single(f => f.name == "Seat").sharedMesh;
                var uv2 = Enumerable.Repeat(new Vector2(.25f, .75f), seat.vertexCount).ToArray();
                var entry = new MeshUv2Entry { meshName = seat.name, uv2 = uv2, targetUvChannel = 1 };
                SidecarStore.SetCollisionAtRoot(path, new[] { "Seat_COL[0]" });
                var request = Uv2ForOneImport.Give(path, new List<MeshUv2Entry> { entry });
                FbxExport.ReimportWithoutSidecars(path, () => AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate));
                Assert.IsTrue(Uv2ForOneImport.Waits(path), "raw import");
                Assert.IsFalse(Uv2AssetPostprocessor.bypassPaths.Contains(path));
                UvTransferInputPreparation.Reimport(new List<MeshEntry>(), new List<string> { path });
                Assert.IsTrue(Uv2ForOneImport.Waits(path), "UV input import");
                Assert.IsFalse(Uv2AssetPostprocessor.uvInputPaths.Contains(path));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                Assert.IsFalse(Uv2ForOneImport.Waits(path), "ordinary import");
                Assert.IsTrue(request.applied);
                var placed = Collision();
                Assert.IsNull(LodHierarchy.OffsetFromRoot(placed.transform.root, placed.transform));
                AssertNear(before, WorldVertices(placed), "collision surface");
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
            }
            finally
            {
                Uv2ForOneImport.Give(path, null);
                UvTransferInputPreparation.PutBack(path);
                PostprocessorDefineManager.SetEnabled(mode);
            }
        }

        [Test]
        public void PlaceInSidecar_PutsTheNodeAtTheRootOnImportAndLeavesTheFbxAsItIs()
        {
            string fbxPath = ExportOffsetBench();
            bool sidecarMode = PostprocessorDefineManager.IsEnabled();
            try
            {
                PostprocessorDefineManager.SetEnabled(true);
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
                var modelCol = model.GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat_COL");
                var expected = WorldVertices(modelCol);
                // An instance follows the model; an unpacked copy keeps its own transforms and is moved.
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(model); owned.Add(instance);
                var copy = (GameObject)Object.Instantiate(model); owned.Add(copy);
                copy.transform.position = new Vector3(3, 0, -2);
                var copyCol = copy.GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat_COL");
                var copyWorld = WorldVertices(copyCol);
                var bytes = File.ReadAllBytes(fbxPath);

                Assert.IsTrue(CollisionRootPlacement.PlaceInSidecar(fbxPath));
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(fbxPath), "the FBX is left as it is");
                CollectionAssert.AreEqual(new[] { "Seat_COL[0]" }, SidecarStore.CollisionAtRoot(fbxPath));
                var placed = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath).GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat_COL");
                Assert.IsNull(LodHierarchy.OffsetFromRoot(placed.transform.root, placed.transform), "the import puts the node at the root's placement");
                AssertNear(expected, WorldVertices(placed), "its surface stays where it was");
                var instanceCol = instance.GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat_COL");
                Assert.IsNull(LodHierarchy.OffsetFromRoot(instance.transform, instanceCol.transform), "the instance follows");
                CollectionAssert.IsEmpty(PrefabUtility.GetObjectOverrides(instance), "with no override recorded on it");
                AssertNear(copyWorld, WorldVertices(copyCol), "the unpacked copy's collision stays where it was in the world");
                Assert.IsFalse(CollisionRootPlacement.PlaceInSidecar(fbxPath), "nothing is left to place");

                // The import a UV2 run reads its input from may be the last one: it skips the UV2, not the placement.
                UvTransferInputPreparation.Reimport(new List<MeshEntry>(), new List<string> { fbxPath });
                var input = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath).GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat_COL");
                Assert.IsNull(LodHierarchy.OffsetFromRoot(input.transform.root, input.transform), "the input of a UV2 run keeps the node at the root's placement");
                Assert.IsFalse(Uv2AssetPostprocessor.uvInputPaths.Contains(fbxPath), "the mark is for that import alone");
                UvTransferInputPreparation.PutBack(fbxPath);

                Assert.IsTrue(CollisionRootPlacement.ClearSidecar(fbxPath));
                CollectionAssert.IsEmpty(SidecarStore.CollisionAtRoot(fbxPath));
                var back = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath).GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat_COL");
                Assert.IsNotNull(LodHierarchy.OffsetFromRoot(back.transform.root, back.transform), "cleared, the node is back where the FBX puts it");
                AssertNear(copyWorld, WorldVertices(copyCol), "and the copy's collision still where it was");
            }
            finally { PostprocessorDefineManager.SetEnabled(sidecarMode); }
        }

        // The model with a copy in the scene that does not follow it, and where the copy's collision stands.
        (MeshFilter col, Vector3[] world) UnpackedCopy(string fbxPath)
        {
            var copy = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath)); owned.Add(copy);
            copy.transform.position = new Vector3(3, 0, -2);
            var col = copy.GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat_COL");
            return (col, WorldVertices(col));
        }

        static IEnumerator JobOver()
        {
            for (int frame = 0; frame < 5000 && UiJob.Current != null; frame++) yield return null;
            Assert.IsNull(UiJob.Current, "the job is over");
        }

        static bool AtRoot(string fbxPath)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            var col = model.GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Seat_COL");
            return LodHierarchy.OffsetFromRoot(model.transform, col.transform) == null;
        }

        [UnityTest]
        public IEnumerator StartPlaceAndStartClear_GoOverEveryModelAndKeepTheirCopiesInPlace()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            bool sidecarMode = PostprocessorDefineManager.IsEnabled();
            try
            {
                PostprocessorDefineManager.SetEnabled(true);
                string[] paths = { ExportOffsetBench(), ExportOffsetBench() };
                var copies = paths.Select(UnpackedCopy).ToList();

                // What the first model's turn changes (its import, its copy set back) must not stop the second's.
                Assert.IsTrue(CollisionRootPlacement.StartPlace(paths));
                Assert.IsFalse(CollisionRootPlacement.StartPlace(paths), "one job at a time");
                yield return JobOver();
                foreach (string path in paths) Assert.IsTrue(AtRoot(path), path);
                foreach (var (col, world) in copies) AssertNear(world, WorldVertices(col), "placed on import: the copy's collision stays where it was");

                Assert.IsTrue(CollisionRootPlacement.StartClear(paths));
                yield return JobOver();
                foreach (string path in paths) Assert.IsFalse(AtRoot(path), path);
                foreach (var (col, world) in copies) AssertNear(world, WorldVertices(col), "put back: the copy's collision stays where it was");
            }
            finally { PostprocessorDefineManager.SetEnabled(sidecarMode); }
        }

        [UnityTest]
        public IEnumerator StartBake_WritesEveryModelAndStopsAtOneWhoseSceneChangedMeanwhile()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            var answer = FbxOverwritePrompt.Answer;
            try
            {
                FbxOverwritePrompt.Answer = choice => choice.All();
                string[] paths = { ExportOffsetBench(), ExportOffsetBench() };
                var copies = paths.Select(UnpackedCopy).ToList();
                Assert.IsTrue(FbxCollisionPlacement.StartBake(paths));
                yield return JobOver();
                foreach (string path in paths) Assert.IsTrue(AtRoot(path), path);
                foreach (var (col, world) in copies) AssertNear(world, WorldVertices(col), "baked: the copy's collision stays where it was");

                string moved = ExportOffsetBench();
                var (copy, _) = UnpackedCopy(moved);
                var bytes = File.ReadAllBytes(moved);
                LogAssert.Expect(LogType.Warning, new Regex("was not written: something in an open scene or the project changed meanwhile"));
                Assert.IsTrue(FbxCollisionPlacement.StartBake(new[] { moved }));
                // What uses the collision is being read: the user moves the copy. (Unity tells of it some frames later.)
                for (int frame = 0; frame < 5000 && UiJob.Current != null && UvProgress.Current.fraction <= 0f; frame++) yield return null;
                Assert.IsNotNull(UiJob.Current, "the job is still at work");
                Undo.RecordObject(copy.transform.parent, "Move");
                copy.transform.parent.position += Vector3.right;
                yield return JobOver();
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(moved), "the file is as it was");
            }
            finally { FbxOverwritePrompt.Answer = answer; }
        }
#endif
    }
}
