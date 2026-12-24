using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// What LOD Setup's Show on Model draws and puts on the model: the edges of the level the canvas shows, not of all at once,
    /// and coloured copies that are never taken for the model's own meshes.
    /// </summary>
    public sealed class PrefabBuilderPreviewTests
    {
        readonly List<Object> made = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var one in made)
                if (one != null) Object.DestroyImmediate(one);
            made.Clear();
        }

        MeshEntry Entry(int lod, Vector3 corner)
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, corner }, triangles = new[] { 0, 1, 2 } };
            var owner = new GameObject($"Prop_LOD{lod}");
            made.Add(mesh);
            made.Add(owner);
            var filter = owner.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            return new MeshEntry { lodIndex = lod, originalMesh = mesh, meshFilter = filter, renderer = owner.AddComponent<MeshRenderer>() };
        }

        // A LODGroup of one level, as a context reads it.
        LODGroup Group(out MeshFilter filter)
        {
            var root = new GameObject("Prop");
            made.Add(root);
            var entry = Entry(0, Vector3.up);
            filter = entry.meshFilter;
            filter.sharedMesh.normals = new[] { Vector3.back, Vector3.back, Vector3.back };
            filter.transform.SetParent(root.transform, false);
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, new[] { entry.renderer }) });
            return group;
        }

        static object Call(PrefabBuilderTool tool, string method, params object[] arguments) =>
            typeof(PrefabBuilderTool).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tool, arguments);

        static void Show(PrefabBuilderTool tool, string mode) =>
            Call(tool, "SetPreview", System.Enum.Parse(typeof(PrefabBuilderTool).GetNestedType("PreviewMode", BindingFlags.NonPublic), mode));

        static string Shown(PrefabBuilderTool tool) =>
            typeof(PrefabBuilderTool).GetField("previewMode", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tool).ToString();

        [Test]
        public void WhoeverReadsTheModelAgainFindsItsOwnMeshes()
        {
            var group = Group(out var filter);
            var mesh = filter.sharedMesh;
            var authored = new Material(Shader.Find("Hidden/Internal-Colored"));
            made.Add(authored);
            filter.GetComponent<MeshRenderer>().sharedMaterial = authored;
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            var tool = new PrefabBuilderTool();
            tool.OnActivate(ctx, null);
            try
            {
                Show(tool, "Normals");
                Assert.AreNotSame(mesh, filter.sharedMesh);
                Assert.AreSame(authored, PreviewMaterials.Original(filter.GetComponent<MeshRenderer>())[0], "Under the preview's material stands the model's.");

                // As the window does before an Undo or another tool has the context read again.
                PreviewMeshSwaps.RestoreAll(false);
                ctx.Refresh(group);

                Assert.AreSame(mesh, ctx.MeshEntries[0].originalMesh, "A copy of the preview would be destroyed with it, and the model be left without meshes.");
                Assert.AreSame(mesh, ctx.MeshEntries[0].fbxMesh);
                Assert.AreEqual("None", Shown(tool), "The popup says what the model shows.");
            }
            finally { tool.OnDeactivate(); }
        }

        [Test]
        public void AnEditOfTheLevelsKeepsThePreviewOverTheModelsOwnMeshes()
        {
            var group = Group(out var filter);
            var mesh = filter.sharedMesh;
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            var tool = new PrefabBuilderTool();
            tool.OnActivate(ctx, null);
            try
            {
                Show(tool, "Normals");
                Call(tool, "AddLodLevel");

                Assert.AreEqual(2, group.lodCount);
                Assert.AreSame(mesh, ctx.MeshEntries[0].originalMesh);
                Assert.AreEqual("Normals", Shown(tool));
                Assert.AreNotSame(mesh, filter.sharedMesh, "The model shows the mode it showed before.");
            }
            finally { tool.OnDeactivate(); }
            Assert.AreSame(mesh, filter.sharedMesh);
        }

        // A LODGroup of two levels, as a context reads it: LOD1 is the reduction of LOD0 somebody made by hand.
        LODGroup TwoLevels(out MeshFilter lod0, out MeshFilter lod1)
        {
            var root = new GameObject("Barrier");
            made.Add(root);
            var filters = new MeshFilter[2];
            for (int lod = 0; lod < filters.Length; lod++)
            {
                var level = new GameObject("Barrier_LOD" + lod);
                level.transform.SetParent(root.transform, false);
                var mesh = LodCoreGenerateTests.ToMesh(LodTestShapes.Barrier());
                mesh.name = level.name;
                made.Add(mesh);
                filters[lod] = level.AddComponent<MeshFilter>();
                filters[lod].sharedMesh = mesh;
                level.AddComponent<MeshRenderer>();
            }
            (lod0, lod1) = (filters[0], filters[1]);
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, new[] { lod0.GetComponent<Renderer>() }), new LOD(.1f, new[] { lod1.GetComponent<Renderer>() }) });
            return group;
        }

        [Test]
        public void ALevelMadeAgainUnderThePreviewTakesTheModelsColoursAndStays()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var group = TwoLevels(out var lod0, out var lod1);
            var source = lod0.sharedMesh;
            var before = lod1.sharedMesh;
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            var tool = new PrefabBuilderTool();
            tool.OnActivate(ctx, null);
            try
            {
                Show(tool, "Normals");
                var job = Remake(tool);
                Assert.AreEqual("None", Shown(tool));
                // Another one chosen while the level is made.
                Show(tool, "Tangents");
                RunToEnd(job);

                Assert.AreEqual("Tangents", Shown(tool), "The mode chosen last.");
                Show(tool, "None");
                var remade = lod1.sharedMesh;
                made.Add(remade);
                Assert.AreNotSame(before, remade, "The mesh from before does not come back with the materials.");
                Assert.AreEqual("Barrier_LOD1", remade.name);
                Assert.IsEmpty(remade.colors32, "The colours of the preview are not the model's.");
                Assert.AreSame(source, lod0.sharedMesh);
            }
            finally { tool.OnDeactivate(); }
        }

        static UiJob Remake(PrefabBuilderTool tool)
        {
            Call(tool, "RegenerateLod", 1);
            var job = (UiJob)typeof(PrefabBuilderTool).GetField("job", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tool);
            Assert.IsNotNull(job);
            return job;
        }

        static void RunToEnd(UiJob job) => Assert.IsTrue(SpinWait.SpinUntil(() => { job.Advance(); return !job.IsRunning; }, 60000));

        static void RemakeCancelled(PrefabBuilderTool tool)
        {
            var job = Remake(tool);
            job.Cancel();
            RunToEnd(job);
        }

        [Test]
        public void ARemakeThatIsCancelledGivesBackWhatWasShown()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var ctx = new UvToolContext();
            ctx.Refresh(TwoLevels(out _, out _));
            var tool = new PrefabBuilderTool();
            tool.OnActivate(ctx, null);
            try
            {
                Show(tool, "Normals");
                RemakeCancelled(tool);
                Assert.AreEqual("Normals", Shown(tool));

                Show(tool, "None");
                int version = ctx.PreviewCacheVersion;
                RemakeCancelled(tool);
                Assert.AreEqual("None", Shown(tool), "What was turned off stays off.");
                Assert.AreNotEqual(version, ctx.PreviewCacheVersion, "The window puts back what the canvas shows on the model.");
            }
            finally { tool.OnDeactivate(); }
        }

        [Test]
        public void NormalizeUnderThePreviewPutsThePlacementIntoTheModelsMeshes()
        {
            var group = Group(out var filter);
            filter.transform.localScale = Vector3.one * 2;
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            var tool = new PrefabBuilderTool();
            tool.OnActivate(ctx, null);
            try
            {
                Show(tool, "Normals");
                Call(tool, "NormalizeHierarchy");

                Assert.AreEqual("Normals", Shown(tool));
                Assert.AreEqual(Vector3.one, filter.transform.localScale);
                Show(tool, "None");
                made.Add(filter.sharedMesh);
                CollectionAssert.AreEqual(new[] { Vector3.zero, Vector3.right * 2, Vector3.up * 2 }, filter.sharedMesh.vertices,
                    "The part keeps its size: its mesh has taken the scale the object lost.");
                Assert.IsEmpty(filter.sharedMesh.colors32);
            }
            finally { tool.OnDeactivate(); }
        }

        // The background search to its end, as the editor's updates run it.
        static void Finish(PrefabBuilderPreview preview)
        {
            var work = (PreviewWorkTicks.ITick)typeof(PrefabBuilderPreview).GetField("analysis", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(preview);
            Assert.IsTrue(SpinWait.SpinUntil(() =>
            {
                if (work.Ready) work.Tick(long.MaxValue);
                return !preview.Analysing;
            }, 10000));
        }

        [Test]
        public void TheModelShowsItsProblemsWhenEveryMeshIsDone()
        {
            var ctx = new UvToolContext();
            ctx.MeshEntries.Add(Entry(0, Vector3.up));
            ctx.MeshEntries.Add(Entry(1, Vector3.right)); // a face without area
            var filters = ctx.MeshEntries.ConvertAll(e => e.meshFilter);
            var meshes = filters.ConvertAll(f => f.sharedMesh);
            int told = 0;
            using var preview = new PrefabBuilderPreview { Analysed = () => told++ };

            preview.StartProblems(ctx, 0, 0);
            Assert.IsTrue(preview.Analysing);
            Assert.IsNull(preview.Problems, "Nothing is said of a mesh nobody looked at yet.");
            CollectionAssert.AreEqual(meshes, filters.ConvertAll(f => f.sharedMesh));

            Finish(preview);
            Assert.GreaterOrEqual(told, 1);
            Assert.AreEqual(1, preview.Problems.Count);
            Assert.AreEqual(1, preview.Problems[0].DegenerateTris);
            for (int i = 0; i < filters.Count; i++) Assert.AreNotSame(meshes[i], filters[i].sharedMesh);

            preview.StartEdges(ctx);
            Assert.IsNull(preview.Problems);
            CollectionAssert.AreEqual(meshes, filters.ConvertAll(f => f.sharedMesh), "Another mode takes the colours off at once.");
            Finish(preview);
            Assert.AreEqual(2, preview.EdgeReports.Count);
            Assert.AreEqual(3, preview.EdgeReports[0].report.borderEdges);
            Assert.IsTrue(preview.HasEdgeOverlays);
        }

        [Test]
        public void ARunThatIsStoppedShowsNothing()
        {
            var ctx = new UvToolContext();
            ctx.MeshEntries.Add(Entry(0, Vector3.up));
            var filter = ctx.MeshEntries[0].meshFilter;
            var mesh = filter.sharedMesh;
            using var preview = new PrefabBuilderPreview();
            var work = (PreviewWorkTicks.ITick)typeof(PrefabBuilderPreview).GetField("analysis", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(preview);

            preview.StartProblems(ctx, 0, 0);
            work.Tick(long.MaxValue); // read, and on its worker
            PreviewMeshSwaps.RestoreAll(false);
            Assert.IsFalse(preview.Analysing, "The model is read again: a run on the old meshes ends.");
            Assert.IsTrue(SpinWait.SpinUntil(() =>
            {
                if (work.Ready) work.Tick(long.MaxValue);
                return !work.Running;
            }, 10000));

            Assert.IsNull(preview.Problems);
            Assert.AreSame(mesh, filter.sharedMesh);
        }

        [Test]
        public void MeshesChangedDuringTheRunAreLookedAtAgain()
        {
            var ctx = new UvToolContext();
            ctx.MeshEntries.Add(Entry(0, Vector3.up));
            using var preview = new PrefabBuilderPreview();
            var work = (PreviewWorkTicks.ITick)typeof(PrefabBuilderPreview).GetField("analysis", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(preview);

            preview.StartEdges(ctx);
            work.Tick(long.MaxValue);
            ctx.MeshEntries.Add(Entry(1, Vector3.up * 5));
            ctx.ClearAllCaches();
            Finish(preview);

            Assert.AreEqual(2, preview.EdgeReports.Count, "What was found belongs to the meshes the model has now.");
        }

        [Test]
        public void AnEdgeIsDrawnAndCountedFromOneSearch()
        {
            // A square of two faces, the diagonal split with another UV on each side.
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.right, new Vector3(1, 1), Vector3.up };
            var uv = new[] { Vector2.zero, Vector2.right, Vector2.up, Vector2.one, Vector2.one, Vector2.one };

            var (report, segments) = PrefabBuilderPreview.FindEdges(positions, uv, new[] { 0, 1, 2, 3, 4, 5 });

            Assert.AreEqual(5, report.totalEdges);
            Assert.AreEqual(4, report.borderEdges);
            Assert.AreEqual(1, report.uvSeamEdges);
            Assert.AreEqual(5, segments.Count);
            var seam = segments.Find(s => (s.flags & EdgeAnalyzer.EdgeFlag.UvSeam) != 0);
            CollectionAssert.AreEquivalent(new[] { Vector3.right, Vector3.up }, new[] { seam.a, seam.b });
        }

        [Test]
        public void AVertexTakesTheColourOfItsWorstProblem()
        {
            var positions = new[]
            {
                Vector3.zero, Vector3.right * 10, Vector3.up * 10,                                      // a face with nothing wrong
                Vector3.right * 20, new Vector3(20.1f, 0), new Vector3(20, .1f),                        // tiny, its edges short
                Vector3.right * 30, Vector3.right * 40, Vector3.right * 50,                             // no area
                Vector3.up * 50,                                                                        // no face
            };
            var unused = new bool[positions.Length];
            unused[9] = true;

            var (found, colors) = PrefabBuilderPreview.FindProblems(positions, new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 }, unused,
                new HashSet<int> { 0, 3, 6 }, .01, .01);
            Assert.AreEqual(1, found.DegenerateTris);
            Assert.AreEqual(1, found.SmallFaces, "The face without area is counted once, as that.");
            Assert.AreEqual(0, found.ShortEdges);
            Assert.AreEqual(3, found.FalseSeamVerts);
            Assert.AreEqual(1, found.UnusedVerts);
            Assert.AreNotEqual(colors[1], colors[0], "a false seam on a sound face");
            Assert.AreEqual(PrefabBuilderPalette.SmallFace, colors[3], "a tiny face over a false seam");
            Assert.AreEqual(colors[7], colors[6], "a face without area over a false seam");
            Assert.AreEqual(colors[1], colors[9], "an unused vertex has a dot, no colour");

            (found, colors) = PrefabBuilderPreview.FindProblems(positions, new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 }, unused, null, .01, .12);
            Assert.AreEqual(2, found.ShortEdges);
            Assert.AreEqual(PrefabBuilderPalette.ShortEdge, colors[3]);
        }

        [Test]
        public void TheEdgesAreThoseOfTheLevelTheCanvasShows()
        {
            var ctx = new UvToolContext();
            ctx.MeshEntries.Add(Entry(0, Vector3.up));
            ctx.MeshEntries.Add(Entry(1, Vector3.up * 5));
            using var preview = new PrefabBuilderPreview();
            using var view = new MeshViewport3D();
            preview.BuildEdgeOverlays(ctx);
            var drawn = (List<(Mesh mesh, Matrix4x4 matrix)>)typeof(PrefabBuilderPreview)
                .GetField("edgeBuffers", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(preview);

            preview.DrawEdgeWireframe(view);
            Assert.AreEqual(1, drawn.Count);
            CollectionAssert.Contains(drawn[0].mesh.vertices, Vector3.up);

            ctx.PreviewLod = 1;
            var first = drawn[0].mesh;
            preview.DrawEdgeWireframe(view);
            Assert.AreEqual(1, drawn.Count, "LOD1 alone, not over LOD0");
            CollectionAssert.Contains(drawn[0].mesh.vertices, Vector3.up * 5);
            Assert.IsTrue(first == null, "the other level's lines are released");

            var second = drawn[0].mesh;
            preview.DrawEdgeWireframe(view);
            Assert.AreSame(second, drawn[0].mesh, "made once for a level");
        }
    }
}
