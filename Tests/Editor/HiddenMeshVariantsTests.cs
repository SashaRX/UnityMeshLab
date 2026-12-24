using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // Make Prefabs Without Them (HiddenMeshVariants): the hidden meshes of a prefab's instances are gone in a Prefab Variant named
    // <Prefab>_removeInvisible, its LODGroup listing what is left, and the instances are the variant's. The prefab stays.
    public sealed class HiddenMeshVariantsTests
    {
        const string Folder = "Assets/__MeshLabHiddenMeshVariantsTests";
        const string PrefabPath = Folder + "/Concrete_Fence_A.prefab";
        const string VariantPath = Folder + "/Concrete_Fence_A_removeInvisible.prefab";
        readonly List<GameObject> sceneObjects = new List<GameObject>();
        GameObject prefab;

        [SetUp]
        public void CreatePrefab()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", Folder.Substring("Assets/".Length));
            var fence = Fence();
            prefab = PrefabUtility.SaveAsPrefabAsset(fence, PrefabPath);
            Object.DestroyImmediate(fence);
        }

        [TearDown]
        public void Cleanup()
        {
            foreach (var go in sceneObjects)
                if (go) Object.DestroyImmediate(go);
            sceneObjects.Clear();
            AssetDatabase.DeleteAsset(Folder);
        }

        // A fence as a level has it: a LODGroup over a body, a front and a back panel, the back with a collider child that is
        // not a mesh, and a second LOD of the body and the back.
        static GameObject Fence()
        {
            var fence = new GameObject("Concrete_Fence_A");
            var body0 = Part(fence, "Fence_LOD0");
            var front0 = Part(fence, "Fence_Front_LOD0");
            var back0 = Part(fence, "Fence_Back_LOD0");
            var body1 = Part(fence, "Fence_LOD1");
            var back1 = Part(fence, "Fence_Back_LOD1");
            new GameObject("Back collider", typeof(BoxCollider)).transform.SetParent(back1.transform, false);
            fence.AddComponent<LODGroup>().SetLODs(new[]
            {
                new LOD(.5f, new[] { body0, front0, back0 }),
                new LOD(.05f, new[] { body1, back1 }),
            });
            return fence;
        }

        static Renderer Part(GameObject under, string name)
        {
            var go = new GameObject(name, typeof(MeshFilter));
            go.transform.SetParent(under.transform, false);
            return go.AddComponent<MeshRenderer>();
        }

        GameObject Instance()
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            sceneObjects.Add(go);
            return go;
        }

        static Renderer Of(GameObject root, string name) => root.transform.Find(name).GetComponent<Renderer>();

        static HiddenMeshVariants.Plan Look(params Renderer[] hidden)
        {
            var plan = new HiddenMeshVariants.Plan();
            var look = HiddenMeshVariants.Look(hidden, plan);
            while (look.MoveNext()) { }
            return plan;
        }

        static HiddenMeshVariants.Report Remove(params Renderer[] hidden)
        {
            var plan = Look(hidden);
            var save = HiddenMeshVariants.Save(plan);
            while (save.MoveNext()) { }
            return plan.report;
        }

        static string[] Names(LOD lod) => lod.renderers.Select(r => r == null ? "(missing)" : r.name).ToArray();

        [Test]
        public void TheVariantLosesTheHiddenPartAndItsLodGroupListsWhatIsLeft()
        {
            var first = Instance();
            var second = Instance();

            var report = Remove(Of(first, "Fence_Back_LOD0"), Of(first, "Fence_Back_LOD1"), Of(second, "Fence_Back_LOD0"), Of(second, "Fence_Back_LOD1"));

            CollectionAssert.IsEmpty(report.problems);
            Assert.AreEqual(1, report.saved, "Two instances hiding the same meshes share one variant.");
            Assert.AreEqual(2, report.instances);
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(VariantPath);
            Assert.IsNotNull(variant, "Saved beside the prefab as <Prefab>_removeInvisible.");
            Assert.AreEqual(PrefabAssetType.Variant, PrefabUtility.GetPrefabAssetType(variant));
            Assert.AreEqual(prefab, PrefabUtility.GetCorrespondingObjectFromSource(variant));

            Assert.IsNull(variant.transform.Find("Fence_Back_LOD0"), "An object that was only the mesh is gone.");
            var back1 = variant.transform.Find("Fence_Back_LOD1");
            Assert.IsNotNull(back1, "An object with a child stays.");
            Assert.IsNull(back1.GetComponent<Renderer>());
            Assert.IsNull(back1.GetComponent<MeshFilter>());
            Assert.IsNotNull(back1.Find("Back collider").GetComponent<BoxCollider>(), "Colliders stay.");

            var lods = variant.GetComponent<LODGroup>().GetLODs();
            Assert.AreEqual(2, lods.Length);
            CollectionAssert.AreEqual(new[] { "Fence_LOD0", "Fence_Front_LOD0" }, Names(lods[0]));
            CollectionAssert.AreEqual(new[] { "Fence_LOD1" }, Names(lods[1]));
            Assert.AreEqual(.5f, lods[0].screenRelativeTransitionHeight, 1e-6f);
            Assert.AreEqual(.05f, lods[1].screenRelativeTransitionHeight, 1e-6f);

            foreach (var instance in new[] { first, second })
            {
                Assert.AreEqual(VariantPath, PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(instance), "The instance is the variant's.");
                Assert.IsNull(instance.transform.Find("Fence_Back_LOD0"));
                Assert.IsFalse(instance.GetComponent<LODGroup>().GetLODs().Any(lod => lod.renderers.Any(r => r == null)),
                    "No LOD of the instance points at a missing renderer.");
            }
            Assert.AreEqual(3, prefab.GetComponent<LODGroup>().GetLODs()[0].renderers.Length, "The prefab itself is as it was.");
            Assert.IsNotNull(prefab.transform.Find("Fence_Back_LOD0"));
        }

        // One prefab may stand in the level hundreds of times: a Cancel is answered between two instances, and the report
        // says how many have the new prefab.
        [Test]
        public void ARunStoppedBetweenTwoInstancesReportsTheOnesSwapped()
        {
            var first = Instance();
            var second = Instance();
            var plan = Look(Of(first, "Fence_Back_LOD0"), Of(second, "Fence_Back_LOD0"));
            Assert.AreEqual(1, plan.items.Count);
            using (var save = HiddenMeshVariants.Save(plan))
                while (plan.report.instances == 0) Assert.IsTrue(save.MoveNext());

            Assert.AreEqual(1, plan.report.instances);
            Assert.AreEqual(1, plan.report.renderers);
            Assert.AreEqual(VariantPath, PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(first));
            Assert.AreEqual(prefab, PrefabUtility.GetCorrespondingObjectFromSource(second), "Not reached: as it was.");
        }

        [Test]
        public void TheSameMeshesHiddenAgainUseTheSavedVariantAndOthersGetANumber()
        {
            var first = Instance();
            Remove(Of(first, "Fence_Back_LOD0"), Of(first, "Fence_Back_LOD1"));

            var second = Instance();
            var plan = Look(Of(second, "Fence_Back_LOD0"), Of(second, "Fence_Back_LOD1"));
            Assert.AreEqual(0, plan.New, "The question names no new file for a variant saved before.");
            StringAssert.Contains("saved before", plan.Question());
            StringAssert.DoesNotContain("stay in the project", plan.Question());
            var again = Remove(Of(second, "Fence_Back_LOD0"), Of(second, "Fence_Back_LOD1"));

            Assert.AreEqual(0, again.saved);
            Assert.AreEqual(1, again.reused);
            Assert.AreEqual(VariantPath, PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(second));

            var third = Instance();
            var other = Remove(Of(third, "Fence_Front_LOD0"));

            Assert.AreEqual(1, other.saved, "Another set of hidden meshes is another variant.");
            string numbered = Folder + "/Concrete_Fence_A_removeInvisible_2.prefab";
            Assert.AreEqual(numbered, PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(third));
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(numbered);
            CollectionAssert.AreEqual(new[] { "Fence_LOD0", "Fence_Back_LOD0" }, Names(variant.GetComponent<LODGroup>().GetLODs()[0]));
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(VariantPath).transform.Find("Fence_Front_LOD0"), "The first variant is not written over.");
        }

        [Test]
        public void AMeshInNoPrefabIsLeftAndCounted()
        {
            var loose = new GameObject("Loose", typeof(MeshFilter), typeof(MeshRenderer));
            sceneObjects.Add(loose);

            var report = Remove(loose.GetComponent<Renderer>());

            Assert.AreEqual(1, report.notInPrefab);
            Assert.AreEqual(0, report.saved);
            Assert.IsNotNull(loose.GetComponent<Renderer>());
        }

        [Test]
        public void ALevelLeftEmptyGoesAndTheLastLevelKeptTakesItsCullingHeight()
        {
            var fence = Fence();
            sceneObjects.Add(fence);

            HiddenMeshVariants.Strip(fence, new[] { Of(fence, "Fence_LOD1"), Of(fence, "Fence_Back_LOD1") });

            var lods = fence.GetComponent<LODGroup>().GetLODs();
            Assert.AreEqual(1, lods.Length);
            Assert.AreEqual(3, lods[0].renderers.Length);
            Assert.AreEqual(.05f, lods[0].screenRelativeTransitionHeight, 1e-6f, "The model is culled where it was.");
        }

        [Test]
        public void ALodGroupLeftWithNothingLosesItsComponent()
        {
            var fence = Fence();
            sceneObjects.Add(fence);

            HiddenMeshVariants.Strip(fence, fence.GetComponentsInChildren<Renderer>(true));

            Assert.IsNull(fence.GetComponent<LODGroup>());
            Assert.AreEqual(0, fence.GetComponentsInChildren<Renderer>(true).Length);
            Assert.IsNotNull(fence.transform.Find("Fence_Back_LOD1/Back collider"), "What is not a mesh stays.");
        }

        [Test]
        public void ARendererAnotherComponentNeedsStaysTurnedOffAndIsNotCountedGone()
        {
            var fence = Fence();
            sceneObjects.Add(fence);
            var back = Of(fence, "Fence_Back_LOD0");
            back.gameObject.AddComponent<HiddenMeshVariantsNeedsRenderer>();

            int turnedOff = HiddenMeshVariants.Strip(fence, new[] { back, Of(fence, "Fence_Back_LOD1") });

            Assert.AreEqual(1, turnedOff);
            Assert.IsTrue(back != null, "A renderer a script needs is not destroyed.");
            Assert.IsFalse(back.enabled, "It is turned off instead.");
            Assert.IsFalse(fence.transform.Find("Fence_Back_LOD1").TryGetComponent<Renderer>(out _), "The other one is gone.");
            CollectionAssert.AreEqual(new[] { "Fence_LOD0", "Fence_Front_LOD0" }, Names(fence.GetComponent<LODGroup>().GetLODs()[0]),
                "Turned off or gone, the LODGroup no longer lists it.");

            var report = new HiddenMeshVariants.Report();
            for (int instance = 0; instance < 3; instance++) report.Swapped(2, turnedOff, instance == 0);
            Assert.AreEqual(3, report.instances);
            Assert.AreEqual(1, report.undoSteps);
            Assert.AreEqual(3, report.renderers, "Of the two hidden meshes only one is gone from each of the three instances.");
        }

        [Test]
        public void AMeshFilterAnotherComponentNeedsStaysWhenItsRendererIsRemoved()
        {
            var fence = Fence();
            sceneObjects.Add(fence);
            var back = Of(fence, "Fence_Back_LOD0");
            var panel = back.gameObject;
            var needs = panel.AddComponent<HiddenMeshVariantsNeedsFilter>();

            // Unity logs an error for a filter it refuses to destroy, and an error logged fails the test.
            int turnedOff = HiddenMeshVariants.Strip(fence, new[] { back });

            Assert.AreEqual(0, turnedOff, "The renderer nothing needs is removed, not turned off.");
            Assert.IsTrue(panel != null, "The object still holds the script and its filter.");
            Assert.IsFalse(panel.TryGetComponent<Renderer>(out _), "The renderer is gone.");
            Assert.IsTrue(needs != null, "The script that needs the filter stays.");
            Assert.IsTrue(panel.TryGetComponent<MeshFilter>(out _), "A filter a script needs is not destroyed.");
            CollectionAssert.AreEqual(new[] { "Fence_LOD0", "Fence_Front_LOD0" }, Names(fence.GetComponent<LODGroup>().GetLODs()[0]),
                "The LODGroup no longer lists the removed renderer.");
        }

        // A fence prefab whose first LOD's back panel carries a script that needs its renderer (HiddenMeshVariantsNeedsRenderer,
        // in the fixtures' assembly: a script of the editor tests' one is not saved with a prefab).
        static GameObject PrefabWithANeededBack(string path)
        {
            var fence = Fence();
            fence.transform.Find("Fence_Back_LOD0").gameObject.AddComponent<HiddenMeshVariantsNeedsRenderer>();
            var saved = PrefabUtility.SaveAsPrefabAsset(fence, path);
            Object.DestroyImmediate(fence);
            return saved;
        }

        GameObject Instance(GameObject of)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(of);
            sceneObjects.Add(go);
            return go;
        }

        [Test]
        public void ANeededRendererIsTurnedOffInTheSavedVariantCountedSoAndTheVariantIsUsedAgain()
        {
            var needed = PrefabWithANeededBack(Folder + "/Concrete_Fence_B.prefab");
            string variantPath = Folder + "/Concrete_Fence_B_removeInvisible.prefab";
            string numbered = Folder + "/Concrete_Fence_B_removeInvisible_2.prefab";
            var first = Instance(needed);
            var second = Instance(needed);

            var report = Remove(Of(first, "Fence_Back_LOD0"), Of(first, "Fence_Back_LOD1"), Of(second, "Fence_Back_LOD0"), Of(second, "Fence_Back_LOD1"));

            Assert.AreEqual(1, report.saved);
            Assert.AreEqual(1, report.turnedOff);
            Assert.AreEqual(2, report.instances);
            Assert.AreEqual(2, report.renderers, "Of the two hidden meshes one is gone from each of the two instances, the other is turned off.");
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(variantPath);
            Assert.IsNotNull(variant);
            var back = Of(variant, "Fence_Back_LOD0");
            Assert.IsTrue(back != null, "A renderer a script needs stays in the variant.");
            Assert.IsFalse(back.enabled, "It is turned off there.");
            Assert.IsFalse(variant.transform.Find("Fence_Back_LOD1").TryGetComponent<Renderer>(out _), "The other one is gone.");
            CollectionAssert.AreEqual(new[] { "Fence_LOD0", "Fence_Front_LOD0" }, Names(variant.GetComponent<LODGroup>().GetLODs()[0]));
            Assert.IsFalse(Of(first, "Fence_Back_LOD0").enabled, "The instance is the variant's.");

            var third = Instance(needed);
            var again = Remove(Of(third, "Fence_Back_LOD0"), Of(third, "Fence_Back_LOD1"));

            Assert.AreEqual(0, again.saved, "The same meshes hidden again save no other variant.");
            Assert.AreEqual(1, again.reused);
            Assert.AreEqual(1, again.turnedOff);
            Assert.AreEqual(1, again.renderers);
            Assert.AreEqual(variantPath, PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(third));
            Assert.IsNull(AssetDatabase.LoadAssetAtPath<GameObject>(numbered));

            var fourth = Instance(needed);
            var other = Remove(Of(fourth, "Fence_Back_LOD1"));

            Assert.AreEqual(1, other.saved, "A variant that turned the first LOD's panel off is not one that keeps it.");
            Assert.AreEqual(numbered, PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(fourth));
            Assert.IsTrue(Of(fourth, "Fence_Back_LOD0").enabled);
        }

        [Test]
        public void AVariantWhoseLodGroupStillListsATurnedOffRendererIsNotUsedAgain()
        {
            // A variant written by hand: the later LOD's back panel gone, the first LOD's turned off but still in its level.
            var made = Instance();
            HiddenMeshVariants.Strip(made, new[] { Of(made, "Fence_Back_LOD1") });
            Of(made, "Fence_Back_LOD0").enabled = false;
            PrefabUtility.SaveAsPrefabAsset(made, VariantPath);
            Object.DestroyImmediate(made);

            var instance = Instance();
            var report = Remove(Of(instance, "Fence_Back_LOD0"), Of(instance, "Fence_Back_LOD1"));

            Assert.AreEqual(1, report.saved, "A level that still lists the panel would show it again: that variant is not this one.");
            Assert.AreEqual(0, report.reused);
            Assert.AreEqual(Folder + "/Concrete_Fence_A_removeInvisible_2.prefab", PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(instance));
        }

        [Test]
        public void ALookAtThePrefabsChangesNothingAndSaysWhatCannotGo()
        {
            var instance = Instance();
            var own = new GameObject("Scene crate", typeof(MeshFilter), typeof(MeshRenderer));
            sceneObjects.Add(own);

            var plan = Look(Of(instance, "Fence_Back_LOD0"), own.GetComponent<Renderer>());

            Assert.AreEqual(1, plan.items.Count);
            Assert.AreEqual(1, plan.New);
            StringAssert.Contains("Save 1 new prefab(s)", plan.Question());
            Assert.AreEqual(1, plan.items[0].instances.Count);
            Assert.AreEqual(1, plan.report.notInPrefab);
            StringAssert.Contains("1 in no prefab", plan.LeftWords());
            Assert.IsNull(AssetDatabase.LoadAssetAtPath<GameObject>(VariantPath), "Nothing is saved before the question.");
            Assert.IsTrue(Of(instance, "Fence_Back_LOD0") != null);

            Assert.IsNull(new HiddenMeshVariants.Plan().LeftWords());
        }

        [TestCase("Fence", "Fence_removeInvisible")]
        [TestCase("Fence_removeInvisible", "Fence_removeInvisible")]
        [TestCase("Fence_removeInvisible_3", "Fence_removeInvisible")]
        public void TheVariantNameCarriesTheSuffixOnce(string prefabName, string expected)
        {
            Assert.AreEqual(expected, HiddenMeshVariants.Stem(prefabName));
        }
    }
}
