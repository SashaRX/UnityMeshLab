using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // A bake of the Vertex Color Baking tab goes on behind another tab: leaving the tab does not stop it,
    // its result is shown on return, and a change of the model or the window closing does stop it.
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
        public void ATabWithNoBakeInFlightIsClearedWhenLeft()
        {
            tool.OnActivate(new UvToolContext(), null);
            Set("bakedRawAO", new Dictionary<Mesh, float[]>());

            tool.OnDeactivate();
            Assert.IsNull(Get("bakedRawAO"));
            Assert.IsFalse(Background.Working);
        }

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
            Assert.IsNull(Get("bakedFinalAO"), "With no bake in flight the tab is cleared as before");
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

        [Test]
        public void ATextureAoPanelWithNoBakeInFlightIsClearedWhenTheTabIsLeft()
        {
            var panel = PanelWithAResult(out var results);
            int generation = (int)PanelField("generation").GetValue(panel);
            panel.Activate(() => { });

            panel.Deactivate();

            Assert.IsFalse(panel.IsRunning);
            Assert.AreEqual(0, results.Count, "Nothing in flight: the panel is cleared as before");
            Assert.AreEqual(generation + 1, (int)PanelField("generation").GetValue(panel));
            Assert.IsNull(PanelField("repaint").GetValue(panel));
        }
    }
}
