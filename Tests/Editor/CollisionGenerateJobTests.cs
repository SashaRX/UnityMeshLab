using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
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

        CollisionTabPreferences preferences;

        [SetUp]
        public void SetUp()
        {
            preferences = new CollisionTabPreferences();
            Assume.That(UiJob.BusyReason, Is.Null, "No other operation holds the progress strip");
        }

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
            preferences?.Dispose();
            preferences = null;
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

        // 0 Simplified, 1 Convex Decomposition, 2 Parts.
        void SetMode(int mode)
        {
            var field = typeof(CollisionMeshTool).GetField("mode", Private);
            field.SetValue(tool, Enum.ToObject(field.FieldType, mode));
            typeof(CollisionMeshTool).GetField("convexResolution", Private).SetValue(tool, 10000);
        }

        // The Parts mode on a new plan whose model row names the method: every part is made by it.
        CollisionPlan.Choice Parts(CollisionPlan.Method method)
        {
            SetMode(2);
            tool.plan = new CollisionPlan.Model();
            var row = CollisionPlan.Edit(tool.plan, "");
            row.method = method;
            return row;
        }

        UvToolContext Ctx => (UvToolContext)typeof(CollisionMeshTool).GetField("ctx", Private).GetValue(tool);

        // The row of the model's block number i.
        static string Block(int i) => CollisionHierarchyAnalyzer.PathPart("Block" + i + "_LOD0", 0);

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
                UnityEditor.EditorUtility.ClearDirty(mesh);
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
            Parts(CollisionPlan.Method.Proxy);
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
            CollectionAssert.AreEqual(new[] { false, false }, tool.ResultsKeptAsHulls);
        }

        [Test]
        public void TheProxyOverItsTriangleLimitIsReportedWithAWarning()
        {
            Model(1);
            // A box is twelve triangles at any tolerance: a limit under that cannot be met.
            Parts(CollisionPlan.Method.Proxy).maxTriangles = 8;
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
            Parts(CollisionPlan.Method.Hull);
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
            CollectionAssert.AreEqual(new[] { true, true }, tool.ResultsKeptAsHulls);
        }

        [Test]
        public void OneShapeAskedForByName_IsThatShape()
        {
            Model(1);
            Parts(CollisionPlan.Method.Primitive).primitive = (int)CollisionConvex.Want.Sphere;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(1, Generated.Count);
            Assert.AreEqual("sphere", Report[0].shape);
            Assert.AreEqual(2 + (CollisionConvex.CapRings * 2 - 1) * CollisionConvex.Sides, Generated[0].vertexCount);
            // A sphere around a box stands off its faces.
            Assert.Greater(Report[0].air, .1f);
        }

        [Test]
        public void TheTabStartsWithTheParts_EveryRowOnAuto()
        {
            var fresh = new CollisionMeshTool();
            var field = typeof(CollisionMeshTool).GetField("mode", Private);
            Assert.AreEqual(2, (int)field.GetValue(fresh));
            Assert.IsEmpty(fresh.plan.rows);
            Assert.AreEqual(CollisionPlan.Target.Static, fresh.plan.target);
        }

        [TestCase(0)] [TestCase(1)] [TestCase(2)]
        public void AMeshNoCollisionCanBeMadeOf_SaysWhy(int mode)
        {
            Model(1);
            var mesh = Ctx.MeshEntries[0].originalMesh;
            var vertices = mesh.vertices;
            vertices[3].y = float.NaN;
            mesh.vertices = vertices;
            SetMode(mode);
            // The data is looked at on the worker, before anything is made of it.
            RunToEnd(tool.GenerateJob());
            Assert.IsEmpty(Generated);
            Assert.AreEqual(1, Report.Count);
            Assert.AreEqual(CollisionReport.Built.Failed, Report[0].built);
            StringAssert.Contains("non-finite", Report[0].error);
        }

        // ── Parts: each part by its row ──

        [Test]
        public void Auto_ABoxIsItsHull_OnAModelThatStandsStillToo()
        {
            Model(2);
            SetMode(2);
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(2, Generated.Count);
            foreach (var node in Report)
            {
                Assert.AreEqual(CollisionReport.Built.Shape, node.built, node.error);
                Assert.AreEqual("box", node.shape);
                Assert.AreEqual("a convex shape follows it", node.why);
                Assert.AreEqual(1, node.members);
            }
            CollectionAssert.AreEqual(new[] { true, true }, tool.ResultsKeptAsHulls);
            Assert.AreSame(Report[1], tool.MadeOn(Block(1)));
            Assert.IsNull(tool.MadeOn(""), "the model's row makes nothing itself");
        }

        [Test]
        public void ARowSetsItsOwnMethod_TheOthersTakeTheModels()
        {
            Model(3);
            Parts(CollisionPlan.Method.Proxy);
            CollisionPlan.Edit(tool.plan, Block(1)).method = CollisionPlan.Method.Primitive;
            CollisionPlan.Edit(tool.plan, Block(1)).primitive = (int)CollisionConvex.Want.Sphere;
            CollisionPlan.Edit(tool.plan, Block(2)).method = CollisionPlan.Method.None;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(3, Report.Count);
            Assert.AreEqual(CollisionReport.Built.Proxy, Report[0].built, Report[0].error);
            Assert.AreEqual(CollisionReport.Built.Shape, Report[1].built, Report[1].error);
            Assert.AreEqual("sphere", Report[1].shape);
            Assert.AreEqual(CollisionReport.Built.None, Report[2].built);
            Assert.AreEqual(2, Generated.Count, "a part with no collider makes no mesh");
            CollectionAssert.AreEqual(new[] { false, true }, tool.ResultsKeptAsHulls, "each result kept as what it is");
            Assert.IsFalse(CollisionReport.Failed(Report[2]));
        }

        [Test]
        public void JoinedParts_AreOneCollider_InTheFirstOnesFrame()
        {
            Model(3);
            Parts(CollisionPlan.Method.Hull);
            // The second and third block go into the model's own collider; the first stays a part.
            CollisionPlan.Edit(tool.plan, Block(1)).method = CollisionPlan.Method.Join;
            CollisionPlan.Edit(tool.plan, Block(2)).method = CollisionPlan.Method.Join;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(2, Report.Count);
            Assert.AreEqual(2, Generated.Count);
            var joined = tool.MadeOn("");
            Assert.IsNotNull(joined);
            Assert.AreEqual(2, joined.members);
            Assert.AreEqual(CollisionReport.Built.Shape, joined.built, joined.error);
            // Blocks of 2 × 1 × 1 three apart, in the frame of the second block: from -1 to 4 along x.
            var bounds = Generated[1].bounds;
            Assert.AreEqual(-1f, bounds.min.x, .01f);
            Assert.AreEqual(4f, bounds.max.x, .01f);
            Assert.AreEqual(1f, bounds.size.y, .01f);
        }

        [Test]
        public void AnotherLevelsMesh_IsReadInItsOwnRenderersFrame()
        {
            Model(1);
            // LOD1 of the block: a mesh twice the size on a node at half the scale, moved so that it stands where LOD0 does.
            CollisionTestShapes.GridBox(new Vector3(4, 2, 2), 2, out var positions, out var indices);
            var mesh = new Mesh { name = "Block0_LOD1" };
            mesh.SetVertices(positions);
            mesh.SetTriangles(indices, 0);
            UnityEditor.EditorUtility.ClearDirty(mesh);
            owned.Add(mesh);
            var node = new GameObject("Block0_LOD1");
            owned.Add(node);
            node.transform.SetParent(Ctx.LodGroup.transform, false);
            node.transform.localScale = Vector3.one * .5f;
            node.AddComponent<MeshFilter>().sharedMesh = mesh;
            Ctx.MeshEntries.Add(new MeshEntry { renderer = node.AddComponent<MeshRenderer>(), originalMesh = mesh, include = true, lodIndex = 1 });
            Parts(CollisionPlan.Method.Lod).lod = 1;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(1, Generated.Count);
            Assert.AreEqual(CollisionReport.Built.Lod, Report[0].built, Report[0].error);
            // In the frame of the LOD0 node, where the collider is kept: the block's own 2 × 1 × 1.
            var size = Generated[0].bounds.size;
            Assert.AreEqual(2f, size.x, .01f);
            Assert.AreEqual(1f, size.y, .01f);
            Assert.AreEqual(1f, size.z, .01f);

            PreviewToEnd();
            int reads = tool.PreviewMeshesRead;
            EditWithoutChangingStamp(mesh);
            tool.OnRefresh();
            Assert.IsFalse(tool.PreviewCurrent);
            PreviewToEnd();
            Assert.AreEqual(reads + 1, tool.PreviewMeshesRead, "the plan reads LOD1, not the source level's mesh");
            Assert.IsTrue((bool)typeof(CollisionMeshTool).GetProperty("PreviewShown", Private).GetValue(tool),
                "the old generated result must not hide the preview of the changed LOD");
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(1f, Generated[0].bounds.size.x, .01f);
        }

        // One mesh of three boxes apart along x (2 × 1 × 1, three units from each other): three elements.
        void ModelOfElements()
        {
            Model(1);
            var positions = new List<Vector3>();
            var indices = new List<int>();
            for (int i = 0; i < 3; i++)
                CollisionTestShapes.AddBox(positions, indices, new Vector3(i * 3 - 1, -.5f, -.5f), new Vector3(i * 3 + 1, .5f, .5f));
            var mesh = Ctx.MeshEntries[0].originalMesh;
            mesh.Clear();
            mesh.SetVertices(positions);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();
        }

        [Test]
        public void ElementsApart_EachIsAPartOfItsOwn_KeptTogetherAsHullsOfTheirMesh()
        {
            ModelOfElements();
            Parts(CollisionPlan.Method.Hull).elements = 2;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(3, Generated.Count, "a hull per element");
            CollectionAssert.AreEqual(new[] { true }, tool.ResultsKeptAsHulls, "one result for the mesh, kept as hulls");
            Assert.AreEqual(3, tool.ElementsFound(Block(0)));
            Assert.AreEqual(CollisionReport.Built.Apart, tool.MadeOn(Block(0)).built, "nothing is made of the mesh as one");
            Assert.AreEqual(3, tool.MadeOn(Block(0)).apart);
            for (int e = 0; e < 3; e++)
            {
                var node = tool.MadeOn(CollisionPlan.Element(Block(0), e));
                Assert.IsNotNull(node, "element " + e);
                Assert.AreEqual(CollisionReport.Built.Shape, node.built, node.error);
                Assert.AreEqual("box", node.shape);
                Assert.AreEqual(e * 3f, Generated[e].bounds.center.x, .01f, "in the order of the elements");
                Assert.AreEqual(2f, Generated[e].bounds.size.x, .01f);
            }
        }

        [Test]
        public void AnElementNamedNone_IsLeftOutOfItsMeshsCollider()
        {
            ModelOfElements();
            Parts(CollisionPlan.Method.Proxy);
            CollisionPlan.Edit(tool.plan, CollisionPlan.Element(Block(0), 1)).method = CollisionPlan.Method.None;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(1, Generated.Count);
            CollectionAssert.AreEqual(new[] { false }, tool.ResultsKeptAsHulls);
            Assert.AreEqual(CollisionReport.Built.None, tool.MadeOn(CollisionPlan.Element(Block(0), 1)).built);
            Assert.AreEqual(CollisionReport.Built.Proxy, tool.MadeOn(Block(0)).built, tool.MadeOn(Block(0)).error);
            Assert.AreEqual(1, tool.MadeOn(Block(0)).apart);
            Assert.AreEqual(24, Generated[0].triangles.Length / 3, "the two boxes left");
            foreach (var point in Generated[0].vertices) Assert.IsTrue(point.x < 1.5f || point.x > 4.5f, "nothing of the middle box");
        }

        [Test]
        public void AnElementWithItsOwnMethod_IsKeptWithTheRestOfItsMesh_InOneMeshWhenNotAllAreConvex()
        {
            ModelOfElements();
            // The mesh a wrap-free mesh collider, its last element a sphere around it.
            Parts(CollisionPlan.Method.Lod).lod = 0;
            var element = CollisionPlan.Edit(tool.plan, CollisionPlan.Element(Block(0), 2));
            element.method = CollisionPlan.Method.Primitive;
            element.primitive = (int)CollisionConvex.Want.Sphere;
            RunToEnd(tool.GenerateJob());
            // A part made of a LOD is not taken apart: the elements are the source level's.
            Assert.AreEqual(1, Generated.Count);
            Assert.IsNull(tool.MadeOn(CollisionPlan.Element(Block(0), 2)));
            Assert.AreEqual(36, Generated[0].triangles.Length / 3);

            Parts(CollisionPlan.Method.Proxy);
            element = CollisionPlan.Edit(tool.plan, CollisionPlan.Element(Block(0), 2));
            element.method = CollisionPlan.Method.Primitive;
            element.primitive = (int)CollisionConvex.Want.Sphere;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(1, Generated.Count, "a proxy and a sphere of one mesh: one mesh that is not convex");
            CollectionAssert.AreEqual(new[] { false }, tool.ResultsKeptAsHulls);
            var sphere = tool.MadeOn(CollisionPlan.Element(Block(0), 2));
            Assert.AreEqual(CollisionReport.Built.Shape, sphere.built, sphere.error);
            Assert.AreEqual("sphere", sphere.shape);
            Assert.IsTrue(sphere.inOneMesh);
            Assert.Greater(Generated[0].triangles.Length / 3, 24, "the two boxes and the sphere's faces");

            Parts(CollisionPlan.Method.Hull);
            element = CollisionPlan.Edit(tool.plan, CollisionPlan.Element(Block(0), 2));
            element.method = CollisionPlan.Method.Primitive;
            element.primitive = (int)CollisionConvex.Want.Sphere;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(2, Generated.Count, "a hull of the first two and a sphere: both convex, kept as hulls");
            CollectionAssert.AreEqual(new[] { true }, tool.ResultsKeptAsHulls);
            Assert.IsFalse(tool.MadeOn(CollisionPlan.Element(Block(0), 2)).inOneMesh);
        }

        [Test]
        public void ACompound_IsAConvexShapePerElement_KeptAsHullsOfItsMesh()
        {
            ModelOfElements();
            Parts(CollisionPlan.Method.Compound);
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(3, Generated.Count, "a shape per element");
            CollectionAssert.AreEqual(new[] { true }, tool.ResultsKeptAsHulls, "one result for the mesh, kept as hulls");
            var node = tool.MadeOn(Block(0));
            Assert.AreEqual(CollisionReport.Built.Compound, node.built, node.error);
            Assert.AreEqual(3, node.boxes);
            Assert.AreEqual(36, node.resultTriangles);
            Assert.IsFalse(CollisionReport.Joined(node));
            foreach (var mesh in Generated) Assert.AreEqual(2f, mesh.bounds.size.x, .01f, "no element is cut or joined");
        }

        [Test]
        public void ACompoundOverMaxShapes_JoinsTheNearest_AndSaysHowFar()
        {
            ModelOfElements();
            Parts(CollisionPlan.Method.Compound).maxShapes = 2;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(2, Generated.Count);
            var node = tool.MadeOn(Block(0));
            Assert.AreEqual(CollisionReport.Built.Compound, node.built, node.error);
            Assert.AreEqual(2, node.shapeLimit);
            Assert.IsTrue(CollisionReport.Joined(node));
        }

        [Test]
        public void AutoOnAModelThatMoves_MakesACompoundOfWhatNoOneShapeFollows()
        {
            ModelOfElements();
            Parts(CollisionPlan.Method.Auto);
            tool.plan.target = CollisionPlan.Target.Dynamic;
            RunToEnd(tool.GenerateJob());
            var node = tool.MadeOn(Block(0));
            Assert.AreEqual(CollisionReport.Built.Compound, node.built, node.error);
            StringAssert.Contains("moves", node.why);
            Assert.AreEqual(3, Generated.Count);
            CollectionAssert.AreEqual(new[] { true }, tool.ResultsKeptAsHulls);
        }

        [Test]
        public void AnElementNamedWrap_IsNotBuiltWhereTheRemeshLibraryIsOff()
        {
            ModelOfElements();
            Parts(CollisionPlan.Method.Proxy);
            CollisionPlan.Edit(tool.plan, CollisionPlan.Element(Block(0), 1)).method = CollisionPlan.Method.Wrap;
            var off = MeshLabProjectSettings.Instance.disabledLibraryIds;
            bool wasOff = off.Contains(MeshLabLibraries.Remesh);
            if (!wasOff) off.Add(MeshLabLibraries.Remesh);
            try
            {
                RunToEnd(tool.GenerateJob());
                var node = tool.MadeOn(CollisionPlan.Element(Block(0), 1));
                Assert.AreEqual(CollisionReport.Built.Failed, node.built, "no wrap is started without its library");
                StringAssert.Contains("Remesh", node.error);
                Assert.AreEqual(CollisionReport.Built.Proxy, tool.MadeOn(Block(0)).built, "the rest of the mesh is built");
            }
            finally
            {
                if (!wasOff) off.Remove(MeshLabLibraries.Remesh);
            }
        }

        [Test]
        public void AMeshWhoseOnlyElementWasNotBuilt_KeepsItsSavedCollision()
        {
            Model(1);
            Parts(CollisionPlan.Method.Proxy).elements = 2;
            CollisionPlan.Edit(tool.plan, CollisionPlan.Element(Block(0), 0)).method = CollisionPlan.Method.Wrap;
            var off = MeshLabProjectSettings.Instance.disabledLibraryIds;
            bool wasOff = off.Contains(MeshLabLibraries.Remesh);
            if (!wasOff) off.Add(MeshLabLibraries.Remesh);
            try
            {
                RunToEnd(tool.GenerateJob());
                Assert.AreEqual(CollisionReport.Built.Apart, tool.MadeOn(Block(0)).built);
                Assert.AreEqual(CollisionReport.Built.Failed, tool.MadeOn(CollisionPlan.Element(Block(0), 0)).built);
                Assert.AreEqual(0, tool.ClearedSources, "a failure is no None: what was saved for the mesh stays");
            }
            finally
            {
                if (!wasOff) off.Remove(MeshLabLibraries.Remesh);
            }
        }

        [Test]
        public void FindElements_ListsAMeshsElements_WithoutGenerating()
        {
            ModelOfElements();
            Parts(CollisionPlan.Method.Proxy);
            Assert.AreEqual(0, tool.ElementsFound(Block(0)));
            RunToEnd(tool.FindElementsJob(Block(0)));
            Assert.AreEqual(3, tool.ElementsFound(Block(0)));
            Assert.AreEqual(0, Generated.Count);
            Assert.IsNull(tool.FindElementsJob("Nothing[0]"), "a row with no mesh has none to find");
        }

        [Test]
        public void AMeshOnAModelThatMoves_IsNotBuilt_AndSaysWhy()
        {
            Model(2);
            Parts(CollisionPlan.Method.Proxy);
            tool.plan.target = CollisionPlan.Target.Dynamic;
            CollisionPlan.Edit(tool.plan, Block(1)).method = CollisionPlan.Method.Hull;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(1, Generated.Count);
            Assert.AreEqual(CollisionReport.Built.Failed, Report[0].built);
            StringAssert.Contains("Stands Still", Report[0].error);
            Assert.AreEqual(CollisionReport.Built.Shape, Report[1].built, Report[1].error);
        }

        [Test]
        public void Auto_APartUnderTheDetail_GetsNoCollider_AndIsNotRead()
        {
            Model(2);
            SetMode(2);
            // The second block a fiftieth of its size: under 4% of the model.
            Ctx.MeshEntries[1].renderer.transform.localScale = Vector3.one * .02f;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(1, Generated.Count);
            Assert.AreEqual(CollisionReport.Built.None, Report[1].built);
            Assert.AreEqual(0, Report[1].sourceTriangles, "its mesh was not read");
            StringAssert.Contains("smaller than", Report[1].why);
        }

        [Test]
        public void AHandMadeMesh_IsThePartsBesideIt_OrEveryPartsOfItsNameWhenBesideNone()
        {
            var left = new GameObject("Left").transform;
            var right = new GameObject("Right").transform;
            var top = new GameObject("Top").transform;
            owned.Add(left.gameObject);
            owned.Add(right.gameObject);
            owned.Add(top.gameObject);
            // Two chairs of one name, under Left and under Right.
            var places = new HashSet<(Transform, string)> { (left, "Chair"), (right, "Chair") };

            var beside = new List<(Transform, string)> { (left, "Chair") };
            Assert.IsTrue(CollisionMeshTool.IsHandMade(beside, places, "Chair", left));
            Assert.IsFalse(CollisionMeshTool.IsHandMade(beside, places, "Chair", right), "the other chair has none");

            var above = new List<(Transform, string)> { (top, "Chair") };
            Assert.IsTrue(CollisionMeshTool.IsHandMade(above, places, "Chair", left), "one that stands beside no chair is every chair's");
            Assert.IsTrue(CollisionMeshTool.IsHandMade(above, places, "Chair", right));
            Assert.IsFalse(CollisionMeshTool.IsHandMade(above, places, "Table", left));
        }

        [Test]
        public void Auto_APartWithAHandMadeMesh_KeepsIt_ANamedMethodReplacesIt()
        {
            Model(2);
            SetMode(2);
            var hand = new GameObject("Block0_COL");
            owned.Add(hand);
            hand.transform.SetParent(Ctx.LodGroup.transform, false);
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(CollisionReport.Built.Kept, Report[0].built);
            Assert.AreEqual(CollisionReport.Built.Shape, Report[1].built, Report[1].error);
            Assert.AreEqual(1, Generated.Count);

            CollisionPlan.Edit(tool.plan, Block(0)).method = CollisionPlan.Method.Proxy;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(CollisionReport.Built.Proxy, Report[0].built, Report[0].error);
            Assert.AreEqual(2, Generated.Count);
        }

        GameObject HandMade(string name, Transform parent)
        {
            var hand = new GameObject(name);
            owned.Add(hand);
            hand.transform.SetParent(parent, false);
            return hand;
        }

        [Test]
        public void ANamedMethodOnAPartWithAHandMadeMesh_TakesTheHandMadeOneOutWithTheSave()
        {
            Model(2);
            SetMode(2);
            HandMade("Block0_COL", Ctx.LodGroup.transform);
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(CollisionReport.Built.Kept, Report[0].built);
            Assert.IsEmpty(tool.ReplacedHandMade, "Auto keeps it: nothing leaves the file");
            Assert.IsEmpty(tool.HandMadeReport);

            CollisionPlan.Edit(tool.plan, Block(0)).method = CollisionPlan.Method.Proxy;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(CollisionReport.Built.Proxy, Report[0].built, Report[0].error);
            CollectionAssert.AreEqual(new[] { "Block0_COL" }, tool.ReplacedHandMade);
            Assert.AreEqual(1, tool.HandMadeReport.Count);
            Assert.IsFalse(tool.HandMadeReport[0].stays);
            StringAssert.Contains("'Block0_COL', already in the model, leaves the FBX", CollisionReport.Text(Report, tool.HandMadeReport));

            // None: the part has no collision, the one made by hand neither.
            CollisionPlan.Edit(tool.plan, Block(0)).method = CollisionPlan.Method.None;
            RunToEnd(tool.GenerateJob());
            CollectionAssert.AreEqual(new[] { "Block0_COL" }, tool.ReplacedHandMade, "None takes the one made by hand out too");
            Assert.AreEqual(1, tool.HandMadeReport.Count);
            Assert.IsFalse(tool.HandMadeReport[0].stays);
            Assert.IsTrue(tool.ResultStands, "a result that only takes collision away is saved");
        }

        [Test]
        public void AHandMadeMeshOfTheWholeModel_LeavesOnlyWhenEveryPartHasAColliderMadeOrIsNone()
        {
            Model(2);
            Parts(CollisionPlan.Method.Proxy);
            // Named after no part: the whole model's.
            HandMade("Blocks_COL", Ctx.LodGroup.transform);
            RunToEnd(tool.GenerateJob());
            CollectionAssert.AreEqual(new[] { "Blocks_COL" }, tool.ReplacedHandMade);

            // A part named None is done with it too.
            CollisionPlan.Edit(tool.plan, Block(1)).method = CollisionPlan.Method.None;
            RunToEnd(tool.GenerateJob());
            CollectionAssert.AreEqual(new[] { "Blocks_COL" }, tool.ReplacedHandMade);
            Assert.IsFalse(tool.HandMadeReport[0].stays);

            CollisionPlan.Edit(tool.plan, Block(1)).method = CollisionPlan.Method.Keep;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(CollisionReport.Built.Kept, Report[1].built, Report[1].error);
            Assert.IsEmpty(tool.ReplacedHandMade);
            Assert.AreEqual("keeps it", tool.HandMadeReport[0].why);
        }

        [Test]
        public void AHandMadeMeshThatHoldsAnotherNode_Stays_AndSaysWhatItHolds()
        {
            Model(1);
            Parts(CollisionPlan.Method.Proxy);
            var hand = HandMade("Block0_COL", Ctx.LodGroup.transform);
            HandMade("Block0_COL_Hull0", hand.transform);
            RunToEnd(tool.GenerateJob());
            CollectionAssert.AreEqual(new[] { "Block0_COL" }, tool.ReplacedHandMade, "hulls under it are collision too and leave with it");

            HandMade("Socket", hand.transform);
            RunToEnd(tool.GenerateJob());
            Assert.IsEmpty(tool.ReplacedHandMade);
            Assert.IsTrue(tool.HandMadeReport[0].stays);
            Assert.AreEqual("Socket", tool.HandMadeReport[0].holds);
        }

        [Test]
        public void TheViewsDrawEachPieceByTheMethodThatMadeIt()
        {
            Model(2);
            Parts(CollisionPlan.Method.Proxy);
            RunToEnd(tool.GenerateJob());
            CollectionAssert.AreEqual(new[] { CollisionPlan.Method.Proxy, CollisionPlan.Method.Proxy }, tool.ShownMethods);
            // The 3D view is handed one mesh of lines per piece, the same on every repaint, gone with the result.
            var wire = tool.ShownWire(0);
            Assert.AreEqual(MeshTopology.Lines, wire.GetTopology(0));
            Assert.Greater(wire.vertexCount, 0);
            Assert.AreSame(wire, tool.ShownWire(0));

            CollisionPlan.Edit(tool.plan, Block(1)).method = CollisionPlan.Method.Hull;
            RunToEnd(tool.GenerateJob());
            CollectionAssert.AreEquivalent(new[] { CollisionPlan.Method.Proxy, CollisionPlan.Method.Hull }, tool.ShownMethods);
            Assert.IsFalse(wire, "a new result gives up the lines of the one before");

            // The modes that make no parts draw their result as before, with no key.
            SetMode(false);
            RunToEnd(tool.GenerateJob());
            Assert.IsEmpty(tool.ShownMethods);
        }

        // Drawing finds nothing out: the edges come from the job's worker, and the copies lit as surfaces are made when the
        // collision alone is first looked at.
        [TestCase(false)]
        [TestCase(true)]
        public void TheEdgesComeWithTheResult_AndTheSurfacesWhenTheyAreLookedAt(bool convex)
        {
            Model(2);
            SetMode(convex);
            RunToEnd(tool.GenerateJob());
            Assert.IsNotEmpty(Generated);
            var lines = Field<List<Vector3[]>>("resultLines");
            Assert.AreEqual(Generated.Count, lines.Count);
            for (int i = 0; i < lines.Count; i++)
            {
                var points = Generated[i].vertices;
                CollectionAssert.AreEqual(MeshViewport3D.EdgeIndices(Generated[i]).ConvertAll(corner => points[corner]), lines[i]);
            }

            var surfaces = Field<List<Mesh>>("previewMeshes");
            var items = new List<MeshViewport3D.Item>();
            Assert.IsTrue(tool.Get3DContent(items));
            Assert.IsEmpty(surfaces, "the view shows the model with the edges over it");
            typeof(CollisionMeshTool).GetField("previewSource", Private).SetValue(tool, false);
            items.Clear();
            Assert.IsTrue(tool.Get3DContent(items));
            Assert.AreEqual(Generated.Count, surfaces.Count);
            Assert.AreEqual(Generated.Count, items.Count);

            tool.OnDeactivate();
            Assert.IsEmpty(surfaces, "the tab left keeps no copies");
            Assert.AreEqual(Generated.Count, lines.Count, "and finds no edges again when it is back");
        }

        T Field<T>(string name) => (T)typeof(CollisionMeshTool).GetField(name, Private).GetValue(tool);

        // The preview's steps, as the editor's update runs them, until it is of the plan as it stands.
        void PreviewToEnd()
        {
            // The rows were read and the plan is the shown model's: what a pass of drawing does first.
            typeof(CollisionMeshTool).GetField("partRowsStale", Private).SetValue(tool, false);
            typeof(CollisionMeshTool).GetMethod("PlanChanged", Private).Invoke(tool, null);
            tool.PreviewQuiet = 0;
            var clock = Stopwatch.StartNew();
            while (!tool.PreviewCurrent && clock.ElapsedMilliseconds < TimeoutMs)
            {
                tool.PreviewStep();
                if (!tool.PreviewCurrent) Thread.Sleep(1);
            }
            Assert.IsTrue(tool.PreviewCurrent, "The preview was made for the plan");
            Assert.IsFalse(tool.PreviewBusy);
        }

        [Test]
        public void ThePreviewMakesThePlansParts_AndGenerateBuildsNoneOfThemAgain()
        {
            CollisionMeshTool.ForgetBuiltParts();
            Model(2);
            Parts(CollisionPlan.Method.Proxy);
            int built = CollisionMeshTool.PartsBuilt;
            PreviewToEnd();
            Assert.Greater(CollisionMeshTool.PartsBuilt, built, "the preview builds the parts");
            CollectionAssert.AreEqual(new[] { CollisionPlan.Method.Proxy, CollisionPlan.Method.Proxy }, tool.ShownMethods);
            Assert.AreEqual(CollisionReport.Built.Proxy, tool.PreviewOn(Block(0)).built);
            Assert.AreEqual(CollisionReport.Built.Proxy, tool.PreviewOn(Block(1)).built);
            Assert.IsEmpty(Generated, "nothing is kept for the save before Generate");
            Assert.IsNull(tool.MadeOn(Block(0)));

            built = CollisionMeshTool.PartsBuilt;
            int reused = CollisionMeshTool.PartsReused;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(built, CollisionMeshTool.PartsBuilt, "Generate builds nothing the preview built");
            Assert.AreEqual(reused + 2, CollisionMeshTool.PartsReused, "it reads the meshes again and finds both parts as built");
            Assert.AreEqual(2, Generated.Count);
            Assert.IsNull(tool.PreviewOn(Block(0)), "Generate retires the preview snapshot it did not trust");
            PreviewToEnd();
            Assert.AreEqual(tool.PreviewOn(Block(0)).resultTriangles, tool.MadeOn(Block(0)).resultTriangles, "the result is what the preview showed");

            // A mesh edited in place, with no word to the tab: Generate reads it and builds its part of what it is now.
            var edited = Ctx.MeshEntries[0].originalMesh;
            var moved = edited.vertices;
            for (int i = 0; i < moved.Length; i++) moved[i] = Vector3.Scale(moved[i], new Vector3(1, 2, 1));
            edited.vertices = moved;
            built = CollisionMeshTool.PartsBuilt;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(built + 1, CollisionMeshTool.PartsBuilt, "the edited mesh is another part; the other is taken as built");
            edited.vertices = System.Array.ConvertAll(moved, point => Vector3.Scale(point, new Vector3(1, .5f, 1)));
            RunToEnd(tool.GenerateJob());

            // A row changes: its part alone is built again, and the views show the preview while the result is of the plan before.
            CollisionPlan.Edit(tool.plan, Block(1)).method = CollisionPlan.Method.Hull;
            built = CollisionMeshTool.PartsBuilt;
            PreviewToEnd();
            Assert.AreEqual(built + 1, CollisionMeshTool.PartsBuilt);
            CollectionAssert.AreEquivalent(new[] { CollisionPlan.Method.Proxy, CollisionPlan.Method.Hull }, tool.ShownMethods);
            Assert.AreEqual(CollisionReport.Built.Shape, tool.PreviewOn(Block(1)).built);
            Assert.AreEqual(CollisionReport.Built.Proxy, tool.MadeOn(Block(1)).built, "the result stays as it was until Generate");
            Assert.AreEqual(2, Generated.Count);

            // Back to the plan the result was made by: the views show the result again.
            CollisionPlan.Edit(tool.plan, Block(1)).method = CollisionPlan.Method.Inherit;
            built = CollisionMeshTool.PartsBuilt;
            PreviewToEnd();
            Assert.AreEqual(built, CollisionMeshTool.PartsBuilt, "nothing of it is built again");
            CollectionAssert.AreEqual(new[] { CollisionPlan.Method.Proxy, CollisionPlan.Method.Proxy }, tool.ShownMethods);
        }

        [Test]
        public void ThePreviewReadsAMeshOnce_UntilTheMeshChanges()
        {
            Model(2);
            Parts(CollisionPlan.Method.Hull);
            PreviewToEnd();
            Assert.AreEqual(2, tool.PreviewMeshesRead);

            CollisionPlan.Edit(tool.plan, Block(1)).method = CollisionPlan.Method.Proxy;
            PreviewToEnd();
            Assert.AreEqual(2, tool.PreviewMeshesRead, "a change of the plan is no change of a mesh");
            Assert.AreEqual(CollisionReport.Built.Proxy, tool.PreviewOn(Block(1)).built);

            var edited = Ctx.MeshEntries[1].originalMesh;
            edited.vertices = Array.ConvertAll(edited.vertices, point => point * 2);
            edited.RecalculateBounds();
            PreviewToEnd();
            Assert.AreEqual(3, tool.PreviewMeshesRead, "the mesh edited is read again, the other not");

            tool.OnRefresh();
            CollisionPlan.Edit(tool.plan, Block(1)).method = CollisionPlan.Method.Hull;
            PreviewToEnd();
            Assert.AreEqual(5, tool.PreviewMeshesRead, "the window read its model again: so are the meshes, an edit in place may leave no other sign");
        }

        // The preview's key is a number over all the meshes: whatever a mesh's stamp tells apart, the number does.
        // Clear the editor dirty mark around the edit to exercise the unchanged-stamp case on every Unity version.
        static void EditWithoutChangingStamp(Mesh mesh)
        {
            UnityEditor.EditorUtility.ClearDirty(mesh);
            string stamp = LodSourceCache.Stamp(mesh);
            ulong hash = LodSourceCache.StampHash(mesh, 17);
            var bounds = mesh.bounds;
            mesh.vertices = Array.ConvertAll(mesh.vertices, point => Vector3.Scale(point, new Vector3(.5f, 1, 1)));
            mesh.bounds = bounds;
            UnityEditor.EditorUtility.ClearDirty(mesh);
            Assert.AreEqual(stamp, LodSourceCache.Stamp(mesh), "the regression needs an edit invisible to the cheap stamp");
            Assert.AreEqual(hash, LodSourceCache.StampHash(mesh, 17));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RefreshOrReactivationRebuildsAnUnmarkedEditWithoutAPlanChange(bool reactivate)
        {
            CollisionMeshTool.ForgetBuiltParts();
            Model(1);
            Parts(CollisionPlan.Method.Hull);
            PreviewToEnd();
            int built = CollisionMeshTool.PartsBuilt;
            var context = Ctx;
            if (reactivate) tool.OnDeactivate();
            EditWithoutChangingStamp(context.MeshEntries[0].originalMesh);
            if (!reactivate) Assert.IsTrue(tool.PreviewCurrent, "the edit alone is invisible to the current preview key");
            if (reactivate) tool.OnActivate(context, null);
            else tool.OnRefresh();
            Assert.IsFalse(tool.PreviewCurrent);
            Assert.IsNull(tool.PreviewOn(Block(0)), "the old preview is no longer advertised as current");
            PreviewToEnd();
            Assert.AreEqual(2, tool.PreviewMeshesRead);
            Assert.AreEqual(built + 1, CollisionMeshTool.PartsBuilt, "the part uses the new geometry, not just a new key");
        }

        [Test]
        public void GenerateAfterAnUnmarkedEditCannotLeaveTheOldReadForTheNextPreview()
        {
            CollisionMeshTool.ForgetBuiltParts();
            Model(1);
            Parts(CollisionPlan.Method.Hull);
            PreviewToEnd();
            var mesh = Ctx.MeshEntries[0].originalMesh;
            EditWithoutChangingStamp(mesh);
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(1, Generated.Count);
            float width = mesh.vertices.Max(point => point.x) - mesh.vertices.Min(point => point.x);
            Assert.That(Generated[0].bounds.size.x, Is.EqualTo(width).Within(.0001f));
            Assert.IsNull(tool.PreviewOn(Block(0)));
            int built = CollisionMeshTool.PartsBuilt;
            PreviewToEnd();
            Assert.AreEqual(2, tool.PreviewMeshesRead);
            Assert.AreEqual(built, CollisionMeshTool.PartsBuilt, "the fresh read reuses the part Generate just built");
        }

        [Test]
        public void RefreshDuringAReadDiscardsTheOldSnapshot()
        {
            Model(1);
            Parts(CollisionPlan.Method.Hull);
            tool.PreviewQuiet = 0;
            typeof(CollisionMeshTool).GetField("partRowsStale", Private).SetValue(tool, false);
            tool.PreviewStep();
            Assert.IsTrue(tool.PreviewBusy);
            EditWithoutChangingStamp(Ctx.MeshEntries[0].originalMesh);
            tool.OnRefresh();
            Assert.IsFalse(tool.PreviewBusy);
            Assert.IsNull(tool.PreviewOn(Block(0)));
            PreviewToEnd();
            Assert.AreEqual(1, tool.PreviewMeshesRead, "the retired reader never supplies a snapshot");
        }

        [Test]
        public void ACompletedWorkerForAnotherPlanIsNotPublished()
        {
            Model(1);
            Parts(CollisionPlan.Method.Hull);
            tool.PreviewQuiet = 0;
            typeof(CollisionMeshTool).GetField("partRowsStale", Private).SetValue(tool, false);
            var clock = Stopwatch.StartNew();
            while (Field<System.Threading.Tasks.Task>("previewTask") == null && clock.ElapsedMilliseconds < TimeoutMs)
                tool.PreviewStep();
            var pending = Field<System.Threading.Tasks.Task>("previewTask");
            Assert.IsNotNull(pending);
            Assert.IsTrue(SpinWait.SpinUntil(() => pending.IsCompleted, TimeoutMs));
            Assert.IsFalse(pending.IsFaulted, pending.Exception?.ToString());
            CollisionPlan.Edit(tool.plan, Block(0)).method = CollisionPlan.Method.Proxy;
            tool.PreviewStep();
            Assert.IsNull(tool.PreviewOn(Block(0)), "a completed old snapshot must not flash into the rows or the view");
            PreviewToEnd();
            Assert.AreEqual(CollisionReport.Built.Proxy, tool.PreviewOn(Block(0)).built);
        }

        [Test]
        public void CancelledPreviewStaysStoppedUntilRefreshOrAPlanChange()
        {
            Model(1);
            Parts(CollisionPlan.Method.Hull);
            tool.PreviewQuiet = 0;
            typeof(CollisionMeshTool).GetField("partRowsStale", Private).SetValue(tool, false);
            tool.PreviewStep();
            Assert.IsTrue(tool.PreviewBusy);
            ((IUvToolOwnWork)tool).StopOwnWork();
            for (int step = 0; step < 3; step++) tool.PreviewStep();
            Assert.IsFalse(tool.PreviewBusy);
            Assert.IsNull(tool.PreviewOn(Block(0)));
            tool.OnRefresh();
            PreviewToEnd();
            Assert.IsNotNull(tool.PreviewOn(Block(0)));
        }

        [Test]
        public void MeshUndoAndRedoRefreshThePreview()
        {
            Model(1);
            Parts(CollisionPlan.Method.Hull);
            var mesh = Ctx.MeshEntries[0].originalMesh;
            var before = mesh.vertices;
            PreviewToEnd();
            // The hub forwards a mesh Undo to OnRefresh; settings Undo has its separate TakeUndo path.
            UnityEditor.Undo.undoRedoPerformed += tool.OnRefresh;
            UnityEditor.Undo.IncrementCurrentGroup();
            try
            {
                UnityEditor.Undo.RegisterCompleteObjectUndo(mesh, "Collision preview test edit");
                EditWithoutChangingStamp(mesh);
                var after = mesh.vertices;
                tool.OnRefresh();
                PreviewToEnd();
                UnityEditor.Undo.FlushUndoRecordObjects();
                UnityEditor.Undo.PerformUndo();
                CollectionAssert.AreEqual(before, mesh.vertices);
                Assert.IsFalse(tool.PreviewCurrent);
                PreviewToEnd();
                UnityEditor.Undo.PerformRedo();
                CollectionAssert.AreEqual(after, mesh.vertices);
                Assert.IsFalse(tool.PreviewCurrent);
                PreviewToEnd();
                Assert.AreEqual(4, tool.PreviewMeshesRead);
            }
            finally
            {
                UnityEditor.Undo.undoRedoPerformed -= tool.OnRefresh;
                UnityEditor.Undo.ClearUndo(mesh);
            }
        }

        [Test]
        public void OnlyAnImportOfTheModelsOwnMeshesDropsThePreview()
        {
            Model(1);
            Parts(CollisionPlan.Method.Hull);
            string path = "Assets/CollisionPreview_" + Guid.NewGuid().ToString("N") + ".asset";
            try
            {
                UnityEditor.AssetDatabase.CreateAsset(Ctx.MeshEntries[0].originalMesh, path);
                PreviewToEnd();
                ChangeWatch.AfterImports(new[] { "Assets/Another.fbx" }, new string[0]);
                Assert.IsTrue(tool.PreviewCurrent, "another asset's import is not this model's");
                ChangeWatch.AfterImports(new[] { path }, new string[0]);
                Assert.IsFalse(tool.PreviewCurrent);
                tool.OnDeactivate();
                int before = Field<int>("refreshCount");
                ChangeWatch.AfterImports(new[] { path }, new string[0]);
                Assert.AreEqual(before, Field<int>("refreshCount"), "a tab that is left hears no imports");
            }
            finally { UnityEditor.AssetDatabase.DeleteAsset(path); }
        }

        [UnityTest]
        public IEnumerator AssetReimportInvalidatesThePreviewThroughTheProjectEvent()
        {
            Model(1);
            Parts(CollisionPlan.Method.Hull);
            string path = "Assets/CollisionPreview_" + Guid.NewGuid().ToString("N") + ".asset";
            var mesh = Ctx.MeshEntries[0].originalMesh;
            try
            {
                UnityEditor.AssetDatabase.CreateAsset(mesh, path);
                // Deliver the creation's event before the preview used by this regression.
                yield return null;
                PreviewToEnd();
                int before = Field<int>("refreshCount");
                EditWithoutChangingStamp(mesh);
                UnityEditor.EditorUtility.SetDirty(mesh);
                UnityEditor.AssetDatabase.SaveAssetIfDirty(mesh);
                UnityEditor.AssetDatabase.ImportAsset(path, UnityEditor.ImportAssetOptions.ForceUpdate);
                var clock = Stopwatch.StartNew();
                while (Field<int>("refreshCount") == before && clock.ElapsedMilliseconds < TimeoutMs) yield return null;
                Assert.Greater(Field<int>("refreshCount"), before, "the real project event must reach the active tab");
                Assert.IsFalse(tool.PreviewCurrent);
                PreviewToEnd();
                Assert.AreEqual(2, tool.PreviewMeshesRead);
            }
            finally { UnityEditor.AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void AnEditOfAnyMesh_OrItsPlace_IsAnotherModelToThePreview()
        {
            Model(3);
            Parts(CollisionPlan.Method.Hull);
            // A mesh of another level is a part's mesh too, as a LOD.
            Ctx.MeshEntries[2].lodIndex = 1;
            PreviewToEnd();
            Assert.IsTrue(tool.PreviewCurrent, "nothing changed between two looks");

            void Changes(string what, Action change)
            {
                change();
                Assert.IsFalse(tool.PreviewCurrent, what);
                PreviewToEnd();
            }
            var mesh = Ctx.MeshEntries[2].originalMesh;
            Changes("another size", () => mesh.bounds = new Bounds(mesh.bounds.center, mesh.bounds.size * 2));
            Changes("another place of the bounds", () => mesh.bounds = new Bounds(mesh.bounds.center + Vector3.forward, mesh.bounds.size));
            Changes("a triangle less", () => mesh.triangles = mesh.triangles.Take(mesh.triangles.Length - 3).ToArray());
            Changes("marked changed", () => UnityEditor.EditorUtility.SetDirty(mesh));
            Changes("a node moved", () => Ctx.MeshEntries[1].renderer.transform.localPosition += Vector3.up * .001f);
            Changes("two meshes that changed places", () =>
                (Ctx.MeshEntries[0].originalMesh, Ctx.MeshEntries[1].originalMesh) = (Ctx.MeshEntries[1].originalMesh, Ctx.MeshEntries[0].originalMesh));
        }

        [Test]
        public void AGenerationCutShort_LeavesThePartsItHadBuilt()
        {
            ModelWithADenseBlock();
            GenerateUntilAPartIsBuilt();
            Assert.AreEqual(1, CollisionMeshTool.PartsKept, "the first part is kept while the second is being built");

            int reused = CollisionMeshTool.PartsReused;
            RunToEnd(tool.GenerateJob());
            Assert.Greater(CollisionMeshTool.PartsReused, reused, "the next one takes the part that was done");
            Assert.AreEqual(2, Generated.Count);
        }

        // A slider moved on and on cuts every run short: what the earlier ones built goes, as after runs that ended.
        [Test]
        public void GenerationsCutShortInARow_DoNotKeepEveryPartOfEach()
        {
            ModelWithADenseBlock();
            for (int run = 0; run < 8; run++)
            {
                CollisionPlan.Edit(tool.plan, Block(0)).tolerance = .01f + .005f * run;
                GenerateUntilAPartIsBuilt();
            }
            // One more than the runs a part is kept for: the last run's worker may still be on its way out.
            Assert.LessOrEqual(CollisionMeshTool.PartsKept, CollisionPartCache<object>.KeptRuns + 1);
        }

        // Two blocks, the second of far more triangles: it is still being built when the first is done.
        void ModelWithADenseBlock()
        {
            CollisionMeshTool.ForgetBuiltParts();
            Model(2);
            CollisionTestShapes.GridBox(new Vector3(2, 1, 1), 120, out var positions, out var indices);
            var dense = Ctx.MeshEntries[1].originalMesh;
            dense.Clear();
            dense.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            dense.SetVertices(positions);
            dense.SetTriangles(indices, 0);
            Parts(CollisionPlan.Method.Proxy);
        }

        void GenerateUntilAPartIsBuilt()
        {
            int built = CollisionMeshTool.PartsBuilt, kept = CollisionMeshTool.PartsKept;
            var job = tool.GenerateJob();
            Assert.IsTrue(job.Start(pump: false));
            while (job.IsRunning && CollisionMeshTool.PartsKept == kept) job.Advance();
            Assert.Greater(CollisionMeshTool.PartsBuilt, built);
            job.Cancel();
            Pump(job);
            Assert.IsEmpty(Generated, "a generation cancelled leaves no result");
        }

        [Test]
        public void WithoutAPreviewForThePlan_GenerateBuildsTheParts_AndAModelLeftGivesThePreviewUp()
        {
            CollisionMeshTool.ForgetBuiltParts();
            Model(2);
            Parts(CollisionPlan.Method.Hull);
            int built = CollisionMeshTool.PartsBuilt;
            RunToEnd(tool.GenerateJob());
            Assert.Greater(CollisionMeshTool.PartsBuilt, built, "no preview was made: Generate builds");
            Assert.AreEqual(2, Generated.Count);

            PreviewToEnd();
            Assert.IsNotNull(tool.PreviewOn(Block(0)));
            tool.OnRefresh();
            Assert.IsNull(tool.PreviewOn(Block(0)), "a refresh can hide an in-place edit even when the cheap stamp is unchanged");
            Assert.AreEqual(2, Generated.Count);
            int afterGenerate = CollisionMeshTool.PartsBuilt;
            PreviewToEnd();
            Assert.AreEqual(afterGenerate, CollisionMeshTool.PartsBuilt, "unchanged geometry still reuses the built parts");

            var other = Object.Instantiate(Ctx.MeshEntries[0].originalMesh);
            owned.Add(other);
            Ctx.MeshEntries[0].originalMesh = other;
            tool.OnRefresh();
            Assert.IsNull(tool.PreviewOn(Block(0)), "other meshes: what was made for the old ones goes");
            Assert.IsFalse(tool.PreviewBusy);
            Assert.IsEmpty(tool.ShownMethods);
            Assert.IsEmpty(Generated);
        }

        [Test]
        public void OverTheModelsTriangleLimit_AProxyIsLoosened_AndTheResultSaysSo()
        {
            Model(2);
            // The first block's mesh as six blocks in a row: a box each, and one box for them all at one and a half of the tolerance.
            var points = new List<Vector3>();
            var faces = new List<int>();
            for (int i = 0; i < 6; i++)
                CollisionTestShapes.AddBox(points, faces, new Vector3(i * 1.4f, 0, 0), new Vector3(i * 1.4f + 1, 1, 1));
            var mesh = Ctx.MeshEntries[0].originalMesh;
            mesh.Clear();
            mesh.SetVertices(points);
            mesh.SetTriangles(faces, 0);
            Parts(CollisionPlan.Method.Proxy);
            CollisionReport.Node Row() => Report.Find(node => node.mesh.StartsWith("Block0", StringComparison.Ordinal));
            CollisionReport.Node Box() => Report.Find(node => node.mesh.StartsWith("Block1", StringComparison.Ordinal));
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(72, Row().resultTriangles);
            Assert.AreEqual(12, Box().resultTriangles);
            Assert.IsNull(tool.ModelBudget, "no limit, nothing to say");

            tool.plan.maxTriangles = 40;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(12, Row().resultTriangles);
            Assert.AreEqual(40, Row().modelLimit);
            Assert.Greater(Row().raisedTo, Row().tolerance * 1.1f);
            Assert.AreEqual(0, Box().modelLimit);
            Assert.AreEqual(84, tool.ModelBudget.before);
            Assert.AreEqual(24, tool.ModelBudget.after);
            Assert.AreEqual(1, tool.ModelBudget.loosened);
            Assert.IsFalse(tool.ModelBudget.Over);
            foreach (var kept in Generated) Assert.AreEqual(36, kept.triangles.Length, "the mesh kept is the loosened one");

            // Two boxes are 24 triangles whatever the tolerance: the limit is said not to be met.
            tool.plan.maxTriangles = 20;
            RunToEnd(tool.GenerateJob());
            Assert.IsTrue(tool.ModelBudget.Over);
            Assert.AreEqual(24, tool.ModelBudget.after);
        }

        [Test]
        public void AHandMadeMeshThatHoldsAnotherPartsCollision_Stays()
        {
            Model(2);
            Parts(CollisionPlan.Method.Proxy);
            CollisionPlan.Edit(tool.plan, Block(1)).method = CollisionPlan.Method.Keep;
            // The second block keeps its collision mesh, which stands under the first one's: taking the first out would take it too.
            var hand = HandMade("Block0_COL", Ctx.LodGroup.transform);
            HandMade("Block1_COL", hand.transform);
            RunToEnd(tool.GenerateJob());
            Assert.IsEmpty(tool.ReplacedHandMade);
            Assert.AreEqual(1, tool.HandMadeReport.Count);
            var words = tool.HandMadeReport[0];
            Assert.AreEqual("Block0_COL", words.name);
            Assert.IsTrue(words.stays);
            Assert.AreEqual("Block1_COL", words.holds);
            Assert.IsTrue(words.holdsCollision);
        }

        [Test]
        public void AHandMadeMeshOfAPartLeftOutOfTheGeneration_Stays()
        {
            Model(2);
            Parts(CollisionPlan.Method.Proxy);
            Ctx.MeshEntries[1].include = false;
            // The left-out block's own: nothing is made in its place, and it is not the whole model's.
            HandMade("Block1_COL", Ctx.LodGroup.transform);
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(1, Generated.Count);
            Assert.IsEmpty(tool.ReplacedHandMade);
            Assert.IsEmpty(tool.HandMadeReport, "no part it is of was made: there is nothing to say");

            // The whole model's: the block that was made is not all it is the collision of.
            HandMade("Blocks_COL", Ctx.LodGroup.transform);
            RunToEnd(tool.GenerateJob());
            Assert.IsEmpty(tool.ReplacedHandMade);
            Assert.AreEqual(1, tool.HandMadeReport.Count);
            Assert.AreEqual("Blocks_COL", tool.HandMadeReport[0].name);
            Assert.IsTrue(tool.HandMadeReport[0].stays);
            Assert.AreEqual("is left out of the generation", tool.HandMadeReport[0].why);
            StringAssert.Contains("Block1", tool.HandMadeReport[0].part);
        }

        [Test]
        public void AHandMadeMeshOfAMeshWithAnElementNamedNone_Leaves()
        {
            ModelOfElements();
            Parts(CollisionPlan.Method.Proxy);
            HandMade("Block0_COL", Ctx.LodGroup.transform);
            RunToEnd(tool.GenerateJob());
            CollectionAssert.AreEqual(new[] { "Block0_COL" }, tool.ReplacedHandMade);

            // A piece of the mesh named None: it has no collision, so the mesh is done with its hand-made one.
            CollisionPlan.Edit(tool.plan, CollisionPlan.Element(Block(0), 1)).method = CollisionPlan.Method.None;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(1, Generated.Count);
            CollectionAssert.AreEqual(new[] { "Block0_COL" }, tool.ReplacedHandMade);
            Assert.IsFalse(tool.HandMadeReport[0].stays);


            // Every element a part of its own, each made: the mesh is replaced.
            CollisionPlan.Reset(tool.plan, CollisionPlan.Element(Block(0), 1));
            var model = CollisionPlan.Edit(tool.plan, "");
            model.method = CollisionPlan.Method.Hull;
            model.elements = 2;
            RunToEnd(tool.GenerateJob());
            Assert.AreEqual(CollisionReport.Built.Apart, tool.MadeOn(Block(0)).built);
            CollectionAssert.AreEqual(new[] { "Block0_COL" }, tool.ReplacedHandMade);
        }

        [Test]
        public void AResultThatOnlyTakesCollisionAway_CanBeSaved()
        {
            Model(1);
            Parts(CollisionPlan.Method.None);
            Assert.IsFalse(tool.ResultStands, "nothing was generated yet");
            RunToEnd(tool.GenerateJob());
            Assert.IsEmpty(Generated);
            Assert.AreEqual(1, tool.ClearedSources);
            Assert.IsTrue(tool.ResultStands, "what was saved for the part goes with the save, though no mesh was made");
        }

        [Test]
        public void KeepWithNoHandMadeMesh_IsNotBuilt_AndSaysWhy()
        {
            Model(1);
            Parts(CollisionPlan.Method.Keep);
            Assert.IsNotNull(tool.GenerateJob());
            RunToEnd(tool.GenerateJob());
            Assert.IsEmpty(Generated);
            Assert.AreEqual(CollisionReport.Built.Failed, Report[0].built);
            StringAssert.Contains("no collision mesh for this part", Report[0].error);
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
            Assert.IsFalse(tool.ResultStands, "no save while a generation is in flight");
        }
    }
}
