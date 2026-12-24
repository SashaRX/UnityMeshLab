using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The counting behind Cleanup's defect rows, on plain arrays.
    public sealed class MeshDefectsTests
    {
        // Three faces in a strip, all wound towards +Z: 0 1 2, 1 3 2, 1 4 3.
        static readonly Vector3[] Strip =
        {
            new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0),
            new Vector3(1, 1, 0), new Vector3(2, 0, 0),
        };
        static readonly int[] StripFaces = { 0, 1, 2, 1, 3, 2, 1, 4, 3 };

        static readonly Vector3[] Tetra =
        {
            new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(0, 0, 1),
        };
        // Outward winding.
        static readonly int[] TetraFaces = { 0, 2, 1, 0, 1, 3, 0, 3, 2, 1, 2, 3 };

        [Test]
        public void MarkNonFiniteMarksNaNAndInfinityOnly()
        {
            var bad = new bool[4];
            var values = new[] { Vector2.zero, new Vector2(float.NaN, 0), new Vector2(1, float.PositiveInfinity), Vector2.one };
            Assert.IsTrue(MeshDefects.MarkNonFinite(values, FiniteValues.Finite, bad));
            CollectionAssert.AreEqual(new[] { false, true, true, false }, bad);
            Assert.IsFalse(MeshDefects.MarkNonFinite(new[] { Vector2.zero }, FiniteValues.Finite, new bool[1]));
        }

        [Test]
        public void NormalFindingsSortsZeroNonUnitAndTangentProblems()
        {
            var normals = new[] { Vector3.forward, Vector3.zero, new Vector3(0, 0, 2), new Vector3(float.NaN, 0, 0), Vector3.forward };
            var tangents = new[]
            {
                new Vector4(1, 0, 0, 1), new Vector4(1, 0, 0, -1), new Vector4(1, 0, 0, 1),
                new Vector4(0, 0, 0, 1), new Vector4(2, 0, 0, 0),
            };
            var found = MeshDefects.NormalFindings(Strip, StripFaces, normals, tangents);
            Assert.AreEqual(2, found.zeroNormals, "zero and NaN have no direction");
            Assert.AreEqual(1, found.unnormalized);
            Assert.AreEqual(1, found.zeroTangents);
            Assert.AreEqual(1, found.badTangents);
            Assert.AreEqual(4, found.Count);
            CollectionAssert.AreEqual(new[] { false, true, true, true, true }, found.vertices);
            Assert.AreEqual(4, found.fixable, "vertex 3: its zero tangent is no fix of this tool, its NaN normal is");
        }

        [Test]
        public void FixNormalsScalesFillsFromFacesAndLeavesZeroTangents()
        {
            var normals = new[] { Vector3.forward, Vector3.zero, new Vector3(0, 0, 2), Vector3.forward, Vector3.forward };
            var tangents = new[]
            {
                new Vector4(1, 0, 0, 1), new Vector4(0, 0, 0, 1), new Vector4(3, 0, 0, -.5f),
                new Vector4(1, 0, 0, 1), new Vector4(1, 0, 0, 1),
            };
            int changed = MeshDefects.FixNormals(Strip, StripFaces, normals, tangents);
            Assert.AreEqual(2, changed);
            Assert.That(Vector3.Distance(normals[1], Vector3.forward), Is.LessThan(1e-5f), "the faces around vertex 1 face +Z");
            Assert.That(Vector3.Distance(normals[2], Vector3.forward), Is.LessThan(1e-5f));
            Assert.AreEqual(new Vector4(0, 0, 0, 1), tangents[1], "a zero tangent stays");
            Assert.AreEqual(new Vector4(1, 0, 0, -1), tangents[2]);
            var again = MeshDefects.NormalFindings(Strip, StripFaces, normals, tangents);
            Assert.AreEqual(0, again.fixable);
        }

        [Test]
        public void ZeroNormalOnAVertexOfNoFaceIsNotFixable()
        {
            var positions = Strip.Concat(new[] { new Vector3(5, 5, 5) }).ToArray();
            var normals = Enumerable.Repeat(Vector3.forward, 5).Concat(new[] { Vector3.zero }).ToArray();
            var found = MeshDefects.NormalFindings(positions, StripFaces, normals, null);
            Assert.AreEqual(1, found.zeroNormals);
            Assert.AreEqual(0, found.fixable);
            Assert.AreEqual(0, MeshDefects.FixNormals(positions, StripFaces, normals, null));
        }

        [Test]
        public void ZeroNormalsOfASmallFaceGetAUnitNormal()
        {
            // 2 mm sides: the face normal is 4e-6 long, under Unity's normalized cutoff.
            var positions = new[] { Vector3.zero, new Vector3(.002f, 0, 0), new Vector3(0, .002f, 0) };
            var normals = new Vector3[3];
            Assert.AreEqual(3, MeshDefects.NormalFindings(positions, new[] { 0, 1, 2 }, normals, null).fixable);
            Assert.AreEqual(3, MeshDefects.FixNormals(positions, new[] { 0, 1, 2 }, normals, null));
            foreach (var n in normals) Assert.That(Vector3.Distance(n, Vector3.forward), Is.LessThan(1e-5f));
            Assert.AreEqual(0, MeshDefects.NormalFindings(positions, new[] { 0, 1, 2 }, normals, null).Count);
        }

        // Screws and watch parts: the cross product of such a face is under every length a direction is tested against.
        [TestCase(.0004f)]
        [TestCase(.00001f)]
        public void ZeroNormalsOfADenseTinyModelAreAllFixable(float side)
        {
            const int cells = 4, across = cells + 1;
            var positions = new Vector3[across * across];
            for (int i = 0; i < positions.Length; i++) positions[i] = new Vector3(i % across * side, i / across * side, 0f);
            var faces = Enumerable.Range(0, cells * cells).Select(i => i / cells * across + i % cells)
                .SelectMany(v => new[] { v, v + 1, v + across + 1, v, v + across + 1, v + across }).ToArray();
            var normals = new Vector3[positions.Length];

            Assert.AreEqual(positions.Length, MeshDefects.NormalFindings(positions, faces, normals, null).fixable);
            Assert.AreEqual(positions.Length, MeshDefects.FixNormals(positions, faces, normals, null));

            foreach (var n in normals) Assert.That(Vector3.Distance(n, Vector3.forward), Is.LessThan(1e-5f));
        }

        [Test]
        public void FacesThatGiveNoDirectionLeaveAZeroNormal()
        {
            // Three points on a line up to rounding, metres apart: what their cross product holds is noise.
            var line = new[] { new Vector3(.1f, .1f, .1f), new Vector3(1.1f, 1.1f, 1.1f), new Vector3(2.3f, 2.3f, 2.3000002f) };
            Assert.AreEqual(0, MeshDefects.NormalFindings(line, new[] { 0, 1, 2 }, new Vector3[3], null).fixable);
            Assert.AreEqual(0, MeshDefects.FixNormals(line, new[] { 0, 1, 2 }, new Vector3[3], null));

            // One face on both sides of the same three vertices.
            var card = new[] { Vector3.zero, new Vector3(.3f, .1f, 0f), new Vector3(.1f, .7f, .2f) };
            Assert.AreEqual(0, MeshDefects.NormalFindings(card, new[] { 0, 1, 2, 0, 2, 1 }, new Vector3[3], null).fixable);
        }

        [Test]
        public void StripHasOpenEdgesAndNoOtherDefect()
        {
            var edges = MeshDefects.Edges(Strip, StripFaces);
            Assert.AreEqual(5, edges.open.Count);
            Assert.AreEqual(0, edges.nonManifold.Count);
            Assert.AreEqual(0, edges.FlippedCount);
        }

        [Test]
        public void ClosedTetrahedronHasNoEdgeDefect()
        {
            var edges = MeshDefects.Edges(Tetra, TetraFaces);
            Assert.AreEqual(0, edges.open.Count);
            Assert.AreEqual(0, edges.nonManifold.Count);
            Assert.AreEqual(0, edges.FlippedCount);
        }

        [Test]
        public void ThreeFacesOnOneEdgeAreNonManifold()
        {
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward, Vector3.down };
            var edges = MeshDefects.Edges(positions, new[] { 0, 1, 2, 1, 0, 3, 0, 1, 4 });
            Assert.AreEqual(1, edges.nonManifold.Count);
            var (a, b) = edges.nonManifold[0];
            CollectionAssert.AreEquivalent(new[] { 0, 1 }, new[] { a, b });
        }

        [Test]
        public void TheFaceWoundAgainstItsNeighboursIsMarked()
        {
            var faces = new[] { 0, 1, 2, 1, 2, 3, 1, 4, 3 };   // the middle face turned over
            var edges = MeshDefects.Edges(Strip, faces);
            CollectionAssert.AreEqual(new[] { false, true, false }, edges.flipped);
        }

        [Test]
        public void WindingIsComparedAcrossUvSeams()
        {
            // The tetrahedron with every face on its own vertices (a seam everywhere) and one face turned over.
            var positions = TetraFaces.Select(i => Tetra[i]).ToArray();
            var faces = Enumerable.Range(0, positions.Length).ToArray();
            (faces[9], faces[10]) = (faces[10], faces[9]);
            var edges = MeshDefects.Edges(positions, faces);
            Assert.AreEqual(1, edges.FlippedCount);
            Assert.IsTrue(edges.flipped[3]);
            Assert.AreEqual(0, edges.open.Count, "edges are found by position");
        }

        [Test]
        public void ATwoSidedCardIsNotFlipped()
        {
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.up };
            var edges = MeshDefects.Edges(positions, new[] { 0, 1, 2, 0, 2, 1 });
            Assert.AreEqual(0, edges.FlippedCount);
            Assert.AreEqual(0, edges.open.Count);
        }

        [Test]
        public void ZeroUvAreaMarksOnlyFacesWithAreaIn3D()
        {
            var uv = new[] { Vector2.zero, Vector2.zero, Vector2.up, Vector2.one, Vector2.right };
            var mask = MeshDefects.ZeroUvAreaFaces(Strip, StripFaces, uv);
            CollectionAssert.AreEqual(new[] { true, false, false }, mask);

            var flat = new[] { Vector3.zero, Vector3.right, new Vector3(2, 0, 0) };
            Assert.IsFalse(MeshDefects.ZeroUvAreaFaces(flat, new[] { 0, 1, 2 }, new[] { Vector2.zero, Vector2.zero, Vector2.zero })[0],
                "a face without area in 3D is the degenerate row's");
            Assert.IsFalse(MeshDefects.ZeroUvAreaFaces(Strip, StripFaces, new Vector2[2]).Any(f => f), "no UVs for these vertices: nothing to judge");
        }

        [Test]
        public void BoneWeightsFindSumsAndInfluenceCounts()
        {
            var per = new byte[] { 1, 2, 0, 5 };
            BoneWeight1 W(float w) => new BoneWeight1 { boneIndex = 0, weight = w };
            var weights = new[] { W(1f), W(.3f), W(.3f), W(.2f), W(.2f), W(.2f), W(.2f), W(.2f) };
            var (unnormalized, over) = MeshDefects.BoneWeights(per, weights);
            CollectionAssert.AreEqual(new[] { false, true, false, false }, unnormalized, "no influence at all is left to the root");
            CollectionAssert.AreEqual(new[] { false, false, false, true }, over);
        }

        [Test]
        public void PlacementFindsMirrorsAndUnitMistakes()
        {
            Assert.IsTrue(MeshDefects.Mirrors(new Vector3(-1, 1, 1)));
            Assert.IsFalse(MeshDefects.Mirrors(new Vector3(-1, -1, 1)), "two negative axes are a turn");
            var bounds = new Bounds(Vector3.zero, new Vector3(2, 1, 1));
            Assert.AreEqual(200f, MeshDefects.Size(bounds, new Vector3(-100, 1, 1)), 1e-3f);
            Assert.IsTrue(MeshDefects.SuspiciousSize(2000f), "centimetres read as metres");
            Assert.IsTrue(MeshDefects.SuspiciousSize(.0002f));
            Assert.IsFalse(MeshDefects.SuspiciousSize(3f));
            Assert.IsFalse(MeshDefects.SuspiciousSize(0f), "a point has no size to judge");
        }
    }
}
