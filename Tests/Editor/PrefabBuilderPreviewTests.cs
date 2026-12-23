using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>What LOD Setup draws over the model with Edges on: the edges of the level the canvas shows, not of all at once.</summary>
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
