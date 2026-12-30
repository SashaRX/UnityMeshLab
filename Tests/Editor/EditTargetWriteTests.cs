using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    // Which level an operation writes to (EditTargetChoice) and the write itself (EditTargetWrite):
    // the instance's overrides with Undo, or a prefab of the chain, loaded, edited and saved.
    public sealed class EditTargetWriteTests
    {
        const string Folder = "Assets/__MeshLabEditTargetWriteTests";
        GameObject basePrefab, variant, instance;

        static readonly EditOperation Hierarchy = new EditOperation("Tests.Hierarchy", "Fix", EditLevel.Instance, EditLevel.Prefab);
        static readonly EditOperation InstanceOnly = new EditOperation("Tests.InstanceOnly", "Strip", EditLevel.Instance);
        static readonly EditOperation ModelOnly = new EditOperation("Tests.ModelOnly", "Save", EditLevel.Model);

        [SetUp]
        public void CreatePrefabs()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", Folder.Substring("Assets/".Length));
            var go = new GameObject("Barrier");
            new GameObject("Body").transform.SetParent(go.transform, false);
            new GameObject("Body_COL").transform.SetParent(go.transform, false);
            basePrefab = PrefabUtility.SaveAsPrefabAsset(go, Folder + "/Barrier.prefab");
            Object.DestroyImmediate(go);

            var temp = (GameObject)PrefabUtility.InstantiatePrefab(basePrefab);
            variant = PrefabUtility.SaveAsPrefabAsset(temp, Folder + "/Barrier_Red.prefab");
            Object.DestroyImmediate(temp);

            instance = (GameObject)PrefabUtility.InstantiatePrefab(variant);
        }

        [TearDown]
        public void Cleanup()
        {
            if (instance) Object.DestroyImmediate(instance);
            AssetDatabase.DeleteAsset(Folder);
        }

        static EditTargetLink Link(EditLevel level, string path = null, bool variant = false)
            => new EditTargetLink(level, null, path) { Variant = variant, PrefabInstance = level == EditLevel.Instance };

        static EditTargetChain Chain() => EditTargetChain.Of(null, new[]
        {
            Link(EditLevel.Instance),
            Link(EditLevel.Prefab, "Assets/Barrier_Red.prefab", true),
            Link(EditLevel.Prefab, "Assets/Barrier.prefab"),
            Link(EditLevel.Model, "Assets/Barrier.fbx"),
        });

        // ── Choice ──

        [Test]
        public void HierarchyOperationDefaultsToTheNearestPrefab()
        {
            var chain = Chain();
            Assert.AreSame(chain.Links[1], EditTargetChoice.Target(Hierarchy, chain, null));
        }

        [Test]
        public void KeptPickNamesTheLevelByItsPlace()
        {
            var chain = Chain();
            var choices = EditTargetChoice.Choices(Hierarchy, chain);
            Assert.AreEqual(3, choices.Count, "Instance and both prefabs; never the model.");
            Assert.AreSame(chain.Links[0], EditTargetChoice.Target(Hierarchy, chain, "instance"));
            Assert.AreSame(chain.Links[2], EditTargetChoice.Target(Hierarchy, chain, "prefab:1"));
            Assert.AreEqual("prefab:1", EditTargetChoice.PickOf(choices, chain.Links[2]));
        }

        [Test]
        public void PickTheChainLacksFallsBackToTheDefault()
        {
            var chain = Chain();
            Assert.AreSame(chain.Links[1], EditTargetChoice.Target(Hierarchy, chain, "prefab:5"));
            Assert.AreSame(chain.Links[1], EditTargetChoice.Target(Hierarchy, chain, "nonsense"));
        }

        [Test]
        public void PlainSceneObjectWritesToItself()
        {
            var chain = EditTargetChain.Of(null, new[] { new EditTargetLink(EditLevel.Instance, null, null) });
            Assert.AreSame(chain.Links[0], EditTargetChoice.Target(Hierarchy, chain, null));
        }

        [Test]
        public void ModelOperationHasOnlyTheModel()
        {
            var chain = Chain();
            Assert.AreSame(chain.Links[3], EditTargetChoice.Target(ModelOnly, chain, "instance"));
            Assert.IsNull(EditTargetChoice.Target(ModelOnly, EditTargetChain.Of(null, new[] { Link(EditLevel.Instance) }), null));
        }

        [Test]
        public void PrefabOpenInPrefabModeStandsForTheInstance()
        {
            var stage = new EditTargetLink(EditLevel.Prefab, null, "Assets/Barrier.prefab") { OpenInPrefabMode = true };
            var chain = EditTargetChain.Of(null, new[] { stage });
            Assert.AreSame(stage, EditTargetChoice.Target(InstanceOnly, chain, null));
        }

        // ── Write ──

        static bool Rename(GameObject root, System.Func<GameObject, GameObject> map, GameObject sceneChild, string name)
        {
            var go = map(sceneChild);
            if (go == null) return false;
            Undo.RecordObject(go, "Rename");
            go.name = name;
            return true;
        }

        [Test]
        public void InstanceLevelEditsTheSceneAsAnOverride()
        {
            var chain = EditTargetChain.Resolve(instance);
            var body = instance.transform.Find("Body").gameObject;

            bool changed = EditTargetWrite.Run(chain.Instance, instance, "Test", (root, map) => Rename(root, map, body, "Body_LOD0"));

            Assert.IsTrue(changed);
            Assert.AreEqual("Body_LOD0", body.name);
            Assert.IsNotNull(variant.transform.Find("Body"), "The prefab keeps its name.");
            Assert.IsNotNull(basePrefab.transform.Find("Body"));
        }

        [Test]
        public void NearestPrefabLevelSavesTheVariantAndTheInstanceTakesIt()
        {
            var chain = EditTargetChain.Resolve(instance);
            var body = instance.transform.Find("Body").gameObject;
            // Kept for the session: another test of this fixture may have saved the prefab of this path.
            string baseBackup = EditTargetWrite.BackupOf(Folder + "/Barrier.prefab");

            bool changed = EditTargetWrite.Run(chain.NearestPrefab, instance, "Test", (root, map) => Rename(root, map, body, "Body_LOD0"));

            Assert.IsTrue(changed);
            var savedVariant = AssetDatabase.LoadAssetAtPath<GameObject>(Folder + "/Barrier_Red.prefab");
            Assert.IsNotNull(savedVariant.transform.Find("Body_LOD0"), "The variant took the change.");
            string kept = System.IO.File.ReadAllText(System.IO.Path.Combine(EditTargetWrite.BackupOf(Folder + "/Barrier_Red.prefab"), "files", Folder, "Barrier_Red.prefab"));
            StringAssert.DoesNotContain("Body_LOD0", kept, "The copy holds the prefab as it was before the save.");
            Assert.AreEqual(baseBackup, EditTargetWrite.BackupOf(Folder + "/Barrier.prefab"), "The base was not written.");
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(Folder + "/Barrier.prefab").transform.Find("Body"), "The base prefab is left as it is.");
            Assert.IsNotNull(instance.transform.Find("Body_LOD0"), "The instance shows its prefab's change.");
            Assert.AreEqual(0, EditTargetChain.Resolve(instance).Instance.Overrides, "No override is left on the instance.");
        }

        [Test]
        public void APrefabThatCannotBeCopiedIsNotSaved()
        {
            var chain = EditTargetChain.Resolve(instance);
            var body = instance.transform.Find("Body").gameObject;
            string file = System.IO.Path.GetFullPath(Folder + "/Barrier_Red.prefab"), before = System.IO.File.ReadAllText(file);
            System.IO.FileStream held = null;
            try
            {
                var error = Assert.Throws<System.InvalidOperationException>(() => EditTargetWrite.Run(chain.NearestPrefab, instance, "Test", (root, map) =>
                {
                    // Another program takes the file while the edit runs.
                    held = System.IO.File.Open(file, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.None);
                    return Rename(root, map, body, "Body_LOD0");
                }));
                StringAssert.Contains("nothing was saved", error.Message);
            }
            finally { held?.Dispose(); }
            Assert.AreEqual(before, System.IO.File.ReadAllText(file));
        }

        [Test]
        public void BasePrefabLevelSavesTheBase()
        {
            var chain = EditTargetChain.Resolve(instance);
            var collision = instance.transform.Find("Body_COL").gameObject;

            bool changed = EditTargetWrite.Run(chain.Links.Last(link => link.Level == EditLevel.Prefab), instance, "Test", (root, map) =>
            {
                var go = map(collision);
                if (go == null) return false;
                EditTargetWrite.Destroy(go);
                return true;
            });

            Assert.IsTrue(changed);
            Assert.IsNull(AssetDatabase.LoadAssetAtPath<GameObject>(Folder + "/Barrier.prefab").transform.Find("Body_COL"));
            Assert.IsNull(instance.transform.Find("Body_COL"), "Removed in the base, gone from the variant's instance too.");
        }

        [Test]
        public void ObjectTheInstanceAddedHasNoCounterpartInThePrefab()
        {
            var added = new GameObject("Extra");
            Undo.RegisterCreatedObjectUndo(added, "Add");
            added.transform.SetParent(instance.transform, false);
            added.transform.SetSiblingIndex(0);
            var body = instance.transform.Find("Body").gameObject;

            var contents = PrefabUtility.LoadPrefabContents(Folder + "/Barrier_Red.prefab");
            try
            {
                var map = EditTargetWrite.MapInto(instance, contents, Folder + "/Barrier_Red.prefab");
                Assert.IsFalse(map.ContainsKey(added));
                Assert.AreEqual("Body", map[body].name, "An added child before it shifts nothing.");
            }
            finally { PrefabUtility.UnloadPrefabContents(contents); }
        }

        [Test]
        public void RenamedChildMapsToItsOwnSourceNotTheNameItTook()
        {
            var body = instance.transform.Find("Body").gameObject;
            Undo.RecordObject(body, "Rename");
            body.name = "Body_COL";
            PrefabUtility.RecordPrefabInstancePropertyModifications(body);

            var contents = PrefabUtility.LoadPrefabContents(Folder + "/Barrier.prefab");
            try
            {
                var map = EditTargetWrite.MapInto(instance, contents, Folder + "/Barrier.prefab");
                Assert.AreEqual("Body", map[body].name, "The renamed child is still the base's Body.");
                Assert.AreEqual("Body_COL", map[instance.transform.GetChild(1).gameObject].name);
            }
            finally { PrefabUtility.UnloadPrefabContents(contents); }
        }

        [Test]
        public void ObjectALodGroupShowsIsUsedByIt()
        {
            var root = new GameObject("Lods", typeof(LODGroup));
            try
            {
                var shown = GameObject.CreatePrimitive(PrimitiveType.Cube);
                shown.transform.SetParent(root.transform, false);
                var loose = new GameObject("Loose");
                loose.transform.SetParent(root.transform, false);
                var lodGroup = root.GetComponent<LODGroup>();
                lodGroup.SetLODs(new[] { new LOD(.5f, new Renderer[] { shown.GetComponent<MeshRenderer>() }) });

                Assert.IsTrue(CleanupScene.UsedBy(lodGroup, shown), "Fix Scene must not delete it from that level.");
                Assert.IsFalse(CleanupScene.UsedBy(lodGroup, loose));
                Assert.IsFalse(CleanupScene.UsedBy(null, shown));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void LodGroupThatMatchesItsNamesIsLeft()
        {
            var root = new GameObject("Lods", typeof(LODGroup));
            try
            {
                var lod0 = GameObject.CreatePrimitive(PrimitiveType.Cube); lod0.name = "Body_LOD0"; lod0.transform.SetParent(root.transform, false);
                var lod1 = GameObject.CreatePrimitive(PrimitiveType.Cube); lod1.name = "Body_LOD1"; lod1.transform.SetParent(root.transform, false);
                var lodGroup = root.GetComponent<LODGroup>();
                lodGroup.SetLODs(new[]
                {
                    new LOD(.7f, new Renderer[] { lod0.GetComponent<MeshRenderer>() }),
                    new LOD(.1f, new Renderer[] { lod1.GetComponent<MeshRenderer>() }),
                });
                Assert.IsTrue(CleanupScene.LodsMatchNames(lodGroup), "Its own levels match: Fix Scene keeps its transitions.");

                lod1.name = "Body_LOD2";
                Assert.IsTrue(CleanupScene.LodsMatchNames(lodGroup), "A number no object has is no level: the gap is closed.");

                lod0.name = "Body_LOD1";
                lod1.name = "Body_LOD0";
                Assert.IsFalse(CleanupScene.LodsMatchNames(lodGroup), "The levels stand the other way round than the names say.");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void CollisionNodeRenamedOnTheInstanceIsNoOrphanAtItsPrefab()
        {
            var chain = EditTargetChain.Resolve(instance);
            var col = instance.transform.Find("Body_COL").gameObject;
            col.name = "Body_LOD2";
            PrefabUtility.RecordPrefabInstancePropertyModifications(col);

            string kept = null;
            EditTargetWrite.Run(chain.NearestPrefab, instance, "Test", (root, map) =>
            {
                kept = CleanupScene.OrphanKeptBecause(null, col, map(col));
                return false;
            });
            StringAssert.Contains("collision", kept ?? "", "At the prefab it is still Body_COL: Fix Scene must not delete it.");
        }

        [Test]
        public void RendererRenamedToALodOnTheInstanceIsNoOrphanAtItsPrefab()
        {
            var go = new GameObject("Window");
            var glass = GameObject.CreatePrimitive(PrimitiveType.Quad);
            glass.name = "Glass";
            glass.transform.SetParent(go.transform, false);
            var prefab = PrefabUtility.SaveAsPrefabAsset(go, Folder + "/Window.prefab");
            Object.DestroyImmediate(go);
            var shown = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                var shownGlass = shown.transform.Find("Glass").gameObject;
                shownGlass.name = "Glass_LOD2";
                PrefabUtility.RecordPrefabInstancePropertyModifications(shownGlass);
                var shownLods = shown.AddComponent<LODGroup>();
                Assert.IsNull(CleanupScene.OrphanKeptBecause(shownLods, shownGlass, shownGlass), "On the instance its overridden name reads as a LOD.");

                string kept = null;
                EditTargetWrite.Run(EditTargetChain.Resolve(shown).NearestPrefab, shown, "Test", (root, map) =>
                {
                    kept = CleanupScene.OrphanKeptBecause(null, shownGlass, map(shownGlass));
                    return false;
                });
                Assert.IsNotNull(kept, "At the prefab it is Glass, the prefab's own renderer: Fix Scene must not delete it.");
            }
            finally { Object.DestroyImmediate(shown); }
        }

        [Test]
        public void NoOrphanWhereTheLevelHasNoLodGroup()
        {
            // The instance added the LODGroup: its prefab's LOD children are no orphans there.
            var root = new GameObject("Lods");
            try
            {
                var lod1 = GameObject.CreatePrimitive(PrimitiveType.Cube); lod1.name = "Body_LOD1"; lod1.transform.SetParent(root.transform, false);
                Assert.IsNotNull(CleanupScene.OrphanKeptBecause(null, lod1, lod1));
                Assert.IsNull(CleanupScene.OrphanKeptBecause(root.AddComponent<LODGroup>(), lod1, lod1));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void RootWithoutAMeshAtTheLevelWrittenToIsNotCountedMoved()
        {
            // The instance added a root mesh its prefab lacks: the prefab's root has nothing to move, and
            // its LODGroup must not be rebuilt for it.
            var root = new GameObject("Lods", typeof(LODGroup));
            try
            {
                var lod0 = GameObject.CreatePrimitive(PrimitiveType.Cube); lod0.name = "Body_LOD0"; lod0.transform.SetParent(root.transform, false);
                var lodGroup = root.GetComponent<LODGroup>();
                lodGroup.SetLODs(new[] { new LOD(.5f, new Renderer[] { lod0.GetComponent<MeshRenderer>() }) });

                var moved = CleanupScene.MoveRootMeshes(new[] { root }, lodGroup);
                Assert.AreEqual(0, moved.Count);
                Assert.AreEqual(1, root.transform.childCount, "Nothing was added to the root.");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void VariantLevelKeepsARenameOfAnInheritedObject()
        {
            var chain = EditTargetChain.Resolve(instance);
            var body = instance.transform.Find("Body").gameObject;

            EditTargetWrite.Run(chain.NearestPrefab, instance, "Test", (root, map) =>
            {
                var go = map(body);
                go.name = "Body_LOD0";
                return true;
            });

            AssetDatabase.ImportAsset(Folder + "/Barrier_Red.prefab", ImportAssetOptions.ForceUpdate);
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(Folder + "/Barrier_Red.prefab").transform.Find("Body_LOD0"),
                "The variant keeps the rename as its override, set without Undo or a record by the edit.");
        }

        [Test]
        public void EditThatChangesNothingDoesNotSave()
        {
            var chain = EditTargetChain.Resolve(instance);
            string before = System.IO.File.ReadAllText(Folder + "/Barrier_Red.prefab");

            Assert.IsFalse(EditTargetWrite.Run(chain.NearestPrefab, instance, "Test", (root, map) => false));
            Assert.AreEqual(before, System.IO.File.ReadAllText(Folder + "/Barrier_Red.prefab"));
        }
    }
}
