using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // Objects are built far from the origin in whatever scene is open and removed afterwards; every check reads only them.
    public sealed class ProbeSceneCaptureTests
    {
        private static readonly Vector3 Origin = new Vector3(5000f, 5000f, 5000f);

        private readonly List<Object> _created = new List<Object>();
        private Material _opaque;
        private Material _glass;

        [SetUp]
        public void SetUp()
        {
            var shader = Shader.Find("Hidden/Internal-Colored");
            _opaque = Track(new Material(shader) { name = "M_Plaster", renderQueue = 2000 });
            _glass = Track(new Material(shader) { name = "M_Glass_Clear", renderQueue = 2000 });
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var created in _created.Where(created => created != null))
                Object.DestroyImmediate(created);
            _created.Clear();
        }

        // A model from 3ds Max stands on its z axis: its box turns with it like one that stands on y (Level_Plan's Truck_C_1 at
        // -9.5° had its box along the world's axes, wider than a vehicle).
        [TestCase(0f, 0f, 0f, 30f, 30f)]
        [TestCase(-90f, 0f, 0f, -9.5f, -9.5f)]
        [TestCase(-90f, 0f, 0f, 90f, 0f)]
        [TestCase(90f, 0f, 0f, 20f, 20f)]
        [TestCase(0f, 0f, 90f, 20f, 20f)]
        [TestCase(-90f, 0f, 0f, 0f, 0f)]
        [TestCase(40f, 0f, 0f, 30f, 0f)] // tilted: none
        public void AnUprightObjectsBoxTurnsWithItWhateverAxisItStandsOn(float x, float y, float z, float yaw, float expected)
        {
            var upright = ProbeSceneCapture.Upright(Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(x, y, z));
            Assert.Less(Quaternion.Angle(Quaternion.Euler(0f, expected, 0f), upright), .1f, upright.eulerAngles.ToString());
        }

        [Test]
        public void DefaultRulesReadShellFurnitureGlassZoneAndObject()
        {
            var zone = Node("Area_Kitchen", null);
            var shell = Node("StaticModules", zone);
            var props = Node("StaticProps", zone);
            Box("Wall", shell, new Vector3(0f, 1.5f, 0f), new Vector3(4f, 3f, .2f), _opaque);
            Box("Window", shell, new Vector3(0f, 1.5f, 2f), new Vector3(1f, 1f, .02f), _glass);
            var chair = Node("Chair", props);
            Box("Seat", chair, new Vector3(1f, .45f, 1f), new Vector3(.5f, .05f, .5f), _opaque);
            Box("Back", chair, new Vector3(1f, .8f, 1.25f), new Vector3(.5f, .7f, .05f), _opaque);

            var sources = Capture(zone, new ProbeSceneRules());

            var wall = sources["Area_Kitchen/StaticModules/Wall"];
            Assert.AreEqual(ProbeGeometryClass.Architecture, wall.kind);
            Assert.IsTrue(wall.architecture);
            Assert.AreEqual("Area_Kitchen", wall.area);
            Assert.AreEqual("Wall", wall.group);
            Assert.AreEqual(.2f, wall.groupThickness, 1e-4f);

            var window = sources["Area_Kitchen/StaticModules/Window"];
            Assert.AreEqual(ProbeGeometryClass.Glass, window.kind);
            Assert.IsTrue(window.transparent);
            Assert.IsTrue(window.architecture);

            var seat = sources["Area_Kitchen/StaticProps/Chair/Seat"];
            var back = sources["Area_Kitchen/StaticProps/Chair/Back"];
            Assert.AreEqual(ProbeGeometryClass.Furniture, seat.kind);
            Assert.AreEqual("Chair", seat.group);
            Assert.AreEqual("Chair", back.group);
            // One object: both parts carry the bounds of the whole chair.
            Assert.AreEqual(seat.groupBounds, back.groupBounds);
            Assert.AreEqual(.725f, seat.groupBounds.size.y, 1e-3f);
        }

        [Test]
        public void RulesOfAnotherProjectAreFollowed()
        {
            var zone = Node("Room-Hall", null);
            var shell = Node("Shell", zone);
            var things = Node("Things", zone);
            Box("Wall", shell, new Vector3(0f, 1.5f, 0f), new Vector3(4f, 3f, .2f), _opaque);
            var table = Node("Table", things);
            Box("Top", table, new Vector3(1f, .75f, 1f), new Vector3(1f, .05f, 1f), _opaque);
            Box("Leg", table, new Vector3(1f, .35f, 1f), new Vector3(.1f, .7f, .1f), _opaque);
            var rules = new ProbeSceneRules
            {
                zonePrefix = "Room-",
                architectureContainers = new List<string> { "Shell" },
                objectContainers = new List<string> { "Shell", "Things" },
            };

            var sources = Capture(zone, rules);
            Assert.AreEqual(ProbeGeometryClass.Architecture, sources["Room-Hall/Shell/Wall"].kind);
            Assert.AreEqual("Room-Hall", sources["Room-Hall/Things/Table/Top"].area);
            Assert.AreEqual("Table", sources["Room-Hall/Things/Table/Leg"].group);

            // The default rules know none of these names: no zone, no shell, the scene root is the one object.
            var unknown = Capture(zone, new ProbeSceneRules());
            var wall = unknown["Room-Hall/Shell/Wall"];
            Assert.AreEqual(ProbeGeometryClass.Furniture, wall.kind);
            Assert.IsNull(wall.area);
            Assert.AreEqual("Room-Hall", wall.group);
            Assert.IsFalse(ProbeSceneCapture.Zones(zone.gameObject.scene, new ProbeSceneRules()).ContainsKey("Room-Hall"));
            Assert.IsTrue(ProbeSceneCapture.Zones(zone.gameObject.scene, rules).ContainsKey("Room-Hall"));
        }

        // A level's network objects gathered under one root with no object container (doors, a reception, far apart): the root
        // is no one object, each child is.
        [Test]
        public void ObjectLargerThanAPieceOfFurnitureIsSplitIntoItsChildren()
        {
            var networks = Node("Networks_Test", null);
            var building = Node("Building", networks);
            var door = Node("Door_06", building);
            Box("Leaf", door, new Vector3(0f, 1f, 0f), new Vector3(1f, 2f, .1f), _opaque);
            Box("Frame", door, new Vector3(0f, 2.1f, 0f), new Vector3(1.2f, .1f, .2f), _opaque);
            var reception = Node("Reception", building);
            Box("Desk", reception, new Vector3(12f, .5f, 0f), new Vector3(2f, 1f, .6f), _opaque);

            var sources = Capture(networks, new ProbeSceneRules());

            var leaf = sources["Networks_Test/Building/Door_06/Leaf"];
            Assert.AreEqual("Door_06", leaf.group);
            Assert.AreEqual("Door_06", sources["Networks_Test/Building/Door_06/Frame"].group);
            Assert.AreEqual("Reception", sources["Networks_Test/Building/Reception/Desk"].group);
            Assert.Less(leaf.groupBounds.size.x, 2f, "The door's box is its own, not the level's");

            // Close together the root is still one object, as before.
            var shelf = Node("Shelf_Test", null);
            Box("Board", shelf, new Vector3(0f, 1f, 30f), new Vector3(1f, .05f, .4f), _opaque);
            Box("Side", shelf, new Vector3(.5f, .5f, 30f), new Vector3(.05f, 1f, .4f), _opaque);
            Assert.AreEqual("Shelf_Test", Capture(shelf, new ProbeSceneRules())["Shelf_Test/Side"].group);
        }

        [Test]
        public void RendererNotBakedIntoTheLightingMoves()
        {
            var root = Node("Doors_Test", null);
            Box("Opens", root, new Vector3(0f, 1f, 0f), new Vector3(1f, 2f, .1f), _opaque);
            var still = Box("Static", root, new Vector3(3f, 1f, 0f), new Vector3(1f, 2f, .1f), _opaque);
            UnityEditor.GameObjectUtility.SetStaticEditorFlags(still.gameObject, UnityEditor.StaticEditorFlags.ContributeGI);

            var sources = Capture(root, new ProbeSceneRules());

            Assert.IsTrue(sources["Doors_Test/Opens"].moves);
            Assert.IsFalse(sources["Doors_Test/Static"].moves);
        }

        [Test]
        public void GlassIsNamedByWordOrDrawnTransparent()
        {
            var transparent = Track(new Material(_opaque) { name = "M_Water", renderQueue = 3000 });
            var rules = new ProbeSceneRules();
            Assert.IsTrue(rules.IsGlass(_glass));
            Assert.IsTrue(rules.IsGlass(transparent));
            Assert.IsFalse(rules.IsGlass(_opaque));
            Assert.IsFalse(rules.IsGlass(null));

            rules.transparentIsGlass = false;
            rules.glassWords = new List<string> { " water " };
            Assert.IsTrue(rules.IsGlass(transparent));
            Assert.IsFalse(rules.IsGlass(_glass));
        }

        [Test]
        public void ZoneBoundsAreItsShellNotItsProps()
        {
            var zone = Node("Area_Bedroom", null);
            var shell = Node("StaticModules", zone);
            var props = Node("StaticProps", zone);
            Box("Floor", shell, new Vector3(0f, 0f, 0f), new Vector3(4f, .2f, 4f), _opaque);
            Box("Lamp", props, new Vector3(40f, 1f, 0f), Vector3.one, _opaque);
            var bare = Node("Area_Store", null);
            Box("Crate", bare, new Vector3(0f, 10f, 0f), Vector3.one, _opaque);
            Node("Area_Empty", null);

            var zones = ProbeSceneCapture.Zones(zone.gameObject.scene, new ProbeSceneRules());

            Assert.AreEqual(4f, zones["Area_Bedroom"].size.x, 1e-3f);
            // No shell: everything in the zone counts.
            Assert.AreEqual(Origin + new Vector3(0f, 10f, 0f), zones["Area_Store"].center);
            Assert.IsFalse(zones.ContainsKey("Area_Empty"));
        }

        // Level_Plan's garages: the shell is one mesh on an object of the zone named in the architecture containers
        // (SM_GarageRoom_A_1_2), its renderer on that object itself, not under it.
        [Test]
        public void AnArchitectureContainerWithItsOwnRendererIsTheShell()
        {
            var zone = Node("Area_A_1_2", null);
            var props = Node("StaticProps", zone);
            Box("SM_GarageRoom_A_1_2", zone, Vector3.zero, new Vector3(5f, 2f, 3f), _opaque);
            Box("Tyre", props, new Vector3(30f, 0f, 0f), Vector3.one, _opaque);
            var rules = new ProbeSceneRules { architectureContainers = new List<string> { "StaticModules", "SM_GarageRoom_A_1_2" } };

            var sources = Capture(zone, rules);
            Assert.AreEqual(ProbeGeometryClass.Architecture, sources["Area_A_1_2/SM_GarageRoom_A_1_2"].kind);
            Assert.AreEqual(ProbeGeometryClass.Furniture, sources["Area_A_1_2/StaticProps/Tyre"].kind);
            var zones = ProbeSceneCapture.Zones(zone.gameObject.scene, rules);
            Assert.AreEqual(5f, zones["Area_A_1_2"].size.x, 1e-3f, "the zone's box is the garage's shell, not its props");

            // A name the rules do not list stays furniture.
            Assert.AreEqual(ProbeGeometryClass.Furniture, Capture(zone, new ProbeSceneRules())["Area_A_1_2/SM_GarageRoom_A_1_2"].kind);
        }

        [Test]
        public void ReferenceRootGivesItsSpheresAndStaysOutOfTheGeometry()
        {
            var rules = new ProbeSceneRules { referenceRoot = "HandPlacedProbes_Test" };
            var reference = Node(rules.referenceRoot, null);
            var marker = Box("Marker", reference, new Vector3(0f, 1f, 0f), Vector3.one * .1f, _opaque);
            marker.gameObject.AddComponent<SphereCollider>();
            var zone = Node("Area_Hall", null);
            Box("Wall", Node("StaticModules", zone), new Vector3(0f, 1.5f, 0f), new Vector3(4f, 3f, .2f), _opaque);
            var scene = zone.gameObject.scene;

            var points = ProbeSceneCapture.ReferencePoints(scene, rules);
            var snapshot = ProbeSceneCapture.Capture(scene, Region(), rules);

            Assert.AreEqual(1, points.Count);
            Assert.AreEqual(Origin + new Vector3(0f, 1f, 0f), points[0]);
            Assert.IsFalse(snapshot.Sources.Any(source => source.path.StartsWith(rules.referenceRoot)));
            Assert.IsTrue(snapshot.Sources.Any(source => source.path == "Area_Hall/StaticModules/Wall"));

            rules.referenceRoot = "";
            Assert.IsNull(ProbeSceneCapture.ReferenceRoot(scene, rules));
            Assert.IsEmpty(ProbeSceneCapture.ReferencePoints(scene, rules));
        }

        [Test]
        public void EachSourceKeepsTheMaterialItsOwnRendererDrawsWithEvenWhenTwoShareAPath()
        {
            var zone = Node("Area_Hall", null);
            var shell = Node("StaticModules", zone);
            Box("Twin", shell, new Vector3(0f, 1.5f, 0f), new Vector3(4f, 3f, .2f), _opaque);
            Box("Twin", shell, new Vector3(0f, 1.5f, 3f), new Vector3(1f, 1f, .02f), _glass);

            var snapshot = ProbeSceneCapture.Capture(zone.gameObject.scene, Region(), new ProbeSceneRules());
            var twins = snapshot.Sources.Where(source => source.path == "Area_Hall/StaticModules/Twin").ToList();

            Assert.AreEqual(2, twins.Count);
            CollectionAssert.AreEquivalent(new[] { _opaque, _glass }, twins.Select(source => source.material));
            Assert.AreSame(_glass, twins.Single(source => source.transparent).material);
        }

        [Test]
        public void SmallFurnitureBecomesOneBoxWhenAskedFor()
        {
            var zone = Node("Area_Study", null);
            var props = Node("StaticProps", zone);
            var stool = Node("Stool", props);
            Box("Seat", stool, new Vector3(0f, .4f, 0f), new Vector3(.3f, .05f, .3f), _opaque);
            Box("Leg", stool, new Vector3(0f, .2f, 0f), new Vector3(.05f, .4f, .05f), _opaque);
            var scene = zone.gameObject.scene;

            var exact = ProbeSceneCapture.Capture(scene, Region(), new ProbeSceneRules());
            var proxied = ProbeSceneCapture.Capture(scene, Region(), new ProbeSceneRules(), .5f);

            Assert.AreEqual(0, exact.BoxCount);
            Assert.AreEqual(24, exact.TriangleCount);
            Assert.AreEqual(1, proxied.BoxCount);
            Assert.AreEqual(12, proxied.TriangleCount);
        }

        [Test]
        public void IgnoredNamespaceMatchesWholeNamesOnly()
        {
            var rules = new ProbeSceneRules { ignoredNamespaces = new List<string> { "Vendor.Probes", " " } };
            Assert.IsTrue(rules.IgnoresNamespace("Vendor.Probes"));
            Assert.IsTrue(rules.IgnoresNamespace("Vendor.Probes.Editor"));
            Assert.IsFalse(rules.IgnoresNamespace("Vendor.ProbesExtra"));
            Assert.IsFalse(rules.IgnoresNamespace("Vendor"));
            Assert.IsFalse(rules.IgnoresNamespace(null));
        }

        private static Bounds Region() => new Bounds(Origin, Vector3.one * 200f);

        private static Dictionary<string, ProbeGeometrySource> Capture(Transform root, ProbeSceneRules rules)
        {
            var snapshot = ProbeSceneCapture.Capture(root.gameObject.scene, Region(), rules);
            return snapshot.Sources.Where(source => source.path.StartsWith(root.name)).ToDictionary(source => source.path);
        }

        private Transform Node(string name, Transform parent)
        {
            var node = new GameObject(name).transform;
            if (parent != null)
                node.SetParent(parent, false);
            else
            {
                node.position = Origin;
                Track(node.gameObject);
            }
            return node;
        }

        // An axis-aligned box of the given size, its centre at the offset from the test origin.
        private Transform Box(string name, Transform parent, Vector3 offset, Vector3 size, Material material)
        {
            var node = Node(name, parent);
            node.position = Origin + offset;
            var half = size * .5f;
            var vertices = new Vector3[8];
            for (int i = 0; i < 8; i++)
                vertices[i] = new Vector3((i & 1) == 0 ? -half.x : half.x, (i & 2) == 0 ? -half.y : half.y, (i & 4) == 0 ? -half.z : half.z);
            var mesh = Track(new Mesh
            {
                name = name,
                vertices = vertices,
                triangles = new[]
                {
                    0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5, 0, 1, 5, 0, 5, 4,
                    2, 6, 7, 2, 7, 3, 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6,
                },
            });
            node.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            node.gameObject.AddComponent<MeshRenderer>().sharedMaterial = material;
            return node;
        }

        private T Track<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }
    }
}
