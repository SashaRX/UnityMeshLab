using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // What the Visibility tab makes of its list for the Scene view, once per list and not on every repaint.
    public sealed class VisibilitySceneDrawingTests
    {
        readonly List<GameObject> objects = new List<GameObject>();

        [TearDown]
        public void DestroyTheObjects()
        {
            foreach (var go in objects)
                if (go != null) Object.DestroyImmediate(go);
            objects.Clear();
        }

        VisibilityResult Result(VisibilityState state, Vector3 centre, Vector3 size)
        {
            var go = new GameObject("Visibility drawing fixture");
            objects.Add(go);
            return new VisibilityResult { target = new VisibilityTarget { gameObject = go, bounds = new Bounds(centre, size) }, state = state };
        }

        [Test]
        public void EachBoxIsDrawnByItsTwelveEdgesInTheColourOfItsState()
        {
            var size = new Vector3(2f, 4f, 6f);
            var hidden = Result(VisibilityState.Hidden, new Vector3(10f, 0f, 0f), size);
            var tooFar = Result(VisibilityState.Hidden, Vector3.zero, size);
            tooFar.tooFar = true;

            var lines = VisibilityTool.BoxLines(new[] { hidden, tooFar, Result(VisibilityState.Hidden, Vector3.zero, size) }, 10);

            CollectionAssert.AreEquivalent(new[] { VisibilityPalette.Ui(hidden), VisibilityPalette.Ui(tooFar) }, lines.Keys);
            Assert.AreEqual(2 * 24, lines[VisibilityPalette.Ui(hidden)].Length);
            var box = lines[VisibilityPalette.Ui(hidden)].Take(24).ToArray();
            foreach (var point in box)
            {
                var from = point - hidden.target.bounds.center;
                Assert.AreEqual(size * .5f, new Vector3(Mathf.Abs(from.x), Mathf.Abs(from.y), Mathf.Abs(from.z)), "Every end is a corner of the box.");
            }
            var edges = Enumerable.Range(0, 12).Select(i => box[2 * i + 1] - box[2 * i]).ToArray();
            foreach (var side in new[] { Vector3.right * size.x, Vector3.up * size.y, Vector3.forward * size.z })
                Assert.AreEqual(4, edges.Count(edge => edge == side), "Four edges along each side.");
        }

        [Test]
        public void ABoxOfAnObjectThatIsGoneOrPastTheLimitIsLeftOut()
        {
            var gone = Result(VisibilityState.Visible, Vector3.zero, Vector3.one);
            Object.DestroyImmediate(gone.target.gameObject);
            var there = Result(VisibilityState.Visible, Vector3.zero, Vector3.one);
            var past = Result(VisibilityState.Visible, Vector3.zero, Vector3.one);

            var lines = VisibilityTool.BoxLines(new[] { gone, there, past }, 2);

            Assert.AreEqual(24, lines[VisibilityPalette.Ui(there)].Length);
        }

        // A view a metre wide and high along Z, from 0 to 10.
        static readonly Plane[] View =
        {
            new Plane(Vector3.right, new Vector3(-.5f, 0f, 0f)), new Plane(Vector3.left, new Vector3(.5f, 0f, 0f)),
            new Plane(Vector3.up, new Vector3(0f, -.5f, 0f)), new Plane(Vector3.down, new Vector3(0f, .5f, 0f)),
            new Plane(Vector3.forward, Vector3.zero), new Plane(Vector3.back, new Vector3(0f, 0f, 10f)),
        };

        [TestCase(0f, 5f, 0f, 1f, true, Description = "in the middle")]
        [TestCase(0f, 5f, 0f, 100f, true, Description = "all around the view")]
        [TestCase(0f, -3f, 0f, 1f, false, Description = "behind the camera")]
        [TestCase(1.2f, 5f, 0f, 1f, false, Description = "beside it")]
        [TestCase(1.2f, 5f, 45f, 1f, true, Description = "turned, its corner reaches in")]
        [TestCase(1.2f, 5f, 0f, 2f, true, Description = "larger")]
        [TestCase(1.2f, 5f, 0f, -2f, true, Description = "mirrored")]
        public void AMeshIsPaintedWhenItReachesIntoTheView(float x, float z, float turned, float scale, bool inSight)
        {
            var matrix = Matrix4x4.TRS(new Vector3(x, 0f, z), Quaternion.Euler(0f, turned, 0f), Vector3.one * scale);
            Assert.AreEqual(inSight, VisibilityTool.InSight(View, new Bounds(Vector3.zero, Vector3.one), matrix));
        }

        [Test]
        public void TheMeshIsLookedForWhereItsBoundsStand()
        {
            var off = new Bounds(new Vector3(0f, 0f, 8f), Vector3.one);
            Assert.IsTrue(VisibilityTool.InSight(View, off, Matrix4x4.identity));
            Assert.IsFalse(VisibilityTool.InSight(View, off, Matrix4x4.Translate(new Vector3(0f, 0f, 5f))), "Its pivot is in the view, the mesh is past it.");
        }
    }
}
