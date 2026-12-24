// PivotToolSelectionTests.cs — which model and which node reStruct works on as the selection changes, on a model imported
// and standing in a scene: a click on empty space keeps both, with the pivot placed there.
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class PivotToolSelectionTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        string folder;
        GameObject instance;
        PivotTool tool;

        [SetUp]
        public void SetUp()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            folder = "Assets/MeshLabPivotSelection_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            string model = folder + "/model.fbx";
            FbxNodeRenameTests.WriteModel(Path.GetFullPath(model));
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport);
            instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(model));
            tool = new PivotTool();
        }

        [TearDown]
        public void TearDown()
        {
            tool.OnDeactivate();
            Selection.activeGameObject = null;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(folder);
        }

        T Get<T>(string field) => (T)typeof(PivotTool).GetField(field, Private).GetValue(tool);
        void Set(string field, object value) => typeof(PivotTool).GetField(field, Private).SetValue(tool, value);
        void Call(string method) => typeof(PivotTool).GetMethod(method, Private, null, Type.EmptyTypes, null).Invoke(tool, null);

        string PickedNode => Get<PivotTarget>("target").nodes[Get<int>("edited")].name;

        // The model as the window shows it: through its LODGroup, or not at all.
        [TestCase(true)]
        [TestCase(false)]
        public void AClickOnEmptySpaceKeepsTheNodeAndThePivotPlacedOnIt(bool shownByTheWindow)
        {
            var context = new UvToolContext();
            if (shownByTheWindow)
            {
                var group = instance.AddComponent<LODGroup>();
                group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<Renderer>()) });
                context.Refresh(group);
            }
            tool.OnActivate(context, null);
            Selection.activeTransform = instance.GetComponentsInChildren<Transform>().Single(t => t.name == "Pin");
            Call("ReadTarget");
            Assert.AreEqual("Pin", PickedNode);
            var placed = new Vector3(1, 2, 3);
            Set("pivot", placed);

            Selection.activeGameObject = null;
            Call("Recheck");
            Assert.AreEqual("Pin", PickedNode);
            Assert.AreEqual(placed, Get<Vector3>("pivot"));

            // The same where the model is read anew: the hub's refresh, an Undo.
            Call("ReadTarget");
            Assert.AreEqual("Pin", PickedNode);
            Assert.AreEqual(placed, Get<Vector3>("pivot"));

            // Another node picked in the Hierarchy starts at its own pivot, as before.
            Selection.activeTransform = instance.GetComponentsInChildren<Transform>().Single(t => t.name == "Other");
            Call("Recheck");
            Assert.AreEqual("Other", PickedNode);
            Assert.AreEqual(Vector3.zero, Get<Vector3>("pivot"));
        }
    }
}
#endif
