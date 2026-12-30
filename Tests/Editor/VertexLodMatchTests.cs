// VertexLodMatchTests.cs — VertexLodMatch: a lower LOD takes the first LOD's values at its nearest point,
// facing its way, so a LOD switch shows the same values. Pure data: no mesh asset, no scene.

using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class VertexLodMatchTests
    {
        const float Eps = 1e-4f;

        // A unit quad in the XY plane at depth z, facing -Z (or +Z when flipped).
        static VertexPaintMesh Quad(int lod, float z = 0f, bool flipped = false)
        {
            var positions = new[] { new Vector3(0, 0, z), new Vector3(1, 0, z), new Vector3(0, 1, z), new Vector3(1, 1, z) };
            var normal = flipped ? Vector3.forward : Vector3.back;
            var tris = flipped ? new[] { 0, 1, 2, 1, 3, 2 } : new[] { 0, 2, 1, 1, 2, 3 };
            return new VertexPaintMesh
            {
                positions = positions, normals = new[] { normal, normal, normal, normal },
                submeshTriangles = new[] { tris }, lodIndex = lod,
            };
        }

        static VertexPaintMesh Point(int lod, Vector3 p, Vector3 normal)
            => new VertexPaintMesh { positions = new[] { p }, normals = new[] { normal }, submeshTriangles = new[] { new int[0] }, lodIndex = lod };

        [Test]
        public void ALowerLodVertexTakesTheFirstLodsValueInterpolatedAtItsPoint()
        {
            var lod0 = Quad(0);
            var lod1 = Point(1, new Vector3(0.5f, 0f, 0.01f), Vector3.back);
            var map = VertexLodMatch.Map(new[] { lod0, lod1 });
            var values = new[] { new[] { 0f, 1f, 0f, 1f }, new[] { 0.9f } };
            VertexLodMatch.Apply(map, values);
            Assert.AreEqual(0.5f, values[1][0], Eps, "Halfway along the bottom edge from 0 to 1.");
            CollectionAssert.AreEqual(new[] { 0f, 1f, 0f, 1f }, values[0], "The first LOD keeps its values.");
        }

        [Test]
        public void ColoursAreInterpolatedToo()
        {
            var lod0 = Quad(0);
            var lod1 = Point(2, new Vector3(0f, 0.5f, 0f), Vector3.back);
            var map = VertexLodMatch.Map(new[] { lod0, lod1 });
            var values = new[] { new[] { Color.red, Color.red, Color.blue, Color.blue }, new[] { Color.white } };
            VertexLodMatch.Apply(map, values);
            var c = values[1][0];
            Assert.AreEqual(0.5f, c.r, Eps);
            Assert.AreEqual(0.5f, c.b, Eps);
            Assert.AreEqual(0f, c.g, Eps);
        }

        [Test]
        public void ASurfaceFacingAwayIsPassedOverForOneFacingTheVertexsWay()
        {
            // A thin wall: the front at z 0 facing -Z valued 1, the back at z 0.02 facing +Z valued 0.
            var front = Quad(0, 0f);
            var back = Quad(0, 0.02f, flipped: true);
            // A lower-LOD vertex just behind the back face, but facing -Z: it belongs to the front.
            var lod1 = Point(1, new Vector3(0.5f, 0.5f, 0.03f), Vector3.back);
            var map = VertexLodMatch.Map(new[] { front, back, lod1 });
            var values = new[] { new[] { 1f, 1f, 1f, 1f }, new[] { 0f, 0f, 0f, 0f }, new[] { 0.5f } };
            VertexLodMatch.Apply(map, values);
            Assert.AreEqual(1f, values[2][0], Eps);
        }

        [Test]
        public void AMirroredFirstLodIsReadByItsNormalsNotItsWinding()
        {
            // Mirrored through z: the winding stays, the normals turn over (as VertexPaintMesh.Read leaves them).
            var front = Quad(0, 0f);
            var back = Quad(0, 0.02f, flipped: true);
            front.submeshTriangles = new[] { new[] { 0, 1, 2, 1, 3, 2 } };
            back.submeshTriangles = new[] { new[] { 0, 2, 1, 1, 2, 3 } };
            var lod1 = Point(1, new Vector3(0.5f, 0.5f, 0.03f), Vector3.back);
            var map = VertexLodMatch.Map(new[] { front, back, lod1 });
            var values = new[] { new[] { 1f, 1f, 1f, 1f }, new[] { 0f, 0f, 0f, 0f }, new[] { 0.5f } };
            VertexLodMatch.Apply(map, values);
            Assert.AreEqual(1f, values[2][0], Eps, "The face whose normals face the vertex's way, whatever its winding.");
        }

        [Test]
        public void OneLodOnlyChangesNothing()
        {
            var map = VertexLodMatch.Map(new[] { Quad(0), Quad(0, 1f) });
            Assert.IsNull(map[0]);
            Assert.IsNull(map[1]);
        }

        [Test]
        public void TheStackMatchesLodsWhenAsked()
        {
            var lod0 = Quad(0);
            var lod1 = Quad(1, 0.01f);
            lod1.meshIndex = 1;
            // A palette by mesh gives each LOD its own colour; matched, LOD1 lying on LOD0 takes LOD0's.
            var layer = new VertexColorLayer
            {
                source = VertexColorSourceKind.Palette, paletteBy = VertexColorPaletteBy.Mesh,
                palette = new List<Color> { Color.red, Color.green },
            };
            var stack = new VertexColorStack { baseColor = Color.black, layers = new List<VertexColorLayer> { layer }, matchLods = false };
            var apart = VertexColorStackEval.Evaluate(stack, new VertexPaintModel(new[] { lod0, lod1 }));
            Assert.AreNotEqual(apart[0][0], apart[1][0], "By mesh: each LOD its own colour while not matched.");
            stack.matchLods = true;
            var matched = VertexColorStackEval.Evaluate(stack, new VertexPaintModel(new[] { lod0, lod1 }));
            for (int v = 0; v < 4; v++) Assert.AreEqual(matched[0][v], matched[1][v], "vertex " + v);
        }

        [Test]
        public void AModelWorksOutItsMapOnce()
        {
            var model = new VertexPaintModel(new[] { Quad(0), Quad(1, 0.01f) });
            Assert.IsNull(model.LodMap(() => true), "Cancelled: nothing to keep.");
            var map = model.LodMap();
            Assert.IsNotNull(map[1]);
            var stack = new VertexColorStack { baseColor = Color.black, matchLods = true };
            Assert.IsNotNull(VertexColorStackEval.Evaluate(stack, model));
            Assert.AreSame(map, model.LodMap());
        }
    }
}
