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

namespace SashaRX.MeshLab.Tests
{
    public partial class FbxNodeRenameTests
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
        internal static void WriteModel(string path, bool otherSharesCrate = false, bool pair = false, bool plank = false, bool stretch = false,
            bool duplicatePins = false, bool nestedHolder = false, string crateMeshName = "Crate", bool thirdPin = false)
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
            var crate = Quad(crateMeshName, 100);
            Node(root, "Crate", crate, 0);
            var holder = Node(root, "Holder", null, 300);
            var pin = Node(holder, "Pin", duplicatePins ? null : Quad("Pin", 20), 0);
            if (duplicatePins)
            {
                // Duplicate empty parents exercise ordinals without giving the importer duplicate mesh names.
                Node(pin, "FirstPinMesh", Quad("FirstPinMesh", 20), 0);
                var secondPin = Node(holder, "Pin", null, 100);
                Node(secondPin, "SecondPinMesh", Quad("SecondPinMesh", 30), 0);
                if (thirdPin)
                    Node(Node(holder, "Pin", null, 200), "ThirdPinMesh", Quad("ThirdPinMesh", 40), 0);
            }
            var other = Node(root, "Other", otherSharesCrate ? crate : Quad("Other", 50), 600);
            if (nestedHolder)
            {
                var secondHolder = Node(other, "Holder", null, 100);
                Node(secondHolder, "Marker", Quad("Marker", 10), 0);
            }
            if (pair)
                Node(root, "Pair_LOD0", FbxStructureEdit.CreateMesh(scene, "Pair_LOD0", new FbxMeshData
                {
                    controlPoints = new double[] { 0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0, 50, 0, 0, 60, 0, 0, 60, 10, 0, 50, 10, 0 },
                    polygonSizes = new[] { 4, 4 }, polygonVertices = new[] { 0, 1, 2, 3, 4, 5, 6, 7 },
                }), 900);
            if (plank)
            {
                var box = FbxStructureEdit.CreateMesh(scene, "Plank", new FbxMeshData
                {
                    controlPoints = PlankCorners(),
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

        static double[] PlankCorners()
        {
            var corners = new List<double>();
            double turn = 30 * Math.PI / 180;
            for (int i = 0; i < 8; i++)
            {
                double x = (i & 1) == 0 ? -10 : 10, y = (i & 2) == 0 ? -5 : 5, z = (i & 4) == 0 ? -20 : 20;
                corners.AddRange(new[] { x * Math.Cos(turn) + z * Math.Sin(turn), y, -x * Math.Sin(turn) + z * Math.Cos(turn) });
            }
            return corners.ToArray();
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
        public void AClipThatFindsARenamedNodeByItsPathIsNamedInTheResultAndLeftAsItIs()
        {
            var clip = new AnimationClip { legacy = true };
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Holder/Pin", typeof(Transform), "m_LocalPosition.x"),
                AnimationCurve.Linear(0, 0, 1, 1));
            string clipPath = folder + "/Slide.anim";
            AssetDatabase.CreateAsset(clip, clipPath);
            AssetDatabase.SaveAssets();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            instance.AddComponent<Animation>().clip = clip;
            PrefabUtility.SaveAsPrefabAsset(instance, folder + "/Sliding.prefab");
            UnityEngine.Object.DestroyImmediate(instance);
            var before = File.ReadAllBytes(clipPath);

            var outcome = FbxNodeRename.Apply(model, CrateAndHolder);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            StringAssert.Contains("Slide.anim' ('Holder/Pin')", outcome.warnings.Single(w => w.Contains("animation clip")));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(clipPath));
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
        public void TheOnlyLoadedSceneBesideAnUnloadedOneIsOpenedAgainFromItsFile()
        {
            string otherPath = folder + "/Lighting.unity", scenePath = folder + "/Scene.unity";
            var other = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Assert.IsTrue(EditorSceneManager.SaveScene(other, otherPath));
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            SceneManager.SetActiveScene(scene);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model, scene);
            Deep(instance.transform, "Pin").localPosition = new Vector3(4, 5, 6);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, scenePath));
            Assert.IsTrue(EditorSceneManager.CloseScene(other, false));
            Assert.AreEqual(2, SceneManager.sceneCount, "The unloaded scene stays in the Hierarchy");

            var outcome = FbxNodeRename.Apply(model, CrateAndHolder);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            CollectionAssert.Contains(outcome.rebound, scenePath);

            var reopened = SceneManager.GetSceneByPath(scenePath);
            Assert.IsTrue(reopened.isLoaded);
            var root = reopened.GetRootGameObjects().Single();
            Assert.IsNotNull(Deep(root.transform, "Mount"));
            Assert.AreEqual(new Vector3(4, 5, 6), Deep(root.transform, "Pin").localPosition, "The scene is the rewritten file's");
            Assert.AreEqual(2, SceneManager.sceneCount);
            Assert.AreEqual(otherPath, SceneManager.GetSceneAt(0).path);
            Assert.IsFalse(SceneManager.GetSceneAt(0).isLoaded, "The other scene is still listed and not loaded");
        }

        [Test]
        public void ASceneOpenedAgainKeepsItsPlaceAmongTheOpenScenes()
        {
            string scenePath = folder + "/Scene.unity", lastPath = folder + "/Last.unity";
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model, scene);
            Deep(instance.transform, "Pin").localPosition = new Vector3(4, 5, 6);
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, scenePath));
            var last = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            Assert.IsTrue(EditorSceneManager.SaveScene(last, lastPath));
            // The editor may make a scene added to the open ones the active one.
            Assert.IsTrue(SceneManager.SetActiveScene(scene));

            var outcome = FbxNodeRename.Apply(model, CrateAndHolder);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            CollectionAssert.AreEqual(new[] { scenePath, lastPath }, Enumerable.Range(0, SceneManager.sceneCount).Select(i => SceneManager.GetSceneAt(i).path));
            Assert.AreEqual(scenePath, SceneManager.GetActiveScene().path);
            Assert.AreEqual(new Vector3(4, 5, 6), Deep(SceneManager.GetSceneAt(0).GetRootGameObjects().Single().transform, "Pin").localPosition);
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
            StringAssert.Contains("file's name", FbxNodeRename.Apply(model, new[] { new FbxNodeRename.Change(".", "X") }).refusal);
            StringAssert.Contains("not a node", FbxNodeRename.Apply(model, new[] { new FbxNodeRename.Change("Nope[0]", "X") }).refusal);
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

        // The edited files a staged write put beside the model and has not swapped in.
        List<string> WrittenOut() => Directory.GetFiles(Path.GetFullPath(folder), "*.tmp").ToList();

        [Test]
        public void TheEditedFileIsWrittenOutOnTheWorkerAndTheWriteOnlySwapsItIn()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            string full = Path.GetFullPath(model);
            byte[] before = File.ReadAllBytes(full);
            FbxNodeRename.Outcome outcome = null;
            byte[] edited = null;
            using (var run = FbxNodeRename.Steps(model, "Rename test", () => FbxNodeRename.Apply(model, CrateAndHolder), took => outcome = took, true))
                while (run.MoveNext())
                {
                    if (edited != null || WrittenOut().Count == 0 || run.Current < .9f) continue;
                    edited = File.ReadAllBytes(WrittenOut().Single());
                    CollectionAssert.AreEqual(before, File.ReadAllBytes(full), "The model's file is as it was until the write");
                }
            Assert.IsNotNull(outcome);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.IsNotNull(edited, "The file was written before the last step");
            CollectionAssert.AreEqual(edited, File.ReadAllBytes(full), "The write puts that file in place");
            Assert.IsEmpty(WrittenOut());
        }

        // The model is a binary file: in a project that saves as ASCII the worker of the edit leaves the write to the save.
        void WithAnAsciiProject(Action<IEnumerator<float>, Func<FbxNodeRename.Outcome>> test)
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            var settings = MeshLabProjectSettings.Instance;
            var format = settings.fbxFormat;
            settings.fbxFormat = MeshLabFbxFormat.ASCII;
            try
            {
                FbxNodeRename.Outcome outcome = null;
                using var run = FbxNodeRename.Steps(model, "Rename test", () => FbxNodeRename.Apply(model, CrateAndHolder), took => outcome = took, true);
                test(run, () => outcome);
            }
            finally { settings.fbxFormat = format; }
        }

        // Up to the steps of the save: the editor is the user's there, and the model's file is still the old one.
        static void RunToTheSave(IEnumerator<float> run)
        {
            while (run.Current < .98f) Assert.IsTrue(run.MoveNext(), "the save is reached");
        }

        static string[] Backups() => Directory.Exists(FileBackup.FolderName) ? Directory.GetDirectories(FileBackup.FolderName) : Array.Empty<string>();

        [Test]
        public void AnEditTheWorkerCannotWriteOutIsWrittenByTheStepsOfTheSave() => WithAnAsciiProject((run, outcome) =>
        {
            string full = Path.GetFullPath(model);
            byte[] before = File.ReadAllBytes(full);
            RunToTheSave(run);
            Assert.IsNull(outcome());
            CollectionAssert.AreEqual(before, File.ReadAllBytes(full), "The model's file is as it was until the last step of the save");
            while (run.MoveNext()) { /* the save, the import and the rebind */ }
            Assert.IsTrue(outcome().Done, outcome().refusal);
            Assert.IsEmpty(WrittenOut());
            using var document = FbxSourceDocument.Load(full);
            Assert.IsFalse(document.Binary, "written as the project saves an FBX");
            Assert.AreEqual("Box", document.Scene.GetRootNode().GetChild(0).GetName());
            var kept = Directory.GetFiles(outcome().backup, "model.fbx", SearchOption.AllDirectories).Single();
            CollectionAssert.AreEqual(before, File.ReadAllBytes(kept), "The backup holds the file as it was");
        });

        [TestCase(true)]
        [TestCase(false)]
        public void WhatChangesWhileTheSaveWritesTheFileOutRefusesTheWrite(bool scene)
        {
            var open = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            PrefabUtility.InstantiatePrefab(Model);
            EditorSceneManager.SaveScene(open, folder + "/Holder.unity");
            WithAnAsciiProject((run, outcome) =>
            {
                string full = Path.GetFullPath(model);
                RunToTheSave(run);
                if (scene)
                {
                    new GameObject("Edited meanwhile");
                    EditorSceneManager.MarkSceneDirty(open);
                }
                else File.SetLastWriteTimeUtc(full, File.GetLastWriteTimeUtc(full).AddSeconds(5));
                byte[] before = File.ReadAllBytes(full);
                var backups = Backups();
                while (run.MoveNext()) { /* the file is written out, and refused at its last look */ }
                Assert.IsFalse(outcome().Done);
                StringAssert.Contains(scene ? "unsaved changes" : "another program", outcome().refusal);
                CollectionAssert.AreEqual(before, File.ReadAllBytes(full), "The file is as it was");
                Assert.IsEmpty(WrittenOut());
                CollectionAssert.AreEqual(backups, Backups(), "Nothing was written: no backup is kept");
            });
        }

        [Test]
        public void ASaveOfTheEditStoppedWhileItWritesLeavesTheFileAsItWas() => WithAnAsciiProject((run, outcome) =>
        {
            string full = Path.GetFullPath(model);
            byte[] before = File.ReadAllBytes(full);
            var backups = Backups();
            RunToTheSave(run);
            run.MoveNext();
            run.Dispose();
            Assert.IsTrue(System.Threading.SpinWait.SpinUntil(() =>
            {
                UiJob.WatchLeftBehind();
                return UiJob.LeftBehind == 0;
            }, 10000), "the worker ends on its own");
            Assert.IsNull(outcome());
            CollectionAssert.AreEqual(before, File.ReadAllBytes(full), "The file is as it was");
            Assert.IsEmpty(WrittenOut());
            CollectionAssert.AreEqual(backups, Backups());
        });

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
            Assert.IsEmpty(WrittenOut());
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
            Assert.IsEmpty(WrittenOut(), "The file written out for the refused write is gone");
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
        public void AHierarchyDraftWritesAllEditsAndRebindsOriginalIdsToTheFinalHierarchy()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            var crateMeshBefore = Identity(Deep(Model.transform, "Crate").GetComponent<MeshFilter>().sharedMesh);
            var pinBefore = Identity(Deep(Model.transform, "Pin"));
            string meshUserPath = SaveMeshUser(Deep(Model.transform, "Crate").GetComponent<MeshFilter>().sharedMesh);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            var pin = Deep(instance.transform, "Pin");
            Undo.RecordObject(pin, "Move Pin override");
            pin.localPosition = new Vector3(4, 5, 6);
            PrefabUtility.RecordPrefabInstancePropertyModifications(pin);
            string prefabPath = folder + "/Holder.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, prefabPath);
            Assert.AreEqual(new Vector3(4, 5, 6), Deep(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath).transform, "Pin").localPosition,
                "The fixture saves the Pin override");
            UnityEngine.Object.DestroyImmediate(instance);
            string prefabBefore = File.ReadAllText(prefabPath);
            var modelRoot = Model.transform;
            var transforms = modelRoot.GetComponentsInChildren<Transform>(true);
            var draft = new PivotHierarchyDraft(transforms.Select(t =>
                (t.name, t == modelRoot ? -1 : Array.IndexOf(transforms, t.parent), t.GetComponent<MeshFilter>() != null)).ToList());
            int crate = Array.FindIndex(transforms, t => t.name == "Crate");
            int holder = Array.FindIndex(transforms, t => t.name == "Holder");
            int other = Array.FindIndex(transforms, t => t.name == "Other");
            int empty = draft.AddEmpty(0, "Group");
            Assert.IsNull(draft.Move(holder, empty));
            Assert.IsNull(draft.Delete(other, false));
            Assert.IsNull(draft.Rename(crate, "Box"));
            Assert.IsNull(draft.Rename(holder, "Mount"));
            var steps = draft.Steps(out string why);
            Assert.IsNull(why);
            var expected = FbxNodeRename.HierarchyStamps(transforms);
            FbxNodeRename.Outcome outcome = null;
            MeshAccessImportWatch.Path = model;
            MeshAccessImportWatch.Count = 0;
            try
            {
                PumpJob(FbxNodeRename.Stages(new UiJob("Hierarchy test"), model, "Applying hierarchy",
                    () => FbxNodeRename.ApplyHierarchy(model, steps, expected), took => outcome = took));
                Assert.AreEqual(1, MeshAccessImportWatch.Count, "The mesh keeps its ID through the one import");
            }
            finally { MeshAccessImportWatch.Path = null; }
            Assert.IsNotNull(outcome);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.AreEqual(steps.Count, outcome.renamed);
            Assert.IsNull(Deep(Model.transform, "Other"));
            Assert.IsNotNull(Deep(Model.transform, "Box"));
            Assert.AreEqual("Group", Deep(Model.transform, "Mount").parent.name);
            var renamedMesh = Deep(Model.transform, "Box").GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(crateMeshBefore, Identity(renamedMesh), "A renamed mesh keeps its GUID and local FileID");
            var meshUser = AssetDatabase.LoadAssetAtPath<GameObject>(meshUserPath);
            Assert.AreSame(renamedMesh, meshUser.GetComponent<MeshFilter>().sharedMesh);
            Assert.AreSame(renamedMesh, meshUser.GetComponent<MeshCollider>().sharedMesh);
            var saved = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.AreEqual(new Vector3(4, 5, 6), Deep(saved.transform, "Pin").localPosition);
            Assert.AreEqual("Group", Deep(saved.transform, "Mount").parent.name);
            AssertReferenceRebound(prefabPath, prefabBefore, pinBefore, Identity(Deep(Model.transform, "Pin")));
            Assert.AreSame(Deep(Model.transform, "Pin"), PrefabUtility.GetCorrespondingObjectFromOriginalSource(Deep(saved.transform, "Pin")));
        }

        [Test]
        public void AHierarchyDraftWithoutMeshRenamesImportsTheModelOnce()
        {
            string variantPath = OuterVariant();
            string scenePath = SaveSceneHolding(variantPath);
            var guids = new[] { model, folder + "/Outer.prefab", variantPath, scenePath }
                .ToDictionary(path => path, path => AssetDatabase.AssetPathToGUID(path));
            var crateBefore = Identity(Deep(Model.transform, "Crate"));
            var pinBefore = Identity(Deep(Model.transform, "Pin"));
            var pinMeshBefore = Identity(Deep(Model.transform, "Pin").GetComponent<MeshFilter>().sharedMesh);
            var steps = new[]
            {
                new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.AddEmpty, parentPath = ".", name = "Group" },
                new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Move, path = "Holder[0]", parentPath = "Group[0]" },
                new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Remove, path = "Other[0]" }
            };
            MeshAccessImportWatch.Path = model;
            MeshAccessImportWatch.Count = 0;
            try
            {
                var outcome = FbxNodeRename.ApplyHierarchy(model, steps);
                Assert.IsTrue(outcome.Done, outcome.refusal);
                Assert.AreEqual(1, MeshAccessImportWatch.Count, "Three logical edits, one model import");
            }
            finally { MeshAccessImportWatch.Path = null; }
            Assert.AreEqual("Group", Deep(Model.transform, "Holder").parent.name);
            Assert.IsNull(Deep(Model.transform, "Other"));
            foreach (var pair in guids) Assert.AreEqual(pair.Value, AssetDatabase.AssetPathToGUID(pair.Key), pair.Key + " GUID");
            Assert.AreEqual(crateBefore, Identity(Deep(Model.transform, "Crate")), "An unaffected Transform keeps its FileID");
            var pin = Deep(Model.transform, "Pin");
            Assert.AreNotEqual(pinBefore.id, Identity(pin).id, "The moved descendant exercises FileID rebinding");
            Assert.AreEqual(pinMeshBefore, Identity(pin.GetComponent<MeshFilter>().sharedMesh), "Moving a node preserves its mesh FileID");
            var saved = AssetDatabase.LoadAssetAtPath<GameObject>(variantPath).transform;
            Assert.AreEqual("Group", Deep(saved, "Holder").parent.name);
            Assert.AreEqual(new Vector3(8, 8, 8), Deep(saved, "Pin").localPosition, "The nested prefab variant's override");
            Assert.AreSame(pin, PrefabUtility.GetCorrespondingObjectFromOriginalSource(Deep(saved, "Pin")));
            var scene = SceneManager.GetSceneByPath(scenePath);
            Assert.IsTrue(scene.isLoaded);
            Assert.IsFalse(scene.isDirty);
            var held = scene.GetRootGameObjects().Single().transform;
            Assert.AreEqual(new Vector3(8, 8, 8), Deep(held, "Pin").localPosition);
            Assert.AreEqual(.25f, Deep(held, "Pin").GetComponent<SphereCollider>().radius, "The scene's added component follows the moved node");
            Assert.AreSame(pin, PrefabUtility.GetCorrespondingObjectFromOriginalSource(Deep(held, "Pin")));
        }

        [Test]
        public void ARefusalInTheLastHierarchyEditDoesNotWriteEarlierEdits()
        {
            string variantPath = OuterVariant();
            SaveSceneHolding(variantPath);
            var before = SavedFiles();
            // Removing the second top-level node would change Unity's import root; the first deletion must not persist.
            var steps = new[]
            {
                new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Remove, path = "Crate[0]" },
                new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Remove, path = "Other[0]" }
            };
            var outcome = ApplyHierarchyWithImportCount(steps, 0);
            Assert.IsFalse(outcome.Done);
            StringAssert.Contains("model's root", outcome.refusal);
            AssertFilesUnchanged(before);
            Assert.IsNotNull(Deep(Model.transform, "Crate"));
            Assert.IsNotNull(Deep(Model.transform, "Other"));
        }

        [TestCase("add-existing-root", false)]
        [TestCase("add-existing-child", false)]
        [TestCase("add-after-add", false)]
        [TestCase("add-after-rename", false)]
        [TestCase("move-existing-child", false)]
        [TestCase("move-after-add", false)]
        [TestCase("move-after-move", false)]
        [TestCase("rename-existing", false)]
        [TestCase("move-after-add", true)]
        public void AHierarchyNameCollisionRefusesTheWholeDraftWithoutImporting(string scenario, bool staged)
        {
            string variantPath = OuterVariant();
            SaveSceneHolding(variantPath);
            var before = SavedFiles();
            var pinBefore = Identity(Deep(Model.transform, "Pin"));
            var meshBefore = Identity(Deep(Model.transform, "Crate").GetComponent<MeshFilter>().sharedMesh);

            var outcome = ApplyHierarchyWithImportCount(HierarchyCollision(scenario), 0, staged);

            Assert.IsFalse(outcome.Done);
            StringAssert.Contains("two children", outcome.refusal);
            Assert.AreEqual(0, outcome.renamed, "No step was committed");
            Assert.IsEmpty(outcome.rebound, "No saved consumer was rebound");
            AssertFilesUnchanged(before);
            Assert.AreEqual(pinBefore, Identity(Deep(Model.transform, "Pin")));
            Assert.AreEqual(meshBefore, Identity(Deep(Model.transform, "Crate").GetComponent<MeshFilter>().sharedMesh));
            Assert.IsNull(Deep(Model.transform, "Group"), "An earlier logical addition is not persisted");
        }

        static PivotHierarchyDraft.Step[] HierarchyCollision(string scenario)
        {
            switch (scenario)
            {
                case "add-existing-root": return new[] { AddHierarchyNode(".", "Crate") };
                case "add-existing-child": return new[] { AddHierarchyNode("Holder[0]", "Pin") };
                case "add-after-add": return new[] { AddHierarchyNode(".", "Group"), AddHierarchyNode(".", "Group") };
                case "add-after-rename": return new[] { RenameHierarchyNode("Holder[0]", "Mount"), AddHierarchyNode(".", "Mount") };
                case "move-existing-child": return new[] { RenameHierarchyNode("Crate[0]", "Pin"), MoveHierarchyNode("Pin[0]", "Holder[0]") };
                case "move-after-add": return new[] { AddHierarchyNode("Holder[0]", "Crate"), MoveHierarchyNode("Crate[0]", "Holder[0]") };
                case "move-after-move": return new[]
                {
                    AddHierarchyNode(".", "Group"), MoveHierarchyNode("Holder[0]/Pin[0]", "Group[0]"),
                    RenameHierarchyNode("Crate[0]", "Pin"), MoveHierarchyNode("Pin[0]", "Group[0]")
                };
                case "rename-existing": return new[] { RenameHierarchyNode("Crate[0]", "Other") };
                default: throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null);
            }
        }

        [TestCase("move", "override the place")]
        [TestCase("remove", "that would be lost")]
        public void AHierarchyRefusesAffectedNestedOverridesWithoutWriting(string operation, string why)
        {
            string variantPath = OuterVariant();
            SaveSceneHolding(variantPath);
            var before = SavedFiles();
            var edit = operation == "move" ? MoveHierarchyNode("Holder[0]/Pin[0]", "Group[0]") :
                new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Remove, path = "Holder[0]" };
            var outcome = ApplyHierarchyWithImportCount(new[] { AddHierarchyNode(".", "Group"), edit }, 0);
            Assert.IsFalse(outcome.Done);
            StringAssert.Contains(why, outcome.refusal);
            AssertFilesUnchanged(before);
            Assert.IsNotNull(Model.transform.Find("Holder/Pin"));
            Assert.IsNull(Model.transform.Find("Group"));
        }

        [Test]
        public void AHierarchyAllowsTheSameNameUnderAnotherParentAndUsesOrdinalCaseComparison()
        {
            var steps = new[]
            {
                AddHierarchyNode("Holder[0]", "Crate"), AddHierarchyNode(".", "crate"),
                MoveHierarchyNode("Other[0]", "crate[0]")
            };
            var outcome = ApplyHierarchyWithImportCount(steps, 1);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.IsNotNull(Model.transform.Find("Crate"));
            Assert.IsNotNull(Model.transform.Find("Holder/Crate"), "A name in a different sibling set is allowed");
            Assert.IsNotNull(Model.transform.Find("crate/Other"), "Paths and sibling names remain case-sensitive");
        }

        [Test]
        public void AHierarchyCanReuseANameVacatedByAnEarlierRename()
        {
            var steps = new[]
            {
                AddHierarchyNode(".", "Group"), RenameHierarchyNode("Holder[0]", "Mount"),
                AddHierarchyNode(".", "Holder"), MoveHierarchyNode("Mount[0]", "Group[0]")
            };
            var outcome = ApplyHierarchyWithImportCount(steps, 1);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.IsNotNull(Model.transform.Find("Group/Mount/Pin"), "Later steps resolve renamed paths");
            Assert.AreEqual(0, Model.transform.Find("Holder").childCount, "The reused path names the new empty node");
        }

        [Test]
        public void AGeneratedDraftCanAddAnEmptyNodeWithTheOriginalNameOfARenamedMesh()
        {
            var originalMesh = Model.transform.Find("Crate").GetComponent<MeshFilter>().sharedMesh;
            var meshBefore = Identity(originalMesh);
            string userPath = SaveMeshUser(originalMesh);
            var draft = ReadHierarchyDraft(out var nodes);
            int crate = Array.FindIndex(nodes, t => t.name == "Crate");
            Assert.IsNull(draft.Rename(crate, "Box"));
            int added = draft.AddEmpty(0, "Crate");
            Assert.AreEqual("Crate", draft.Items[added].name, "The final draft has no name conflict");
            var steps = draft.Steps(out string refusal);
            Assert.IsNull(refusal);

            var outcome = ApplyHierarchyWithImportCount(steps, 1);

            Assert.IsTrue(outcome.Done, outcome.refusal);
            var renamedMesh = Model.transform.Find("Box").GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(meshBefore, Identity(renamedMesh));
            Assert.IsNull(Model.transform.Find("Crate").GetComponent<MeshFilter>(), "The reused name belongs to the new empty node");
            CollectionAssert.AreEquivalent(new[] { Model.name, "Box", "Holder", "Pin", "Other", "Crate" },
                Model.GetComponentsInChildren<Transform>(true).Select(t => t.name), "Temporary planner names must not reach the imported model");
            var user = AssetDatabase.LoadAssetAtPath<GameObject>(userPath);
            Assert.AreSame(renamedMesh, user.GetComponent<MeshFilter>().sharedMesh);
            Assert.AreSame(renamedMesh, user.GetComponent<MeshCollider>().sharedMesh);
            using var document = FbxSourceDocument.Load(Path.GetFullPath(model));
            var root = document.Scene.GetRootNode();
            CollectionAssert.AreEquivalent(new[] { "Box", "Holder", "Other", "Crate" },
                Enumerable.Range(0, root.GetChildCount()).Select(i => root.GetChild(i).GetName()), "The saved FBX contains only final names");
        }

        [Test]
        public void AGeneratedDraftCanMoveSameOriginalNamesTogetherAfterRenamingThem()
        {
            WriteModel(Path.GetFullPath(model), nestedHolder: true);
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            string variantPath = OuterVariant();
            string scenePath = SaveSceneHolding(variantPath);
            var pinMeshBefore = Identity(Model.transform.Find("Holder/Pin").GetComponent<MeshFilter>().sharedMesh);
            var markerMeshBefore = Identity(Model.transform.Find("Other/Holder/Marker").GetComponent<MeshFilter>().sharedMesh);
            var draft = ReadHierarchyDraft(out var nodes);
            int first = Array.IndexOf(nodes, Model.transform.Find("Holder"));
            int second = Array.IndexOf(nodes, Model.transform.Find("Other/Holder"));
            Assert.IsNull(draft.Rename(first, "Left"));
            Assert.IsNull(draft.Rename(second, "Right"));
            int group = draft.AddEmpty(0, "Group");
            Assert.IsNull(draft.Move(first, group));
            Assert.IsNull(draft.Move(second, group));
            var steps = draft.Steps(out string refusal);
            Assert.IsNull(refusal);

            var outcome = ApplyHierarchyWithImportCount(steps, 1);

            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.AreEqual(pinMeshBefore, Identity(Model.transform.Find("Group/Left/Pin").GetComponent<MeshFilter>().sharedMesh));
            Assert.AreEqual(markerMeshBefore, Identity(Model.transform.Find("Group/Right/Marker").GetComponent<MeshFilter>().sharedMesh));
            CollectionAssert.AreEquivalent(new[] { Model.name, "Crate", "Other", "Group", "Left", "Pin", "Right", "Marker" },
                Model.GetComponentsInChildren<Transform>(true).Select(t => t.name), "Both colliding original names are replaced by final names");
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(variantPath).transform;
            Assert.AreEqual(new Vector3(8, 8, 8), Deep(variant, "Pin").localPosition);
            Assert.AreEqual("Left", Deep(variant, "Pin").parent.name);
            Assert.AreSame(Model.transform.Find("Group/Left/Pin"),
                PrefabUtility.GetCorrespondingObjectFromOriginalSource(Deep(variant, "Pin")));
            var scene = SceneManager.GetSceneByPath(scenePath);
            Assert.IsTrue(scene.isLoaded);
            var held = scene.GetRootGameObjects().Single().transform;
            Assert.AreEqual(new Vector3(8, 8, 8), Deep(held, "Pin").localPosition);
            Assert.AreEqual(.25f, Deep(held, "Pin").GetComponent<SphereCollider>().radius);
            Assert.AreEqual("Left", Deep(held, "Pin").parent.name);
        }

        [Test]
        public void AGeneratedTemporaryRenameStillRenamesAnOwnedMeshAfterItsOtherUserIsRemoved()
        {
            WriteModel(Path.GetFullPath(model), otherSharesCrate: true);
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var originalMesh = Model.transform.Find("Crate").GetComponent<MeshFilter>().sharedMesh;
            Assert.AreSame(originalMesh, Model.transform.Find("Other").GetComponent<MeshFilter>().sharedMesh);
            var meshBefore = Identity(originalMesh);
            string userPath = SaveMeshUser(originalMesh);
            var draft = ReadHierarchyDraft(out var nodes);
            int crate = Array.FindIndex(nodes, t => t.name == "Crate");
            int other = Array.FindIndex(nodes, t => t.name == "Other");
            Assert.IsNull(draft.Rename(crate, "Box"));
            int group = draft.AddEmpty(0, "Group");
            draft.AddEmpty(group, "Crate");
            Assert.IsNull(draft.Move(crate, group));
            Assert.IsNull(draft.Delete(other, false));
            var steps = draft.Steps(out string refusal);
            Assert.IsNull(refusal);
            Assert.Greater(steps.Count(s => s.kind == PivotHierarchyDraft.StepKind.Rename), 1,
                "The fixture must rename the source node temporarily while its mesh still has two users");

            var outcome = ApplyHierarchyWithImportCount(steps, 1);

            Assert.IsTrue(outcome.Done, outcome.refusal);
            var renamedMesh = Model.transform.Find("Group/Box").GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(meshBefore, Identity(renamedMesh));
            Assert.IsNull(Model.transform.Find("Group/Crate").GetComponent<MeshFilter>());
            CollectionAssert.AreEquivalent(new[] { Model.name, "Holder", "Pin", "Group", "Crate", "Box" },
                Model.GetComponentsInChildren<Transform>(true).Select(t => t.name), "No temporary node name is saved");
            var user = AssetDatabase.LoadAssetAtPath<GameObject>(userPath);
            Assert.AreSame(renamedMesh, user.GetComponent<MeshFilter>().sharedMesh);
            Assert.AreSame(renamedMesh, user.GetComponent<MeshCollider>().sharedMesh);
            using var document = FbxSourceDocument.Load(Path.GetFullPath(model));
            var root = document.Scene.GetRootNode();
            var fbxGroup = Enumerable.Range(0, root.GetChildCount()).Select(i => root.GetChild(i)).Single(n => n.GetName() == "Group");
            var box = Enumerable.Range(0, fbxGroup.GetChildCount()).Select(i => fbxGroup.GetChild(i)).Single(n => n.GetName() == "Box");
            Assert.AreEqual(1, box.GetMesh().GetNodeCount());
            Assert.AreEqual("Box", box.GetMesh().GetName(), "Original ownership, not the intermediate node name, determines the final mesh name");
        }

        [Test]
        public void ATemporaryNodeNameDoesNotClaimAnUnrelatedMeshWithTheSameName()
        {
            const string temporary = "__MeshLabHierarchy_0";
            WriteModel(Path.GetFullPath(model), crateMeshName: temporary);
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var meshBefore = Identity(Model.transform.Find("Crate").GetComponent<MeshFilter>().sharedMesh);
            var steps = new[] { RenameHierarchyNode("Crate[0]", temporary), RenameHierarchyNode(temporary + "[0]", "Crate") };

            var outcome = ApplyHierarchyWithImportCount(steps, 1);

            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.AreEqual(meshBefore, Identity(Model.transform.Find("Crate").GetComponent<MeshFilter>().sharedMesh));
            Assert.IsNull(Model.transform.Find(temporary));
            using var document = FbxSourceDocument.Load(Path.GetFullPath(model));
            var crate = document.Scene.GetRootNode().GetChild(0);
            Assert.AreEqual("Crate", crate.GetName());
            Assert.AreEqual(temporary, crate.GetMesh().GetName(), "A mesh whose original name differed from its node must keep that name");
        }

        PivotHierarchyDraft ReadHierarchyDraft(out Transform[] transforms)
        {
            var root = Model.transform;
            var nodes = root.GetComponentsInChildren<Transform>(true);
            transforms = nodes;
            return new PivotHierarchyDraft(nodes.Select(t =>
                (t.name, t == root ? -1 : Array.IndexOf(nodes, t.parent), t.GetComponent<MeshFilter>() != null)).ToList());
        }

        [Test]
        public void ThePathsOfAPassAreThoseOfOneNodeAtATime()
        {
            Transform Below(Transform parent, string name)
            {
                var made = new GameObject(name).transform;
                made.SetParent(parent, false);
                return made;
            }
            var root = new GameObject("Root").transform;
            try
            {
                foreach (string name in new[] { "Leg", "Top 1/2", "Leg", "leg", "Leg" })
                {
                    var node = Below(root, name);
                    foreach (string below in new[] { "Bolt", "Nut", "Bolt" }) Below(node, below);
                }
                root.GetChild(2).gameObject.SetActive(false);
                var paths = FbxNodeRename.IndexModel(root);
                CollectionAssert.AreEqual(root.GetComponentsInChildren<Transform>(true), paths.Entries.Select(e => e.node));
                CollectionAssert.AreEqual(paths.Entries.Select(e => CollisionHierarchyAnalyzer.RelativePath(root, e.node)), paths.Entries.Select(e => e.path));
                Assert.AreEqual("Leg[2]/Bolt[1]", paths.Entries[paths.Entries.Count - 1].path);

                var nodes = root.GetComponentsInChildren<Transform>(true);
                CollectionAssert.AreEqual(nodes.Select(t => FbxNodeRename.HierarchyStamp(CollisionHierarchyAnalyzer.RelativePath(root, t), t)),
                    FbxNodeRename.HierarchyStamps(nodes));
                int gone = Array.IndexOf(nodes, root.GetChild(3));
                UnityEngine.Object.DestroyImmediate(root.GetChild(3).gameObject);
                var after = FbxNodeRename.HierarchyStamps(nodes);
                Assert.IsNull(after[gone], "A node that left the model since the draft was read has no path");
                StringAssert.StartsWith("Leg[2]/Bolt[1]|", after[after.Count - 1]);
            }
            finally { UnityEngine.Object.DestroyImmediate(root.gameObject); }
        }

        [Test]
        public void SameNamedSiblingsImportWithANumberAfterTheFirst()
        {
            WriteModel(Path.GetFullPath(model), duplicatePins: true, thirdPin: true);
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            // The names NameAsUnityImports gives the file: the import's own, which the draft and the IDs go by.
            CollectionAssert.AreEqual(new[] { "Pin", "Pin 1", "Pin 2" },
                Model.transform.Find("Holder").Cast<Transform>().Select(t => t.name).ToArray());
        }

        [Test]
        public void RemovingADuplicateThenMovingItsNamesakeKeepsItsIdentityAndOverrides()
        {
            WriteModel(Path.GetFullPath(model), duplicatePins: true);
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var holder = Model.transform.Find("Holder");
            CollectionAssert.AreEqual(new[] { "Pin", "Pin 1" }, holder.Cast<Transform>().Select(t => t.name).ToArray(),
                "Unity imports the second of two same-named siblings with a number");
            var second = holder.Find("Pin 1");
            var survivingObject = Identity(second.gameObject);
            var survivingMesh = Identity(second.Find("SecondPinMesh").GetComponent<MeshFilter>().sharedMesh);
            string prefabPath = folder + "/DuplicateVariant.prefab";
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            try
            {
                var placed = instance.transform.Find("Holder/Pin 1");
                Undo.RecordObject(placed.gameObject, "Duplicate test override");
                placed.gameObject.SetActive(false);
                PrefabUtility.RecordPrefabInstancePropertyModifications(placed.gameObject);
                Undo.AddComponent<BoxCollider>(placed.gameObject).size = new Vector3(2, 3, 4);
                Assert.IsNotNull(PrefabUtility.SaveAsPrefabAsset(instance, prefabPath));
            }
            finally { UnityEngine.Object.DestroyImmediate(instance); }
            string prefabBefore = File.ReadAllText(prefabPath);
            // The steps as the draft makes them, by the names the import shows (a path part escaped as PathPart writes it).
            var steps = new[]
            {
                new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Remove, path = "Holder[0]/Pin[0]" },
                MoveHierarchyNode("Holder[0]/Pin%201[0]", "."), AddHierarchyNode("Holder[0]", "Pin")
            };

            var outcome = ApplyHierarchyWithImportCount(steps, 1);

            Assert.IsTrue(outcome.Done, outcome.refusal);
            var moved = Model.transform.Find("Pin 1");
            Assert.IsNotNull(moved, "the moved node keeps the name it was seen under");
            Assert.AreEqual(survivingMesh, Identity(moved.Find("SecondPinMesh").GetComponent<MeshFilter>().sharedMesh));
            Assert.IsNull(Deep(Model.transform, "FirstPinMesh"));
            Assert.IsNull(Model.transform.Find("Holder/Pin").GetComponent<MeshFilter>(), "the new node is empty");
            var saved = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath).transform;
            Assert.IsFalse(saved.Find("Pin 1").gameObject.activeSelf);
            Assert.AreEqual(new Vector3(2, 3, 4), saved.Find("Pin 1").GetComponent<BoxCollider>().size);
            Assert.IsTrue(saved.Find("Holder/Pin").gameObject.activeSelf);
            Assert.IsNull(saved.Find("Holder/Pin").GetComponent<BoxCollider>(), "Overrides must not attach to the newly added node");
            AssertReferenceRebound(prefabPath, prefabBefore, survivingObject, Identity(moved.gameObject));
        }

        // The model with two nodes named Crate under its root, each with a mesh of its own, and a prefab of it that moves the
        // second and adds a collider to it.
        string NamesakesAndTheirPrefab()
        {
            using (var document = FbxSourceDocument.Load(Path.GetFullPath(model)))
            {
                var root = document.Scene.GetRootNode();
                Enumerable.Range(0, root.GetChildCount()).Select(i => root.GetChild(i)).Single(n => n.GetName() == "Other").SetName("Crate");
                document.Save(Path.GetFullPath(model));
            }
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            CollectionAssert.AreEquivalent(new[] { "Crate", "Holder", "Crate 1" }, Model.transform.Cast<Transform>().Select(t => t.name));
            string prefabPath = folder + "/Namesakes.prefab";
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            try
            {
                var second = instance.transform.Find("Crate 1");
                second.localPosition = new Vector3(7, 8, 9);
                second.gameObject.AddComponent<BoxCollider>().size = new Vector3(2, 3, 4);
                Assert.IsNotNull(PrefabUtility.SaveAsPrefabAsset(instance, prefabPath));
            }
            finally { UnityEngine.Object.DestroyImmediate(instance); }
            return prefabPath;
        }

        static void AssertPrefabHoldsItsNamesake(string prefabPath, string name)
        {
            var held = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath).transform.Find(name);
            Assert.IsNotNull(held, name);
            Assert.AreEqual(new Vector3(7, 8, 9), held.localPosition);
            Assert.AreEqual(new Vector3(2, 3, 4), held.GetComponent<BoxCollider>().size);
        }

        [Test]
        public void RenamingTheFirstOfTwoNamesakesLeavesTheSecondItsNameAndIds()
        {
            string prefabPath = NamesakesAndTheirPrefab();
            var second = Model.transform.Find("Crate 1");
            var (node, mesh) = (Identity(second.gameObject), Identity(second.GetComponent<MeshFilter>().sharedMesh));

            var outcome = FbxNodeRename.Apply(model, new[] { new FbxNodeRename.Change("Crate[0]", "Crate_LOD0") });

            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.IsEmpty(outcome.warnings);
            CollectionAssert.AreEquivalent(new[] { "Crate_LOD0", "Holder", "Crate 1" }, Model.transform.Cast<Transform>().Select(t => t.name));
            second = Model.transform.Find("Crate 1");
            Assert.AreEqual(node, Identity(second.gameObject));
            Assert.AreEqual(mesh, Identity(second.GetComponent<MeshFilter>().sharedMesh));
            AssertPrefabHoldsItsNamesake(prefabPath, "Crate 1");
        }

        [Test]
        public void TheSecondOfTwoNamesakesIsRenamedByTheNameTheImportShows()
        {
            string prefabPath = NamesakesAndTheirPrefab();
            var first = Identity(Model.transform.Find("Crate").gameObject);

            var outcome = FbxNodeRename.Apply(model, new[] { new FbxNodeRename.Change("Crate%201[0]", "Lid") });

            Assert.IsTrue(outcome.Done, outcome.refusal);
            CollectionAssert.AreEquivalent(new[] { "Crate", "Holder", "Lid" }, Model.transform.Cast<Transform>().Select(t => t.name));
            Assert.AreEqual(first, Identity(Model.transform.Find("Crate").gameObject));
            AssertPrefabHoldsItsNamesake(prefabPath, "Lid");
        }

        // What the import calls the second Bolt is not known, as Bolt 1 is taken: a change of the Bolts is refused for it, and
        // one of a node beside them is not.
        [Test]
        public void NamesakesBesideTheRenamedNodeNeitherStopTheRenameNorTakeNewNames()
        {
            using (var document = FbxSourceDocument.Load(Path.GetFullPath(model)))
            {
                foreach (string name in new[] { "Bolt", "Bolt", "Bolt 1" })
                    document.Scene.GetRootNode().AddChild(FbxNode.Create(document.Scene, name));
                document.Save(Path.GetFullPath(model));
            }
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);

            var outcome = FbxNodeRename.Apply(model, CrateAndHolder);

            Assert.IsTrue(outcome.Done, outcome.refusal);
            using (var document = FbxSourceDocument.Load(Path.GetFullPath(model)))
            {
                var root = document.Scene.GetRootNode();
                CollectionAssert.AreEqual(new[] { "Box", "Mount", "Other", "Bolt", "Bolt", "Bolt 1" },
                    Enumerable.Range(0, root.GetChildCount()).Select(i => root.GetChild(i).GetName()));
            }
            StringAssert.Contains("several children named 'Bolt'", FbxNodeRename.Apply(model, new[] { new FbxNodeRename.Change("Bolt[0]", "Nut") }).refusal);
        }

        [Test]
        public void MergingTheFirstOfTwoNamesakesAwayLeavesTheSecondItsNameAndIds()
        {
            string prefabPath = NamesakesAndTheirPrefab();
            var second = Model.transform.Find("Crate 1");
            var (node, mesh) = (Identity(second.gameObject), Identity(second.GetComponent<MeshFilter>().sharedMesh));

            var outcome = FbxNodeRename.MergeNodes(model, "Holder[0]/Pin[0]", new[] { "Crate[0]" });

            Assert.IsTrue(outcome.Done, outcome.refusal);
            CollectionAssert.AreEquivalent(new[] { "Holder", "Crate 1" }, Model.transform.Cast<Transform>().Select(t => t.name));
            second = Model.transform.Find("Crate 1");
            Assert.AreEqual(node, Identity(second.gameObject));
            Assert.AreEqual(mesh, Identity(second.GetComponent<MeshFilter>().sharedMesh));
            AssertPrefabHoldsItsNamesake(prefabPath, "Crate 1");
        }

        static PivotHierarchyDraft.Step AddHierarchyNode(string parent, string name)
            => new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.AddEmpty, parentPath = parent, name = name };

        static PivotHierarchyDraft.Step MoveHierarchyNode(string path, string parent)
            => new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Move, path = path, parentPath = parent };

        static PivotHierarchyDraft.Step RemoveHierarchyNode(string path)
            => new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Remove, path = path };

        static PivotHierarchyDraft.Step RenameHierarchyNode(string path, string name)
        {
            var step = new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Rename };
            step.renames.Add((path, name));
            return step;
        }

        FbxNodeRename.Outcome ApplyHierarchyWithImportCount(IReadOnlyList<PivotHierarchyDraft.Step> steps, int imports, bool staged = false)
        {
            if (staged) Assume.That(UiJob.BusyReason, Is.Null);
            FbxNodeRename.Outcome outcome = null;
            MeshAccessImportWatch.Path = model;
            MeshAccessImportWatch.Count = 0;
            try
            {
                if (staged)
                    PumpJob(FbxNodeRename.Stages(new UiJob("Hierarchy regression"), model, "Applying hierarchy",
                        () => FbxNodeRename.ApplyHierarchy(model, steps), took => outcome = took));
                else outcome = FbxNodeRename.ApplyHierarchy(model, steps);
                Assert.AreEqual(imports, MeshAccessImportWatch.Count,
                    "Actual model imports across the complete transaction; refusal: " + (outcome?.refusal ?? "none"));
            }
            finally { MeshAccessImportWatch.Path = null; }
            Assert.IsNotNull(outcome);
            return outcome;
        }

        static (string guid, long id) Identity(UnityEngine.Object value)
        {
            Assert.IsNotNull(value);
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value, out string guid, out long id));
            Assert.AreNotEqual(0, id);
            return (guid, id);
        }

        static void AssertReferenceRebound(string path, string original, (string guid, long id) before, (string guid, long id) after)
        {
            Assert.AreEqual(before.guid, after.guid, "The model's GUID is preserved");
            Assert.AreNotEqual(before.id, after.id, "The fixture must exercise a changed node FileID");
            StringAssert.Contains($"fileID: {before.id}, guid: {before.guid}", original);
            string current = File.ReadAllText(path);
            StringAssert.DoesNotContain($"fileID: {before.id}, guid: {before.guid}", current, "No reference to the old FileID remains");
            StringAssert.Contains($"fileID: {after.id}, guid: {after.guid}", current, "The consumer names the final node FileID");
        }

        string SaveMeshUser(Mesh mesh)
        {
            var user = new GameObject("Mesh user");
            string path = folder + "/MeshUser.prefab";
            try
            {
                user.AddComponent<MeshFilter>().sharedMesh = mesh;
                user.AddComponent<MeshCollider>().sharedMesh = mesh;
                Assert.IsNotNull(PrefabUtility.SaveAsPrefabAsset(user, path));
            }
            finally { UnityEngine.Object.DestroyImmediate(user); }
            return path;
        }

        string SaveSceneHolding(string prefabPath)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath), scene);
            Undo.AddComponent<SphereCollider>(Deep(instance.transform, "Pin").gameObject).radius = .25f;
            string path = folder + "/HierarchyScene.unity";
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, path));
            return path;
        }

        Dictionary<string, byte[]> SavedFiles()
        {
            AssetDatabase.SaveAssets();
            // The edited file a write under way put beside the model is not one of the project's: it is gone with the write.
            return Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Where(path => !path.EndsWith(".tmp", StringComparison.Ordinal))
                .ToDictionary(path => path, File.ReadAllBytes);
        }

        void AssertFilesUnchanged(Dictionary<string, byte[]> before)
        {
            CollectionAssert.AreEquivalent(before.Keys, Directory.GetFiles(folder, "*", SearchOption.AllDirectories), "No file was added or removed");
            foreach (var pair in before) CollectionAssert.AreEqual(pair.Value, File.ReadAllBytes(pair.Key), pair.Key + " changed");
        }

        [Test]
        public void AHierarchyDraftRefusesAnUnexpectedOriginalTree()
        {
            byte[] before = File.ReadAllBytes(model);
            var step = new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Rename };
            step.renames.Add(("Crate[0]", "Box"));
            var outcome = FbxNodeRename.ApplyHierarchy(model, new[] { step }, new[] { ".", "Wrong[0]" });
            Assert.IsFalse(outcome.Done);
            StringAssert.Contains("the model changed", outcome.refusal);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(model));
        }

        [Test]
        public void ARefusedHierarchyStepDoesNotPlanOrReadTheNextStep()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            FbxNodeRename.Outcome first = null;
            bool nextCalled = false;
            var job = FbxNodeRename.Stages(new UiJob("Hierarchy test"), model, "Removing",
                () => FbxNodeRename.ApplyHierarchy(model, new[] { RemoveHierarchyNode("Missing[0]") }), took => first = took);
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
        public void NoStepOfAStagedWriteListsTheProjectTwice()
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            string variantPath = OuterVariant();
            FbxNodeRename.Outcome outcome = null;
            using var run = FbxNodeRename.Steps(model, "Rename test", () => FbxNodeRename.Apply(model, CrateAndHolder), took => outcome = took, true);
            bool more = true;
            while (more)
            {
                int before = FileIdRebind.ReferenceIndex.Listings;
                more = run.MoveNext();
                Assert.LessOrEqual(FileIdRebind.ReferenceIndex.Listings - before, 1, "Listed again in the step at " + run.Current);
            }
            Assert.IsNotNull(outcome);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            CollectionAssert.Contains(outcome.rebound, variantPath);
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

            var outcome = FbxNodeRename.ApplyHierarchy(model, new[] { MoveHierarchyNode("Holder[0]/Pin[0]", "Crate[0]") });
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

            var outcome = FbxNodeRename.ApplyHierarchy(model, new[] { AddHierarchyNode("Holder[0]", "Group") });
            Assert.IsTrue(outcome.Done, outcome.refusal);

            var group = Deep(Model.transform, "Group");
            Assert.IsNotNull(group, "the empty node is imported");
            Assert.AreEqual("Holder", group.parent.name);
            Assert.That(Vector3.Distance(group.position, group.parent.position), Is.LessThan(1e-4f), "it stands at its parent's place");
            Assert.IsNull(group.GetComponent<MeshFilter>());
            Assert.IsNotNull(Deep(AssetDatabase.LoadAssetAtPath<GameObject>(variantPath).transform, "Pin").GetComponent<BoxCollider>(),
                "a component added to another node stays on it");
            StringAssert.Contains("cannot be empty", FbxNodeRename.ApplyHierarchy(model, new[] { AddHierarchyNode(".", " ") }).refusal);
        }

        [Test]
        public void ANodeIsRemovedWithItsChildrenUnlessAPrefabAddsToThem()
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            Deep(instance.transform, "Pin").gameObject.AddComponent<BoxCollider>();
            string variantPath = folder + "/Variant.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, variantPath);
            UnityEngine.Object.DestroyImmediate(instance);

            StringAssert.Contains("cannot remove '.'", FbxNodeRename.ApplyHierarchy(model, new[] { RemoveHierarchyNode(".") }).refusal);
            Assert.IsFalse(FbxNodeRename.ApplyHierarchy(model, new[] { RemoveHierarchyNode("Holder[0]") }).Done, "the variant's collider on Pin would be lost");
            Assert.IsNotNull(Deep(Model.transform, "Pin"), "a refused removal leaves the file as it was");

            var outcome = FbxNodeRename.ApplyHierarchy(model, new[] { RemoveHierarchyNode("Other[0]") });
            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.IsNull(Deep(Model.transform, "Other"), "the node leaves the file");
            Assert.IsNotNull(Deep(Model.transform, "Crate"));
            Assert.IsNotNull(Deep(AssetDatabase.LoadAssetAtPath<GameObject>(variantPath).transform, "Pin").GetComponent<BoxCollider>(),
                "a component added to a kept node stays on it");
        }

        [Test]
        public void AHierarchyRemovalRefusedForWhatPrefabsSetOnTheNodeDropsItWhenAsked()
        {
            // The variant adds a collider and a child to Pin and turns Pin off; a prefab built on it holds an instance of it
            // whose own constraint refers to Pin. Holder (Pin's parent) is removed; Crate keeps the variant's override.
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            var pinThere = Deep(instance.transform, "Pin");
            pinThere.gameObject.AddComponent<BoxCollider>();
            new GameObject("AddedUnderPin").transform.SetParent(pinThere, false);
            pinThere.gameObject.SetActive(false);
            Deep(instance.transform, "Crate").localScale = new Vector3(2, 2, 2);
            string variantPath = folder + "/Variant.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, variantPath);
            UnityEngine.Object.DestroyImmediate(instance);
            var outer = new GameObject("Outer");
            var held = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(variantPath));
            held.transform.SetParent(outer.transform, false);
            var look = outer.AddComponent<UnityEngine.Animations.LookAtConstraint>();
            look.AddSource(new UnityEngine.Animations.ConstraintSource { sourceTransform = Deep(held.transform, "Pin"), weight = 1 });
            string outerPath = folder + "/OuterOfVariant.prefab";
            PrefabUtility.SaveAsPrefabAsset(outer, outerPath);
            UnityEngine.Object.DestroyImmediate(outer);

            var steps = new[] { new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Remove, path = "Holder[0]" } };
            var refused = FbxNodeRename.ApplyHierarchy(model, steps);
            Assert.IsFalse(refused.Done, "what the prefabs set on Pin would be lost");
            CollectionAssert.Contains(refused.droppable, variantPath);
            Assert.IsNotNull(Deep(Model.transform, "Pin"), "a refused removal leaves the file as it was");

            var outcome = FbxNodeRename.ApplyHierarchy(model, steps, null, true);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.IsNull(Deep(Model.transform, "Holder"), "the node leaves the file");
            AssetDatabase.ImportAsset(variantPath);
            AssetDatabase.ImportAsset(outerPath);
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(variantPath);
            Assert.IsNull(Deep(variant.transform, "Pin"));
            Assert.IsNull(Deep(variant.transform, "AddedUnderPin"), "a child added to the removed node goes with it");
            Assert.IsEmpty(variant.GetComponentsInChildren<BoxCollider>(true), "a component added to it goes with it");
            Assert.AreEqual(new Vector3(2, 2, 2), Deep(variant.transform, "Crate").localScale, "an override of a kept node stays");
            StringAssert.DoesNotContain("AddedUnderPin", System.IO.File.ReadAllText(variantPath));
            var outerAsset = AssetDatabase.LoadAssetAtPath<GameObject>(outerPath);
            Assert.IsNull(outerAsset.GetComponent<UnityEngine.Animations.LookAtConstraint>().GetSource(0).sourceTransform,
                "a reference to the removed node names nothing");
            Assert.IsTrue(outcome.warnings.Exists(w => w.Contains(variantPath)), "the result says what the variant lost");
        }

        [Test]
        public void AHierarchySaveOfferIsWithheldWhileAUsingPrefabIsOpen()
        {
            Assume.That(PrefabStageUtility.GetCurrentPrefabStage(), Is.Null);
            string variantPath = SaveHierarchyVariant("UsingModel", false);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            PrefabUtility.InstantiatePrefab(Model, scene);
            string scenePath = folder + "/DirtyHierarchy.unity";
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, scenePath));
            EditorSceneManager.MarkSceneDirty(scene);
            var before = SavedFiles();
            var steps = RemoveHolder();

            var saveOnly = FbxNodeRename.ApplyHierarchy(model, steps);
            Assert.IsFalse(saveOnly.Done);
            CollectionAssert.AreEqual(new[] { scenePath }, saveOnly.unsavedScenes,
                "Saving the scene is offered when it is the only open-work blocker");
            Assert.IsEmpty(saveOnly.droppable);
            try
            {
                Assert.IsNotNull(PrefabStageUtility.OpenPrefab(variantPath));
                var blocked = FbxNodeRename.ApplyHierarchy(model, steps);
                Assert.IsFalse(blocked.Done);
                StringAssert.Contains("close it first", blocked.refusal);
                Assert.IsEmpty(blocked.unsavedScenes, "Saving cannot resolve the open Prefab Mode blocker");
                Assert.IsEmpty(blocked.droppable);
                AssertFilesUnchanged(before);
                Assert.IsTrue(scene.isDirty, "Planning never saves the scene as a side effect");
            }
            finally { StageUtility.GoToMainStage(); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AHierarchyDropOfferRequiresTheKeptNodesPlacementToBeWritable(bool overridePlacement)
        {
            // Holder leaves while Crate moves under a new Group. Both branches are checked before an offer is made.
            string variantPath = SaveHierarchyVariant("Placement", true, overridePlacement);
            var before = SavedFiles();
            var steps = RemoveHolder().Concat(new[] { AddHierarchyNode(".", "Group"), MoveHierarchyNode("Crate[0]", "Group[0]") }).ToArray();

            var refused = FbxNodeRename.ApplyHierarchy(model, steps);
            Assert.IsFalse(refused.Done);
            Assert.IsEmpty(refused.unsavedScenes);
            if (overridePlacement)
            {
                StringAssert.Contains("override the place", refused.refusal);
                Assert.IsEmpty(refused.droppable, "Removing Pin's uses cannot fix Crate's placement override");
            }
            else CollectionAssert.AreEqual(new[] { variantPath }, refused.droppable,
                "The removed node alone still offers dropping its uses");
            AssertFilesUnchanged(before);
        }

        [Test]
        public void AHierarchyGoingOnPastUsesKeepsAMovedNodesPlacementOverrideAndSaysSo()
        {
            // The tab applies with dropUses: Pin's uses leave the variant, Crate's scale override stays and is named.
            string variantPath = SaveHierarchyVariant("PlacementKept", true, true);
            var steps = RemoveHolder().Concat(new[] { AddHierarchyNode(".", "Group"), MoveHierarchyNode("Crate[0]", "Group[0]") }).ToArray();

            var outcome = FbxNodeRename.ApplyHierarchy(model, steps, null, true);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.IsTrue(outcome.warnings.Exists(w => w.Contains("override the place") && w.Contains(variantPath)),
                "the kept placement override is named: " + string.Join(" | ", outcome.warnings));
            AssetDatabase.ImportAsset(variantPath);
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(variantPath).transform;
            Assert.IsNull(Deep(variant, "Pin"), "the removed node leaves the variant");
            Assert.AreEqual(new Vector3(2, 3, 4), Deep(variant, "Crate").localScale, "the moved node keeps the variant's override");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AHierarchySecondPlanFindsNewUsesOfARemovedNode(bool dropUses)
        {
            var crate = Deep(Model.transform, "Crate");
            var crateObject = Identity(crate.gameObject);
            var crateTransform = Identity(crate);
            var crateMesh = Identity(crate.GetComponent<MeshFilter>().sharedMesh);
            var pinObject = Identity(Deep(Model.transform, "Pin").gameObject);
            byte[] modelBefore = File.ReadAllBytes(model);
            string newUse = null, untouched = null;
            byte[] newUseBefore = null, untouchedBefore = null;
            Dictionary<string, string> guids = null;
            (string guid, long id) keptVariantTransform = default;

            var outcome = HierarchyAfterWorker(() => FbxNodeRename.ApplyHierarchy(model, RemoveHolder(), null, dropUses), () =>
            {
                // Neither file existed during the first plan. A separate kept-only prefab must remain byte-for-byte intact.
                newUse = SaveHierarchyVariant("ArrivedDuringWorker", true, true);
                untouched = SaveHierarchyVariant("KeptOnly", false, true);
                newUseBefore = File.ReadAllBytes(newUse);
                untouchedBefore = File.ReadAllBytes(untouched);
                StringAssert.Contains($"fileID: {pinObject.id}, guid: {pinObject.guid}", File.ReadAllText(newUse),
                    "The fixture really saved an override of the deleted GameObject");
                StringAssert.DoesNotContain($"fileID: {pinObject.id}, guid: {pinObject.guid}", File.ReadAllText(untouched));
                guids = new[] { model, newUse, untouched }.ToDictionary(path => path, path => AssetDatabase.AssetPathToGUID(path));
                keptVariantTransform = Identity(Deep(AssetDatabase.LoadAssetAtPath<GameObject>(newUse).transform, "Crate"));
            });

            Assert.AreEqual(dropUses, outcome.Done, outcome.refusal);
            foreach (var pair in guids) Assert.AreEqual(pair.Value, AssetDatabase.AssetPathToGUID(pair.Key), pair.Key + " GUID");
            Assert.AreEqual(crateObject, Identity(Deep(Model.transform, "Crate").gameObject));
            Assert.AreEqual(crateTransform, Identity(Deep(Model.transform, "Crate")));
            Assert.AreEqual(crateMesh, Identity(Deep(Model.transform, "Crate").GetComponent<MeshFilter>().sharedMesh));
            Assert.AreEqual(keptVariantTransform, Identity(Deep(AssetDatabase.LoadAssetAtPath<GameObject>(newUse).transform, "Crate")),
                "A kept transform in the affected prefab keeps its GUID and local FileID");
            CollectionAssert.AreEqual(untouchedBefore, File.ReadAllBytes(untouched), "The kept-only prefab is not rewritten");
            Assert.IsEmpty(outcome.unsavedScenes);
            if (dropUses)
            {
                Assert.IsNull(Deep(Model.transform, "Holder"));
                CollectionAssert.Contains(outcome.rebound, newUse, "The second plan's uses reach the write and rebind");
                StringAssert.DoesNotContain($"fileID: {pinObject.id}, guid: {pinObject.guid}", File.ReadAllText(newUse),
                    "There is no dangling override of the deleted GameObject");
                Assert.IsEmpty(outcome.droppable);
                var saved = AssetDatabase.LoadAssetAtPath<GameObject>(newUse).transform;
                Assert.IsNull(Deep(saved, "Pin"));
                Assert.AreEqual(new Vector3(2, 3, 4), Deep(saved, "Crate").localScale,
                    "The kept node's override survives the same file's cleanup");
            }
            else
            {
                CollectionAssert.AreEqual(new[] { newUse }, outcome.droppable, "A late refusal carries the actionable file list");
                CollectionAssert.AreEqual(modelBefore, File.ReadAllBytes(model));
                CollectionAssert.AreEqual(newUseBefore, File.ReadAllBytes(newUse));
                Assert.AreEqual(pinObject, Identity(Deep(Model.transform, "Pin").gameObject));
            }
        }

        [Test]
        public void AHierarchySecondPlanWithoutNewUsesStillCommitsAndKeepsUnrelatedOverrides()
        {
            string kept = SaveHierarchyVariant("KeptBeforePlanning", false, true);
            byte[] before = File.ReadAllBytes(kept);
            var crate = Identity(Deep(Model.transform, "Crate"));
            var outcome = HierarchyAfterWorker(() => FbxNodeRename.ApplyHierarchy(model, RemoveHolder(), null, true), () => { });

            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.IsNull(Deep(Model.transform, "Holder"));
            Assert.AreEqual(crate, Identity(Deep(Model.transform, "Crate")));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(kept));
            Assert.IsEmpty(outcome.droppable);
            Assert.IsEmpty(outcome.unsavedScenes);
            Assert.IsFalse(outcome.warnings.Any(w => w.Contains(" lost ")), "No uses were removed");
        }

        [Test]
        public void AHierarchySecondPlanCarriesASceneSaveOfferWithoutWritingAnything()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            PrefabUtility.InstantiatePrefab(Model, scene);
            string scenePath = folder + "/BecameDirty.unity";
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, scenePath));
            var before = SavedFiles();
            var outcome = HierarchyAfterWorker(() => FbxNodeRename.ApplyHierarchy(model, RemoveHolder()), () =>
            {
                var added = new GameObject("Unsaved during the FBX edit");
                SceneManager.MoveGameObjectToScene(added, scene);
                EditorSceneManager.MarkSceneDirty(scene);
            });

            Assert.IsFalse(outcome.Done);
            StringAssert.Contains("unsaved changes", outcome.refusal);
            CollectionAssert.AreEqual(new[] { scenePath }, outcome.unsavedScenes, "The late refusal retains Save Scene & Apply");
            Assert.IsEmpty(outcome.droppable);
            AssertFilesUnchanged(before);
            Assert.IsTrue(scene.isDirty);
        }

        [Test]
        public void AHierarchySecondPlanWithADifferentSignatureRefusesWithoutAnOffer()
        {
            var before = SavedFiles();
            var steps = RemoveHolder();
            var outcome = HierarchyAfterWorker(() => FbxNodeRename.ApplyHierarchy(model, steps, null, true), () =>
                steps = new[] { new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Remove, path = "Other[0]" } });

            Assert.IsFalse(outcome.Done);
            StringAssert.Contains("changed while the FBX was edited", outcome.refusal);
            Assert.IsEmpty(outcome.droppable, "A changed plan cannot inherit a destructive continuation");
            Assert.IsEmpty(outcome.unsavedScenes);
            AssertFilesUnchanged(before);
            Assert.IsNotNull(Deep(Model.transform, "Holder"));
            Assert.IsNotNull(Deep(Model.transform, "Other"));
        }

        static PivotHierarchyDraft.Step[] RemoveHolder()
            => new[] { new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Remove, path = "Holder[0]" } };

        string SaveHierarchyVariant(string name, bool overrideRemoved, bool overrideKeptPlacement = false)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            string path = folder + "/" + name + ".prefab";
            try
            {
                if (overrideRemoved)
                {
                    var pin = Deep(instance.transform, "Pin").gameObject;
                    Undo.RecordObject(pin, "Turn off Pin");
                    pin.SetActive(false);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(pin);
                }
                if (overrideKeptPlacement)
                {
                    var crate = Deep(instance.transform, "Crate");
                    Undo.RecordObject(crate, "Scale Crate");
                    crate.localScale = new Vector3(2, 3, 4);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(crate);
                }
                Assert.IsNotNull(PrefabUtility.SaveAsPrefabAsset(instance, path));
            }
            finally { UnityEngine.Object.DestroyImmediate(instance); }
            var saved = AssetDatabase.LoadAssetAtPath<GameObject>(path).transform;
            Assert.AreEqual(!overrideRemoved, Deep(saved, "Pin").gameObject.activeSelf, "The fixture saved Pin's override");
            Assert.AreEqual(overrideKeptPlacement ? new Vector3(2, 3, 4) : Vector3.one, Deep(saved, "Crate").localScale);
            return path;
        }

        FbxNodeRename.Outcome HierarchyAfterWorker(Func<FbxNodeRename.Outcome> change, Action beforeCommit)
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            FbxNodeRename.Outcome outcome = null;
            FbxNodeRename.Outcome planned = null;
            byte[] original = File.ReadAllBytes(model);
            int plans = 0;
            using var run = FbxNodeRename.Steps(model, "Hierarchy replan regression", () =>
            {
                plans++;
                return planned = change();
            }, took => outcome = took, sliced: true);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool paused = false;
            while (clock.ElapsedMilliseconds < 60000 && run.MoveNext())
            {
                // Steps explicitly yields 0.9 after the real worker edit and before CommitPlanned. No scheduler race.
                if (run.Current == .9f) { paused = true; break; }
                System.Threading.Thread.Yield();
            }
            Assert.IsTrue(paused, "The real FBX edit reached its pre-commit boundary");
            Assert.AreEqual(1, plans);
            Assert.IsTrue(planned.Done, planned.refusal ?? "The worker edit must succeed before the late-change fixture is installed");
            Assert.IsNull(outcome, "The edit has not committed or refused yet");
            CollectionAssert.AreEqual(original, File.ReadAllBytes(model), "The worker stages its edit without writing the FBX");
            beforeCommit();
            // The steps after it read what changed in the open scenes a few ms a step, then replan and commit or refuse.
            // Some of them wait for a worker, so the bound is on the time and not on the number of steps.
            clock.Restart();
            while (run.MoveNext()) {
                Assert.Less(clock.ElapsedMilliseconds, 60000, "The write did not finish");
                System.Threading.Thread.Yield();
            }
            Assert.AreEqual(2, plans, "Both plans ran against their respective project state");
            Assert.IsNotNull(outcome);
            return outcome;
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

            StringAssert.Contains("one piece", FbxNodeRename.SplitElements(model, "Crate[0]").refusal);
            var outcome = FbxNodeRename.SplitElements(model, "Pair_LOD0[0]");
            Assert.IsTrue(outcome.Done, outcome.refusal);

            var pair = Deep(Model.transform, "Pair_LOD0");
            Assert.IsNull(pair.GetComponent<MeshFilter>(), "the node stays, without its mesh");
            var parts = new[] { "Pair_Part1_LOD0", "Pair_Part2_LOD0" }.Select(n => Deep(pair, n)).ToList();
            Assert.IsTrue(parts.All(p => p != null && p.parent == pair), "one child per piece, the LOD suffix last");
            var worldAfter = parts.SelectMany(p => p.GetComponent<MeshFilter>().sharedMesh.vertices.Select(v => p.TransformPoint(v))).ToList();
            Assert.AreEqual(worldBefore.Count, worldAfter.Count);
            foreach (var v in worldBefore)
                Assert.That(worldAfter.Min(w => Vector3.Distance(v, w)), Is.LessThan(1e-4f), "every point stays where it was");
            Assert.AreEqual(4, parts[0].GetComponent<MeshFilter>().sharedMesh.vertexCount, "each part holds its own piece");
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
            // The plank's points as the peg has them: they say how the peg stands on the plank's mesh, and how it is turned.
            List<Vector3> FromPeg() => plank.GetComponent<MeshFilter>().sharedMesh.vertices.Select(v => Deep(plank, "Peg").InverseTransformPoint(plank.TransformPoint(v))).ToList();
            var pegBefore = FromPeg();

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
            var pegAfter = FromPeg();
            Assert.AreEqual(pegBefore.Count, pegAfter.Count);
            foreach (var v in pegBefore)
                Assert.That(pegAfter.Min(w => Vector3.Distance(v, w)), Is.LessThan(1e-3f), "the child keeps its place and its turn on the part's mesh");
        }

        [TestCase(true)]
        [TestCase(false)]
        public void TurnToModelAxesIsRefusedWhereAPrefabPlacesSomethingBesideTheMeshThatTurns(bool added)
        {
            WriteModel(Path.GetFullPath(model), plank: true);
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            var plank = Deep(instance.transform, "Plank");
            if (added) plank.gameObject.AddComponent<BoxCollider>();
            else Deep(plank, "Peg").localPosition += Vector3.up;
            PrefabUtility.SaveAsPrefabAsset(instance, folder + "/Holder.prefab");
            UnityEngine.Object.DestroyImmediate(instance);

            string refusal = FbxNodeRename.AlignToBox(model, "Plank[0]", true).refusal;

            StringAssert.Contains(added ? "add an object or a collider to 'Plank'" : "override the place of a child of 'Plank'", refusal);
            StringAssert.Contains("Holder.prefab", refusal);
        }

        [Test]
        public void APartTiltedALittleFarFromTheOriginIsTurnedToTheModelsAxes()
        {
            using (var document = FbxSourceDocument.Load(Path.GetFullPath(model)))
            {
                var slab = FbxNode.Create(document.Scene, "Slab");
                slab.SetNodeAttribute(FbxStructureEdit.CreateMesh(document.Scene, "Slab", new FbxMeshData
                {
                    controlPoints = Enumerable.Range(0, 8).SelectMany(i => new double[] { (i & 1) * 20 - 10, (i & 2) * 5 - 5, (i & 4) * 10 - 20 }).ToArray(),
                    polygonSizes = new[] { 4, 4, 4, 4, 4, 4 },
                    polygonVertices = new[] { 0, 2, 3, 1, 4, 5, 7, 6, 0, 1, 5, 4, 2, 6, 7, 3, 0, 4, 6, 2, 1, 3, 7, 5 },
                }));
                slab.LclTranslation.Set(new FbxDouble3(10000, 0, 0));
                slab.LclRotation.Set(new FbxDouble3(0, 0, .3));
                document.Scene.GetRootNode().AddChild(slab);
                document.Save(Path.GetFullPath(model));
            }
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            Assert.That(Quaternion.Angle(Model.transform.rotation, Deep(Model.transform, "Slab").rotation), Is.GreaterThan(.2f));

            var outcome = FbxNodeRename.AlignToBox(model, "Slab[0]", true);

            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.That(Quaternion.Angle(Model.transform.rotation, Deep(Model.transform, "Slab").rotation), Is.LessThan(1e-2f));
        }

        [Test]
        public void PlacementsAreHeldToTheirOwnSizeHoweverFarFromTheOrigin()
        {
            FbxPolygonCopy.Affine Place(double degrees, double x)
            {
                var place = FbxPolygonCopy.Affine.Identity();
                double turn = degrees * Math.PI / 180;
                (place.linear[0], place.linear[1], place.linear[3], place.linear[4]) = (Math.Cos(turn), Math.Sin(turn), -Math.Sin(turn), Math.Cos(turn));
                place.translation[0] = x;
                return place;
            }
            Assert.IsFalse(FbxNodeRename.Same(Place(.3, 10000), Place(0, 10000)), "tilted by 0.3 degrees");
            Assert.IsTrue(FbxNodeRename.Same(Place(.3, 10000.001), Place(.3, 10000)), "a hair of the distance");
            Assert.IsFalse(FbxNodeRename.Same(Place(.3, 1), Place(.3, 1.001)));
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

            var crateBefore = WorldPoints(shown, "Crate");
            var pinBefore = WorldPoints(shown, "Pin");
            var markerBefore = Deep(shown, "Marker").position;
            var shownBox = shown.GetComponent<BoxCollider>();
            var boxBefore = (shown.TransformPoint(shownBox.center), Vector3.Scale(shown.lossyScale, shownBox.size));
            float pinX = Deep(Model.transform, "Holder").localPosition.x;

            var outcome = FbxNodeRename.BakeModelScale(model, shown);
            Assert.IsTrue(outcome.Done, outcome.refusal);

            shown = SceneManager.GetActiveScene().GetRootGameObjects()[0].transform;
            Assert.That(Vector3.Distance(shown.localScale, own), Is.LessThan(1e-5f), "the prefab holds the model at its own scale");
            Assert.That(Deep(Model.transform, "Holder").localPosition.x, Is.EqualTo(pinX * 2).Within(1e-4f), "the nodes' places grew in the file");
            foreach (var (before, after) in new[] { (crateBefore, WorldPoints(shown, "Crate")), (pinBefore, WorldPoints(shown, "Pin")) })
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

        // A size recalculated on the model's own LODGroup is an override of a length the bake makes longer in the file.
        [TestCase("Holder.prefab")]
        [TestCase("Level.unity")]
        [TestCase("Other.unity")]
        public void BakeModelScaleKeepsTheSizeSetOnTheModelsOwnLodGroup(string where)
        {
            using (var document = FbxSourceDocument.Load(Path.GetFullPath(model)))
            {
                foreach (string name in new[] { "Shell_LOD0", "Shell_LOD1" })
                {
                    var level = FbxNode.Create(document.Scene, name);
                    level.SetNodeAttribute(FbxStructureEdit.CreateMesh(document.Scene, name, new FbxMeshData
                    {
                        controlPoints = new double[] { 0, 0, 0, 100, 0, 0, 100, 100, 0, 0, 100, 0 },
                        polygonSizes = new[] { 4 }, polygonVertices = new[] { 0, 1, 2, 3 },
                    }));
                    document.Scene.GetRootNode().AddChild(level);
                }
                document.Save(Path.GetFullPath(model));
            }
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            Assert.IsNotNull(Model.GetComponentInChildren<LODGroup>(), "the import makes the group");
            float own = Model.GetComponentInChildren<LODGroup>().size;
            var (shown, plain) = ScaledLevel(2, 2, 2);
            void Set(GameObject root)
            {
                var group = root.GetComponentInChildren<LODGroup>();
                group.size = own * 3;
                group.localReferencePoint = new Vector3(0, own, 0);
                PrefabUtility.RecordPrefabInstancePropertyModifications(group);
            }
            if (where == "Holder.prefab")
                using (var contents = new PrefabUtility.EditPrefabContentsScope(folder + "/" + where)) Set(contents.prefabContentsRoot);
            else if (where == "Level.unity") Set(shown.gameObject);
            else
            {
                var other = EditorSceneManager.OpenScene(folder + "/" + where, OpenSceneMode.Additive);
                Set(other.GetRootGameObjects()[0]);
                EditorSceneManager.SaveScene(other);
                EditorSceneManager.CloseScene(other, true);
            }
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
            float Across(Transform root) => root.GetComponentInChildren<LODGroup>().size * root.localScale.x;
            Vector3 Middle(Transform root)
            {
                var group = root.GetComponentInChildren<LODGroup>();
                return group.transform.TransformPoint(group.localReferencePoint);
            }
            var before = new[] { shown, plain }.Select(t => (Across(t), Middle(t))).ToArray();
            float scale = shown.localScale.x;

            var outcome = FbxNodeRename.BakeModelScale(model, shown);
            Assert.IsTrue(outcome.Done, outcome.refusal);

            var after = new[] { Root("Shown"), Root("Plain") }.Select(t => (Across(t), Middle(t))).ToArray();
            for (int i = 0; i < 2; i++)
            {
                Assert.That(after[i].Item1, Is.EqualTo(before[i].Item1).Within(1e-3f * before[i].Item1), "the group is as large in the scene as before");
                Assert.That(Vector3.Distance(after[i].Item2, before[i].Item2), Is.LessThan(1e-3f * before[i].Item1), "around the same point");
            }
            Assert.That(Model.GetComponentInChildren<LODGroup>().size, Is.EqualTo(own * 2).Within(1e-3f * own), "the import's own size grew with the file");
            Assert.IsFalse(PrefabUtility.GetPropertyModifications(Root("Plain").gameObject).Any(m => m.target is LODGroup), "a size nothing set takes no override");
            if (where != "Other.unity") return;
            var opened = EditorSceneManager.OpenScene(folder + "/" + where, OpenSceneMode.Single).GetRootGameObjects()[0].transform;
            Assert.That(Across(opened), Is.EqualTo(own * 3 * scale).Within(1e-3f * own), "a size set in a scene not open grew in its file");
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

            var outcome = FbxNodeRename.ApplyHierarchy(model, new[] { MoveHierarchyNode("Holder[0]/Pin[0]", "Crate[0]") });
            Assert.IsFalse(outcome.Done);
            StringAssert.Contains("override the place", outcome.refusal);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(model));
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
        public void TheSidecarsMeshNamesAreRenamedTwiceWithoutTwoMeshesBecomingOne()
        {
            var data = ScriptableObject.CreateInstance<Uv2DataAsset>();
            try
            {
                foreach (string name in new[] { "Crate", "Lid" })
                {
                    data.entries.Add(new MeshUv2Entry { meshName = name });
                    data.collisionEntries.Add(new CollisionMeshEntry { sourceMeshName = name, meshGroupKey = name });
                }
                var names = new FbxNodeRename.SidecarMeshNames(data);
                Assert.IsFalse(names.Take(data, new Dictionary<string, string> { { "Crate", "Lid" } }), "foreseen under the name another mesh bears");
                CollectionAssert.AreEqual(new[] { "Crate", "Lid" }, data.entries.Select(e => e.meshName));
                Assert.IsTrue(names.Take(data, new Dictionary<string, string> { { "Crate", "Lid" }, { "Lid", "Crate" } }), "the two change places");
                CollectionAssert.AreEqual(new[] { "Lid", "Crate" }, data.entries.Select(e => e.meshName));
                Assert.IsTrue(names.Take(data, new Dictionary<string, string> { { "Crate", "Box" } }), "the import named it otherwise");
                CollectionAssert.AreEqual(new[] { "Box", "Lid" }, data.entries.Select(e => e.meshName));
                CollectionAssert.AreEqual(new[] { ("Box", "Box"), ("Lid", "Lid") }, data.collisionEntries.Select(e => (e.sourceMeshName, e.meshGroupKey)));
                Assert.IsFalse(names.Take(data, new Dictionary<string, string> { { "Crate", "Box" } }));
            }
            finally { UnityEngine.Object.DestroyImmediate(data); }
        }

        [Test]
        public void ARenameThatWaitsForANameKeptElsewhereHoldsItsOwnToo()
        {
            var data = ScriptableObject.CreateInstance<Uv2DataAsset>();
            try
            {
                foreach (string name in new[] { "A", "B", "C" }) data.entries.Add(new MeshUv2Entry { meshName = name });
                Assert.IsFalse(new FbxNodeRename.SidecarMeshNames(data).Take(data, new Dictionary<string, string> { { "A", "B" }, { "B", "C" } }));
                CollectionAssert.AreEqual(new[] { "A", "B", "C" }, data.entries.Select(e => e.meshName));
            }
            finally { UnityEngine.Object.DestroyImmediate(data); }
        }

        [Test]
        public void ASidecarChangedBetweenTheRenamesKeepsEachEntryItsOwnName()
        {
            var data = ScriptableObject.CreateInstance<Uv2DataAsset>();
            try
            {
                foreach (string name in new[] { "Crate", "Lid" }) data.entries.Add(new MeshUv2Entry { meshName = name });
                var names = new FbxNodeRename.SidecarMeshNames(data);
                Assert.IsTrue(names.Take(data, new Dictionary<string, string> { { "Crate", "Box" } }));
                data.entries.Reverse();
                names.Take(data, new Dictionary<string, string> { { "Crate", "Chest" } });
                CollectionAssert.AreEqual(new[] { "Lid", "Chest" }, data.entries.Select(e => e.meshName));
            }
            finally { UnityEngine.Object.DestroyImmediate(data); }
        }

        [Test]
        public void PlacementOverrides_ReadsOnlyPlaceOverridesOfTheAsset()
        {
            const string guid = "0123456789abcdef0123456789abcdef";
            string text = "    - target: {fileID: 400002, guid: " + guid + ", type: 3}\n      propertyPath: m_LocalPosition.x\n" +
                "    - target: {fileID: 400004, guid: " + guid + ", type: 3}\n      propertyPath: m_IsActive\n" +
                "    - target: {fileID: 400006, guid: ffffffffffffffffffffffffffffffff, type: 3}\n      propertyPath: m_LocalRotation.w\n";
            CollectionAssert.AreEqual(new long[] { 400002 }, FileIdRebind.AllIdsIn(FileIdRebind.Naming.Placement, text)[guid]);
        }
    }
}
#endif
