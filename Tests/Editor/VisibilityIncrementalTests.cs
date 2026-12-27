using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // The walking read again after an edit: tests near no change are taken from the memo (VisibilityWalkingMemo, by the
    // column hashes of VisibilityCellHashes), with the same answers; edits that do not touch where the player walks keep the
    // walking (VisibilityWalkingChanges); a kept walking's regions survive its file.
    public sealed class VisibilityIncrementalTests
    {
        static ProbeTriangle T(Vector3 a, Vector3 b, Vector3 c) => new ProbeTriangle(a, b, c, Vector3.up, 0, false);

        static IEnumerable<ProbeTriangle> Quad(float x0, float z0, float x1, float z1, float y = 0f)
        {
            Vector3 a = new Vector3(x0, y, z0), b = new Vector3(x0, y, z1), c = new Vector3(x1, y, z1), d = new Vector3(x1, y, z0);
            yield return T(a, b, c);
            yield return T(a, c, d);
        }

        // Walls standing across the ground at x, from z0 to z1, 3 m high: a test segment crosses one when it crosses x
        // between z0 and z1. The cells hash the same walls as two triangles each.
        sealed class Walls
        {
            readonly List<(float x, float z0, float z1)> walls = new List<(float x, float z0, float z1)>();
            internal readonly VisibilityCellHashes cells = new VisibilityCellHashes(VisibilityCellHashes.WallCell);
            internal int asked;

            internal Walls Add(float x, float z0, float z1)
            {
                walls.Add((x, z0, z1));
                Vector3 a = new Vector3(x, 0, z0), b = new Vector3(x, 3, z0), c = new Vector3(x, 3, z1), d = new Vector3(x, 0, z1);
                cells.Add(a, b, c);
                cells.Add(a, c, d);
                return this;
            }

            internal bool Blocked(Vector3 from, Vector3 to)
            {
                System.Threading.Interlocked.Increment(ref asked);
                foreach (var (x, z0, z1) in walls)
                {
                    if ((from.x - x) * (to.x - x) > 0f || Mathf.Approximately(from.x, to.x)) continue;
                    float s = (x - from.x) / (to.x - from.x);
                    float z = from.z + (to.z - from.z) * s;
                    if (z >= z0 && z <= z1) return true;
                }
                return false;
            }
        }

        static List<ProbeTriangle> Street() => new List<ProbeTriangle>(Quad(0, 0, 10, 10));

        // A room past the street's edge at x 10, reached through a doorway at z 4..6 that starts half a metre past the edge
        // (a step a wall test is made over), and a second room far off at x 60.
        static List<ProbeTriangle> Rooms()
        {
            var built = new List<ProbeTriangle>();
            built.AddRange(Quad(10.5f, 4, 12, 6));
            built.AddRange(Quad(12, 0, 20, 10));
            built.AddRange(Quad(60, 0, 70, 10));
            return built;
        }

        [SetUp]
        public void Forget() => VisibilityWalkingMemo.Clear();

        [Test]
        public void AnswersKeptByManyWorkersAtOnceAreEachFound()
        {
            const int answers = 20000;
            // Every other key twice: the answer kept is the one put last.
            System.Threading.Tasks.Parallel.For(0, answers, i => VisibilityWalkingMemo.Put(new VisibilityWalkingMemo.Key((ulong)i, 1, 2), (byte)(i % 3)));
            System.Threading.Tasks.Parallel.For(0, answers / 2, i => VisibilityWalkingMemo.Put(new VisibilityWalkingMemo.Key((ulong)i * 2, 1, 2), 7));
            Assert.AreEqual((0L, (long)(answers + answers / 2)), VisibilityWalkingMemo.Take());
            for (int i = 0; i < answers; i++)
            {
                Assert.IsTrue(VisibilityWalkingMemo.TryGet(new VisibilityWalkingMemo.Key((ulong)i, 1, 2), out byte answer));
                Assert.AreEqual(i % 2 == 0 ? 7 : i % 3, answer);
            }
            VisibilityWalkingMemo.Clear();
            Assert.IsFalse(VisibilityWalkingMemo.TryGet(new VisibilityWalkingMemo.Key(0, 1, 2), out _));
        }

        [Test]
        public void ColumnHashesDependOnTheTrianglesNearNotOnTheirOrder()
        {
            var near = new List<ProbeTriangle>(Quad(0, 0, 4, 4));
            var far = new List<ProbeTriangle>(Quad(100, 100, 104, 104));
            var one = new VisibilityCellHashes(4f);
            foreach (var t in near) one.Add(t.a, t.b, t.c);
            foreach (var t in far) one.Add(t.a, t.b, t.c);
            var other = new VisibilityCellHashes(4f);
            for (int i = far.Count - 1; i >= 0; i--) other.Add(far[i].a, far[i].b, far[i].c);
            for (int i = near.Count - 1; i >= 0; i--) other.Add(near[i].a, near[i].b, near[i].c);
            Vector3 min = new Vector3(-1, 0, -1), max = new Vector3(5, 0, 5);
            Assert.IsTrue(one.Around(min, max, out ulong a));
            Assert.IsTrue(other.Around(min, max, out ulong b));
            Assert.AreEqual(a, b, "The same triangles in another order hash the same.");

            var moved = new VisibilityCellHashes(4f);
            foreach (var t in near) moved.Add(t.a, t.b, t.c);
            foreach (var t in Quad(100, 100, 104, 105)) moved.Add(t.a, t.b, t.c);
            Assert.IsTrue(moved.Around(min, max, out ulong c));
            Assert.AreEqual(a, c, "A change far from the box leaves its hash.");

            var touched = new VisibilityCellHashes(4f);
            foreach (var t in Quad(0, 0, 4, 4.5f)) touched.Add(t.a, t.b, t.c);
            foreach (var t in far) touched.Add(t.a, t.b, t.c);
            Assert.IsTrue(touched.Around(min, max, out ulong d));
            Assert.AreNotEqual(a, d, "A change within the box changes its hash.");
        }

        [Test]
        public void JoinedTakesItsTestsFromTheMemoWhereNothingNearChanged()
        {
            var walls = new Walls().Add(40, 0, 10);
            var first = VisibilityScene.Joined(Rooms(), Street(), VisibilityScene.RoomReach, walls.Blocked, null, default, 1, walls.cells);
            var (found, made) = VisibilityWalkingMemo.Take();
            Assert.AreEqual(0, found);
            Assert.AreEqual(Rooms().Count, made, "Every triangle tested once.");
            Assert.IsTrue(first.Exists(t => t.Center.x > 14f && t.Center.x < 20f), "The room behind the door is joined.");

            // A wall added far from every triangle tested: nothing is tested again, the answer is the same.
            var farther = new Walls().Add(40, 0, 10).Add(200, 0, 10);
            farther.asked = 0;
            var second = VisibilityScene.Joined(Rooms(), Street(), VisibilityScene.RoomReach, farther.Blocked, null, default, 1, farther.cells);
            (found, made) = VisibilityWalkingMemo.Take();
            Assert.AreEqual(Rooms().Count, found);
            Assert.AreEqual(0, made);
            Assert.AreEqual(0, farther.asked, "No wall was tested again.");
            Assert.AreEqual(first.Count, second.Count);

            // A wall closing the doorway: the triangles near it are tested again, and the room is no longer joined.
            var closed = new Walls().Add(40, 0, 10).Add(10.25f, 0, 10);
            var third = VisibilityScene.Joined(Rooms(), Street(), VisibilityScene.RoomReach, closed.Blocked, null, default, 1, closed.cells);
            (found, made) = VisibilityWalkingMemo.Take();
            Assert.Greater(made, 0, "The triangles by the new wall are tested again.");
            Assert.Greater(found, 0, "The far room's are not.");
            Assert.IsFalse(third.Exists(t => t.Center.x > 14f && t.Center.x < 20f), "A wall across the doorway shuts the room out.");
        }

        [Test]
        public void JoinedWithWallsButNoHashesTestsEverything()
        {
            var walls = new Walls().Add(40, 0, 10);
            VisibilityScene.Joined(Rooms(), Street(), VisibilityScene.RoomReach, walls.Blocked);
            VisibilityScene.Joined(Rooms(), Street(), VisibilityScene.RoomReach, walls.Blocked);
            var (found, made) = VisibilityWalkingMemo.Take();
            Assert.AreEqual(0, found + made, "Walls the memo cannot hash are never answered from it.");
        }

        [Test]
        public void ClimbedTakesItsTestsFromTheMemoWhereNothingNearChanged()
        {
            var reach = new VisibilityScene.Parkour { climb = 2f, gap = 2.4f, drop = 4f, step = .4f };
            var built = new List<ProbeTriangle>(Quad(10.6f, 4, 11.8f, 6, 1.5f));
            built.AddRange(Quad(80, 0, 82, 2, 1.5f));
            var walls = new Walls().Add(50, 0, 10);
            var first = VisibilityScene.Climbed(built, Street(), reach, walls.Blocked, null, default, 1, walls.cells);
            Assert.AreEqual(2, first.Count, "The box top by the street is climbed, the far one is not.");
            VisibilityWalkingMemo.Take();

            var farther = new Walls().Add(50, 0, 10).Add(300, 0, 10);
            var second = VisibilityScene.Climbed(built, Street(), reach, farther.Blocked, null, default, 1, farther.cells);
            var (found, made) = VisibilityWalkingMemo.Take();
            Assert.AreEqual(0, made, "Nothing near a piece changed: no test is made again.");
            Assert.Greater(found, 0);
            Assert.AreEqual(first.Count, second.Count);

            // A wall between the street and the box: the box is tested again and no longer climbed.
            var walled = new Walls().Add(50, 0, 10).Add(10.3f, 0, 10);
            var third = VisibilityScene.Climbed(built, Street(), reach, walled.Blocked, null, default, 1, walled.cells);
            (_, made) = VisibilityWalkingMemo.Take();
            Assert.Greater(made, 0);
            Assert.AreEqual(0, third.Count, "A wall in the way stops the climb.");
        }

        [Test]
        public void AKeptWalkingsRegionsReadBackFromItsFile()
        {
            var walking = new VisibilityWalking
            {
                key = "k",
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.forward },
                indices = new[] { 0, 1, 2 },
            };
            walking.regions.Add(new VisibilityWalking.Region { scene = "Assets/A.unity", bounds = new Bounds(new Vector3(1, 2, 3), new Vector3(4, 5, 6)) });
            byte[] bytes;
            using (var stream = new MemoryStream())
            {
                using (var writer = new BinaryWriter(stream))
                    VisibilityWalkingCache.WriteTo(writer, "s", walking);
                bytes = stream.ToArray();
            }
            VisibilityWalking back;
            using (var reader = new BinaryReader(new MemoryStream(bytes)))
                back = VisibilityWalkingCache.ReadFrom(reader, "s", "k");
            Assert.IsNotNull(back);
            Assert.AreEqual(1, back.regions.Count);
            Assert.AreEqual("Assets/A.unity", back.regions[0].scene);
            Assert.AreEqual(new Bounds(new Vector3(1, 2, 3), new Vector3(4, 5, 6)), back.regions[0].bounds);
        }

        [Test]
        public void ASavedScenesRegionsTakeItsNewName()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var walking = new VisibilityWalking();
            walking.regions.Add(new VisibilityWalking.Region { scene = "#unsaved", handle = scene.SessionId(), bounds = new Bounds(Vector3.zero, Vector3.one) });
            walking.regions.Add(new VisibilityWalking.Region { scene = "Other.unity", handle = scene.SessionId() + 1, bounds = new Bounds(Vector3.zero, Vector3.one) });
            VisibilityWalkingChanges.Saved(scene, new[] { walking });
            Assert.AreEqual(VisibilityWalkingChanges.SceneKey(scene), walking.regions[0].scene, "Found by its handle, named as the scene is now.");
            Assert.AreEqual("Other.unity", walking.regions[1].scene, "Another scene's region is left.");
        }

        [Test]
        public void OnlyEditsThatTouchWhereThePlayerWalksCount()
        {
            var made = new List<GameObject>();
            try
            {
                var renderer = new GameObject("Model");
                made.Add(renderer);
                renderer.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
                var meshRenderer = renderer.AddComponent<MeshRenderer>();
                string scene = VisibilityWalkingChanges.SceneKey(renderer.scene);
                var walking = new VisibilityWalking();
                walking.regions.Add(new VisibilityWalking.Region { scene = scene, bounds = new Bounds(Vector3.zero, Vector3.one * 10) });
                var walkings = new List<VisibilityWalking> { walking };

                Assert.IsFalse(VisibilityWalkingChanges.Changed(meshRenderer, walkings), "A renderer inside the region built over.");
                Assert.IsFalse(VisibilityWalkingChanges.Changed(renderer.GetComponent<MeshFilter>(), walkings), "A mesh swapped inside it.");
                renderer.transform.position = new Vector3(20, 0, 0);
                Assert.IsTrue(VisibilityWalkingChanges.Changed(renderer.transform, walkings), "Moved past the region: the build reaches farther.");
                Assert.IsFalse(VisibilityWalkingChanges.Changed(meshRenderer, new List<VisibilityWalking> { new VisibilityWalking() }),
                    "No region was built over in its scene: renderers play no part.");

                var light = new GameObject("Light");
                made.Add(light);
                var lamp = light.AddComponent<Light>();
                Assert.IsFalse(VisibilityWalkingChanges.Changed(lamp, walkings), "A light is no part of the walking.");
                Assert.IsFalse(VisibilityWalkingChanges.Changed(light, walkings), "Nor its object, renamed.");

                var wall = new GameObject("Wall");
                made.Add(wall);
                var box = wall.AddComponent<BoxCollider>();
                Assert.IsTrue(VisibilityWalkingChanges.Changed(box, walkings), "A collider is.");
                var parent = new GameObject("Parent");
                made.Add(parent);
                wall.transform.SetParent(parent.transform);
                Assert.IsTrue(VisibilityWalkingChanges.Changed(parent, walkings), "An object with a collider under it, renamed or turned off.");
                Assert.IsTrue(VisibilityWalkingChanges.Changed(null, walkings), "What is gone cannot be told.");
                Assert.IsTrue(VisibilityWalkingChanges.Changed(meshRenderer, null),
                    "Regions not known (a walking kept on disk only): any renderer may reach past one.");
            }
            finally
            {
                foreach (var o in made) if (o != null) Object.DestroyImmediate(o);
            }
        }

        [Test]
        public void AMeshEditCountsWhereItMovesTheBoundsOfARegionsRenderer()
        {
            var model = new GameObject("Model");
            var mesh = new Mesh();
            try
            {
                mesh.SetVertices(new List<Vector3> { Vector3.zero, Vector3.right, Vector3.forward });
                mesh.SetTriangles(new[] { 0, 1, 2 }, 0);
                model.AddComponent<MeshFilter>().sharedMesh = mesh;
                model.AddComponent<MeshRenderer>();
                var walking = new VisibilityWalking();
                walking.regions.Add(new VisibilityWalking.Region
                {
                    scene = VisibilityWalkingChanges.SceneKey(model.scene),
                    bounds = new Bounds(Vector3.zero, Vector3.one * 10),
                });
                var walkings = new List<VisibilityWalking> { walking };
                VisibilityWalkingChanges.NoteRegionMeshes(model);

                Assert.IsFalse(VisibilityWalkingChanges.AssetTouches(mesh, walkings), "Nothing changed yet.");
                mesh.SetColors(new List<Color> { Color.red, Color.green, Color.blue });
                Assert.IsFalse(VisibilityWalkingChanges.AssetTouches(mesh, walkings), "Colours leave the region as it was.");
                mesh.SetVertices(new List<Vector3> { Vector3.zero, Vector3.right * 30, Vector3.forward });
                // SetVertices keeps the bounds as they were (only setting triangles works them out): an edit that moves the
                // vertices recalculates them, as every tool's does.
                mesh.RecalculateBounds();
                Assert.IsTrue(VisibilityWalkingChanges.AssetTouches(mesh, walkings), "Bounds moved: the region built over moves.");
            }
            finally
            {
                Object.DestroyImmediate(model);
                Object.DestroyImmediate(mesh);
            }
        }
    }
}
