// A real importer/serialization regression for PR #900's deliberately deferred implicit nested objects.
// No hand-written YAML is imported: every input is made by Unity and the FBX SDK in an owned temp folder.
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public class FbxNestedPrefabDropTests
    {
        const string Subject = "Subject";
        const string Payload = "Payload";
        const string VariantChild = "AddedInVariant";
        const string SceneChild = "AddedInScene";
        static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(5);
        static readonly ImportAssetOptions ForcedImport = ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport;
        readonly List<string> logs = new List<string>();
        readonly List<Use> removedUses = new List<Use>();
        readonly List<GlobalObjectId> removedObjects = new List<GlobalObjectId>();
        string folder, model, leaf, payload, bridge, outer, variant, scenePath, artifacts;
        string modelName, bridgeLost, bridgeKept, outerLost, outerKept;
        Scene fixtureScene, activeBefore;
        SerializationMode serializationBefore;
        bool restoreSettings;
        Dictionary<string, string> guids, retained;
        Dictionary<string, byte[]> untouched;

        sealed class Use
        {
            internal string file, guid, property;
            internal long target, added;
        }

        [SetUp]
        public void SetUp()
        {
            artifacts = null;
            folder = null;
            fixtureScene = default;
            restoreSettings = false;
            // A filtered isolated run treats a skipped fixture as failure; an interactive run must not interrupt a job.
            Assume.That(UiJob.BusyReason, Is.Null);
            Assume.That(PrefabStageUtility.GetCurrentPrefabStage(), Is.Null);
            activeBefore = SceneManager.GetActiveScene();
            serializationBefore = EditorSettings.serializationMode;
            restoreSettings = true;
            EditorSettings.serializationMode = SerializationMode.ForceText;
            folder = "Assets/MeshLabNestedDrop_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            model = folder + "/model.fbx";
            leaf = folder + "/Leaf.prefab";
            payload = folder + "/Payload.prefab";
            bridge = folder + "/Bridge.prefab";
            outer = folder + "/Outer.prefab";
            variant = folder + "/Variant.prefab";
            scenePath = folder + "/NestedDrop.unity";
            // The runner's own scene is untitled and changed, and the editor refuses a second untitled scene beside it:
            // the scene starts as an empty file and opens additively.
            System.IO.File.WriteAllText(scenePath, "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n");
            AssetDatabase.ImportAsset(scenePath);
            fixtureScene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            SceneManager.SetActiveScene(fixtureScene);
            logs.Clear();
            removedUses.Clear();
            removedObjects.Clear();
            Application.logMessageReceived += CaptureLog;
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                if (!string.IsNullOrEmpty(artifacts))
                {
                    SaveEvidence("final");
                    // The runner's workspace is cleaned after the job: a failure prints what the files held around the write.
                    if (TestContext.CurrentContext.Result.Outcome.Status == NUnit.Framework.Interfaces.TestStatus.Failed) PrintEvidence();
                }
            }
            finally
            {
                Application.logMessageReceived -= CaptureLog;
                try
                {
                    CloseFixtureScene();
                    if (activeBefore.IsValid() && activeBefore.isLoaded) SceneManager.SetActiveScene(activeBefore);
                    if (!string.IsNullOrEmpty(folder)) AssetDatabase.DeleteAsset(folder);
                }
                finally
                {
                    if (restoreSettings) EditorSettings.serializationMode = serializationBefore;
                }
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RemovingNestedInstancePreservesLiveReferencesAndNeighbors(bool removeUnusedOverrides)
        {
            // The scene's files before and after the drop; set the variable to keep them past the test project.
            string evidenceRoot = Environment.GetEnvironmentVariable("MESHLAB_NESTED_DROP_ARTIFACTS");
            if (string.IsNullOrEmpty(evidenceRoot)) evidenceRoot = Path.Combine("Temp", "MeshLabNestedDrop", Guid.NewGuid().ToString("N"));
            artifacts = Path.GetFullPath(Path.Combine(evidenceRoot, removeUnusedOverrides ? "cleanup" : "without-cleanup"));
            Directory.CreateDirectory(artifacts);
            BuildFixture();
            AssertFixtureAndCapture();
            SaveEvidence("before");
            CloseFixtureScene();

            var beforeRefusal = Files().ToDictionary(path => path, File.ReadAllBytes);
            var steps = new[] { new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Remove, path = "Holder[0]" } };
            var refused = FbxNodeRename.ApplyHierarchy(model, steps);
            Assert.IsFalse(refused.Done, "The real hierarchy operation must first refuse the added nested instance");
            CollectionAssert.Contains(refused.droppable, bridge);
            foreach (var pair in beforeRefusal) CollectionAssert.AreEqual(pair.Value, File.ReadAllBytes(pair.Key), "Refusal wrote " + pair.Key);

            var outcome = FbxNodeRename.ApplyHierarchy(model, steps, null, true);
            File.WriteAllText(Path.Combine(artifacts, "operation.txt"),
                "Unity: " + Application.unityVersion + "\nDone: " + outcome.Done + "\nRefusal: " + outcome.refusal
                + "\nRebound:\n" + string.Join("\n", outcome.rebound) + "\nWarnings:\n" + string.Join("\n", outcome.warnings));
            SaveEvidence("after-apply");
            Assert.IsTrue(outcome.Done, outcome.refusal);

            // Two independent cases: a failure before cleanup must not prevent the cleanup case from running.
            // Both capture the raw import. The second case then exercises the actual public cleanup API, not a YAML repair.
            ReimportAndOpen();
            SaveEvidence("raw-reimport-1");
            if (!removeUnusedOverrides) AssertSafe("raw import", false);
            if (removeUnusedOverrides)
            {
                CleanupAssetsAndScene();
                SaveEvidence("after-cleanup-save");
                ReimportAndOpen();
                SaveEvidence("cleanup-reimport-1");
                AssertSafe("cleanup import", true);
            }

            // Inspect fresh objects, never the pre-import C# wrappers, and repeat after another forced import/reopen.
            ReimportAndOpen();
            SaveEvidence("reimport-2");
            AssertSafe("second forced import", removeUnusedOverrides);
            if (removeUnusedOverrides)
            {
                var cleanBefore = CaptureStates();
                CleanupAssetsAndScene();
                ReimportAndOpen();
                AssertStatesEqual(cleanBefore, CaptureStates(), "Repeated cleanup changed live data");
                AssertSafe("repeated cleanup", true);
            }
        }

        void BuildFixture()
        {
            FbxNodeRenameTests.WriteModel(Path.GetFullPath(model));
            AssetDatabase.ImportAsset(model, ForcedImport);
            modelName = Asset(model).name;
            Assert.AreEqual(PrefabAssetType.Model, PrefabUtility.GetPrefabAssetType(Asset(model)));

            MakePrefab(leaf, "Leaf", root => NewChild("LeafOnly", root.transform));
            MakePrefab(payload, Payload, root =>
            {
                foreach (string name in new[] { "PropertyOnly", "ScenePropertyOnly", "AddedTarget", "SceneAddedTarget", "ReferenceTarget" })
                    NewChild(name, root.transform);
                var sourceCollider = Undo.AddComponent<SphereCollider>(root.transform.Find("ReferenceTarget").gameObject);
                Undo.RecordObject(sourceCollider, "Configure temporary source collider");
                sourceCollider.radius = 0.375f;
                Attach(leaf, root.transform);
            });

            MakePrefab(bridge, "Bridge", root =>
            {
                var imported = Attach(model, root.transform);
                Attach(payload, Require(imported.transform, "Holder/Pin"));
                Attach(payload, Require(imported.transform, "Crate"));
            });
            bridgeLost = modelName + "/Holder/Pin/" + Payload;
            bridgeKept = modelName + "/Crate/" + Payload;
            MakePrefab(outer, "Outer", root =>
            {
                Attach(bridge, root.transform);
                NewChild("VariantObserver", root.transform);
                var neighbor = NewChild("UnaffectedNeighbor", root.transform);
                neighbor.transform.localPosition = new Vector3(61, 62, 63);
                Undo.AddComponent<BoxCollider>(neighbor).size = new Vector3(4, 5, 6);
            });
            outerLost = Asset(bridge).name + "/" + bridgeLost;
            outerKept = Asset(bridge).name + "/" + bridgeKept;

            var instance = Instantiate(outer);
            try
            {
                SetUses(instance.transform, false);
                SetConstraint(Require(instance.transform, "VariantObserver").gameObject,
                    Require(instance.transform, outerLost + "/ReferenceTarget"), Require(instance.transform, outerKept + "/ReferenceTarget"));
                SavePrefab(instance, variant);
            }
            finally { Object.DestroyImmediate(instance); }
            Assert.AreEqual(PrefabAssetType.Variant, PrefabUtility.GetPrefabAssetType(Asset(variant)));
            Assert.AreEqual(Asset(outer), PrefabUtility.GetCorrespondingObjectFromSource(Asset(variant)));

            var subject = Instantiate(variant);
            Undo.RecordObject(subject, "Name temporary scene instance");
            subject.name = Subject;
            PrefabUtility.RecordPrefabInstancePropertyModifications(subject);
            SetUses(subject.transform, true);
            var observer = NewRoot("SceneObserver");
            SetConstraint(observer, Require(subject.transform, outerLost + "/ReferenceTarget"), Require(subject.transform, outerKept + "/ReferenceTarget"));
            var unrelated = NewRoot("UnrelatedSceneNeighbor");
            unrelated.transform.localPosition = new Vector3(71, 72, 73);
            Undo.AddComponent<BoxCollider>(unrelated).size = new Vector3(7, 8, 9);
            Assert.IsTrue(EditorSceneManager.SaveScene(fixtureScene, scenePath));
            ReimportAndOpen();
        }

        void SetUses(Transform root, bool scene)
        {
            foreach (bool lost in new[] { true, false })
            {
                var target = Require(root, lost ? outerLost : outerKept);
                float marker = (scene ? 30 : 10) + (lost ? 0 : 10);
                var propertyOnly = Require(target, scene ? "ScenePropertyOnly" : "PropertyOnly");
                Undo.RecordObject(propertyOnly, "Override temporary implicit child");
                propertyOnly.localPosition = new Vector3(marker + 1, marker + 2, marker + 3);
                PrefabUtility.RecordPrefabInstancePropertyModifications(propertyOnly);
                if (!scene)
                {
                    var recursive = Require(target, "Leaf/LeafOnly");
                    Undo.RecordObject(recursive, "Override recursive implicit child");
                    recursive.localScale = new Vector3(2, 3, 4);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(recursive);
                }
                var addedTarget = Require(target, scene ? "SceneAddedTarget" : "AddedTarget");
                var collider = Undo.AddComponent<BoxCollider>(addedTarget.gameObject);
                Undo.RecordObject(collider, "Configure added collider");
                collider.center = new Vector3(marker, marker + 1, marker + 2);
                collider.size = new Vector3(2, 3, 4);
                collider.isTrigger = true;
                PrefabUtility.RecordPrefabInstancePropertyModifications(collider);
                var child = NewChild(scene ? SceneChild : VariantChild, addedTarget);
                NewChild("Grandchild", child.transform);
                Undo.AddComponent<SphereCollider>(child).radius = 0.625f;
            }
        }

        void AssertFixtureAndCapture()
        {
            foreach (string path in new[] { leaf, payload, bridge, outer })
                Assert.AreEqual(PrefabAssetType.Regular, PrefabUtility.GetPrefabAssetType(Asset(path)), path);
            var subject = SceneSubject();
            Assert.AreEqual(Asset(variant), PrefabUtility.GetCorrespondingObjectFromSource(subject));
            Assert.IsTrue(PrefabUtility.IsPartOfPrefabInstance(Require(Asset(bridge).transform, bridgeLost).gameObject));
            Assert.AreEqual(Asset(payload), PrefabUtility.GetCorrespondingObjectFromOriginalSource(Require(Asset(bridge).transform, bridgeLost).gameObject));

            // The critical precondition is absence in the containing Bridge/Outer, even when a later variant materializes a child.
            foreach (string child in new[] { "PropertyOnly", "ScenePropertyOnly", "AddedTarget", "SceneAddedTarget", "ReferenceTarget", "Leaf/LeafOnly" })
            {
                AssertImplicit(bridge, Require(Asset(bridge).transform, bridgeLost + "/" + child));
                AssertImplicit(outer, Require(Asset(outer).transform, outerLost + "/" + child));
            }
            CapturePropertyUse(variant, outer, Require(Asset(variant).transform, outerLost + "/PropertyOnly"), "m_LocalPosition.x", true);
            CapturePropertyUse(variant, outer, Require(Asset(variant).transform, outerLost + "/Leaf/LeafOnly"), "m_LocalScale.x", true);
            CapturePropertyUse(scenePath, variant, Require(subject.transform, outerLost + "/ScenePropertyOnly"), "m_LocalPosition.x", true);
            foreach (bool component in new[] { true, false })
            {
                CaptureAddedUse(variant, outer, Require(Asset(variant).transform, outerLost + "/AddedTarget"), component);
                CaptureAddedUse(scenePath, variant, Require(subject.transform, outerLost + "/SceneAddedTarget"), component);
            }

            // Prove the expected additions and references exist after save/reopen, before attributing later absence to Drop.
            Assert.IsNotNull(Require(Asset(variant).transform, outerLost + "/AddedTarget").GetComponent<BoxCollider>());
            Assert.IsNotNull(Require(subject.transform, outerLost + "/SceneAddedTarget").GetComponent<BoxCollider>());
            Assert.IsTrue(PrefabUtility.GetAddedComponents(subject).Any(a => a.instanceComponent is BoxCollider));
            AssertConstraint(Require(Asset(variant).transform, "VariantObserver").GetComponent<LookAtConstraint>(),
                Require(Asset(variant).transform, outerLost + "/ReferenceTarget"), Require(Asset(variant).transform, outerKept + "/ReferenceTarget"));
            AssertConstraint(SceneRoot("SceneObserver").GetComponent<LookAtConstraint>(),
                Require(subject.transform, outerLost + "/ReferenceTarget"), Require(subject.transform, outerKept + "/ReferenceTarget"));
            foreach (var pair in Roots())
            {
                AssertNoMissingReferences(pair.Value, pair.Key + " baseline");
                foreach (var t in pair.Value.GetComponentsInChildren<Transform>(true).Where(t => IsRemoved(t, pair.Value.transform)))
                    foreach (var obj in t.GetComponents<Component>().Cast<Object>().Prepend(t.gameObject))
                    {
                        var id = GlobalObjectId.GetGlobalObjectIdSlow(obj);
                        Assert.AreNotEqual(0UL, id.targetObjectId, "A deleted object's identity must be resolvable before the edit");
                        Assert.AreEqual(obj, GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id));
                        removedObjects.Add(id);
                    }
            }
            guids = Files().Where(p => !p.EndsWith(".meta", StringComparison.Ordinal)).ToDictionary(p => p, AssetDatabase.AssetPathToGUID);
            untouched = new[] { leaf, leaf + ".meta", payload, payload + ".meta" }.ToDictionary(p => p, File.ReadAllBytes);
            retained = CaptureStates();
            File.WriteAllLines(Path.Combine(artifacts, "retained-before.tsv"), retained.OrderBy(p => p.Key).Select(p => p.Key + "\t" + p.Value));
            File.WriteAllLines(Path.Combine(artifacts, "removed-before.txt"), removedObjects.Select(id => id.ToString()));
        }

        static void AssertImplicit(string file, Transform target)
        {
            string yaml = File.ReadAllText(file);
            foreach (var obj in new Object[] { target.gameObject, target })
            {
                var identity = Identity(obj);
                Assert.AreEqual(AssetDatabase.AssetPathToGUID(file), identity.guid, "Implicit object's identity must belong to the containing prefab");
                Assert.IsFalse(HasDocument(yaml, identity.id), file + " unexpectedly materialized " + obj.name + "/" + obj.GetType().Name);
                var original = PrefabUtility.GetCorrespondingObjectFromOriginalSource(obj);
                Assert.IsNotNull(original);
                var source = Identity(original);
                Assert.IsFalse(HasCorrespondingDocument(yaml, source.guid, source.id), file + " has a stripped document for " + obj.name + "/" + obj.GetType().Name);
            }
        }

        void CapturePropertyUse(string file, string sourcePath, Transform instance, string property, bool implicitTarget)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromSourceAtPath(instance, sourcePath);
            Assert.IsNotNull(source, "The target must really come from " + sourcePath);
            var id = Identity(source);
            Assert.AreEqual(AssetDatabase.AssetPathToGUID(sourcePath), id.guid);
            string yaml = File.ReadAllText(file);
            Assert.IsTrue(HasPropertyUse(yaml, id.guid, id.id, property), file + " did not save the intended override");
            if (implicitTarget) Assert.IsFalse(HasCorrespondingDocument(yaml, id.guid, id.id), file + " materialized the property-only target");
            removedUses.Add(new Use { file = file, guid = id.guid, target = id.id, property = property });
        }

        void CaptureAddedUse(string file, string sourcePath, Transform instance, bool component)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromSourceAtPath(component ? (Object)instance.gameObject : instance, sourcePath);
            Assert.IsNotNull(source);
            var id = Identity(source);
            Assert.AreEqual(AssetDatabase.AssetPathToGUID(sourcePath), id.guid);
            string yaml = File.ReadAllText(file);
            var match = Regex.Match(yaml, @"(?m)^    - targetCorrespondingSourceObject: \{fileID: " + id.id
                + @", guid: " + id.guid + @", type: \d+\}\r?\n(?:      [^\r\n]*\r?\n)*?      addedObject: \{fileID: (-?\d+)\}", RegexOptions.None, MatchTimeout);
            Assert.IsTrue(match.Success, "The fixture did not serialize the added " + (component ? "component" : "GameObject") + " override for " + file);
            long added = long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            Assert.IsTrue(HasDocument(yaml, added), "The added object must have a real document before removal");
            removedUses.Add(new Use { file = file, guid = id.guid, target = id.id, added = added });
        }

        void AssertSafe(string phase, bool cleaned)
        {
            foreach (var pair in guids) Assert.AreEqual(pair.Value, AssetDatabase.AssetPathToGUID(pair.Key), phase + ": GUID " + pair.Key);
            foreach (var pair in untouched) CollectionAssert.AreEqual(pair.Value, File.ReadAllBytes(pair.Key), phase + ": nested source changed " + pair.Key);
            Assert.IsNull(Asset(model).transform.Find("Holder"), phase + ": FBX Holder survived");
            foreach (var pair in Roots())
            {
                Assert.IsFalse(pair.Value.GetComponentsInChildren<Transform>(true).Any(t => IsRemoved(t, pair.Value.transform)), phase + ": removed hierarchy loaded in " + pair.Key);
                AssertNoMissingReferences(pair.Value, phase + ": " + pair.Key);
            }
            foreach (var id in removedObjects)
                Assert.IsTrue(GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) == null, phase + ": deleted object still resolves " + id);
            AssertStatesEqual(retained, CaptureStates(), phase + ": a neighbor or its GUID/FileID changed");
            var savedVariant = Asset(variant).transform;
            AssertConstraint(Require(savedVariant, "VariantObserver").GetComponent<LookAtConstraint>(), null, Require(savedVariant, outerKept + "/ReferenceTarget"));
            AssertConstraint(SceneRoot("SceneObserver").GetComponent<LookAtConstraint>(), null, Require(SceneSubject().transform, outerKept + "/ReferenceTarget"));
            foreach (var root in new[] { savedVariant, SceneSubject().transform })
            {
                var kept = Require(root, outerKept);
                Assert.AreEqual(new Vector3(21, 22, 23), Require(kept, "PropertyOnly").localPosition);
                Assert.AreEqual(new Vector3(2, 3, 4), Require(kept, "Leaf/LeafOnly").localScale);
                Assert.IsNotNull(Require(kept, "AddedTarget/" + VariantChild + "/Grandchild"));
                Assert.IsNotNull(Require(kept, "AddedTarget").GetComponent<BoxCollider>());
            }
            Assert.AreEqual(new Vector3(41, 42, 43), Require(SceneSubject().transform, outerKept + "/ScenePropertyOnly").localPosition);
            Assert.IsNotNull(Require(SceneSubject().transform, outerKept + "/SceneAddedTarget/" + SceneChild + "/Grandchild"));
            if (!cleaned) return; // Persisted unused metadata alone is not a live-data failure.
            foreach (var use in removedUses)
            {
                string yaml = File.ReadAllText(use.file);
                Assert.IsFalse(HasTargetUse(yaml, use.guid, use.target), phase + ": Remove Unused Overrides left an unused override in " + use.file);
                if (use.added == 0) continue;
                Assert.IsFalse(HasDocument(yaml, use.added), phase + ": orphan added-object/component document remains in " + use.file);
                Assert.IsFalse(yaml.Contains("targetCorrespondingSourceObject: {fileID: " + use.target + ", guid: " + use.guid),
                    phase + ": orphan addition remains in " + use.file);
            }
        }

        Dictionary<string, string> CaptureStates()
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in Roots())
            {
                bool scene = pair.Key.StartsWith("scene:", StringComparison.Ordinal);
                foreach (var t in pair.Value.GetComponentsInChildren<Transform>(true))
                {
                    if (IsRemoved(t, pair.Value.transform)) continue;
                    string path = pair.Key + "/" + Relative(t, pair.Value.transform);
                    result[path + "/GameObject"] = ObjectIdentity(t.gameObject, scene) + "|" + t.name + "|" + t.gameObject.activeSelf;
                    result[path + "/Transform"] = ObjectIdentity(t, scene) + "|" + Vector(t.localPosition) + "|" + Rotation(t.localRotation) + "|" + Vector(t.localScale);
                    int ordinal = 0;
                    foreach (var component in t.GetComponents<Component>())
                    {
                        Assert.IsNotNull(component, path + " has a missing component");
                        string value = ObjectIdentity(component, scene);
                        if (component is BoxCollider box) value += "|" + Vector(box.center) + "|" + Vector(box.size) + "|" + box.isTrigger;
                        if (component is SphereCollider sphere) value += "|" + sphere.radius.ToString("R", CultureInfo.InvariantCulture);
                        if (component is MeshFilter filter)
                        {
                            Assert.IsNotNull(filter.sharedMesh, path + " lost its mesh");
                            value += "|" + ObjectIdentity(filter.sharedMesh, false) + "|" + filter.sharedMesh.vertexCount + "|" + filter.sharedMesh.subMeshCount;
                        }
                        result[path + "/" + component.GetType().FullName + "/" + ordinal++] = value;
                    }
                }
            }
            return result;
        }

        Dictionary<string, GameObject> Roots()
        {
            var result = new Dictionary<string, GameObject>();
            foreach (string path in new[] { model, leaf, payload, bridge, outer, variant }) result[path] = Asset(path);
            foreach (var root in fixtureScene.GetRootGameObjects()) result["scene:" + root.name] = root;
            return result;
        }

        static bool IsRemoved(Transform target, Transform root)
        {
            for (var t = target; t != null; t = t.parent)
            {
                if (t.name == "Holder") return true;
                if (t == root) break;
            }
            return false;
        }

        static void AssertStatesEqual(Dictionary<string, string> expected, Dictionary<string, string> actual, string message)
        {
            CollectionAssert.AreEquivalent(expected.Keys, actual.Keys, message + " (object/component set)");
            foreach (var pair in expected) Assert.AreEqual(pair.Value, actual[pair.Key], message + ": " + pair.Key);
        }

        static void AssertNoMissingReferences(GameObject root, string label)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                foreach (var obj in t.GetComponents<Component>().Cast<Object>().Prepend(t.gameObject))
                {
                    Assert.IsNotNull(obj, label + ": missing script/component at " + t.name);
                    using var serialized = new SerializedObject(obj);
                    serialized.Update();
                    using var property = serialized.GetIterator();
                    while (property.Next(true))
                        if (property.propertyType == SerializedPropertyType.ObjectReference && property.objectReferenceValue == null)
                            Assert.AreEqual(0, property.objectReferenceInstanceIDValue, label + ": MissingReference at " + t.name + "." + property.propertyPath);
                }
            }
        }

        static void AssertConstraint(LookAtConstraint constraint, Transform lost, Transform kept)
        {
            Assert.IsNotNull(constraint);
            Assert.AreEqual(2, constraint.sourceCount, "Reference clearing must keep list slots");
            Assert.AreEqual(lost, constraint.GetSource(0).sourceTransform);
            Assert.AreEqual(kept, constraint.GetSource(1).sourceTransform);
            Assert.AreEqual(0.25f, constraint.GetSource(0).weight);
            Assert.AreEqual(0.75f, constraint.GetSource(1).weight);
        }

        static void RemoveUnused(GameObject root)
        {
            var instances = root.GetComponentsInChildren<Transform>(true)
                .Select(t => PrefabUtility.GetOutermostPrefabInstanceRoot(t.gameObject)).Where(go => go != null).Distinct().ToArray();
            if (instances.Length > 0) PrefabUtility.RemoveUnusedOverrides(instances, InteractionMode.AutomatedAction);
        }

        void CleanupAssetsAndScene()
        {
            CloseFixtureScene();
            foreach (string path in new[] { bridge, outer, variant })
                using (var scope = new PrefabUtility.EditPrefabContentsScope(path))
                    RemoveUnused(scope.prefabContentsRoot);
            ReimportAndOpen();
            foreach (var root in fixtureScene.GetRootGameObjects()) RemoveUnused(root);
            Assert.IsTrue(EditorSceneManager.SaveScene(fixtureScene, scenePath));
        }

        void ReimportAndOpen()
        {
            CloseFixtureScene();
            foreach (string path in new[] { model, leaf, payload, bridge, outer, variant, scenePath }) AssetDatabase.ImportAsset(path, ForcedImport);
            fixtureScene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            SceneManager.SetActiveScene(fixtureScene);
        }

        void CloseFixtureScene()
        {
            if (fixtureScene.IsValid() && fixtureScene.isLoaded) EditorSceneManager.CloseScene(fixtureScene, true);
            fixtureScene = default;
            if (!string.IsNullOrEmpty(scenePath))
            {
                var reopened = SceneManager.GetSceneByPath(scenePath);
                if (reopened.IsValid() && reopened.isLoaded) EditorSceneManager.CloseScene(reopened, true);
            }
        }

        void MakePrefab(string path, string name, Action<GameObject> build)
        {
            var root = NewRoot(name);
            try { build(root); SavePrefab(root, path); }
            finally { Object.DestroyImmediate(root); }
        }

        static void SavePrefab(GameObject root, string path)
        {
            var saved = PrefabUtility.SaveAsPrefabAsset(root, path, out bool success);
            Assert.IsTrue(success, "Could not save " + path);
            Assert.IsNotNull(saved, path);
        }

        GameObject NewRoot(string name)
        {
            var root = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(root, "Create temporary nested-drop object");
            SceneManager.MoveGameObjectToScene(root, fixtureScene);
            return root;
        }

        GameObject NewChild(string name, Transform parent)
        {
            var child = NewRoot(name);
            Parent(child.transform, parent);
            return child;
        }

        GameObject Instantiate(string path) => (GameObject)PrefabUtility.InstantiatePrefab(Asset(path), fixtureScene);

        GameObject Attach(string path, Transform parent)
        {
            var instance = Instantiate(path);
            Parent(instance.transform, parent);
            return instance;
        }

        static void Parent(Transform child, Transform parent)
        {
            Undo.SetTransformParent(child, parent, "Parent temporary nested-drop object");
            Undo.RecordObject(child, "Position temporary nested-drop object");
            child.localPosition = Vector3.zero;
            child.localRotation = Quaternion.identity;
            child.localScale = Vector3.one;
            if (PrefabUtility.IsPartOfPrefabInstance(child)) PrefabUtility.RecordPrefabInstancePropertyModifications(child);
        }

        static void SetConstraint(GameObject observer, Transform lost, Transform kept)
        {
            var constraint = Undo.AddComponent<LookAtConstraint>(observer);
            Undo.RecordObject(constraint, "Reference temporary nested objects");
            constraint.AddSource(new ConstraintSource { sourceTransform = lost, weight = 0.25f });
            constraint.AddSource(new ConstraintSource { sourceTransform = kept, weight = 0.75f });
            if (PrefabUtility.IsPartOfPrefabInstance(constraint)) PrefabUtility.RecordPrefabInstancePropertyModifications(constraint);
        }

        static GameObject Asset(string path)
        {
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.IsNotNull(asset, "Could not load " + path);
            return asset;
        }

        static Transform Require(Transform root, string path)
        {
            var found = root.Find(path);
            Assert.IsNotNull(found, root.name + "/" + path);
            return found;
        }

        GameObject SceneSubject() => SceneRoot(Subject);
        GameObject SceneRoot(string name) => fixtureScene.GetRootGameObjects().Single(go => go.name == name);

        static (string guid, long id) Identity(Object obj)
        {
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out string guid, out long id), "No persistent identity: " + obj);
            Assert.IsNotEmpty(guid);
            Assert.AreNotEqual(0, id);
            return (guid, id);
        }

        static string ObjectIdentity(Object obj, bool scene)
        {
            if (scene) return GlobalObjectId.GetGlobalObjectIdSlow(obj).ToString();
            var id = Identity(obj);
            return id.guid + ":" + id.id.ToString(CultureInfo.InvariantCulture);
        }

        static string Relative(Transform target, Transform root)
        {
            if (target == root) return ".";
            var names = new Stack<string>();
            for (var t = target; t != root; t = t.parent) names.Push(t.name);
            return string.Join("/", names);
        }

        static string Vector(Vector3 v) => FormattableString.Invariant($"{v.x:R},{v.y:R},{v.z:R}");
        static string Rotation(Quaternion q) => FormattableString.Invariant($"{q.x:R},{q.y:R},{q.z:R},{q.w:R}");

        static bool HasDocument(string yaml, long id)
            => Regex.IsMatch(yaml, @"(?m)^--- !u!\d+ &" + id.ToString(CultureInfo.InvariantCulture) + @"(?: stripped)?\r?$", RegexOptions.None, MatchTimeout);

        static bool HasCorrespondingDocument(string yaml, string guid, long id)
            => Regex.IsMatch(yaml, @"(?m)^  m_CorrespondingSourceObject: \{fileID: " + id.ToString(CultureInfo.InvariantCulture) + @", guid: " + guid + @", type: \d+\}", RegexOptions.None, MatchTimeout);

        static bool HasTargetUse(string yaml, string guid, long id)
            => Regex.IsMatch(yaml, @"(?m)^    - target: \{fileID: " + id.ToString(CultureInfo.InvariantCulture) + @", guid: " + guid + @", type: \d+\}", RegexOptions.None, MatchTimeout);

        static bool HasPropertyUse(string yaml, string guid, long id, string property)
        {
            if (property == null) return false;
            return Regex.IsMatch(yaml, @"(?m)^    - target: \{fileID: " + id.ToString(CultureInfo.InvariantCulture) + @", guid: " + guid
                + @", type: \d+\}\r?\n      propertyPath: " + Regex.Escape(property) + @"\r?$", RegexOptions.None, MatchTimeout);
        }

        IEnumerable<string> Files()
        {
            foreach (string path in new[] { model, leaf, payload, bridge, outer, variant, scenePath })
            {
                if (File.Exists(path)) yield return path;
                if (File.Exists(path + ".meta")) yield return path + ".meta";
            }
        }

        void SaveEvidence(string phase)
        {
            string destination = Path.Combine(artifacts, phase);
            Directory.CreateDirectory(destination);
            foreach (string path in Files()) File.Copy(path, Path.Combine(destination, Path.GetFileName(path)), true);
            File.WriteAllLines(Path.Combine(destination, "editor-messages.txt"), logs);
            var observations = new List<string> { "Unity=" + Application.unityVersion, "phase=" + phase };
            foreach (var use in removedUses)
            {
                if (!File.Exists(use.file)) continue;
                string yaml = File.ReadAllText(use.file);
                observations.Add(Path.GetFileName(use.file) + " target=" + use.guid + ":" + use.target
                    + " property=" + use.property + " present=" + HasPropertyUse(yaml, use.guid, use.target, use.property)
                    + " addedDocument=" + use.added + " present=" + (use.added != 0 && HasDocument(yaml, use.added)));
            }
            File.WriteAllLines(Path.Combine(destination, "observations.txt"), observations);
            TestContext.Out.WriteLine("Nested drop evidence: " + destination);
        }

        static readonly Regex EvidenceLine = new Regex(
            @"^--- !u!|m_SourcePrefab|m_TransformParent|m_CorrespondingSourceObject|m_PrefabInstance:|sourceTransform|addedObject|targetCorrespondingSourceObject|m_Father|m_Name|- target:",
            RegexOptions.None, MatchTimeout);

        // The lines of the snapshots that say what holds what, for a failure read from the CI log alone.
        void PrintEvidence()
        {
            string operation = Path.Combine(artifacts, "operation.txt");
            if (File.Exists(operation)) TestContext.Out.WriteLine("operation.txt:\n" + File.ReadAllText(operation));
            foreach (string phase in new[] { "before", "after-apply" })
                foreach (string name in new[] { "Bridge.prefab", "Outer.prefab", "Variant.prefab", "NestedDrop.unity" })
                {
                    string file = Path.Combine(artifacts, phase, name);
                    if (!File.Exists(file)) continue;
                    var lines = File.ReadAllLines(file).Select((line, i) => (line, i)).Where(p => EvidenceLine.IsMatch(p.line))
                        .Select(p => (p.i + 1).ToString(CultureInfo.InvariantCulture) + ": " + p.line);
                    TestContext.Out.WriteLine("== " + phase + "/" + name + "\n" + string.Join("\n", lines));
                }
        }

        void CaptureLog(string message, string stack, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert || type == LogType.Warning)
                logs.Add(type + ": " + message + "\n" + stack);
        }
    }
}
#endif
