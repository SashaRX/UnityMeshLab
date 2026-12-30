using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    // The window keeps the model a tab holds unsaved work on when another object is selected, until the work is saved or
    // the user lets it go.
    public class HubHeldModelTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        sealed class Holder : MeshLabTab, IUvToolUnsaved, IUvToolBusy
        {
            public new bool Busy { get; set; }
            public override string ToolName => "Holder";
            public override string ToolId => "holder";
            public override int ToolOrder => 1000;
            public string Unsaved { get; set; }
            public void DropUnsaved() => Unsaved = null;
        }

        // A tab that works on a root of its own choice, as Baking's Hierarchy Mode does.
        sealed class RootHolder : MeshLabTab, IUvToolUnsaved, IUvToolWorkRoot
        {
            public override string ToolName => "Root Holder";
            public override string ToolId => "root_holder";
            public override int ToolOrder => 1001;
            public string Unsaved { get; set; }
            public GameObject WorkRoot { get; set; }
            public bool OutlivesRoot { get; set; }
            public void DropUnsaved() => Unsaved = null;
        }

        readonly List<Object> owned = new List<Object>();
        readonly Holder holder = new Holder();
        UvToolHub hub;
        UvToolContext ctx;
        GameObject previousSelection, crate, barrel, lamp;
        bool hadPreferences;
        string previousPreferences;

        [SetUp]
        public void Open()
        {
            previousSelection = Selection.activeGameObject;
            string key = MeshLabWindowPreferences.Key("Hub");
            hadPreferences = EditorPrefs.HasKey(key);
            previousPreferences = EditorPrefs.GetString(key);
            Selection.activeGameObject = null;
            crate = Model("Crate");
            barrel = Model("Barrel");
            lamp = new GameObject("Lamp");
            owned.Add(lamp);
            hub = ScriptableObject.CreateInstance<UvToolHub>();
            // One tab for every test: what the test before left on it is not this one's.
            holder.Unsaved = null;
            holder.Busy = false;
            ((List<IUvTool>)Field("tools")).Add(holder);
            ctx = (UvToolContext)Field("ctx");
            Select(crate);
            Assert.AreSame(crate, Shown);
        }

        [TearDown]
        public void Close()
        {
            if (hub != null) Object.DestroyImmediate(hub);
            Selection.activeGameObject = previousSelection;
            foreach (var item in owned) if (item) Object.DestroyImmediate(item);
            owned.Clear();
            string key = MeshLabWindowPreferences.Key("Hub");
            if (hadPreferences) EditorPrefs.SetString(key, previousPreferences);
            else EditorPrefs.DeleteKey(key);
        }

        object Field(string name) => typeof(UvToolHub).GetField(name, Private).GetValue(hub);
        void Call(string name) => typeof(UvToolHub).GetMethod(name, Private).Invoke(hub, null);
        GameObject Shown => ctx.MeshEntries.Single().renderer.gameObject;

        void Select(GameObject go)
        {
            Selection.activeGameObject = go;
            Call("OnSelectionChange");
        }

        GameObject Model(string name)
        {
            var go = new GameObject(name);
            var mesh = new Mesh { name = name, vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 2, 1 } };
            owned.Add(go);
            owned.Add(mesh);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>();
            return go;
        }

        [Test]
        public void ASelectionIsFollowedWhileNothingIsHeld()
        {
            Select(barrel);
            Assert.AreSame(barrel, Shown);
            Assert.IsNull(Field("heldWords"));
        }

        [Test]
        public void UnsavedWorkKeepsItsModel()
        {
            holder.Unsaved = "a bake";
            Select(barrel);
            Assert.AreSame(crate, Shown);
            Assert.AreEqual("a bake (Holder)", Field("heldWords"));
            Select(crate);
            Assert.AreSame(crate, Shown);
            Assert.IsNull(Field("heldWords"), "Back on the model there is nothing to decide");
        }

        [Test]
        public void WorkInFlightKeepsItsModelWhateverIsPressed()
        {
            holder.Unsaved = "a bake";
            Select(barrel);
            holder.Busy = true;
            Call("DropHeldModel");
            Assert.AreSame(crate, Shown);
            Assert.AreEqual("a bake", holder.Unsaved);
        }

        [Test]
        public void ALampIsNoOtherModel()
        {
            holder.Unsaved = "a bake";
            Select(lamp);
            Assert.AreSame(crate, Shown);
            Assert.IsNull(Field("heldWords"));
        }

        // Only meshes that move with bones and no LODGroup: the tabs say so of it, where the old model stayed without a word.
        [Test]
        public void ACharacterIsAnotherModel()
        {
            var hero = new GameObject("Hero");
            owned.Add(hero);
            var body = new GameObject("Body");
            body.transform.SetParent(hero.transform);
            body.AddComponent<SkinnedMeshRenderer>();

            holder.Unsaved = "a bake";
            Select(hero);
            Assert.AreSame(crate, Shown);
            Assert.AreEqual("a bake (Holder)", Field("heldWords"), "Unsaved work holds it back as any other model");

            holder.Unsaved = null;
            Call("FollowHeldModel");
            Assert.IsEmpty(ctx.MeshEntries, "The old model is gone");
            Assert.IsNull(Field("onlyMeshesBelow"), "No click on one of its meshes brings the save buttons");
            Select(crate);
            Assert.AreSame(crate, Shown);
        }

        [Test]
        public void SavedWorkLetsTheWindowGoOn()
        {
            holder.Unsaved = "a bake";
            Select(barrel);
            Call("FollowHeldModel");
            Assert.AreSame(crate, Shown);
            holder.Unsaved = null;
            Call("FollowHeldModel");
            Assert.AreSame(barrel, Shown);
            Assert.IsNull(Field("heldWords"));
        }

        [Test]
        public void APartOfTheRootATabWorksOnIsNoOtherModelForItsWork()
        {
            var root = new GameObject("Room");
            owned.Add(root);
            var wall = Model("Wall");
            wall.transform.SetParent(root.transform);
            var worker = new RootHolder { Unsaved = "a bake", WorkRoot = root };
            ((List<IUvTool>)Field("tools")).Add(worker);

            Select(wall);
            Assert.AreSame(wall, Shown, "The window shows the part clicked");
            Assert.IsNull(Field("heldWords"));
            Assert.AreEqual("a bake", worker.Unsaved, "The work on the root stays");

            Select(barrel);
            Assert.AreSame(wall, Shown, "Another model is held back");
            Assert.AreEqual("a bake (Root Holder)", Field("heldWords"));
            Call("SelectShownModel");
            Assert.AreSame(root, Selection.activeGameObject, "Go Back selects the root the work is on");
        }

        // The usual original of Remesh & Bake: a root of several meshes without a LODGroup, no model the window can show.
        [Test]
        public void GoBackToARemeshedRootKeepsTheResult()
        {
            var house = new GameObject("House");
            owned.Add(house);
            var wall = Model("Wall");
            wall.transform.SetParent(house.transform);
            Model("Roof").transform.SetParent(house.transform);
            var remesh = hub.FindTool<RemeshBakeTool>();
            var pipeline = (RemeshPipeline)typeof(RemeshBakeTool).GetField("pipeline", Private).GetValue(remesh);
            void Set(string property, object value) =>
                typeof(RemeshPipeline).GetProperty(property, Private | BindingFlags.Public).SetValue(pipeline, value);

            Select(house);
            Set("CapturedSource", house);
            Set("Unsaved", true);
            Select(wall);
            Assert.IsNull(Field("heldWords"), "A part of the original is no other model for its result");
            Select(house);
            Assert.IsNull(Field("heldWords"));

            Select(barrel);
            Assert.AreEqual("the remeshed model (Remesh & Bake)", Field("heldWords"));
            StringAssert.Contains("'House' stays", (string)typeof(UvToolHub).GetProperty("HeldMessage", Private).GetValue(hub));
            Call("SelectShownModel");
            Assert.AreSame(house, Selection.activeGameObject);
            Assert.IsTrue(pipeline.Unsaved, "Go Back loses nothing");
            Call("OnSelectionChange");
            Assert.IsNull(Field("heldWords"), "Back on the original there is nothing to decide");
            Assert.IsTrue(pipeline.Unsaved);
        }

        [Test]
        public void UnityAsksBeforeItClosesAWindowWithUnsavedWork()
        {
            Call("TellUnityWhatIsNotSaved");
            Assert.IsFalse(hub.hasUnsavedChanges);
            holder.Unsaved = "a bake";
            Call("TellUnityWhatIsNotSaved");
            Assert.IsTrue(hub.hasUnsavedChanges);
            StringAssert.Contains("a bake (Holder)", hub.saveChangesMessage);
            holder.Unsaved = null;
            Call("TellUnityWhatIsNotSaved");
            Assert.IsFalse(hub.hasUnsavedChanges, "Saved or dropped, there is nothing to ask about");
        }

        [Test]
        public void AButtonThatMakesTheModelAnewIsOffWhileATabHoldsWorkOnIt()
        {
            Assert.IsNull(ctx.ModelKeptBy);
            holder.Unsaved = "a bake";
            StringAssert.Contains("a bake (Holder)", ctx.ModelKeptBy);
            holder.Busy = true;
            StringAssert.Contains("in flight", ctx.ModelKeptBy);
        }

        // A bake in Hierarchy Mode on an object without a LODGroup: the window shows no model, and the Start tab offers its
        // meshes.
        [Test]
        public void TheStartTabShowsNoMeshesOverWorkInFlight()
        {
            var room = new GameObject("Room");
            owned.Add(room);
            Model("Wall").transform.SetParent(room.transform);
            Model("Floor").transform.SetParent(room.transform);
            Select(room);
            Assert.IsEmpty(ctx.MeshEntries);
            hub.SelectToolById(HubTabGroups.StartId);
            var start = hub.FindTool<StartTool>();
            var show = typeof(StartTool).GetMethod("ShowMeshesOf", Private);

            holder.Busy = true;
            show.Invoke(start, new object[] { room });
            Assert.IsEmpty(ctx.MeshEntries, "reading the model again would stop it");
            holder.Busy = false;
            holder.Unsaved = "a bake";
            show.Invoke(start, new object[] { room });
            Assert.IsEmpty(ctx.MeshEntries, "and would lose what is not saved");
            holder.Unsaved = null;
            show.Invoke(start, new object[] { room });
            Assert.AreEqual(2, ctx.MeshEntries.Count);
            Assert.AreSame(room, ctx.StandaloneRoot);
        }

        [Test]
        public void ATabCanNameAndDropEveryTabsWorkBeforeAnotherModelTakesItsPlace()
        {
            Assert.IsNull(ctx.UnsavedWork());
            var worker = new RootHolder { Unsaved = "the layers", WorkRoot = crate };
            ((List<IUvTool>)Field("tools")).Add(worker);
            holder.Unsaved = "a bake";
            Assert.AreEqual("a bake (Holder), the layers (Root Holder)", ctx.UnsavedWork());
            Assert.AreEqual("a bake (Holder)", ctx.UnsavedWork(crate), "the work on the model taken goes on there");

            ctx.DropUnsavedWork(crate);
            Assert.IsNull(holder.Unsaved);
            Assert.AreEqual("the layers", worker.Unsaved);
            ctx.DropUnsavedWork(barrel);
            Assert.IsNull(ctx.UnsavedWork());
        }

        [Test]
        public void WorkThatStaysWithoutTheModelIsNeitherNamedNorDroppedWithIt()
        {
            var worker = new RootHolder { Unsaved = "a model", WorkRoot = crate, OutlivesRoot = true };
            ((List<IUvTool>)Field("tools")).Add(worker);
            holder.Unsaved = "a bake";
            Assert.AreEqual("a bake (Holder)", ctx.UnsavedWork());
            Assert.AreEqual("a bake (Holder)", ctx.UnsavedWork(barrel));
            Assert.AreEqual("a bake (Holder)", ctx.UnsavedIn(new[] { "Assets/Crate.fbx" }), "Remove Saved UV2 asks so");
            ctx.DropUnsavedWork(barrel);
            Assert.IsNull(holder.Unsaved);
            Assert.AreEqual("a model", worker.Unsaved, "a remeshed model needs its original no more");

            worker.OutlivesRoot = false;
            worker.WorkRoot = lamp;
            Assert.IsNull(ctx.UnsavedWork(), "work on another object");
            ctx.DropUnsavedWork(barrel);
            Assert.AreEqual("a model", worker.Unsaved);
        }

        // A tab at work behind the one shown.
        sealed class Worker : MeshLabTab
        {
            public override string ToolName => "Worker";
            public override string ToolId => "worker";
            public override int ToolOrder => 1003;
            public int Refreshes;
            public int EntriesAtRefresh = -1;
            public UvToolContext Model;
            public override void OnRefresh()
            {
                ++Refreshes;
                EntriesAtRefresh = Model.MeshEntries.Count;
            }
        }

        [Test]
        public void ATabBehindIsToldOnceOfAnotherModel()
        {
            var worker = new Worker { Model = ctx };
            ((List<IUvTool>)Field("tools")).Add(worker);

            Select(barrel);
            Assert.AreEqual(1, worker.Refreshes, "a mesh without a LODGroup");
            Assert.AreEqual(1, worker.EntriesAtRefresh, "and while the old model is still there");

            var group = crate.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, new[] { crate.GetComponent<Renderer>() }) });
            Select(crate);
            Assert.AreEqual(2, worker.Refreshes, "a model with one");

            var room = new GameObject("Room");
            owned.Add(room);
            Model("Wall").transform.SetParent(room.transform);
            Select(room);
            Assert.IsEmpty(ctx.MeshEntries);
            Assert.AreEqual(3, worker.Refreshes, "an object that only holds meshes");
        }

        // A tab whose settings go back with Undo.
        sealed class Undoer : MeshLabTab, IUvToolUndo
        {
            public override string ToolName => "Undoer";
            public override string ToolId => "undoer";
            public override int ToolOrder => 1002;
            public bool Mine;
            public bool TakeUndo() => Mine;
        }

        [Test]
        public void AnUndoOfATabsSettingsLeavesTheModelAsItWasRead()
        {
            var undoer = new Undoer { Mine = true };
            ((List<IUvTool>)Field("tools")).Add(undoer);
            var read = ctx.MeshEntries.Single();
            Call("OnUndoRedo");
            Assert.AreSame(read, ctx.MeshEntries.Single(), "A slider taken back is no change of the model");
            undoer.Mine = false;
            Call("OnUndoRedo");
            Assert.AreNotSame(read, ctx.MeshEntries.Single(), "Any other step reads it again");
        }

        [Test]
        public void AnUndoThatPutsTheOldLodGroupBackKeepsTheModel()
        {
            var renderer = barrel.GetComponent<Renderer>();
            var group = barrel.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, new[] { renderer }) });
            Select(barrel);
            Undo.IncrementCurrentGroup();
            ctx.LodGroup = LodGroupUtility.Rebuild(barrel, group.GetLODs());
            Assert.IsTrue(group == null, "a run makes the component anew");

            Undo.PerformUndo();

            Assert.IsTrue(ctx.LodGroup != null && ctx.LodGroup == barrel.GetComponent<LODGroup>());
            Assert.AreSame(barrel, Shown);
            Undo.PerformRedo();
            Assert.IsTrue(ctx.LodGroup != null && ctx.LodGroup == barrel.GetComponent<LODGroup>());
        }

        [Test]
        public void AnUndoOfANewLodGroupTakesNoneOfThoseItReplaced()
        {
            var root = new GameObject("Set");
            owned.Add(root);
            foreach (var part in new[] { crate, barrel })
            {
                part.transform.SetParent(root.transform);
                part.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new[] { part.GetComponent<Renderer>() }) });
            }
            Undo.IncrementCurrentGroup();
            ctx.Refresh(LodHierarchy.CreateByName(root, true, out _, out int replaced, out _));
            Assert.AreEqual(2, replaced);
            Assert.AreEqual(2, ctx.MeshEntries.Count);

            Undo.PerformUndo();

            Assert.IsTrue(crate.GetComponent<LODGroup>() != null, "the part has its own again");
            Assert.IsTrue(ctx.LodGroup == null, "and it is not the model that was shown");
            Undo.PerformRedo();
            Assert.IsTrue(ctx.LodGroup != null && ctx.LodGroup == root.GetComponent<LODGroup>());
        }

        static LODGroup AddLodGroup(GameObject root)
        {
            Undo.IncrementCurrentGroup();
            var group = Undo.AddComponent<LODGroup>(root);
            group.SetLODs(new[] { new LOD(.5f, root.GetComponentsInChildren<Renderer>()) });
            return group;
        }

        [Test]
        public void AnUndoOfANewLodGroupShowsTheMeshesWithoutOneAgain()
        {
            var root = new GameObject("Set");
            owned.Add(root);
            crate.transform.SetParent(root.transform);
            barrel.transform.SetParent(root.transform);
            ctx.RefreshStandaloneHierarchy(root);
            ctx.Refresh(AddLodGroup(root));
            Assert.IsFalse(ctx.StandaloneMesh);

            Undo.PerformUndo();
            Assert.IsTrue(ctx.StandaloneMesh);
            Assert.AreSame(root, ctx.StandaloneRoot);
            Assert.AreEqual(2, ctx.MeshEntries.Count);

            Undo.PerformRedo();
            Assert.IsTrue(ctx.LodGroup != null && ctx.LodGroup == root.GetComponent<LODGroup>());

            Undo.PerformUndo();
            Select(lamp);
            Assert.AreSame(root, ctx.StandaloneRoot, "a click on a lamp changes nothing");
        }

        [Test]
        public void AnUndoOfALodGroupOnTheOneMeshShownShowsThatMeshAlone()
        {
            var part = Model("Lid");
            part.transform.SetParent(crate.transform);
            ctx.Refresh(AddLodGroup(crate));
            Assert.AreEqual(2, ctx.MeshEntries.Count);

            Undo.PerformUndo();
            Assert.AreSame(crate, Shown);
            Assert.IsNull(ctx.StandaloneRoot);
        }

        [Test]
        public void AnUndoOfALodGroupMadeWhileNothingWasShownShowsNothing()
        {
            var root = new GameObject("Set");
            owned.Add(root);
            crate.transform.SetParent(root.transform);
            Select(root);
            Assert.AreEqual(0, ctx.MeshEntries.Count);
            ctx.Refresh(AddLodGroup(root));

            Undo.PerformUndo();
            Assert.AreEqual(0, ctx.MeshEntries.Count, "no mesh is left listed that no level holds");
            Undo.PerformRedo();
            Assert.IsTrue(ctx.LodGroup != null && ctx.LodGroup == root.GetComponent<LODGroup>());

            Undo.PerformUndo();
            Select(barrel);
            Undo.PerformRedo();
            Assert.AreSame(barrel, Shown, "another model was taken meanwhile");
        }

        [Test]
        public void GoBackDropsNothingWhenTheModelIsGone()
        {
            holder.Unsaved = "the remeshed model";
            Object.DestroyImmediate(crate);
            Select(barrel);
            Call("SelectShownModel");
            Assert.AreEqual("the remeshed model", holder.Unsaved, "Only the button that says so drops the work");
            Assert.AreSame(barrel, Selection.activeGameObject);
        }

        [Test]
        public void AnUndoNamesOnlyTheWorkThatWentWithIt()
        {
            var tools = new IUvTool[] { new Holder { Unsaved = "a bake" }, new Holder(), new Holder { Unsaved = "the hulls" } };
            var before = UvToolHub.WorkByTab(tools);
            Assert.IsNull(UvToolHub.GoneSince(tools, before));
            ((Holder)tools[2]).Unsaved = null;
            Assert.AreEqual("the hulls (Holder)", UvToolHub.GoneSince(tools, before));
        }

        [Test]
        public void EveryTabsWorkIsNamed()
        {
            Assert.IsNull(UvToolHub.HeldWords(new IUvTool[] { new Holder() }));
            Assert.AreEqual("a bake (Holder), the hulls (Holder)",
                UvToolHub.HeldWords(new IUvTool[] { new Holder { Unsaved = "a bake" }, new Holder(), new Holder { Unsaved = "the hulls" } }));
        }

        // Another instance of the model whose files are imported again.
        [Test]
        public void AnImportNamesTheWorkOnEveryObjectOfItsFiles()
        {
            var yard = new RootHolder { Unsaved = "the baked occlusion", WorkRoot = lamp };
            var tools = new IUvTool[] { yard };
            Assert.AreEqual("the baked occlusion (Root Holder)", UvToolHub.HeldOnImport(tools, crate, root => root == lamp));
            Assert.IsNull(UvToolHub.HeldOnImport(tools, crate, root => root == barrel), "made of other files");
            yard.OutlivesRoot = true;
            Assert.IsNull(UvToolHub.HeldOnImport(tools, crate, root => root == lamp), "a remeshed model needs its original no more");
            yard.WorkRoot = null;
            yard.OutlivesRoot = false;
            Assert.AreEqual("the baked occlusion (Root Holder)", UvToolHub.HeldOnImport(tools, crate, root => false), "on the shown model itself");
        }

        // Add LODGroup is off only for work that reading the model again would lose.
        [Test]
        public void WorkThatStaysWithoutTheModelKeepsNoButtonOff()
        {
            var plant = new RootHolder { Unsaved = "the normals", WorkRoot = crate };
            Assert.AreEqual("the normals (Root Holder)", UvToolHub.HeldOnModel(new IUvTool[] { plant }, crate));
            Assert.IsNull(UvToolHub.HeldOnModel(new IUvTool[] { plant }, barrel), "on another object");
            var remeshed = new RootHolder { Unsaved = "a model", WorkRoot = crate, OutlivesRoot = true };
            Assert.AreEqual("a bake (Holder)", UvToolHub.HeldOnModel(new IUvTool[] { remeshed, new Holder { Unsaved = "a bake" } }, crate));
        }
    }
}
