using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // Two buildings that each hold rooms of the same names (Area_A, Area_B), as a level's buildings repeat a module's rooms;
    // beside them a room whose name is its own, a yard under the open ground and an empty room marker.
    public sealed class ProbeZoneIdentityTests
    {
        private static readonly Matrix4x4 West = Matrix4x4.Translate(new Vector3(8000f, 7000f, 7000f));
        private static readonly Matrix4x4 East = Matrix4x4.Translate(new Vector3(8020f, 7000f, 7000f));

        private readonly List<Object> _created = new List<Object>();
        private Material _material;

        [SetUp]
        public void SetUp()
        {
            _material = Track(new Material(Shader.Find("Hidden/Internal-Colored")) { name = "M_Plaster", renderQueue = 2000 });
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var created in _created.Where(created => created != null))
                Object.DestroyImmediate(created);
            _created.Clear();
        }

        [Test]
        public void EachRoomOfASharedNameIsListedWithItsOwnBox()
        {
            var scene = SpawnLevel();

            var zones = ProbeSceneCapture.Zones(scene, new ProbeSceneRules());

            foreach (string building in new[] { "Building_West", "Building_East" })
            {
                Assert.IsTrue(zones.ContainsKey(building + "/Area_A"), building + "/Area_A");
                Assert.IsTrue(zones.ContainsKey(building + "/Area_B"), building + "/Area_B");
            }
            // A name two rooms share is not a room of its own.
            Assert.IsFalse(zones.ContainsKey("Area_A"));
            Assert.IsFalse(zones.ContainsKey("Area_B"));
            // A room whose name is its own keeps it.
            Assert.IsTrue(zones.ContainsKey("Area_Solo"));
            // The yard is open ground and the marker has nothing to measure: neither is a room.
            Assert.IsFalse(zones.Keys.Any(key => key.EndsWith("Area_Yard")));
            Assert.IsFalse(zones.Keys.Any(key => key.EndsWith("Area_Empty")));
            Assert.AreEqual(20f, zones["Building_East/Area_A"].center.x - zones["Building_West/Area_A"].center.x, .01f);
        }

        [TestCase("Building_West")]
        [TestCase("Building_East")]
        public void EachRoomOfASharedNameIsCalculatedAlone(string building)
        {
            var scene = SpawnLevel();
            string other = building == "Building_West" ? "Building_East" : "Building_West";
            var zones = ProbeSceneCapture.Zones(scene, new ProbeSceneRules());
            string key = building + "/Area_A";

            using (var run = new ProbeRun(scene, new ProbeSceneRules(), Settings(), new[] { key }, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var result = run.Result;
                Assert.IsNotNull(result);
                var accepted = result.Accepted.ToList();
                Assert.IsNotEmpty(accepted);
                var own = zones[key];
                own.Expand(ProbeDraft.NeighbourReach * 2f);
                var theirs = zones[other + "/Area_A"];
                theirs.Expand(ProbeDraft.NeighbourReach * 2f);
                Assert.IsTrue(accepted.All(candidate => own.Contains(candidate.position)), "a probe away from the room asked for");
                Assert.IsFalse(accepted.Any(candidate => theirs.Contains(candidate.position)), "a probe in the other building");
                // Every probe is filed under a room of this building, by its key.
                Assert.IsTrue(accepted.All(candidate => candidate.zone != null && candidate.zone.StartsWith(building + "/")),
                    string.Join(", ", accepted.Select(candidate => candidate.zone).Distinct()));
                Assert.IsTrue(result.Analysis.Zones.Any(zone => zone.name == key && zone.selected));
            }
        }

        private static ProbeRunSettings Settings() => new ProbeRunSettings { Margin = .3f, ProxyMaxSize = 0f };

        private static void Pump(ProbeRun run)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (run.Advance())
            {
                Assert.Less(watch.Elapsed.TotalSeconds, 300.0, "the run did not finish: " + run.Stage);
                Thread.Sleep(1);
            }
        }

        private UnityEngine.SceneManagement.Scene SpawnLevel()
        {
            Spawn(ProbeTestGeometry.Rooms(West), "Building_West");
            Spawn(ProbeTestGeometry.Rooms(East), "Building_East");

            var solo = Track(new GameObject("Area_Solo")).transform;
            BoxObject("Shell", Under(solo, "StaticModules"), new Vector3(8040f, 7000f, 7000f), new Vector3(3f, .2f, 3f));
            var outdoor = Track(new GameObject("OutdoorArea")).transform;
            var yard = new GameObject("Area_Yard").transform;
            yard.SetParent(outdoor, false);
            BoxObject("Ground", Under(yard, "StaticModules"), new Vector3(8010f, 6999.8f, 6990f), new Vector3(10f, .2f, 4f));
            Track(new GameObject("Area_Empty"));
            return solo.gameObject.scene;
        }

        private static Transform Under(Transform parent, string name)
        {
            var child = new GameObject(name).transform;
            child.SetParent(parent, false);
            return child;
        }

        private void BoxObject(string name, Transform parent, Vector3 center, Vector3 size)
        {
            var source = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var mesh = Track(Object.Instantiate(source.GetComponent<MeshFilter>().sharedMesh));
            Object.DestroyImmediate(source);
            var node = new GameObject(name);
            node.transform.SetParent(parent, false);
            node.transform.position = center;
            node.transform.localScale = size;
            node.AddComponent<MeshFilter>().sharedMesh = mesh;
            node.AddComponent<MeshRenderer>().sharedMaterial = _material;
            node.AddComponent<MeshCollider>().sharedMesh = mesh;
        }

        // The test rooms under one building: building / zone / container / object, a mesh of its triangles in world space and
        // a collider of the same.
        private void Spawn(ProbeTestGeometry geometry, string building)
        {
            var root = Track(new GameObject(building)).transform;
            var triangles = geometry.Triangles;
            var zones = new Dictionary<string, Transform>();
            var containers = new Dictionary<(Transform, bool), Transform>();
            for (int source = 0; source < geometry.Sources.Count; source++)
            {
                var described = geometry.Sources[source];
                string zoneName = described.area ?? "Outside_Test";
                if (!zones.TryGetValue(zoneName, out var zone))
                {
                    zone = new GameObject(zoneName).transform;
                    zone.SetParent(root, false);
                    zones.Add(zoneName, zone);
                }
                if (!containers.TryGetValue((zone, described.architecture), out var container))
                {
                    container = Under(zone, described.architecture ? "StaticModules" : "StaticProps");
                    containers.Add((zone, described.architecture), container);
                }

                var vertices = new List<Vector3>();
                foreach (var triangle in triangles.Where(triangle => triangle.source == source))
                {
                    bool flipped = Vector3.Dot(Vector3.Cross(triangle.b - triangle.a, triangle.c - triangle.a), triangle.normal) < 0f;
                    vertices.Add(triangle.a);
                    vertices.Add(flipped ? triangle.c : triangle.b);
                    vertices.Add(flipped ? triangle.b : triangle.c);
                }
                if (vertices.Count == 0)
                    continue;
                var mesh = Track(new Mesh { name = described.group });
                mesh.SetVertices(vertices);
                mesh.SetTriangles(Enumerable.Range(0, vertices.Count).ToArray(), 0);
                mesh.RecalculateBounds();

                var node = new GameObject(described.group);
                node.transform.SetParent(container, false);
                node.AddComponent<MeshFilter>().sharedMesh = mesh;
                node.AddComponent<MeshRenderer>().sharedMaterial = _material;
                node.AddComponent<MeshCollider>().sharedMesh = mesh;
            }
        }

        private T Track<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }
    }
}
