// ScreenProjectionTests.cs — the point nearest the cursor found with the camera's numbers read once: the same point as
// the 3D view's own projection of each one gives, and the rules of a tie, of the reach and of what is behind the camera.
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class ScreenProjectionTests
    {
        // Looks along z from the origin; a point's x and y are its place on the screen, without a rounding in between.
        static readonly ScreenProjection Flat = new ScreenProjection(Matrix4x4.Scale(new Vector3(1f / 128, 1f / 128, 1)), new Vector4(0, 0, 1, 0),
            new Rect(-128, -128, 256, 256), false);

        static int Nearest(Vector2 cursor, int skip, out float distance)
        {
            var points = new[] { new Vector3(12, 0, -1), new Vector3(0, 0, 5), new Vector3(10, 0, 5), new Vector3(12, 0, 5) };
            return Flat.Nearest(points, Matrix4x4.identity, cursor, 5, skip, out distance);
        }

        [Test]
        public void TheClosestWithinReachIsTakenAndNothingBeyondOrBehindTheCamera()
        {
            Assert.AreEqual(3, Nearest(new Vector2(12, 1), -1, out float distance));
            Assert.AreEqual(1f, distance, 1e-4f);
            Assert.AreEqual(2, Nearest(new Vector2(12, 1), 3, out _), "the one left out is none");
            Assert.AreEqual(2, Nearest(new Vector2(11, 0), -1, out _), "a tie goes to the first");
            Assert.AreEqual(3, Nearest(new Vector2(17, 0), -1, out _), "at the end of the reach");
            Assert.AreEqual(-1, Nearest(new Vector2(40, 40), -1, out distance));
            Assert.AreEqual(float.MaxValue, distance);
        }

        [TestCase(MeshViewport3D.Projection.Perspective)]
        [TestCase(MeshViewport3D.Projection.XY)]
        [TestCase(MeshViewport3D.Projection.XZ)]
        [TestCase(MeshViewport3D.Projection.YZ)]
        public void TheSamePointAsTheViewsOwnProjectionOfEachOneGives(MeshViewport3D.Projection projection)
        {
            var random = new System.Random(4);
            float Next(float reach) => (float)(random.NextDouble() * 2 - 1) * reach;
            var points = new Vector3[4000];
            for (int i = 0; i < points.Length; i++) points[i] = new Vector3(Next(4), Next(4), Next(4));
            var placed = Matrix4x4.Translate(new Vector3(.5f, -1, 2)) * Matrix4x4.Scale(new Vector3(1, 2, 1.5f));
            var viewport = new MeshViewport3D();
            try
            {
                viewport.ViewProjection = projection;
                viewport.Frame(new Bounds(Vector3.zero, Vector3.one));
                typeof(MeshViewport3D).GetField("currentRect", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(viewport, new Rect(20, 40, 300, 160));
                int found = 0, behind = 0;
                for (int k = 0; k < 40; k++)
                {
                    var cursor = new Vector2(170 + Next(150), 120 + Next(80));
                    int expected = -1;
                    float best = 14f;
                    for (int i = 0; i < points.Length; i++)
                    {
                        if (!viewport.TryProject(placed.MultiplyPoint3x4(points[i]), out var at, out _)) { behind++; continue; }
                        if ((at - cursor).magnitude >= best) continue;
                        best = (at - cursor).magnitude;
                        expected = i;
                    }
                    Assert.AreEqual(expected, viewport.OnScreen().Nearest(points, placed, cursor, 14f, -1, out float distance));
                    if (expected < 0) continue;
                    found++;
                    Assert.AreEqual(best, distance, 1e-2f);
                }
                Assert.Greater(found, 10);
                Assert.Greater(behind, 0, "the camera stands among the points");
            }
            finally { viewport.Dispose(); }
        }

        // The Scene view's camera: held against Unity's own projection of a point.
        [TestCase(false)]
        [TestCase(true)]
        public void ACamerasPointsStandWhereUnityPutsThem(bool orthographic)
        {
            var made = new GameObject("ScreenProjection camera", typeof(Camera)) { hideFlags = HideFlags.HideAndDontSave };
            var texture = new RenderTexture(320, 200, 0);
            try
            {
                var camera = made.GetComponent<Camera>();
                camera.targetTexture = texture;
                camera.orthographic = orthographic;
                camera.orthographicSize = 4;
                made.transform.SetPositionAndRotation(new Vector3(1, 2, -9), Quaternion.Euler(12, 25, 0));
                var view = ScreenProjection.Of(camera);
                foreach (var point in new[] { new Vector3(0, 0, 0), new Vector3(2, 1, 3), new Vector3(-1, 3, 8) })
                {
                    var on = camera.WorldToScreenPoint(point);
                    Assert.AreEqual(0, view.Nearest(new[] { point }, Matrix4x4.identity, on, .5f, -1, out _), $"{point} at {on}");
                }
                var behind = made.transform.TransformPoint(new Vector3(0, 0, -2));
                Assert.AreEqual(-1, view.Nearest(new[] { behind }, Matrix4x4.identity, camera.WorldToScreenPoint(behind), 1000f, -1, out _));
            }
            finally
            {
                Object.DestroyImmediate(made);
                Object.DestroyImmediate(texture);
            }
        }
    }
}
