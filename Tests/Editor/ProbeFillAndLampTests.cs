using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    // Volume fill (the open middle of a large room) and the probes in the pools of light of baked lamps.
    public sealed class ProbeFillAndLampTests
    {
        private const float Side = 8f, Height = 3f;
        private static readonly Vector3 Middle = new Vector3(Side * .5f, 1.2f, Side * .5f);

        private static readonly Matrix4x4[] Worlds =
        {
            Matrix4x4.identity,
            Matrix4x4.TRS(new Vector3(10f, 1f, -5f), Quaternion.Euler(0f, 37f, 0f), Vector3.one),
        };

        // Saved drafts keep a probe's purpose as its number: new purposes go to the end, the old ones keep theirs.
        [Test]
        public void NewPurposesAreAppendedSoSavedDraftsKeepTheirs()
        {
            Assert.AreEqual(19, (int)ProbeCandidatePurpose.MovingCentre);
            Assert.AreEqual(20, (int)ProbeCandidatePurpose.Fill);
            Assert.AreEqual(21, (int)ProbeCandidatePurpose.Lamp);
        }

        [Test]
        public void ARunFillsAndLooksForLampsByDefaultTheCandidateStageAloneDoesNot()
        {
            Assert.AreEqual(0f, new ProbeCandidateSettings().FillSpacing);
            var run = new ProbeRunSettings();
            Assert.Greater(run.FillSpacing, 0f);
            Assert.IsTrue(run.LightSources);
            Assert.AreEqual(run.FillSpacing, run.Candidates().FillSpacing);
            var copy = new ProbeRunSettings { FillSpacing = 5f, LightSources = false }.Copy();
            Assert.AreEqual(5f, copy.FillSpacing);
            Assert.IsFalse(copy.LightSources);
        }

        [TestCaseSource(nameof(Worlds))]
        public void TheMiddleOfALargeRoomGetsFillProbesAtTheSpacing(Matrix4x4 world)
        {
            var scene = Hall(world);
            var settings = new ProbeCandidateSettings { FillSpacing = 3f };
            var candidates = Generate(scene, settings);
            var fill = Accepted(candidates, ProbeCandidatePurpose.Fill);

            Assert.IsNotEmpty(fill, Describe(candidates));
            Assert.LessOrEqual(fill.Count, 9, Describe(candidates));
            var centre = scene.At(Middle);
            Assert.IsTrue(fill.Any(probe => (probe.position - centre).magnitude < .5f), "a probe in the middle of the hall\n" + Describe(candidates));
            // Further than the spacing from every other probe of the room: the corners' and each other.
            var others = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).ToList();
            foreach (var probe in fill)
            {
                Assert.AreEqual("Area_A", probe.zone);
                StringAssert.StartsWith("Volume fill", probe.reason);
                foreach (var other in others.Where(other => other != probe))
                    Assert.GreaterOrEqual((probe.position - other.position).magnitude, settings.FillSpacing - .05f, $"{probe.reason} / {other.reason}");
            }
        }

        [TestCaseSource(nameof(Worlds))]
        public void NoFillWhenItIsOffOrTheRoomIsSmall(Matrix4x4 world)
        {
            Assert.IsEmpty(Generate(Hall(world), new ProbeCandidateSettings()).Where(candidate => candidate.purpose == ProbeCandidatePurpose.Fill));

            // Room A of the common test scene is 4×3 m: its corners are nearer than the spacing to every place in it.
            var rooms = ProbeTestGeometry.Rooms(world);
            var found = Generate(rooms, new ProbeCandidateSettings { FillSpacing = 3f });
            Assert.IsEmpty(Accepted(found, ProbeCandidatePurpose.Fill), Describe(found));
        }

        [TestCaseSource(nameof(Worlds))]
        public void AWiderSpacingGivesFewerFillProbes(Matrix4x4 world)
        {
            int close = Accepted(Generate(Hall(world), new ProbeCandidateSettings { FillSpacing = 2f }), ProbeCandidatePurpose.Fill).Count;
            int wide = Accepted(Generate(Hall(world), new ProbeCandidateSettings { FillSpacing = 4f }), ProbeCandidatePurpose.Fill).Count;
            Assert.Greater(close, wide);
            Assert.GreaterOrEqual(wide, 1);
        }

        [TestCaseSource(nameof(Worlds))]
        public void FillProbesAreNotThinnedByTheLayout(Matrix4x4 world)
        {
            var scene = Hall(world);
            var settings = new ProbeCandidateSettings { FillSpacing = 3f };
            var space = Space(scene);
            var candidates = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, settings, CancellationToken.None, out var geometry);
            var fill = Accepted(candidates, ProbeCandidatePurpose.Fill);
            Assert.IsNotEmpty(fill);

            ProbeLayout.Run(space, geometry, scene.Sources, candidates, settings, new ProbeLayoutSettings(), Lightmapping.Tetrahedralize);
            Assert.IsTrue(fill.All(probe => probe.status == ProbeCandidateStatus.Accepted), string.Join("\n", fill.Select(probe => $"{probe.status} {probe.check}")));
        }

        [TestCaseSource(nameof(Worlds))]
        public void ACeilingLampGetsAProbeInItsPoolOfLight(Matrix4x4 world)
        {
            var scene = Hall(world);
            // A shade round the bulb: the lamp's own mesh is not what it lights.
            int shade = scene.Source("Area_A", false, "Shade", .2f, .2f);
            scene.Sources[shade].rendererId = 42;
            scene.Box(new Vector3(3.9f, 2.6f, 3.9f), new Vector3(4.1f, 2.8f, 4.1f), shade);
            var lamps = new[] { new ProbeLamp("Ceiling/Lamp", scene.At(new Vector3(4f, 2.7f, 4f)), Vector3.down, 6f, new[] { 42 }) };
            var candidates = Generate(scene, new ProbeCandidateSettings(), lamps);

            var lamp = Accepted(candidates, ProbeCandidatePurpose.Lamp);
            Assert.AreEqual(1, lamp.Count, Describe(candidates));
            // SliceHeight over the floor it lights, under the lamp.
            Assert.Less((lamp[0].position - scene.At(Middle)).magnitude, .05f, lamp[0].reason);
            StringAssert.StartsWith("Light source", lamp[0].reason);
            StringAssert.Contains("Ceiling/Lamp", lamp[0].reason);
            Assert.AreEqual(ProbeClass.Light, ProbeResultSummary.ClassOf(lamp[0].purpose, lamp[0].reason));
        }

        [TestCaseSource(nameof(Worlds))]
        public void ASpotGetsItsProbeOnItsAxisOffTheWallItLights(Matrix4x4 world)
        {
            var scene = Hall(world);
            // Aimed along +x at the wall x = 8 from 3 m away: the probe stands SliceHeight off the wall on the beam.
            var axis = scene.At(new Vector3(1f, 0f, 0f)) - scene.At(Vector3.zero);
            var lamps = new[] { new ProbeLamp("Spot", scene.At(new Vector3(5f, 1.5f, 4f)), axis, 10f) };
            var lamp = Accepted(Generate(scene, new ProbeCandidateSettings(), lamps), ProbeCandidatePurpose.Lamp);

            Assert.AreEqual(1, lamp.Count);
            Assert.Less((lamp[0].position - scene.At(new Vector3(Side - 1.2f, 1.5f, 4f))).magnitude, .05f, lamp[0].reason);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ANearbyWallOrAnotherObjectsMeshStopsTheLampRay(bool architecture)
        {
            var scene = Hall(Matrix4x4.identity);
            int barrier = scene.Source("Area_A", architecture, "Barrier", 3f, .05f);
            // Even a renderer identified as the fixture is never passed when it is architecture; a foreign renderer has another ID.
            scene.Sources[barrier].rendererId = architecture ? 42 : 43;
            scene.Box(new Vector3(4f, 0f, 0f), new Vector3(4.05f, Height, Side), barrier);
            var lamps = new[] { new ProbeLamp("Fixture/Spot", new Vector3(3.8f, 1.5f, 4f), Vector3.right, 10f, new[] { 42 }) };
            var candidates = Generate(scene, new ProbeCandidateSettings(), lamps);
            var lamp = candidates.Single(candidate => candidate.purpose == ProbeCandidatePurpose.Lamp);

            Assert.AreEqual(ProbeCandidateStatus.Rejected, lamp.status, Describe(candidates));
            StringAssert.StartsWith($"The lamp is {.20f:0.00} m from what it lights", lamp.check);
            Assert.Less(lamp.position.x, 4f, "No probe may be placed behind the first surface by skipping it as a shade.");
        }

        [Test]
        public void ACloseMeshIsNotAssumedToBeTheFixtureWithoutOwnership()
        {
            var scene = Hall(Matrix4x4.identity);
            int shade = scene.Source("Area_A", false, "Shade", .2f, .2f);
            scene.Box(new Vector3(3.9f, 2.6f, 3.9f), new Vector3(4.1f, 2.8f, 4.1f), shade);
            var lamps = new[] { new ProbeLamp("Lamp", new Vector3(4f, 2.7f, 4f), Vector3.down, 6f) };
            var candidates = Generate(scene, new ProbeCandidateSettings(), lamps);
            var lamp = candidates.Single(candidate => candidate.purpose == ProbeCandidatePurpose.Lamp);

            Assert.AreEqual(ProbeCandidateStatus.Rejected, lamp.status, Describe(candidates));
            StringAssert.StartsWith($"The lamp is {.10f:0.00} m from what it lights", lamp.check);
        }

        [TestCaseSource(nameof(Worlds))]
        public void LampsWithNoPoolAreRejectedWithTheReason(Matrix4x4 world)
        {
            var scene = Hall(world);
            var along = scene.At(new Vector3(1f, 0f, 0f)) - scene.At(Vector3.zero);
            var lamps = new[]
            {
                // Half a metre over the floor: a floor light.
                new ProbeLamp("Low", scene.At(new Vector3(2f, .5f, 2f)), Vector3.down, 6f),
                // Lights 1 m ahead in the middle of the hall: reaches nothing.
                new ProbeLamp("Short", scene.At(new Vector3(4f, 1.5f, 6f)), along, 1f),
            };
            var candidates = Generate(scene, new ProbeCandidateSettings(), lamps);

            Assert.IsEmpty(Accepted(candidates, ProbeCandidatePurpose.Lamp), Describe(candidates));
            var rejected = candidates.Where(candidate => candidate.purpose == ProbeCandidatePurpose.Lamp).ToList();
            Assert.AreEqual(2, rejected.Count);
            StringAssert.Contains("no pool of light", rejected.Single(candidate => candidate.reason.Contains("Low")).check);
            StringAssert.StartsWith("Nothing within its reach", rejected.Single(candidate => candidate.reason.Contains("Short")).check);
        }

        [TestCaseSource(nameof(Worlds))]
        public void LampsSideBySideShareOneProbe(Matrix4x4 world)
        {
            var scene = Hall(world);
            var lamps = new[]
            {
                new ProbeLamp("First", scene.At(new Vector3(3f, 2.8f, 4f)), Vector3.down, 6f),
                new ProbeLamp("Second", scene.At(new Vector3(3.8f, 2.8f, 4f)), Vector3.down, 6f),
                new ProbeLamp("Far", scene.At(new Vector3(6f, 2.8f, 4f)), Vector3.down, 6f),
            };
            var candidates = Generate(scene, new ProbeCandidateSettings(), lamps);

            var kept = Accepted(candidates, ProbeCandidatePurpose.Lamp);
            Assert.AreEqual(2, kept.Count, Describe(candidates));
            Assert.IsTrue(kept.Any(probe => probe.reason.Contains("First")) && kept.Any(probe => probe.reason.Contains("Far")));
            var second = candidates.Single(candidate => candidate.purpose == ProbeCandidatePurpose.Lamp && candidate.reason.Contains("Second"));
            Assert.AreEqual(ProbeCandidateStatus.Rejected, second.status);
            StringAssert.StartsWith("The same pool of light", second.check);
        }

        [TestCaseSource(nameof(Worlds))]
        public void ASpotFacingANearWallDoesNotPassItAsAFixture(Matrix4x4 world)
        {
            var scene = Hall(world);
            var axis = scene.At(Vector3.right) - scene.At(Vector3.zero);
            var lamps = new[] { new ProbeLamp("NearWall", scene.At(new Vector3(7.8f, 1.5f, 4f)), axis, 10f) };
            var candidates = Generate(scene, new ProbeCandidateSettings(), lamps);
            var lamp = candidates.Single(candidate => candidate.purpose == ProbeCandidatePurpose.Lamp);
            Assert.AreEqual(ProbeCandidateStatus.Rejected, lamp.status);
            StringAssert.Contains("less than", lamp.check);
        }

        [Test]
        public void ARejectedLampDoesNotSuppressItsNeighbour()
        {
            var scene = Hall(Matrix4x4.identity);
            var candidates = new List<ProbeCandidate>
            {
                new ProbeCandidate { zone = "Area_A", purpose = ProbeCandidatePurpose.Corner, position = new Vector3(2f, 1.2f, 4f) },
                new ProbeCandidate { zone = "Area_A", purpose = ProbeCandidatePurpose.Lamp, position = new Vector3(2.2f, 1.2f, 4f) },
                new ProbeCandidate { zone = "Area_A", purpose = ProbeCandidatePurpose.Lamp, position = new Vector3(3f, 1.2f, 4f) },
            };
            ProbeCandidateGenerator.ApplySpacing(scene.Build(), candidates, new ProbeCandidateSettings());
            Assert.AreEqual(ProbeCandidateStatus.Rejected, candidates[1].status);
            Assert.AreEqual(ProbeCandidateStatus.Accepted, candidates[2].status);
        }

        [Test]
        public void ADiscardedMiddleLampDoesNotSuppressTheThird()
        {
            var scene = Hall(Matrix4x4.identity);
            var candidates = new[] { 3f, 4.4f, 4.6f }.Select(x => new ProbeCandidate
            {
                zone = "Area_A", purpose = ProbeCandidatePurpose.Lamp, position = new Vector3(x, 1.2f, 4f),
            }).ToList();
            ProbeCandidateGenerator.ApplySpacing(scene.Build(), candidates, new ProbeCandidateSettings());
            CollectionAssert.AreEqual(new[] { ProbeCandidateStatus.Accepted, ProbeCandidateStatus.Rejected, ProbeCandidateStatus.Accepted },
                candidates.Select(candidate => candidate.status));
        }

        [Test]
        public void RoomCandidatesAndLayoutRepairsStayInTheVolume()
        {
            var scene = Hall(Matrix4x4.identity);
            var volume = new Bounds(new Vector3(4f, 1.5f, 4f), new Vector3(4f, 3f, 4f));
            var settings = new ProbeCandidateSettings { FillSpacing = 2f, VolumeBoxes = new ProbeTurnedBox[] { volume } };
            var space = Space(scene);
            var candidates = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, settings, CancellationToken.None, out var geometry);
            var report = ProbeLayout.Run(space, geometry, scene.Sources, candidates, settings, new ProbeLayoutSettings(), Lightmapping.Tetrahedralize);
            var accepted = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).ToList();
            Assert.IsNotEmpty(accepted);
            Assert.IsTrue(accepted.All(candidate => volume.Contains(candidate.position)));
            Assert.IsTrue(report.Points.All(point => volume.Contains(point.position)));
        }

        [TestCaseSource(nameof(Worlds))]
        public void ALampRemovedByACornerDoesNotRemoveTheNextLampsProbe(Matrix4x4 world)
        {
            var scene = Hall(world);
            var lamps = new[]
            {
                // The first pool is within MinSpacing of the bottom corner; the second is 0.8 m farther along the wall.
                new ProbeLamp("First", scene.At(new Vector3(.25f, .8f, .25f)), Vector3.down, 6f),
                new ProbeLamp("Second", scene.At(new Vector3(1.05f, .8f, .25f)), Vector3.down, 6f),
            };
            var candidates = Generate(scene, new ProbeCandidateSettings(), lamps);
            var first = candidates.Single(candidate => candidate.purpose == ProbeCandidatePurpose.Lamp && candidate.reason.Contains("First"));
            var second = candidates.Single(candidate => candidate.purpose == ProbeCandidatePurpose.Lamp && candidate.reason.Contains("Second"));

            Assert.AreEqual(ProbeCandidateStatus.Rejected, first.status, Describe(candidates));
            StringAssert.StartsWith("Closer than", first.check, "The control must exercise common spacing, not rejection of an invalid pool.");
            Assert.AreEqual(ProbeCandidateStatus.Accepted, second.status, Describe(candidates));
            Assert.AreEqual(1, Accepted(candidates, ProbeCandidatePurpose.Lamp).Count);
        }

        [Test]
        public void FillClearanceIsMeasuredFromTheSurfaceNotTheOccupiedCellCentre()
        {
            var bounds = new Bounds(new Vector3(1f, 1.5f, 1f), new Vector3(2f, 3f, 2f));
            var grid = new ProbeVoxelGrid(bounds, .2f, 2000);
            var zones = new List<ProbeSpaceZone> { new ProbeSpaceZone { name = "Area_A", selected = true, bounds = bounds } };
            var space = (ProbeSpaceAnalysis)System.Activator.CreateInstance(typeof(ProbeSpaceAnalysis), BindingFlags.Instance | BindingFlags.NonPublic,
                null, new object[] { grid, zones }, null);
            // A wall just inside the far face of its occupied cells: the centre-distance overestimates the actual gap by ~half a cell.
            for (int z = 0; z < grid.SizeZ; z++)
            for (int x = 0; x < grid.SizeX; x++)
            for (int y = 0; y < grid.SizeY; y++)
            {
                int cell = grid.Index(x, y, z);
                if (x == 0 || y == 0)
                    grid.Solid[cell] = (byte)ProbeGeometryClass.Architecture;
                else
                {
                    space.State[cell] = (byte)(ProbeCellStates.Free | ProbeCellStates.Reachable);
                    space.ReachZone[cell] = 0;
                }
            }
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int shell = scene.Source("Area_A", true, "Shell", 3f, .199f);
            scene.Box(Vector3.zero, new Vector3(.199f, 3f, 2f), shell);
            scene.Box(Vector3.zero, new Vector3(2f, .199f, 2f), shell);
            var geometry = scene.Build();
            var settings = new ProbeCandidateSettings { FillSpacing = .5f, FillStep = .2f, FillClearance = .6f, FillLimit = 1 };
            var candidates = new List<ProbeCandidate>();
            var distances = space.Distance(space.Blocked, true, CancellationToken.None);
            typeof(ProbeCandidateGenerator).GetMethod("AddFill", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { space, geometry, distances, settings, candidates, CancellationToken.None });

            var fill = Accepted(candidates, ProbeCandidatePurpose.Fill);
            Assert.AreEqual(1, fill.Count, "There is still usable floor beyond the clearance band.");
            Assert.IsTrue(geometry.Nearest(fill[0].position, 3f, out var hit));
            Assert.GreaterOrEqual(hit.distance, settings.FillClearance - .001f, "Measure against actual triangles, not the voxel centres.");
        }

        // The fill counts the lamps' probes: a lamp over the middle of the hall leaves no place for a fill probe there.
        [TestCaseSource(nameof(Worlds))]
        public void FillLeavesTheMiddleToTheLampThatLightsIt(Matrix4x4 world)
        {
            var scene = Hall(world);
            var lamps = new[] { new ProbeLamp("Lamp", scene.At(new Vector3(4f, 2.8f, 4f)), Vector3.down, 6f) };
            var candidates = Generate(scene, new ProbeCandidateSettings { FillSpacing = 3f }, lamps);

            var centre = scene.At(Middle);
            Assert.AreEqual(1, Accepted(candidates, ProbeCandidatePurpose.Lamp).Count, Describe(candidates));
            Assert.IsFalse(Accepted(candidates, ProbeCandidatePurpose.Fill).Any(probe => (probe.position - centre).magnitude < 2.9f), Describe(candidates));
        }

        [Test]
        public void TheSceneGivesItsBakedLampsOnly()
        {
            var origin = new Vector3(2000f, 0f, 2000f);
            var made = new List<GameObject>();
            Light Make(string name, LightType type, LightmapBakeType bake, Vector3 at)
            {
                var holder = new GameObject(name);
                made.Add(holder);
                holder.transform.position = origin + at;
                var light = holder.AddComponent<Light>();
                light.type = type;
                light.lightmapBakeType = bake;
                light.range = 7f;
                return light;
            }
            try
            {
                Make("Baked_Point_Test", LightType.Point, LightmapBakeType.Baked, new Vector3(1f, 2f, 1f));
                var spot = Make("Mixed_Spot_Test", LightType.Spot, LightmapBakeType.Mixed, new Vector3(2f, 2f, 1f));
                spot.transform.rotation = Quaternion.LookRotation(Vector3.right);
                Make("Realtime_Point_Test", LightType.Point, LightmapBakeType.Realtime, new Vector3(3f, 2f, 1f));
                Make("Sun_Test", LightType.Directional, LightmapBakeType.Baked, new Vector3(4f, 2f, 1f));
                Make("Disabled_Test", LightType.Point, LightmapBakeType.Baked, new Vector3(5f, 2f, 1f)).enabled = false;
                Make("Dark_Test", LightType.Point, LightmapBakeType.Baked, new Vector3(6f, 2f, 1f)).intensity = 0f;
                Make("Away_Test", LightType.Point, LightmapBakeType.Baked, new Vector3(60f, 2f, 1f));

                var region = new Bounds(origin + new Vector3(4f, 2f, 1f), new Vector3(12f, 6f, 6f));
                var lamps = ProbeSceneCapture.Lamps(SceneManager.GetActiveScene(), region, new ProbeSceneRules());

                Assert.AreEqual(2, lamps.Count, string.Join(", ", lamps.Select(lamp => lamp.Name)));
                var point = lamps.Single(lamp => lamp.Name.Contains("Baked_Point_Test"));
                Assert.Less((point.Axis - Vector3.down).magnitude, 1e-4f, "a point light shines down for the placement");
                Assert.AreEqual(7f, point.Range, 1e-4f);
                Assert.Less((point.Position - (origin + new Vector3(1f, 2f, 1f))).magnitude, 1e-3f);
                var aimed = lamps.Single(lamp => lamp.Name.Contains("Mixed_Spot_Test"));
                Assert.Less((aimed.Axis - Vector3.right).magnitude, 1e-4f, "a spot shines where it is aimed");
            }
            finally
            {
                foreach (var holder in made)
                    Object.DestroyImmediate(holder);
            }
        }

        [Test]
        public void CapturedFixturesBelongToTheLightModelOrOneFiledObjectNotASharedFolder()
        {
            var root = new GameObject("Area_LampOwnership_Test");
            root.transform.position = new Vector3(3500f, 0f, 3500f);
            GameObject Child(Transform parent, string name, params System.Type[] components)
            {
                var child = new GameObject(name, components);
                child.transform.SetParent(parent, false);
                var light = child.GetComponent<Light>();
                if (light != null)
                    light.lightmapBakeType = LightmapBakeType.Baked;
                return child;
            }
            try
            {
                var props = Child(root.transform, "StaticProps");
                var fixture = Child(props.transform, "Fixture");
                Child(fixture.transform, "Shade", typeof(MeshRenderer));
                var socket = Child(fixture.transform, "Socket");
                var nested = Child(socket.transform, "Bulb", typeof(Light));
                var bare = Child(props.transform, "Bare", typeof(Light));
                var empty = Child(props.transform, "NoMesh");
                var emptyLight = Child(empty.transform, "Bulb", typeof(Light));
                var model = Child(root.transform, "Model", typeof(LODGroup));
                Child(model.transform, "Mesh", typeof(MeshRenderer));
                var modelLight = Child(Child(model.transform, "Socket").transform, "Bulb", typeof(Light));
                var direct = Child(root.transform, "Direct", typeof(Light), typeof(MeshRenderer));

                var lamps = ProbeSceneCapture.Lamps(root.scene, new Bounds(root.transform.position, Vector3.one * 10f), new ProbeSceneRules());
                Assert.AreEqual(5, lamps.Count);
                int[] FixtureOf(GameObject holder) => lamps.Single(lamp => lamp.Name == ProbeSceneCapture.PathOf(holder.transform)).FixtureRendererIds;
                CollectionAssert.AreEquivalent(new[] { fixture.GetComponentInChildren<MeshRenderer>().GetInstanceID() }, FixtureOf(nested));
                CollectionAssert.AreEquivalent(new[] { model.GetComponentInChildren<MeshRenderer>().GetInstanceID() }, FixtureOf(modelLight));
                CollectionAssert.AreEquivalent(new[] { direct.GetComponent<MeshRenderer>().GetInstanceID() }, FixtureOf(direct));
                Assert.IsEmpty(FixtureOf(bare), "The shared StaticProps folder also contains another lamp's shade.");
                Assert.IsEmpty(FixtureOf(emptyLight), "An object boundary without a mesh establishes no fixture.");
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ARenderedBulbKeepsItsModelAncestorsSiblingShade(bool nested)
        {
            var origin = new Vector3(3800f, 0f, 3800f);
            var root = new GameObject("Area_FixtureShade_Test");
            root.transform.position = origin;
            try
            {
                var fixture = new GameObject("Fixture", typeof(LODGroup));
                fixture.transform.SetParent(root.transform, false);
                var shade = new GameObject("Shade", typeof(MeshRenderer));
                shade.transform.SetParent(fixture.transform, false);
                var parent = fixture.transform;
                if (nested)
                {
                    var socket = new GameObject("Socket");
                    socket.transform.SetParent(parent, false);
                    parent = socket.transform;
                }
                var bulb = new GameObject("Bulb", typeof(MeshRenderer), typeof(Light));
                bulb.transform.SetParent(parent, false);
                bulb.transform.localPosition = new Vector3(4f, 2.7f, 4f);
                var light = bulb.GetComponent<Light>();
                light.type = LightType.Point;
                light.lightmapBakeType = LightmapBakeType.Baked;
                light.range = 6f;
                int shadeId = shade.GetComponent<MeshRenderer>().GetInstanceID();
                int bulbId = bulb.GetComponent<MeshRenderer>().GetInstanceID();
                var lamps = ProbeSceneCapture.Lamps(root.scene, new Bounds(origin + Middle, Vector3.one * 10f), new ProbeSceneRules());
                Assert.AreEqual(1, lamps.Count);
                CollectionAssert.AreEquivalent(new[] { shadeId, bulbId }, lamps[0].FixtureRendererIds,
                    "A renderer on the Light cannot hide a sibling shade owned by the model.");

                var scene = Hall(Matrix4x4.Translate(origin));
                int shadeSource = scene.Source("Area_A", false, "Shade", .2f, .2f);
                int bulbSource = scene.Source("Area_A", false, "Bulb", .04f, .04f);
                scene.Sources[shadeSource].rendererId = shadeId;
                scene.Sources[bulbSource].rendererId = bulbId;
                scene.Box(new Vector3(3.9f, 2.6f, 3.9f), new Vector3(4.1f, 2.8f, 4.1f), shadeSource);
                scene.Box(new Vector3(3.98f, 2.68f, 3.98f), new Vector3(4.02f, 2.72f, 4.02f), bulbSource);
                var candidates = Generate(scene, new ProbeCandidateSettings(), lamps);
                var accepted = Accepted(candidates, ProbeCandidatePurpose.Lamp);
                Assert.AreEqual(1, accepted.Count, Describe(candidates));
                Assert.Less((accepted[0].position - scene.At(Middle)).magnitude, .05f,
                    "The ray passes the bulb and its shade and finds the floor's pool of light.");
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        // A closed hall 8×8 m, 3 m high: Area_A, nothing in it.
        private static ProbeTestGeometry Hall(Matrix4x4 world)
        {
            var scene = new ProbeTestGeometry(world);
            int shell = scene.Source("Area_A", true, "ShellA", Side + .4f, Height + .4f);
            scene.Box(new Vector3(-.2f, -.2f, -.2f), new Vector3(Side + .2f, 0f, Side + .2f), shell);
            scene.Box(new Vector3(-.2f, Height, -.2f), new Vector3(Side + .2f, Height + .2f, Side + .2f), shell);
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, Height, Side + .2f), shell);
            scene.Box(new Vector3(Side, 0f, -.2f), new Vector3(Side + .2f, Height, Side + .2f), shell);
            scene.Box(new Vector3(0f, 0f, -.2f), new Vector3(Side, Height, 0f), shell);
            scene.Box(new Vector3(0f, 0f, Side), new Vector3(Side, Height, Side + .2f), shell);
            return scene;
        }

        private static ProbeSpaceAnalysis Space(ProbeTestGeometry scene) =>
            ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f), ProbeSpaceSettings.Prone(), CancellationToken.None);

        private static List<ProbeCandidate> Generate(ProbeTestGeometry scene, ProbeCandidateSettings settings, IReadOnlyList<ProbeLamp> lamps = null) =>
            ProbeCandidateGenerator.Run(Space(scene), scene.Triangles, scene.Sources, settings, CancellationToken.None, out _, lamps);

        private static List<ProbeCandidate> Accepted(List<ProbeCandidate> candidates, ProbeCandidatePurpose purpose) =>
            candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.purpose == purpose).ToList();

        private static string Describe(List<ProbeCandidate> candidates) =>
            string.Join("\n", candidates.Select(candidate => $"{candidate.purpose} {candidate.status} {candidate.position:F2} {candidate.zone} {candidate.check} | {candidate.reason}"));
    }
}
