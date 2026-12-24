using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The checks and fixes of Cleanup on the copy of a prefab in the scene, its LODGroup a level below the prefab's root:
    // Shop > Crate (LODGroup) > two levels, a decal in no level and a collision mesh that is drawn.
    public sealed class CleanupPrefabInstanceTests
    {
        const string Folder = "Assets/__MeshLabCleanupPrefabInstanceTests";
        const string Lod0 = "Crate_LOD0", Lod1 = "Crate_LOD1", Decal = "Crate.Decal", Collision = "Crate_COL";

        Mesh mesh;
        Material wood, paint;
        GameObject instance;
        Transform crate;
        LODGroup lodGroup;

        [SetUp]
        public void PlaceThePrefab()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", Folder.Substring("Assets/".Length));
            mesh = new Mesh { name = "Part", vertices = new[] { Vector3.zero, Vector3.up, Vector3.right }, triangles = new[] { 0, 1, 2 } };
            AssetDatabase.CreateAsset(mesh, Folder + "/Part.asset");
            wood = NewMaterial("Wood");
            paint = NewMaterial("Paint");

            var shop = new GameObject("Shop");
            var made = new GameObject("Crate");
            made.transform.SetParent(shop.transform, false);
            var near = Drawn(made.transform, Lod0, wood);
            var far = Drawn(made.transform, Lod1, paint);
            Drawn(made.transform, Decal, wood);
            Drawn(made.transform, Collision, wood);
            made.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new[] { near }), new LOD(.1f, new[] { far }) });
            var prefab = PrefabUtility.SaveAsPrefabAsset(shop, Folder + "/Shop.prefab");
            Object.DestroyImmediate(shop);

            instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            crate = instance.transform.Find("Crate");
            lodGroup = crate.GetComponent<LODGroup>();
        }

        [TearDown]
        public void Clear()
        {
            if (instance) Object.DestroyImmediate(instance);
            AssetDatabase.DeleteAsset(Folder);
        }

        static Material NewMaterial(string name)
        {
            var material = new Material(Shader.Find("Hidden/Internal-Colored")) { name = name };
            AssetDatabase.CreateAsset(material, $"{Folder}/{name}.mat");
            return material;
        }

        Renderer Drawn(Transform parent, string name, Material material)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = new[] { material };
            return renderer;
        }

        List<CleanupScene.Issue> ScanScene()
        {
            var issues = new List<CleanupScene.Issue>();
            CleanupScene.Scan(crate, lodGroup, issues);
            return issues;
        }

        IEnumerable<PropertyModification> Overrides(Object of)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromSource(of);
            return PrefabUtility.GetPropertyModifications(instance).Where(m => m.target == source);
        }

        [Test]
        public void AnObjectThePrefabHasIsNoLeftoverOfAnotherOne()
        {
            Assert.IsFalse(ScanScene().Any(i => i.kind == CleanupScene.Issue.Kind.OrphanedLod), "the prefab has the decal beside the levels");

            var added = Drawn(crate, "Added", wood).gameObject;

            var issue = ScanScene().Single(i => i.kind == CleanupScene.Issue.Kind.OrphanedLod);
            Assert.AreSame(added, issue.gameObject);
            StringAssert.Contains("the prefab has no such object", issue.description);
            Assert.AreEqual("deletes it only with a tick here", issue.repair);
            Assert.IsTrue(issue.LeftOut, "deleting it is the user's word");
        }

        // The new name is the scene's, the object is the prefab's: the row's own fix of a name must not make it a leftover.
        [Test]
        public void AnObjectRenamedInTheSceneIsNoLeftover()
        {
            var decal = crate.Find(Decal).gameObject;
            CleanupScene.Fix(ScanScene().Where(i => i.kind == CleanupScene.Issue.Kind.InvalidChars).ToList(), go => go, lodGroup);
            Assert.AreEqual("Crate_Decal", decal.name);

            Assert.IsEmpty(ScanScene().Where(i => i.gameObject == decal));
        }

        [Test]
        public void ACopyOfAnotherPrefabAddedInTheSceneIsUnknownToThisOne()
        {
            var made = Drawn(null, "Lamp", wood).gameObject;
            var prefab = PrefabUtility.SaveAsPrefabAsset(made, Folder + "/Lamp.prefab");
            Object.DestroyImmediate(made);
            var lamp = (GameObject)PrefabUtility.InstantiatePrefab(prefab, crate);

            Assert.AreSame(lamp, ScanScene().Single(i => i.kind == CleanupScene.Issue.Kind.OrphanedLod).gameObject);
        }

        [Test]
        public void ALodGroupMadeInTheSceneOverAPrefabHasNoPrefabToCompareWith()
        {
            var root = new GameObject("Street");
            try
            {
                instance.transform.SetParent(root.transform, false);
                var near = crate.Find(Lod0).GetComponent<Renderer>();
                Drawn(root.transform, "Lamp", wood);
                var group = root.AddComponent<LODGroup>();
                group.SetLODs(new[] { new LOD(.5f, new[] { near }) });
                var issues = new List<CleanupScene.Issue>();
                CleanupScene.Scan(root.transform, group, issues);
                Assert.IsFalse(issues.Any(i => i.kind == CleanupScene.Issue.Kind.OrphanedLod));
            }
            finally
            {
                instance.transform.SetParent(null, false);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void AFixedMaterialIsAnOverrideOfTheInstance()
        {
            var far = crate.Find(Lod1).GetComponent<Renderer>();
            var entries = new[] { Lod0, Lod1 }.Select((name, lod) =>
            {
                var filter = crate.Find(name).GetComponent<MeshFilter>();
                return new MeshEntry { renderer = filter.GetComponent<Renderer>(), meshFilter = filter, originalMesh = mesh, fbxMesh = mesh, lodIndex = lod, meshGroupKey = "Crate" };
            }).ToList();
            var issues = new List<CleanupMaterials.Issue>();
            CleanupMaterials.Scan(entries, issues);

            CleanupMaterials.Fix(issues);

            Assert.AreSame(wood, far.sharedMaterial);
            Assert.IsTrue(Overrides(far).Any(m => m.propertyPath.StartsWith("m_Materials") && m.objectReference == wood));
        }

        [Test]
        public void ARenamedObjectAndARendererTurnedOffAreOverridesOfTheInstance()
        {
            var decal = crate.Find(Decal).gameObject;
            var drawn = crate.Find(Collision).GetComponent<Renderer>();
            CleanupScene.Fix(ScanScene().Where(i => i.kind == CleanupScene.Issue.Kind.InvalidChars).ToList(), go => go, lodGroup);
            var colliders = new List<CleanupColliders.Issue>();
            CleanupColliders.Scan(crate, colliders);
            CleanupColliders.Fix(colliders.Where(i => i.kind == CleanupColliders.Issue.Kind.RendererActive).ToList());

            Assert.AreEqual("Crate_Decal", decal.name);
            Assert.IsTrue(Overrides(decal).Any(m => m.propertyPath == "m_Name" && m.value == "Crate_Decal"));
            Assert.IsFalse(drawn.enabled);
            Assert.IsTrue(Overrides(drawn).Any(m => m.propertyPath == "m_Enabled" && m.value == "0"));
        }
    }
}
