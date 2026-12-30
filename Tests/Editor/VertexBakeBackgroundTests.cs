using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    // A bake of the Baking tab goes on behind another tab: leaving the tab does not stop it, its result is shown
    // on return, and a change of the model or the window closing does stop it. What is baked stays too, while the
    // meshes it was baked on are the model's and stand as they were.
    public sealed class VertexBakeBackgroundTests
    {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        readonly List<Object> owned = new List<Object>();
        readonly Dictionary<string, string> preferences = new Dictionary<string, string>();
        VertexColorBakingTool tool;

        [SetUp]
        public void SetUp() => tool = new VertexColorBakingTool();

        [TearDown]
        public void TearDown()
        {
            ((IUvToolBackground)tool).OnWindowClosing();
            foreach (var o in owned)
                if (o != null) Object.DestroyImmediate(o);
            owned.Clear();
            foreach (var kept in preferences)
            {
                if (kept.Value == null) EditorPrefs.DeleteKey(kept.Key);
                else EditorPrefs.SetString(kept.Key, kept.Value);
            }
            preferences.Clear();
        }

        void Set(string field, object value) => typeof(VertexColorBakingTool).GetField(field, Private).SetValue(tool, value);
        object Get(string field) => typeof(VertexColorBakingTool).GetField(field, Private).GetValue(tool);
        IUvToolBackground Background => tool;

        // A bake as the tab holds it between two LODs: batches to do, none of them on the GPU at this moment.
        void BakeInFlight(int batches, int done)
        {
            var batch = typeof(VertexColorBakingTool).GetNestedType("LodBakeBatch", BindingFlags.NonPublic);
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(batch));
            for (int i = 0; i < batches; i++) list.Add(Activator.CreateInstance(batch, true));
            Set("pendingLodBatches", list);
            Set("pendingLodBatchIndex", done);
        }

        Mesh Plane()
        {
            var mesh = new Mesh
            {
                vertices = new[] { new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(0f, 0f, 1f), new Vector3(1f, 0f, 1f) },
                triangles = new[] { 0, 2, 1, 1, 2, 3 }
            };
            mesh.RecalculateNormals();
            owned.Add(mesh);
            return mesh;
        }

        [Test]
        public void ABakeInFlightGoesOnWhenTheTabIsLeft()
        {
            tool.OnActivate(new UvToolContext(), null);
            Assert.IsFalse(Background.Working);

            BakeInFlight(2, 1);
            Assert.IsTrue(Background.Working);
            Assert.AreEqual(.5f, Background.WorkProgress, 1e-5f);

            tool.OnDeactivate();
            Assert.IsTrue(Background.Working, "Leaving the tab does not stop the bake");
            Assert.IsNotNull(Get("pendingLodBatches"));
        }

        // The GPU bake is the tab's own run: it stands in the strip at the bottom of the window, whose Cancel stops it.
        [Test]
        public void AGpuBakeStandsInTheStripAndStopsFromIt()
        {
            tool.OnActivate(new UvToolContext(), null);
            var strip = (IUvToolOwnWork)tool;
            Assert.IsFalse(strip.OwnWorkInFlight);

            BakeInFlight(4, 1);
            Assert.IsTrue(strip.OwnWorkInFlight);
            Assert.AreEqual(.25f, strip.OwnWorkFraction, 1e-5f);
            Assert.IsNotEmpty(strip.OwnWorkPhase);

            strip.StopOwnWork();
            Assert.IsFalse(strip.OwnWorkInFlight, "The strip's Cancel ends the bake");
            Assert.IsFalse(Background.Working);
            Assert.IsNull(Get("pendingLodBatches"));
        }

        [Test]
        public void WhatIsBakedStaysWhenTheTabIsLeftUntilTheWindowCloses()
        {
            tool.OnActivate(new UvToolContext(), null);
            Set("bakedRawAO", new Dictionary<Mesh, float[]>());

            tool.OnDeactivate();
            Assert.IsNotNull(Get("bakedRawAO"));
            Assert.IsFalse(Background.Working);

            Background.OnWindowClosing();
            Assert.IsNull(Get("bakedRawAO"));
        }

        // A model of two meshes with a result on both, not saved.
        UvToolContext BakedModel(out Mesh first, out Mesh second)
        {
            var context = new UvToolContext();
            first = Plane();
            second = Plane();
            foreach (var mesh in new[] { first, second })
            {
                var part = new GameObject("Baked part");
                owned.Add(part);
                var filter = part.AddComponent<MeshFilter>();
                filter.sharedMesh = mesh;
                var renderer = part.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = Plain();
                context.MeshEntries.Add(new MeshEntry { originalMesh = mesh, fbxMesh = mesh, meshFilter = filter, renderer = renderer, include = true });
            }
            tool.OnActivate(context, null);
            Set("bakedRawAO", new Dictionary<Mesh, float[]> { { first, new[] { 1f, 1f, 0f, 0f } }, { second, new[] { 0f, 0f, 1f, 1f } } });
            Unsaved.UnionWith(Baked.Keys);
            Call("PrintBakedMeshes");
            Call("AdjustResult");
            return context;
        }

        Material Plain()
        {
            var material = new Material(Shader.Find("Hidden/Internal-Colored"));
            owned.Add(material);
            return material;
        }

        void Call(string method) => typeof(VertexColorBakingTool).GetMethod(method, Private).Invoke(tool, null);
        Dictionary<Mesh, float[]> Baked => (Dictionary<Mesh, float[]>)Get("bakedRawAO");
        HashSet<Mesh> Unsaved => (HashSet<Mesh>)Get("aoUnsaved");

        // One mesh of the list baked again, on the CPU: it is prepared as a bake of them all is.
        void BakeAgain(UvToolContext context, Mesh mesh)
        {
            Set("bakeMode", 1);
            Set("hierarchyEntries", context.MeshEntries.ToList());
            typeof(VertexColorBakingTool).GetMethod("ExecuteRebakeSelected", Private)
                .Invoke(tool, new object[] { context.MeshEntries.Single(e => e.originalMesh == mesh) });
        }

        // What is nearby is found for every part of a bake: on a level that is a job of its own before the rays.
        [Test]
        public void ABakeIsPreparedAsAJobAndCancelLeavesTheEarlierResult()
        {
            var context = BakedModel(out var first, out _);
            var before = Baked[first];

            BakeAgain(context, first);
            var preparing = UiJob.Current;
            Assert.IsNotNull(preparing, "The press only starts it");
            Assert.IsTrue(Background.Working);
            Assert.AreEqual("the bake in flight, the baked occlusion", ((IUvToolUnsaved)tool).Unsaved);

            preparing.Cancel();
            CollisionGenerateJobTests.Pump(preparing);
            Assert.IsNull(UiJob.Current, "Nothing is baked after it");
            Assert.IsFalse(Background.Working);
            Assert.AreSame(before, Baked[first]);
            Assert.AreEqual(UiState.Skipped, (((UiState state, string text)?)Get("bakeOutcome")).Value.state);
        }

        [Test]
        public void ThePreparedBakeRunsToItsResult()
        {
            var context = BakedModel(out var first, out var second);
            float[] before = Baked[first], other = Baked[second];

            BakeAgain(context, first);
            CollisionGenerateJobTests.Pump(UiJob.Current);
            var baking = UiJob.Current;
            Assert.IsNotNull(baking, "The rays follow as the bake's own job");
            CollisionGenerateJobTests.Pump(baking);
            Assert.IsFalse(Background.Working);
            Assert.AreNotSame(before, Baked[first]);
            Assert.AreEqual(4, Baked[first].Length);
            Assert.AreSame(other, Baked[second], "The other mesh keeps its result");
        }

        [Test]
        public void ARefreshOfTheSameMeshesKeepsTheResult()
        {
            BakedModel(out _, out _);
            tool.OnRefresh();
            Call("CheckResultsNow");
            Assert.AreEqual(2, Baked.Count, "An Undo of something else changes nothing for the result");
            Assert.AreEqual("the baked occlusion", ((IUvToolUnsaved)tool).Unsaved);
        }

        [Test]
        public void OnlyTheResultOfAChangedMeshIsDroppedAndSaid()
        {
            BakedModel(out var first, out var second);
            second.triangles = new[] { 0, 2, 1 };
            Call("CheckResultsNow");
            CollectionAssert.AreEquivalent(new[] { first }, Baked.Keys);
            var said = ((UiState state, string text)?)Get("bakeOutcome");
            Assert.AreEqual(UiState.Warning, said.Value.state);
            StringAssert.StartsWith("1 of 2 meshes changed", said.Value.text);
            CollectionAssert.AreEquivalent(new[] { first }, Unsaved, "The other one still waits for a save");
        }

        [Test]
        public void AnotherModelDropsTheResult()
        {
            var context = BakedModel(out _, out _);
            context.MeshEntries.Clear();
            Call("CheckResultsNow");
            Assert.IsNull(Baked);
            Assert.IsNull(((IUvToolUnsaved)tool).Unsaved);
        }

        // A save, Play, a scene closing: whoever is about to read the scene's meshes puts the model's own back first.
        [Test]
        public void TheOcclusionPreviewIsTakenOffForASaveAndComesBack()
        {
            var context = BakedModel(out var first, out _);
            var filter = context.MeshEntries[0].meshFilter;
            var renderer = (MeshRenderer)context.MeshEntries[0].renderer;
            var own = renderer.sharedMaterial;
            Call("ActivatePreview");
            Assert.AreNotSame(first, filter.sharedMesh);
            var layers = new List<PreviewSafetyGuard.MaterialLayer>();
            PreviewMeshSwaps.CollectMaterialLayers(renderer, layers);
            Assert.AreEqual(1, layers.Count, "The preview's material is known as one");

            PreviewMeshSwaps.RestoreAll(true);
            Assert.AreSame(first, filter.sharedMesh);
            Assert.AreSame(own, renderer.sharedMaterial);

            // After the save's own delayed steps.
            UiLater.Tick();
            UiLater.Tick();
            Assert.AreNotSame(first, filter.sharedMesh);
            tool.OnDeactivate();
            Assert.AreSame(first, filter.sharedMesh);
        }

        [Test]
        public void AMeshAssignedWhileTheOcclusionPreviewIsOnStays()
        {
            var filter = BakedModel(out _, out _).MeshEntries[0].meshFilter;
            Call("ActivatePreview");
            var assigned = Plane();
            filter.sharedMesh = assigned;
            PreviewMeshSwaps.RestoreAll(false);
            Assert.AreSame(assigned, filter.sharedMesh, "the save would store the mesh from before");
        }

        [Test]
        public void HidingThePreviewKeepsTheResult()
        {
            var context = BakedModel(out var first, out _);
            Call("ActivatePreview");
            Call("HidePreview");
            Assert.AreSame(first, context.MeshEntries[0].meshFilter.sharedMesh);
            Assert.AreEqual(2, Baked.Count);
            Call("CheckResultsNow");
            Assert.AreSame(first, context.MeshEntries[0].meshFilter.sharedMesh, "Hidden stays hidden");
        }

        // Hierarchy Mode works on a root: a click on a part of it, for the canvas, is no change of model.
        [Test]
        public void AClickOnAPartOfTheListedRootKeepsTheRootTheBakeAndTheResult()
        {
            BakedModel(out _, out _);
            var root = new GameObject("Room");
            owned.Add(root);
            var part = new GameObject("Chair");
            part.transform.SetParent(root.transform);
            var elsewhere = new GameObject("Elsewhere");
            owned.Add(elsewhere);
            var before = Selection.activeGameObject;
            try
            {
                Selection.activeGameObject = root;
                Set("hierarchyMode", true);
                Set("lastHierarchyMode", true);
                Set("hierarchyRoot", root);
                Set("refreshedFor", root);
                Assert.AreSame(root, ((IUvToolWorkRoot)tool).WorkRoot);
                BakeInFlight(2, 0);

                Selection.activeGameObject = part;
                tool.OnRefresh();
                Assert.IsTrue(Background.Working, "The bake is the root's and goes on");
                Assert.AreSame(root, RootFor(part));
                Assert.AreSame(root, RootFor(elsewhere), "The work on the root is not saved: it stays listed");

                tool.OnRefresh();
                Assert.IsFalse(Background.Working, "The same object selected: an Undo or a save, and the meshes are read anew");
                Unsaved.Clear();
                Assert.AreSame(elsewhere, RootFor(elsewhere));
            }
            finally { Selection.activeGameObject = before; }
        }

        GameObject RootFor(GameObject selected)
            => (GameObject)typeof(VertexColorBakingTool).GetMethod("HierarchyRootFor", Private).Invoke(tool, new object[] { selected });

        [Test]
        public void TheResultOfABakeThatEndedBehindAnotherTabIsShownOnReturn()
        {
            var source = Plane();
            var root = new GameObject("Vertex bake behind another tab");
            owned.Add(root);
            var filter = root.AddComponent<MeshFilter>();
            filter.sharedMesh = source;
            var renderer = root.AddComponent<MeshRenderer>();
            var material = new Material(Shader.Find("Hidden/Internal-Colored"));
            owned.Add(material);
            renderer.sharedMaterial = material;
            var context = new UvToolContext();
            context.MeshEntries.Add(new MeshEntry { originalMesh = source, fbxMesh = source, meshFilter = filter, renderer = renderer, include = true });

            tool.OnActivate(context, null);
            BakeInFlight(1, 0);
            tool.OnDeactivate();

            // The last LOD comes back from the GPU while another tab is shown.
            Set("pendingRawAO", new Dictionary<Mesh, float[]> { { source, new[] { 1f, .5f, .25f, 0f } } });
            Set("pendingLodBatchIndex", 1);
            typeof(VertexColorBakingTool).GetMethod("StartNextGpuLodBatch", Private).Invoke(tool, null);

            Assert.IsFalse(Background.Working, "The bake is over");
            Assert.IsNotNull(Get("bakedFinalAO"), "Its result is kept for the return");
            Assert.AreSame(source, filter.sharedMesh, "The model is not repainted behind another tab");

            tool.OnActivate(context, null);
            Assert.AreNotSame(source, filter.sharedMesh, "Back on the tab the result is shown on the model");

            tool.OnDeactivate();
            Assert.AreSame(source, filter.sharedMesh);
            Assert.IsNotNull(Get("bakedFinalAO"), "The result waits for the next return as well");
        }

        [Test]
        public void AChangeOfTheModelStopsABakeBehindAnotherTab()
        {
            tool.OnActivate(new UvToolContext(), null);
            BakeInFlight(3, 1);
            tool.OnDeactivate();

            tool.OnRefresh();
            Assert.IsFalse(Background.Working, "The bake was for meshes that are no longer the model's");
            Assert.IsNull(Get("pendingLodBatches"));
        }

        // The hub itself, not the tab called by hand: a model changed on another tab must reach the bake behind it,
        // whoever refreshed the context, the hub or the shown tab.
        [Test]
        public void TheHubTellsABakeBehindAnotherTabOfAChangedModel()
        {
            var hub = ScriptableObject.CreateInstance<UvToolHub>();
            owned.Add(hub);
            var tools = (List<IUvTool>)typeof(UvToolHub).GetField("tools", Private).GetValue(hub);
            // Switching tabs writes each tab's fill preference: the user's are put back.
            foreach (var available in tools)
            {
                string key = MeshLabWindowPreferences.Key("Fill." + available.ToolId);
                preferences[key] = EditorPrefs.HasKey(key) ? EditorPrefs.GetString(key) : null;
            }
            var baking = tools.OfType<VertexColorBakingTool>().FirstOrDefault();
            var other = tools.FirstOrDefault(candidate => !(candidate is VertexColorBakingTool));
            if (baking == null || other == null) Assert.Ignore("The project's settings turn the tabs this needs off.");
            var select = typeof(UvToolHub).GetMethod("SwitchTool", Private);

            select.Invoke(hub, new object[] { tools.IndexOf(baking) });
            ((IUvToolBackground)tool).OnWindowClosing();
            tool = baking;
            BakeInFlight(2, 0);
            select.Invoke(hub, new object[] { tools.IndexOf(other) });
            Assert.IsTrue(Background.Working, "Another tab is shown and the bake goes on");

            // As a tab does with a LODGroup field of its own: it refreshes the context and tells the hub nothing.
            var context = (UvToolContext)typeof(UvToolHub).GetField("ctx", Private).GetValue(hub);
            context.Refresh(null);
            Assert.IsFalse(Background.Working, "The model changed: the bake behind the shown tab was told");
        }

        [Test]
        public void ClosingTheWindowStopsTheBake()
        {
            tool.OnActivate(new UvToolContext(), null);
            BakeInFlight(3, 1);
            tool.OnDeactivate();

            Background.OnWindowClosing();
            Assert.IsFalse(Background.Working);
            Assert.IsNull(Get("pendingLodBatches"));
        }

        [Test]
        public void ABakesProgressCountsItsLods()
        {
            Assert.Less(VertexColorBakingTool.BakeProgress(0, 0, 0f), 0f, "No bake: nothing to measure");
            Assert.AreEqual(.25f, VertexColorBakingTool.BakeProgress(2, 0, .5f), 1e-5f);
            Assert.AreEqual(.5f, VertexColorBakingTool.BakeProgress(2, 1, 0f), 1e-5f);
            Assert.AreEqual(1f, VertexColorBakingTool.BakeProgress(2, 2, 0f), 1e-5f);
            Assert.AreEqual(1f, VertexColorBakingTool.BakeProgress(2, 5, 3f), 1e-5f);
        }

        static FieldInfo PanelField(string name) => typeof(TextureAoBakePanel).GetField(name, Private);

        // A panel holding one result, as after a bake: what leaving the tab clears or keeps.
        static TextureAoBakePanel PanelWithAResult(out IList results)
        {
            var panel = new TextureAoBakePanel();
            results = (IList)PanelField("results").GetValue(panel);
            results.Add(Activator.CreateInstance(typeof(TextureAoBakePanel).GetNestedType("Result", BindingFlags.NonPublic), true));
            return panel;
        }

        [Test]
        public void ATextureAoBakeInFlightGoesOnWhenTheTabIsLeft()
        {
            var panel = PanelWithAResult(out var results);
            PanelField("running").SetValue(panel, true);
            int generation = (int)PanelField("generation").GetValue(panel);
            panel.Activate(() => { });

            panel.Deactivate();

            Assert.IsTrue(panel.IsRunning, "The bake goes on");
            Assert.AreEqual(generation, (int)PanelField("generation").GetValue(panel), "Its result is still taken: the generation it started in stands");
            Assert.AreEqual(1, results.Count, "What the panel holds is kept for the return");
            Assert.IsNull(PanelField("repaint").GetValue(panel), "A tab that is not shown is not asked to repaint");

            PanelField("running").SetValue(panel, false);
            panel.Clear();
        }

        // LOD1 baked after LOD0: the texture of LOD0, not saved yet, is not lost with it.
        [Test]
        public void ANewTextureBakeReplacesOnlyTheTexturesOfTheSameMeshes()
        {
            var type = typeof(TextureAoBakePanel).GetNestedType("Result", BindingFlags.NonPublic);
            Mesh first = Plane(), second = Plane();
            object Baked(Mesh target, int lod)
            {
                var result = Activator.CreateInstance(type, true);
                type.GetField("target", Private).SetValue(result, target);
                type.GetField("lodIndex", Private).SetValue(result, lod);
                return result;
            }
            void Take(TextureAoBakePanel into, params object[] baked)
            {
                var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(type));
                foreach (var result in baked) list.Add(result);
                typeof(TextureAoBakePanel).GetMethod("TakeResults", Private).Invoke(into, new object[] { list });
            }
            var panel = new TextureAoBakePanel();
            var results = (IList)PanelField("results").GetValue(panel);
            object lod1 = Baked(second, 1), lod0 = Baked(first, 0), again = Baked(second, 1);

            Take(panel, lod1);
            Take(panel, lod0);
            CollectionAssert.AreEqual(new[] { lod0, lod1 }, results, "Both stay, by LOD");
            Assert.AreEqual(0, (int)PanelField("resultIndex").GetValue(panel), "The new one is shown");

            Take(panel, again);
            CollectionAssert.AreEqual(new[] { lod0, again }, results, "Baked again: its own texture is replaced");
            Assert.AreEqual(1, (int)PanelField("resultIndex").GetValue(panel));
            panel.Clear();
        }

        [Test]
        public void ABakedTextureStaysWhenTheTabIsLeftUntilItsMeshIsNoLongerTheModels()
        {
            var panel = PanelWithAResult(out var results);
            var mesh = Plane();
            void SetResult(string field, object value) => results[0].GetType().GetField(field, Private).SetValue(results[0], value);
            SetResult("target", mesh);
            SetResult("print", new BakedMeshPrint(mesh));
            panel.Activate(() => { });

            panel.Deactivate();
            Assert.AreEqual(1, results.Count, "What is baked waits for the return");
            Assert.IsNull(PanelField("repaint").GetValue(panel));

            panel.KeepResultsOf(new HashSet<Mesh> { mesh });
            Assert.AreEqual(1, results.Count);
            Assert.IsTrue(panel.Unsaved);
            SetResult("savedPath", "Assets/Crate_AO.tga");
            Assert.IsFalse(panel.Unsaved);

            panel.KeepResultsOf(new HashSet<Mesh> { Plane() });
            Assert.AreEqual(0, results.Count, "Another model's meshes");
        }

        [Test]
        public void AModelReadAnewStopsATextureBakeAndSaysSo()
        {
            var panel = PanelWithAResult(out var results);
            PanelField("running").SetValue(panel, true);
            int generation = (int)PanelField("generation").GetValue(panel);
            panel.Stop();
            Assert.AreEqual(generation + 1, (int)PanelField("generation").GetValue(panel), "The bake in flight has nobody to give its result to");
            Assert.AreEqual(1, results.Count, "What was baked before stays");
            var said = ((UiState state, string text))PanelField("status").GetValue(panel);
            Assert.AreEqual(UiState.Warning, said.state);
            PanelField("running").SetValue(panel, false);
            panel.Clear();
        }
    }
}
