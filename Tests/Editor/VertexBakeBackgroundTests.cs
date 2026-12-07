using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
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
    }
}
