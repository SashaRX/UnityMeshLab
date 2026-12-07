using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// The LOD generator's reference models and the measures its tests hold a level to:
    /// the models are closed and as described, the shape edges and seams are read as the
    /// generator will keep them, and each measure gives the known answer on a known case.
    /// Pure arrays: no scene, no Unity mesh.
    /// </summary>
    public sealed class LodMeasureTests
    {
        static readonly LodFeatures.Settings Defaults = LodFeatures.Settings.Default;

        [Test]
        public void ReferenceModelsAreClosedAndSized()
        {
            var barrier = LodTestShapes.Barrier();
            Assert.That(barrier.TriangleCount, Is.InRange(1400, 1700), "the barrier is about as dense as ConcreteBarrier_02 (1564)");
            Assert.That(barrier.Size, Is.EqualTo(LodTestShapes.BarrierLength).Within(1e-5f));
            foreach (var shape in new[] { barrier, LodTestShapes.Box(), LodTestShapes.Cylinder(), LodTestShapes.Sphere() })
            {
                Assert.That(MeshGeometry.IsClosed(shape.positions, shape.AllTriangles()), Is.True, "every edge has two faces");
                Assert.That(Volume(shape), Is.GreaterThan(0), "the faces face outwards");
            }
            Assert.That(Volume(LodTestShapes.Box()), Is.EqualTo(1).Within(1e-4f));
        }

        [Test]
        public void BoxEdgesAreShapeEdgesAndItsCornersCorners()
        {
            var features = new LodFeatures(LodTestShapes.Box(n: 10), Defaults);
            Assert.That(features.shapeEdges.Count, Is.EqualTo(12 * 10), "twelve edges of ten segments");
            Assert.That(features.corners, Is.EqualTo(8));
        }

        [Test]
        public void BarrierChamferBelowTheShapeAngleIsNoShapeEdge()
        {
            var surface = LodTestShapes.Barrier();
            var sharp = new LodFeatures(surface, Defaults);
            var settings = Defaults; settings.shapeAngle = 20;
            var looser = new LodFeatures(surface, settings);
            // The chamfers turn 27.7° from the upper sides: a shape edge at 20°, none at 35°.
            Assert.That(looser.shapeEdges.Count, Is.GreaterThan(sharp.shapeEdges.Count));
            Assert.That(sharp.shapeEdges.Count, Is.GreaterThan(0));
        }

        [Test]
        public void NormalSplitBelowTheShapeAngleHoldsNothing()
        {
            var noisy = new LodFeatures(LodTestShapes.Box(out var half, top: LodTestShapes.BoxTop.NormalNoise), Defaults);
            Assert.That(noisy.normalOnlySeams, Is.Zero, "vertices 3° apart are made one");
            Assert.That(noisy.shapeEdges.Count, Is.EqualTo(new LodFeatures(LodTestShapes.Box(), Defaults).shapeEdges.Count));
            var flags = noisy.VertexFlags(false);
            for (int w = 0; w < flags.Length; w++)
            {
                var p = noisy.slotPositions[noisy.workSlot[w]];
                bool inside = half[noisy.workSource[w]] >= 0 && Mathf.Abs(p.x) < .49f && Mathf.Abs(p.z) < .49f;
                if (inside) Assert.That(flags[w], Is.Zero, $"a vertex inside the top face at {p} is free");
            }
        }

        // A texture seam is always protected; a lightmap seam only when the levels keep the source's lightmap UVs.
        [TestCase(false, false, true)]
        [TestCase(false, true, true)]
        [TestCase(true, false, true)]
        [TestCase(true, true, false)]
        public void SeamAcrossTheTopIsProtectedByPolicy(bool lightmapSeam, bool uv2Free, bool protectedSeam)
        {
            var top = lightmapSeam ? LodTestShapes.BoxTop.LightmapSeam : LodTestShapes.BoxTop.TextureSeam;
            var settings = Defaults; settings.uv2Seams = uv2Free ? LodUv2Seams.Free : LodUv2Seams.Keep;
            var features = new LodFeatures(LodTestShapes.Box(out var half, top: top), settings);
            var flags = features.VertexFlags(false);
            int seamVertices = 0;
            for (int w = 0; w < flags.Length; w++)
            {
                var p = features.slotPositions[features.workSlot[w]];
                if (half[features.workSource[w]] < 0 || Mathf.Abs(p.x) > 1e-5f || Mathf.Abs(p.z) > .49f) continue;
                seamVertices++;
                Assert.That((flags[w] & MeshoptNative.VertexProtect) != 0, Is.EqualTo(protectedSeam), $"seam vertex at {p}");
            }
            Assert.That(seamVertices, Is.GreaterThan(0));
        }

        [Test]
        public void MaterialBorderIsAShapeEdge()
        {
            var box = LodTestShapes.Box(out var half, top: LodTestShapes.BoxTop.Plain);
            var all = box.AllTriangles();
            // The top face as a second submesh.
            var top = Enumerable.Range(0, all.Length / 3).Where(t => half[all[t * 3]] >= 0).SelectMany(t => new[] { all[t * 3], all[t * 3 + 1], all[t * 3 + 2] }).ToArray();
            var rest = Enumerable.Range(0, all.Length / 3).Where(t => half[all[t * 3]] < 0).SelectMany(t => new[] { all[t * 3], all[t * 3 + 1], all[t * 3 + 2] }).ToArray();
            var split = new LodSurface(box.positions, new[] { rest, top }, box.normals, box.uv0, box.uv2);
            var features = new LodFeatures(split, Defaults);
            Assert.That(features.materialEdges, Is.EqualTo(4 * 10), "the top face's border, four edges of ten segments");
        }

        [Test]
        public void HausdorffIsZeroForTheSameSurfaceAndTheOffsetOfAMovedOne()
        {
            var box = LodTestShapes.Box();
            var triangles = box.AllTriangles();
            Assert.That(LodMeasure.Hausdorff(box.positions, triangles, box.positions, triangles), Is.EqualTo(0).Within(1e-6f));
            var moved = box.positions.Select(p => p + new Vector3(0, .01f, 0)).ToArray();
            Assert.That(LodMeasure.Hausdorff(box.positions, triangles, moved, triangles), Is.EqualTo(.01f).Within(1e-4f));
            var distance = new LodDistance(box.positions, triangles);
            Assert.That(distance.Measure(moved, triangles), Is.EqualTo(.01f).Within(1e-4f));
        }

        [Test]
        public void NeedlesAndCapsAreCountedByAngle()
        {
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(100, .1f, 0), new Vector3(.5f, .001f, 0) };
            Assert.That(LodMeasure.NeedleShare(positions, new[] { 0, 1, 2 }), Is.Zero);
            Assert.That(LodMeasure.NeedleShare(positions, new[] { 0, 1, 2, 0, 3, 2 }), Is.EqualTo(.5f));
            Assert.That(LodMeasure.CapShare(positions, new[] { 0, 1, 4 }), Is.EqualTo(1), "a vertex on the opposite side's line");
            Assert.That(LodMeasure.CapShare(positions, new[] { 0, 1, 2, 0, 3, 2 }), Is.Zero, "a needle is no cap");
        }

        [Test]
        public void SilhouetteOfAThinnerBarrelMovesByTheDifference()
        {
            var source = LodTestShapes.Cylinder(radius: .3f);
            var thinner = LodTestShapes.Cylinder(radius: .28f);
            float deviation = LodMeasure.SilhouetteDeviation(source.positions, source.AllTriangles(), thinner.positions, thinner.AllTriangles());
            Assert.That(deviation, Is.EqualTo(.02f).Within(.01f), "two pixels of 1.1 m / 256 either way");
            Assert.That(LodMeasure.SilhouetteDeviation(source.positions, source.AllTriangles(), source.positions, source.AllTriangles()), Is.Zero);
        }

        [Test]
        public void SilhouetteOfALevelLargerThanTheSourceIsNotClipped()
        {
            var source = LodTestShapes.Box(4, 1);
            var larger = LodTestShapes.Box(4, 2);
            float deviation = LodMeasure.SilhouetteDeviation(source.positions, source.AllTriangles(), larger.positions, larger.AllTriangles());
            Assert.That(deviation, Is.GreaterThan(.45f), "the part of the larger box outside the source's outline is measured");
        }

        [Test]
        public void HausdorffSeesASmallTriangleThatIsGone()
        {
            // A sliver standing 1 cm off a flat sheet, every vertex of it kept by the sheet:
            // only its inside tells it is gone, and it is too small for an area sample.
            var positions = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(.5f, 0, .01f) };
            var level = new[] { 0, 1, 2, 1, 3, 2 };
            var source = new[] { 0, 1, 2, 1, 3, 2, 0, 3, 1 };
            Assert.That(LodMeasure.Hausdorff(positions, source, positions, level, samples: 4), Is.GreaterThan(.002f));
        }

        [Test]
        public void ColourChainBelowTheThresholdDoesNotJoinItsEnds()
        {
            // Three copies of a fan's centre, each a step of 0.015 apart in red: neighbours are alike
            // (threshold 0.02), the two ends are not and stay two vertices.
            var positions = new List<Vector3>();
            var colors = new List<Color>();
            var triangles = new List<int>();
            for (int k = 0; k < 3; k++)
            {
                float a0 = k * 2 * Mathf.PI / 3, a1 = (k + 1) * 2 * Mathf.PI / 3;
                int c = positions.Count;
                positions.Add(Vector3.zero); colors.Add(new Color(k * .015f, 0, 0));
                positions.Add(new Vector3(Mathf.Cos(a0), 0, Mathf.Sin(a0))); colors.Add(Color.black);
                positions.Add(new Vector3(Mathf.Cos(a1), 0, Mathf.Sin(a1))); colors.Add(Color.black);
                triangles.AddRange(new[] { c, c + 2, c + 1 });
            }
            var surface = new LodSurface(positions.ToArray(), new[] { triangles.ToArray() }, colors: colors.ToArray());
            var features = new LodFeatures(surface, Defaults);
            int atCentre = features.workSource.Count(v => positions[v] == Vector3.zero);
            Assert.That(atCentre, Is.EqualTo(2), "red 0 and 0.03 are not one vertex");
        }

        [Test]
        public void OtherUvDataKeepsVerticesApartLikeATextureSeam()
        {
            // The noisy top's quads have vertices of their own, made one where they are alike.
            var box = LodTestShapes.Box(out var half, top: LodTestShapes.BoxTop.NormalNoise);
            var same = new long[box.positions.Length];
            var plain = new LodFeatures(new LodSurface(box.positions, box.submeshes, box.normals, box.uv0, box.uv2, extra: same), Defaults);
            Assert.That(plain.normalOnlySeams, Is.Zero, "equal keys change nothing");
            var perQuad = new long[box.positions.Length];
            for (int v = 0; v < perQuad.Length; v++) perQuad[v] = half[v] >= 0 ? v / 4 : -1;
            var keyed = new LodFeatures(new LodSurface(box.positions, box.submeshes, box.normals, box.uv0, box.uv2, extra: perQuad), Defaults);
            Assert.That(keyed.uv0SeamEdges, Is.GreaterThan(plain.uv0SeamEdges), "vertices with other data stay apart and are held");
        }

        [Test]
        public void ShapeEdgeDeviationSeesAnEdgeThatIsGone()
        {
            var box = new LodFeatures(LodTestShapes.Box(), Defaults);
            Assert.That(LodMeasure.ShapeEdgeDeviation(box, box), Is.EqualTo(0).Within(1e-6f));
            // A level without one box edge: the box with that edge's two faces flattened away is
            // stood in for by a box whose edges are all a little further off.
            var bigger = new LodFeatures(LodTestShapes.Box(size: 1.1f), Defaults);
            Assert.That(LodMeasure.ShapeEdgeDeviation(box, bigger), Is.EqualTo(Mathf.Sqrt(2) * .05f).Within(1e-4f));
        }

        static float Volume(LodSurface surface)
        {
            float volume = 0;
            var t = surface.AllTriangles();
            for (int i = 0; i < t.Length; i += 3)
                volume += Vector3.Dot(surface.positions[t[i]], Vector3.Cross(surface.positions[t[i + 1]], surface.positions[t[i + 2]])) / 6;
            return volume;
        }
    }
}
