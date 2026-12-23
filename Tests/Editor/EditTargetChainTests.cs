using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // The levels of a selected object, read from Unity's prefab links: the scene object, each
    // variant nearest first, the base prefab. (A model level needs an FBX, which these tests do
    // not import; the walk stops at a Regular prefab the same way it stops at a model.)
    public sealed class EditTargetChainTests
    {
        const string Folder = "Assets/__MeshLabEditTargetTests";
        GameObject basePrefab, variant, variantOfVariant;
        readonly System.Collections.Generic.List<GameObject> sceneObjects = new System.Collections.Generic.List<GameObject>();

        [SetUp]
        public void CreatePrefabs()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", Folder.Substring("Assets/".Length));
            var go = new GameObject("Barrier");
            new GameObject("Part").transform.SetParent(go.transform, false);
            basePrefab = PrefabUtility.SaveAsPrefabAsset(go, Folder + "/Barrier.prefab");
            Object.DestroyImmediate(go);

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(basePrefab);
            variant = PrefabUtility.SaveAsPrefabAsset(instance, Folder + "/Barrier_Red.prefab");
            Object.DestroyImmediate(instance);

            instance = (GameObject)PrefabUtility.InstantiatePrefab(variant);
            variantOfVariant = PrefabUtility.SaveAsPrefabAsset(instance, Folder + "/Barrier_Red_Dirty.prefab");
            Object.DestroyImmediate(instance);
        }

        [TearDown]
        public void Cleanup()
        {
            foreach (var go in sceneObjects) if (go) Object.DestroyImmediate(go);
            sceneObjects.Clear();
            AssetDatabase.DeleteAsset(Folder);
        }

        GameObject Instantiate(GameObject prefab)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            sceneObjects.Add(go);
            return go;
        }

        static string[] Kinds(EditTargetChain chain) => chain.Links.Select(l => l.Kind).ToArray();
        static string[] Paths(EditTargetChain chain) => chain.Links.Select(l => l.AssetPath).ToArray();

        [Test]
        public void NothingSelectedIsEmpty()
        {
            Assert.IsTrue(EditTargetChain.Resolve(null).IsEmpty);
        }

        [Test]
        public void PlainSceneObjectIsItsOnlyLevel()
        {
            var go = new GameObject("Loose");
            sceneObjects.Add(go);

            var chain = EditTargetChain.Resolve(go);

            CollectionAssert.AreEqual(new[] { "Scene object" }, Kinds(chain));
            Assert.AreSame(go, chain.Instance.Root);
            Assert.IsNull(chain.NearestPrefab);
        }

        [Test]
        public void APartOfAnInstanceIsReadFromTheInstanceRoot()
        {
            var instance = Instantiate(basePrefab);
            var part = instance.transform.Find("Part").gameObject;

            var chain = EditTargetChain.Resolve(part);

            // The hub judges the scene's changes against this object (EditTargetChanges): a change of the instance root or
            // a sibling of the part changes the chain's overrides and models too.
            Assert.AreSame(instance, chain.Shown);
            Assert.AreSame(instance, chain.Instance.Root);
        }

        [Test]
        public void InstanceOfBasePrefabEndsAtThePrefab()
        {
            var instance = Instantiate(basePrefab);

            var chain = EditTargetChain.Resolve(instance);

            CollectionAssert.AreEqual(new[] { "Prefab instance", "Prefab" }, Kinds(chain));
            CollectionAssert.AreEqual(new[] { null, Folder + "/Barrier.prefab" }, Paths(chain));
            Assert.AreSame(chain.BasePrefab, chain.NearestPrefab);
        }

        [Test]
        public void InstanceOfVariantOfVariantListsEachVariantNearestFirst()
        {
            var instance = Instantiate(variantOfVariant);

            var chain = EditTargetChain.Resolve(instance);

            CollectionAssert.AreEqual(new[] { "Prefab instance", "Variant", "Variant", "Prefab" }, Kinds(chain));
            CollectionAssert.AreEqual(new[] { null, Folder + "/Barrier_Red_Dirty.prefab", Folder + "/Barrier_Red.prefab", Folder + "/Barrier.prefab" }, Paths(chain));
            Assert.AreEqual(Folder + "/Barrier_Red_Dirty.prefab", chain.NearestPrefab.AssetPath, "The nearest prefab is the one the instance is made from.");
            Assert.AreEqual(Folder + "/Barrier.prefab", chain.BasePrefab.AssetPath);
        }

        [Test]
        public void ChildOfAnInstanceStandsForItsInstanceRoot()
        {
            var instance = Instantiate(variant);

            var chain = EditTargetChain.Resolve(instance.transform.GetChild(0).gameObject);

            Assert.AreSame(instance, chain.Instance.Root);
            CollectionAssert.AreEqual(new[] { "Prefab instance", "Variant", "Prefab" }, Kinds(chain));
        }

        [Test]
        public void PrefabAssetSelectedInTheProjectHasNoInstanceLevel()
        {
            var chain = EditTargetChain.Resolve(variant.transform.GetChild(0).gameObject);

            Assert.IsNull(chain.Instance);
            CollectionAssert.AreEqual(new[] { Folder + "/Barrier_Red.prefab", Folder + "/Barrier.prefab" }, Paths(chain));
        }

        [Test]
        public void InstanceCountsItsOverrides()
        {
            var instance = Instantiate(basePrefab);
            Assert.AreEqual(0, EditTargetChain.Resolve(instance).Instance.Overrides);

            var part = instance.transform.GetChild(0);
            Undo.RecordObject(part, "Move");
            part.localPosition = Vector3.one;
            PrefabUtility.RecordPrefabInstancePropertyModifications(part);
            Undo.AddComponent<BoxCollider>(instance);

            var chain = EditTargetChain.Resolve(instance);
            Assert.AreEqual(2, chain.Instance.Overrides, "A changed object and an added component.");
            StringAssert.Contains("2 overrides", chain.Summary);
        }

        [Test]
        public void OverridesCountedAfterTheFrameMatchTheOnesCountedAtOnce()
        {
            var instance = Instantiate(basePrefab);
            var part = instance.transform.GetChild(0);
            Undo.RecordObject(part, "Move");
            part.localPosition = Vector3.one;
            PrefabUtility.RecordPrefabInstancePropertyModifications(part);
            Undo.AddComponent<BoxCollider>(instance);

            var chain = EditTargetChain.Resolve(instance, false);
            Assert.AreEqual(EditTargetLink.NotCounted, chain.Instance.Overrides, "Not counted in the frame that asks");
            StringAssert.DoesNotContain("override", chain.Summary);

            bool told = false;
            EditTargetOverrideCount.Start(chain.Instance, () => told = true);
            Assert.AreSame(chain.Instance, EditTargetOverrideCount.Counting);
            EditTargetOverrideCount.RunToEnd();

            Assert.IsTrue(told);
            Assert.IsNull(EditTargetOverrideCount.Counting);
            Assert.AreEqual(EditTargetChain.Resolve(instance).Instance.Overrides, chain.Instance.Overrides);
            StringAssert.Contains("2 overrides", chain.Summary);
        }

        [Test]
        public void InstanceWhoseCountTookTooLongIsNotCountedAgain()
        {
            var instance = Instantiate(basePrefab);
            var chain = EditTargetChain.Resolve(instance, false);
            double stepLimit = EditTargetOverrideCount.StepLimitSeconds;
            try
            {
                EditTargetOverrideCount.StepLimitSeconds = -1; // every PrefabUtility call is too long
                bool told = false;
                EditTargetOverrideCount.Start(chain.Instance, () => told = true);
                EditTargetOverrideCount.RunToEnd();
                Assert.IsTrue(told, "The window repaints once the count is given up");
                Assert.AreEqual(EditTargetLink.TooLarge, chain.Instance.Overrides);

                EditTargetOverrideCount.StepLimitSeconds = stepLimit;
                var again = EditTargetChain.Resolve(instance, false);
                EditTargetOverrideCount.Start(again.Instance, null);
                Assert.IsNull(EditTargetOverrideCount.Counting, "A read of the chain after an edit does not count it again");
                Assert.AreEqual(EditTargetLink.TooLarge, again.Instance.Overrides);
            }
            finally
            {
                EditTargetOverrideCount.StepLimitSeconds = stepLimit;
                EditTargetOverrideCount.ForgetTooSlow();
            }
        }

        [Test]
        public void RootPlaceIsNoOverrideButItsScaleIs()
        {
            var instance = Instantiate(basePrefab);
            Undo.RecordObject(instance.transform, "Move");
            instance.transform.position = new Vector3(5, 0, 2);
            PrefabUtility.RecordPrefabInstancePropertyModifications(instance.transform);
            Assert.AreEqual(0, EditTargetChain.Resolve(instance).Instance.Overrides, "The root's place is a default override");

            Undo.RecordObject(instance.transform, "Scale");
            instance.transform.localScale = Vector3.one * 2;
            PrefabUtility.RecordPrefabInstancePropertyModifications(instance.transform);
            Assert.AreEqual(1, EditTargetChain.Resolve(instance).Instance.Overrides);
        }

        [Test]
        public void ManyChangesOfOneObjectAreOneOverride()
        {
            var instance = Instantiate(basePrefab);
            var part = instance.transform.GetChild(0);
            Undo.RecordObject(part, "Move");
            part.localPosition = new Vector3(1, 2, 3);
            part.localScale = new Vector3(2, 3, 4);
            PrefabUtility.RecordPrefabInstancePropertyModifications(part);
            Assert.AreEqual(1, EditTargetChain.Resolve(instance).Instance.Overrides);
        }

        [Test]
        public void RemovedChildCountsAsAnOverride()
        {
            var instance = Instantiate(basePrefab);
            var part = instance.transform.GetChild(0).gameObject;
            if (typeof(PrefabUtility).GetMethod("GetRemovedGameObjects", new[] { typeof(GameObject) }) == null)
                Assert.Ignore("This Unity cannot remove a prefab's object from an instance.");

            Undo.DestroyObjectImmediate(part);

            Assert.AreEqual(1, EditTargetChain.Resolve(instance).Instance.Overrides);
        }

        [Test]
        public void ClearedContextForgetsItsChain()
        {
            var lodRoot = new GameObject("Lods", typeof(LODGroup));
            sceneObjects.Add(lodRoot);
            var renderer = GameObject.CreatePrimitive(PrimitiveType.Cube);
            renderer.transform.SetParent(lodRoot.transform, false);
            var lodGroup = lodRoot.GetComponent<LODGroup>();
            lodGroup.SetLODs(new[] { new LOD(.5f, new Renderer[] { renderer.GetComponent<MeshRenderer>() }) });
            var ctx = new UvToolContext();

            ctx.Refresh(lodGroup);
            Assert.AreSame(lodRoot, ctx.EditTarget.Instance.Root);

            ctx.Refresh(null);
            Assert.IsTrue(ctx.EditTarget.IsEmpty, "Nothing is shown: the last model's chain must not stay.");
        }

        [Test]
        public void SummaryReadsFromTheInstanceToTheBase()
        {
            var instance = Instantiate(variant);

            Assert.AreEqual("Barrier_Red (Prefab instance) → Barrier_Red.prefab → Barrier.prefab", EditTargetChain.Resolve(instance).Summary);
            Assert.AreEqual("Barrier_Red → Barrier_Red.prefab → Barrier.prefab", EditTargetChain.Resolve(instance).Names);
        }
    }
}
