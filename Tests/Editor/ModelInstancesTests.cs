// ModelInstancesTests.cs — the models an object is made of, on imported temporary FBX files: found through the prefab links
// Unity keeps, offered by the window's Target fold, and the one picked there worked on by the reStruct tab.
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public class ModelInstancesTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        string folder, body, door;
        GameObject car;
        bool foldWasOpen;
        PivotTool tool;

        // Car.prefab: Body (Body.fbx), Doors (an empty object) with two copies of Door.fbx below it.
        [SetUp]
        public void MakeACar()
        {
            foldWasOpen = UiFolds.Get(UiEditTarget.FoldKey, false);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            folder = "Assets/MeshLabModels_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            body = Model("Body.fbx");
            door = Model("Door.fbx");
            var built = new GameObject("Car");
            Stand(body, built.transform);
            var doors = new GameObject("Doors").transform;
            doors.SetParent(built.transform, false);
            Stand(door, doors).name = "Door_L";
            Stand(door, doors).name = "Door_R";
            var prefab = PrefabUtility.SaveAsPrefabAsset(built, folder + "/Car.prefab");
            Object.DestroyImmediate(built);
            car = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            tool = new PivotTool();
        }

        [TearDown]
        public void Clean()
        {
            Selection.activeObject = null;
            UiFolds.Set(UiEditTarget.FoldKey, foldWasOpen);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(folder);
        }

        string Model(string file)
        {
            string path = folder + "/" + file;
            FbxNodeRenameTests.WriteModel(Path.GetFullPath(path));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            return path;
        }

        static GameObject Stand(string model, Transform parent)
            => (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(model), parent);

        GameObject In(string path) => car.transform.Find(path).gameObject;

        IUvToolModelPick Pick => tool;

        // The selection as the window hears of it: the tab reads on the next layout pass.
        GameObject Select(GameObject go)
        {
            Selection.activeGameObject = go;
            typeof(PivotTool).GetField("stale", Private).SetValue(tool, true);
            return Pick.ReadModels();
        }

        PivotTarget Target => (PivotTarget)typeof(PivotTool).GetField("target", Private).GetValue(tool);

        [Test]
        public void AModelIsKnownByItsCopysRootAlone()
        {
            Assert.IsNotNull(ModelInstances.ModelOf(In("Body"), out string path));
            Assert.AreEqual(body, path);
            Assert.IsNull(ModelInstances.ModelOf(In("Body/Crate"), out path), "a part of the copy");
            Assert.IsNull(path);
            Assert.IsNull(ModelInstances.ModelOf(car, out _), "a prefab built of models is none itself");
            Assert.IsNull(ModelInstances.ModelOf(null, out _));
        }

        [Test]
        public void EachFileIsListedOnceWithItsFirstCopy()
        {
            var found = new List<ModelInstances.Found>();
            Assert.IsTrue(ModelInstances.Under(car, 1000, 10, found));
            CollectionAssert.AreEqual(new[] { body, door }, found.Select(f => f.path));
            Assert.AreSame(In("Doors/Door_L"), found[1].instance);

            Assert.IsFalse(ModelInstances.Under(car, 3, 10, found), "more objects than may be walked through");
            Assert.IsEmpty(found);
            Assert.IsFalse(ModelInstances.Under(car, 1000, 1, found), "more models than one object is made of");
            Assert.IsEmpty(found);
        }

        [Test]
        public void TheModelsOfferedAreThoseOfTheObjectTheSelectionIsAPartOf()
        {
            var left = In("Doors/Door_L");
            Assert.AreSame(car, ModelInstances.RootFor(car, null, null));
            Assert.AreSame(car, ModelInstances.RootFor(In("Doors"), null, null), "an object of the prefab that is no model");
            Assert.AreSame(car, ModelInstances.RootFor(left, left, null), "a model nested in the prefab");
            Assert.IsNull(ModelInstances.RootFor(null, null, car));
            Assert.IsNull(ModelInstances.RootFor(AssetDatabase.LoadAssetAtPath<GameObject>(body), null, car), "an asset stands in no scene");

            var alone = Stand(door, null);
            Assert.AreSame(alone, ModelInstances.RootFor(alone, alone, car), "a model outside the object offered before");
            var group = new GameObject("Group");
            alone.transform.SetParent(group.transform);
            Assert.AreSame(group, ModelInstances.RootFor(alone, alone, group), "the list stays while the selection is in it");
        }

        [Test]
        public void AnObjectOfSeveralModelsAsksWhichAndOpensTarget()
        {
            UiFolds.Set(UiEditTarget.FoldKey, false);
            Assert.AreSame(car, Select(car));
            Assert.IsNull(Pick.PickedModel);
            Assert.IsTrue(UiFolds.Get(UiEditTarget.FoldKey, false), "the choice is made there");
            StringAssert.Contains("'Car' is made of 2 models", (string)typeof(PivotTool).GetField("noTarget", Private).GetValue(tool));

            UiFolds.Set(UiEditTarget.FoldKey, false);
            Assert.AreSame(car, Select(car));
            Assert.IsFalse(UiFolds.Get(UiEditTarget.FoldKey, false), "closed by the user, it stays closed");
        }

        [Test]
        public void AClickOnAModelRowWorksOnThatModel()
        {
            Select(car);
            Pick.PickModel(door);
            UiLater.Tick();
            Assert.AreSame(In("Doors/Door_L"), Selection.activeGameObject, "the selection says which model is worked on");
            Assert.AreSame(car, Pick.ReadModels(), "the other models are still offered");
            Assert.AreEqual(door, Pick.PickedModel);
            Assert.AreSame(In("Doors/Door_L").transform, Target.instance);

            Pick.PickModel(body);
            UiLater.Tick();
            Assert.AreSame(car, Pick.ReadModels());
            Assert.AreEqual(body, Pick.PickedModel);
        }

        [Test]
        public void TheOnlyModelOfAnObjectIsTaken()
        {
            var doors = In("Doors");
            PrefabUtility.UnpackPrefabInstance(car, PrefabUnpackMode.OutermostRoot, InteractionMode.AutomatedAction);
            Assert.AreSame(doors, Select(doors), "the object selected");
            Assert.AreEqual(door, Pick.PickedModel, "two copies of one file are one model");
            Assert.AreSame(doors, Selection.activeGameObject, "the selection is left as it is");
        }

        [Test]
        public void TheTargetListsTheModelsAnObjectRendersWithoutLoadingThem()
        {
            var links = EditTargetChain.Resolve(car, false).Links.Where(link => link.Level == EditLevel.Model).ToList();
            CollectionAssert.AreEqual(new[] { body, door }, links.Select(link => link.AssetPath));
            CollectionAssert.AreEqual(new[] { "Body.fbx", "Door.fbx" }, links.Select(link => link.Name));
            Assert.AreSame(AssetDatabase.LoadAssetAtPath<GameObject>(body), links[0].Root, "loaded when it is asked for");
        }

        [Test]
        public void ACopyInTheOpenScenesIsFoundAnActiveOneFirst()
        {
            In("Doors/Door_L").SetActive(false);
            Assert.AreSame(In("Doors/Door_R"), Look(door));
            In("Doors/Door_R").SetActive(false);
            Assert.AreSame(In("Doors/Door_L"), Look(door), "one that is turned off, where no other stands");
            Assert.AreSame(car, Look(folder + "/Car.prefab"), "a prefab's copy");
            Object.DestroyImmediate(car);
            Assert.IsNull(Look(body));
        }

        static GameObject Look(string path)
        {
            GameObject found = null;
            var steps = ModelInstances.Looking(path, go => found = go);
            while (steps.MoveNext()) Assert.That(steps.Current, Is.InRange(0f, 1f));
            return found;
        }

        [Test]
        public void ThePositionsOfAMeshWithReadWriteOffAreThoseOfItsWholeCopy()
        {
            var mesh = In("Body/Crate").GetComponent<MeshFilter>().sharedMesh;
            Assume.That(mesh.isReadable, Is.False);
            var copy = MeshAccess.ReadableCopy(mesh);
            try { CollectionAssert.AreEqual(copy.vertices, MeshAccess.Positions(mesh)); }
            finally { Object.DestroyImmediate(copy); }
            Assert.IsEmpty(MeshAccess.Positions(null));
        }
    }
}
#endif
