// PivotMoveTests.cs — the Pivot tab's calculation without a scene: the points of the bounds a pivot
// snaps to, the nearest point on screen, a mesh's shift for a pivot and where an instance moves so
// its meshes stay put, the offset taken back into FBX space, and the trial import's check.
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class PivotMoveTests
    {
        static readonly Bounds Box = new Bounds(new Vector3(1, 2, 3), new Vector3(2, 4, 6));

        [Test]
        public void BoundsPoints_AreTheCornersEdgeMiddlesFaceCentresAndCentre()
        {
            var points = PivotMove.BoundsPoints(Box);
            Assert.AreEqual(27, points.Length);
            Assert.AreEqual(Box.min, points[0], "x, y, z at their minimum");
            Assert.AreEqual(Box.max, points[26], "x, y, z at their maximum");
            Assert.AreEqual(Box.center, points[13], "the centre");
            Assert.AreEqual(new Vector3(1, 0, 3), points[1 + 0 + 9], "the bottom face's centre");
            CollectionAssert.AllItemsAreUnique(points);
        }

        [TestCase(0f, 0)]
        [TestCase(1f, 1)]
        [TestCase(2f, 2)]
        [TestCase(.5f, -1)]
        public void AtAlong_TellsWhichPointOfAnAxisAValueStandsAt(float x, int expected)
            => Assert.AreEqual(expected, PivotMove.AtAlong(Box, 0, x));

        [Test]
        public void Nearest_TakesTheClosestWithinReachAndNothingBeyond()
        {
            var screen = new[] { new Vector2(0, 0), new Vector2(10, 0), new Vector2(12, 0), new Vector2(float.MaxValue, float.MaxValue) };
            Assert.AreEqual(2, PivotMove.Nearest(screen, new Vector2(12, 1), 5));
            Assert.AreEqual(1, PivotMove.Nearest(screen, new Vector2(11, 0), 5), "a tie goes to the first");
            Assert.AreEqual(-1, PivotMove.Nearest(screen, new Vector2(40, 40), 5));
        }

        [Test]
        public void MeshOffset_IsTheRootMoveInTheNodesSpace()
        {
            // A node turned 90° about Y and scaled 2 under the root, 5 m along X.
            var rootFromNode = Matrix4x4.TRS(new Vector3(5, 0, 0), Quaternion.Euler(0, 90, 0), Vector3.one * 2);
            var pivot = new Vector3(1, 2, 3);
            var offset = PivotMove.MeshOffset(rootFromNode, pivot);
            var moved = rootFromNode.MultiplyVector(offset);
            Assert.That(Vector3.Distance(-pivot, moved), Is.LessThan(1e-5f), "the mesh moves by -pivot in the root's space");
        }

        [Test]
        public void MovedPosition_KeepsTheMeshesWhereTheyWere()
        {
            var position = new Vector3(10, 0, -4);
            var rotation = Quaternion.Euler(0, 45, 0);
            var scale = new Vector3(2, 1, .5f);
            var pivot = new Vector3(1, 2, 3);
            var point = new Vector3(.3f, .7f, -1.1f);
            var before = Matrix4x4.TRS(position, rotation, scale).MultiplyPoint3x4(point);
            var after = Matrix4x4.TRS(PivotMove.MovedPosition(position, rotation, scale, pivot), rotation, scale).MultiplyPoint3x4(point - pivot);
            Assert.That(Vector3.Distance(before, after), Is.LessThan(1e-4f));
        }

        [Test]
        public void IsNoMove_IsRelativeToTheModelsSize()
        {
            Assert.IsTrue(PivotMove.IsNoMove(Vector3.zero, Box));
            Assert.IsTrue(PivotMove.IsNoMove(Vector3.one * 1e-8f, Box));
            Assert.IsFalse(PivotMove.IsNoMove(Vector3.up * .001f, Box));
        }

        [Test]
        public void OffsetToFbx_KeepsTheOffsetsLengthThroughTheMap()
        {
            // Unity = (z, y, x) · 0.01 + T: a mirror and centimetres.
            var fbx = new double[] { 0, 0, 0, 100, 0, 0, 100, 100, 0, 0, 100, 0, 0, 0, 50, 100, 0, 50, 100, 100, 50, 33, 71, 12 };
            var unity = new float[fbx.Length];
            for (int i = 0; i < fbx.Length / 3; i++)
            {
                unity[i * 3] = (float)(fbx[i * 3 + 2] * .01 + 2);
                unity[i * 3 + 1] = (float)(fbx[i * 3 + 1] * .01 - 1);
                unity[i * 3 + 2] = (float)(fbx[i * 3] * .01 + 3);
            }
            var fit = FbxSpaceFit.Fit(fbx, unity, 0, out string error);
            Assert.IsNotNull(fit, error);
            fit.OffsetToFbx(.5, -.25, 1, out double x, out double y, out double z);
            Assert.AreEqual(100, x, 1e-3, "Unity z is FBX x, in centimetres");
            Assert.AreEqual(-25, y, 1e-3);
            Assert.AreEqual(50, z, 1e-3);
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        [Test]
        public void Difference_PassesAnExactMoveAndNamesAVertexOffIt()
        {
            var expected = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0) };
            Assert.IsNull(PivotMove.Difference((Vector3[])expected.Clone(), expected, false));
            var off = (Vector3[])expected.Clone();
            off[2] += new Vector3(0, 0, .01f);
            StringAssert.Contains("from where the move puts it", PivotMove.Difference(off, expected, false));
            Assert.IsNull(PivotMove.Difference(off, expected, true), "a compressed import is held to its quantization");
            StringAssert.Contains("vertices instead of", PivotMove.Difference(new Vector3[0], expected, false));
            var split = new[] { expected[2], expected[0], expected[1], expected[1] };
            Assert.IsNull(PivotMove.Difference(split, expected, false), "a layout split otherwise (generated lightmap UVs) is compared as points");
            StringAssert.Contains("from where the move puts it", PivotMove.Difference(new[] { expected[0], expected[1] }, expected, false), "a point missing from the import");
        }
#endif
    }
}
