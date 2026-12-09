// LodAdoptionNamingTests.cs — after a save, a generated level named after the object holding the
// LODGroup (SM_Barrier_LOD1) takes the imported renderer named after its mesh's node (Barrier_LOD1).
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class LodAdoptionNamingTests
    {
        readonly List<Object> scratch = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in scratch) if (o != null) Object.DestroyImmediate(o);
            scratch.Clear();
        }

        Mesh Quad(string name)
        {
            var mesh = new Mesh { name = name, vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(1, 1, 0) }, triangles = new[] { 0, 2, 1, 1, 2, 3 } };
            scratch.Add(mesh);
            return mesh;
        }

        MeshRenderer Renderer(GameObject go, Mesh mesh)
        {
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            return go.AddComponent<MeshRenderer>();
        }

        [Test]
        public void ALevelNamedAfterTheGroupObjectTakesTheRendererOfItsMeshNode()
        {
            var root = new GameObject("SM_Barrier");
            scratch.Add(root);
            var lod0 = Renderer(root, Quad("Barrier"));
            var generated = new GameObject("SM_Barrier_LOD1");
            generated.transform.SetParent(root.transform, false);
            var generatedRenderer = Renderer(generated, Quad("Barrier_LOD1"));
            var written = new GameObject("Barrier_LOD1");
            written.transform.SetParent(root.transform, false);
            var importedRenderer = Renderer(written, Quad("Barrier_LOD1"));
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, new Renderer[] { lod0 }), new LOD(.1f, new Renderer[] { generatedRenderer }) });
            var context = new UvToolContext();
            context.Refresh(group);
            context.GeneratedLodObjects.Add(generated);

            Assert.That(LodGroupUtility.AdoptImportedLods(context), Is.EqualTo(1));
            Assert.That(group.GetLODs()[1].renderers[0], Is.SameAs(importedRenderer));
            Assert.That(generated == null || !generated.activeSelf, Is.True, "the generated object gives its slot up");
        }

        [Test]
        public void ALevelNamedLikeItsNodeIsStillFoundByItsName()
        {
            var root = new GameObject("Barrier");
            scratch.Add(root);
            var child = new GameObject("Barrier_LOD0");
            child.transform.SetParent(root.transform, false);
            var lod0 = Renderer(child, Quad("Barrier"));
            var generated = new GameObject("Barrier_LOD1");
            generated.transform.SetParent(root.transform, false);
            var generatedRenderer = Renderer(generated, Quad("Other_LOD1"));
            var written = new GameObject("Barrier_LOD1");
            written.transform.SetParent(root.transform, false);
            var importedRenderer = Renderer(written, Quad("Barrier_LOD1"));
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, new Renderer[] { lod0 }), new LOD(.1f, new Renderer[] { generatedRenderer }) });
            var context = new UvToolContext();
            context.Refresh(group);
            context.GeneratedLodObjects.Add(generated);

            Assert.That(LodGroupUtility.AdoptImportedLods(context), Is.EqualTo(1));
            Assert.That(group.GetLODs()[1].renderers[0], Is.SameAs(importedRenderer));
        }
    }
}
