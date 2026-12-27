using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // The read of the open scenes as the Visibility tab's job runs it (VisibilityScene.Reading): an object a step, the
    // editor live between two. The walking is given, so no NavMesh is needed.
    public sealed class VisibilityReadingTests
    {
        const int FixtureLayer = 31;
        const int Cubes = 4;
        static readonly Vector3 Origin = new Vector3(-2400f, 50f, 900f);
        readonly List<GameObject> cubes = new List<GameObject>();

        [SetUp]
        public void CreateCubes()
        {
            // In the test runner's own scene; only this layer is read.
            for (int i = 0; i < Cubes; i++)
            {
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.name = "Reading fixture " + i;
                cube.layer = FixtureLayer;
                cube.transform.position = Origin + new Vector3(3f * i, .5f, 0f);
                cubes.Add(cube);
            }
        }

        [TearDown]
        public void DestroyCubes()
        {
            foreach (var cube in cubes)
                if (cube != null) Object.DestroyImmediate(cube);
            cubes.Clear();
        }

        static VisibilitySettings Settings() => new VisibilitySettings { layers = 1 << FixtureLayer, terrainOccludes = false };

        // A floor under the cubes, as the tab's preview hands a walking to a run.
        static VisibilityWalking Floor(VisibilitySettings settings) => new VisibilityWalking
        {
            vertices = new[]
            {
                Origin + new Vector3(-2f, 0f, -4f), Origin + new Vector3(12f, 0f, -4f),
                Origin + new Vector3(12f, 0f, 4f), Origin + new Vector3(-2f, 0f, 4f),
            },
            indices = new[] { 0, 2, 1, 0, 3, 2 },
            key = VisibilityWalking.Key(settings),
        };

        static List<float> Steps(IEnumerator<float> objects)
        {
            var shares = new List<float>();
            using (objects)
                while (objects.MoveNext()) shares.Add(objects.Current);
            return shares;
        }

        [Test]
        public void TheReadInStepsGivesWhatTheWholeReadGives()
        {
            var settings = Settings();
            var whole = VisibilityScene.Capture(settings, Floor(settings), out string error);
            Assert.IsNotNull(whole, error);
            Assert.AreEqual(Cubes, whole.targets.Count);
            Assert.IsNotEmpty(whole.ground);

            var reading = new VisibilityScene.Reading(settings, Floor(settings));
            // On a busy computer the walk over the hierarchy takes steps of its own first, at the share 0.
            var shares = Steps(reading.Objects()).SkipWhile(share => share == 0f).ToList();
            Assert.AreEqual(Cubes, shares.Count, "An object a step");
            Assert.That(shares, Is.Ordered);
            Assert.AreEqual(1f, shares[shares.Count - 1], 1e-6f);
            Assert.IsNull(reading.Scene, "No scene before the places are laid out");
            reading.Walking();
            reading.Places();

            Assert.IsNull(reading.Error);
            var stepped = reading.Scene;
            Assert.IsNotNull(stepped);
            CollectionAssert.AreEqual(whole.targets.Select(t => t.name), stepped.targets.Select(t => t.name));
            CollectionAssert.AreEqual(whole.vertices, stepped.vertices);
            CollectionAssert.AreEqual(whole.occluders, stepped.occluders);
            CollectionAssert.AreEqual(whole.ground, stepped.ground);
        }

        [Test]
        public void TheReadKeepsWhatItFoundOfTheObjects()
        {
            cubes[1].SetActive(false);
            cubes[2].GetComponent<MeshRenderer>().enabled = false;

            var found = VisibilityScene.Capture(Settings(), Floor(Settings()), out string error)?.readObjects;

            Assert.IsNotNull(found, error);
            Assert.IsTrue(found.WasOn(cubes[0]) && found.Held(cubes[0].GetInstanceID()));
            Assert.IsFalse(found.WasOn(cubes[1]) || found.Held(cubes[1].GetInstanceID()), "Off, it is no part of the run.");
            Assert.IsTrue(found.Held(cubes[2].GetInstanceID()), "An invisible wall: nothing to see, and its collider stops the player.");
        }

        // A judged renderer whose mesh has vertices and no triangle (lines) gives its object nothing, and the rest is read.
        [Test]
        public void AMeshOfLinesIsLeftOutAndTheRestIsRead()
        {
            var settings = Settings();
            var lines = new GameObject("Reading fixture lines") { layer = FixtureLayer };
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.up, Vector3.right };
                mesh.SetIndices(new[] { 0, 1, 1, 2 }, MeshTopology.Lines, 0);
                lines.transform.position = Origin;
                lines.AddComponent<MeshFilter>().sharedMesh = mesh;
                lines.AddComponent<MeshRenderer>();

                var scene = VisibilityScene.Capture(settings, Floor(settings), out string error);
                Assert.IsNotNull(scene, error);
                Assert.AreEqual(Cubes, scene.targets.Count);
                Assert.IsTrue(scene.targets.All(t => t.triangles.Length == t.triangleCount * 3));
            }
            finally
            {
                Object.DestroyImmediate(lines);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void AnObjectDestroyedBetweenTwoStepsIsLeftOut()
        {
            var settings = Settings();
            var reading = new VisibilityScene.Reading(settings, Floor(settings));
            using (var objects = reading.Objects())
            {
                Assert.IsTrue(objects.MoveNext());
                // What the user may do while the read waits for its next frame.
                Object.DestroyImmediate(cubes[2]);
                Object.DestroyImmediate(cubes[3].GetComponent<MeshRenderer>());
                bool more;
                do more = objects.MoveNext();
                while (more);
            }
            reading.Walking();
            reading.Places();

            Assert.IsNull(reading.Error);
            Assert.IsNotNull(reading.Scene);
            CollectionAssert.AreEquivalent(new[] { cubes[0].name, cubes[1].name }, reading.Scene.targets.Select(t => t.name));
        }

        [Test]
        public void NothingToJudgeIsAnErrorAndNoPlacesAreLaidOut()
        {
            var settings = Settings();
            settings.layers = 0;
            var reading = new VisibilityScene.Reading(settings, Floor(settings));
            Assert.That(Steps(reading.Objects()), Is.All.EqualTo(0f), "No object read, at most steps of the walk over the hierarchy");
            Assert.IsNotNull(reading.Error);
            string error = reading.Error;
            reading.Walking();
            reading.Places();
            Assert.AreEqual(error, reading.Error);
            Assert.IsNull(reading.Scene);
        }

        // The window's Places off: nothing read where the player walks this session, and a file of an earlier one is there.
        [Test]
        public void AWalkingKeptOnDiskIsTakenInPlaceOfARead()
        {
            var settings = Settings();
            var reading = new VisibilityScene.Reading(settings, null);
            Steps(reading.Objects());
            try
            {
                Steps(reading.Kept(Task.FromResult(Floor(settings)), VisibilityWalkingCache.Generation));
                Assert.IsEmpty(Steps(reading.WalkingSteps()), "Nothing is left to read.");
                reading.Places();

                Assert.IsNull(reading.Error);
                Assert.IsNotEmpty(reading.Scene.ground);
                Assert.IsNull(reading.WalkingMade, "It is kept already.");
            }
            finally { VisibilityWalkingCache.Forget(VisibilityWalking.Key(settings)); }
        }

        [Test]
        public void AWalkingKeptBeforeTheScenesChangedIsNotTaken()
        {
            var settings = Settings();
            var reading = new VisibilityScene.Reading(settings, null);
            Steps(reading.Objects());
            var file = new TaskCompletionSource<VisibilityWalking>();
            int generation = VisibilityWalkingCache.Generation;
            using (var kept = reading.Kept(file.Task, generation))
            {
                Assert.IsTrue(kept.MoveNext(), "The file is still being read.");
                // What a change where the player walks does, too.
                VisibilityWalkingCache.Forget(VisibilityWalking.Key(settings));
                file.SetResult(Floor(settings));
                Assert.IsFalse(kept.MoveNext());
            }
            reading.Places();

            Assert.IsNotNull(reading.Error);
            Assert.IsFalse(VisibilityWalkingCache.Holds(VisibilityWalking.Key(settings)));
        }

        [Test]
        public void AReadGivenUpHalfWayCanBeStartedAgain()
        {
            var settings = Settings();
            var given = new VisibilityScene.Reading(settings, Floor(settings));
            var objects = given.Objects();
            Assert.IsTrue(objects.MoveNext());
            // A cancelled job disposes the stage in flight.
            objects.Dispose();
            Assert.IsNull(given.Scene);

            var again = VisibilityScene.Capture(settings, Floor(settings), out string error);
            Assert.IsNotNull(again, error);
            Assert.AreEqual(Cubes, again.targets.Count);
        }
    }
}
