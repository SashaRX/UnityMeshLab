using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // What LOD Setup checks before a save: each finding in the words of the tab that repairs it.
    public sealed class BuildValidatorTests
    {
        GameObject model;
        Mesh mesh;

        [TearDown]
        public void Cleanup()
        {
            if (model) Object.DestroyImmediate(model);
            if (mesh) Object.DestroyImmediate(mesh);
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

        [Test]
        public void FindingsAreWordedAsCleanupWordsThem()
        {
            var issues = BuildValidator.Run(Context());
            string[] Of(BuildValidator.IssueGroup group) => issues.Where(i => i.group == group).Select(i => i.detail).ToArray();

            CollectionAssert.IsEmpty(Of(BuildValidator.IssueGroup.NullRefs));
            CollectionAssert.AreEqual(new[] { "material slot 0 is empty" }, Of(BuildValidator.IssueGroup.Materials));
            CollectionAssert.AreEqual(new[] { "no lightmap UVs (UV1)" }, Of(BuildValidator.IssueGroup.Uv2Readable));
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
    }
}
