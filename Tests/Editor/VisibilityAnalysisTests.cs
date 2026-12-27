using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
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
        public void ResultKeepsThePlacesThatSawIt()
        {
            // One place in front of the panel, one behind the wall: only the first saw it.
            var vertices = new List<Vector3>();
            var panel = Quad(vertices, new Vector3(0, 1.7f, 5), Vector3.back, .5f);
            var wall = Quad(vertices, new Vector3(0, 1.7f, 10), Vector3.back, 20f);
            var occluders = new List<int>(panel);
            occluders.AddRange(wall);
            var scene = new VisibilityScene
            {
                vertices = vertices.ToArray(), occluders = occluders.ToArray(), spacingUsed = 3f,
                ground = new[] { Vector3.zero, new Vector3(0, 0, 20) },
            };
            scene.targets.Add(Target("panel", panel, new Vector3(0, 1.7f, 5), .5f));
            var settings = new VisibilitySettings { crouchEyeHeight = 0f, jumpHeight = 0f, backFaces = true };

            var result = Run(scene, settings)[0];

            Assert.AreEqual(2, scene.eyes.Length);
            CollectionAssert.AreEqual(new[] { 0 }, result.seenFrom);
            Assert.AreEqual(0f, scene.eyes[0].x, 1e-4f);
            Assert.AreEqual(0f, scene.eyes[0].z, 1e-4f);
        }

        [Test]
        public void HiddenObjectKeepsNoPlaces()
        {
            var results = Run(WallScene(true), new VisibilitySettings());

            Assert.IsNotEmpty(results[0].seenFrom);
            Assert.IsEmpty(results[1].seenFrom);
        }

        // A panel facing -z at z = 5, eyes at 1.7 m over three places: in front, in front off to the side, behind.
        private static VisibilityScene PanelWithPlacesAround(out int[] panel)
        {
            var vertices = new List<Vector3>();
            panel = Quad(vertices, new Vector3(0, 1.7f, 5), Vector3.back, .5f);
            var scene = new VisibilityScene
            {
                vertices = vertices.ToArray(), occluders = (int[])panel.Clone(), spacingUsed = 3f,
                ground = new[] { Vector3.zero, new Vector3(3, 0, 0), new Vector3(0, 0, 10) },
            };
            scene.targets.Add(Target("panel", panel, new Vector3(0, 1.7f, 5), .5f));
            return scene;
        }

        private static VisibilitySeen AllViewsShowIt(Vector3[] eyes) =>
            new VisibilitySeen { eyes = new[] { new[] { 0, 1, 2 } }, pixelAngle = .001f };

        [Test]
        public void ViewsThatShowedAnObjectCountOnlyWithALineOfSightToItsFront()
        {
            var scene = PanelWithPlacesAround(out _);
            var settings = new VisibilitySettings { crouchEyeHeight = 0f, jumpHeight = 0f };

            var result = VisibilityAnalysis.Run(scene, settings, new VisibilityProgress(), CancellationToken.None,
                (eyes, cancel) => AllViewsShowIt(eyes))[0];

            // The view from behind drew the panel's back: not a place that saw it.
            CollectionAssert.AreEqual(new[] { 0, 1 }, result.seenFrom);
        }

        [Test]
        public void ObjectWithGlassKeepsThePlacesItsViewsShowed()
        {
            var scene = PanelWithPlacesAround(out _);
            scene.targets[0].seeThrough = true;
            var settings = new VisibilitySettings { crouchEyeHeight = 0f, jumpHeight = 0f };

            var result = VisibilityAnalysis.Run(scene, settings, new VisibilityProgress(), CancellationToken.None,
                (eyes, cancel) => AllViewsShowIt(eyes))[0];

            CollectionAssert.AreEqual(new[] { 0, 1 }, result.seenFrom);
        }

        [Test]
        public void ViewPastTheViewDistanceDoesNotReachTheObject()
        {
            var vertices = new List<Vector3>();
            var panel = Quad(vertices, new Vector3(0, 1.7f, 5), Vector3.back, .5f);
            var bvh = TriangleRays.Build(vertices.ToArray(), panel);
            var eyes = new[] { new Vector3(0, 1.7f, 0), new Vector3(0, 1.7f, -50) };
            var samples = (new[] { new Vector3(0, 1.7f, 5) }, new[] { Vector3.back });
            var settings = new VisibilitySettings { maxDistance = 20f };

            Assert.IsTrue(VisibilityAnalysis.Reaches(0, null, samples, eyes, settings, bvh, CancellationToken.None));
            Assert.IsFalse(VisibilityAnalysis.Reaches(1, null, samples, eyes, settings, bvh, CancellationToken.None));
        }

        [Test]
        public void PointThatMissedEveryEyeIsNotTriedAgainForAView()
        {
            var vertices = new List<Vector3>();
            var panel = Quad(vertices, new Vector3(0, 1.7f, 5), Vector3.back, .5f);
            var bvh = TriangleRays.Build(vertices.ToArray(), panel);
            var eyes = new[] { new Vector3(0, 1.7f, 0) };
            var samples = (new[] { new Vector3(0, 1.7f, 5) }, new[] { Vector3.back });
            var sight = new VisibilityAnalysis.Sightings(1);
            sight.missed[0] = true;

            CollectionAssert.IsEmpty(VisibilityAnalysis.Confirm(new[] { 0 }, sight, samples, eyes, new VisibilitySettings(), bvh,
                CancellationToken.None));
        }

        [Test]
        public void ConfirmingTheViewsStopsWhenTheRunIsCancelled()
        {
            var vertices = new List<Vector3>();
            var panel = Quad(vertices, new Vector3(0, 1.7f, 5), Vector3.back, .5f);
            var bvh = TriangleRays.Build(vertices.ToArray(), panel);
            var eyes = new[] { new Vector3(0, 1.7f, 0) };
            var samples = (new[] { new Vector3(0, 1.7f, 5) }, new[] { Vector3.back });
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                Assert.Throws<System.OperationCanceledException>(() => VisibilityAnalysis.Confirm(new[] { 0 },
                    new VisibilityAnalysis.Sightings(1), samples, eyes, new VisibilitySettings(), bvh, cancel.Token));
            }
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
        public void AnObjectWhoseMaterialShowsBothFacesIsSeenFromBehind()
        {
            var vertices = new List<Vector3>();
            var cloth = Quad(vertices, new Vector3(0, 1.7f, 5), Vector3.forward, .5f);
            var panel = Quad(vertices, new Vector3(3, 1.7f, 5), Vector3.forward, .5f);
            var occluders = new List<int>(cloth);
            occluders.AddRange(panel);
            var scene = new VisibilityScene
            {
                vertices = vertices.ToArray(), occluders = occluders.ToArray(), ground = new[] { Vector3.zero }, spacingUsed = 3f,
            };
            scene.targets.Add(Target("cloth", cloth, new Vector3(0, 1.7f, 5), .5f));
            scene.targets.Add(Target("panel", panel, new Vector3(3, 1.7f, 5), .5f));
            scene.targets[0].bothSides = true;

            var results = Run(scene, new VisibilitySettings());

            Assert.AreEqual(VisibilityState.Visible, results[0].state);
            Assert.IsNotEmpty(results[0].seenFrom);
            Assert.AreEqual(VisibilityState.Hidden, results[1].state, "Only the object of that material: the one beside it shows its front alone.");
        }

        [Test]
        public void AnObjectPastTheViewDistanceIsTooFarAndNotNeverSeen()
        {
            var near = Run(WallScene(true), new VisibilitySettings { maxDistance = 100f });
            Assert.IsTrue(near[1].NeverSeen, "Behind the wall, and near enough to look at.");
            Assert.IsFalse(near[1].tooFar);

            // Both stand in the open: the front panel within the distance, the other past it.
            var far = Run(WallScene(false), new VisibilitySettings { maxDistance = 8f });
            Assert.AreEqual(VisibilityState.Visible, far[0].state);
            Assert.AreEqual(VisibilityState.Hidden, far[1].state);
            Assert.IsTrue(far[1].tooFar);
            Assert.IsFalse(far[1].NeverSeen);
            Assert.IsFalse(far[1].underGround);

            Assert.IsFalse(Run(WallScene(true), new VisibilitySettings { maxDistance = 0f })[1].tooFar, "No limit, nothing is too far.");
        }

        // Four panels around the eye as one mesh, faces to it, each centre that far away: the bounds hold the eye.
        private static VisibilityScene RingScene(float distance, bool behindWalls)
        {
            var vertices = new List<Vector3>();
            var occluders = new List<int>();
            var ring = new List<int>();
            foreach (var side in new[] { Vector3.forward, Vector3.back, Vector3.left, Vector3.right })
            {
                ring.AddRange(Quad(vertices, side * distance + Vector3.up * 1.7f, -side, 1f));
                if (behindWalls) occluders.AddRange(Quad(vertices, side * 5f + Vector3.up * 1.7f, -side, 5f));
            }
            occluders.AddRange(ring);
            var scene = new VisibilityScene
            {
                vertices = vertices.ToArray(), occluders = occluders.ToArray(), ground = new[] { Vector3.zero }, spacingUsed = 3f,
            };
            scene.targets.Add(Target("ring", ring.ToArray(), Vector3.up * 1.7f, distance));
            return scene;
        }

        [Test]
        public void ARingAroundThePlayerPastTheViewDistanceIsTooFarAndNotNeverSeen()
        {
            var open = Run(RingScene(20f, false), new VisibilitySettings { maxDistance = 100f })[0];
            Assert.AreEqual(VisibilityState.Visible, open.state);
            Assert.IsFalse(open.tooFar);

            // Its bounds hold the eye, and every part of its surface is past the distance: in full view, and not looked at.
            var far = Run(RingScene(20f, false), new VisibilitySettings { maxDistance = 10f })[0];
            Assert.AreEqual(VisibilityState.Hidden, far.state);
            Assert.IsTrue(far.tooFar);
            Assert.IsFalse(far.NeverSeen);

            // Near enough to look at, and walls stand before all of it.
            var hidden = Run(RingScene(20f, true), new VisibilitySettings { maxDistance = 100f })[0];
            Assert.IsFalse(hidden.tooFar);
            Assert.IsTrue(hidden.NeverSeen);

            Assert.IsFalse(Run(RingScene(20f, true), new VisibilitySettings { maxDistance = 0f })[0].tooFar, "No limit, nothing is too far.");
        }

        // A large panel behind a wall and, as part of the same object, a corner of it 5 cm a side in front of the wall: its
        // area is too small for the object's points, and a rendered view (faked here) showed it from the eye.
        private static VisibilityScene SliverScene(bool withCorner)
        {
            var vertices = new List<Vector3>();
            var occluders = new List<int>();
            var wall = Quad(vertices, new Vector3(0, 1.7f, 10), Vector3.back, 20f);
            var panel = Quad(vertices, new Vector3(0, 1.7f, 15), Vector3.back, 5f);
            var corner = Quad(vertices, new Vector3(3, 1.7f, 5), Vector3.back, .025f);
            occluders.AddRange(wall);
            occluders.AddRange(panel);
            var own = new List<int>(panel);
            if (withCorner)
            {
                occluders.AddRange(corner);
                own.AddRange(corner);
            }
            var scene = new VisibilityScene
            {
                vertices = vertices.ToArray(), occluders = occluders.ToArray(), ground = new[] { Vector3.zero }, spacingUsed = 3f,
            };
            var target = Target("panel", own.ToArray(), new Vector3(0, 1.7f, 15), 5f);
            target.bounds.Encapsulate(new Vector3(3, 1.7f, 5));
            scene.targets.Add(target);
            return scene;
        }

        private static VisibilitySeen ShownFromTheEye(Vector3[] eyes, CancellationToken cancel) =>
            new VisibilitySeen { eyes = new[] { new[] { 0 } }, pixelAngle = Mathf.PI * .5f / 256f };

        [Test]
        public void SliverOfALargeObjectAViewShowedIsNotNeverSeen()
        {
            var settings = new VisibilitySettings { crouchEyeHeight = 0f, jumpHeight = 0f };
            var result = VisibilityAnalysis.Run(SliverScene(true), settings, new VisibilityProgress(), CancellationToken.None, ShownFromTheEye)[0];

            // The object's own points all fell on the panel behind the wall.
            Assert.AreEqual(0, result.seen);
            Assert.AreEqual(VisibilityState.MostlyHidden, result.state);
            Assert.Greater(result.nearestSeen, 0f);
        }

        [Test]
        public void ObjectAViewShowedThatNoFaceReachesStaysHidden()
        {
            var settings = new VisibilitySettings { crouchEyeHeight = 0f, jumpHeight = 0f };
            var result = VisibilityAnalysis.Run(SliverScene(false), settings, new VisibilityProgress(), CancellationToken.None, ShownFromTheEye)[0];

            Assert.AreEqual(VisibilityState.Hidden, result.state);
            Assert.AreEqual(-1f, result.nearestSeen);
        }

        [Test]
        public void FacePointsPastTheLimitComeFromTheFacesNearestTheEyes()
        {
            var vertices = new List<Vector3>();
            var far = Quad(vertices, new Vector3(0, 0, 50), Vector3.back, 1f);
            var near = Quad(vertices, new Vector3(0, 0, 5), Vector3.back, 1f);
            var triangles = new List<int>(far);
            triangles.AddRange(near);

            var (points, normals) = VisibilityAnalysis.FacePoints(triangles.ToArray(), vertices.ToArray(), 2, new[] { Vector3.zero }, new[] { 0 });

            Assert.AreEqual(8, points.Length);
            Assert.AreEqual(points.Length, normals.Length);
            foreach (var p in points) Assert.AreEqual(5f, p.z, 1e-4f);
        }

        [Test]
        public void FacePointsSkipFacesWithoutArea()
        {
            var vertices = new[] { Vector3.zero, Vector3.right, Vector3.right * 2f, Vector3.up };
            var (points, _) = VisibilityAnalysis.FacePoints(new[] { 0, 1, 2, 0, 3, 1 }, vertices, 10, new[] { Vector3.back }, new[] { 0 });

            Assert.AreEqual(4, points.Length);
        }

        [Test]
        public void ReleasedSceneKeepsTargetsAndPlaces()
        {
            var scene = WallScene(true);

            scene.ReleaseGeometry();

            Assert.AreEqual(0, scene.vertices.Length);
            Assert.AreEqual(0, scene.occluders.Length);
            Assert.AreEqual(2, scene.targets.Count);
            Assert.AreEqual(0, scene.targets[0].triangles.Length);
            Assert.AreEqual(2, scene.targets[0].triangleCount);
            Assert.AreEqual(1, scene.ground.Length);
        }

        [Test]
        public void SkinnedRendererIsReadInItsBonesCurrentPose()
        {
            var root = new GameObject("visibility skin");
            var bone = new GameObject("bone");
            bone.transform.SetParent(root.transform, false);
            var mesh = new Mesh { name = "visibility skin" };
            Mesh baked = null;
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                mesh.triangles = new[] { 0, 1, 2 };
                mesh.bindposes = new[] { Matrix4x4.identity };
                var weight = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                mesh.boneWeights = new[] { weight, weight, weight };
                var skin = root.AddComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = mesh;
                skin.bones = new[] { bone.transform };
                skin.rootBone = root.transform;
                // Read once in the bind pose, then the bone moves: the next read follows it.
                VisibilityScene.ReadRenderer(skin, ref baked);
                bone.transform.localPosition = new Vector3(0f, 5f, 0f);

                var (local, submeshes) = VisibilityScene.ReadRenderer(skin, ref baked);

                Assert.AreEqual(3, local.Length);
                Assert.AreEqual(1, submeshes.Length);
                CollectionAssert.AreEqual(new[] { 0, 1, 2 }, submeshes[0]);
                for (int i = 0; i < local.Length; i++)
                    Assert.That(Vector3.Distance(mesh.vertices[i] + new Vector3(0f, 5f, 0f), local[i]), Is.LessThan(1e-3f));
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
                if (baked != null) Object.DestroyImmediate(baked);
            }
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
        public void ObjectOnALowerStoreyIsNotUnderTheGround()
        {
            // A cabinet on the ground floor of a two-storey building: the floor at 0 and the storey above at 3 m share the grid
            // column next to it (the NavMesh leaves no place under the cabinet itself).
            var cabinet = new Bounds(new Vector3(.5f, 1f, 0f), new Vector3(1f, 2f, 1f));
            var ground = new[] { new Vector3(-.75f, 0f, 0f), new Vector3(-.75f, 3.2f, 0f), new Vector3(.75f, 3.2f, 0f) };

            Assert.IsFalse(VisibilityAnalysis.Under(cabinet, new VisibilityEyeGrid(ground), 1.5f));
        }

        [Test]
        public void ObjectSunkUnderASlopeIsUnderTheGround()
        {
            // A rock buried in a hillside: the places downhill are lower than its top, but no place has another over it.
            var rock = new Bounds(new Vector3(0f, -.5f, 0f), new Vector3(1f, 1f, 1f));
            var ground = new[] { new Vector3(-.75f, .5f, 0f), new Vector3(.75f, -.6f, 0f), new Vector3(2f, -1.4f, 0f) };

            Assert.IsTrue(VisibilityAnalysis.Under(rock, new VisibilityEyeGrid(ground), 1.5f));
        }

        [Test]
        public void BuriedObjectAroundABasementFloorIsUnderTheGround()
        {
            // A buried foundation 1 to 6 m down with a basement inside its outline: the basement floor at -4 m shares the
            // column of the ground at 0, but it lies inside the foundation's height, not under it.
            var foundation = new Bounds(new Vector3(0f, -3.5f, 0f), new Vector3(4f, 5f, 4f));
            var ground = new[] { new Vector3(0f, 0f, 0f), new Vector3(0f, -4f, 0f) };

            Assert.IsTrue(VisibilityAnalysis.Under(foundation, new VisibilityEyeGrid(ground), 1.5f));
        }

        [Test]
        public void ObjectWithNoPlaceOverItIsNotUnderTheGround()
        {
            var box = new Bounds(new Vector3(0f, .5f, 0f), Vector3.one);
            var ground = new[] { new Vector3(-.75f, 0f, 0f), new Vector3(.75f, 0f, 0f) };

            Assert.IsFalse(VisibilityAnalysis.Under(box, new VisibilityEyeGrid(ground), 1.5f));
        }

        [Test]
        public void ARunTellsWhatIsUnderTheGroundFromWhatIsBehindAWall()
        {
            var vertices = new List<Vector3>();
            var occluders = new List<int>(Quad(vertices, new Vector3(0, -.1f, 0), Vector3.up, 50f));
            occluders.AddRange(Quad(vertices, new Vector3(0, 1.7f, 10), Vector3.back, 20f));
            var sunk = Quad(vertices, new Vector3(0, -3f, 5), Vector3.up, .5f);
            var behind = Quad(vertices, new Vector3(0, 1.7f, 15), Vector3.back, .5f);
            var scene = new VisibilityScene
            {
                vertices = vertices.ToArray(), occluders = occluders.ToArray(), ground = new[] { Vector3.zero }, spacingUsed = 3f,
                // The fine grid the place was picked from reaches over both.
                floor = new[] { Vector3.zero, new Vector3(0, 0, 5), new Vector3(0, 0, 15) }, floorSpacing = 1f,
            };
            scene.targets.Add(Target("sunk", sunk, new Vector3(0, -3f, 5), .5f));
            scene.targets.Add(Target("behind", behind, new Vector3(0, 1.7f, 15), .5f));
            // It has no surface to see a point of, and is told of all the same.
            scene.targets.Add(Target("sunk, no area", new[] { 0, 0, 0 }, new Vector3(0, -3f, 5), .5f));

            var results = Run(scene, new VisibilitySettings());

            CollectionAssert.AreEqual(new[] { true, true, true }, results.ConvertAll(r => r.NeverSeen));
            CollectionAssert.AreEqual(new[] { true, false, true }, results.ConvertAll(r => r.underGround));
        }

        [Test]
        public void EyeIsLoweredUnderALowCeiling()
        {
            var vertices = new List<Vector3>();
            var ceiling = Quad(vertices, new Vector3(0, 1.2f, 0), Vector3.down, 5f);
            var bvh = TriangleRays.Build(vertices.ToArray(), ceiling);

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
            var bvh = TriangleRays.Build(vertices.ToArray(), far);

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
