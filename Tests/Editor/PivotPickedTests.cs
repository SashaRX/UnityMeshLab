// PivotPickedTests.cs — the reStruct tab over an imported model: which of its meshes the rows picked in the tree light in
// the 3D view, and the read that a saved scene makes the tab take as out of date brought up to date before the write goes on.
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

namespace SashaRX.UnityMeshLab.Tests
{
    public class PivotPickedTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        string folder;
        PivotTool tool;

        // The model of FbxNodeRenameTests: Crate, Holder with Pin below it, Other.
        [SetUp]
        public void ReadAModel()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            folder = "Assets/MeshLabPicked_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            string model = folder + "/Model.fbx";
            FbxNodeRenameTests.WriteModel(Path.GetFullPath(model));
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport);
            Selection.activeGameObject = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(model));
            tool = new PivotTool();
            Read();
            Assert.IsNotNull(Draft);
        }

        [TearDown]
        public void Clean()
        {
            Selection.activeObject = null;
            tool.OnWindowClosing();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(folder);
        }

        T Get<T>(string field) => (T)typeof(PivotTool).GetField(field, Private).GetValue(tool);

        void Set(string field, object value) => typeof(PivotTool).GetField(field, Private).SetValue(tool, value);

        object Call(string method) => typeof(PivotTool).GetMethod(method, Private, null, Type.EmptyTypes, null).Invoke(tool, null);

        void Read() => Call("ReadTarget");

        PivotHierarchyDraft Draft => Get<PivotHierarchyDraft>("draft");

        int Row(string name) => Draft.Items.Single(item => item.name == name).id;

        // The names of the meshes lit with these rows picked.
        List<string> Lit(params string[] rows)
        {
            var picked = Get<HashSet<int>>("picked");
            picked.Clear();
            picked.UnionWith(rows.Select(Row));
            var target = Get<PivotTarget>("target");
            return tool.PickedMeshes().Select(k => target.shownSource[k].name).OrderBy(name => name, StringComparer.Ordinal).ToList();
        }

        [Test]
        public void ARowLightsItsMeshAndThoseBelowIt()
        {
            CollectionAssert.AreEqual(new[] { "Crate" }, Lit("Crate"));
            CollectionAssert.AreEqual(new[] { "Pin" }, Lit("Holder"), "a row with no mesh of its own");
            CollectionAssert.AreEqual(new[] { "Crate", "Pin" }, Lit("Crate", "Pin"));
        }

        [Test]
        public void TheWholeModelIsNotLit()
        {
            Assert.IsEmpty(Lit());
            Assert.IsEmpty(Lit(Draft.Items[0].name), "the root picked, as before any click");
            Assert.IsEmpty(Lit("Crate", "Holder", "Other"), "every mesh it has");
        }

        [Test]
        public void ARowLightsWhatTheTreeHasBelowItNow()
        {
            Assert.IsNull(Draft.Move(Row("Crate"), Row("Holder")));
            CollectionAssert.AreEqual(new[] { "Crate", "Pin" }, Lit("Holder"), "moved there and not written yet");
        }

        [Test]
        public void ASavedSceneDoesNotHoldTheWriteAfterIt()
        {
            Assert.IsNull(Draft.Rename(Row("Crate"), "Box"));
            var draft = Draft;
            // What the tab hears when a scene is saved: the hierarchy changed, though nothing of the model did.
            Set("maybeStale", true);
            Assert.AreEqual("The model changed: reading it again", Call("HierarchyBlockedBy"));

            Call("ReadUpToDate");

            Assert.IsNull(Call("HierarchyBlockedBy"));
            Assert.AreSame(draft, Draft);
            Assert.AreEqual(1, draft.Steps(out _).Count, "the edit still waits to be written");
        }

        [Test]
        public void AModelThatDidChangeIsReadAtOnce()
        {
            Assert.IsNull(Draft.Rename(Row("Crate"), "Box"));
            var before = Get<PivotTarget>("target");
            before.instance.Find("Other").localPosition += Vector3.up;
            Set("maybeStale", true);

            Call("ReadUpToDate");

            Assert.IsNull(Call("HierarchyBlockedBy"), "read now, not once the changes settle");
            Assert.AreNotSame(before, Get<PivotTarget>("target"));
            Assert.AreEqual(1, Draft.Steps(out _).Count);
        }
    }
}
#endif
