using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// <see cref="LodPipelineOps.Generate"/> with the LOD core on the reference barrier in a
    /// LODGroup: the levels are named and grouped as before, LOD1 is a third of the source
    /// or lighter, each level reports its error and what holds it, the channels the level
    /// copies come from its source vertices, and a cancelled run leaves no mesh behind.
    /// </summary>
    public sealed class LodCoreGenerateTests
    {
        GameObject root;
        readonly List<Mesh> owned = new List<Mesh>();

        [SetUp]
        public void SetUp()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            root = new GameObject("Barrier");
        }

        [TearDown]
        public void TearDown()
        {
            if (root) Object.DestroyImmediate(root);
            foreach (var mesh in owned) if (mesh) Object.DestroyImmediate(mesh);
            owned.Clear();
        }

        UvToolContext CreateBarrier()
        {
            var child = new GameObject("Barrier_LOD0");
            child.transform.SetParent(root.transform, false);
            var mesh = ToMesh(LodTestShapes.Barrier());
            mesh.name = "Barrier";
            owned.Add(mesh);
            child.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = child.AddComponent<MeshRenderer>();
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, new Renderer[] { renderer }) });
            group.RecalculateBounds();
            var context = new UvToolContext();
            context.Refresh(group);
            return context;
        }

        static LodPipelineOps.Options CoreOptions(int count)
        {
            var ratios = new float[count];
            for (int i = 0; i < count; i++) ratios[i] = Mathf.Pow(1f / 3, i + 1);
            return new LodPipelineOps.Options { count = count, ratios = ratios, core = LodPipelineOps.CoreOptions.Default };
        }

        [Test]
        public void BarrierChainIsNamedGroupedAndLight()
        {
            var context = CreateBarrier();
            int source = LodMeshData.TriangleCount(context.MeshEntries[0].originalMesh);

            var result = LodPipelineOps.Generate(context, 1, CoreOptions(2));
            foreach (var go in result.generatedObjects) owned.Add(go.GetComponent<MeshFilter>().sharedMesh);

            Assert.That(result.ok, Is.True, result.error);
            Assert.That(result.perLod, Has.Count.EqualTo(2));
            var lods = context.LodGroup.GetLODs();
            Assert.That(lods, Has.Length.EqualTo(3));
            for (int i = 1; i < lods.Length; i++)
            {
                Assert.That(lods[i].screenRelativeTransitionHeight, Is.LessThan(lods[i - 1].screenRelativeTransitionHeight));
                var mesh = lods[i].renderers[0].GetComponent<MeshFilter>().sharedMesh;
                Assert.That(mesh.name, Is.EqualTo("Barrier_LOD" + i));
                Assert.That(mesh.uv2, Has.Length.EqualTo(mesh.vertexCount), "the shared lightmap UVs are copied");
                Assert.That(mesh.normals, Has.Length.EqualTo(mesh.vertexCount));
            }
            var lod1 = result.perLod[0];
            Assert.That(lod1.simplifiedTris, Is.LessThanOrEqualTo(Mathf.CeilToInt(source / 3f)), "1564 → 1492 before the core");
            Assert.That(lod1.core, Is.Not.Null);
            Assert.That(lod1.core.error, Is.LessThanOrEqualTo(lod1.core.tolerance * 2.1f));
            Assert.That(lod1.reductionNote, Does.Contain("error"));
            Assert.That(result.perLod[1].simplifiedTris, Is.LessThanOrEqualTo(lod1.simplifiedTris));
        }

        [Test]
        public void ErrorFollowsTheGroupSizeInTheMeshUnits()
        {
            var context = CreateBarrier();
            root.transform.localScale = Vector3.one * 2;
            float size = LodPipelineOps.CoreObjectSize(context.LodGroup, context.MeshEntries[0].renderer);
            Assert.That(size, Is.EqualTo(context.LodGroup.size).Within(1e-4f), "group and renderer scaled alike: the mesh's own units");
            context.MeshEntries[0].renderer.transform.localScale = Vector3.one * .5f;
            size = LodPipelineOps.CoreObjectSize(context.LodGroup, context.MeshEntries[0].renderer);
            Assert.That(size, Is.EqualTo(context.LodGroup.size * 2).Within(1e-4f), "a renderer scaled down sees the group twice as large");
        }

        [Test]
        public void CancelledRunLeavesNoMeshAndTheGroupAsItWas()
        {
            var context = CreateBarrier();
            var before = context.LodGroup.GetLODs();
            var created = new List<Mesh>();
            bool CancelAfterFirstMesh()
            {
                foreach (var mesh in context.GeneratedLodMeshes.Values) if (!created.Contains(mesh)) created.Add(mesh);
                return created.Count >= 1;
            }

            var result = LodPipelineOps.Generate(context, 1, CoreOptions(2), cancelled: CancelAfterFirstMesh);

            Assert.That(result.ok, Is.False);
            Assert.That(result.cancelled, Is.True);
            Assert.That(created, Is.Not.Empty);
            foreach (var mesh in created) Assert.That(mesh == null, Is.True, "a cancelled level's mesh is destroyed");
            Assert.That(context.LodGroup.GetLODs(), Has.Length.EqualTo(before.Length));
            Assert.That(root.transform.childCount, Is.EqualTo(1));
        }

        [Test]
        public void TabGeneratesWithTheCoreByDefaultAndReportsEachLevel()
        {
            var context = CreateBarrier();
            var tool = new LodGenerationTool();
            tool.OnActivate(context, null);
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            Assert.That(RunToEnd(tool.GenerateJob(1)), Is.EqualTo(UiJobOutcome.Done));
            foreach (var go in context.GeneratedLodObjects) owned.Add(go.GetComponent<MeshFilter>().sharedMesh);

            Assert.That(typeof(LodGenerationTool).GetField("lastGenerationError", flags).GetValue(tool), Is.Null);
            var results = (System.Collections.IList)typeof(LodGenerationTool).GetField("lastResults", flags).GetValue(tool);
            Assert.That(results, Has.Count.EqualTo(2));
            foreach (var result in results)
            {
                var level = (LodLevel)result.GetType().GetField("core").GetValue(result);
                Assert.That(level, Is.Not.Null, "the core made the level");
                Assert.That(LodGenerationTool.CoreState(level), Is.Not.EqualTo(UiState.Error));
            }
        }

        [Test]
        public void InvalidCoreSettingsAreRefused()
        {
            var context = CreateBarrier();
            var options = CoreOptions(1);
            options.core.shapeAngle = 0;
            var result = LodPipelineOps.Generate(context, 1, options);
            Assert.That(result.ok, Is.False);
            Assert.That(result.error, Does.Contain("core"));
        }

        /// <summary>Runs a job here, frame by frame, to its end (no editor update pumps it in a test).</summary>
        internal static UiJobOutcome RunToEnd(UiJob job, System.Func<bool> cancelWhen = null)
        {
            var outcome = (UiJobOutcome)(-1);
            job.Then((ended, error) => outcome = ended);
            Assert.That(job.Start(pump: false), Is.True, UiJob.BusyReason);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (job.IsRunning)
            {
                if (cancelWhen?.Invoke() == true) job.Cancel();
                job.Advance();
                System.Threading.Thread.Sleep(1);
                Assert.That(clock.Elapsed.TotalSeconds, Is.LessThan(120), "the job ends");
            }
            return outcome;
        }

        [Test]
        public void ACancelledJobLeavesTheGroupAsItWasAndNoMesh()
        {
            var context = CreateBarrier();
            var before = context.LodGroup.GetLODs();
            var meshesBefore = Resources.FindObjectsOfTypeAll<Mesh>().Length;
            LodPipelineOps.Result result = null;
            var job = LodPipelineOps.Job(context, 1, CoreOptions(2), true, (outcome, made, error) => result = made, out string reason);
            Assert.That(job, Is.Not.Null, reason);
            // Cancelled while the levels are made on the worker: nothing is written.
            var outcomeSeen = RunToEnd(job, () => UvProgress.Current.phase == "Reducing");
            Assert.That(outcomeSeen, Is.EqualTo(UiJobOutcome.Cancelled));
            Assert.That(result, Is.Null);
            Assert.That(context.GeneratedLodObjects, Is.Empty);
            Assert.That(context.GeneratedLodMeshes, Is.Empty);
            Assert.That(context.LodGroup.GetLODs(), Has.Length.EqualTo(before.Length));
            Assert.That(root.transform.childCount, Is.EqualTo(1));
            Assert.That(Resources.FindObjectsOfTypeAll<Mesh>().Length, Is.EqualTo(meshesBefore), "no mesh made before the last stage");
        }

        [Test]
        public void AJobRefusesAGroupThatChangedWhileItsLevelsWereMade()
        {
            var context = CreateBarrier();
            var job = LodPipelineOps.Job(context, 1, CoreOptions(2), true, null, out string reason);
            Assert.That(job, Is.Not.Null, reason);
            var lods = context.LodGroup.GetLODs();
            bool changed = false;
            // A failed job reports its error in the log.
            LogAssert.Expect(LogType.Error, new Regex("The LODGroup changed while its levels were made"));
            var outcome = RunToEnd(job, () =>
            {
                if (changed || UvProgress.Current.phase != "Reducing") return false;
                // Another transition height: the levels' errors were set for the old one.
                lods[0].screenRelativeTransitionHeight = .2f;
                context.LodGroup.SetLODs(lods);
                changed = true;
                return false;
            });
            Assert.That(outcome, Is.EqualTo(UiJobOutcome.Failed));
            Assert.That(context.GeneratedLodObjects, Is.Empty);
            Assert.That(root.transform.childCount, Is.EqualTo(1));
        }

        // The mesh on the object that holds the LODGroup, no child node: an FBX's only node, imported
        // as the root and named after the file ("SM_Barrier"), its mesh after the node ("Barrier").
        UvToolContext CreateBarrierOnTheGroupObject()
        {
            root.name = "SM_Barrier";
            var mesh = ToMesh(LodTestShapes.Barrier());
            mesh.name = "Barrier";
            owned.Add(mesh);
            root.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = root.AddComponent<MeshRenderer>();
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, new Renderer[] { renderer }) });
            group.RecalculateBounds();
            var context = new UvToolContext();
            context.Refresh(group);
            return context;
        }

        [Test]
        public void TheObjectHoldingTheGroupKeepsItsNameAndNamesItsLevels()
        {
            var context = CreateBarrierOnTheGroupObject();
            root.transform.position = new Vector3(3, 0, 1);
            root.transform.rotation = Quaternion.Euler(0, 30, 0);

            var result = LodPipelineOps.Generate(context, 1, CoreOptions(2));
            foreach (var go in result.generatedObjects) owned.Add(go.GetComponent<MeshFilter>().sharedMesh);

            Assert.That(result.ok, Is.True, result.error);
            Assert.That(root.name, Is.EqualTo("SM_Barrier"), "the model is not renamed as one of its levels");
            var lods = context.LodGroup.GetLODs();
            Assert.That(lods, Has.Length.EqualTo(3));
            Assert.That(lods[0].renderers[0].gameObject, Is.SameAs(root));
            for (int i = 1; i < lods.Length; i++)
            {
                var level = lods[i].renderers[0];
                Assert.That(level.name, Is.EqualTo("SM_Barrier_LOD" + i), "a level shares the group's name key");
                Assert.That(MeshNaming.GroupKey(level.name), Is.EqualTo(MeshNaming.GroupKey(root.name)));
                Assert.That(level.GetComponent<MeshFilter>().sharedMesh.name, Is.EqualTo("Barrier_LOD" + i), "the mesh keeps its mesh's name for the FBX");
                Assert.That(level.transform.parent, Is.SameAs(root.transform));
                Assert.That(level.transform.localPosition, Is.EqualTo(Vector3.zero), "the level stands where the root's mesh stands");
                Assert.That(Quaternion.Angle(level.transform.localRotation, Quaternion.identity), Is.LessThan(1e-3f));
            }
            Assert.That(result.perLod[0].meshName, Is.EqualTo("Barrier_LOD1"));
            foreach (var entry in context.MeshEntries)
                Assert.That(entry.meshGroupKey, Is.EqualTo("SM_Barrier"), $"'{entry.renderer.name}' pairs with its LOD0 by the key");
        }

        [Test]
        public void ALevelOfTheObjectHoldingTheGroupIsMadeAgainFromIt()
        {
            var context = CreateBarrierOnTheGroupObject();
            var result = LodPipelineOps.Generate(context, 1, CoreOptions(2));
            foreach (var go in result.generatedObjects) owned.Add(go.GetComponent<MeshFilter>().sharedMesh);
            Assert.That(result.ok, Is.True, result.error);

            var job = LodPipelineOps.RegenerateLevelJob(context.LodGroup, 2, .1f, LodPipelineOps.CoreOptions.Default, null, out string error);
            Assert.That(error, Is.Null, "LOD2 finds its LOD0 by the group object's name");
            Assert.That(job, Is.Not.Null);
            Assert.That(RunToEnd(job), Is.EqualTo(UiJobOutcome.Done));
            var mesh = context.LodGroup.GetLODs()[2].renderers[0].GetComponent<MeshFilter>().sharedMesh;
            owned.Add(mesh);
            Assert.That(mesh.name, Is.EqualTo("Barrier_LOD2"));
        }

        // LOD1 of the barrier with a mesh in no file, as a run or the user leaves it.
        MeshFilter AddLevel(UvToolContext context)
        {
            var level = new GameObject("Barrier_LOD1");
            level.transform.SetParent(root.transform, false);
            var mesh = ToMesh(LodTestShapes.Barrier());
            mesh.name = level.name;
            owned.Add(mesh);
            var filter = level.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            var group = context.LodGroup;
            group.SetLODs(new[] { group.GetLODs()[0], new LOD(.1f, new Renderer[] { level.AddComponent<MeshRenderer>() }) });
            context.Refresh(group);
            return filter;
        }

        Mesh Remake(UvToolContext context, MeshFilter filter)
        {
            Undo.IncrementCurrentGroup();
            var job = LodPipelineOps.RegenerateLevelJob(context.LodGroup, 1, .5f, LodPipelineOps.CoreOptions.Default, null, out string error, context);
            Assert.That(job, Is.Not.Null, error);
            Assert.That(RunToEnd(job), Is.EqualTo(UiJobOutcome.Done));
            owned.Add(filter.sharedMesh);
            return filter.sharedMesh;
        }

        [Test]
        public void AGeneratedLevelMadeAgainLeavesNoMeshBehind()
        {
            var context = CreateBarrier();
            var filter = AddLevel(context);
            var generated = filter.sharedMesh;
            context.GeneratedLodObjects.Add(filter.gameObject);
            context.GeneratedLodMeshes.Add(filter.gameObject, generated);

            var first = Remake(context, filter);
            Assert.That(generated == null, Is.True, "the mesh the run made goes with the level it was of");
            Assert.That(context.GeneratedLodMeshes[filter.gameObject], Is.SameAs(first));
            var second = Remake(context, filter);
            Assert.That(first == null, Is.True);
            Assert.That(second != first, Is.True);

            Undo.PerformUndo();
            Assert.That(filter.sharedMesh == first, Is.True, "an Undo brings the mesh before back");
            Assert.That(first != null, Is.True);
            LodGroupUtility.ClearGeneratedLods(context);
            Assert.That(first == null, Is.True, "the level deleted, the mesh it shows goes too");
        }

        [Test]
        public void ALevelMadeAgainLeavesTheUsersMeshAloneAndTakesItsOwnAway()
        {
            var context = CreateBarrier();
            var filter = AddLevel(context);
            var users = filter.sharedMesh;

            var first = Remake(context, filter);
            Assert.That(users != null, Is.True, "a mesh nobody here made");
            Remake(context, filter);
            Assert.That(users != null, Is.True);
            Assert.That(first == null, Is.True, "the remake before");
            Assert.That(context.GeneratedLodMeshes, Is.Empty, "a level of the model is not one of the tab's");
        }

        [Test]
        public void GeneratingAgainKeepsTheNamesOfTheObjectHoldingTheGroup()
        {
            var context = CreateBarrierOnTheGroupObject();
            var first = LodPipelineOps.Generate(context, 1, CoreOptions(2));
            foreach (var go in first.generatedObjects) owned.Add(go.GetComponent<MeshFilter>().sharedMesh);
            Assert.That(first.ok, Is.True, first.error);

            var second = LodPipelineOps.Generate(context, 1, CoreOptions(2), replaceGenerated: true);
            foreach (var go in second.generatedObjects) owned.Add(go.GetComponent<MeshFilter>().sharedMesh);

            Assert.That(second.ok, Is.True, second.error);
            Assert.That(root.name, Is.EqualTo("SM_Barrier"));
            Assert.That(root.transform.childCount, Is.EqualTo(2), "the first run's levels were replaced, not added to");
            Assert.That(root.transform.GetChild(0).name, Is.EqualTo("SM_Barrier_LOD1"));
            Assert.That(root.transform.GetChild(1).name, Is.EqualTo("SM_Barrier_LOD2"));
        }

        [Test]
        public void AChildSourceIsStillRenamedLod0AndItsLevelsTakeTheMeshName()
        {
            var context = CreateBarrier();
            context.MeshEntries[0].renderer.gameObject.name = "Barrier";
            context.Refresh(context.LodGroup);

            var result = LodPipelineOps.Generate(context, 1, CoreOptions(1));
            foreach (var go in result.generatedObjects) owned.Add(go.GetComponent<MeshFilter>().sharedMesh);

            Assert.That(result.ok, Is.True, result.error);
            Assert.That(root.name, Is.EqualTo("Barrier"));
            var lods = context.LodGroup.GetLODs();
            Assert.That(lods[0].renderers[0].name, Is.EqualTo("Barrier_LOD0"));
            Assert.That(lods[1].renderers[0].name, Is.EqualTo("Barrier_LOD1"));
            Assert.That(result.renamed, Is.EqualTo(new[] { ("Barrier", "Barrier_LOD0") }), "the result says which object got another name");
        }

        internal static Mesh ToMesh(LodSurface surface)
        {
            var mesh = new Mesh { indexFormat = surface.positions.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.vertices = surface.positions;
            if (surface.normals != null) mesh.normals = surface.normals;
            if (surface.uv0 != null) mesh.uv = surface.uv0;
            if (surface.uv2 != null) mesh.uv2 = surface.uv2;
            if (surface.colors != null) mesh.colors = surface.colors;
            mesh.subMeshCount = surface.submeshes.Length;
            for (int s = 0; s < surface.submeshes.Length; s++) mesh.SetTriangles(surface.submeshes[s], s);
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
