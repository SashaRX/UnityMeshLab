// FbxNodeRenameTests.cs — a rename of FBX nodes keeps what uses the model: overrides and added
// components of the renamed objects and of the objects below them, in prefab variants, in a prefab
// built on a prefab holding the model and in an open scene; references to the renamed meshes.
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Fbx;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    public class FbxNodeRenameTests
    {
        string folder;
        string model;
        UiJob runningBefore;

        [SetUp]
        public void SetUp()
        {
            runningBefore = UiJob.Current != null && UiJob.Current.IsRunning ? UiJob.Current : null;
            folder = "Assets/MeshLabRename_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            model = folder + "/model.fbx";
            WriteModel(Path.GetFullPath(model));
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport);
        }

        [TearDown]
        public void TearDown()
        {
            // A test that failed with its job still running would leave it holding the progress strip, and every
            // job of the tests after it would be refused ("Wait for ... to finish"). A job running before the test
            // (the test then skipped) is not the test's to stop.
            var running = UiJob.Current;
            if (running != null && running != runningBefore && running.IsRunning)
            {
                running.Cancel();
                var stop = System.Diagnostics.Stopwatch.StartNew();
                while (running.IsRunning && stop.ElapsedMilliseconds < 60000) { running.Advance(); System.Threading.Thread.Yield(); }
            }
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(folder);
        }

        // Crate (a quad), Holder (a dummy) with Pin (a quad) below it, Other (a quad); with a pair, Pair
        // (one mesh of two quads apart, Pair_LOD0) too; with a plank, Plank (a 20 × 10 × 40 box turned 30° about Y
        // inside its node, the node itself turned 10° about X) with Peg (a quad) below it; with a stretch, Stretch (a quad
        // scaled 2, 3, 0.5 and turned 20° about Y) with Tip (a quad) below it.
        static void WriteModel(string path, bool otherSharesCrate = false, bool pair = false, bool plank = false, bool stretch = false)
        {
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            var scene = FbxScene.Create(manager, "Rename");
            FbxMesh Quad(string name, double size) => FbxStructureEdit.CreateMesh(scene, name, new FbxMeshData
            {
                controlPoints = new double[] { 0, 0, 0, size, 0, 0, size, size, 0, 0, size, 0 },
                polygonSizes = new[] { 4 }, polygonVertices = new[] { 0, 1, 2, 3 },
            });
            FbxNode Node(FbxNode parent, string name, FbxMesh mesh, double x)
            {
                var node = FbxNode.Create(scene, name);
                node.LclTranslation.Set(new FbxDouble3(x, 0, 0));
                if (mesh != null) node.SetNodeAttribute(mesh);
                parent.AddChild(node);
                return node;
            }
            var root = scene.GetRootNode();
            var crate = Quad("Crate", 100);
            Node(root, "Crate", crate, 0);
            var holder = Node(root, "Holder", null, 300);
            Node(holder, "Pin", Quad("Pin", 20), 0);
            Node(root, "Other", otherSharesCrate ? crate : Quad("Other", 50), 600);
            if (pair)
                Node(root, "Pair_LOD0", FbxStructureEdit.CreateMesh(scene, "Pair_LOD0", new FbxMeshData
                {
                    controlPoints = new double[] { 0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0, 50, 0, 0, 60, 0, 0, 60, 10, 0, 50, 10, 0 },
                    polygonSizes = new[] { 4, 4 }, polygonVertices = new[] { 0, 1, 2, 3, 4, 5, 6, 7 },
                }), 900);
            if (plank)
            {
                var corners = new List<double>();
                double turn = 30 * Math.PI / 180;
                for (int i = 0; i < 8; i++)
                {
                    double x = (i & 1) == 0 ? -10 : 10, y = (i & 2) == 0 ? -5 : 5, z = (i & 4) == 0 ? -20 : 20;
                    corners.AddRange(new[] { x * Math.Cos(turn) + z * Math.Sin(turn), y, -x * Math.Sin(turn) + z * Math.Cos(turn) });
                }
                var box = FbxStructureEdit.CreateMesh(scene, "Plank", new FbxMeshData
                {
                    controlPoints = corners.ToArray(),
                    polygonSizes = new[] { 4, 4, 4, 4, 4, 4 },
                    polygonVertices = new[] { 0, 2, 3, 1, 4, 5, 7, 6, 0, 1, 5, 4, 2, 6, 7, 3, 0, 4, 6, 2, 1, 3, 7, 5 },
                });
                var plankNode = Node(root, "Plank", box, 1200);
                plankNode.LclRotation.Set(new FbxDouble3(10, 0, 0));
                Node(plankNode, "Peg", Quad("Peg", 5), 30);
            }
            if (stretch)
            {
                var stretched = Node(root, "Stretch", Quad("Stretch", 10), -400);
                stretched.LclScaling.Set(new FbxDouble3(2, 3, .5));
                stretched.LclRotation.Set(new FbxDouble3(0, 20, 0));
                Node(stretched, "Tip", Quad("Tip", 4), 10);
            }
            using var exporter = FbxExporter.Create(manager, "Write");
            int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
            Assert.IsTrue(exporter.Initialize(path, format, io) && exporter.Export(scene));
        }

        GameObject Model => AssetDatabase.LoadAssetAtPath<GameObject>(model);

        static Transform Deep(Transform t, string name)
        {
            if (t.name == name) return t;
            foreach (Transform child in t)
            {
                var found = Deep(child, name);
                if (found != null) return found;
            }
            return null;
        }

        static readonly FbxNodeRename.Change[] CrateAndHolder =
        {
            new FbxNodeRename.Change("Crate[0]", "Box"),
            new FbxNodeRename.Change("Holder[0]", "Mount"),
        };

        [Test]
        public void ARenameKeepsTheOverridesAndAddedComponentsOfTheRenamedObjectsAndThoseBelowThem()
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            Deep(instance.transform, "Crate").localPosition = new Vector3(5, 6, 7);
            Deep(instance.transform, "Pin").localPosition = new Vector3(1, 2, 3);
            Deep(instance.transform, "Holder").gameObject.AddComponent<BoxCollider>();
            string variantPath = folder + "/Variant.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, variantPath);
            UnityEngine.Object.DestroyImmediate(instance);

            var user = new GameObject("User");
            user.AddComponent<MeshFilter>().sharedMesh = AssetDatabase.LoadAllAssetsAtPath(model).OfType<Mesh>().First(m => m.name == "Crate");
            string userPath = folder + "/User.prefab";
            PrefabUtility.SaveAsPrefabAsset(user, userPath);
            UnityEngine.Object.DestroyImmediate(user);

            var outcome = FbxNodeRename.Apply(model, CrateAndHolder);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.AreEqual(2, outcome.renamed);

            var renamed = Model.transform;
            Assert.IsNotNull(Deep(renamed, "Box"));
            Assert.IsNotNull(Deep(renamed, "Mount"));
            Assert.IsNull(Deep(renamed, "Crate"));
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(variantPath).transform;
            Assert.AreEqual(new Vector3(5, 6, 7), Deep(variant, "Box").localPosition, "the renamed object's override");
            Assert.AreEqual(new Vector3(1, 2, 3), Deep(variant, "Pin").localPosition, "the override of an object below a renamed one");
            Assert.IsNotNull(Deep(variant, "Mount").GetComponent<BoxCollider>(), "a component added to a renamed object");
            var mesh = AssetDatabase.LoadAssetAtPath<GameObject>(userPath).GetComponent<MeshFilter>().sharedMesh;
            Assert.IsNotNull(mesh, "a reference to the renamed mesh");
            Assert.AreEqual("Box", mesh.name);
        }

        [Test]
        public void ARenameKeepsTheOverridesOfAPrefabBuiltOnAPrefabThatHoldsTheModel()
        {
            var outer = new GameObject("Outer");
            var inner = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            inner.transform.SetParent(outer.transform, false);
            string outerPath = folder + "/Outer.prefab";
            PrefabUtility.SaveAsPrefabAsset(outer, outerPath);
            UnityEngine.Object.DestroyImmediate(outer);
            var outerInstance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(outerPath));
            Deep(outerInstance.transform, "Pin").localPosition = new Vector3(8, 8, 8);
            string outerVariantPath = folder + "/OuterVariant.prefab";
            PrefabUtility.SaveAsPrefabAsset(outerInstance, outerVariantPath);
            UnityEngine.Object.DestroyImmediate(outerInstance);

            var outcome = FbxNodeRename.Apply(model, CrateAndHolder);
            Assert.IsTrue(outcome.Done, outcome.refusal);

            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(outerVariantPath).transform;
            Assert.IsNotNull(Deep(variant, "Mount"));
            Assert.AreEqual(new Vector3(8, 8, 8), Deep(variant, "Pin").localPosition);
        }

        [Test]
        public void AnOpenSceneHoldingTheModelIsReboundAndOpenedAgain()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model, scene);
            Deep(instance.transform, "Pin").localPosition = new Vector3(4, 5, 6);
            string scenePath = folder + "/Scene.unity";
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, scenePath));

            var outcome = FbxNodeRename.Apply(model, CrateAndHolder);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            CollectionAssert.Contains(outcome.rebound, scenePath);

            var reopened = SceneManager.GetSceneByPath(scenePath);
            Assert.IsTrue(reopened.isLoaded);
            var root = reopened.GetRootGameObjects().Single();
            Assert.IsNotNull(Deep(root.transform, "Mount"));
            Assert.AreEqual(new Vector3(4, 5, 6), Deep(root.transform, "Pin").localPosition);
        }

        [Test]
        public void ASceneWithUnsavedChangesHoldingTheModelRefusesTheRename()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            PrefabUtility.InstantiatePrefab(Model, scene);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, folder + "/Scene.unity"));
            new GameObject("Unsaved");
            EditorSceneManager.MarkSceneDirty(scene);

            var outcome = FbxNodeRename.Apply(model, CrateAndHolder);
            StringAssert.Contains("unsaved changes", outcome.refusal);
            Assert.IsNotNull(Deep(Model.transform, "Crate"));
        }

        [TestCase("Other", "two children")]
        [TestCase("A/B", "'/'")]
        [TestCase(" Box", "space")]
        [TestCase("", "empty")]
        public void ARenameThatWouldConfuseTheHierarchyIsRefusedAndTheFileLeftAlone(string name, string why)
        {
            byte[] before = File.ReadAllBytes(model);
            var outcome = FbxNodeRename.Apply(model, new[] { new FbxNodeRename.Change("Crate[0]", name) });
            Assert.IsFalse(outcome.Done);
            StringAssert.Contains(why, outcome.refusal);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(model));
        }

        [Test]
        public void TheRootAndAMissingNodeAreRefused()
        {
            StringAssert.Contains("file's name", FbxNodeRename.Refusal(model, new[] { new FbxNodeRename.Change(".", "X") }));
            StringAssert.Contains("not a node", FbxNodeRename.Refusal(model, new[] { new FbxNodeRename.Change("Nope[0]", "X") }));
        }

        [Test]
        public void TheFileHoldsTheNewNamesAndTheMeshNamedAfterItsNode()
        {
            Assert.IsTrue(FbxNodeRename.Apply(model, CrateAndHolder).Done);
            using var document = FbxSourceDocument.Load(Path.GetFullPath(model));
            var root = document.Scene.GetRootNode();
            var names = Enumerable.Range(0, root.GetChildCount()).Select(i => root.GetChild(i).GetName()).ToList();
            CollectionAssert.AreEqual(new[] { "Box", "Mount", "Other" }, names);
            Assert.AreEqual("Box", root.GetChild(0).GetMesh().GetName());
            Assert.AreEqual("Pin", root.GetChild(1).GetChild(0).GetName());
        }

        // A job run to its end, a frame per call (the editor update is not pumped in a test).
        static void PumpJob(UiJob job)
        {
            Assert.IsTrue(job.Start(pump: false), "The job starts");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (job.IsRunning && clock.ElapsedMilliseconds < 60000)
            {
                job.Advance();
                if (job.IsRunning) System.Threading.Thread.Yield();
            }
            Assert.IsFalse(job.IsRunning, "The job ended");
        }

        [Test]
        public void TheStagedWriteEditsTheFileOnAWorkerAndGivesTheSameFile()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            FbxNodeRename.Outcome outcome = null;
            UiJobOutcome? ended = null;
            int main = System.Threading.Thread.CurrentThread.ManagedThreadId;
            var job = FbxNodeRename.Stages(new UiJob("Rename test"), model, "Renaming", () => FbxNodeRename.Apply(model, CrateAndHolder), took => outcome = took)
                .Then((o, _) => ended = o);
            Assert.IsNull(outcome, "Nothing runs before the job does");
            PumpJob(job);
            Assert.AreEqual(UiJobOutcome.Done, ended);
            Assert.IsNotNull(outcome);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.AreEqual(main, System.Threading.Thread.CurrentThread.ManagedThreadId);
            using var document = FbxSourceDocument.Load(Path.GetFullPath(model));
            var root = document.Scene.GetRootNode();
            var names = Enumerable.Range(0, root.GetChildCount()).Select(i => root.GetChild(i).GetName()).ToList();
            CollectionAssert.AreEqual(new[] { "Box", "Mount", "Other" }, names);
            Assert.AreEqual("Box", root.GetChild(0).GetMesh().GetName());
        }

        [Test]
        public void AStagedWriteCancelledBeforeItsWriteLeavesTheFileAsItWas()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            byte[] before = File.ReadAllBytes(Path.GetFullPath(model));
            FbxNodeRename.Outcome outcome = null;
            UiJobOutcome? ended = null;
            var job = FbxNodeRename.Stages(new UiJob("Rename test"), model, "Renaming", () => FbxNodeRename.Apply(model, CrateAndHolder), took => outcome = took)
                .Then((o, _) => ended = o);
            Assert.IsTrue(job.Start(pump: false));
            job.Advance(); // the model read and the plan made, in slices
            job.Cancel();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (job.IsRunning && clock.ElapsedMilliseconds < 60000) { job.Advance(); System.Threading.Thread.Yield(); }
            Assert.AreEqual(UiJobOutcome.Cancelled, ended);
            Assert.IsNull(outcome, "A cancelled change is not told as made");
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Path.GetFullPath(model)), "The file is as it was");
        }

        [Test]
        public void AStagedWriteRefusesWhenASceneHoldingTheModelGotUnsavedChangesWhileTheWorkerEdited()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            string scenePath = folder + "/Holder.unity";
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(model));
            EditorSceneManager.SaveScene(scene, scenePath);
            byte[] before = File.ReadAllBytes(Path.GetFullPath(model));
            FbxNodeRename.Outcome outcome = null;
            var job = FbxNodeRename.Stages(new UiJob("Rename test"), model, "Renaming", () => FbxNodeRename.Apply(model, CrateAndHolder), took => outcome = took);
            Assert.IsTrue(job.Start(pump: false));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            // The read and the plan in slices, until the worker stage begins; then the user edits the scene.
            while (job.IsRunning && UvProgress.IsActive && !(UvProgress.Current.phase ?? "").Contains("editing") && clock.ElapsedMilliseconds < 60000)
            {
                job.Advance();
                System.Threading.Thread.Yield();
            }
            new GameObject("Edited meanwhile");
            EditorSceneManager.MarkSceneDirty(scene);
            while (job.IsRunning && clock.ElapsedMilliseconds < 60000) { job.Advance(); System.Threading.Thread.Yield(); }
            Assert.IsNotNull(outcome);
            Assert.IsFalse(outcome.Done, "Refused at the commit");
            StringAssert.Contains("unsaved changes", outcome.refusal);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Path.GetFullPath(model)), "The file is as it was");
        }

        [Test]
        public void AStagedWriteRefusesWhenTheFbxWasSavedFromElsewhereWhileTheWorkerEdited()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            string file = Path.GetFullPath(model);
            FbxNodeRename.Outcome outcome = null;
            var job = FbxNodeRename.Stages(new UiJob("Rename test"), model, "Renaming", () => FbxNodeRename.Apply(model, CrateAndHolder), took => outcome = took);
            Assert.IsTrue(job.Start(pump: false));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (job.IsRunning && UvProgress.IsActive && !(UvProgress.Current.phase ?? "").Contains("editing") && clock.ElapsedMilliseconds < 60000)
            {
                job.Advance();
                System.Threading.Thread.Yield();
            }
            // Another program saves the file meanwhile: the same bytes, a newer time. On Windows the worker may hold
            // the file open for a moment: the other program tries again, as the job goes on.
            byte[] before = null;
            while (before == null)
            {
                try
                {
                    File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(file).AddSeconds(5));
                    before = File.ReadAllBytes(file);
                }
                catch (IOException) when (clock.ElapsedMilliseconds < 60000)
                {
                    if (job.IsRunning) job.Advance();
                    System.Threading.Thread.Yield();
                }
            }
            while (job.IsRunning && clock.ElapsedMilliseconds < 60000) { job.Advance(); System.Threading.Thread.Yield(); }
            Assert.IsNotNull(outcome);
            Assert.IsFalse(outcome.Done, "Refused at the commit");
            StringAssert.Contains("another program", outcome.refusal);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(file), "The file is as it was");
        }

        [Test]
        public void ARefusedHierarchyStepDoesNotPlanOrReadTheNextStep()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            FbxNodeRename.Outcome first = null;
            bool nextCalled = false;
            var job = FbxNodeRename.Stages(new UiJob("Hierarchy test"), model, "Removing",
                () => FbxNodeRename.RemoveNode(model, "Missing[0]"), took => first = took);
            FbxNodeRename.Stages(job, model, "Renaming", () =>
            {
                nextCalled = true;
                return FbxNodeRename.Apply(model, CrateAndHolder);
            }, _ => Assert.Fail("Skipped change returned an outcome"), shouldRun: () => first == null || first.Done);
            PumpJob(job);
            Assert.IsNotNull(first);
            Assert.IsFalse(first.Done);
            Assert.IsFalse(nextCalled);
            Assert.IsNotNull(Deep(Model.transform, "Crate"));
        }

        [Test]
        public void AStagedWriteThatIsRefusedTellsTheRefusalAndWritesNothing()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            FbxNodeRename.Outcome outcome = null;
            var job = FbxNodeRename.Stages(new UiJob("Rename test"), model, "Renaming",
                () => FbxNodeRename.Apply(model, new[] { new FbxNodeRename.Change("Nope[0]", "X") }), took => outcome = took);
            PumpJob(job);
            Assert.IsNotNull(outcome);
            Assert.IsFalse(outcome.Done);
            StringAssert.Contains("not a node", outcome.refusal);
        }

        // A prefab holding the model, a variant of it overriding a node below, both as files.
        string OuterVariant()
        {
            var outer = new GameObject("Outer");
            var inner = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            inner.transform.SetParent(outer.transform, false);
            string outerPath = folder + "/Outer.prefab";
            PrefabUtility.SaveAsPrefabAsset(outer, outerPath);
            UnityEngine.Object.DestroyImmediate(outer);
            var outerInstance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(outerPath));
            Deep(outerInstance.transform, "Pin").localPosition = new Vector3(8, 8, 8);
            string outerVariantPath = folder + "/OuterVariant.prefab";
            PrefabUtility.SaveAsPrefabAsset(outerInstance, outerVariantPath);
            UnityEngine.Object.DestroyImmediate(outerInstance);
            return outerVariantPath;
        }

        [Test]
        public void TheProjectReadOnAWorkerFindsWhatTheWholeProjectReadFinds()
        {
            string variantPath = OuterVariant();
            string guid = AssetDatabase.AssetPathToGUID(model);
            var files = FileIdRebind.ProjectFiles.Read(guid, null, default);
            CollectionAssert.Contains(files.Users, folder + "/Outer.prefab");
            CollectionAssert.Contains(files.Users, variantPath, "a prefab built on one that holds the model");
            Assert.IsTrue(files.Covers(AssetDatabase.AssetPathToGUID(folder + "/Outer.prefab")));
            var ids = Model.GetComponentsInChildren<Transform>(true)
                .Select(t => AssetDatabase.TryGetGUIDAndLocalFileIdentifier(t, out _, out long id) ? id : 0).ToList();
            var whole = FileIdRebind.PlacementOverrides(guid, ids);
            var referenced = FileIdRebind.References(guid, ids);
            using (FileIdRebind.Use(files))
            {
                CollectionAssert.AreEqual(whole, FileIdRebind.PlacementOverrides(guid, ids));
                CollectionAssert.AreEqual(referenced, FileIdRebind.References(guid, ids));
            }
            CollectionAssert.Contains(whole, variantPath);
        }

        [Test]
        public void TheProjectReadTakesAFileSavedAfterItOnRefresh()
        {
            string guid = AssetDatabase.AssetPathToGUID(model);
            var files = FileIdRebind.ProjectFiles.Read(guid, null, default);
            string variantPath = OuterVariant();
            CollectionAssert.DoesNotContain(files.Users, variantPath);
            files.Refresh();
            CollectionAssert.Contains(files.Users, variantPath);
            AssetDatabase.DeleteAsset(variantPath);
            files.Refresh();
            CollectionAssert.DoesNotContain(files.Users, variantPath);
        }

        [Test]
        public void ARefreshOfTheUsersTakesAUserSavedAgainWithoutListingTheProject()
        {
            string guid = AssetDatabase.AssetPathToGUID(model);
            string variantPath = OuterVariant();
            var files = FileIdRebind.ProjectFiles.Read(guid, null, default);
            CollectionAssert.Contains(files.Users, variantPath);
            int version = files.Version;
            files.RefreshUsers();
            Assert.AreEqual(version, files.Version, "nothing saved: nothing read again");
            System.IO.File.AppendAllText(variantPath, "\n");
            files.RefreshUsers();
            Assert.Greater(files.Version, version, "a user saved again is read again");
            StringAssert.EndsWith("\n", files.Text(variantPath));
            AssetDatabase.DeleteAsset(variantPath);
            files.RefreshUsers();
            CollectionAssert.DoesNotContain(files.Users, variantPath);
        }

        [Test]
        public void TheReferenceIndexReadsOnlyWhatChangedAndIsKeptBetweenSessions()
        {
            FileIdRebind.ReferenceIndex.Update(null, default);
            FileIdRebind.ReferenceIndex.Update(null, default);
            Assert.AreEqual(0, FileIdRebind.ReferenceIndex.With(i => i.LastRead), "nothing changed: nothing read again");
            string variantPath = OuterVariant();
            FileIdRebind.ReferenceIndex.Update(null, default);
            Assert.GreaterOrEqual(FileIdRebind.ReferenceIndex.With(i => i.LastRead), 2, "the two prefabs saved since");
            FileIdRebind.ReferenceIndex.DropFromMemory();
            FileIdRebind.ReferenceIndex.Update(null, default);
            Assert.AreEqual(0, FileIdRebind.ReferenceIndex.With(i => i.LastRead), "loaded from Library/, nothing read again");
            var users = FileIdRebind.ReferenceIndex.With(i => i.Users(AssetDatabase.AssetPathToGUID(model)));
            CollectionAssert.Contains(users, variantPath);
        }

        [Test]
        public void AStagedWriteRebindsAPrefabBuiltOnAPrefabThatHoldsTheModel()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            string variantPath = OuterVariant();
            FbxNodeRename.Outcome outcome = null;
            PumpJob(FbxNodeRename.Stages(new UiJob("Rename test"), model, "Renaming", () => FbxNodeRename.Apply(model, CrateAndHolder), took => outcome = took));
            Assert.IsNotNull(outcome);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            CollectionAssert.Contains(outcome.rebound, variantPath);
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(variantPath).transform;
            Assert.IsNotNull(Deep(variant, "Mount"));
            Assert.AreEqual(new Vector3(8, 8, 8), Deep(variant, "Pin").localPosition);
        }

        [Test]
        public void AStagedWriteRefusesWhenASceneWithUnsavedChangesUsesAMeshOfTheModel()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, folder + "/Scene.unity"));
            var user = new GameObject("User");
            user.AddComponent<MeshFilter>().sharedMesh = AssetDatabase.LoadAllAssetsAtPath(model).OfType<Mesh>().First(m => m.name == "Crate");
            EditorSceneManager.MarkSceneDirty(scene);
            FbxNodeRename.Outcome outcome = null;
            PumpJob(FbxNodeRename.Stages(new UiJob("Rename test"), model, "Renaming", () => FbxNodeRename.Apply(model, CrateAndHolder), took => outcome = took));
            Assert.IsNotNull(outcome);
            StringAssert.Contains("unsaved changes", outcome.refusal);
            Assert.IsNotNull(Deep(Model.transform, "Crate"));
        }

        [Test]
        public void ReferencesInsideAnInstanceMoveWithTheInstancesIds()
        {
            const string source = "0123456789abcdef0123456789abcdef";
            const long instance = 1000, oldId = 77, newId = 99;
            string text = "%YAML 1.1\n--- !u!1001 &1000\nPrefabInstance:\n  m_SourcePrefab: {fileID: 100100000, guid: " + source + ", type: 3}\n" +
                $"--- !u!4 &{(instance ^ oldId) & 0x7FFFFFFFFFFFFFFF} stripped\nTransform:\n  m_CorrespondingSourceObject: {{fileID: {oldId}, guid: {source}, type: 3}}\n" +
                $"--- !u!65 &5\nBoxCollider:\n  m_GameObject: {{fileID: {(instance ^ oldId) & 0x7FFFFFFFFFFFFFFF}}}\n";
            string rewritten = FileIdRebind.Rewrite(text, source, new System.Collections.Generic.Dictionary<long, long> { [oldId] = newId }, out var inner);
            long moved = (instance ^ newId) & 0x7FFFFFFFFFFFFFFF;
            StringAssert.Contains($"--- !u!4 &{moved} stripped", rewritten);
            StringAssert.Contains($"m_CorrespondingSourceObject: {{fileID: {newId}, guid: {source}, type: 3}}", rewritten);
            StringAssert.Contains($"m_GameObject: {{fileID: {moved}}}", rewritten);
            Assert.AreEqual(moved, inner[(instance ^ oldId) & 0x7FFFFFFFFFFFFFFF]);
        }

        [Test]
        public void AStagedWriteFindsAModelReferenceInsideASerializedComponent()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, folder + "/Scene.unity"));
            var particles = new GameObject("Particles").AddComponent<ParticleSystem>();
            var renderer = particles.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Mesh;
            renderer.mesh = AssetDatabase.LoadAllAssetsAtPath(model).OfType<Mesh>().First(m => m.name == "Crate");
            EditorSceneManager.MarkSceneDirty(scene);
            FbxNodeRename.Outcome outcome = null;
            PumpJob(FbxNodeRename.Stages(new UiJob("Rename test"), model, "Renaming",
                () => FbxNodeRename.Apply(model, CrateAndHolder), took => outcome = took));
            Assert.IsNotNull(outcome);
            StringAssert.Contains("unsaved changes", outcome.refusal);
        }

        [Test]
        public void ASceneWithUnsavedChangesThatUsesAMeshOfTheModelRefusesTheRename()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, folder + "/Scene.unity"));
            var user = new GameObject("User");
            user.AddComponent<MeshFilter>().sharedMesh = AssetDatabase.LoadAllAssetsAtPath(model).OfType<Mesh>().First(m => m.name == "Crate");
            EditorSceneManager.MarkSceneDirty(scene);

            StringAssert.Contains("unsaved changes", FbxNodeRename.Apply(model, CrateAndHolder).refusal);
        }

        [Test]
        public void AMeshSharedWithAnotherNodeKeepsItsName()
        {
            AssetDatabase.DeleteAsset(model);
            WriteModel(Path.GetFullPath(model), otherSharesCrate: true);
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport);
            var shared = AssetDatabase.LoadAllAssetsAtPath(model).OfType<Mesh>().Single(m => m.name == "Crate");
            var user = new GameObject("User");
            user.AddComponent<MeshFilter>().sharedMesh = shared;
            string userPath = folder + "/User.prefab";
            PrefabUtility.SaveAsPrefabAsset(user, userPath);
            UnityEngine.Object.DestroyImmediate(user);

            Assert.IsTrue(FbxNodeRename.Apply(model, CrateAndHolder).Done);

            using (var document = FbxSourceDocument.Load(Path.GetFullPath(model)))
                Assert.AreEqual("Crate", document.Scene.GetRootNode().GetChild(0).GetMesh().GetName());
            // Unity names the mesh after a node that shows it; whatever its name now, it is the same mesh.
            var mesh = AssetDatabase.LoadAssetAtPath<GameObject>(userPath).GetComponent<MeshFilter>().sharedMesh;
            Assert.IsNotNull(mesh, "a reference to the shared mesh");
            Assert.AreSame(Deep(Model.transform, "Other").GetComponent<MeshFilter>().sharedMesh, mesh);
        }

        [Test]
        public void ADocumentPathKnownUnchangedNeverTakesTheWrapperFallback()
        {
            var paths = new Dictionary<string, string>
            {
                ["Holder[0]"] = "Holder[0]",
                ["Pin[0]"] = "Button[0]",
                ["Holder[0]/Pin[0]"] = "Holder[0]/Pin[0]",
            };
            string nested = "Holder[0]/Pin[0]";
            Assert.IsFalse(FbxNodeRename.RenameDocumentPath(ref nested, paths));
            Assert.AreEqual("Holder[0]/Pin[0]", nested);

            string wrapped = "Root[0]/Pin[0]";
            Assert.IsTrue(FbxNodeRename.RenameDocumentPath(ref wrapped, paths));
            Assert.AreEqual("Root[0]/Button[0]", wrapped);
        }

        [Test]
        public void AMovedNodeKeepsItsPlaceAndWhatWasAddedToIt()
        {
            var pinBefore = Deep(Model.transform, "Pin").position;
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            Deep(instance.transform, "Pin").gameObject.AddComponent<BoxCollider>();
            Deep(instance.transform, "Pin").gameObject.SetActive(false);
            string variantPath = folder + "/Variant.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, variantPath);
            UnityEngine.Object.DestroyImmediate(instance);

            var outcome = FbxNodeRename.Reparent(model, "Holder[0]/Pin[0]", "Crate[0]");
            Assert.IsTrue(outcome.Done, outcome.refusal);

            var pin = Deep(Model.transform, "Pin");
            Assert.AreEqual("Crate", pin.parent.name);
            Assert.That(Vector3.Distance(pinBefore, pin.position), Is.LessThan(1e-4f), "the moved node stands where it stood");
            var variantPin = Deep(AssetDatabase.LoadAssetAtPath<GameObject>(variantPath).transform, "Pin");
            Assert.AreEqual("Crate", variantPin.parent.name);
            Assert.IsNotNull(variantPin.GetComponent<BoxCollider>(), "a component added to the moved object");
            Assert.IsFalse(variantPin.gameObject.activeSelf, "an override of the moved object");
        }

        [Test]
        public void AnEmptyNodeIsAddedAtItsParentsPlaceAndTheOthersKeepTheirObjects()
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            Deep(instance.transform, "Pin").gameObject.AddComponent<BoxCollider>();
            string variantPath = folder + "/Variant.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, variantPath);
            UnityEngine.Object.DestroyImmediate(instance);

            var outcome = FbxNodeRename.AddEmpty(model, "Holder[0]", "Group");
            Assert.IsTrue(outcome.Done, outcome.refusal);

            var group = Deep(Model.transform, "Group");
            Assert.IsNotNull(group, "the empty node is imported");
            Assert.AreEqual("Holder", group.parent.name);
            Assert.That(Vector3.Distance(group.position, group.parent.position), Is.LessThan(1e-4f), "it stands at its parent's place");
            Assert.IsNull(group.GetComponent<MeshFilter>());
            Assert.IsNotNull(Deep(AssetDatabase.LoadAssetAtPath<GameObject>(variantPath).transform, "Pin").GetComponent<BoxCollider>(),
                "a component added to another node stays on it");
            StringAssert.Contains("cannot be empty", FbxNodeRename.AddEmpty(model, ".", " ").refusal);
        }

        [Test]
        public void ANodeIsRemovedWithItsChildrenUnlessAPrefabAddsToThem()
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            Deep(instance.transform, "Pin").gameObject.AddComponent<BoxCollider>();
            string variantPath = folder + "/Variant.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, variantPath);
            UnityEngine.Object.DestroyImmediate(instance);

            StringAssert.Contains("root", FbxNodeRename.RemoveNode(model, ".").refusal);
            Assert.IsFalse(FbxNodeRename.RemoveNode(model, "Holder[0]").Done, "the variant's collider on Pin would be lost");
            Assert.IsNotNull(Deep(Model.transform, "Pin"), "a refused removal leaves the file as it was");

            var outcome = FbxNodeRename.RemoveNode(model, "Other[0]");
            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.IsNull(Deep(Model.transform, "Other"), "the node leaves the file");
            Assert.IsNotNull(Deep(Model.transform, "Crate"));
            Assert.IsNotNull(Deep(AssetDatabase.LoadAssetAtPath<GameObject>(variantPath).transform, "Pin").GetComponent<BoxCollider>(),
                "a component added to a kept node stays on it");
        }

        [Test]
        public void AMergedMeshTakesTheOthersPolygonsWhereTheyWereAndTheyLeave()
        {
            var crate = Deep(Model.transform, "Crate");
            var other = Deep(Model.transform, "Other");
            var worldBefore = new[] { crate, other }
                .SelectMany(t => t.GetComponent<MeshFilter>().sharedMesh.vertices.Select(v => t.TransformPoint(v))).ToList();
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(crate.GetComponent<MeshFilter>().sharedMesh, out _, out long meshId);

            // Holder (a dummy with Pin below it) is refused: it shows no mesh, and it has children.
            StringAssert.Contains("'Holder'", FbxNodeRename.MergeNodes(model, "Crate[0]", new[] { "Holder[0]" }).refusal);
            StringAssert.Contains("root", FbxNodeRename.MergeNodes(model, ".", new[] { "Other[0]" }).refusal);
            var outcome = FbxNodeRename.MergeNodes(model, "Crate[0]", new[] { "Other[0]" });
            Assert.IsTrue(outcome.Done, outcome.refusal);

            Assert.IsNull(Deep(Model.transform, "Other"), "the merged node leaves the file");
            crate = Deep(Model.transform, "Crate");
            var mesh = crate.GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(8, mesh.vertexCount, "the kept mesh holds both quads");
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out _, out long after);
            Assert.AreEqual(meshId, after, "the kept mesh keeps its ID");
            var worldAfter = mesh.vertices.Select(v => crate.TransformPoint(v)).ToList();
            foreach (var v in worldBefore)
                Assert.That(worldAfter.Min(w => Vector3.Distance(v, w)), Is.LessThan(1e-3f), "every point stays where it was");
        }

        [Test]
        public void AMeshOfTwoElementsSplitsIntoTwoChildrenThatStayWhereItWas()
        {
            WriteModel(Path.GetFullPath(model), pair: true);
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var before = Deep(Model.transform, "Pair_LOD0");
            var worldBefore = before.GetComponent<MeshFilter>().sharedMesh.vertices.Select(v => before.TransformPoint(v)).ToList();

            StringAssert.Contains("one element", FbxNodeRename.SplitElements(model, "Crate[0]").refusal);
            var outcome = FbxNodeRename.SplitElements(model, "Pair_LOD0[0]");
            Assert.IsTrue(outcome.Done, outcome.refusal);

            var pair = Deep(Model.transform, "Pair_LOD0");
            Assert.IsNull(pair.GetComponent<MeshFilter>(), "the node stays, without its mesh");
            var parts = new[] { "Pair_Part1_LOD0", "Pair_Part2_LOD0" }.Select(n => Deep(pair, n)).ToList();
            Assert.IsTrue(parts.All(p => p != null && p.parent == pair), "one child per element, the LOD suffix last");
            var worldAfter = parts.SelectMany(p => p.GetComponent<MeshFilter>().sharedMesh.vertices.Select(v => p.TransformPoint(v))).ToList();
            Assert.AreEqual(worldBefore.Count, worldAfter.Count);
            foreach (var v in worldBefore)
                Assert.That(worldAfter.Min(w => Vector3.Distance(v, w)), Is.LessThan(1e-4f), "every point stays where it was");
            Assert.AreEqual(4, parts[0].GetComponent<MeshFilter>().sharedMesh.vertexCount, "each part holds its own element");
        }

        // The mesh's sizes, smallest first, over the smallest: a box square with its node shows 1 : 2 : 4.
        static Vector3 Ratios(Mesh mesh)
        {
            var size = new[] { mesh.bounds.size.x, mesh.bounds.size.y, mesh.bounds.size.z }.OrderBy(v => v).ToArray();
            return new Vector3(1, size[1] / size[0], size[2] / size[0]);
        }

        [Test]
        public void AlignToBoxTurnsTheNodeOntoItsMeshsLeastBoxAndNothingMoves()
        {
            WriteModel(Path.GetFullPath(model), plank: true);
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var plank = Deep(Model.transform, "Plank");
            var worldBefore = plank.GetComponent<MeshFilter>().sharedMesh.vertices.Select(v => plank.TransformPoint(v)).ToList();
            var pegBefore = Deep(plank, "Peg").position;
            Assert.That(Ratios(plank.GetComponent<MeshFilter>().sharedMesh).y, Is.GreaterThan(3f), "the plank is turned inside its node before (1 : 3.7 : 4.5)");

            StringAssert.Contains("root", FbxNodeRename.AlignToBox(model, ".", false).refusal);
            StringAssert.Contains("no mesh", FbxNodeRename.AlignToBox(model, "Holder[0]", false).refusal);
            var outcome = FbxNodeRename.AlignToBox(model, "Plank[0]", false);
            Assert.IsTrue(outcome.Done, outcome.refusal);

            plank = Deep(Model.transform, "Plank");
            var mesh = plank.GetComponent<MeshFilter>().sharedMesh;
            var ratios = Ratios(mesh);
            Assert.That(ratios.y, Is.EqualTo(2).Within(1e-3f), "the mesh stands square with its node");
            Assert.That(ratios.z, Is.EqualTo(4).Within(1e-3f), "the mesh stands square with its node");
            var worldAfter = mesh.vertices.Select(v => plank.TransformPoint(v)).ToList();
            foreach (var v in worldBefore)
                Assert.That(worldAfter.Min(w => Vector3.Distance(v, w)), Is.LessThan(1e-4f), "every point stays where it was");
            Assert.That(Vector3.Distance(pegBefore, Deep(plank, "Peg").position), Is.LessThan(1e-4f), "the child keeps its place");
            StringAssert.Contains("already", FbxNodeRename.AlignToBox(model, "Plank[0]", false).refusal);
        }

        [Test]
        public void TurnToModelAxesTurnsThePartSquareWithTheModelAndItsChildWithIt()
        {
            WriteModel(Path.GetFullPath(model), plank: true);
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var plank = Deep(Model.transform, "Plank");
            var centre = plank.TransformPoint(plank.GetComponent<MeshFilter>().sharedMesh.bounds.center);

            var outcome = FbxNodeRename.AlignToBox(model, "Plank[0]", true);
            Assert.IsTrue(outcome.Done, outcome.refusal);

            var root = Model.transform;
            plank = Deep(root, "Plank");
            var mesh = plank.GetComponent<MeshFilter>().sharedMesh;
            Assert.That(Quaternion.Angle(root.rotation, plank.rotation), Is.LessThan(1e-2f), "the node takes the model's axes");
            var ratios = Ratios(mesh);
            Assert.That(ratios.y, Is.EqualTo(2).Within(1e-3f), "the mesh stands square with the model");
            Assert.That(ratios.z, Is.EqualTo(4).Within(1e-3f), "the mesh stands square with the model");
            Assert.That(Vector3.Distance(centre, plank.TransformPoint(mesh.bounds.center)), Is.LessThan(1e-3f), "the part turns about its pivot, where the box is centred");
            var peg = Deep(plank, "Peg");
            Assert.IsNotNull(peg);
            Assert.That(Quaternion.Angle(plank.rotation, peg.rotation), Is.LessThan(1e-2f), "the child turns with it");
        }

        [Test]
        public void BakeScaleSetsTheNodesScaleToOneAndNothingChangesInTheScene()
        {
            WriteModel(Path.GetFullPath(model), stretch: true);
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var stretch = Deep(Model.transform, "Stretch");
            var worldBefore = stretch.GetComponent<MeshFilter>().sharedMesh.vertices.Select(v => stretch.TransformPoint(v)).ToList();
            var tip = Deep(stretch, "Tip");
            var tipBefore = tip.GetComponent<MeshFilter>().sharedMesh.vertices.Select(v => tip.TransformPoint(v)).ToList();

            StringAssert.Contains("root", FbxNodeRename.BakeScale(model, ".").refusal);
            StringAssert.Contains("scale 1 already", FbxNodeRename.BakeScale(model, "Crate[0]").refusal);
            var outcome = FbxNodeRename.BakeScale(model, "Stretch[0]");
            Assert.IsTrue(outcome.Done, outcome.refusal);

            stretch = Deep(Model.transform, "Stretch");
            Assert.That(Vector3.Distance(stretch.localScale, Vector3.one), Is.LessThan(1e-5f), "the node is at scale 1");
            var worldAfter = stretch.GetComponent<MeshFilter>().sharedMesh.vertices.Select(v => stretch.TransformPoint(v)).ToList();
            Assert.AreEqual(worldBefore.Count, worldAfter.Count);
            for (int i = 0; i < worldBefore.Count; i++)
                Assert.That(Vector3.Distance(worldBefore[i], worldAfter[i]), Is.LessThan(1e-4f), "every point stays where it was");
            tip = Deep(stretch, "Tip");
            var tipAfter = tip.GetComponent<MeshFilter>().sharedMesh.vertices.Select(v => tip.TransformPoint(v)).ToList();
            for (int i = 0; i < tipBefore.Count; i++)
                Assert.That(Vector3.Distance(tipBefore[i], tipAfter[i]), Is.LessThan(1e-4f), "the child stays where it was, at its size");
        }

        [Test]
        public void BakeModelScaleGrowsTheFileAndThePrefabHoldsItAtItsOwnScale()
        {
            var own = Model.transform.localScale;
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            instance.transform.localScale = own * 2;
            var box = instance.AddComponent<BoxCollider>();
            box.center = new Vector3(.5f, .5f, 0);
            box.size = Vector3.one;
            var marker = new GameObject("Marker").transform;
            marker.SetParent(instance.transform, false);
            marker.localPosition = new Vector3(1, 0, 0);
            string holder = folder + "/Holder.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, holder);
            UnityEngine.Object.DestroyImmediate(instance);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var shown = ((GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(holder), scene)).transform;
            shown.position = new Vector3(5, 0, 0);
            EditorSceneManager.SaveScene(scene, folder + "/Level.unity");

            List<Vector3> World(Transform root, string name)
            {
                var t = Deep(root, name);
                return t.GetComponent<MeshFilter>().sharedMesh.vertices.Select(v => t.TransformPoint(v)).ToList();
            }
            var crateBefore = World(shown, "Crate");
            var pinBefore = World(shown, "Pin");
            var markerBefore = Deep(shown, "Marker").position;
            var shownBox = shown.GetComponent<BoxCollider>();
            var boxBefore = (shown.TransformPoint(shownBox.center), Vector3.Scale(shown.lossyScale, shownBox.size));
            float pinX = Deep(Model.transform, "Holder").localPosition.x;

            var outcome = FbxNodeRename.BakeModelScale(model, shown);
            Assert.IsTrue(outcome.Done, outcome.refusal);

            shown = SceneManager.GetActiveScene().GetRootGameObjects()[0].transform;
            Assert.That(Vector3.Distance(shown.localScale, own), Is.LessThan(1e-5f), "the prefab holds the model at its own scale");
            Assert.That(Deep(Model.transform, "Holder").localPosition.x, Is.EqualTo(pinX * 2).Within(1e-4f), "the nodes' places grew in the file");
            foreach (var (before, after) in new[] { (crateBefore, World(shown, "Crate")), (pinBefore, World(shown, "Pin")) })
            {
                Assert.AreEqual(before.Count, after.Count);
                for (int i = 0; i < before.Count; i++)
                    Assert.That(Vector3.Distance(before[i], after[i]), Is.LessThan(1e-4f), "every point stays where it was");
            }
            Assert.That(Vector3.Distance(Deep(shown, "Marker").position, markerBefore), Is.LessThan(1e-4f), "the added object stays where it was");
            var boxAfter = shown.GetComponent<BoxCollider>();
            Assert.That(Vector3.Distance(shown.TransformPoint(boxAfter.center), boxBefore.Item1), Is.LessThan(1e-4f), "the added collider stays where it was");
            Assert.That(Vector3.Distance(Vector3.Scale(shown.lossyScale, boxAfter.size), boxBefore.Item2), Is.LessThan(1e-4f), "at its size");
            StringAssert.Contains("nothing to bake", FbxNodeRename.BakeModelScale(model, shown).refusal);
        }

        // Holder.prefab holds the model at holderScale × its own; Other.unity holds an instance of it at otherScale (when
        // set); Level.unity, left open, holds 'Shown' at shownScale and 'Plain' at the prefab's scale.
        (Transform shown, Transform plain) ScaledLevel(float holderScale, float shownScale, float? otherScale)
        {
            var own = Model.transform.localScale;
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            instance.transform.localScale = own * holderScale;
            string holder = folder + "/Holder.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, holder);
            UnityEngine.Object.DestroyImmediate(instance);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(holder);
            if (otherScale.HasValue)
            {
                var other = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var t = ((GameObject)PrefabUtility.InstantiatePrefab(prefab, other)).transform;
                t.localScale = own * otherScale.Value;
                EditorSceneManager.SaveScene(other, folder + "/Other.unity");
            }
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var shown = ((GameObject)PrefabUtility.InstantiatePrefab(prefab, scene)).transform;
            shown.name = "Shown";
            shown.position = new Vector3(5, 0, 0);
            shown.localScale = own * shownScale;
            var plain = ((GameObject)PrefabUtility.InstantiatePrefab(prefab, scene)).transform;
            plain.name = "Plain";
            plain.position = new Vector3(-5, 0, 0);
            EditorSceneManager.SaveScene(scene, folder + "/Level.unity");
            return (shown, plain);
        }

        static List<Vector3> WorldPoints(Transform root, string name)
        {
            var t = Deep(root, name);
            return t.GetComponent<MeshFilter>().sharedMesh.vertices.Select(v => t.TransformPoint(v)).ToList();
        }

        static Transform Root(string name) => SceneManager.GetActiveScene().GetRootGameObjects().First(g => g.name == name).transform;

        static void AssertSamePoints(List<Vector3> before, List<Vector3> after, string what)
        {
            Assert.AreEqual(before.Count, after.Count, what);
            for (int i = 0; i < before.Count; i++)
                Assert.That(Vector3.Distance(before[i], after[i]), Is.LessThan(1e-3f), what + ": every point stays where it was");
        }

        [Test]
        public void BakeModelScaleKeepsTheScaleASceneSetsAgainDividedByTheBakedOne()
        {
            var own = Model.transform.localScale;
            var (shown, plain) = ScaledLevel(2, 3, 4);
            var shownBefore = WorldPoints(shown, "Pin");
            var plainBefore = WorldPoints(plain, "Pin");

            var outcome = FbxNodeRename.BakeModelScale(model, shown);
            Assert.IsTrue(outcome.Done, outcome.refusal);

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(folder + "/Holder.prefab");
            Assert.That(Vector3.Distance(prefab.transform.localScale, own), Is.LessThan(1e-5f), "the prefab's scale is baked");
            Assert.IsTrue(shown != null, "the open scene is changed in place, not reloaded (its undo history stays)");
            Assert.IsFalse(SceneManager.GetActiveScene().isDirty, "and saved");
            shown = Root("Shown");
            plain = Root("Plain");
            Assert.That(Vector3.Distance(shown.localScale, own * 1.5f), Is.LessThan(1e-5f), "the scene keeps what it set, divided by the scale baked");
            Assert.That(Vector3.Distance(plain.localScale, own), Is.LessThan(1e-5f), "an instance that set nothing takes the prefab's");
            AssertSamePoints(shownBefore, WorldPoints(shown, "Pin"), "the scaled instance");
            AssertSamePoints(plainBefore, WorldPoints(plain, "Pin"), "the plain instance");

            var other = EditorSceneManager.OpenScene(folder + "/Other.unity", OpenSceneMode.Single);
            var otherRoot = other.GetRootGameObjects()[0].transform;
            Assert.That(Vector3.Distance(otherRoot.localScale, own * 2), Is.LessThan(1e-5f), "another scene's scale is divided too");
            CollectionAssert.Contains(outcome.rebound, folder + "/Other.unity");
        }

        [Test]
        public void BakeModelScaleOfAPrefabAtItsOwnScaleBakesTheScenesAndGivesThePrefabItsInverse()
        {
            var own = Model.transform.localScale;
            var (shown, plain) = ScaledLevel(1, 2, null);
            var shownBefore = WorldPoints(shown, "Crate");
            var plainBefore = WorldPoints(plain, "Crate");

            var outcome = FbxNodeRename.BakeModelScale(model, shown);
            Assert.IsTrue(outcome.Done, outcome.refusal);

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(folder + "/Holder.prefab");
            Assert.That(Vector3.Distance(prefab.transform.localScale, own * .5f), Is.LessThan(1e-5f), "the prefab takes the inverse of the scale baked");
            shown = Root("Shown");
            plain = Root("Plain");
            Assert.That(Vector3.Distance(shown.localScale, own), Is.LessThan(1e-5f), "the picked instance shows the model at its own scale");
            AssertSamePoints(shownBefore, WorldPoints(shown, "Crate"), "the scaled instance");
            AssertSamePoints(plainBefore, WorldPoints(plain, "Crate"), "the plain instance");
        }

        [Test]
        public void DivideScaleValues_DividesOnlyTheScaleOverridesOfTheWatchedObjects()
        {
            const string guid = "0123456789abcdef0123456789abcdef";
            string Mod(long id, string g, string path, string value) =>
                $"    - target: {{fileID: {id}, guid: {g}, type: 3}}\n      propertyPath: {path}\n      value: {value}\n      objectReference: {{fileID: 0}}\n";
            string text = Mod(400002, guid, "m_LocalScale.x", "3") + Mod(400002, guid, "m_LocalScale.y", "1.5")
                + Mod(400002, guid, "m_LocalPosition.x", "3") + Mod(400004, guid, "m_LocalScale.x", "3")
                + Mod(400002, "ffffffffffffffffffffffffffffffff", "m_LocalScale.z", "3");
            var unread = new List<string>();
            string divided = FileIdRebind.DivideScaleValues(text, guid, new HashSet<long> { 400002 }, 2, unread);
            string expected = Mod(400002, guid, "m_LocalScale.x", "1.5") + Mod(400002, guid, "m_LocalScale.y", "0.75")
                + Mod(400002, guid, "m_LocalPosition.x", "3") + Mod(400004, guid, "m_LocalScale.x", "3")
                + Mod(400002, "ffffffffffffffffffffffffffffffff", "m_LocalScale.z", "3");
            Assert.AreEqual(expected, divided);
            CollectionAssert.IsEmpty(unread);
        }

        [Test]
        public void AnOverrideOfTheMovedNodesPlaceRefusesTheMove()
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            Deep(instance.transform, "Pin").localPosition = new Vector3(1, 2, 3);
            PrefabUtility.SaveAsPrefabAsset(instance, folder + "/Variant.prefab");
            UnityEngine.Object.DestroyImmediate(instance);
            var before = File.ReadAllBytes(model);

            var outcome = FbxNodeRename.Reparent(model, "Holder[0]/Pin[0]", "Crate[0]");
            Assert.IsFalse(outcome.Done);
            StringAssert.Contains("override the place", outcome.refusal);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(model));
        }

        [Test]
        public void TheRootAMoveUnderItselfAndUnderTheSameParentAreRefused()
        {
            StringAssert.Contains("pick a part", FbxNodeRename.Reparent(model, ".", "Crate[0]").refusal);
            StringAssert.Contains("below it", FbxNodeRename.Reparent(model, "Holder[0]", "Holder[0]/Pin[0]").refusal);
            StringAssert.Contains("already", FbxNodeRename.Reparent(model, "Holder[0]/Pin[0]", "Holder[0]").refusal);
        }

        [Test]
        public void Decompose_GivesBackATurnAndScaleAndRefusesAShear()
        {
            // R = Rz(30)·Ry(-20)·Rx(45), scaled (2, 0.5, -3) along the node's axes.
            var q = Quaternion.AngleAxis(30, Vector3.forward) * Quaternion.AngleAxis(-20, Vector3.up) * Quaternion.AngleAxis(45, Vector3.right);
            var m4 = Matrix4x4.TRS(Vector3.zero, q, new Vector3(2, .5f, -3));
            var m = new double[9];
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++) m[r * 3 + c] = m4[r, c];
            Assert.IsTrue(FbxNodeRename.Decompose(m, out var scaling, out var euler));
            var back = Matrix4x4.TRS(Vector3.zero, Quaternion.AngleAxis((float)euler[2], Vector3.forward) * Quaternion.AngleAxis((float)euler[1], Vector3.up)
                * Quaternion.AngleAxis((float)euler[0], Vector3.right), new Vector3((float)scaling[0], (float)scaling[1], (float)scaling[2]));
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++) Assert.AreEqual(m4[r, c], back[r, c], 1e-4, $"[{r},{c}]");
            var shear = new double[] { 1, .5, 0, 0, 1, 0, 0, 0, 1 };
            Assert.IsFalse(FbxNodeRename.Decompose(shear, out _, out _));
        }

        [Test]
        public void PlacementOverrideIds_ReadsOnlyPlaceOverridesOfTheAsset()
        {
            const string guid = "0123456789abcdef0123456789abcdef";
            string text = "    - target: {fileID: 400002, guid: " + guid + ", type: 3}\n      propertyPath: m_LocalPosition.x\n" +
                "    - target: {fileID: 400004, guid: " + guid + ", type: 3}\n      propertyPath: m_IsActive\n" +
                "    - target: {fileID: 400006, guid: ffffffffffffffffffffffffffffffff, type: 3}\n      propertyPath: m_LocalRotation.w\n";
            CollectionAssert.AreEqual(new long[] { 400002 }, FileIdRebind.PlacementOverrideIds(text, guid).ToList());
        }
    }
}
#endif
