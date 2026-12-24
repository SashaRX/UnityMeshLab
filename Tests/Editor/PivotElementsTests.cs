using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The pieces reStruct shows and takes out of a mesh: how many of them the picked keys name.
    public class PivotElementsTests
    {
        // Triangles apart from each other at these places along X, each a piece; the vertex at the end is one of no triangle.
        static VertexPaintMesh Pieces(int lod, params float[] places)
        {
            var positions = places.SelectMany(x => new[] { new Vector3(x, 0, 0), new Vector3(x + 1, 0, 0), new Vector3(x, 1, 0) }).Append(new Vector3(-50, 0, 0)).ToArray();
            return new VertexPaintMesh { positions = positions, submeshTriangles = new[] { Enumerable.Range(0, places.Length * 3).ToArray() }, lodIndex = lod };
        }

        [Test]
        public void ThePickedPiecesOfEachLodAreThoseWhoseVerticesHaveAPickedKey()
        {
            // Two pieces of the lower LOD take the key of one of the first.
            var model = new VertexPaintModel(new List<VertexPaintMesh> { Pieces(0, 0, 10, 20), Pieces(1, 0, .5f, 20) });
            foreach (var mesh in model.meshes)
                foreach (var picked in new[] { new HashSet<int>(), new HashSet<int> { 0 }, new HashSet<int> { 0, 2 }, new HashSet<int> { 1, 3, 77 } })
                {
                    int byVertex = Enumerable.Range(0, mesh.VertexCount).Where(v => picked.Contains(mesh.ElementKey(v))).Select(v => mesh.VertexElement[v]).Distinct().Count();
                    Assert.AreEqual(byVertex, PivotElements.Count(mesh, picked), $"LOD{mesh.lodIndex}, keys {string.Join(", ", picked)}");
                }
            Assert.AreEqual(2, PivotElements.Count(model.meshes[1], new HashSet<int> { 0 }));
        }
    }
}
