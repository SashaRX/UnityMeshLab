using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>Degenerate and repeated faces leave a collision mesh; a two-sided wall stays.</summary>
    public class CollisionFaceFilterTests
    {
        static readonly Vector3[] Square = { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0) };

        [Test]
        public void ADegenerateFaceAndARepeatGo()
        {
            var faces = new[] { 0, 1, 2, 0, 2, 3, 1, 2, 0, 0, 0, 3, 2, 2, 1 };
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 0, 2, 3 }, CollisionFaceFilter.Filter(Square, faces),
                "The repeat (turned to start elsewhere) and the faces with two corners at one place go.");
        }

        [Test]
        public void AFaceAndItsReverseBothStay()
        {
            var faces = new[] { 0, 1, 2, 0, 2, 1 };
            CollectionAssert.AreEqual(faces, CollisionFaceFilter.Filter(Square, faces), "A two-sided wall keeps both sides.");
        }

        [Test]
        public void TheManagedRuleAnswersAsThePlugin()
        {
            var faces = new[] { 0, 1, 2, 2, 0, 1, 0, 2, 1, 3, 3, 3, 0, 2, 3, 3, 0, 2 };
            CollectionAssert.AreEqual(CollisionFaceFilter.Managed(faces, faces.Length), CollisionFaceFilter.Filter(Square, faces));
        }

        [Test]
        public void AWallExportedTwiceIsClosedOnceItsRepeatsGo()
        {
            // A tetrahedron, every face stored twice: as stored, each edge is used four times.
            var points = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(0, 0, 1) };
            var once = new[] { 0, 2, 1, 0, 1, 3, 0, 3, 2, 1, 2, 3 };
            var twice = new int[once.Length * 2];
            once.CopyTo(twice, 0);
            once.CopyTo(twice, once.Length);
            Assert.IsFalse(CollisionCoacd.Closed(twice));
            CollisionCoacd.Weld(points, twice, out _, out var faces);
            Assert.IsTrue(CollisionCoacd.Closed(faces), "Welded and filtered, it is the closed tetrahedron CoACD takes.");
        }
    }
}
