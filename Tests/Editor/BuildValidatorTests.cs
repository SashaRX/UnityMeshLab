using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // What LOD Setup checks before a save: each finding in the words of the tab that repairs it.
    public sealed class BuildValidatorTests
    {
        GameObject model;
        Mesh mesh, packed;

        [TearDown]
        public void Cleanup()
        {
            if (model) Object.DestroyImmediate(model);
            if (mesh) Object.DestroyImmediate(mesh);
            if (packed) Object.DestroyImmediate(packed);
        }

        // One face, one face without area, one vertex no face uses; no lightmap UVs and an empty material slot.
        UvToolContext Context()
        {
            mesh = new Mesh
            {
                name = "Crate",
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward },
                uv = new Vector2[4],
                triangles = new[] { 0, 1, 2, 0, 1, 1 },
            };
            model = new GameObject("Crate_LOD0", typeof(MeshFilter), typeof(MeshRenderer));
            model.GetComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = model.GetComponent<MeshRenderer>();
            renderer.sharedMaterials = new Material[1];
            var context = new UvToolContext();
            context.MeshEntries.Add(new MeshEntry
            {
                include = true, renderer = renderer, meshFilter = model.GetComponent<MeshFilter>(), originalMesh = mesh, fbxMesh = mesh,
            });
            return context;
        }

        // Check All: every step to its end.
        static List<BuildValidator.Issue> All(UvToolContext context)
        {
            var issues = new List<BuildValidator.Issue>();
            using (var steps = BuildValidator.Steps(context, issues))
                while (steps.MoveNext()) { }
            return issues;
        }

        [Test]
        public void FindingsAreWordedAsCleanupWordsThem()
        {
            var issues = All(Context());
            string[] Of(BuildValidator.IssueGroup group) => issues.Where(i => i.group == group).Select(i => i.detail).ToArray();

            CollectionAssert.IsEmpty(Of(BuildValidator.IssueGroup.NullRefs));
            CollectionAssert.AreEqual(new[] { "material slot 0 is empty" }, Of(BuildValidator.IssueGroup.Materials));
            CollectionAssert.AreEqual(new[] { "no lightmap UVs" }, Of(BuildValidator.IssueGroup.Uv2Readable));
            CollectionAssert.AreEqual(new[] { "1 degenerate tri", "1 unused vertex" }, Of(BuildValidator.IssueGroup.Topology));
            Assert.IsTrue(issues.All(i => i.meshName == "Crate_LOD0" && i.target == model), "Each names its object, for Ping");
        }

        [Test]
        public void AMeshWithLightmapUvsIsNoFinding()
        {
            var context = Context();
            mesh.uv2 = new Vector2[4];
            CollectionAssert.IsEmpty(BuildValidator.Run(context).Where(i => i.group == BuildValidator.IssueGroup.Uv2Readable));
        }

        [Test]
        public void ASaveIsCheckedWithoutReadingTheMeshes()
        {
            var issues = BuildValidator.Run(Context());
            Assert.IsTrue(issues.Any(i => BuildValidator.IsBlocker(i.group)), "what stops a save is found");
            CollectionAssert.IsEmpty(issues.Where(i => i.group == BuildValidator.IssueGroup.Topology), "mesh faults stop none: Check All reads them");
        }

        [Test]
        public void AMeshNotTickedIsCheckedWhenASaveTakesItsNewUv2()
        {
            var context = Context();
            var entry = context.MeshEntries[0];
            var tool = new PrefabBuilderTool();
            typeof(PrefabBuilderTool).GetField("ctx", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tool, context);
            entry.include = false;
            CollectionAssert.IsEmpty(BuildValidator.Run(context), "the save leaves it out");
            Assert.IsFalse(tool.CanExportFbx);

            entry.repackedMesh = packed = Object.Instantiate(mesh);
            Assert.IsTrue(BuildValidator.Run(context).Any(i => i.group == BuildValidator.IssueGroup.Materials), "its empty material slot stops the save");
            Assert.IsTrue(tool.CanExportFbx);
        }

        [Test]
        public void AModelChangedWhileAnotherTabWasShownIsNotChecked()
        {
            var context = Context();
            var tool = new PrefabBuilderTool();
            FieldInfo Field(string name) => typeof(PrefabBuilderTool).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            tool.OnActivate(context, null);
            Field("buildIssues").SetValue(tool, All(context));
            Field("faultsChecked").SetValue(tool, true);

            tool.OnDeactivate();
            tool.OnActivate(context, null);
            Assert.IsNotNull(Field("buildIssues").GetValue(tool), "nothing changed: the results are kept");

            tool.OnDeactivate();
            context.ClearAllCaches();
            tool.OnActivate(context, null);
            Assert.IsNull(Field("buildIssues").GetValue(tool), "another model, or this one repaired, was never checked");
            Assert.IsFalse((bool)Field("faultsChecked").GetValue(tool));
            tool.OnDeactivate();
        }

        [Test]
        public void AnObjectShownAtTwoLevelsIsSaidOnce()
        {
            var context = Context();
            var first = context.MeshEntries[0];
            context.MeshEntries.Add(new MeshEntry
            {
                include = true, renderer = first.renderer, meshFilter = first.meshFilter, originalMesh = mesh, fbxMesh = mesh, lodIndex = 1,
            });
            Assert.AreEqual(1, All(context).Count(i => i.group == BuildValidator.IssueGroup.Materials));
        }

        [Test]
        public void AnObjectOfALevelWithoutAMeshIsFound()
        {
            var context = Context();
            var empty = new GameObject("Crate_LOD1", typeof(MeshFilter), typeof(MeshRenderer));
            empty.transform.SetParent(model.transform, false);
            var group = model.AddComponent<LODGroup>();
            group.SetLODs(new[]
            {
                new LOD(.5f, new Renderer[] { model.GetComponent<MeshRenderer>() }),
                new LOD(.2f, new Renderer[] { empty.GetComponent<MeshRenderer>() }),
                new LOD(.1f, new Renderer[] { empty.GetComponent<MeshRenderer>() }),
            });
            context.LodGroup = group;

            var missing = BuildValidator.Run(context).Single(i => i.group == BuildValidator.IssueGroup.NullRefs);
            Assert.AreSame(empty, missing.target, "it has no entry: a model is read without what has no mesh");
            Assert.AreEqual("no mesh", missing.detail);
        }
    }
}
