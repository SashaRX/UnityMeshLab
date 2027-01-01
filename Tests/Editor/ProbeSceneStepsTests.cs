using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    // The reads a run makes of its scene in steps, so that a level does not hold the editor: what they give is what one call
    // gives, in the same order (a tie between two triangles goes by it), and an object gone between two steps is passed over.
    public sealed class ProbeSceneStepsTests
    {
        private static readonly Vector3 Origin = new Vector3(7000f, 0f, 7000f);
        private static readonly Bounds Region = new Bounds(Origin, Vector3.one * 60f);

        private readonly List<Object> _created = new List<Object>();
        private Material _opaque;
        private ProbeSceneRules _rules;
        private GameObject _doomed;

        private static Scene Scene => SceneManager.GetActiveScene();

        [SetUp]
        public void SetUp()
        {
            _opaque = Track(new Material(Shader.Find("Hidden/Internal-Colored")) { name = "M_Plaster", renderQueue = 2000 });
            _rules = new ProbeSceneRules { centreComponents = new List<string> { nameof(AudioSource) } };

            var room = Node("Area_Steps", null);
            Cube("Wall", Node("StaticModules", room), new Vector3(0f, 1.5f, 3f), new Vector3(6f, 3f, .2f));
            var chair = Node("Chair", Node("StaticProps", room));
            chair.rotation = Quaternion.Euler(0f, 30f, 0f);
            Cube("Seat", chair, new Vector3(1f, .45f, 1f), new Vector3(.5f, .05f, .5f));
            Cube("Back", chair, new Vector3(1f, .8f, 1.25f), new Vector3(.5f, .7f, .05f));

            // A model of two levels: the lower one is no geometry of the scene.
            var model = Node("Kiosk_Steps", null);
            var levels = new[] { Cube("Kiosk_LOD0", model, new Vector3(10f, 1f, 0f), Vector3.one * 2f), Cube("Kiosk_LOD1", model, new Vector3(10f, 1f, 0f), Vector3.one * 2f) };
            model.gameObject.AddComponent<LODGroup>().SetLODs(levels.Select((level, i) => new LOD(.5f / (i + 1), new Renderer[] { level.GetComponent<MeshRenderer>() })).ToArray());
            Cube("Off_Steps", model, new Vector3(12f, 1f, 0f), Vector3.one).gameObject.SetActive(false);

            Cube("Ground_Steps", null, new Vector3(0f, -.5f, 0f), new Vector3(40f, 1f, 40f));
            var shapes = Node("Shapes_Steps", null);
            Put(GameObject.CreatePrimitive(PrimitiveType.Sphere), "Ball", shapes, new Vector3(-8f, 1f, 0f));
            Put(GameObject.CreatePrimitive(PrimitiveType.Capsule), "Pole", shapes, new Vector3(-10f, 1f, 0f)).rotation = Quaternion.Euler(0f, 0f, 40f);
            var ramp = Cube("Ramp", shapes, new Vector3(-12f, 1f, 0f), new Vector3(2f, .2f, 3f));
            var mesh = ramp.GetComponent<MeshFilter>().sharedMesh;
            Object.DestroyImmediate(ramp.GetComponent<Collider>());
            ramp.gameObject.AddComponent<MeshCollider>().sharedMesh = mesh;

            // A moving object: its leaf takes its light from the probes.
            var door = Node("Door_Steps", null);
            door.gameObject.AddComponent<AudioSource>();
            Cube("Leaf", door, new Vector3(0f, 1.05f, 8f), new Vector3(.9f, 2.1f, .05f));

            // The last object read of each kind.
            var doomed = Node("Doomed_Steps", null);
            doomed.gameObject.AddComponent<AudioSource>();
            Cube("Body", doomed, new Vector3(-4f, 1f, 8f), Vector3.one);
            _doomed = doomed.gameObject;
            // A collider's bounds are the physics' own: where it was made until the transforms are handed over.
            Physics.SyncTransforms();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var created in _created.Where(created => created != null))
                Object.DestroyImmediate(created);
            _created.Clear();
        }

        [Test]
        public void TheGeometryReadInStepsIsTheOneReadInOneCall()
        {
            ProbeGeometrySnapshot stepped = null;
            Assert.Greater(Run(ProbeSceneCapture.CaptureSteps(Scene, Region, _rules, 0f, Always, read => stepped = read)), 20);

            var whole = ProbeSceneCapture.Capture(Scene, Region, _rules);
            CollectionAssert.AreEqual(whole.Sources.Select(Said), stepped.Sources.Select(Said));
            CollectionAssert.DoesNotContain(whole.Sources.Select(source => source.path), "Kiosk_Steps/Kiosk_LOD1");
            CollectionAssert.AreEqual(whole.BuildTriangles(default).Select(Said), stepped.BuildTriangles(default).Select(Said));
        }

        [Test]
        public void TheCollidersReadInStepsAreTheOnesReadInOneCall()
        {
            Func<System.Threading.CancellationToken, ProbeColliderCapture.Result> build = null;
            Assert.Greater(Run(ProbeColliderCapture.Steps(Scene, Region, null, _rules.playerLayer, null, Always, half => build = half)), 20);
            // The triangles are the worker's half: no object of the scene is asked for them.
            var stepped = System.Threading.Tasks.Task.Run(() => build(default)).GetAwaiter().GetResult();

            var whole = ProbeColliderCapture.Capture(Scene, Region, _rules);
            CollectionAssert.AreEqual(whole.Names, stepped.Names);
            CollectionAssert.AreEqual(whole.Triangles.Select(Said), stepped.Triangles.Select(Said));
            Assert.AreEqual((whole.Boxes, whole.Spheres, whole.Capsules, whole.Meshes, whole.Skipped),
                (stepped.Boxes, stepped.Spheres, stepped.Capsules, stepped.Meshes, stepped.Skipped));
            Assert.AreEqual((1, 1, 1), (stepped.Spheres, stepped.Capsules, stepped.Meshes));
        }

        // A run reads the scene's objects once and picks each room's from them: whatever the region and however many were picked
        // before it, a region has what the scene read for it alone gives.
        [Test]
        public void EachRegionPickedFromOneReadIsTheOneReadAlone()
        {
            var lamp = Node("Lamp_Steps", null);
            lamp.position = Origin + new Vector3(0f, 2.5f, 1f);
            var light = lamp.gameObject.AddComponent<Light>();
            light.type = LightType.Point;
            light.lightmapBakeType = LightmapBakeType.Baked;
            ProbeSceneObjects objects = null;
            Assert.Greater(Run(ProbeSceneObjects.ReadSteps(Scene, Always, read => objects = read)), 20);

            var regions = new[] { Region, new Bounds(Origin + new Vector3(0f, 1.5f, 1f), new Vector3(8f, 4f, 6f)), new Bounds(Origin + new Vector3(10f, 1f, 0f), Vector3.one * 5f) };
            foreach (var region in regions)
            {
                ProbeGeometrySnapshot picked = null;
                Run(ProbeSceneCapture.CaptureSteps(objects, region, _rules, 0f, Always, read => picked = read));
                var alone = ProbeSceneCapture.Capture(Scene, region, _rules);
                CollectionAssert.AreEqual(alone.Sources.Select(Said), picked.Sources.Select(Said));
                CollectionAssert.AreEqual(alone.BuildTriangles(default).Select(Said), picked.BuildTriangles(default).Select(Said));

                Func<System.Threading.CancellationToken, ProbeColliderCapture.Result> build = null;
                Run(ProbeColliderCapture.Steps(objects, region, null, _rules.playerLayer, null, Always, half => build = half));
                var (pickedColliders, colliders) = (build(default), ProbeColliderCapture.Capture(Scene, region, _rules));
                CollectionAssert.AreEqual(colliders.Names, pickedColliders.Names);
                CollectionAssert.AreEqual(colliders.Triangles.Select(Said), pickedColliders.Triangles.Select(Said));

                CollectionAssert.AreEqual(ProbeSceneCapture.Lamps(Scene, region, _rules).Select(found => found.Name),
                    ProbeSceneCapture.Lamps(Scene, region, _rules, sceneObjects: objects).Select(found => found.Name));
            }
            Assert.AreEqual(1, ProbeSceneCapture.Lamps(Scene, regions[1], _rules, sceneObjects: objects).Count);

            // Gone after the read, before a region is picked: passed over.
            Object.DestroyImmediate(_doomed);
            Object.DestroyImmediate(lamp.gameObject);
            ProbeGeometrySnapshot after = null;
            ProbeHierarchyWalk.Drain(ProbeSceneCapture.CaptureSteps(objects, Region, _rules, 0f, null, read => after = read));
            CollectionAssert.AreEqual(ProbeSceneCapture.Capture(Scene, Region, _rules).Sources.Select(Said), after.Sources.Select(Said));
            Assert.IsEmpty(ProbeSceneCapture.Lamps(Scene, Region, _rules, sceneObjects: objects));
        }

        [Test]
        public void TheOpenSpacesScopeReadInStepsIsTheOneReadInOneCall()
        {
            var settings = new ProbeOutdoorSettings();
            ProbeOutdoorScope stepped = null;
            Assert.Greater(Run(ProbeOutdoorScope.ReadSteps(Scene, _rules, null, settings, default, Always, read => stepped = read)), 20);

            var whole = ProbeOutdoorScope.Read(Scene, _rules, null, settings);
            Assert.AreEqual((whole.Region, whole.Colliders, whole.From), (stepped.Region, stepped.Colliders, stepped.From));
            CollectionAssert.AreEqual(whole.InteriorNames, stepped.InteriorNames);
            CollectionAssert.AreEqual(whole.Interiors.Select(box => box.Bounds), stepped.Interiors.Select(box => box.Bounds));
            CollectionAssert.Contains(stepped.InteriorNames, "Area_Steps");
        }

        [Test]
        public void TheMovingObjectsReadInStepsAreTheOnesReadInOneCall()
        {
            var stepped = new List<ProbeMovingCentre>();
            Assert.Greater(Run(ProbeMovingCentres.FindSteps(Scene, _rules, .35f, null, Always, stepped)), 20);

            CollectionAssert.AreEqual(ProbeMovingCentres.Find(Scene, _rules, .35f).Select(Said), stepped.Select(Said));
            CollectionAssert.IsSubsetOf(new[] { "Door_Steps", "Doomed_Steps" }, stepped.Select(centre => centre.name));
        }

        [Test]
        public void TheObjectsLitByTheProbesReadInStepsAreTheOnesReadInOneCall()
        {
            ProbeQuality.LitObjects stepped = null;
            Assert.Greater(Run(ProbeQuality.LitObjectSteps(Scene, _rules, Always, read => stepped = read)), 20);

            var whole = ProbeQuality.ReadLitObjects(Scene, _rules);
            CollectionAssert.AreEqual(whole.Points, stepped.Points);
            CollectionAssert.IsSubsetOf(new[] { "Leaf", "Seat" }, stepped.Points.Select(point => point.name));
            CollectionAssert.DoesNotContain(stepped.Points.Select(point => point.name), "Off_Steps");
            CollectionAssert.AreEquivalent(whole.LodSiblings.Keys, stepped.LodSiblings.Keys);
            var levels = _created.OfType<GameObject>().Single(root => root.name == "Kiosk_Steps").GetComponentsInChildren<Renderer>().Select(level => level.SessionId()).ToArray();
            CollectionAssert.AreEquivalent(levels, stepped.LodSiblings[levels[0]]);
        }

        // Each read lists its objects first (the share of the read at which it goes through them), and the editor has its frames
        // between the steps: an object can go in one.
        [Test]
        public void AnObjectGoneBetweenTwoStepsIsPassedOver()
        {
            ProbeGeometrySnapshot snapshot = null;
            Run(ProbeSceneCapture.CaptureSteps(Scene, Region, _rules, 0f, Always, read => snapshot = read), .4f);
            Assert.IsFalse(snapshot.Sources.Any(source => source.path.StartsWith("Doomed_Steps", StringComparison.Ordinal)));
            Assert.IsTrue(snapshot.Sources.Any(source => source.path == "Door_Steps/Leaf"));

            SetUpAgain();
            Func<System.Threading.CancellationToken, ProbeColliderCapture.Result> build = null;
            Run(ProbeColliderCapture.Steps(Scene, Region, null, _rules.playerLayer, null, Always, half => build = half), .5f);
            Assert.IsFalse(build(default).Names.Any(name => name.StartsWith("Doomed_Steps", StringComparison.Ordinal)));

            SetUpAgain();
            ProbeOutdoorScope scope = null;
            Run(ProbeOutdoorScope.ReadSteps(Scene, _rules, null, new ProbeOutdoorSettings(), default, Always, read => scope = read), .3f);
            Assert.AreEqual(ProbeOutdoorScope.Read(Scene, _rules, null, new ProbeOutdoorSettings()).Colliders, scope.Colliders);

            SetUpAgain();
            var centres = new List<ProbeMovingCentre>();
            Run(ProbeMovingCentres.FindSteps(Scene, _rules, .35f, null, Always, centres), .5f);
            CollectionAssert.DoesNotContain(centres.Select(centre => centre.name), "Doomed_Steps");
            CollectionAssert.Contains(centres.Select(centre => centre.name), "Door_Steps");

            SetUpAgain();
            ProbeQuality.LitObjects lit = null;
            Run(ProbeQuality.LitObjectSteps(Scene, _rules, Always, read => lit = read), .4f);
            CollectionAssert.DoesNotContain(lit.Points.Select(point => point.name), "Body");
            CollectionAssert.Contains(lit.Points.Select(point => point.name), "Leaf");
        }

        private void SetUpAgain()
        {
            TearDown();
            SetUp();
        }

        private static bool Always() => true;

        // Every step of a read; doomedAt: the share of it after which the doomed object goes. How many steps it took.
        private int Run(IEnumerator<float> steps, float doomedAt = float.PositiveInfinity)
        {
            int count = 0;
            using (steps)
                while (steps.MoveNext())
                {
                    count++;
                    if (steps.Current >= doomedAt && _doomed != null)
                        Object.DestroyImmediate(_doomed);
                }
            Assert.AreEqual(float.IsPositiveInfinity(doomedAt), _doomed != null, "the object went while the scene was read");
            return count;
        }

        private static string Said(ProbeTriangle triangle) => $"{triangle.source}: {triangle.a:F4} {triangle.b:F4} {triangle.c:F4}";

        private static string Said(ProbeGeometrySource source) =>
            $"{source.path} {source.rendererId} {source.kind} {source.area} {source.group} {source.groupBounds:F4} {source.groupCenter:F4} {source.groupRotation:F4} "
            + $"{source.groupExtents:F4} {source.groupSize:F4} {source.groupThickness:F4} {source.moves} {source.opens}";

        private static string Said(ProbeMovingCentre centre) => $"{centre.name} {centre.position:F4} {centre.side} {centre.box:F4}";

        private Transform Node(string name, Transform parent)
        {
            var node = new GameObject(name).transform;
            if (parent == null)
                Track(node.gameObject);
            node.SetParent(parent, false);
            node.position = Origin;
            return node;
        }

        private Transform Cube(string name, Transform parent, Vector3 position, Vector3 scale)
        {
            var cube = Put(GameObject.CreatePrimitive(PrimitiveType.Cube), name, parent, position);
            cube.localScale = scale;
            return cube;
        }

        private Transform Put(GameObject made, string name, Transform parent, Vector3 position)
        {
            if (parent == null)
                Track(made);
            made.name = name;
            made.transform.SetParent(parent, false);
            made.transform.position = Origin + position;
            made.GetComponent<MeshRenderer>().sharedMaterial = _opaque;
            return made.transform;
        }

        private T Track<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }
    }
}
