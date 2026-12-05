using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class VisibilityAnalysisTests
    {
        // A quad of the given half size around centre, its face turned to normal; the indices go into vertices.
        private static int[] Quad(List<Vector3> vertices, Vector3 centre, Vector3 normal, float half)
        {
            var u = Vector3.Cross(normal, Mathf.Abs(normal.y) > .9f ? Vector3.right : Vector3.up).normalized * half;
            var v = Vector3.Cross(normal, u).normalized * half;
            int first = vertices.Count;
            vertices.Add(centre - u - v); vertices.Add(centre + u - v); vertices.Add(centre + u + v); vertices.Add(centre - u + v);
            var tris = new[] { first, first + 1, first + 2, first, first + 2, first + 3 };
            // Wound so the face normal points along normal.
            var n = Vector3.Cross(vertices[tris[1]] - vertices[tris[0]], vertices[tris[2]] - vertices[tris[0]]);
            if (Vector3.Dot(n, normal) < 0f)
                tris = new[] { first, first + 2, first + 1, first, first + 3, first + 2 };
            return tris;
        }

        private static VisibilityTarget Target(string name, int[] triangles, Vector3 centre, float half) => new VisibilityTarget
        {
            name = name, path = name, triangles = triangles, triangleCount = triangles.Length / 3,
            bounds = new Bounds(centre, Vector3.one * half * 2f), renderers = new Renderer[0],
        };

        private static List<VisibilityResult> Run(VisibilityScene scene, VisibilitySettings settings) =>
            VisibilityAnalysis.Run(scene, settings, new VisibilityProgress(), CancellationToken.None);

        // The front panel stands off to the side, so only the wall stands between the eye and the far panel.
        private static VisibilityScene WallScene(bool withWall)
        {
            var vertices = new List<Vector3>();
            var occluders = new List<int>();
            var front = Quad(vertices, new Vector3(4, 1.7f, 5), Vector3.back, .5f);
            var wall = Quad(vertices, new Vector3(0, 1.7f, 10), Vector3.back, 20f);
            var behind = Quad(vertices, new Vector3(0, 1.7f, 15), Vector3.back, .5f);
            occluders.AddRange(front);
            if (withWall) occluders.AddRange(wall);
            occluders.AddRange(behind);
            var scene = new VisibilityScene
            {
                vertices = vertices.ToArray(), occluders = occluders.ToArray(), ground = new[] { Vector3.zero }, spacingUsed = 3f,
            };
            scene.targets.Add(Target("front", front, new Vector3(4, 1.7f, 5), .5f));
            scene.targets.Add(Target("behind", behind, new Vector3(0, 1.7f, 15), .5f));
            return scene;
        }

        [Test]
        public void ObjectBehindWallIsHiddenAndObjectInFrontIsSeen()
        {
            var results = Run(WallScene(true), new VisibilitySettings());

            Assert.AreEqual(VisibilityState.Visible, results[0].state);
            Assert.AreEqual(results[0].samples, results[0].seen);
            Assert.AreEqual(VisibilityState.Hidden, results[1].state);
            Assert.AreEqual(0, results[1].seen);
            Assert.IsFalse(results[1].underGround);
        }

        [Test]
        public void ObjectIsSeenOnceTheWallIsGone()
        {
            var results = Run(WallScene(false), new VisibilitySettings());

            Assert.AreEqual(VisibilityState.Visible, results[1].state);
        }

        [Test]
        public void BackFaceIsSeenOnlyWhenBackFacesCount()
        {
            var vertices = new List<Vector3>();
            var away = Quad(vertices, new Vector3(0, 1.7f, 5), Vector3.forward, .5f);
            var scene = new VisibilityScene
            {
                vertices = vertices.ToArray(), occluders = (int[])away.Clone(), ground = new[] { Vector3.zero }, spacingUsed = 3f,
            };
            scene.targets.Add(Target("away", away, new Vector3(0, 1.7f, 5), .5f));

            Assert.AreEqual(VisibilityState.Hidden, Run(scene, new VisibilitySettings())[0].state);
            Assert.AreEqual(VisibilityState.Visible, Run(scene, new VisibilitySettings { backFaces = true })[0].state);
        }

        [Test]
        public void ObjectSunkUnderTheFloorIsHiddenUnderTheGround()
        {
            var vertices = new List<Vector3>();
            var floor = Quad(vertices, new Vector3(0, -.05f, 0), Vector3.up, 30f);
            var sunk = Quad(vertices, new Vector3(1, -2f, 1), Vector3.up, .5f);
            var occluders = new List<int>(floor);
            occluders.AddRange(sunk);
            var scene = new VisibilityScene
            {
                vertices = vertices.ToArray(), occluders = occluders.ToArray(), spacingUsed = 3f,
                ground = new[] { Vector3.zero, new Vector3(1, 0, 1), new Vector3(10, 0, 0) },
            };
            scene.targets.Add(Target("sunk", sunk, new Vector3(1, -2f, 1), .5f));

            var result = Run(scene, new VisibilitySettings())[0];

            Assert.AreEqual(VisibilityState.Hidden, result.state);
            Assert.IsTrue(result.underGround);
        }

        [Test]
        public void EyeIsLoweredUnderALowCeiling()
        {
            var vertices = new List<Vector3>();
            var ceiling = Quad(vertices, new Vector3(0, 1.2f, 0), Vector3.down, 5f);
            var bvh = new TriangleBvh(vertices.ToArray(), ceiling);

            var eyes = VisibilityAnalysis.Eyes(new[] { Vector3.zero }, new VisibilitySettings { eyeHeight = 1.7f, crouchEyeHeight = 0f, jumpHeight = 0f }, bvh);

            Assert.AreEqual(1, eyes.Length);
            Assert.Less(eyes[0].y, 1.2f);
            Assert.Greater(eyes[0].y, 1f);
        }

        [Test]
        public void EyesStandCrouchAndJump()
        {
            var vertices = new List<Vector3>();
            var far = Quad(vertices, new Vector3(0, 50f, 0), Vector3.down, 1f);
            var bvh = new TriangleBvh(vertices.ToArray(), far);

            var eyes = VisibilityAnalysis.Eyes(new[] { Vector3.zero }, new VisibilitySettings { eyeHeight = 1.7f, crouchEyeHeight = 1f, jumpHeight = .5f }, bvh);

            Assert.AreEqual(3, eyes.Length);
            Assert.AreEqual(1.7f, eyes[0].y, 1e-3f);
            Assert.AreEqual(1f, eyes[1].y, 1e-3f);
            Assert.AreEqual(2.2f, eyes[2].y, 1e-3f);
        }

        [Test]
        public void CrouchNotBelowStandingAndNoJumpAddNoEyes()
        {
            var heights = VisibilityAnalysis.EyeHeights(new VisibilitySettings { eyeHeight = 1.7f, crouchEyeHeight = 1.7f, jumpHeight = 0f });

            Assert.AreEqual(1, heights.Count);
        }

        [Test]
        public void SamplesLieOnTheSurface()
        {
            var vertices = new List<Vector3>();
            var quad = Quad(vertices, new Vector3(0, 3, 0), Vector3.up, 2f);

            var (points, normals) = VisibilityAnalysis.Samples(quad, vertices.ToArray(), 40, 1);

            Assert.AreEqual(40, points.Length);
            for (int i = 0; i < points.Length; i++)
            {
                Assert.AreEqual(3f, points[i].y, 1e-4f);
                Assert.LessOrEqual(Mathf.Abs(points[i].x), 2.0001f);
                Assert.Greater(normals[i].y, .99f);
            }
        }

        [Test]
        public void GridOnTrianglesPutsOnePlacePerCell()
        {
            var vertices = new[] { new Vector3(0, 0, 0), new Vector3(10, 0, 0), new Vector3(10, 0, 10), new Vector3(0, 0, 10) };
            var indices = new[] { 0, 2, 1, 0, 3, 2 };

            var places = VisibilityScene.GridOnTriangles(vertices, indices, 2f, 1000);

            Assert.AreEqual(25, places.Length);
            Assert.IsNull(VisibilityScene.GridOnTriangles(vertices, indices, 2f, 10));
        }

        [Test]
        public void SmallTriangleCentreNearAGridPlaceIsDroppedInEitherOrder()
        {
            // A large floor at 0 (a grid place at (1, 0, 1)) and a small triangle 0.5 m up in the same 2 m cell.
            var vertices = new[]
            {
                new Vector3(0, 0, 0), new Vector3(3, 0, 0), new Vector3(0, 0, 3),
                new Vector3(1.6f, .5f, 1.6f), new Vector3(1.8f, .5f, 1.6f), new Vector3(1.6f, .5f, 1.8f),
            };

            var floorFirst = VisibilityScene.GridOnTriangles(vertices, new[] { 0, 2, 1, 3, 5, 4 }, 2f, 1000);
            var smallFirst = VisibilityScene.GridOnTriangles(vertices, new[] { 3, 5, 4, 0, 2, 1 }, 2f, 1000);

            Assert.AreEqual(1, floorFirst.Length);
            Assert.AreEqual(1, smallFirst.Length);
            Assert.AreEqual(0f, smallFirst[0].y, 1e-4f);
        }

        [Test]
        public void GridOnTrianglesKeepsTwoFloorsOfOneCell()
        {
            var vertices = new[]
            {
                new Vector3(0, 0, 0), new Vector3(5, 0, 0), new Vector3(0, 0, 5),
                new Vector3(0, 1.5f, 0), new Vector3(5, 1.5f, 0), new Vector3(0, 1.5f, 5),
            };
            var indices = new[] { 0, 2, 1, 3, 5, 4 };

            var places = VisibilityScene.GridOnTriangles(vertices, indices, 2f, 1000);

            Assert.AreEqual(6, places.Length);
        }
    }
}
