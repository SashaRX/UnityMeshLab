using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.UnityMeshLab.Tests
{
    // The test rooms as scene objects, laid out by the default scene rules, far from the origin in whatever scene is open.
    public sealed class ProbeRunTests
    {
        private static readonly Matrix4x4 World = Matrix4x4.Translate(new Vector3(7000f, 7000f, 7000f));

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
        public void OneZoneIsCalculatedOnOneGrid()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            using (var run = new ProbeRun(scene, new ProbeSceneRules(), Settings(), new[] { "Area_A" }, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                Assert.IsFalse(run.Cancelled);
                var result = run.Result;
                Assert.IsNotNull(result);
                Assert.IsNull(result.Rooms);
                Assert.IsNotEmpty(result.Accepted);
                Assert.IsNotEmpty(result.Layout.Points);
                Assert.IsNotNull(result.Analysis);
                Assert.IsTrue(result.Analysis.Zones.Any(zone => zone.name == "Area_A" && zone.selected));
                // Every link drawn joins two probes of the result.
                var positions = new HashSet<Vector3>(result.Accepted.Select(candidate => candidate.position));
                Assert.IsTrue(result.Edges.All(edge => positions.Contains(edge.a) && positions.Contains(edge.b)));
                Assert.Greater(result.Seconds, 0.0);
            }
        }

        [Test]
        public void ZonesTooLargeForOneGridGoRoomByRoom()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            var settings = Settings();
            var zones = ProbeSceneCapture.Zones(scene, new ProbeSceneRules());
            // A limit one room fits and the two together do not.
            settings.Space.MaxCells = 1_500_000;
            Assert.IsTrue(ProbeRun.FitTogether(zones, new[] { "Area_A" }, settings));
            Assert.IsTrue(ProbeRun.FitTogether(zones, new[] { "Area_B" }, settings));
            Assert.IsFalse(ProbeRun.FitTogether(zones, new[] { "Area_A", "Area_B" }, settings));

            using (var run = new ProbeRun(scene, new ProbeSceneRules(), settings, new[] { "Area_A", "Area_B" }, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var result = run.Result;
                Assert.IsNotNull(result);
                Assert.IsFalse(result.Interrupted);
                Assert.AreEqual(2, result.Rooms.Count);
                foreach (var room in result.Rooms)
                {
                    Assert.IsNull(room.Error, room.Error);
                    Assert.IsNotNull(room.Refined, room.Zone);
                    Assert.IsNotNull(room.Final, room.Zone);
                }
                Assert.IsNotEmpty(result.Candidates);
                Assert.IsTrue(result.Candidates.All(candidate => candidate.status == ProbeCandidateStatus.Accepted));
                Assert.IsTrue(result.Candidates.Any(candidate => candidate.zone == "Area_A"));
                Assert.IsTrue(result.Candidates.Any(candidate => candidate.zone == "Area_B"));
                // No probe twice: the far side of the door comes from both rooms' runs.
                Assert.IsEmpty(ProbeAssembly.Duplicates(result.Candidates.Select(candidate => candidate.position).ToList()));
                Assert.AreEqual(result.Rooms.Sum(room => room.Final.Points.Count), result.Layout.Points.Count);
            }
        }

        [Test]
        public void CancelStopsTheRunWithoutAResult()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            using (var run = new ProbeRun(scene, new ProbeSceneRules(), Settings(), new[] { "Area_A" }, Lightmapping.Tetrahedralize))
            {
                Assert.IsTrue(run.Advance());
                run.Cancel();
                Pump(run);

                Assert.IsTrue(run.Finished);
                Assert.IsTrue(run.Cancelled);
                Assert.IsNull(run.Error);
                Assert.IsNull(run.Result);
                Assert.IsNull(run.Stage);
                Assert.IsFalse(run.Advance());
                // A second Dispose (the using block's is the third) is ignored.
                run.Dispose();
                run.Dispose();
            }
        }

        [Test]
        public void AZoneTheSceneDoesNotHaveIsAnError()
        {
            var scene = Spawn(ProbeTestGeometry.Rooms(World));
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("Area_Nowhere"));
            using (var run = new ProbeRun(scene, new ProbeSceneRules(), Settings(), new[] { "Area_Nowhere" }, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsTrue(run.Finished);
                Assert.IsFalse(run.Cancelled);
                StringAssert.Contains("Area_Nowhere", run.Error);
                Assert.IsNull(run.Result);
            }
        }

        [Test]
        public void AGridOverTheLimitSaysSoByItsType()
        {
            // What a run with several zones takes as "go room by room" when its size estimate let the shared grid through.
            var bounds = new Bounds(Vector3.zero, Vector3.one);
            Assert.Throws<ProbeGridTooLargeException>(() => new ProbeVoxelGrid(bounds, .05f, 10));
            Assert.DoesNotThrow(() => new ProbeVoxelGrid(bounds, .05f, 10_000));
        }

        [Test]
        public void SettingsAreCopiedWhenTheRunStarts()
        {
            var settings = Settings();
            var copy = settings.Copy();
            settings.Space.CellSize = 1f;
            settings.Margin = 9f;

            Assert.AreEqual(.05f, copy.Space.CellSize);
            Assert.AreEqual(.3f, copy.Margin);
            Assert.AreEqual(settings.Space.PoseHeight, copy.Space.PoseHeight);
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

        // One object per source: zone / container / object, a mesh of its triangles in world space and a collider of the same.
        private UnityEngine.SceneManagement.Scene Spawn(ProbeTestGeometry geometry)
        {
            var triangles = geometry.Triangles;
            var zones = new Dictionary<string, Transform>();
            var containers = new Dictionary<(Transform, bool), Transform>();
            for (int source = 0; source < geometry.Sources.Count; source++)
            {
                var described = geometry.Sources[source];
                string zoneName = described.area ?? "Outside_Test";
                if (!zones.TryGetValue(zoneName, out var zone))
                {
                    zone = Track(new GameObject(zoneName)).transform;
                    zones.Add(zoneName, zone);
                }
                if (!containers.TryGetValue((zone, described.architecture), out var container))
                {
                    container = new GameObject(described.architecture ? "StaticModules" : "StaticProps").transform;
                    container.SetParent(zone, false);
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
            return zones.Values.First().gameObject.scene;
        }

        private T Track<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }
    }
}
