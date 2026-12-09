using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// The Collision tab's generation as a UiJob: done, it replaces the result; cancelled,
    /// nothing it made is left and the last result stays; it goes on when the tab is left.
    /// </summary>
    public class CollisionGenerateJobTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        const int TimeoutMs = 60000;
        readonly List<Object> owned = new List<Object>();
        CollisionMeshTool tool;

        [SetUp]
        public void SetUp() => Assume.That(UiJob.BusyReason, Is.Null, "No other operation holds the progress strip");

        [TearDown]
        public void TearDown()
        {
            if (UiJob.Current != null)
            {
                UiJob.Current.Cancel();
                Pump(UiJob.Current);
            }
            tool?.OnWindowClosing();
            tool = null;
            foreach (var obj in owned) if (obj) Object.DestroyImmediate(obj);
            owned.Clear();
        }

        /// <summary>Advances a job a frame at a time until it is over.</summary>
        internal static void Pump(UiJob job)
        {
            var clock = Stopwatch.StartNew();
            while (job.IsRunning && clock.ElapsedMilliseconds < TimeoutMs)
            {
                job.Advance();
                if (job.IsRunning) Thread.Sleep(1);
            }
            Assert.IsFalse(job.IsRunning, "The job ended");
        }

        /// <summary>Starts a job that only the caller advances, and runs it to its end.</summary>
        internal static void RunToEnd(UiJob job)
        {
            Assert.IsNotNull(job, "There is something to generate");
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
        }

        List<Mesh> Generated => (List<Mesh>)typeof(CollisionMeshTool).GetField("generatedMeshes", Private).GetValue(tool);

        void SetMode(bool convex) => SetMode(convex ? 1 : 0);

        // 0 Simplified, 1 Convex Decomposition, 2 Proxy, 3 One Shape.
        void SetMode(int mode)
        {
            var field = typeof(CollisionMeshTool).GetField("mode", Private);
            field.SetValue(tool, Enum.ToObject(field.FieldType, mode));
            typeof(CollisionMeshTool).GetField("convexResolution", Private).SetValue(tool, 10000);
        }

        // A LODGroup with <paramref name="count"/> grid boxes side by side as its LOD0 renderers.
        void Model(int count)
        {
            var root = new GameObject("Blocks");
            owned.Add(root);
            var group = root.AddComponent<LODGroup>();
            var ctx = new UvToolContext { LodGroup = group };
            for (int i = 0; i < count; i++)
            {
                CollisionTestShapes.GridBox(new Vector3(2, 1, 1), 6, out var positions, out var indices);
                var mesh = new Mesh { name = "Block" + i + "_LOD0" };
                mesh.SetVertices(positions);
                mesh.SetTriangles(indices, 0);
                owned.Add(mesh);
                var node = new GameObject("Block" + i + "_LOD0");
                owned.Add(node);
                node.transform.SetParent(root.transform, false);
                node.transform.localPosition = new Vector3(i * 3, 0, 0);
                node.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = node.AddComponent<MeshRenderer>();
                ctx.MeshEntries.Add(new MeshEntry { renderer = renderer, originalMesh = mesh, include = true, lodIndex = 0 });
            }
            tool = new CollisionMeshTool();
            tool.OnActivate(ctx, null);
            // The tests that name no mode are about the job, on the quickest mode.
            SetMode(false);
        }

        static int MeshCount => Resources.FindObjectsOfTypeAll<Mesh>().Length;

        [Test]
        public void SimplifiedJobReplacesTheResult()
        {
            Model(2);
            SetMode(false);
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(2, Generated.Count);
            foreach (var mesh in Generated)
            {
                Assert.AreEqual(36, mesh.triangles.Length);
                Assert.AreEqual(8, mesh.vertexCount);
            }
        }

        [Test]
        public void TheProxyOfABoxIsTheBox()
        {
            Model(2);
            SetMode(2);
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(2, Generated.Count);
            foreach (var mesh in Generated)
            {
                Assert.AreEqual(36, mesh.triangles.Length);
                Assert.AreEqual(8, mesh.vertexCount);
                StringAssert.EndsWith("_collision", mesh.name);
            }
            Assert.AreEqual(2, Report.Count);
            foreach (var node in Report)
            {
                Assert.AreEqual(CollisionReport.Built.Proxy, node.built, node.error);
                Assert.AreEqual(1, node.boxes);
                Assert.AreEqual(0, node.hulls);
                Assert.AreEqual(0, node.surfaces);
                Assert.AreEqual(6 * 6 * 6 * 2, node.sourceTriangles);
                Assert.AreEqual(12, node.resultTriangles);
                Assert.IsTrue(node.fit.Measured);
                Assert.Less(node.fit.MaxOfDiagonal, .01f);
                Assert.IsFalse(CollisionReport.HasWarning(node));
            }
            // Kept as the sidecar reads it: one mesh per source.
            var kept = typeof(CollisionMeshTool).GetField("generatedMode", Private).GetValue(tool);
            Assert.AreEqual(0, (int)kept);
        }

        [Test]
        public void TheProxyOverItsTriangleLimitIsReportedWithAWarning()
        {
            Model(1);
            SetMode(2);
            // A box is twelve triangles at any tolerance: a limit under that cannot be met.
            typeof(CollisionMeshTool).GetField("proxyMaxTriangles", Private).SetValue(tool, 8);
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(1, Generated.Count);
            var node = Report[0];
            Assert.AreEqual(CollisionReport.Built.Proxy, node.built, node.error);
            Assert.AreEqual(12, node.resultTriangles);
            Assert.AreEqual(8, node.triangleLimit);
            Assert.IsTrue(node.overLimit);
            Assert.IsTrue(CollisionReport.HasWarning(node));
        }

        [Test]
        public void OneShapeOfABoxIsTheBox_KeptAsAHull()
        {
            Model(2);
            SetMode(3);
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(2, Generated.Count);
            foreach (var mesh in Generated)
            {
                Assert.AreEqual(36, mesh.triangles.Length);
                Assert.AreEqual(8, mesh.vertexCount);
            }
            Assert.AreEqual(2, Report.Count);
            foreach (var node in Report)
            {
                Assert.AreEqual(CollisionReport.Built.Shape, node.built, node.error);
                Assert.AreEqual("box", node.shape);
                Assert.AreEqual(6 * 6 * 6 * 2, node.sourceTriangles);
                Assert.AreEqual(12, node.resultTriangles);
                Assert.Less(node.air, .01f * node.size);
                Assert.IsFalse(CollisionReport.HasWarning(node));
            }
            // Kept as the sidecar reads it: a hull per source.
            var kept = typeof(CollisionMeshTool).GetField("generatedMode", Private).GetValue(tool);
            Assert.AreEqual(1, (int)kept);
        }

        [Test]
        public void OneShapeAskedForByName_IsThatShape()
        {
            Model(1);
            SetMode(3);
            var want = typeof(CollisionMeshTool).GetField("shapeWant", Private);
            want.SetValue(tool, CollisionConvex.Want.Sphere);
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(1, Generated.Count);
            Assert.AreEqual("sphere", Report[0].shape);
            Assert.AreEqual(2 + (CollisionConvex.CapRings * 2 - 1) * CollisionConvex.Sides, Generated[0].vertexCount);
            // A sphere around a box stands off its faces.
            Assert.Greater(Report[0].air, .1f);
        }

        [Test]
        public void TheTabStartsWithTheProxy()
        {
            var field = typeof(CollisionMeshTool).GetField("mode", Private);
            Assert.AreEqual(2, (int)field.GetValue(new CollisionMeshTool()));
        }

        List<CollisionReport.Node> Report => (List<CollisionReport.Node>)typeof(CollisionMeshTool).GetField("lastReport", Private).GetValue(tool);

        [TestCase(false)]
        [TestCase(true)]
        public void EverySourceNodeIsReportedWithItsFit(bool convex)
        {
            Model(2);
            SetMode(convex);
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(2, Report.Count);
            foreach (var node in Report)
            {
                Assert.AreEqual(convex ? CollisionReport.Built.Hulls : CollisionReport.Built.Simplified, node.built, node.error);
                Assert.AreEqual(6 * 6 * 6 * 2, node.sourceTriangles);
                Assert.Greater(node.resultTriangles, 0);
                Assert.IsTrue(node.fit.Measured);
                // A box's collider is the box: it fits within a hundredth of its size.
                Assert.Less(node.fit.MaxOfDiagonal, .01f);
                StringAssert.Contains(node.mesh, CollisionReport.Text(Report));
            }
        }

        [Test]
        public void AMeshWithoutFacesIsReportedNotBuilt()
        {
            Model(2);
            var ctx = (UvToolContext)typeof(CollisionMeshTool).GetField("ctx", Private).GetValue(tool);
            var flat = new Mesh { name = "Flat_LOD0" };
            flat.SetVertices(new[] { Vector3.zero, Vector3.right, Vector3.right * 2 });
            flat.SetTriangles(new[] { 0, 1, 2 }, 0);
            owned.Add(flat);
            ctx.MeshEntries[1].originalMesh = flat;
            ctx.MeshEntries[1].renderer.GetComponent<MeshFilter>().sharedMesh = flat;
            SetMode(false);
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(2, Report.Count);
            Assert.AreEqual(1, Generated.Count, "the good mesh is still built");
            var failed = Report.Find(node => node.built == CollisionReport.Built.Failed);
            Assert.IsNotNull(failed);
            Assert.IsNotEmpty(failed.error);
            StringAssert.Contains("1 not built", CollisionReport.Text(Report));
        }

        [Test]
        public void CancelledJobLeavesNoMeshAndKeepsTheLastResult()
        {
            Model(8);
            SetMode(true);
            RunToEnd(tool.GenerateJob());
            var before = new List<Mesh>(Generated);
            Assert.IsNotEmpty(before);
            int meshes = MeshCount;

            var job = tool.GenerateJob();
            UiJobOutcome? outcome = null;
            job.Then((o, e) => outcome = o);
            Assert.IsTrue(job.Start(pump: false));
            job.Advance(); // the first meshes decomposed, their hulls made
            Assume.That(job.IsRunning, "eight decompositions take longer than one frame's 16 ms");
            job.Cancel();
            Pump(job);

            Assert.AreEqual(UiJobOutcome.Cancelled, outcome);
            CollectionAssert.AreEqual(before, Generated, "the last result stays");
            foreach (var mesh in before) Assert.IsTrue(mesh != null);
            Assert.AreEqual(meshes, MeshCount, "no mesh the cancelled job made is left");
        }

        [Test]
        public void CancelledSimplifiedJobMakesNoMesh()
        {
            Model(3);
            SetMode(false);
            int meshes = MeshCount;
            var job = tool.GenerateJob();
            UiJobOutcome? outcome = null;
            job.Then((o, e) => outcome = o);
            Assert.IsTrue(job.Start(pump: false));
            job.Advance();
            job.Cancel();
            Pump(job);
            Assert.AreEqual(UiJobOutcome.Cancelled, outcome);
            Assert.IsEmpty(Generated);
            Assert.AreEqual(meshes, MeshCount);
        }

        [Test]
        public void GenerationGoesOnWhenTheTabIsLeft()
        {
            Model(2);
            SetMode(false);
            typeof(CollisionMeshTool).GetMethod("StartGenerate", Private).Invoke(tool, null);
            Assert.IsTrue(tool.Busy);
            Assert.IsTrue(tool.Working);
            tool.OnDeactivate();
            Assert.IsNotNull(UiJob.Current);
            Pump(UiJob.Current);
            Assert.IsFalse(tool.Busy);
            Assert.AreEqual(2, Generated.Count);
        }

        [Test]
        public void ExportWaitsForTheJob()
        {
            Model(1);
            SetMode(false);
            RunToEnd(tool.GenerateJob());
            typeof(CollisionMeshTool).GetMethod("StartGenerate", Private).Invoke(tool, null);
            Assert.IsTrue(tool.Busy);
            Assert.IsFalse(tool.CanExportFbx, "no save while a generation is in flight");
        }
    }
}
