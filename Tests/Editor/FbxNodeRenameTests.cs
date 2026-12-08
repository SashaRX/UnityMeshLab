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

        [SetUp]
        public void SetUp()
        {
            folder = "Assets/MeshLabRename_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            model = folder + "/model.fbx";
            WriteModel(Path.GetFullPath(model));
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport);
        }

        [TearDown]
        public void TearDown()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(folder);
        }

        // Crate (a quad), Holder (a dummy) with Pin (a quad) below it, Other (a quad); with a pair, Pair
        // (one mesh of two quads apart, Pair_LOD0) too.
        static void WriteModel(string path, bool otherSharesCrate = false, bool pair = false)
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

            StringAssert.Contains("children", FbxNodeRename.MergeNodes(model, "Crate[0]", new[] { "Holder[0]" }).refusal);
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
