// FbxNodeRenameLodTests.cs — a tree write that takes a LOD out of a model shown by a LODGroup over several objects: the
// part's LOD left stands in at the level that lost its own, in a scene and in a prefab, or the one named as it does.
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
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

        // One LOD away, or both: the level of the one with nothing in its place shows the new one too.
        [TestCase(false)]
        [TestCase(true)]
        public void ALodReplacedInOneWriteIsShownAtItsLevel(bool bothLeave)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var car = Car();
            string prefabPath = folder + "/Car.prefab", scenePath = folder + "/Car.unity";
            Assert.IsNotNull(PrefabUtility.SaveAsPrefabAsset(car, prefabPath));
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, scenePath));
            float replaced = car.GetComponent<LODGroup>().GetLODs()[1].renderers[0].bounds.size.x;

            // The second LOD away and another mesh of the model put in its place, under its name.
            var steps = new[] { RemoveHierarchyNode("Body_LOD1[0]"), MoveHierarchyNode("Holder[0]/Pin[0]", "."), RenameHierarchyNode("Pin[0]", "Body_LOD1") };
            if (bothLeave) steps = steps.Prepend(RemoveHierarchyNode("Body_LOD0[0]")).ToArray();
            var outcome = FbxNodeRename.ApplyHierarchy(model, steps, null, true);
            Assert.IsTrue(outcome.Done, outcome.refusal);

            void Shows(GameObject shown)
            {
                var lods = shown.GetComponent<LODGroup>().GetLODs();
                Assert.AreEqual(2, lods.Length);
                CollectionAssert.AreEqual(new[] { bothLeave ? "Body_LOD1" : "Body_LOD0", "Wheel_A" }, lods[0].renderers.Select(r => r != null ? r.name : null));
                CollectionAssert.AreEqual(new[] { "Body_LOD1", "Wheel_B" }, lods[1].renderers.Select(r => r != null ? r.name : null));
                Assert.Less(lods[1].renderers[0].GetComponent<MeshFilter>().sharedMesh.bounds.size.x, replaced * .5f, "the mesh put there, not the one that left");
            }
            // As its file has it, not as it stood open through the import.
            Shows(EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single).GetRootGameObjects().Single());
            AssetDatabase.ImportAsset(prefabPath);
            Shows(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath));
        }
    }
}
#endif
