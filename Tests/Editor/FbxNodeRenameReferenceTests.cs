// PR943 regressions against imported temporary FBX files, actual editor change publication,
// the staged writer, persisted sidecars and nested prefab variants. No synthetic change streams.
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public partial class FbxNodeRenameTests
    {
        enum ReferenceKind { Filter, Collider, Skinned, Serialized }

        [UnityTest]
        public IEnumerator APropertyReferenceAddedAfterTheSceneWalkIsFoundForMeshFilter()
            => NewReferenceAfterWalk(ReferenceKind.Filter, false);

        [UnityTest]
        public IEnumerator APropertyReferenceAddedAfterTheSceneWalkIsFoundForMeshCollider()
            => NewReferenceAfterWalk(ReferenceKind.Collider, false);

        [UnityTest]
        public IEnumerator APropertyReferenceAddedAfterTheSceneWalkIsFoundForSkinnedMeshRenderer()
            => NewReferenceAfterWalk(ReferenceKind.Skinned, false);

        [UnityTest]
        public IEnumerator APropertyReferenceAddedAfterTheSceneWalkIsFoundInsideSerializedData()
            => NewReferenceAfterWalk(ReferenceKind.Serialized, false);

        [UnityTest]
        public IEnumerator APropertyReferenceAddedBeforeCommitIsFoundForMeshFilter()
            => NewReferenceAfterWalk(ReferenceKind.Filter, true);

        [UnityTest]
        public IEnumerator APropertyReferenceAddedBeforeCommitIsFoundForMeshCollider()
            => NewReferenceAfterWalk(ReferenceKind.Collider, true);

        [UnityTest]
        public IEnumerator APropertyReferenceAddedBeforeCommitIsFoundForSkinnedMeshRenderer()
            => NewReferenceAfterWalk(ReferenceKind.Skinned, true);

        [UnityTest]
        public IEnumerator APropertyReferenceAddedBeforeCommitIsFoundInsideSerializedData()
            => NewReferenceAfterWalk(ReferenceKind.Serialized, true);

        IEnumerator NewReferenceAfterWalk(ReferenceKind kind, bool beforeCommit)
        {
            Assume.That(UiJob.BusyReason, Is.Null);
            var scene = ReferenceScene(kind, out var component, out string property);
            var removedMesh = MeshNamed("Pin");
            var meshId = Identity(removedMesh);
            var before = SavedFiles();
            Assert.IsFalse(FbxNodeRename.SceneUses(scene, model), "The dirty scene initially has no model use to cache.");
            yield return ReferenceFrames(2); // Deliver setup/structure changes before the cache starts watching.

            FbxNodeRename.Outcome outcome = null;
            using (var run = FbxNodeRename.Steps(model, "Late reference regression",
                () => FbxNodeRename.ApplyHierarchy(model, RemoveHolder(), null, true), value => outcome = value, true))
            {
                yield return ReachReferenceBoundary(run, beforeCommit ? .9f : .3f);
                using (var changes = new PublishedPropertyChanges(scene))
                {
                    AssignReference(component, property, removedMesh);
                    yield return changes.WaitFor(component);
                    Assert.AreEqual(0, changes.StructuralEvents,
                        "Only a property event may rescue the cached answer in this regression.");
                }
                Assert.IsTrue(scene.isDirty);
                Assert.IsTrue(FbxNodeRename.SceneUses(scene, model), "The reference exists in the live scene.");
                yield return FinishReferenceRun(run);
            }

            Assert.IsNotNull(outcome);
            Assert.IsFalse(outcome.Done, "An unsaved reference to the removed mesh must be saved before a destructive write.");
            StringAssert.Contains("unsaved changes", outcome.refusal);
            CollectionAssert.AreEqual(new[] { scene.path }, outcome.unsavedScenes);
            AssertFilesUnchanged(before);
            Assert.AreEqual(meshId, Identity(ReadReference(component, property)), "The refused write leaves the live reference valid.");

            // The UI's automatic continuation saves this named scene and tries again once. Exercise that continuation's
            // real writer in one representative case: a safe pause must not turn into a permanent refusal of Apply.
            if (kind == ReferenceKind.Filter && beforeCommit)
            {
                string scenePath = scene.path;
                Assert.IsTrue(EditorSceneManager.SaveScene(scene));
                FbxNodeRename.Outcome retried = null;
                using var retry = FbxNodeRename.Steps(model, "Saved reference retry",
                    () => FbxNodeRename.ApplyHierarchy(model, RemoveHolder(), null, true), value => retried = value, true);
                yield return FinishReferenceRun(retry);
                Assert.IsNotNull(retried);
                Assert.IsTrue(retried.Done, retried.refusal);
                Assert.IsNull(Deep(Model.transform, "Pin"));
                var reopened = SceneManager.GetSceneByPath(scenePath);
                Assert.IsTrue(reopened.isLoaded);
                Assert.IsNull(reopened.GetRootGameObjects().Single().GetComponent<MeshFilter>().sharedMesh,
                    "The saved reference is intentionally dropped with the removed mesh, rather than dangling.");
                Assert.IsFalse(reopened.isDirty);
            }
        }

        [UnityTest]
        public IEnumerator RemovingTheLastReferenceDoesNotRefuseApply()
        {
            var scene = ReferenceScene(ReferenceKind.Filter, out var component, out string property);
            byte[] sceneBefore = File.ReadAllBytes(scene.path);
            var keptMeshId = Identity(MeshNamed("Crate"));
            AssignReference(component, property, MeshNamed("Pin"));
            yield return ReferenceFrames(2);
            Assert.IsTrue(FbxNodeRename.SceneUses(scene, model));
            FbxNodeRename.Outcome outcome = null;
            using (var run = FbxNodeRename.Steps(model, "Removed reference regression",
                () => FbxNodeRename.ApplyHierarchy(model, RemoveHolder(), null, true), value => outcome = value, true))
            {
                yield return ReachReferenceBoundary(run, .3f); // The full walk recorded a positive answer.
                using (var changes = new PublishedPropertyChanges(scene))
                {
                    AssignReference(component, property, null);
                    yield return changes.WaitFor(component);
                    Assert.AreEqual(0, changes.StructuralEvents);
                }
                Assert.IsFalse(FbxNodeRename.SceneUses(scene, model));
                yield return FinishReferenceRun(run);
            }
            Assert.IsNotNull(outcome);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.IsEmpty(outcome.unsavedScenes, "A stale positive answer must not require saving an unrelated dirty scene.");
            Assert.IsNull(Deep(Model.transform, "Pin"));
            Assert.AreEqual(keptMeshId, Identity(MeshNamed("Crate")));
            Assert.IsTrue(scene.isDirty, "Unrelated unsaved work is left in memory.");
            CollectionAssert.AreEqual(sceneBefore, File.ReadAllBytes(scene.path), "The scene did not need an automatic save.");
        }

        [UnityTest]
        public IEnumerator ASceneWithoutTheModelChangedAfterTheFbxIsWrittenIsNotSaved()
        {
            var scene = ReferenceScene(ReferenceKind.Filter, out _, out _);
            byte[] sceneBefore = File.ReadAllBytes(scene.path);
            byte[] fbxBefore = File.ReadAllBytes(model);
            yield return ReferenceFrames(2);
            FbxNodeRename.Outcome outcome = null;
            using (var run = FbxNodeRename.Steps(model, "Late unrelated change",
                () => FbxNodeRename.ApplyHierarchy(model, RemoveHolder(), null, true), value => outcome = value, true))
            {
                bool written = false;
                while (!written && run.MoveNext())
                {
                    written = !File.ReadAllBytes(model).SequenceEqual(fbxBefore);
                    yield return null;
                }
                Assert.IsTrue(written, "The write stops between the file saved and its import.");
                Assert.IsNull(outcome, "What follows the import is still to come.");
                // A new object drops what the write knew of the scene, which must then be read again, not taken as a user.
                Undo.RegisterCreatedObjectUndo(new GameObject("Unsaved work"), "Create unsaved work");
                yield return ReferenceFrames(2);
                yield return FinishReferenceRun(run);
            }
            Assert.IsNotNull(outcome);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.IsTrue(scene.isDirty, "The unsaved work of a scene without the model stays the user's to save.");
            CollectionAssert.AreEqual(sceneBefore, File.ReadAllBytes(scene.path));
            Assert.IsFalse(outcome.warnings.Any(warning => warning.Contains(scene.path)), string.Join("\n", outcome.warnings));
        }

        [UnityTest]
        public IEnumerator AReferenceRemovedOnlyInMemoryStillAsksToSaveTheSceneWhoseFileNamesTheModel()
        {
            var scene = ReferenceScene(ReferenceKind.Filter, out var component, out string property);
            AssignReference(component, property, MeshNamed("Pin"));
            Assert.IsTrue(EditorSceneManager.SaveScene(scene), "The saved scene names Pin.");
            var moved = new GameObject("Unsaved work");
            Undo.RegisterCreatedObjectUndo(moved, "Create unsaved work");
            Assert.IsTrue(scene.isDirty);
            yield return ReferenceFrames(2);
            var before = SavedFiles();
            FbxNodeRename.Outcome outcome = null;
            using (var run = FbxNodeRename.Steps(model, "Saved reference regression",
                () => FbxNodeRename.ApplyHierarchy(model, RemoveHolder(), null, true), value => outcome = value, true))
            {
                yield return ReachReferenceBoundary(run, .3f);
                using (var changes = new PublishedPropertyChanges(scene))
                {
                    AssignReference(component, property, null);
                    yield return changes.WaitFor(component);
                }
                Assert.IsFalse(FbxNodeRename.SceneUses(scene, model), "What is open no longer names Pin.");
                yield return FinishReferenceRun(run);
            }
            Assert.IsNotNull(outcome);
            Assert.IsFalse(outcome.Done, "Rewriting the saved file and reloading it would drop the unsaved work.");
            CollectionAssert.AreEqual(new[] { scene.path }, outcome.unsavedScenes,
                "The scene is named so that the tab saves it and runs the change again.");
            AssertFilesUnchanged(before);
            Assert.IsTrue(scene.isDirty);
            Assert.IsNotNull(moved, "The unsaved object is still in the open scene.");
            Assert.IsNotNull(Deep(Model.transform, "Pin"));
        }

        [UnityTest]
        public IEnumerator RemovingOneReferenceDoesNotHideAnotherReference()
        {
            var scene = ReferenceScene(ReferenceKind.Filter, out var first, out string property);
            var child = new GameObject("Another reference below the first witness");
            Undo.RegisterCreatedObjectUndo(child, "Create remaining reference fixture");
            Undo.SetTransformParent(child.transform, first.transform, "Parent remaining reference fixture");
            var second = Undo.AddComponent<MeshCollider>(child);
            AssignReference(first, property, MeshNamed("Pin"));
            AssignReference(second, "m_Mesh", MeshNamed("Crate"));
            yield return ReferenceFrames(2);
            var before = SavedFiles();
            FbxNodeRename.Outcome outcome = null;
            using (var run = FbxNodeRename.Steps(model, "Remaining reference regression",
                () => FbxNodeRename.ApplyHierarchy(model, RemoveHolder(), null, true), value => outcome = value, true))
            {
                yield return ReachReferenceBoundary(run, .3f);
                using (var changes = new PublishedPropertyChanges(scene))
                {
                    AssignReference(first, property, null);
                    yield return changes.WaitFor(first);
                }
                yield return FinishReferenceRun(run);
            }
            Assert.IsNotNull(outcome);
            Assert.IsFalse(outcome.Done);
            CollectionAssert.AreEqual(new[] { scene.path }, outcome.unsavedScenes,
                "Losing one witness does not prove that the whole scene stopped using the FBX.");
            AssertFilesUnchanged(before);
            Assert.AreEqual(Identity(MeshNamed("Crate")), Identity(second.sharedMesh));
        }

        [Test]
        public void ARecordedReferenceAssignedImmediatelyBeforeCommitIsFoundWithoutAnEditorUpdate()
        {
            var scene = ReferenceScene(ReferenceKind.Filter, out var component, out _);
            var before = SavedFiles();
            var removedMesh = MeshNamed("Pin");
            var outcome = HierarchyAfterWorker(() => FbxNodeRename.ApplyHierarchy(model, RemoveHolder(), null, true), () =>
            {
                // No event-pump, yield, synthetic stream or FlushUndoRecordObjects in the test. Commit must drain the
                // recorded Inspector/Undo edit before trusting the false answer obtained earlier in this same call.
                Undo.RecordObject(component, "Assign a late FBX mesh");
                ((MeshFilter)component).sharedMesh = removedMesh;
            });
            Assert.IsFalse(outcome.Done);
            StringAssert.Contains("unsaved changes", outcome.refusal);
            CollectionAssert.AreEqual(new[] { scene.path }, outcome.unsavedScenes);
            AssertFilesUnchanged(before);
            Assert.AreSame(removedMesh, ((MeshFilter)component).sharedMesh);
        }

        [UnityTest]
        public IEnumerator UndoAndRedoRefreshTheSceneAnswerBeforeTheNextEditorUpdate()
        {
            var scene = ReferenceScene(ReferenceKind.Filter, out var component, out _);
            var filter = (MeshFilter)component;
            var removedMesh = MeshNamed("Pin");
            var before = SavedFiles();
            yield return ReferenceFrames(2);
            using var cache = new ReferenceSceneCache(model);
            yield return cache.Walk();
            Assert.That(cache.Answer(scene), Is.False);

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Assign the undo/redo reference fixture");
            Undo.RecordObject(filter, "Assign the undo/redo reference fixture");
            filter.sharedMesh = removedMesh;
            Undo.FlushUndoRecordObjects();
            Undo.CollapseUndoOperations(group);
            Assert.That(cache.Answer(scene), Is.True,
                "The flushed recorded edit must be visible before ObjectChangeEvents publishes on the next update.");

            Undo.PerformUndo();
            Assert.IsNull(filter.sharedMesh);
            yield return cache.Walk();
            Assert.That(cache.Answer(scene), Is.False);

            // Redo and Apply deliberately share an editor tick. Neither a yield nor a manually published stream
            // can invalidate the negative answer for the writer; Undo.undoRedoPerformed must do so.
            Undo.PerformRedo();
            Assert.AreSame(removedMesh, filter.sharedMesh);
            FbxNodeRename.Outcome outcome;
            using (cache.Use()) outcome = FbxNodeRename.ApplyHierarchy(model, RemoveHolder(), null, true);
            Assert.IsFalse(outcome.Done);
            StringAssert.Contains("unsaved changes", outcome.refusal);
            CollectionAssert.AreEqual(new[] { scene.path }, outcome.unsavedScenes);
            AssertFilesUnchanged(before);
            Assert.AreEqual(Identity(removedMesh), Identity(filter.sharedMesh));
        }

        [Test]
        public void AReferenceAddedByTheFinalAssetSaveKeepsTheSceneSaveContinuationAndFiles()
        {
            var scene = ReferenceScene(ReferenceKind.Filter, out var component, out _);
            SaveReferenceVariant();
            // An asset of its own marks the final save: the model's sidecar may be replaced or dropped by the change's
            // own stages, and an object left behind by that would never reach the save.
            string markerPath = folder + "/FinalSaveMarker.asset";
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<Uv2DataAsset>(), markerPath);
            AssetDatabase.SaveAssets();
            var before = SavedFiles();
            var removedMesh = MeshNamed("Pin");
            var meshId = Identity(removedMesh);
            int plans = 0, saves = 0;
            bool secondPlanDone = false;
            try
            {
                var outcome = HierarchyAfterWorker(() =>
                {
                    var result = FbxNodeRename.ApplyHierarchy(model, RemoveHolder(), null, true);
                    plans++;
                    if (plans == 2) secondPlanDone = result.Done;
                    if (plans == 2 && result.Done)
                    {
                        // All saving done inside either plan has already completed. Only Running.Commit's final
                        // SaveAssets can consume this callback. The marker's change is real, so that save writes it.
                        FbxReferenceSaveHook.Arm(markerPath, () =>
                        {
                            saves++;
                            Undo.RecordObject(component, "Assign a reference from the final asset-save callback");
                            ((MeshFilter)component).sharedMesh = removedMesh;
                        });
                        var marker = AssetDatabase.LoadAssetAtPath<Uv2DataAsset>(markerPath);
                        marker.collisionAtRoot.Add("final save");
                        EditorUtility.SetDirty(marker);
                    }
                    return result;
                }, () => { });

                Assert.AreEqual(2, plans);
                Assert.IsTrue(secondPlanDone, "The plan made again before the write passed its checks");
                Assert.AreEqual(1, saves, "The real OnWillSaveAssets callback ran exactly at the final save boundary.");
                Assert.IsFalse(outcome.Done);
                StringAssert.Contains("unsaved changes", outcome.refusal);
                CollectionAssert.AreEqual(new[] { scene.path }, outcome.unsavedScenes,
                    "The final guard must retain the scene path so the UI can save it and retry automatically.");
                // The marker's own change is the save it marks; every other file is as it was.
                string markerFile = before.Keys.Single(path => path.EndsWith("FinalSaveMarker.asset", StringComparison.Ordinal));
                before[markerFile] = File.ReadAllBytes(markerFile);
                AssertFilesUnchanged(before);
                Assert.IsTrue(scene.isDirty);
                Assert.AreEqual(meshId, Identity(((MeshFilter)component).sharedMesh));
                Assert.IsNotNull(Deep(Model.transform, "Pin"));
            }
            finally { FbxReferenceSaveHook.Reset(); }
        }

        [UnityTest]
        public IEnumerator AnAnswerAskedInOneCallNeverWalksTheWholeScene()
        {
            var scene = ReferenceScene(ReferenceKind.Filter, out var component, out string property);
            AssignReference(component, property, MeshNamed("Pin"));
            yield return ReferenceFrames(2);
            using var cache = new ReferenceSceneCache(model);
            yield return cache.Walk();
            Assert.That(cache.Answer(scene), Is.True);
            int fullWalks = cache.FullWalks;
            using (var changes = new PublishedPropertyChanges(scene))
            {
                AssignReference(component, property, null);
                yield return changes.WaitFor(component);
            }
            // The witness is gone: only a whole walk could say the scene no longer uses the model. Asked in one call
            // (the plan's checks), the scene counts as using it rather than being walked there.
            Assert.That(cache.Answer(scene), Is.True);
            Assert.AreEqual(fullWalks, cache.FullWalks, "No whole-scene walk in one call.");
            // The stages read it in slices and then know.
            yield return cache.Walk();
            Assert.That(cache.Answer(scene), Is.False);
            Assert.AreEqual(fullWalks + 1, cache.FullWalks);
        }

        [UnityTest]
        public IEnumerator MoreThan256UnrelatedPropertyChangesDoNotRestartSceneWalks()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var components = new List<FbxReferenceFixture>();
            for (int i = 0; i < 300; i++)
            {
                var go = new GameObject("Unrelated " + i);
                Undo.RegisterCreatedObjectUndo(go, "Create property-edit fixture");
                components.Add(Undo.AddComponent<FbxReferenceFixture>(go));
            }
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, folder + "/ManyChanges.unity"));
            byte[] sceneBefore = File.ReadAllBytes(scene.path);
            EditorSceneManager.MarkSceneDirty(scene);
            yield return ReferenceFrames(2);
            using var cache = new ReferenceSceneCache(model);
            yield return cache.Walk();
            Assert.That(cache.Answer(scene), Is.False);
            int fullWalks = cache.FullWalks;
            Assert.Greater(fullWalks, 0, "The baseline must include a real scene walk.");

            for (int round = 0; round < 3; round++)
            {
                using (var changes = new PublishedPropertyChanges(scene))
                {
                    for (int i = 0; i < components.Count; i++)
                    {
                        using var serialized = new SerializedObject(components[i]);
                        serialized.Update();
                        serialized.FindProperty("tick").intValue = 1 + i + round * components.Count;
                        Assert.IsTrue(serialized.ApplyModifiedProperties());
                    }
                    Undo.FlushUndoRecordObjects();
                    yield return changes.WaitFor(components.Cast<Object>().ToArray());
                    Assert.AreEqual(0, changes.StructuralEvents);
                }
                yield return cache.Walk();
                Assert.That(cache.Answer(scene), Is.False);
                Assert.AreEqual(fullWalks, cache.FullWalks,
                    "300 changed components must be handled as deltas, not restart the full level walk (round " + round + ").");
            }
            FbxNodeRename.Outcome outcome;
            using (cache.Use()) outcome = FbxNodeRename.ApplyHierarchy(model, RemoveHolder(), null, true);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.IsEmpty(outcome.unsavedScenes);
            Assert.IsTrue(scene.isDirty);
            CollectionAssert.AreEqual(sceneBefore, File.ReadAllBytes(scene.path));
        }

        [Test]
        public void LateSidecarEntriesAreRemovedWithoutChangingKeptEntriesAndPrefabReferences()
        {
            string nestedPath = SaveReferenceVariant();
            string untouched = SaveMeshUser(MeshNamed("Crate"));
            byte[] untouchedBefore = File.ReadAllBytes(untouched);
            var keptMeshIds = new[] { "Crate", "Other" }.ToDictionary(name => name, name => Identity(MeshNamed(name)));
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(nestedPath);
            var crateId = Identity(Deep(variant.transform, "Crate"));
            var addedId = Identity(Deep(variant.transform, "KeptChild").gameObject);
            var colliderId = Identity(Deep(variant.transform, "Crate").GetComponent<BoxCollider>());
            var data = SidecarStore.LoadOrCreate(model);
            AddReferenceSidecarEntries(data, "Crate", "Crate[0]");
            SidecarStore.Save(data);
            var sidecarId = Identity(data);
            string uvBefore = JsonUtility.ToJson(data.entries.Single());
            string collisionBefore = JsonUtility.ToJson(data.collisionEntries.Single());
            var guids = new[] { model, nestedPath, folder + "/ReferenceOuter.prefab", untouched, SidecarStore.PathFor(model) }
                .ToDictionary(path => path, path => AssetDatabase.AssetPathToGUID(path));

            var outcome = HierarchyAfterWorker(() => FbxNodeRename.ApplyHierarchy(model, RemoveHolder(), null, true), () =>
            {
                Assert.IsNull(data.Find("Pin"), "The initial plan cannot already contain the late sidecar removal.");
                AddReferenceSidecarEntries(data, "Pin", "Holder[0]/Pin[0]");
                SidecarStore.Save(data);
                Assert.IsNotNull(SidecarStore.Load(model).Find("Pin"));
            });

            Assert.IsTrue(outcome.Done, outcome.refusal);
            data = SidecarStore.Load(model);
            Assert.AreEqual(sidecarId, Identity(data), "The sidecar is edited in place, keeping its GUID and local FileID.");
            CollectionAssert.AreEqual(new[] { "Crate" }, data.entries.Select(entry => entry.meshName));
            CollectionAssert.AreEqual(new[] { "Crate" }, data.collisionEntries.Select(entry => entry.sourceMeshName));
            Assert.AreEqual(uvBefore, JsonUtility.ToJson(data.entries.Single()));
            Assert.AreEqual(collisionBefore, JsonUtility.ToJson(data.collisionEntries.Single()));
            Assert.IsTrue(outcome.warnings.Any(w => w.Contains("Mesh Lab") && w.Contains("1 UV2") && w.Contains("1 collision")));
            foreach (var pair in guids) Assert.AreEqual(pair.Value, AssetDatabase.AssetPathToGUID(pair.Key), pair.Key + " GUID");
            foreach (var pair in keptMeshIds) Assert.AreEqual(pair.Value, Identity(MeshNamed(pair.Key)), pair.Key + " GUID/FileID");
            CollectionAssert.AreEqual(untouchedBefore, File.ReadAllBytes(untouched), "An unrelated mesh-only prefab is byte-for-byte intact.");

            variant = AssetDatabase.LoadAssetAtPath<GameObject>(nestedPath);
            Assert.AreEqual(PrefabAssetType.Variant, PrefabUtility.GetPrefabAssetType(variant));
            Assert.IsNull(Deep(variant.transform, "Holder"));
            Assert.IsNull(Deep(variant.transform, "Pin"));
            var crate = Deep(variant.transform, "Crate");
            Assert.AreEqual(crateId, Identity(crate));
            Assert.AreEqual(new Vector3(2, 3, 4), crate.localScale);
            var box = crate.GetComponent<BoxCollider>();
            Assert.AreEqual(colliderId, Identity(box));
            Assert.AreEqual(new Vector3(.25f, .5f, .75f), box.center);
            Assert.AreEqual(addedId, Identity(Deep(crate, "KeptChild").gameObject));
            var references = variant.GetComponent<FbxReferenceFixture>();
            Assert.AreEqual(keptMeshIds["Crate"], Identity(references.asset));
            Assert.IsNull(references.slots[0].asset, "The explicit reference to the removed Pin mesh is dropped.");
            Assert.AreEqual(7, references.slots[0].marker, "Other data in the same serialized record stays.");
        }

        [Test]
        public void LateSidecarEntriesStillRefuseWhenDroppingUsesWasNotRequested()
        {
            Dictionary<string, byte[]> before = null;
            var outcome = HierarchyAfterWorker(() => FbxNodeRename.ApplyHierarchy(model, RemoveHolder()), () =>
            {
                var data = SidecarStore.LoadOrCreate(model);
                AddReferenceSidecarEntries(data, "Pin", "Holder[0]/Pin[0]");
                SidecarStore.Save(data);
                before = SavedFiles();
            });
            Assert.IsFalse(outcome.Done);
            StringAssert.Contains("sidecar", outcome.refusal);
            AssertFilesUnchanged(before);
            Assert.IsNotNull(Deep(Model.transform, "Pin"));
            Assert.IsNotNull(SidecarStore.Load(model).Find("Pin"));
        }

        [Test]
        public void RemovingOneNodeKeepsSidecarForAMeshStillUsedByAnotherNode()
        {
            WriteModel(Path.GetFullPath(model), otherSharesCrate: true);
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var mesh = MeshNamed("Crate");
            Assert.AreSame(mesh, Deep(Model.transform, "Other").GetComponent<MeshFilter>().sharedMesh);
            var meshId = Identity(mesh);
            var data = SidecarStore.LoadOrCreate(model);
            AddReferenceSidecarEntries(data, "Crate", "Crate[0]");
            SidecarStore.Save(data);
            string saved = EditorJsonUtility.ToJson(data);
            var sidecarId = Identity(data);
            var steps = new[] { new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Remove, path = "Other[0]" } };

            var outcome = FbxNodeRename.ApplyHierarchy(model, steps, null, true);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.IsNull(Deep(Model.transform, "Other"));
            Assert.AreEqual(meshId, Identity(MeshNamed("Crate")));
            Assert.AreEqual(sidecarId, Identity(SidecarStore.Load(model)));
            Assert.AreEqual(saved, EditorJsonUtility.ToJson(SidecarStore.Load(model)), "Still-used mesh data must not be dropped.");
        }

        // The new file is in place when its housekeeping fails: whenever it is imported, the sidecar has to name its nodes.
        [Test]
        [Platform("Win")]
        public void TheSidecarFollowsAnFbxWhoseWriteEndsWithItsHousekeepingUndone()
        {
            var data = SidecarStore.LoadOrCreate(model);
            AddReferenceSidecarEntries(data, "Pin", "Holder[0]/Pin[0]");
            SidecarStore.Save(data);
            using (new FileStream(Path.GetFullPath(model) + ".tmp.meta", FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                Assert.Throws<FbxExport.PostCommitException>(() => FbxNodeRename.Apply(model, CrateAndHolder));
            Assert.AreEqual("Mount[0]/Pin[0]", SidecarStore.Load(model).collisionEntries.Single().sourceHierarchyPath);
        }

        Scene ReferenceScene(ReferenceKind kind, out Component component, out string property)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var go = new GameObject("Reference user");
            Undo.RegisterCreatedObjectUndo(go, "Create reference fixture");
            switch (kind)
            {
                case ReferenceKind.Filter: component = Undo.AddComponent<MeshFilter>(go); break;
                case ReferenceKind.Collider: component = Undo.AddComponent<MeshCollider>(go); break;
                case ReferenceKind.Skinned: component = Undo.AddComponent<SkinnedMeshRenderer>(go); break;
                default: component = Undo.AddComponent<FbxReferenceFixture>(go); break;
            }
            property = kind == ReferenceKind.Serialized ? "slots.Array.data[1].asset" : "m_Mesh";
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, folder + "/References.unity"));
            EditorSceneManager.MarkSceneDirty(scene);
            return scene;
        }

        Mesh MeshNamed(string name) => AssetDatabase.LoadAllAssetsAtPath(model).OfType<Mesh>().Single(mesh => mesh.name == name);

        static void AssignReference(Component component, string path, Object value)
        {
            using var serialized = new SerializedObject(component);
            serialized.Update();
            var property = serialized.FindProperty(path);
            Assert.IsNotNull(property, path);
            property.objectReferenceValue = value;
            Assert.IsTrue(serialized.ApplyModifiedProperties(), "The fixture must make a real serialized change.");
            Undo.FlushUndoRecordObjects();
        }

        static Object ReadReference(Component component, string path)
        {
            using var serialized = new SerializedObject(component);
            serialized.Update();
            return serialized.FindProperty(path).objectReferenceValue;
        }

        static IEnumerator ReferenceFrames(int count)
        {
            for (int i = 0; i < count; i++) yield return null;
        }

        static IEnumerator ReachReferenceBoundary(IEnumerator<float> run, float boundary)
        {
            double deadline = EditorApplication.timeSinceStartup + 60;
            while (run.MoveNext())
            {
                if (Mathf.Abs(run.Current - boundary) < .000001f) yield break;
                Assert.Less(EditorApplication.timeSinceStartup, deadline, "Timed out before staged boundary " + boundary);
                yield return null;
            }
            Assert.Fail("The staged writer did not reach boundary " + boundary);
        }

        static IEnumerator FinishReferenceRun(IEnumerator<float> run)
        {
            double deadline = EditorApplication.timeSinceStartup + 60;
            while (run.MoveNext())
            {
                Assert.Less(EditorApplication.timeSinceStartup, deadline, "The staged writer did not finish.");
                yield return null;
            }
        }

        // This observes Unity's publication; it does not invoke Project.Changed or manufacture a stream.
        sealed class PublishedPropertyChanges : IDisposable
        {
            readonly HashSet<int> propertyIds = new HashSet<int>();
            internal int StructuralEvents { get; private set; }
            readonly int sceneHandle;
            internal PublishedPropertyChanges(Scene scene)
            {
                sceneHandle = scene.SessionId();
                ObjectChangeEvents.changesPublished += Published;
            }

            void Published(ref ObjectChangeEventStream stream)
            {
                for (int i = 0; i < stream.length; i++)
                {
                    switch (stream.GetEventType(i))
                    {
                        case ObjectChangeKind.ChangeGameObjectOrComponentProperties:
                            stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var properties);
                            if (properties.scene.SessionId() == sceneHandle) propertyIds.Add(properties.SessionId());
                            break;
                        case ObjectChangeKind.ChangeScene:
                            stream.GetChangeSceneEvent(i, out var scene);
                            StructureIn(scene.scene);
                            break;
                        case ObjectChangeKind.CreateGameObjectHierarchy:
                            stream.GetCreateGameObjectHierarchyEvent(i, out var created);
                            StructureIn(created.scene);
                            break;
                        case ObjectChangeKind.ChangeGameObjectStructureHierarchy:
                            stream.GetChangeGameObjectStructureHierarchyEvent(i, out var hierarchy);
                            StructureIn(hierarchy.scene);
                            break;
                        case ObjectChangeKind.ChangeGameObjectStructure:
                            stream.GetChangeGameObjectStructureEvent(i, out var structure);
                            StructureIn(structure.scene);
                            break;
                        case ObjectChangeKind.ChangeGameObjectParent:
                            stream.GetChangeGameObjectParentEvent(i, out var parent);
                            StructureIn(parent.previousScene);
                            if (parent.previousScene != parent.newScene) StructureIn(parent.newScene);
                            break;
                        case ObjectChangeKind.DestroyGameObjectHierarchy:
                            stream.GetDestroyGameObjectHierarchyEvent(i, out var destroyed);
                            StructureIn(destroyed.scene);
                            break;
                        case ObjectChangeKind.UpdatePrefabInstances:
                            stream.GetUpdatePrefabInstancesEvent(i, out var instances);
                            StructureIn(instances.scene);
                            break;
                    }
                }
            }

            void StructureIn(Scene scene)
            {
                if (scene.SessionId() == sceneHandle) StructuralEvents++;
            }

            internal IEnumerator WaitFor(params Object[] objects)
            {
                var ids = objects.Select(value => value.SessionId()).ToArray();
                for (int frame = 0; frame < 60 && ids.Any(id => !propertyIds.Contains(id)); frame++) yield return null;
                foreach (int id in ids) Assert.IsTrue(propertyIds.Contains(id), "Unity did not publish the property edit of instance " + id);
            }

            public void Dispose() => ObjectChangeEvents.changesPublished -= Published;
        }

        sealed class ReferenceSceneCache : IDisposable
        {
            const BindingFlags Methods = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            readonly object cache;
            readonly Type type = typeof(FbxNodeRename).GetNestedType("Project", BindingFlags.NonPublic);

            internal ReferenceSceneCache(string path)
                => cache = Activator.CreateInstance(type, Methods, null, new object[] { path }, null);
            object Call(string name, params object[] args) => type.GetMethod(name, Methods).Invoke(cache, args);
            internal bool? Answer(Scene scene) => (bool?)Call("Answer", scene);
            internal IDisposable Use() => (IDisposable)Call("Use");
            internal int FullWalks => (int)type.GetProperty("SceneWalks", Methods).GetValue(cache);
            internal IEnumerator Walk()
            {
                using var walk = (IEnumerator<float>)Call("CheckScenes");
                double deadline = EditorApplication.timeSinceStartup + 60;
                while (walk.MoveNext())
                {
                    Assert.Less(EditorApplication.timeSinceStartup, deadline, "The scene cache did not finish its queued work.");
                    yield return null;
                }
            }
            public void Dispose() => ((IDisposable)cache).Dispose();
        }

        void AddReferenceSidecarEntries(Uv2DataAsset data, string name, string path)
        {
            var mesh = MeshNamed(name);
            Undo.RecordObject(data, "Create sidecar regression data");
            data.Set(new MeshUv2Entry
            {
                meshName = name, schemaVersion = Uv2DataAsset.CurrentSchemaVersion, targetUvChannel = 1,
                sourceFingerprint = MeshFingerprint.Compute(mesh), vertPositions = mesh.vertices,
                uv2 = Enumerable.Range(0, mesh.vertexCount).Select(i => new Vector2(.1f * i, .25f)).ToArray(),
            });
            data.collisionEntries.Add(new CollisionMeshEntry
            {
                sourceMeshName = name, meshGroupKey = name, sourceHierarchyPath = path,
                sourceFingerprint = MeshFingerprint.Compute(mesh), allPositions = mesh.vertices,
                allTriangles = mesh.triangles, positionOffsets = new[] { 0 }, triangleOffsets = new[] { 0 },
            });
        }

        string SaveReferenceVariant()
        {
            var outer = new GameObject("Reference outer");
            Undo.RegisterCreatedObjectUndo(outer, "Create nested prefab fixture");
            var nested = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            Undo.SetTransformParent(nested.transform, outer.transform, "Nest model");
            string outerPath = folder + "/ReferenceOuter.prefab";
            try { Assert.IsNotNull(PrefabUtility.SaveAsPrefabAsset(outer, outerPath)); }
            finally { Object.DestroyImmediate(outer); }

            var variant = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(outerPath));
            string path = folder + "/ReferenceVariant.prefab";
            try
            {
                var crate = Deep(variant.transform, "Crate");
                Undo.RecordObject(crate, "Override kept node");
                crate.localScale = new Vector3(2, 3, 4);
                PrefabUtility.RecordPrefabInstancePropertyModifications(crate);
                var box = Undo.AddComponent<BoxCollider>(crate.gameObject);
                Undo.RecordObject(box, "Configure kept collider");
                box.center = new Vector3(.25f, .5f, .75f);
                PrefabUtility.RecordPrefabInstancePropertyModifications(box);
                var added = new GameObject("KeptChild");
                Undo.RegisterCreatedObjectUndo(added, "Add kept child");
                Undo.SetTransformParent(added.transform, crate, "Parent kept child");
                var references = Undo.AddComponent<FbxReferenceFixture>(variant);
                using (var serialized = new SerializedObject(references))
                {
                    serialized.Update();
                    serialized.FindProperty("asset").objectReferenceValue = MeshNamed("Crate");
                    serialized.FindProperty("slots.Array.data[0].asset").objectReferenceValue = MeshNamed("Pin");
                    serialized.FindProperty("slots.Array.data[0].marker").intValue = 7;
                    Assert.IsTrue(serialized.ApplyModifiedProperties());
                }
                Assert.IsNotNull(PrefabUtility.SaveAsPrefabAsset(variant, path));
            }
            finally { Object.DestroyImmediate(variant); }
            return path;
        }
    }

    // Test-only save callback, armed for one generated asset path and consumed before invoking its action. An unrelated
    // save always passes through unchanged; finally blocks remove the hook even when an assertion or the writer fails.
    sealed class FbxReferenceSaveHook : AssetModificationProcessor
    {
        static string watchedPath;
        static Action saving;

        internal static void Arm(string path, Action callback)
        {
            watchedPath = path;
            saving = callback;
        }

        internal static void Reset()
        {
            watchedPath = null;
            saving = null;
        }

        static string[] OnWillSaveAssets(string[] paths)
        {
            if (saving == null || !paths.Contains(watchedPath, StringComparer.OrdinalIgnoreCase)) return paths;
            var callback = saving;
            Reset();
            callback();
            return paths;
        }
    }
}
#endif
