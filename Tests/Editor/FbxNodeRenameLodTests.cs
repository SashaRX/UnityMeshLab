// FbxNodeRenameLodTests.cs — a tree write that takes a LOD out of a model shown by a LODGroup over several objects: the
// part's LOD left stands in at the level that lost its own, in a scene and in a prefab. And a write that goes on past a
// scene saved for it which has unsaved changes again.
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public partial class FbxNodeRenameTests
    {
        // Car: a LODGroup of two levels, each showing the body's LOD from the model and a wheel of the car's own.
        GameObject Car()
        {
            var named = FbxNodeRename.ApplyHierarchy(model, new[] { RenameHierarchyNode("Crate[0]", "Body_LOD0"), RenameHierarchyNode("Other[0]", "Body_LOD1") });
            Assert.IsTrue(named.Done, named.refusal);
            var car = new GameObject("Car");
            var body = (GameObject)PrefabUtility.InstantiatePrefab(Model, car.transform);
            Renderer Wheel(string name)
            {
                var wheel = GameObject.CreatePrimitive(PrimitiveType.Cube);
                wheel.name = name;
                wheel.transform.SetParent(car.transform, false);
                return wheel.GetComponent<Renderer>();
            }
            Renderer Body(string name) => Deep(body.transform, name).GetComponent<Renderer>();
            car.AddComponent<LODGroup>().SetLODs(new[]
            {
                new LOD(.5f, new[] { Body("Body_LOD0"), Wheel("Wheel_A") }),
                new LOD(.1f, new[] { Body("Body_LOD1"), Wheel("Wheel_B") }),
            });
            return car;
        }

        static void AssertCarShows(GameObject car, string body)
        {
            var lods = car.GetComponent<LODGroup>().GetLODs();
            CollectionAssert.AreEqual(new[] { .5f, .1f }, lods.Select(lod => lod.screenRelativeTransitionHeight));
            CollectionAssert.AreEqual(new[] { body, "Wheel_A" }, lods[0].renderers.Select(r => r != null ? r.name : null));
            CollectionAssert.AreEqual(new[] { body, "Wheel_B" }, lods[1].renderers.Select(r => r != null ? r.name : null));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AGroupOverSeveralObjectsShowsTheLodLeftAtTheLevelThatLostItsOwn(bool firstLeaves)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var car = Car();
            string prefabPath = folder + "/Car.prefab", scenePath = folder + "/Car.unity";
            Assert.IsNotNull(PrefabUtility.SaveAsPrefabAsset(car, prefabPath));
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, scenePath));

            // The first LOD away and the next one named as it: the one that stands in takes a new ID in the same write.
            var steps = firstLeaves
                ? new[] { RemoveHierarchyNode("Body_LOD0[0]"), RenameHierarchyNode("Body_LOD1[0]", "Body_LOD0") }
                : new[] { RemoveHierarchyNode("Body_LOD1[0]") };
            var outcome = FbxNodeRename.ApplyHierarchy(model, steps, null, true);
            Assert.IsTrue(outcome.Done, outcome.refusal);
            CollectionAssert.IsSubsetOf(new[] { prefabPath, scenePath }, outcome.rebound);
            Assert.IsTrue(outcome.warnings.Any(w => w.Contains(scenePath) && w.Contains("1 LOD slot(s) now show the nearest LOD left")),
                string.Join(" | ", outcome.warnings));

            AssertCarShows(SceneManager.GetSceneByPath(scenePath).GetRootGameObjects().Single(), "Body_LOD0");
            AssetDatabase.ImportAsset(prefabPath);
            AssertCarShows(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath), "Body_LOD0");
        }

        [Test]
        public void ASceneSavedForTheWriteThatChangedAgainIsSavedWithItAndDoesNotRefuseIt()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            PrefabUtility.InstantiatePrefab(Model, scene);
            string scenePath = folder + "/SetUpOnSave.unity";
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, scenePath));
            // As a script of the project that sets its scene up on every save does.
            void Change(string name)
            {
                SceneManager.MoveGameObjectToScene(new GameObject(name), scene);
                EditorSceneManager.MarkSceneDirty(scene);
            }
            Change("Set up on save");
            Assert.IsFalse(FbxNodeRename.ApplyHierarchy(model, RemoveHolder(), null, true).Done, "a scene not saved for it refuses it still");

            var outcome = HierarchyAfterWorker(() => FbxNodeRename.ApplyHierarchy(model, RemoveHolder(), null, true, new[] { scenePath }),
                () => Change("Changed while the FBX was edited"));

            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.IsEmpty(outcome.unsavedScenes);
            Assert.IsNull(Deep(Model.transform, "Holder"));
            Assert.IsTrue(outcome.warnings.Any(w => w.Contains(scenePath) && w.Contains("was saved before its file was rebound")),
                string.Join(" | ", outcome.warnings));
            string saved = File.ReadAllText(scenePath);
            StringAssert.Contains("m_Name: Set up on save", saved, "nothing the scene held is lost");
            StringAssert.Contains("m_Name: Changed while the FBX was edited", saved);
        }
    }
}
#endif
