// CollisionTabTests.cs — the Collision tab around its generators: what a kind of object sets and Undo gives back,
// when a result may be saved and when it goes, which collision meshes of the model leave with a save, and the file
// a model's plan is kept in. No FBX and no window: a LODGroup of boxes, the tab over it.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>The tab's settings as the developer left them, put aside for a test and given back after it.</summary>
    internal sealed class CollisionTabPreferences : IDisposable
    {
        static readonly string Key = MeshLabWindowPreferences.Key("collision_mesh");
        readonly string kept = EditorPrefs.GetString(Key, "");

        internal CollisionTabPreferences() => EditorPrefs.DeleteKey(Key);

        public void Dispose()
        {
            if (kept.Length > 0) EditorPrefs.SetString(Key, kept);
            else EditorPrefs.DeleteKey(Key);
        }
    }

    public class CollisionTabTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        readonly List<Object> owned = new List<Object>();
        CollisionTabPreferences preferences;
        CollisionMeshTool tool;
        UvToolContext ctx;
        string folder, assets;

        [SetUp]
        public void SetUp()
        {
            preferences = new CollisionTabPreferences();
            Assume.That(UiJob.BusyReason, Is.Null, "No other operation holds the progress strip");
        }

        [TearDown]
        public void TearDown()
        {
            tool?.OnWindowClosing();
            tool = null;
            preferences?.Dispose();
            preferences = null;
            foreach (var obj in owned) if (obj) Object.DestroyImmediate(obj);
            owned.Clear();
            if (folder != null && Directory.Exists(folder)) Directory.Delete(folder, true);
            folder = null;
            if (assets != null) AssetDatabase.DeleteAsset(assets);
            assets = null;
        }

        // A LODGroup of that many boxes side by side, one level, and the tab over it with its rows read.
        void Model(int count)
        {
            ctx = new UvToolContext();
            ShowNewModel(count);
            tool = new CollisionMeshTool();
            tool.OnActivate(ctx, null);
            tool.ReadRowsWhenStale();
            Undo.IncrementCurrentGroup();
        }

        // Another such model in the window's place of the one before; the tab hears of it by its refresh.
        void ShowNewModel(int count)
        {
            var root = new GameObject("Blocks");
            owned.Add(root);
            ctx.LodGroup = root.AddComponent<LODGroup>();
            ctx.MeshEntries.Clear();
            for (int i = 0; i < count; i++)
            {
                CollisionTestShapes.GridBox(new Vector3(2, 1, 1), 2, out var positions, out var indices);
                var mesh = new Mesh { name = "Block" + i + "_LOD0" };
                mesh.SetVertices(positions);
                mesh.SetTriangles(indices, 0);
                owned.Add(mesh);
                var node = Child(root.transform, mesh.name);
                node.transform.localPosition = new Vector3(i * 3, 0, 0);
                node.AddComponent<MeshFilter>().sharedMesh = mesh;
                ctx.MeshEntries.Add(new MeshEntry { renderer = node.AddComponent<MeshRenderer>(), originalMesh = mesh, include = true, lodIndex = 0 });
            }
        }

        void ShowModel(LODGroup group, List<MeshEntry> entries)
        {
            ctx.LodGroup = group;
            ctx.MeshEntries.Clear();
            ctx.MeshEntries.AddRange(entries);
            tool.OnRefresh();
            tool.ReadRowsWhenStale();
        }

        GameObject Child(Transform parent, string name)
        {
            var node = new GameObject(name);
            owned.Add(node);
            node.transform.SetParent(parent, false);
            return node;
        }

        static string Block(int i) => CollisionHierarchyAnalyzer.PathPart("Block" + i + "_LOD0", 0);

        List<Mesh> Generated => (List<Mesh>)typeof(CollisionMeshTool).GetField("generatedMeshes", Private).GetValue(tool);
        List<CollisionReport.Node> Report => (List<CollisionReport.Node>)typeof(CollisionMeshTool).GetField("lastReport", Private).GetValue(tool);
        // These meshes are in memory, in no file: what the tests look at is the result, not the file it would go into.
        string Blocked => tool.ResultBlockedBy;
        string Unsaved => ((IUvToolUnsaved)tool).Unsaved;

        void Generate() => CollisionGenerateJobTests.RunToEnd(tool.GenerateJob());

        // Ctrl+Z and Ctrl+Y on a step of the tab: the window, which hears of them, asks each tab to take what is its own.
        void UndoOfTheTab()
        {
            Undo.PerformUndo();
            Assert.IsTrue(tool.TakeUndo(), "the step was the tab's");
        }

        void RedoOfTheTab()
        {
            Undo.PerformRedo();
            Assert.IsTrue(tool.TakeUndo(), "the step was the tab's");
        }

        // The hierarchy changed: what the editor's event tells the tab.
        void ReadRowsAgain()
        {
            typeof(CollisionMeshTool).GetField("partRowsStale", Private).SetValue(tool, true);
            tool.ReadRowsWhenStale();
        }

        // ── Kinds and Undo ──

        [Test]
        public void AKindOfObjectIsOneStepOfUndo_AndSoIsTheWayBack()
        {
            Model(2);
            Assert.AreEqual("", tool.CurrentKind(), "the tab starts on Automatic");
            tool.ApplyKind("Dynamic Prop");
            Assert.AreEqual("Dynamic Prop", tool.CurrentKind());
            Assert.AreEqual(CollisionPlan.Target.Dynamic, tool.plan.target);
            Undo.IncrementCurrentGroup();

            // Surface is another way to make it, not a plan: the plan stays for when the user comes back.
            tool.ApplyKind("Surface");
            Assert.AreEqual("Surface", tool.CurrentKind());
            UndoOfTheTab();
            Assert.AreEqual("Dynamic Prop", tool.CurrentKind());
            UndoOfTheTab();
            Assert.AreEqual("", tool.CurrentKind());
            Assert.AreEqual(CollisionPlan.Target.Static, tool.plan.target);
            RedoOfTheTab();
            Assert.AreEqual("Dynamic Prop", tool.CurrentKind());

            Undo.IncrementCurrentGroup();
            tool.ApplyKind("");
            Assert.IsFalse(CollisionPlan.SetsAnything(tool.plan), "Automatic is the plan that sets nothing");
        }

        [Test]
        public void AnUndoOfSomethingElse_IsNotTheTabs_AlsoWithASettingARoundingOff()
        {
            Model(1);
            tool.ApplyKind("Surface");
            tool.EditPlan("a method", () => CollisionPlan.Edit(tool.plan, Block(0)).method = CollisionPlan.Method.Hull);
            // What a slider that shows percent does to its value on the way there and back.
            var angle = typeof(CollisionMeshTool).GetField("simplifyFeatureAngle", Private);
            float rounded = (float)angle.GetValue(tool) + 1e-4f;
            angle.SetValue(tool, rounded);

            Undo.IncrementCurrentGroup();
            var node = ctx.MeshEntries[0].renderer.gameObject;
            Undo.RecordObject(node, "Rename");
            node.name = "Renamed";
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.AreEqual("Block0_LOD0", node.name);
            Assert.IsFalse(tool.TakeUndo(), "the window reads the model again after a step that is no tab's own");
            Assert.AreEqual(rounded, (float)angle.GetValue(tool));
            Assert.AreEqual(CollisionPlan.Method.Hull, CollisionPlan.Resolve(tool.plan, Block(0)).method);
        }

        [Test]
        public void TheTabSaysWhereItsChoicesAreKept_OnceThereIsOne()
        {
            Model(1);
            Assert.IsNull(tool.KeptWhere, "Automatic: there is nothing to keep");
            tool.ApplyKind("Architecture");
            StringAssert.Contains("in no FBX file", tool.KeptWhere, "a mesh in memory: no file to keep the plan by");
            tool.ApplyKind("Surface");
            StringAssert.Contains("in no FBX file", tool.KeptWhere, "one surface is the model's, as every kind is");
            tool.EditSettings("the way", () => SetWay(1));
            StringAssert.Contains("on this computer", tool.KeptWhere, "the settings of convex pieces are the project's, not the model's");
            StringAssert.StartsWith("Cut into Convex Pieces", tool.KeptWhere);
            StringAssert.Contains("every model you pick opens this way", tool.KeptWhere, "and so is the way itself: the next model is not Automatic");
        }

        [Test]
        public void TwoModelsInNoFbxFile_EachHaveTheirOwnPlanAndUndo()
        {
            Model(2);
            var first = ctx.LodGroup;
            var its = new List<MeshEntry>(ctx.MeshEntries);
            tool.ApplyKind("Dynamic Prop");
            Undo.IncrementCurrentGroup();
            tool.EditPlan("a method", () => CollisionPlan.Edit(tool.plan, Block(1)).method = CollisionPlan.Method.None);

            ShowNewModel(2);
            tool.OnRefresh();
            tool.ReadRowsWhenStale();
            Assert.IsFalse(CollisionPlan.SetsAnything(tool.plan), "nothing was chosen for the second model");
            Assert.AreEqual("", tool.CurrentKind());

            UndoOfTheTab();
            Assert.IsFalse(CollisionPlan.SetsAnything(tool.plan), "a step on the first model is no change of the second");

            // A tool that makes the LODGroup anew leaves the object, and with it the plan.
            var root = first.gameObject;
            Object.DestroyImmediate(first);
            ShowModel(root.AddComponent<LODGroup>(), its);
            Assert.AreEqual("Dynamic Prop", tool.CurrentKind(), "the first model's plan is there again, a step back");
            Assert.IsNull(CollisionPlan.Find(tool.plan, Block(1)));
        }

        [Test]
        public void KeepExistingOnAModelInNoFbxFile_IsThatModelsAlone_AndIsNotWrittenDown()
        {
            Model(1);
            tool.ApplyKind("Surface");
            Child(ctx.LodGroup.transform, "Block0_COL");
            ReadRowsAgain();
            tool.KeepExisting();
            CollectionAssert.AreEqual(new[] { "Block0_COL" }, tool.StayingInTheFile);

            ShowNewModel(1);
            Child(ctx.LodGroup.transform, "Block0_COL");
            tool.OnRefresh();
            tool.ReadRowsWhenStale();
            tool.ApplyKind("Surface");   // the way is the first model's own
            CollectionAssert.AreEqual(new[] { "Block0_COL" }, tool.LeavingWithTheSave(), "nobody asked to keep the second model's");
            StringAssert.DoesNotContain("scene:", EditorPrefs.GetString(MeshLabWindowPreferences.Key("collision_mesh"), ""),
                "the object's number is another object's in the next session");
        }

        [Test]
        public void AKindLeavesTheRowsBelowAsTheyWere()
        {
            Model(2);
            tool.EditPlan("a method", () => CollisionPlan.Edit(tool.plan, Block(1)).method = CollisionPlan.Method.None);
            tool.ApplyKind("Architecture");
            tool.ApplyKind("");
            Assert.AreEqual("", tool.CurrentKind());
            Assert.AreEqual(CollisionPlan.Method.None, CollisionPlan.Resolve(tool.plan, Block(1)).method);
        }

        [Test]
        public void TheSettingsAreThereInTheNextWindow()
        {
            Model(1);
            tool.EditSettings("the way", () => SetWay(1));
            NextWindow();
            Assert.AreEqual(1, Way, "convex pieces are the project's way");

            tool.ApplyKind("Surface");
            NextWindow();
            Assert.AreEqual(1, Way, "one surface was this model's, which is in no file: the project's way is as it was");
        }

        void NextWindow()
        {
            tool.OnWindowClosing();
            tool = new CollisionMeshTool();
            tool.OnActivate(ctx, null);
            tool.ReadRowsWhenStale();
        }

        // 0 One Surface, 1 Convex Pieces, 2 Per Part.
        static readonly FieldInfo WayField = typeof(CollisionMeshTool).GetField("mode", Private);
        void SetWay(int way) => WayField.SetValue(tool, Enum.ToObject(WayField.FieldType, way));
        int Way => (int)WayField.GetValue(tool);

        [Test]
        public void OneSurfaceIsKeptWithItsModel_NotTakenToTheNext()
        {
            Model(1);
            var triangles = typeof(CollisionMeshTool).GetField("simplifyTriangles", Private);
            var planModel = typeof(CollisionMeshTool).GetField("planModel", Private);
            tool.ApplyKind("Surface");
            tool.EditSettings("triangles", () => triangles.SetValue(tool, 900));
            Assert.AreEqual(900, tool.plan.surface.triangles);
            var ground = tool.plan;

            // The plan is that of another model's file: the one shown has its own.
            planModel.SetValue(tool, "Assets/Ground.fbx");
            ReadRowsAgain();
            Assert.AreEqual("", tool.CurrentKind(), "the next model starts on Automatic");
            Assert.AreEqual(CollisionSimplifier.DefaultTriangles, (int)triangles.GetValue(tool));

            // And back: the first one's plan is the shown model's again.
            var plans = (Dictionary<string, CollisionPlan.Model>)typeof(CollisionMeshTool).GetField("sessionPlans", Private).GetValue(tool);
            Assert.AreSame(ground, plans["Assets/Ground.fbx"]);
            plans[(string)planModel.GetValue(tool)] = ground;
            planModel.SetValue(tool, "Assets/Chair.fbx");
            ReadRowsAgain();
            Assert.AreEqual(0, Way);
            Assert.AreEqual(900, (int)triangles.GetValue(tool));
        }

        [Test]
        public void AModelWithoutALodGroup_IsOneLevelOfAllItsMeshes()
        {
            Model(2);
            tool.OnWindowClosing();
            var root = ctx.LodGroup.gameObject;
            Object.DestroyImmediate(ctx.LodGroup);
            ctx.RefreshStandaloneHierarchy(root);
            tool = new CollisionMeshTool();
            tool.OnActivate(ctx, null);
            tool.ReadRowsWhenStale();
            Assert.IsNull(ctx.LodGroup);
            StringAssert.Contains("press Generate", Blocked);
            Generate();
            Assert.IsNull(Blocked);
            Assert.AreEqual(2, Generated.Count);
            Assert.IsTrue(tool.ResultStands);
        }

        // ── The result ──

        [Test]
        public void WhatIsNotOfTheSettingsAnyMore_IsNotSaved()
        {
            Model(2);
            StringAssert.Contains("press Generate", Blocked);
            Assert.IsNull(Unsaved);
            Generate();
            Assert.IsNull(Blocked);
            Assert.IsTrue(tool.ResultStands);
            Assert.AreEqual("the collision meshes made", Unsaved);

            Undo.IncrementCurrentGroup();
            tool.EditPlan("a method", () => CollisionPlan.Edit(tool.plan, Block(1)).method = CollisionPlan.Method.Proxy);
            StringAssert.Contains("settings changed", Blocked);
            Assert.IsFalse(tool.ResultStands, "the screen shows another collision than the one made");
            Assert.AreEqual(2, Generated.Count, "it stays all the same: an Undo brings it back");
            UndoOfTheTab();
            Assert.IsNull(Blocked);
            Assert.IsTrue(tool.ResultStands);

            tool.ApplyKind("Surface");
            StringAssert.Contains("settings changed", Blocked);
            Generate();
            Assert.IsNull(Blocked);
        }

        [Test]
        public void AfterGenerate_TheModelIsStillInThe3DView_UnderItsCollision()
        {
            Model(2);
            Generate();
            var items = new List<MeshViewport3D.Item>();
            Assert.IsTrue(tool.Get3DContent(items));
            CollectionAssert.AreEqual(ctx.MeshEntries.ConvertAll(entry => entry.originalMesh), items.ConvertAll(item => item.mesh));
        }

        [Test]
        public void AMeshInNoFbxFile_IsSaidBeforeTheSaveButtonsAreOn()
        {
            Model(1);
            StringAssert.Contains("press Generate", ((IUvToolSave)tool).SaveBlockedBy, "nothing is made yet: that comes first");
            Generate();
            Assert.IsNull(Blocked, "the result itself is one to save");
            Assert.IsFalse(tool.CanExportFbx);
            StringAssert.Contains("comes from no FBX file", ((IUvToolSave)tool).SaveBlockedBy);
        }

        [Test]
        public void APartMovedAfterGenerate_HoldsTheSave_OneSurfaceDoesNotMind()
        {
            Model(2);
            Generate();
            ctx.MeshEntries[1].renderer.transform.localPosition += Vector3.up;
            tool.OnRefresh();
            StringAssert.Contains("model changed", Blocked, "parts are put together by where their objects stand");

            tool.ApplyKind("Surface");
            Generate();
            ctx.MeshEntries[1].renderer.transform.localPosition += Vector3.up;
            tool.OnRefresh();
            Assert.IsNull(Blocked, "each mesh is made on its own, in its own frame");
        }

        [Test]
        public void TheSameModelReadAgainKeepsTheResult_OtherMeshesDropIt()
        {
            Model(2);
            Generate();
            tool.OnRefresh();
            Assert.AreEqual(2, Generated.Count);
            Assert.AreEqual("the collision meshes made", Unsaved);

            var other = Object.Instantiate(ctx.MeshEntries[0].originalMesh);
            owned.Add(other);
            ctx.MeshEntries[0].originalMesh = other;
            tool.OnRefresh();
            Assert.IsEmpty(Generated);
            Assert.IsNull(Unsaved);
            StringAssert.Contains("press Generate", Blocked);
        }

        [Test]
        public void LettingTheWorkGo_LeavesNothingUnsaved()
        {
            Model(1);
            Generate();
            ((IUvToolUnsaved)tool).DropUnsaved();
            Assert.IsEmpty(Generated);
            Assert.IsNull(Unsaved);
        }

        [Test]
        public void TheLevelItIsMadeFrom_HoldsStillWhileAnyRunIsInFlight()
        {
            Model(1);
            UvProgress.Begin("A run of another tab");
            try { tool.MakeFrom(1); }
            finally { UvProgress.End(); }
            Assert.AreEqual(0, ctx.SourceLodIndex, "the run reads the level again for every level it makes");
            tool.MakeFrom(1);
            Assert.AreEqual(1, ctx.SourceLodIndex);
        }

        // ── Remove from FBX ──

        [Test]
        public void AFileWrittenWithoutAnImportSetting_HasNoCollisionAnyMore()
        {
            var end = new MeshAssetOperations.ToolSaveEnd();
            end.unfinished.Add("Assets/Bench.fbx");
            var (state, words) = CollisionMeshTool.RemovedWords(end, 1, "10:00");
            Assert.AreEqual(UiState.Warning, state);
            StringAssert.StartsWith("Taken out of Bench.fbx, 10:00", words);
            StringAssert.Contains("import setting", words);

            end = new MeshAssetOperations.ToolSaveEnd();
            end.written.Add("Assets/Bench.fbx");
            Assert.AreEqual((UiState.Ok, "Taken out of Bench.fbx, 10:00"), CollisionMeshTool.RemovedWords(end, 1, "10:00"));
            (state, words) = CollisionMeshTool.RemovedWords(end, 2, "10:00");
            Assert.AreEqual(UiState.Warning, state, "the other file still has it");
            StringAssert.Contains("1 file was not written", words);

            Assert.AreEqual(UiState.Error, CollisionMeshTool.RemovedWords(new MeshAssetOperations.ToolSaveEnd(), 1, "10:00").state);
            Assert.AreEqual(UiState.NotRun, CollisionMeshTool.RemovedWords(new MeshAssetOperations.ToolSaveEnd { cancelled = true }, 1, "10:00").state);
        }

        [Test]
        public void WhatIsKeptBesideAFileIsSaidOfThatFile()
        {
            StringAssert.Contains("though the FBX has none", CollisionMeshTool.KeptBesideWords(2, 0));
            string other = CollisionMeshTool.KeptBesideWords(1, 3);
            StringAssert.Contains("The collision of 1 mesh is still kept beside another FBX of this model", other);
            StringAssert.DoesNotContain("the FBX has none", other, "one of the model's files has a collision mesh");
        }

        // ── Make Colliders ──

        GameObject CollisionNode(Transform parent, string name)
        {
            CollisionTestShapes.GridBox(new Vector3(2, 1, 1), 2, out var positions, out var indices);
            var mesh = new Mesh { name = name };
            mesh.SetVertices(positions);
            mesh.SetTriangles(indices, 0);
            owned.Add(mesh);
            var node = Child(parent, name);
            node.AddComponent<MeshFilter>().sharedMesh = mesh;
            node.AddComponent<MeshRenderer>();
            return node;
        }

        [Test]
        public void EveryCollisionMeshGetsItsCollider_AlsoDeepInTheModel_AndWithNoRecipeForIt()
        {
            Model(2);
            var root = ctx.LodGroup.transform;
            CollisionNode(root, "Block0_COL");
            var group = Child(root, "Group").transform;
            var hulls = Child(group, "Block1_COL").transform;
            CollisionNode(hulls, "Block1_COL_Hull0");
            CollisionNode(hulls, "Block1_COL_Hull1");

            CollisionGenerateJobTests.RunToEnd(tool.MakeCollidersJob());
            Assert.AreEqual(3, root.GetComponentsInChildren<Collider>(true).Length, "one for every mesh, not for the first alone");
            Assert.IsTrue(root.TryGetComponent(out MeshCollider main) && main.sharedMesh != null, "the largest on the root");
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>(true))
                Assert.IsFalse(MeshNaming.IsCollision(renderer.name), renderer.name + " is still drawn");
            Assert.IsNull(tool.MakeCollidersJob(), "none is left without a collider");

            Undo.PerformUndo();
            Assert.IsEmpty(root.GetComponentsInChildren<Collider>(true), "one press is one step of Undo, for the deep ones too");
            Assert.IsNotNull(root.Find("Block0_COL"));
        }

        [Test]
        public void CollidersTakenBackByAnUndo_AreNotSaidToBeThere()
        {
            Model(1);
            CollisionNode(ctx.LodGroup.transform, "Block0_COL");
            CollisionGenerateJobTests.RunToEnd(tool.MakeCollidersJob());
            var words = typeof(CollisionMeshTool).GetField("collidersWords", Private);
            StringAssert.StartsWith("The collision mesh has its collider", (string)words.GetValue(tool));
            Undo.PerformUndo();
            Assert.IsNotNull(tool.MakeCollidersJob(), "it has none again");
            Assert.IsNull(words.GetValue(tool));
        }

        [Test]
        public void AMeshTheStepCannotReach_IsNoReasonToCollideWithALevelOfTheModel()
        {
            Model(1);
            Child(ctx.LodGroup.transform, "Block0_COL");
            Assert.IsNull(tool.MakeCollidersJob(), "an empty object is no collision mesh");
            Assert.IsEmpty(ctx.LodGroup.GetComponentsInChildren<Collider>(true));
        }

        [Test]
        public void WhenTheRootsColliderIsTakenForTheMesh_TheConsoleSaysWhyNoneWasMade()
        {
            Model(1);
            var node = CollisionNode(ctx.LodGroup.transform, "Block0_COL");
            var other = Object.Instantiate(node.GetComponent<MeshFilter>().sharedMesh);
            other.name = "Block0_COL";
            owned.Add(other);
            ctx.LodGroup.gameObject.AddComponent<MeshCollider>().sharedMesh = other;

            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("'Block0_COL' .* no collider made: the root's MeshCollider"));
            CollisionGenerateJobTests.RunToEnd(tool.MakeCollidersJob());
            Assert.AreEqual("No colliders were made. The Console says why", Words("collidersWords"));
        }

        string Words(string field) => (string)typeof(CollisionMeshTool).GetField(field, Private).GetValue(tool);

        [Test]
        public void AMeshUnderACollisionObjectWithAnotherKindOfName_IsSaid_AndNotOfferedACollider()
        {
            Model(1);
            var rock = Child(ctx.LodGroup.transform, "Rock_COL").transform;
            CollisionNode(rock, "Cube");
            CollisionNode(rock, "Cube.001");
            Assert.IsNull(tool.MakeCollidersJob(), "there is nothing the button could do");
            StringAssert.StartsWith("2 meshes under Rock_COL are not named as collision", Words("unnamedWords"));
            StringAssert.Contains("Give their objects, not only the meshes, names that end in _COL", Words("unnamedWords"), "the object's name is what is read");

            CollisionNode(ctx.LodGroup.transform, "Stone_COL");
            CollisionGenerateJobTests.RunToEnd(tool.MakeCollidersJob());
            StringAssert.StartsWith("The collision mesh has its collider", Words("collidersWords"), "the others were not counted in");
            Assert.AreEqual(1, ctx.LodGroup.GetComponentsInChildren<Collider>(true).Length);

            Object.DestroyImmediate(rock.GetChild(1).gameObject);
            Assert.IsNull(tool.MakeCollidersJob());
            StringAssert.StartsWith("1 mesh under Rock_COL is not named as collision", Words("unnamedWords"));
            Object.DestroyImmediate(rock.GetChild(0).gameObject);
            Assert.IsNull(tool.MakeCollidersJob());
            Assert.IsNull(Words("unnamedWords"));
        }

        [Test]
        public void AColliderOfAnotherObjectInTheSamePrefab_IsNotTheModels()
        {
            assets = "Assets/__MeshLabHouse_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(assets));
            var house = new GameObject("House");
            owned.Add(house);
            Child(house.transform, "Floor").AddComponent<BoxCollider>();
            Child(house.transform, "Chair").AddComponent<LODGroup>();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(PrefabUtility.SaveAsPrefabAsset(house, assets + "/House.prefab"));
            owned.Add(instance);
            var chair = instance.GetComponentInChildren<LODGroup>();
            Assert.AreSame(instance, PrepareTarget.InstanceRoot(chair.gameObject));
            ctx = new UvToolContext { LodGroup = chair };
            tool = new CollisionMeshTool();
            tool.OnActivate(ctx, null);

            Assert.IsNull(tool.MakeCollidersJob());
            Assert.IsNull(Words("colliderOn"), "the floor's collider");
            Child(chair.transform, "Seat").AddComponent<BoxCollider>();
            Assert.IsNull(tool.MakeCollidersJob());
            Assert.AreEqual("'Seat'", Words("colliderOn"));
        }

        [Test]
        public void TheEndOfMakeCollidersIsSaidByWhatIsLeft()
        {
            Assert.AreEqual((UiState.Ok, "All 3 collision meshes have their colliders, 10:00"), CollisionMeshTool.CollidersMade(UiJobOutcome.Done, 3, 0, false, "10:00"));
            Assert.AreEqual(UiState.Warning, CollisionMeshTool.CollidersMade(UiJobOutcome.Done, 1, 0, true, "10:00").state);
            var (state, words) = CollisionMeshTool.CollidersMade(UiJobOutcome.Done, 3, 1, false, "10:00");
            Assert.AreEqual(UiState.Warning, state);
            StringAssert.StartsWith("2 of 3", words);
            Assert.AreEqual(UiState.NotRun, CollisionMeshTool.CollidersMade(UiJobOutcome.Cancelled, 3, 3, false, "10:00").state);
            Assert.AreEqual(UiState.Error, CollisionMeshTool.CollidersMade(UiJobOutcome.Done, 3, 3, true, "10:00").state);
        }

        // ── The collision meshes in the model ──

        [Test]
        public void ACollisionMeshInTheModel_IsSaidBeforeTheSaveReplacesIt_AndCanBeKept()
        {
            Model(2);
            Child(ctx.LodGroup.transform, "Block0_COL");
            ReadRowsAgain();
            CollectionAssert.AreEqual(new[] { "Block0_COL" }, tool.StayingInTheFile, "Automatic keeps it");
            Assert.IsEmpty(tool.LeavingWithTheSave());

            tool.ApplyKind("Static Prop");
            CollectionAssert.AreEqual(new[] { "Block0_COL" }, tool.LeavingWithTheSave());
            tool.KeepExisting();
            CollectionAssert.AreEqual(new[] { "Block0_COL" }, tool.StayingInTheFile);
            Generate();
            Assert.AreEqual(CollisionReport.Built.Kept, Report[0].built, Report[0].error);
            Assert.AreEqual(CollisionReport.Built.Proxy, Report[1].built, Report[1].error);
            Assert.IsEmpty(tool.ReplacedHandMade);
        }

        [Test]
        public void ACollisionMeshOfAPartNamedNone_LeavesWithNothingInItsPlace_AndThatIsSaid()
        {
            Model(2);
            Child(ctx.LodGroup.transform, "Block0_COL");
            ReadRowsAgain();
            tool.ApplyKind("Static Prop");
            Assert.IsEmpty(tool.TakenOutForNothing, "a new one takes its place");
            tool.EditPlan("a method", () => CollisionPlan.Edit(tool.plan, Block(0)).method = CollisionPlan.Method.None);
            CollectionAssert.AreEqual(new[] { "Block0_COL" }, tool.TakenOutForNothing);
            CollectionAssert.AreEqual(new[] { "Block0_COL" }, tool.LeavingWithTheSave());
            Generate();
            StringAssert.Contains("nothing is made in its place", CollisionReport.Line(tool.HandMadeReport[0]));

            // A piece of the mesh with a method of its own: something is made after all.
            tool.EditPlan("a piece", () => CollisionPlan.Edit(tool.plan, CollisionPlan.Element(Block(0), 0)).method = CollisionPlan.Method.Hull);
            Assert.IsEmpty(tool.TakenOutForNothing);
            CollectionAssert.AreEqual(new[] { "Block0_COL" }, tool.LeavingWithTheSave());

            tool.KeepExisting();
            CollectionAssert.AreEqual(new[] { "Block0_COL" }, tool.StayingInTheFile);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void OneSurfaceTreatsItAsThePartsDo(bool keep)
        {
            Model(2);
            Child(ctx.LodGroup.transform, "Block0_COL");
            ReadRowsAgain();
            tool.ApplyKind("Surface");
            CollectionAssert.AreEqual(new[] { "Block0_COL" }, tool.LeavingWithTheSave());
            if (keep) tool.KeepExisting();
            Generate();
            Assert.AreEqual(keep ? CollisionReport.Built.Kept : CollisionReport.Built.Simplified, Report[0].built, Report[0].error);
            Assert.AreEqual(keep ? 1 : 2, Generated.Count);
            CollectionAssert.AreEqual(keep ? new string[0] : new[] { "Block0_COL" }, tool.ReplacedHandMade);
        }

        [Test]
        public void WhatMeshLabSavedItself_IsNoCollisionMadeByHand()
        {
            Model(2);
            string key = CollisionHierarchyAnalyzer.InstanceKey("Block0_LOD0", Block(0));
            Child(ctx.LodGroup.transform, key + "_COL");
            ReadRowsAgain();
            Assert.IsEmpty(tool.StayingInTheFile);
            Generate();
            Assert.AreEqual(CollisionReport.Built.Shape, Report[0].built, "with no sidecar beside the file its name says whose it is: Auto makes the part again");
            Assert.IsEmpty(tool.ReplacedHandMade);
        }

        [Test]
        public void ASavedNodeSaysItsMeshByItsName()
        {
            string key = CollisionHierarchyAnalyzer.InstanceKey("Wall_LOD0", "Wall_LOD0[0]");
            Assert.AreEqual("Wall_LOD0", CollisionHierarchyAnalyzer.InstanceMesh(key + "_COL"));
            Assert.AreEqual("Wall_LOD0", CollisionHierarchyAnalyzer.InstanceMesh(key + "_COL_Hull12"));
            Assert.IsNull(CollisionHierarchyAnalyzer.InstanceMesh("Wall_COL"));
            Assert.IsNull(CollisionHierarchyAnalyzer.InstanceMesh("Wall_Instance12_COL"), "a name an artist can give");
            Assert.IsNull(CollisionHierarchyAnalyzer.InstanceMesh(key), "no collision node");
        }

        // ── The tree and the scene ──

        [Test]
        public void AnObjectPickedInTheScenePicksItsRow()
        {
            Model(3);
            tool.PickNode(ctx.MeshEntries[1].renderer.transform);
            Assert.AreEqual(Block(1), tool.PickedRow);
            var collision = Child(ctx.LodGroup.transform, "Block2_COL");
            tool.PickNode(collision.transform);
            Assert.AreEqual(Block(2), tool.PickedRow, "its collision mesh, the part of its name beside it");
            var other = new GameObject("Elsewhere");
            owned.Add(other);
            tool.PickNode(other.transform);
            Assert.AreEqual(Block(2), tool.PickedRow, "an object of another model picks nothing");
        }

        // ── The files ──

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        [TestCase(FbxExportIntent.Collision, "_collision")]
        [TestCase(FbxExportIntent.UV2, "_uv")]
        [TestCase(FbxExportIntent.VertexColors, "_vcolor")]
        [TestCase(FbxExportIntent.Normals, "_normals")]
        [TestCase(FbxExportIntent.None, "_new")]
        public void ANewFileIsNamedAfterWhatItHolds(FbxExportIntent intent, string suffix) =>
            Assert.AreEqual(suffix, MeshAssetOperations.NewFileSuffix(intent));
#endif

        [Test]
        public void APlanIsKeptBesideTheSidecarsUntilThatSaysTheSame()
        {
            folder = Path.Combine(Path.GetTempPath(), "MeshLabCollisionPlans" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, "plan.json");
            var plan = new CollisionPlan.Model();
            CollisionPlan.Edit(plan, "Wall[0]").method = CollisionPlan.Method.Hull;

            Assert.IsNull(CollisionMeshToolPlans.Load(file, null), "none yet");
            CollisionMeshToolPlans.Save(file, plan, null);
            var kept = CollisionMeshToolPlans.Load(file, null);
            Assert.AreEqual(CollisionPlan.Method.Hull, CollisionPlan.Resolve(kept, "Wall[0]").method);

            var saved = new CollisionPlan.Model { target = CollisionPlan.Target.Dynamic };
            Assert.IsNull(CollisionMeshToolPlans.Load(file, saved), "the sidecar has another plan since: that one is the later word");

            CollisionMeshToolPlans.Save(file, plan, saved);
            Assert.IsNotNull(CollisionMeshToolPlans.Load(file, saved));
            // Written by a version whose plans had no One Surface: the sidecar's plan is the same one.
            string text = File.ReadAllText(file);
            string before = System.Text.RegularExpressions.Regex.Replace(text, @",\\""surface\\"":\{[^}]*\}", "");
            Assert.AreNotEqual(text, before);
            File.WriteAllText(file, before);
            Assert.IsNotNull(CollisionMeshToolPlans.Load(file, saved));
            CollisionMeshToolPlans.Save(file, plan, plan);
            Assert.IsFalse(File.Exists(file), "saved with the collision: no file of its own");
            CollisionMeshToolPlans.Save(file, plan, null);
            CollisionMeshToolPlans.Save(file, new CollisionPlan.Model(), null);
            Assert.IsFalse(File.Exists(file), "a plan that sets nothing is none");
        }
    }
}
