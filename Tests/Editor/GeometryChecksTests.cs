// GeometryChecksTests.cs — the DCC-style cleanup checks: concave polygons, tiny faces and
// short edges under a threshold, as MeshValidation counts them.
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class GeometryChecksTests
    {
        static readonly Vector3[] Square = { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0) };
        static readonly Vector3[] Arrowhead = { new Vector3(0, 0, 0), new Vector3(1, 0.4f, 0), new Vector3(2, 0, 0), new Vector3(1, 2, 0) };

        [Test]
        public void IsConcave_FindsAReflexCornerWhateverTheWindingOrPlane()
        {
            Assert.IsFalse(MeshValidation.IsConcave(Square));
            Assert.IsFalse(MeshValidation.IsConcave(Square.Reverse().ToArray()));
            Assert.IsTrue(MeshValidation.IsConcave(Arrowhead));
            Assert.IsTrue(MeshValidation.IsConcave(Arrowhead.Reverse().ToArray()));
            var turn = Quaternion.Euler(30, 40, 50);
            Assert.IsFalse(MeshValidation.IsConcave(Square.Select(v => turn * v + new Vector3(5, 6, 7)).ToArray()), "a tilted square");
            Assert.IsTrue(MeshValidation.IsConcave(Arrowhead.Select(v => turn * v).ToArray()), "a tilted arrowhead");
            var collinear = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(2, 0, 0), new Vector3(2, 1, 0), new Vector3(0, 1, 0) };
            Assert.IsFalse(MeshValidation.IsConcave(collinear), "a corner on a straight edge is no reflex corner");
            Assert.IsFalse(MeshValidation.IsConcave(Square.Take(3).ToArray()), "a triangle is never concave");
        }

        [Test]
        public void SmallFacesAndShortEdges_FollowTheThresholds()
        {
            var positions = new[]
            {
                new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0),
                new Vector3(1e-5f, 0, 0), new Vector3(0, 1e-5f, 0), new Vector3(2, 0, 0), new Vector3(2, 0, 0),
            };
            var triangles = new[] { 0, 1, 2, 0, 3, 4, 1, 5, 2 };

            CollectionAssert.AreEqual(new[] { false, true, false }, MeshValidation.SmallFaceMask(positions, triangles, 1e-8));
            var (edges, zero, on) = MeshValidation.ShortEdges(positions, triangles, 1e-4);
            Assert.AreEqual(3, edges, "the three edges of the speck");
            Assert.AreEqual(0, zero);
            Assert.IsTrue(on[3] && on[4] && on[0] && !on[1]);

            var (withZero, zeroLength, _) = MeshValidation.ShortEdges(positions, new[] { 0, 1, 2, 1, 5, 6 }, 1e-4);
            Assert.AreEqual(1, withZero);
            Assert.AreEqual(1, zeroLength, "two corners at one point");

            // A short edge on a seam: the faces on its two sides use their own copies of its vertices.
            var seam = new[] { new Vector3(0, 0, 0), new Vector3(1e-5f, 0, 0), new Vector3(0, 1, 0), new Vector3(0, 0, 0), new Vector3(1e-5f, 0, 0), new Vector3(0, -1, 0) };
            var (seamEdges, _, seamOn) = MeshValidation.ShortEdges(seam, new[] { 0, 1, 2, 4, 3, 5 }, 1e-4);
            Assert.AreEqual(1, seamEdges, "one edge, counted once");
            Assert.IsTrue(seamOn[0] && seamOn[1] && seamOn[3] && seamOn[4], "both sides' copies are marked");
        }

        [Test]
        public void DuplicateFaceMask_FindsTheCopyOfAFaceAndLeavesItsBackFace()
        {
            // 0 1 2 and its copy on other vertices at the same points (3 4 5), started from another
            // corner; the back face (reversed winding) and a face sharing only an edge are not copies.
            var positions = new[]
            {
                new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0),
                new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0),
                new Vector3(1, 1, 0),
            };
            var triangles = new[] { 0, 1, 2, 4, 5, 3, 0, 2, 1, 1, 6, 2, 2, 0, 1 };
            CollectionAssert.AreEqual(new[] { false, true, false, false, true }, MeshValidation.DuplicateFaceMask(positions, triangles));
        }

        [Test]
        public void DegenerateFaceMask_LeavesATinyFaceWithAreaToTheTinyCheck()
        {
            // Legs of 0.1 mm: 5e-9 m², under the tiny-face threshold, yet a well-shaped face.
            var positions = new[]
            {
                new Vector3(0, 0, 0), new Vector3(1e-4f, 0, 0), new Vector3(0, 1e-4f, 0),
                new Vector3(1, 0, 0), new Vector3(2, 0, 0), new Vector3(3, 1e-8f, 0),
            };
            var triangles = new[] { 0, 1, 2, 3, 4, 5, 0, 0, 1 };
            CollectionAssert.AreEqual(new[] { false, true, true }, MeshValidation.DegenerateFaceMask(positions, triangles));
            CollectionAssert.AreEqual(new[] { true, true, true }, MeshValidation.SmallFaceMask(positions, triangles, 1e-8));
            Assert.AreEqual(2, MeshValidation.DegenerateFaces(positions, triangles).faces, "the mask marks the faces the count counts");
        }

        // Polygons of SM_Modern_DressingTable_A, Frame_LOD0, as stored in the FBX.
        static readonly (double, double, double)[] CrossedHexagon =
        {
            (-0.7233676314353943, 0.7029983401298523, 0.18908226490020752), (-0.7233676314353943, 0.7029983401298523, -0.18908263742923737),
            (-0.7227354049682617, 0.704524576663971, -0.18692418932914734), (-0.7234355211257935, 0.70283442735672, -0.18630443513393402),
            (-0.7234355211257935, 0.70283442735672, 0.18630406260490417), (-0.7227354049682617, 0.704524576663971, 0.1869238168001175)
        };
        static readonly (double, double, double)[] CrossedPentagon =
        {
            (-0.723203718662262, 0.7029983401298523, 0.18924617767333984), (-0.7210452556610107, 0.704524576663971, 0.18861398100852966),
            (-0.720425546169281, 0.70283442735672, 0.189314067363739), (-3.0517577442878974e-07, 0.70283442735672, 0.189314067363739),
            (-3.0517577442878974e-07, 0.7029983401298523, 0.18924617767333984)
        };
        static readonly (double, double, double)[] ConcavePentagon =
        {
            (-2.4393852982029784e-07, 0.7039890289306641, -0.2000955194234848), (-5.05191508182179e-07, 0.6681832075119019, -0.19980694353580475),
            (-0.6893328428268433, 0.6679015159606934, -0.19996002316474915), (-0.6950293779373169, 0.6621066927909851, -0.19994908571243286),
            (-0.7314080595970154, 0.7042862176895142, -0.20010879635810852)
        };

        [Test]
        public void SelfIntersects_FindsThePolygonsUnityDiscards()
        {
            Assert.IsTrue(MeshValidation.SelfIntersects(CrossedHexagon));
            Assert.IsTrue(MeshValidation.SelfIntersects(CrossedPentagon));
            Assert.IsTrue(MeshValidation.SelfIntersects(CrossedPentagon.Reverse().ToArray()));
            Assert.IsFalse(MeshValidation.SelfIntersects(ConcavePentagon), "concave, its edges do not cross");
            var bowTie = new (double, double, double)[] { (0, 0, 0), (1, 1, 0), (1, 0, 0), (0, 1, 0) };
            Assert.IsFalse(MeshValidation.SelfIntersects(bowTie), "a quad is split along a diagonal, never discarded");
            var star = new (double, double, double)[] { (0, 1, 5), (.6, -.8, 5), (-.95, .3, 5), (.95, .3, 5), (-.6, -.8, 5) };
            Assert.IsTrue(MeshValidation.SelfIntersects(star));
        }
    }
}
